using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Host-side agent pointer marker for the embedded child session.
// ApplyShield synchronizes geometry and visibility; idle pointers need no timer.
internal sealed partial class PipForm
{
    // Owned by the shield, so it always sits above the shield and below
    // nothing in this process. It never holds the physical cursor, capture or
    // focus: every hit falls through to the shield underneath (same thread).
    private sealed class PointerMarker : Form
    {
        internal PointerMarker()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.FromArgb(1, 2, 3);
            TransparencyKey = BackColor;
            Bounds = new Rectangle(-20000, -20000, 40, 40);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        private bool flipX;
        private bool flipY;

        // Arrow length in pixels; the window is this plus the halo margin.
        internal int Body = 16;

        internal void SetBody(int body)
        {
            if (Body == body) return;
            Body = body;
            Invalidate();
        }

        // When the arrow does not fit toward bottom-right of the point, mirror it.
        internal void SetFlip(bool x, bool y)
        {
            if (flipX == x && flipY == y) return;
            flipX = x;
            flipY = y;
            Invalidate();
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams p = base.CreateParams;
                // TOOLWINDOW | NOACTIVATE | LAYERED | TRANSPARENT: no taskbar or
                // alt-tab slot, no activation, and every mouse hit passes through.
                p.ExStyle |= 0x08000080 | 0x00080000 | 0x00000020;
                return p;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int body = Body;
            int margin = MarginOf(body);
            if (body < 3) return;
            float unit = body / 21f;
            float tipX = margin + (flipX ? body : 0);
            float tipY = margin + (flipY ? body : 0);
            float radius = Math.Max(3f, body / 5f);

            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(tipX, tipY);
            g.ScaleTransform(flipX ? -1 : 1, flipY ? -1 : 1);

            // Standard arrow silhouette, tip at the origin, 21 units tall.
            PointF[] arrow = new PointF[]
            {
                new PointF(0f, 0f), new PointF(0f, 16f), new PointF(4f, 13f), new PointF(7f, 20f),
                new PointF(9f, 19f), new PointF(6.5f, 12f), new PointF(11f, 12f)
            };
            for (int i = 0; i < arrow.Length; i++) arrow[i] = new PointF(arrow[i].X * unit, arrow[i].Y * unit);

            using (GraphicsPath shape = new GraphicsPath())
            {
                shape.AddPolygon(arrow);
                // Neon ghost: two soft glow strokes, a dark teal under-stroke
                // that holds the shape on a white window, the bright cyan face
                // and a faint fill. No opaque body, so the pixel under it shows.
                using (Pen glowOuter = new Pen(Color.FromArgb(36, 34, 211, 238), unit * 1.9f))
                {
                    glowOuter.LineJoin = LineJoin.Round;
                    g.DrawPath(glowOuter, shape);
                }
                using (Pen glowInner = new Pen(Color.FromArgb(66, 34, 211, 238), unit * 1.3f))
                {
                    glowInner.LineJoin = LineJoin.Round;
                    g.DrawPath(glowInner, shape);
                }
                using (Pen under = new Pen(Color.FromArgb(180, 14, 116, 144), unit * 1.4f))
                {
                    under.LineJoin = LineJoin.Round;
                    g.DrawPath(under, shape);
                }
                using (Pen face = new Pen(Color.FromArgb(255, 103, 232, 249), unit * 0.7f))
                {
                    face.LineJoin = LineJoin.Round;
                    g.DrawPath(face, shape);
                }
                using (SolidBrush fill = new SolidBrush(Color.FromArgb(38, 255, 255, 255)))
                {
                    g.FillPath(fill, shape);
                }
            }

            // Magenta hotspot on the exact point...
            float dot = Math.Max(2f, unit * 1.1f);
            using (SolidBrush hotspot = new SolidBrush(Color.FromArgb(232, 121, 249)))
            {
                g.FillEllipse(hotspot, -dot, -dot, dot * 2, dot * 2);
            }
            // ...and the live-pointer ring around it. It breathes with the
            // pulse phase; when the pulse is off it rests at its widest.
            float ringRadius = pulseBroken || pulse == null || !pulse.Enabled ? radius * 1.28f : radius * (0.88f + 0.40f * PulsePhase(pulseTick));
            using (Pen ring = new Pen(Color.FromArgb(102, 232, 121, 249), Math.Max(1.5f, unit * 0.5f)))
            {
                g.DrawEllipse(ring, -ringRadius, -ringRadius, ringRadius * 2, ringRadius * 2);
            }
        }

