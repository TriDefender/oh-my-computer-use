using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Automation;

internal static class PipUia
{
    private const int MaxNodes = 160;
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    private static int nodes;
    private static int treeFallbacks;

    // The standard UIA control types keyed by their plain name ("Button"); the
    // lookup also accepts the "ControlType_Button"/"ControlType.Button" spellings
    // the tree prints (see LookupControlType).
    private static readonly Dictionary<string, ControlType> ControlTypes = BuildControlTypes();

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumProc proc, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int count);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int count);

    [DllImport("user32.dll")]
    private static extern int GetDlgCtrlID(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, uint attribute, out Rect rect, int size);

    private static Rect VisibleFrame(IntPtr hwnd, Rect native)
    {
        Rect visible;
        // DWMWA_EXTENDED_FRAME_BOUNDS is in physical desktop pixels.
        if (DwmGetWindowAttribute(hwnd, 9, out visible, Marshal.SizeOf(typeof(Rect))) != 0)
            return native;
        return CropFrame(native, visible);
    }

    private static Rect CropFrame(Rect native, Rect visible)
    {
        Rect intersection = new Rect {
            Left = Math.Max(native.Left, visible.Left), Top = Math.Max(native.Top, visible.Top),
            Right = Math.Min(native.Right, visible.Right), Bottom = Math.Min(native.Bottom, visible.Bottom)
        };
        return intersection.Right > intersection.Left && intersection.Bottom > intersection.Top ? intersection : native;
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    [DllImport("user32.dll")]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size;
        public uint Flags;
        public IntPtr Active;
        public IntPtr Focus;
        public IntPtr Capture;
        public IntPtr MenuOwner;
        public IntPtr MoveSize;
        public IntPtr Caret;
        public Rect CaretRect;
    }

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    [DllImport("shcore.dll")]
    private static extern int SetProcessDpiAwareness(int value);

    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CursorInfo info);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(NativePoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    private const uint GaRoot = 2;

    private delegate bool EnumProc(IntPtr hwnd, IntPtr param);

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo
    {
        public int Size;
        public int Flags;
        public IntPtr Handle;
        public Point Position;
    }

    // POINT exactly as WindowFromPoint expects it (passed by value); distinct
    // from System.Drawing.Point, which GetCursorPos marshals by out ref.
    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    // Ceiling for one reply line; the host reader must be able to swallow it whole.
    private const int MaxJson = 26 * 1024 * 1024;

    // Base64 payload ceiling (~24Mi chars) before the JSON envelope is added.
    private const int MaxBase64 = 24 * 1024 * 1024;

    // Longest one string field inside an element dict; longer values are clipped
    // and marked with "<field>Truncated":true so one huge Name cannot dominate the reply.
    private const int MaxFieldChars = 512;

    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [STAThread]
    private static int Main()
    {
        EnableDpiAwareness();
        Json.MaxJsonLength = MaxJson;
        // Optional instance suffix lets a QA build run beside the deployed helper without touching it.
        string channel = "omo-pip-uia" + (Environment.GetCommandLineArgs().Length > 1 ? "-" + Environment.GetCommandLineArgs()[1] : "");
        bool created;
        Mutex mutex = new Mutex(true, channel, out created);
        if (!created)
        {
            return 0;
        }
        while (true)
        {
            NamedPipeServerStream pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(channel, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.None);
                // The loop inside relmove watches this pipe for an abort between sends.
                client = pipe;
                pipe.WaitForConnection();
                StreamReader reader = new StreamReader(pipe, Encoding.UTF8);
                StreamWriter writer = new StreamWriter(pipe, new UTF8Encoding(false));
                writer.AutoFlush = true;
                string line = reader.ReadLine();
                writer.WriteLine(Handle(line == null ? "" : line));
            }
            catch (Exception ex)
            {
                // A client that vanishes (e.g. the host aborting a move by closing
                // its end) lands here; the instance is released in finally so the
                // next client is served instead of seeing "all pipe instances busy".
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "omo-pip-uia.log"), DateTime.UtcNow.ToString("o") + " " + channel + " " + ex.GetBaseException().Message + "\r\n");
                Thread.Sleep(50);
            }
            finally
            {
                client = null;
                if (pipe != null)
                {
                    pipe.Dispose();
                }
            }
        }
    }

    private static string Handle(string line)
    {
        try
        {
            Dictionary<string, object> cmd = Json.DeserializeObject(line) as Dictionary<string, object>;
            if (cmd == null)
            {
                return Fail("bad_request", "empty");
            }
            string name = Str(cmd, "cmd");
            if (name == "windows")
            {
                return Ok(Windows());
            }
            if (name == "rect")
            {
                return Ok(RectOf(Hwnd(cmd)));
            }
            if (name == "tree")
            {
                return Tree(cmd);
            }
            if (name == "shot" || name == "window_shot")
            {
                string guard = ChildSessionGuard(cmd);
                if (guard != null)
                {
                    return Fail("not_child_session", guard);
                }
                IntPtr hwnd;
                bool gone;
                string scopeError = FindScope(cmd, out hwnd, out gone);
                if (scopeError != null) return Fail("invalid_arguments", scopeError);
                if (gone || hwnd == IntPtr.Zero) return Fail("window_not_found", "Window was not found.");
                try
                {
                    return Ok(Shot(hwnd));
                }
                catch (InvalidOperationException)
                {
                    return CaptureFailed("use cua_screenshot");
                }
                catch (ExternalException)
                {
                    return CaptureFailed("use cua_screenshot");
                }
                catch (ArgumentException)
                {
                    return CaptureFailed("use cua_screenshot");
                }
            }
            if (name == "screenshot")
            {
                string guard = ChildSessionGuard(cmd);
                if (guard != null)
                {
                    return Fail("not_child_session", guard);
                }
                return Ok(Screenshot());
            }
            if (name == "cursor")
            {
                // Read-only: this session's real pointer, never the host's cached injected point.
                string guard = ChildSessionGuard(cmd);
                if (guard != null)
                {
                    return Fail("not_child_session", guard);
                }
                return Ok(Cursor());
            }
            if (name == "element_at")
            {
                // Read-only: what sits under one screen point. Same guard policy as
                // the other observation commands.
                string guard = ChildSessionGuard(cmd);
                if (guard != null)
                {
                    return Fail("not_child_session", guard);
                }
                // ElementAt answers with the whole reply itself: a bad point is
                // Fail("invalid_point") and must never surface as uia_error.
                return ElementAt(cmd);
            }
            if (name == "find")
            {
                // Read-only element/window search, same guard policy as element_at.
                string guard = ChildSessionGuard(cmd);
                if (guard != null)
                {
                    return Fail("not_child_session", guard);
                }
                return FindCmd(cmd);
            }
            if (name == "hash")
            {
                // Read-only pixel fingerprint, same guard policy as element_at.
                string guard = ChildSessionGuard(cmd);
                if (guard != null)
                {
                    return Fail("not_child_session", guard);
                }
                return HashCmd(cmd);
            }
            if (name == "relmove")
            {
                // The only command that injects input: a bounded closed loop of
                // relative SendInput mouse moves in this child session. It is
                // refused anywhere else and never uses an absolute position.
                string guard = ChildSessionGuard(cmd);
                if (guard != null)
                {
                    return Fail("not_child_session", guard);
                }
                return Ok(RelMove(cmd));
            }
            if (name == "clip" || name == "clip_verify" || name == "keyboard" || name == "window_click")
            {
                // These commands act only in the selected child session.
                string guard = ChildSessionGuard(cmd);
                if (guard != null)
                {
                    return Fail("not_child_session", guard);
                }
                if (name == "keyboard") return Keyboard(cmd);
                if (name == "window_click") return WindowClick(cmd);
                if (name == "clip_verify") return VerifyPaste(Str(cmd, "token"));
                return Ok(ClipSet(Str(cmd, "text")));
            }
            return Fail("unknown_cmd", name);
        }
        catch (Exception ex)
        {
            return Fail("uia_error", ex.GetBaseException().Message);
        }
    }

    // ---- relative pointer motion ------------------------------------------------
    // Measured on this machine (evidence fast-human-1): moved/sent gain is far
    // from 1:1 and depends on magnitude (about 0.8 at 5 px, 1.0 at 8 px, 2.4 at
    // 40 px, 2.63 from 200 px up), so the loop is closed on GetCursorPos after
    // every send and never open-loop.
    private const uint MouseMoveRelative = 0x0001; // MOUSEEVENTF_MOVE, no ABSOLUTE / VIRTUALDESK
    private const int RelMaxSendsCap = 24;
    private const int RelClampPx = 48;        // largest single send per axis, so a long move is a visible path
    // The predictor is the larger of what was learned and this floor: measured
    // gain rises with the send cadence (an isolated 48 px send moved ~88 px, the
    // next one ~113 px), so predicting from the last send alone overshoots and
    // makes the path double back. With the floor a step can only undershoot.
    private const double RelFirstGain = 2.5;
    private const double RelSmallGain = 1.0;  // floor for sends below 8 px (measured 1:1 within +-1 px; 1-2 px sends are attenuated)
    private const int RelBigPx = 8;           // from this send size on the gain is learned
    private const double RelSafety = 0.9;     // aim short of the residual, never past it
    private static NamedPipeServerStream client;

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X;
        public int Y;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort Vk;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public IntPtr Extra;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Union;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool PeekNamedPipe(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, IntPtr buffer, uint length, IntPtr read, out uint available, IntPtr left);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    private static string WindowClick(Dictionary<string, object> cmd)
    {
        IntPtr window = Hwnd(cmd);
        if (!IsWindow(window)) return Fail("window_not_found", "Window was not found.");
        int x = Int(cmd, "x", int.MinValue), y = Int(cmd, "y", int.MinValue);
        int button = Int(cmd, "button", -1);
        if (!InVirtualScreen(x, y, GetSystemMetrics(76), GetSystemMetrics(77),
            GetSystemMetrics(78), GetSystemMetrics(79)) || button < 0 || button > 2)
            return Fail("invalid_argument", "Invalid window click point or button.");
        NativePoint point = new NativePoint { X = x, Y = y };
        if (!HitsWindow(point, window))
            return Fail("target_missed", "The target window is covered or has moved. Take a new window screenshot.");
        if (HigherIntegrity(WindowFromPoint(point))) return ElevationDenied();
        if (ClientGone() || ChildSessionGuard(cmd) != null || !SetCursorPos(x, y) || Pos() != new Point(x, y))
            return Fail("input_refused", "The child desktop refused positioning for the window click.");

        uint down = button == 0 ? 0x0002u : button == 1 ? 0x0008u : 0x0020u;
        Input[] events = new Input[2];
        events[0].Union.Mouse.Flags = down;
        events[1].Union.Mouse.Flags = down << 1;
        if (ClientGone() || ChildSessionGuard(cmd) != null || !HitsWindow(point, window))
            return Fail("input_refused", "The click destination changed before delivery.");
        if (HigherIntegrity(WindowFromPoint(point))) return ElevationDenied();
        int size = Marshal.SizeOf(typeof(Input));
        uint sent = SendInput(2, events, size);
        if (sent == 2) return Ok(new Dictionary<string, object> { { "sent", sent } });
        if (sent == 1 && ChildSessionGuard(cmd) == null) SendInput(1, new[] { events[1] }, size);
        return Fail(sent == 0 ? "input_refused" : "input_partial", "The child desktop did not accept the complete window click.");
    }

    private static bool HitsWindow(NativePoint point, IntPtr window)
    {
        IntPtr hit = WindowFromPoint(point);
        IntPtr root = GetAncestor(window, GaRoot);
        return root != IntPtr.Zero && hit != IntPtr.Zero && GetAncestor(hit, GaRoot) == root;
    }

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint mapType);

    private static Input KeyEvent(int signedCode, bool unicode)
    {
        int code = Math.Abs(signedCode);
        Input input = new Input { Type = 1 };
        KeyboardInput key = new KeyboardInput();
        if (unicode)
        {
            key.Scan = (ushort)(code - 1);
            key.Flags = 4; // KEYEVENTF_UNICODE
        }
        else if (code == 0x12 || code == 0xA4 || code == 0xA5)
        {
            // Left Alt is scan 38; right Alt is its E0-prefixed counterpart.
            key.Scan = 0x38;
            key.Flags = code == 0xA5 ? 0x0009u : 0x0008u; // SCANCODE | EXTENDEDKEY
        }
        else
        {
            key.Vk = (ushort)code;
            if ((MapVirtualKey((uint)code, 4) & 0xFF00) == 0xE000) key.Flags = 1;
        }
        if (signedCode < 0) key.Flags |= 2; // KEYEVENTF_KEYUP
        input.Union.Keyboard = key;
        return input;
    }

    private static string WindowClass(IntPtr window)
    {
        StringBuilder cls = new StringBuilder(256);
        GetClassName(window, cls, cls.Capacity);
        return cls.ToString();
    }

    private static string Keyboard(Dictionary<string, object> cmd)
    {
        object raw;
        object[] events = cmd.TryGetValue("events", out raw) ? raw as object[] : null;
        bool unicode = cmd.TryGetValue("unicode", out raw) && raw is bool && (bool)raw;
        if (events == null || events.Length == 0 || events.Length > 16)
            return Fail("input_refused", "Invalid keyboard batch.");
        int max = unicode ? 65536 : 254;
        Input[] input = new Input[events.Length];
        for (int i = 0; i < events.Length; i++)
        {
            if (!(events[i] is int) || (int)events[i] == 0 || (int)events[i] < -max || (int)events[i] > max)
                return Fail("input_refused", "Invalid keyboard event.");
            input[i] = KeyEvent((int)events[i], unicode);
        }
        if (cmd.ContainsKey("focusHwnd"))
        {
            IntPtr foreground = GetForegroundWindow();
            uint pid;
            uint thread = GetWindowThreadProcessId(foreground, out pid);
            GuiThreadInfo gui = new GuiThreadInfo { Size = Marshal.SizeOf(typeof(GuiThreadInfo)) };
            if (Int(cmd, "helperPid", 0) != Process.GetCurrentProcess().Id ||
                foreground.ToInt64().ToString(CultureInfo.InvariantCulture) != Str(cmd, "foregroundHwnd") ||
                pid != Int(cmd, "foregroundPid", 0) || thread != Int(cmd, "foregroundThread", 0) ||
                !GetGUIThreadInfo(thread, ref gui) ||
                GetDlgCtrlID(gui.Focus) != Int(cmd, "focusCtrlId", 0) ||
                WindowClass(gui.Focus) != Str(cmd, "focusClass") ||
                gui.Focus.ToInt64().ToString(CultureInfo.InvariantCulture) != Str(cmd, "focusHwnd"))
                return Fail("focus_changed", "Child keyboard focus changed before delivery.");
        }
        if (ChildSessionGuard(cmd) != null || ClientGone())
            return Fail("input_refused", "The child session changed before keyboard delivery.");
        bool presses = Array.Exists(events, delegate(object code) { return (int)code > 0; });
        if (presses && HigherIntegrity(KeyboardTarget())) return ElevationDenied();
        if (presses && inputHealth.Degraded)
            return Fail("input_degraded", "Child relative input repeatedly failed cursor readback. Retry a Human move to check recovery, or reconnect the child session.");

        string token = Str(cmd, "pasteToken");
        if (token.Length > 0)
        {
            if (!PreparePaste(delegate { return PasteDestinationMatches(token); }, PasteClipboardCurrent,
                delegate { WriteClipboard(pasteText, 4); }))
                return Fail("paste_unverified", "The child clipboard or focus could not be confirmed before Ctrl+V.");
        }
        if (ChildSessionGuard(cmd) != null || ClientGone())
            return Fail("input_refused", "The child session changed before keyboard delivery.");
        if (token.Length > 0 && HigherIntegrity(KeyboardTarget())) return ElevationDenied();
        int size = Marshal.SizeOf(typeof(Input));
        uint sent = SendInput((uint)input.Length, input, size);
        if (token.Length > 0 && sent > 0) pasteSent = true;
        if (sent == input.Length) return Ok(new Dictionary<string, object> { { "sent", sent } });
        if (sent == 0) return Fail("input_refused", "The child desktop refused keyboard input.");

        // Release a partially accepted batch without repeating its presses.
        List<int> held = new List<int>();
        for (int i = 0; i < sent; i++)
        {
            int code = (int)events[i];
            if (code > 0) held.Add(code);
            else held.Remove(-code);
        }
        held.Reverse();
        Input[] releases = held.ConvertAll(delegate(int code) { return KeyEvent(-code, unicode); }).ToArray();
        if (releases.Length > 0 && ChildSessionGuard(cmd) == null)
            SendInput((uint)releases.Length, releases, size);
        return Fail("input_partial", "The child desktop accepted only part of the keyboard batch.");
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll")]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll")]
    private static extern bool GetTokenInformation(IntPtr token, int kind, IntPtr value, int size, out int needed);
    [DllImport("advapi32.dll")]
    private static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);
    [DllImport("advapi32.dll")]
    private static extern IntPtr GetSidSubAuthority(IntPtr sid, uint index);

    private static int IntegrityRid(IntPtr token)
    {
        const int tokenIntegrityLevel = 25;
        int bytes;
        GetTokenInformation(token, tokenIntegrityLevel, IntPtr.Zero, 0, out bytes);
        if (bytes <= 0) return -1;
        IntPtr buffer = Marshal.AllocHGlobal(bytes);
        try
        {
            if (!GetTokenInformation(token, tokenIntegrityLevel, buffer, bytes, out bytes)) return -1;
            IntPtr sid = Marshal.ReadIntPtr(buffer);
            int count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
            return count > 0 ? Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1))) : -1;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static bool IntegrityBlocks(int sender, int target)
    {
        return sender >= 0 && target > sender;
    }

    private static bool HigherIntegrity(IntPtr target)
    {
        if (target == IntPtr.Zero) return false;
        uint pid;
        GetWindowThreadProcessId(target, out pid);
        IntPtr process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process == IntPtr.Zero) return false;
        try
        {
            IntPtr token;
            if (!OpenProcessToken(process, 0x0008, out token)) return false;
            try
            {
                using (var identity = System.Security.Principal.WindowsIdentity.GetCurrent())
                    return IntegrityBlocks(IntegrityRid(identity.Token), IntegrityRid(token));
            }
            finally { CloseHandle(token); }
        }
        finally { CloseHandle(process); }
    }

    private static IntPtr KeyboardTarget()
    {
        IntPtr foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero) return foreground;
        uint pid;
        uint thread = GetWindowThreadProcessId(foreground, out pid);
        GuiThreadInfo gui = new GuiThreadInfo { Size = Marshal.SizeOf(typeof(GuiThreadInfo)) };
        return GetGUIThreadInfo(thread, ref gui) && gui.Focus != IntPtr.Zero ? gui.Focus : foreground;
    }

    private static string ElevationDenied()
    {
        return Json.Serialize(new Dictionary<string, object> {
            { "ok", false }, { "code", "input_elevation_denied" },
            { "message", "The target has a higher Windows integrity level than the child input helper." },
            { "hint", "For a click, use plain desktop x,y without hwnd to use the RDP mouse sink." }
        });
    }

    // ---- child clipboard ---------------------------------------------------------

    private static string pasteToken;
    private static string pasteText;
    private static string pasteBefore;
    private static bool pasteSent;
    private static IntPtr pasteWindow;
    private static AutomationElement pasteControl;
    private static uint pasteSequence;

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    // Readback can survive a sequence bump when RDP republishes the same
    // data. If the content differs, write once and check the original focus
    // again. A failed check must never cause a Ctrl+V or a key replay.
    private static bool PreparePaste(Func<bool> sameFocus, Func<bool> clipboardCurrent, Action rearm)
    {
        if (!sameFocus()) return false;
        if (!clipboardCurrent())
        {
            try { rearm(); }
            catch (InvalidOperationException) { return false; }
            if (!clipboardCurrent()) return false;
        }
        return sameFocus();
    }

    private static bool PasteClipboardCurrent()
    {
        return GetClipboardSequenceNumber() == pasteSequence || ClipboardMatchesPaste();
    }

    private static bool PasteDestinationMatches(string token)
    {
        if (token != pasteToken || pasteSent || GetForegroundWindow() != pasteWindow) return false;
        AutomationElement focus = Property(delegate { return AutomationElement.FocusedElement; }, null);
        return pasteControl == null || pasteControl.Equals(focus);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardData(uint format);
    [DllImport("kernel32.dll")]
    private static extern UIntPtr GlobalSize(IntPtr handle);

    private static bool ClipboardMatchesPaste()
    {
        if (!OpenClipboard(IntPtr.Zero)) return false;
        try
        {
            IntPtr data = GetClipboardData(ClipUnicodeFormat);
            if (data == IntPtr.Zero || GlobalSize(data).ToUInt64() < ((ulong)pasteText.Length + 1) * 2) return false;
            IntPtr view = GlobalLock(data);
            if (view == IntPtr.Zero) return false;
            try
            {
                return Marshal.ReadInt16(view, pasteText.Length * 2) == 0 &&
                    string.Equals(Marshal.PtrToStringUni(view, pasteText.Length), pasteText, StringComparison.Ordinal);
            }
            finally { GlobalUnlock(data); }
        }
        finally { CloseClipboard(); }
    }

    private static string ReadPasteValue(AutomationElement element)
    {
        if (element == null || Property(delegate { return element.Current.IsPassword; }, true)) return null;
        object pattern;
        if (element.TryGetCurrentPattern(ValuePattern.Pattern, out pattern))
            return ((ValuePattern)pattern).Current.Value;
        if (element.TryGetCurrentPattern(TextPattern.Pattern, out pattern))
            return ((TextPattern)pattern).DocumentRange.GetText(65536);
        return null;
    }

    private static bool PasteChanged(string before, string after, string text)
    {
        if (before == null || after == null || before == after) return false;
        text = text.Replace("\r\n", "\n");
        before = before.Replace("\r\n", "\n");
        after = after.Replace("\r\n", "\n");
        // An unchanged pre-existing occurrence is not evidence of insertion.
        int start = 0;
        while (start < before.Length && start < after.Length && before[start] == after[start]) start++;
        int oldEnd = before.Length, newEnd = after.Length;
        while (oldEnd > start && newEnd > start && before[oldEnd - 1] == after[newEnd - 1])
        {
            oldEnd--;
            newEnd--;
        }
        // A shared prefix/suffix may contain part of the newly inserted text.
        if (newEnd == start) return false;
        int match = after.IndexOf(text, Math.Max(0, start - text.Length + 1), StringComparison.Ordinal);
        return match >= 0 && match < newEnd;
    }

    private static string VerifyPaste(string token)
    {
        if (token == pasteToken && pasteSent && pasteBefore != null && GetForegroundWindow() == pasteWindow)
        {
            AutomationElement focus = Property(delegate { return AutomationElement.FocusedElement; }, null);
            string after = focus != null && focus.Equals(pasteControl)
                ? Property(delegate { return ReadPasteValue(focus); }, null) : null;
            if (PasteChanged(pasteBefore, after, pasteText))
            {
                pasteBefore = null;
                return Ok(new Dictionary<string, object> { { "verified", true } });
            }
        }
        return Fail("paste_unverified", "The focused control has not confirmed the paste.");
    }

    private const uint ClipUnicodeFormat = 13; // CF_UNICODETEXT
    private const uint ClipMoveable = 0x0002;  // GMEM_MOVEABLE

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr window);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint format, IntPtr data);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr handle);

    // Sets this session's clipboard to exactly `text` and answers only once it
    // is in place, so a paste the host sends next can never race an older
    // clipboard. The clipboard is briefly contended by design, so the open is
    // retried inside a small budget instead of failing on the first refusal.
    private static void WriteClipboard(string text, int attempts)
    {
        if (text.Length == 0)
        {
            throw new InvalidOperationException("empty text");
        }
        byte[] bytes = Encoding.Unicode.GetBytes(text);
        IntPtr allocated = GlobalAlloc(ClipMoveable, (UIntPtr)(bytes.Length + 2));
        if (allocated == IntPtr.Zero)
        {
            throw new InvalidOperationException("GlobalAlloc failed: " + Marshal.GetLastWin32Error());
        }
        IntPtr view = GlobalLock(allocated);
        if (view == IntPtr.Zero)
        {
            GlobalFree(allocated);
            throw new InvalidOperationException("GlobalLock failed: " + Marshal.GetLastWin32Error());
        }
        try
        {
            Marshal.Copy(bytes, 0, view, bytes.Length);
            Marshal.WriteInt16(view, bytes.Length, 0);
        }
        finally
        {
            GlobalUnlock(allocated);
        }
        // EmptyClipboard needs a real owner for SetClipboardData. This
        // window only exists while writing the eagerly rendered format.
        var owner = new System.Windows.Forms.NativeWindow();
        try
        {
            owner.CreateHandle(new System.Windows.Forms.CreateParams { Parent = new IntPtr(-3) });
        }
        catch
        {
            GlobalFree(allocated);
            throw;
        }
        bool opened = false;
        for (int attempt = 0; attempt < attempts && !opened; attempt++)
        {
            opened = OpenClipboard(owner.Handle);
            if (!opened) Thread.Sleep(25);
        }
        if (!opened)
        {
            GlobalFree(allocated);
            owner.DestroyHandle();
            throw new InvalidOperationException("OpenClipboard failed");
        }
        try
        {
            if (!EmptyClipboard()) throw new InvalidOperationException("EmptyClipboard failed: " + Marshal.GetLastWin32Error());
            if (SetClipboardData(ClipUnicodeFormat, allocated) == IntPtr.Zero)
            {
                throw new InvalidOperationException("SetClipboardData failed: " + Marshal.GetLastWin32Error());
            }
            allocated = IntPtr.Zero; // the clipboard owns the memory now
        }
        finally
        {
            pasteSequence = GetClipboardSequenceNumber();
            CloseClipboard();
            owner.DestroyHandle();
            if (allocated != IntPtr.Zero) GlobalFree(allocated);
        }
    }

    private static Dictionary<string, object> ClipSet(string text)
    {
        pasteToken = null;
        pasteWindow = GetForegroundWindow();
        pasteControl = Property(delegate { return AutomationElement.FocusedElement; }, null);
        pasteBefore = Property(delegate { return ReadPasteValue(pasteControl); }, null);
        WriteClipboard(text, 20);
        Dictionary<string, object> result = new Dictionary<string, object>();
        pasteSent = false;
        pasteToken = Guid.NewGuid().ToString("N");
        pasteText = text;
        result["token"] = pasteToken;
        result["length"] = text.Length;
        return result;
    }

    // True when the host went away or signalled on the pipe: stop moving.
    private static bool ClientGone()
    {
        try
        {
            uint available;
            if (!PeekNamedPipe(client.SafePipeHandle, IntPtr.Zero, 0, IntPtr.Zero, out available, IntPtr.Zero))
            {
                return true;
            }
            return available > 0;
        }
        catch (Exception)
        {
            return true;
        }
    }

    private static Point Pos()
    {
        Point point;
        if (!GetCursorPos(out point))
        {
            throw new InvalidOperationException("GetCursorPos failed");
        }
        return point;
    }

    private static int Sign(int value)
    {
        return value > 0 ? 1 : (value < 0 ? -1 : 0);
    }

    private static int Clamp(int value, int limit)
    {
        return value > limit ? limit : (value < -limit ? -limit : value);
    }

    private static double Distance(int dx, int dy)
    {
        return Math.Sqrt((double)dx * dx + (double)dy * dy);
    }

    // Sends a whole-number step, at least 1 px on an axis that still has a residual.
    private static int StepSize(double residualOverGain, int residual, int clamp)
    {
        if (residual == 0)
        {
            return 0;
        }
        int size = (int)Math.Round(residualOverGain);
        if (size == 0)
        {
            size = Sign(residual);
        }
        return Clamp(size, clamp);
    }

    [DllImport("user32.dll")]
    private static extern bool GetClipCursor(out Rect bounds);

    private static readonly InputHealth inputHealth = new InputHealth();

    // Observe only requested moves. Status remains read-only. A clipped or
    // sub-threshold nudge is inconclusive and cannot trigger the detector.
    private static bool CanProbeMove(Point before, int sx, int sy)
    {
        Rect clip;
        if (!GetClipCursor(out clip)) return false;
        int left = GetSystemMetrics(76), top = GetSystemMetrics(77);
        return ProbeMoveFits(before, sx, sy, Rectangle.FromLTRB(clip.Left, clip.Top, clip.Right, clip.Bottom)) &&
            ProbeMoveFits(before, sx, sy, new Rectangle(left, top, GetSystemMetrics(78), GetSystemMetrics(79)));
    }

    private static bool ProbeMoveFits(Point before, int sx, int sy, Rectangle bounds)
    {
        // Keep both the requested step and acceleration margin on-screen.
        return Math.Max(Math.Abs(sx), Math.Abs(sy)) >= 8 &&
            bounds.Contains(before) && bounds.Contains(before.X + sx * 4, before.Y + sy * 4);
    }

    private sealed class InputHealth
    {
        private int stalls;
        private long lastSampleMs;
        private string reason;
        private int error;
        private const int MaxGapMs = 30000;

        public bool Degraded { get { return stalls >= 2; } }

        public void Record(bool advanced, bool eligible, bool accepted, int nativeError, long now)
        {
            if (advanced)
            {
                stalls = 0;
                lastSampleMs = now;
                reason = "cursor_advanced";
                error = 0;
            }
            else if (eligible)
            {
                if (!Degraded && now - lastSampleMs > MaxGapMs) stalls = 0;
                stalls = Math.Min(2, stalls + 1);
                lastSampleMs = now;
                reason = accepted ? "accepted_without_cursor_motion" : "sendinput_rejected";
                error = nativeError;
            }
        }

        public Dictionary<string, object> Report(long now)
        {
            return new Dictionary<string, object> {
                { "state", Degraded ? "input_degraded" : stalls > 0 ? "suspect" :
                    reason == null ? "unknown" : "responsive" },
                { "reason", reason },
                { "consecutiveStalls", stalls },
                { "sampleAgeMs", reason == null ? (object)null : Math.Max(0, now - lastSampleMs) },
                { "win32Error", error }
            };
        }
    }

    private static readonly Stopwatch healthClock = Stopwatch.StartNew();

    // One bounded relative move from the real cursor by (dx,dy). Stops on
    // convergence (Euclidean residual <= tolerancePx), on a send that moved
    // nothing, on the send cap, or when the host disconnects/signals. Every
    // position is read back; the result reports what really happened.
    private static Dictionary<string, object> RelMove(Dictionary<string, object> cmd)
    {
        int dx = Convert.ToInt32(cmd.ContainsKey("dx") ? cmd["dx"] : 0);
        int dy = Convert.ToInt32(cmd.ContainsKey("dy") ? cmd["dy"] : 0);
        int maxSends = Math.Max(1, Math.Min(RelMaxSendsCap, Int(cmd, "maxSends", RelMaxSendsCap)));
        int tolerance = Math.Max(0, Math.Min(4, Int(cmd, "tolerancePx", 2)));
        int stepMs = Math.Max(0, Math.Min(200, Int(cmd, "stepMs", 20)));
        Point start = Pos();
        long tx = (long)start.X + dx;
        long ty = (long)start.Y + dy;
        double gainX = RelFirstGain;
        double gainY = RelFirstGain;
        double smallX = RelSmallGain;
        double smallY = RelSmallGain;
        int sends = 0;
        string reason = "max_sends";
        List<object> path = new List<object>();
        Point p = start;
        for (int i = 0; i < maxSends; i++)
        {
            int ex = (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, tx - p.X));
            int ey = (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, ty - p.Y));
            if (Distance(ex, ey) <= tolerance)
            {
                reason = "converged";
                break;
            }
            if (ClientGone())
            {
                reason = "aborted";
                break;
            }
            int sx, sy;
            if (Math.Abs((long)ex) >= RelBigPx || Math.Abs((long)ey) >= RelBigPx)
            {
                sx = StepSize(ex / gainX * RelSafety, ex, RelClampPx);
                sy = StepSize(ey / gainY * RelSafety, ey, RelClampPx);
            }
            else
            {
                sx = StepSize(ex / smallX, ex, RelClampPx);
                sy = StepSize(ey / smallY, ey, RelClampPx);
            }
            Point before = p;
            bool eligible = CanProbeMove(before, sx, sy);
            Input[] input = new Input[1];
            input[0].Type = 0;
            input[0].Union.Mouse.X = sx;
            input[0].Union.Mouse.Y = sy;
            input[0].Union.Mouse.Flags = MouseMoveRelative;
            uint accepted = SendInput(1, input, Marshal.SizeOf(typeof(Input)));
            sends++;
            Dictionary<string, object> hop = new Dictionary<string, object>();
            hop["sentX"] = sx;
            hop["sentY"] = sy;
            if (accepted != 1)
            {
                int nativeError = Marshal.GetLastWin32Error();
                hop["error"] = nativeError;
                hop["x"] = before.X;
                hop["y"] = before.Y;
                path.Add(hop);
                inputHealth.Record(false, eligible, false, nativeError, healthClock.ElapsedMilliseconds);
                reason = "no_progress";
                break;
            }
            if (stepMs > 0)
            {
                Thread.Sleep(stepMs);
            }
            p = Pos();
            hop["x"] = p.X;
            hop["y"] = p.Y;
            path.Add(hop);
            inputHealth.Record(p != before, eligible, true, 0, healthClock.ElapsedMilliseconds);
            int movedX = p.X - before.X;
            int movedY = p.Y - before.Y;
            if (Math.Abs(sx) >= RelBigPx && movedX != 0) gainX = Math.Max(gainX, Math.Min(4.0, (double)movedX / sx));
            if (Math.Abs(sy) >= RelBigPx && movedY != 0) gainY = Math.Max(gainY, Math.Min(4.0, (double)movedY / sy));
            if (p.X == before.X && p.Y == before.Y)
            {
                reason = "no_progress";
                break;
            }
            // Smaller sends have their own gain; learn it only from a send that moved.
            if (Math.Abs(sx) < RelBigPx && movedX != 0) smallX = Math.Max(smallX, Math.Min(3.0, (double)movedX / sx));
            if (Math.Abs(sy) < RelBigPx && movedY != 0) smallY = Math.Max(smallY, Math.Min(3.0, (double)movedY / sy));
        }
        Point end = Pos();
        Dictionary<string, object> startAt = new Dictionary<string, object>();
        startAt["x"] = start.X;
        startAt["y"] = start.Y;
        Dictionary<string, object> endAt = new Dictionary<string, object>();
        endAt["x"] = end.X;
        endAt["y"] = end.Y;
        Dictionary<string, object> residual = new Dictionary<string, object>();
        residual["dx"] = tx - end.X;
        residual["dy"] = ty - end.Y;
        double errorPx = Distance((int)Math.Max(int.MinValue, Math.Min(int.MaxValue, tx - end.X)), (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, ty - end.Y)));
        Dictionary<string, object> target = new Dictionary<string, object>();
        target["x"] = tx;
        target["y"] = ty;
        Dictionary<string, object> result = new Dictionary<string, object>();
        result["start"] = startAt;
        result["end"] = endAt;
        result["target"] = target;
        result["residual"] = residual;
        result["errorPx"] = Math.Round(errorPx, 3);
        // The flag is computed from the final readback, not from where the loop stopped.
        result["converged"] = errorPx <= tolerance;
        result["sends"] = sends;
        result["stopReason"] = reason;
        result["inputHealth"] = inputHealth.Report(healthClock.ElapsedMilliseconds);
        result["path"] = path;
        result["sessionId"] = Process.GetCurrentProcess().SessionId;
        result["pid"] = Process.GetCurrentProcess().Id;
        return result;
    }

    private static List<object> Windows()
    {
        List<object> list = new List<object>();
        EnumWindows(delegate(IntPtr hwnd, IntPtr param)
        {
            if (!IsWindowVisible(hwnd) || list.Count >= 40)
            {
                return true;
            }
            Rect rect;
            if (!GetWindowRect(hwnd, out rect))
            {
                return true;
            }
            rect = VisibleFrame(hwnd, rect);
            int w = rect.Right - rect.Left;
            int h = rect.Bottom - rect.Top;
            if (w < 40 || h < 40)
            {
                return true;
            }
            StringBuilder title = new StringBuilder(512);
            GetWindowText(hwnd, title, title.Capacity);
            StringBuilder cls = new StringBuilder(256);
            GetClassName(hwnd, cls, cls.Capacity);
            if (title.Length == 0 && cls.ToString() == "Progman")
            {
                return true;
            }
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            string process = "";
            try
            {
                process = Process.GetProcessById((int)pid).ProcessName;
            }
            catch (ArgumentException)
            {
            }
            Dictionary<string, object> item = new Dictionary<string, object>();
            item["hwnd"] = hwnd.ToInt64();
            item["title"] = title.ToString();
            item["class"] = cls.ToString();
            item["pid"] = pid;
            item["process"] = process;
            item["x"] = rect.Left;
            item["y"] = rect.Top;
            item["w"] = w;
            item["h"] = h;
            list.Add(item);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private static Dictionary<string, object> RectOf(IntPtr hwnd)
    {
        Rect rect;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out rect))
        {
            throw new InvalidOperationException("window not found");
        }
        rect = VisibleFrame(hwnd, rect);
        Dictionary<string, object> item = new Dictionary<string, object>();
        item["hwnd"] = hwnd.ToInt64();
        item["x"] = rect.Left;
        item["y"] = rect.Top;
        item["w"] = rect.Right - rect.Left;
        item["h"] = rect.Bottom - rect.Top;
        return item;
    }

    private static string CaptureFailed(string hint)
    {
        return Json.Serialize(new Dictionary<string, object>
        {
            { "ok", false }, { "code", "capture_failed" },
            { "message", "Window capture failed." }, { "hint", hint }
        });
    }

    private static string Tree(Dictionary<string, object> cmd)
    {
        IntPtr hwnd;
        bool gone;
        string scopeError = FindScope(cmd, out hwnd, out gone);
        if (scopeError != null) return Fail("invalid_arguments", scopeError);
        if (gone) return Fail("window_not_found", "Window was not found.");
        if (hwnd == IntPtr.Zero)
        {
            hwnd = GetForegroundWindow();
        }
        if (!IsWindow(hwnd)) return Fail("window_not_found", "Window was not found.");
        AutomationElement root = Property(delegate { return AutomationElement.FromHandle(hwnd); }, null);
        if (root == null) return Fail("tree_walk_failed", "UI Automation could not read the root element.");
        int depth = Int(cmd, "depth", 3);
        if (depth < 1)
        {
            depth = 1;
        }
        if (depth > 6)
        {
            depth = 6;
        }
        nodes = 0;
        treeFallbacks = 0;
        bool incomplete = false;
        Dictionary<string, object> tree = Walk(root, depth, ref incomplete);
        List<object> children = (List<object>)tree["children"];
        if (PaneShell(children)) AppendTreeFallback(root, children, ref incomplete, true);
        tree["hwnd"] = hwnd.ToInt64();
        tree["truncated"] = incomplete || nodes >= MaxNodes;
        return Ok(tree);
    }

    private static Dictionary<string, object> Walk(AutomationElement element, int depth, ref bool incomplete)
    {
        nodes++;
        Dictionary<string, object> node = new Dictionary<string, object>();
        node["name"] = Property(delegate { return element.Current.Name; }, "") ?? "";
        ControlType type = Property(delegate { return element.Current.ControlType; }, null);
        if (type == null) incomplete = true;
        node["type"] = type == null ? "" : type.ProgrammaticName;
        node["id"] = Property(delegate { return element.Current.AutomationId; }, "") ?? "";
        node["class"] = Property(delegate { return element.Current.ClassName; }, "") ?? "";
        PutBounds(node, element);
        List<object> children = new List<object>();
        if (depth > 0 && nodes < MaxNodes)
        {
            AutomationElementCollection found = Property(
                delegate { return element.FindAll(TreeScope.Children, Condition.TrueCondition); }, null);
            if (found == null)
            {
                incomplete = true;
            }
            else
            {
                for (int i = 0; i < found.Count && nodes < MaxNodes; i++)
                {
                    AutomationElement child = Property(delegate { return found[i]; }, null);
                    if (child == null)
                    {
                        incomplete = true;
                        continue;
                    }
                    children.Add(Walk(child, depth - 1, ref incomplete));
                }
            }
        }
        if (depth > 0 && type == ControlType.Pane && PaneShell(children))
            AppendTreeFallback(element, children, ref incomplete);
        node["children"] = children;
        return node;
    }

    private static bool PaneShell(List<object> children)
    {
        foreach (Dictionary<string, object> child in children)
        {
            if (!Equals(child["type"], ControlType.Pane.ProgrammaticName) ||
                !PaneShell((List<object>)child["children"])) return false;
        }
        return true;
    }

    // Descendant queries can cross some Chromium provider boundaries that
    // repeated child queries cannot. Recovered controls are flat leaves
    // because this query does not establish their parent chain.
    private static void AppendTreeFallback(AutomationElement element, List<object> children, ref bool incomplete, bool root = false)
    {
        if (nodes >= MaxNodes) return;
        if (!root && ++treeFallbacks > 8)
        {
            incomplete = true;
            return;
        }
        AutomationElementCollection found = Property(delegate
        {
            return element.FindAll(TreeScope.Descendants,
                new NotCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Pane)));
        }, null);
        if (found == null)
        {
            incomplete = true;
            return;
        }
        for (int i = 0; i < found.Count && i < MaxNodes && nodes < MaxNodes; i++)
        {
            AutomationElement child = Property(delegate { return found[i]; }, null);
            if (child == null)
            {
                incomplete = true;
                continue;
            }
            Dictionary<string, object> recovered = Walk(child, 0, ref incomplete);
            recovered["recoveredDescendant"] = true;
            children.Add(recovered);
        }
        if (found.Count > MaxNodes) incomplete = true;
    }

    // ---- shared UIA element dict --------------------------------------------------
    // One element dict shape for element_at and find. Every property read goes
    // through Property so a dying provider cannot throw out of the caller:
    // unreadable fields fall back, and an element whose ControlType cannot even
    // be read counts as dead - the caller answers found:false instead of failing.

    private static T Property<T>(Func<T> read, T fallback)
    {
        try
        {
            return read();
        }
        catch (ElementNotAvailableException)
        {
            return fallback;
        }
        catch (COMException)
        {
            return fallback;
        }
        catch (InvalidOperationException)
        {
            return fallback;
        }
        catch (NullReferenceException)
        {
            // Managed UIA can throw while decoding a provider's element or property.
            return fallback;
        }
    }

    private static void PutTruncated(Dictionary<string, object> item, string key, string value)
    {
        if (value == null)
        {
            value = "";
        }
        if (value.Length > MaxFieldChars)
        {
            item[key] = value.Substring(0, MaxFieldChars);
            item[key + "Truncated"] = true;
            return;
        }
        item[key] = value;
    }

    private static void PutBounds(Dictionary<string, object> item, AutomationElement element)
    {
        System.Windows.Rect bounds = Property(delegate { return element.Current.BoundingRectangle; }, System.Windows.Rect.Empty);
        if (bounds.IsEmpty || !ValidCoordinate(bounds.X) || !ValidCoordinate(bounds.Y)
            || !ValidCoordinate(bounds.Width) || !ValidCoordinate(bounds.Height))
        {
            return;
        }
        item["x"] = (int)bounds.X;
        item["y"] = (int)bounds.Y;
        item["w"] = (int)bounds.Width;
        item["h"] = (int)bounds.Height;
    }

    private static bool ValidCoordinate(double value)
    {
        return value > int.MinValue && value <= int.MaxValue;
    }

    private static Dictionary<string, object> ElementDict(AutomationElement element)
    {
        ControlType type = Property(delegate { return element.Current.ControlType; }, null);
        if (type == null)
        {
            return null;
        }
        Dictionary<string, object> item = new Dictionary<string, object>();
        // ProgrammaticName is the exact vocabulary cua_tree prints (Walk's "type").
        PutTruncated(item, "controlType", Property(delegate { return type.ProgrammaticName; }, null));
        PutTruncated(item, "name", Property(delegate { return element.Current.Name; }, null));
        PutTruncated(item, "automationId", Property(delegate { return element.Current.AutomationId; }, null));
        PutTruncated(item, "class", Property(delegate { return element.Current.ClassName; }, null));
        PutBounds(item, element);
        item["enabled"] = Property(delegate { return element.Current.IsEnabled; }, false);
        item["offscreen"] = Property(delegate { return element.Current.IsOffscreen; }, false);
        item["focused"] = Property(delegate { return element.Current.HasKeyboardFocus; }, false);
        return item;
    }

    // The UIA root element is the desktop itself: a point on empty wallpaper can
    // resolve to it and then counts as not found, because the hwnd/title/class of
    // the owning top-level window in the reply is the whole answer.
    private static bool IsRootElement(AutomationElement element)
    {
        try
        {
            return element.Equals(AutomationElement.RootElement);
        }
        catch (Exception)
        {
            return false;
        }
    }

    // A point on empty wallpaper resolves to one of the shell's own surfaces:
    // the program manager window itself, its host view, or the desktop icon
    // list view that spans the whole virtual screen. That is "no element" -
    // the top-level hwnd/title/class in the reply is the whole answer. A point
    // ON a desktop icon resolves to the icon item inside that list and still
    // counts as found.
    private static bool IsShellSurfaceElement(AutomationElement element, string cls)
    {
        if (cls != "Progman" && cls != "WorkerW")
        {
            return false;
        }
        string elementClass = Property(delegate { return element.Current.ClassName; }, null);
        return elementClass == "Progman" || elementClass == "WorkerW" || elementClass == "SHELLDLL_DefView" || elementClass == "SysListView32";
    }

    // Capture cores, shared by shot/screenshot and hash. Each returns a fresh
    // 24bpp bitmap the caller owns (and must dispose) plus the source rectangle.
    private static Bitmap CaptureWindow(IntPtr hwnd, out Rectangle rect)
    {
        Rect native;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out native))
        {
            throw new InvalidOperationException("window not found");
        }
        int w = native.Right - native.Left;
        int h = native.Bottom - native.Top;
        if (w < 1 || h < 1)
        {
            throw new InvalidOperationException("window has no size");
        }
        Rect visible = VisibleFrame(hwnd, native);
        rect = new Rectangle(visible.Left, visible.Top, visible.Right - visible.Left, visible.Bottom - visible.Top);
        // Native pixels only: the process is DPI aware, so GetWindowRect is already physical size.
        // Nothing is written to disk; the PNG travels as base64 inside the reply.
        Bitmap bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        try
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                IntPtr dc = g.GetHdc();
                bool printed = false;
                try
                {
                    // PW_RENDERFULLCONTENT (2) first, plain client+nonclient paint as the fallback.
                    printed = PrintWindow(hwnd, dc, 2) || PrintWindow(hwnd, dc, 0);
                }
                finally
                {
                    g.ReleaseHdc(dc);
                }
                if (!printed)
                {
                    throw new InvalidOperationException("PrintWindow failed for window " + hwnd.ToInt64());
                }
            }
            Rectangle crop = new Rectangle(rect.Left - native.Left, rect.Top - native.Top, rect.Width, rect.Height);
            if (crop.X == 0 && crop.Y == 0 && crop.Width == w && crop.Height == h) return bmp;
            Bitmap cropped = bmp.Clone(crop, PixelFormat.Format24bppRgb);
            bmp.Dispose();
            return cropped;
        }
        catch (Exception)
        {
            bmp.Dispose();
            throw;
        }
    }

    private static Bitmap CaptureDesktop(out Rectangle rect)
    {
        int x = GetSystemMetrics(76);
        int y = GetSystemMetrics(77);
        int w = GetSystemMetrics(78);
        int h = GetSystemMetrics(79);
        if (w < 1 || h < 1)
        {
            throw new InvalidOperationException("desktop has no size");
        }
        rect = new Rectangle(x, y, w, h);
        Bitmap bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        try
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                // CopyFromScreen reads this session's own input desktop, so it can only ever show the child session.
                g.CopyFromScreen(x, y, 0, 0, new Size(w, h), CopyPixelOperation.SourceCopy);
            }
            return bmp;
        }
        catch (Exception)
        {
            bmp.Dispose();
            throw;
        }
    }

    private static Dictionary<string, object> Shot(IntPtr hwnd)
    {
        Rectangle rect;
        using (Bitmap bmp = CaptureWindow(hwnd, out rect))
        {
            StringBuilder title = new StringBuilder(512);
            GetWindowText(hwnd, title, title.Capacity);
            StringBuilder cls = new StringBuilder(256);
            GetClassName(hwnd, cls, cls.Capacity);
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            Dictionary<string, object> result = ImageResult(bmp);
            result["scope"] = "window";
            result["hwnd"] = hwnd.ToInt64();
            result["title"] = title.ToString();
            result["class"] = cls.ToString();
            result["pid"] = pid;
            result["windowX"] = rect.Left;
            result["windowY"] = rect.Top;
            result["windowW"] = rect.Width;
            result["windowH"] = rect.Height;
            return result;
        }
    }

    private static Dictionary<string, object> Screenshot()
    {
        Rectangle rect;
        using (Bitmap bmp = CaptureDesktop(out rect))
        {
            Dictionary<string, object> result = ImageResult(bmp);
            result["scope"] = "desktop";
            result["desktopWidth"] = rect.Width;
            result["desktopHeight"] = rect.Height;
            result["x"] = rect.X;
            result["y"] = rect.Y;
            return result;
        }
    }

    private static Dictionary<string, object> Cursor()
    {
        Point point = new Point();
        if (!GetCursorPos(out point))
        {
            throw new InvalidOperationException("GetCursorPos failed");
        }
        CursorInfo info = new CursorInfo();
        info.Size = Marshal.SizeOf(typeof(CursorInfo));
        if (!GetCursorInfo(ref info))
        {
            throw new InvalidOperationException("GetCursorInfo failed");
        }
        // The focus identity of THIS session, read-only: the foreground window
        // with its process and thread, and the control that really has
        // keyboard focus (GetGUIThreadInfo.hwndFocus of that thread) with its
        // class and control id. The host captures all of it when a human
        // action starts and stops the action when any part changes, so a
        // move from edit box A to edit box B inside one window is seen.
        // focusResolved is true only when a focused control distinct from
        // the top-level window exists; the host refuses to act without it.
        IntPtr foreground = GetForegroundWindow();
        uint foregroundPid = 0;
        uint foregroundThread = 0;
        bool foregroundKnown = foreground != IntPtr.Zero;
        if (foregroundKnown)
        {
            foregroundThread = GetWindowThreadProcessId(foreground, out foregroundPid);
            if (foregroundThread == 0)
            {
                throw new InvalidOperationException("GetWindowThreadProcessId failed for the foreground window");
            }
        }
        IntPtr focus = IntPtr.Zero;
        string focusClass = "";
        int focusCtrlId = 0;
        bool guiRead = foregroundKnown;
        if (guiRead)
        {
            GuiThreadInfo gui = new GuiThreadInfo();
            gui.Size = Marshal.SizeOf(typeof(GuiThreadInfo));
            guiRead = GetGUIThreadInfo(foregroundThread, ref gui);
            if (guiRead)
            {
                focus = gui.Focus;
                if (focus != IntPtr.Zero)
                {
                    StringBuilder cls = new StringBuilder(256);
                    GetClassName(focus, cls, cls.Capacity);
                    focusClass = cls.ToString();
                    focusCtrlId = GetDlgCtrlID(focus);
                }
            }
        }
        Dictionary<string, object> item = new Dictionary<string, object>();
        item["x"] = point.X;
        item["y"] = point.Y;
        item["visible"] = (info.Flags & 1) != 0;
        item["sessionId"] = Process.GetCurrentProcess().SessionId;
        item["pid"] = Process.GetCurrentProcess().Id;
        item["foregroundHwnd"] = foreground.ToInt64();
        item["foregroundPid"] = foregroundPid;
        item["foregroundThread"] = foregroundThread;
        item["foregroundKnown"] = foregroundKnown;
        item["focusHwnd"] = focus.ToInt64();
        item["focusClass"] = focusClass;
        item["focusCtrlId"] = focusCtrlId;
        item["inputHealth"] = inputHealth.Report(healthClock.ElapsedMilliseconds);
        item["focusQuerySucceeded"] = guiRead;
        item["focusResolved"] = guiRead && focus != IntPtr.Zero && focus != foreground;
        return item;
    }

    // ---- element_at ---------------------------------------------------------------
    // What sits under one screen point: the UIA element, plus the top-level
    // window that owns the pixel. The point lives in the virtual-screen space
    // Screenshot uses - SM_XVIRTUALSCREEN.. can start negative with a monitor
    // left of the primary, so origin 0,0 is never assumed. A point outside it is
    // invalid_point, never uia_error.
    private static bool InVirtualScreen(int x, int y, int left, int top, int width, int height)
    {
        return x >= left && x < (long)left + width && y >= top && y < (long)top + height;
    }

    private static string ElementAt(Dictionary<string, object> cmd)
    {
        object xValue;
        object yValue;
        if (!cmd.TryGetValue("x", out xValue) || xValue == null || !cmd.TryGetValue("y", out yValue) || yValue == null)
        {
            return Fail("invalid_point", "x and y are required");
        }
        int x;
        int y;
        try
        {
            x = Convert.ToInt32(xValue);
            y = Convert.ToInt32(yValue);
        }
        catch (Exception)
        {
            return Fail("invalid_point", "x and y must be integers");
        }
        int virtualX = GetSystemMetrics(76);
        int virtualY = GetSystemMetrics(77);
        int virtualW = GetSystemMetrics(78);
        int virtualH = GetSystemMetrics(79);
        if (!InVirtualScreen(x, y, virtualX, virtualY, virtualW, virtualH))
        {
            return Fail("invalid_point", "point " + x + "," + y + " outside virtual screen " + virtualX + "," + virtualY + " " + virtualW + "x" + virtualH);
        }
        NativePoint native;
        native.X = x;
        native.Y = y;
        IntPtr hwnd = WindowFromPoint(native);
        if (hwnd != IntPtr.Zero)
        {
            hwnd = GetAncestor(hwnd, GaRoot);
        }
        string title = "";
        string cls = "";
        if (hwnd != IntPtr.Zero)
        {
            StringBuilder windowTitle = new StringBuilder(512);
            GetWindowText(hwnd, windowTitle, windowTitle.Capacity);
            title = windowTitle.ToString();
            StringBuilder windowClass = new StringBuilder(256);
            GetClassName(hwnd, windowClass, windowClass.Capacity);
            cls = windowClass.ToString();
        }
        Dictionary<string, object> result = new Dictionary<string, object>();
        result["found"] = false;
        result["x"] = x;
        result["y"] = y;
        result["desktopWidth"] = virtualW;
        result["desktopHeight"] = virtualH;
        result["hwnd"] = hwnd.ToInt64();
        result["title"] = title;
        result["class"] = cls;
        AutomationElement element = null;
        try
        {
            element = AutomationElement.FromPoint(new System.Windows.Point(x, y));
        }
        catch (Exception)
        {
            // A provider that cannot resolve the point is a quirk, not a
            // failure: the window part of the answer stands on its own.
            element = null;
        }
        if (element != null && !IsRootElement(element) && !IsShellSurfaceElement(element, cls))
        {
            Dictionary<string, object> item = ElementDict(element);
            if (item != null)
            {
                result["found"] = true;
                result["element"] = item;
            }
        }
        return Ok(result);
    }

    // ---- find / hash ----------------------------------------------------------------
    // find locates one element (or one top-level window), hash fingerprints the
    // raw pixels of a window or the whole virtual screen. Both are read-only and
    // both resolve the same scope: an explicit hwnd (>0) wins, then a window by
    // title substring, else the desktop. A window that has disappeared answers
    // ok:true {"found":false,"reason":"scope_window_gone"} - never uia_error.

    private static string FindCmd(Dictionary<string, object> cmd)
    {
        string windowTitle = Str(cmd, "windowTitle");
        if (windowTitle.Length > 0)
        {
            return FindWindowResult(windowTitle);
        }
        IntPtr scope;
        bool gone;
        string scopeError = FindScope(cmd, out scope, out gone);
        if (scopeError != null)
        {
            return Fail("invalid_arguments", scopeError);
        }
        if (gone)
        {
            return Ok(GoneResult());
        }
        AutomationElement root = scope == IntPtr.Zero ? AutomationElement.RootElement : AutomationElement.FromHandle(scope);
        string text = Str(cmd, "text");
        string automationId = Str(cmd, "automationId");
        string name = Str(cmd, "name");
        string controlTypeName = Str(cmd, "controlType");
        ControlType controlType = null;
        if (controlTypeName.Length > 0)
        {
            controlType = LookupControlType(controlTypeName);
            if (controlType == null)
            {
                return Fail("invalid_arguments", "unknown controlType: " + controlTypeName);
            }
        }
        if (text.Length == 0 && automationId.Length == 0 && name.Length == 0 && controlTypeName.Length == 0)
        {
            return Fail("invalid_arguments", "no search field given: need windowTitle, text, automationId, name or controlType");
        }
        // Managed UIA has no element-level TextProperty, so "text" and "name"
        // both match the Name string (an element's visible text IS its Name);
        // giving both means the Name must contain both needles. And there is no
        // PropertyConditionFlags.Contains: its IgnoreCase proved to be an exact
        // case-fold on this build, so the substring match is done by a bounded
        // manual walk (same node ceiling as Tree) and controlType by numeric id.
        int visited = 0;
        AutomationElement hit = FindMatch(root, text, automationId, name, controlType, ref visited);
        Dictionary<string, object> result = new Dictionary<string, object>();
        Dictionary<string, object> element = hit == null ? null : ElementDict(hit);
        if (element == null)
        {
            result["found"] = false;
            return Ok(result);
        }
        result["found"] = true;
        result["element"] = element;
        return Ok(result);
    }

    // Depth-first over the scope subtree, capped at MaxNodes like Tree/Walk so a
    // huge document cannot run away. Returns the first element matching every
    // requested field, or null when the walk found nothing (or the provider
    // died mid-walk, which counts as a miss, not a failure).
    private static AutomationElement FindMatch(AutomationElement element, string text, string automationId, string name, ControlType controlType, ref int visited)
    {
        if (visited >= MaxNodes)
        {
            return null;
        }
        visited++;
        if (MatchesSearch(element, text, automationId, name, controlType))
        {
            return element;
        }
        AutomationElementCollection children = null;
        try
        {
            children = element.FindAll(TreeScope.Children, Condition.TrueCondition);
        }
        catch (ElementNotAvailableException)
        {
        }
        if (children == null)
        {
            return null;
        }
        foreach (AutomationElement child in children)
        {
            AutomationElement hit = FindMatch(child, text, automationId, name, controlType, ref visited);
            if (hit != null)
            {
                return hit;
            }
        }
        return null;
    }

    private static bool MatchesSearch(AutomationElement element, string text, string automationId, string name, ControlType controlType)
    {
        if (controlType != null)
        {
            // Exact: ControlType is not a string, and its instances are canon
            // singletons, so the numeric id decides.
            ControlType actual = Property(delegate { return element.Current.ControlType; }, null);
            if (actual == null || actual.Id != controlType.Id)
            {
                return false;
            }
        }
        if (text.Length > 0 && !ContainsFold(Property(delegate { return element.Current.Name; }, null), text))
        {
            return false;
        }
        if (name.Length > 0 && !ContainsFold(Property(delegate { return element.Current.Name; }, null), name))
        {
            return false;
        }
        if (automationId.Length > 0 && !ContainsFold(Property(delegate { return element.Current.AutomationId; }, null), automationId))
        {
            return false;
        }
        return true;
    }

    private static bool ContainsFold(string value, string needle)
    {
        return value != null && value.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    // find shape {windowTitle}: the top-level window itself is the answer, no UIA walk.
    private static string FindWindowResult(string windowTitle)
    {
        IntPtr hwnd;
        if (!TryFindByTitle(windowTitle, out hwnd))
        {
            return Ok(new Dictionary<string, object> { { "found", false } });
        }
        Rect rect;
        if (!GetWindowRect(hwnd, out rect))
        {
            return Ok(new Dictionary<string, object> { { "found", false } });
        }
        StringBuilder title = new StringBuilder(512);
        GetWindowText(hwnd, title, title.Capacity);
        StringBuilder cls = new StringBuilder(256);
        GetClassName(hwnd, cls, cls.Capacity);
        Dictionary<string, object> window = new Dictionary<string, object>();
        window["hwnd"] = hwnd.ToInt64();
        window["x"] = rect.Left;
        window["y"] = rect.Top;
        window["w"] = rect.Right - rect.Left;
        window["h"] = rect.Bottom - rect.Top;
        window["title"] = title.ToString();
        window["class"] = cls.ToString();
        Dictionary<string, object> result = new Dictionary<string, object>();
        result["found"] = true;
        result["window"] = window;
        return Ok(result);
    }

    // Scope for find and hash: hwnd (>0) wins over title; neither means the
    // desktop / root element. Returns a Fail message when the hwnd field is
    // malformed, else null; gone is set when the scope window (given by hwnd
    // or found by title) is no longer there.
    private static string FindScope(Dictionary<string, object> cmd, out IntPtr hwnd, out bool gone)
    {
        hwnd = IntPtr.Zero;
        gone = false;
        object value;
        if (cmd.TryGetValue("hwnd", out value) && value != null)
        {
            long raw;
            if (!long.TryParse(Convert.ToString(value), NumberStyles.Integer, CultureInfo.InvariantCulture, out raw) || raw <= 0)
            {
                return "hwnd must be a positive integer";
            }
            hwnd = new IntPtr(raw);
            // Plan D11: a scope window that is already gone must read as
            // scope_window_gone, not surface later as a fatal uia_error
            // (FromHandle / PrintWindow would throw on a dead hwnd).
            if (!IsWindow(hwnd))
            {
                hwnd = IntPtr.Zero;
                gone = true;
            }
            return null;
        }
        string title = Str(cmd, "title");
        if (title.Length == 0)
        {
            return null;
        }
        if (!TryFindByTitle(title, out hwnd))
        {
            hwnd = IntPtr.Zero;
            gone = true;
        }
        return null;
    }

    private static Dictionary<string, object> GoneResult()
    {
        Dictionary<string, object> result = new Dictionary<string, object>();
        result["found"] = false;
        result["reason"] = "scope_window_gone";
        return result;
    }

    // Accepts "Button", "ControlType_Button" and "ControlType.Button" alike;
    // anything else is unknown and the caller refuses the command.
    private static ControlType LookupControlType(string value)
    {
        string name = value.Trim();
        if (name.StartsWith("ControlType_", StringComparison.Ordinal))
        {
            name = name.Substring("ControlType_".Length);
        }
        if (name.StartsWith("ControlType.", StringComparison.Ordinal))
        {
            name = name.Substring("ControlType.".Length);
        }
        ControlType type;
        if (ControlTypes.TryGetValue(name, out type))
        {
            return type;
        }
        return null;
    }

    private static Dictionary<string, ControlType> BuildControlTypes()
    {
        ControlType[] all = new ControlType[]
        {
            ControlType.Button, ControlType.Calendar, ControlType.CheckBox, ControlType.ComboBox,
            ControlType.Custom, ControlType.DataGrid, ControlType.DataItem, ControlType.Document,
            ControlType.Edit, ControlType.Group, ControlType.Header, ControlType.HeaderItem,
            ControlType.Hyperlink, ControlType.Image, ControlType.List, ControlType.ListItem,
            ControlType.Menu, ControlType.MenuBar, ControlType.MenuItem, ControlType.Pane,
            ControlType.ProgressBar, ControlType.RadioButton, ControlType.ScrollBar, ControlType.Separator,
            ControlType.Slider, ControlType.Spinner, ControlType.SplitButton, ControlType.StatusBar,
            ControlType.Tab, ControlType.TabItem, ControlType.Table, ControlType.Text,
            ControlType.Thumb, ControlType.TitleBar, ControlType.ToolBar, ControlType.ToolTip,
            ControlType.Tree, ControlType.TreeItem, ControlType.Window
        };
        Dictionary<string, ControlType> map = new Dictionary<string, ControlType>(StringComparer.Ordinal);
        foreach (ControlType type in all)
        {
            string name = type.ProgrammaticName;
            if (name.StartsWith("ControlType.", StringComparison.Ordinal))
            {
                name = name.Substring("ControlType.".Length);
            }
            else if (name.StartsWith("ControlType_", StringComparison.Ordinal))
            {
                name = name.Substring("ControlType_".Length);
            }
            map[name] = type;
        }
        return map;
    }

    private static string HashCmd(Dictionary<string, object> cmd)
    {
        IntPtr hwnd;
        bool gone;
        string scopeError = FindScope(cmd, out hwnd, out gone);
        if (scopeError != null)
        {
            return Fail("invalid_arguments", scopeError);
        }
        if (gone)
        {
            return Ok(GoneResult());
        }
        bool desktop = hwnd == IntPtr.Zero;
        Rectangle rect;
        Bitmap bmp;
        if (desktop)
        {
            bmp = CaptureDesktop(out rect);
        }
        else
        {
            bmp = CaptureWindow(hwnd, out rect);
        }
        string hash;
        try
        {
            hash = HashPixels(bmp);
        }
        finally
        {
            bmp.Dispose();
        }
        Dictionary<string, object> result = new Dictionary<string, object>();
        result["hash"] = hash;
        result["w"] = rect.Width;
        result["h"] = rect.Height;
        result["scope"] = desktop ? "desktop" : "window";
        result["x"] = rect.X;
        result["y"] = rect.Y;
        if (desktop)
        {
            result["desktopWidth"] = rect.Width;
            result["desktopHeight"] = rect.Height;
        }
        else
        {
            result["hwnd"] = hwnd.ToInt64();
        }
        return Ok(result);
    }

    // SHA256 over the raw 24bpp pixel rows - by construction, never via PNG
    // encoding, so identical pixels hash identically no matter what an encoder
    // would do. The bitmap data is unlocked again on every path.
    private static string HashPixels(Bitmap bmp)
    {
        BitmapData data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            if (data.Stride < 1)
            {
                throw new InvalidOperationException("unexpected negative stride " + data.Stride);
            }
            long total = (long)data.Stride * bmp.Height;
            if (total > int.MaxValue)
            {
                throw new InvalidOperationException("capture too large to hash (" + total + " bytes)");
            }
            byte[] pixels = new byte[total];
            Marshal.Copy(data.Scan0, pixels, 0, (int)total);
            using (SHA256 sha = SHA256.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(pixels)).Replace("-", "").ToLowerInvariant();
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    private static Dictionary<string, object> ImageResult(Bitmap bmp)
    {
        byte[] png;
        using (MemoryStream stream = new MemoryStream())
        {
            bmp.Save(stream, ImageFormat.Png);
            png = stream.ToArray();
        }
        if ((png.Length + 2) / 3 * 4 > MaxBase64)
        {
            throw new InvalidOperationException("capture too large to return (" + png.Length + " byte png)");
        }
        Dictionary<string, object> result = new Dictionary<string, object>();
        result["data"] = Convert.ToBase64String(png);
        result["mimeType"] = "image/png";
        result["width"] = bmp.Width;
        result["height"] = bmp.Height;
        return result;
    }

    // Returns null when this process is the helper inside a real WTS child session, else the reason it is not.
    // Never trusts the caller's say-so alone: the active console session is rejected even when expectedSession matches it,
    // and an UNKNOWN console session id fails closed as well (session-identity.cs holds the rule).
    private static string ChildSessionGuard(Dictionary<string, object> cmd)
    {
        int own = Process.GetCurrentProcess().SessionId;
        uint console = WTSGetActiveConsoleSessionId();
        string expected = Str(cmd, "expectedSession");
        bool expectedGiven = expected.Length > 0;
        uint want = 0;
        if (expectedGiven && !uint.TryParse(expected.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out want))
        {
            return "expectedSession is not a session id: " + expected;
        }
        string problem = SessionIdentity.Problem(own, console, console != SessionIdentity.None, expectedGiven, want);
        return problem == null ? null : "helper " + problem;
    }

    private static void EnableDpiAwareness()
    {
        // Must run before any window call so sizes are physical pixels, not DPI-virtualised ones.
        try
        {
            if (SetProcessDpiAwarenessContext(new IntPtr(-4)))
            {
                return;
            }
        }
        catch (EntryPointNotFoundException)
        {
        }
        try
        {
            if (SetProcessDpiAwareness(2) >= 0)
            {
                return;
            }
        }
        catch (EntryPointNotFoundException)
        {
        }
        try
        {
            SetProcessDPIAware();
        }
        catch (EntryPointNotFoundException)
        {
        }
    }

    private static IntPtr Hwnd(Dictionary<string, object> cmd)
    {
        object value;
        if (cmd.TryGetValue("hwnd", out value) && value != null)
        {
            long raw = Convert.ToInt64(value);
            if (raw != 0)
            {
                return new IntPtr(raw);
            }
        }
        string title = Str(cmd, "title");
        if (title.Length == 0)
        {
            return IntPtr.Zero;
        }
        IntPtr found;
        TryFindByTitle(title, out found);
        return found;
    }

    // First top-level window whose title contains the needle, case-insensitively.
    // No visibility or size filter; the same first-match enumeration order Hwnd
    // has always used.
    private static bool TryFindByTitle(string title, out IntPtr hwnd)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows(delegate(IntPtr window, IntPtr param)
        {
            StringBuilder text = new StringBuilder(512);
            GetWindowText(window, text, text.Capacity);
            if (text.ToString().IndexOf(title, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                found = window;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        hwnd = found;
        return found != IntPtr.Zero;
    }

    private static string Str(Dictionary<string, object> cmd, string key)
    {
        object value;
        if (!cmd.TryGetValue(key, out value) || value == null)
        {
            return "";
        }
        return Convert.ToString(value);
    }

    private static int Int(Dictionary<string, object> cmd, string key, int fallback)
    {
        object value;
        if (!cmd.TryGetValue(key, out value) || value == null)
        {
            return fallback;
        }
        return Convert.ToInt32(value);
    }

    private static string Ok(object payload)
    {
        Dictionary<string, object> root = new Dictionary<string, object>();
        root["ok"] = true;
        root["result"] = payload;
        return Json.Serialize(root);
    }

    private static string Fail(string code, string message)
    {
        Dictionary<string, object> root = new Dictionary<string, object>();
        root["ok"] = false;
        root["code"] = code;
        root["message"] = message;
        return Json.Serialize(root);
    }
}