        // The pulse runs only while the marker is on screen: a hidden marker
        // owns no ticking timer (the form's idle promise). Created on first
        // start, stopped on hide and on dispose; a tick re-checks Visible so a
        // missed hide cannot keep it alive. If the timer ever throws, it is
        // stopped for good and the ring falls back to a fixed radius.
        private const int PulseInterval = 60;
        private const int PulsePeriod = 30;
        private Timer pulse;
        private int pulseTick;
        private bool pulseBroken;

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible) StartPulse();
            else StopPulse();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) DisposePulse();
            base.Dispose(disposing);
        }

        private void StartPulse()
        {
            if (pulseBroken) return;
            if (pulse == null)
            {
                pulse = new Timer();
                pulse.Interval = PulseInterval;
                pulse.Tick += delegate { PulseStep(); };
            }
            pulse.Start();
        }

        private void StopPulse()
        {
            if (pulse != null) pulse.Stop();
        }

        private void DisposePulse()
        {
            if (pulse == null) return;
            pulse.Stop();
            pulse.Dispose();
            pulse = null;
        }

        private void PulseStep()
        {
            try
            {
                if (!Visible)
                {
                    StopPulse();
                    return;
                }
                pulseTick = (pulseTick + 1) % PulsePeriod;
                Invalidate();
            }
            catch (Exception)
            {
                pulseBroken = true;
                StopPulse();
            }
        }

        // 0 -> 1 -> 0 over one period of ticks.
        private static float PulsePhase(int tick)
        {
            int half = PulsePeriod / 2;
            return tick <= half ? tick / (float)half : (PulsePeriod - tick) / (float)half;
        }
    }

    private static int MarginOf(int size)
    {
        return Math.Max(5, size / 3 + 2);
    }

    private delegate bool PointerEnumProc(IntPtr hwnd, IntPtr param);

    [StructLayout(LayoutKind.Sequential)]
    private struct PointerRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, PointerEnumProc callback, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out PointerRect rect);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    private PointerMarker marker;
    private bool pointerShown;
    private uint pointerDesktopX;
    private uint pointerDesktopY;

    // Send an agent move through the existing sink path, then mark the spot.
    // x/y are native child-desktop coordinates. Called on the UI thread by
    // HandleCommand; marshals itself when it is not.
    private void MoveAgentPointer(uint x, uint y)
    {
        if (InvokeRequired)
        {
            Invoke(new Action<uint, uint>(MoveAgentPointer), x, y);
            return;
        }
        if (IsDisposed || Disposing || rdp.IsDisposed) return;
        Input(delegate(IMsRdpInputSink sink) { return sink.SendMouseMoveEvent(x, y); }, "move");
        pointerDesktopX = x;
        pointerDesktopY = y;
        pointerShown = true;
        SyncPointer();
    }

    // Place the marker at a position that was READ BACK from the child
    // session's real cursor (human mode). Sends nothing: the pointer is
    // already there. Called on the UI thread.
    private void MarkRealPointer(int x, int y)
    {
        if (IsDisposed || Disposing) return;
        if (x < 0 || y < 0) return;
        pointerDesktopX = (uint)x;
        pointerDesktopY = (uint)y;
        pointerShown = true;
        SyncPointer();
    }

    // Reflect the current state: hide while disarmed, disconnected or hidden,
    // otherwise place and resize the marker inside the painted remote desktop.
    private void SyncPointer()
    {
        if (IsDisposed || Disposing || !pointerShown) return;
        if (marker == null)
        {
            marker = new PointerMarker();
        }
        if (!pointerShown || !armed || !connected || !Visible || WindowState == FormWindowState.Minimized ||
            !shield.Visible || shield.IsDisposed || rdp.IsDisposed || !rdp.IsHandleCreated)
        {
            if (marker.Visible) marker.Hide();
            if (!armed || !connected) pointerShown = false;
            return;
        }

        Rectangle content = RemoteContentBounds();
        if (content.Width < 8 || content.Height < 8)
        {
            if (marker.Visible) marker.Hide();
            return;
        }

        Point point = MapDesktopToContent(pointerDesktopX, pointerDesktopY, desktopWidth, desktopHeight, content);
        int pointX = point.X;
        int pointY = point.Y;
        double scale = ContentScale(desktopWidth, desktopHeight, content);

        // Smart sizing: size follows the downscale factor so the arrow stays
        // small on a tiny window and never vanishes on a large one.
        float dpi = 96f;
        using (Graphics g = CreateGraphics())
        {
            dpi = g.DpiX;
        }
        float factor = 0.8f + 0.6f * (float)Math.Min(1.5, scale);
        int size = (int)Math.Round(16 * (dpi / 96f) * factor);
        size = Math.Max(12, Math.Min(32, size));
        int limit = Math.Min(content.Width, content.Height);
        if (size > limit) size = Math.Max(6, limit);
        int outer = size + MarginOf(size) * 2;
        while (outer > limit && size > 1)
        {
            size--;
            outer = size + MarginOf(size) * 2;
        }
        int margin = MarginOf(size);

        bool flipX = pointX + size > content.Right;
        bool flipY = pointY + size > content.Bottom;
        int left = pointX - (margin + (flipX ? size : 0));
        int top = pointY - (margin + (flipY ? size : 0));
        // The arrow body always fits toward one side; keep the halo inside too.
        left = Math.Max(content.Left, Math.Min(left, content.Right - outer));
        top = Math.Max(content.Top, Math.Min(top, content.Bottom - outer));

        marker.SetBody(size);
        marker.SetFlip(flipX, flipY);
        Rectangle target = new Rectangle(left, top, outer, outer);
        if (marker.Bounds != target) marker.Bounds = target;
        if (!marker.Visible) marker.Show(shield);
    }

    // Screen rectangle where the remote desktop is actually painted. Smart
    // sizing keeps the aspect ratio, so bars are split evenly on both sides.
    private Rectangle RemoteContentBounds()
    {
        Rectangle client = rdp.RectangleToScreen(rdp.ClientRectangle);
        Rectangle painter = Rectangle.Empty;
        if (rdp.IsHandleCreated)
        {
            IntPtr parent = rdp.Handle;
            Rectangle best = Rectangle.Empty;
            int bestArea = 0;
            PointerEnumProc visit = delegate(IntPtr hwnd, IntPtr param)
            {
                if (!IsWindowVisible(hwnd) || hwnd == parent) return true;
                PointerRect raw;
                if (!GetWindowRect(hwnd, out raw)) return true;
                Rectangle candidate = Rectangle.FromLTRB(raw.Left, raw.Top, raw.Right, raw.Bottom);
                candidate.Intersect(client);
                int area = candidate.Width * candidate.Height;
                if (area > bestArea)
                {
                    bestArea = area;
                    best = candidate;
                }
                return true;
            };
            EnumChildWindows(parent, visit, IntPtr.Zero);
            if (bestArea > 0) painter = best;
        }
        if (painter.IsEmpty) painter = client;
        return ComputeContentBounds(painter, desktopWidth, desktopHeight);
    }

    // The part of the remote desktop that is actually painted inside `painter`:
    // smart sizing keeps the desktop's aspect ratio, so the bars are split
    // evenly on both sides. Without a known desktop size the painter is all
    // there is.
    internal static Rectangle ComputeContentBounds(Rectangle painter, int desktopWidth, int desktopHeight)
    {
        if (desktopWidth <= 0 || desktopHeight <= 0) return painter;
        double scale = Math.Min(painter.Width / (double)desktopWidth, painter.Height / (double)desktopHeight);
        int w = (int)Math.Round(desktopWidth * scale);
        int h = (int)Math.Round(desktopHeight * scale);
        int x = painter.Left + (painter.Width - w) / 2;
        int y = painter.Top + (painter.Height - h) / 2;
        Rectangle content = new Rectangle(x, y, w, h);
        content.Intersect(painter);
        return content;
    }

    // A child-desktop coordinate (native pixels) as a point inside `content`.
    // A point past the desktop edge names its last pixel; without a known
    // desktop size an axis scales 1:1 and collapses to the origin.
    internal static Point MapDesktopToContent(uint dx, uint dy, int desktopWidth, int desktopHeight, Rectangle content)
    {
        double scale = ContentScale(desktopWidth, desktopHeight, content);
        uint x = Math.Min(dx, (uint)Math.Max(0, desktopWidth - 1));
        uint y = Math.Min(dy, (uint)Math.Max(0, desktopHeight - 1));
        return new Point(content.Left + (int)Math.Round(x * scale), content.Top + (int)Math.Round(y * scale));
    }

    // Content pixels per child-desktop pixel; without a known desktop size an
    // axis counts 1:1.
    private static double ContentScale(int desktopWidth, int desktopHeight, Rectangle content)
    {
        double width = desktopWidth > 0 ? desktopWidth : 1;
        double height = desktopHeight > 0 ? desktopHeight : 1;
        return Math.Min(content.Width / width, content.Height / height);
    }

}
