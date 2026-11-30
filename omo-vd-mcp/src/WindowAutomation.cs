using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace OmoVirtualDesktopMcp
{
    public sealed class WindowOperationResult
    {
        public bool Success;
        public string Code;
        public string Message;
        public IntPtr Target;
        public string Value;

        internal static WindowOperationResult Ok(
            string message,
            IntPtr target,
            string value)
        {
            WindowOperationResult result = new WindowOperationResult();
            result.Success = true;
            result.Code = "ok";
            result.Message = message;
            result.Target = target;
            result.Value = value;
            return result;
        }

        internal static WindowOperationResult Fail(string code, string message)
        {
            WindowOperationResult result = new WindowOperationResult();
            result.Success = false;
            result.Code = code;
            result.Message = message;
            result.Target = IntPtr.Zero;
            result.Value = "";
            return result;
        }
    }

    public sealed class IsolationSpawnResult
    {
        public WindowOperationResult Operation;
        public Process Process;
        public IntPtr Window;
        public IntPtr ForegroundBefore;
        public IntPtr ForegroundBeforeMove;
        public IntPtr ForegroundAfterRestore;
        public bool HiddenAtSpawn;
        public bool ForegroundStableBeforeMove;
    }

    public static class WindowAutomation
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX;
            public int dwY;
            public int dwXSize;
            public int dwYSize;
            public int dwXCountChars;
            public int dwYCountChars;
            public int dwFillAttribute;
            public int dwFlags;
            public short wShowWindow;
            public short cbReserved2;
            public IntPtr lpReserved2;
            public IntPtr hStdInput;
            public IntPtr hStdOutput;
            public IntPtr hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess;
            public IntPtr hThread;
            public int dwProcessId;
            public int dwThreadId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr value);

        private const int StartfUseShowWindow = 0x1;
        private const short SwMinimize = 6;
        private const int SwRestore = 9;
        private const uint WmChar = 0x0102;
        private const uint WmGetText = 0x000D;
        private const uint WmSetText = 0x000C;
        private const uint WmLButtonDown = 0x0201;
        private const uint WmLButtonUp = 0x0202;
        private const uint WmRButtonDown = 0x0204;
        private const uint WmRButtonUp = 0x0205;
        private const uint WmMouseWheel = 0x020A;
        private const uint WmKeyDown = 0x0100;
        private const uint WmKeyUp = 0x0101;
        private const uint WmSysCommand = 0x0112;
        private const int ScRestore = 0xF120;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcess(
            string application,
            StringBuilder command,
            IntPtr processAttributes,
            IntPtr threadAttributes,
            bool inheritHandles,
            int flags,
            IntPtr environment,
            string currentDirectory,
            ref STARTUPINFO startup,
            out PROCESS_INFORMATION processInformation);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hwnd, uint command);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hwnd, int command);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(
            IntPtr hwnd,
            IntPtr insertAfter,
            int x,
            int y,
            int width,
            int height,
            uint flags);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr value);

        [DllImport("user32.dll")]
        private static extern bool EnumChildWindows(
            IntPtr parent,
            EnumWindowsProc callback,
            IntPtr value);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(
            IntPtr hwnd,
            StringBuilder className,
            int maximum);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(
            IntPtr hwnd,
            out int processId);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

        [DllImport("user32.dll")]
        private static extern bool ScreenToClient(IntPtr hwnd, ref POINT point);

        [DllImport("user32.dll")]
        private static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);

        [DllImport("user32.dll")]
        private static extern IntPtr ChildWindowFromPoint(IntPtr parent, POINT point);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(
            IntPtr hwnd,
            uint message,
            IntPtr wParam,
            IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(
            IntPtr hwnd,
            uint message,
            IntPtr wParam,
            StringBuilder lParam);

        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);

        public static IsolationSpawnResult SpawnOnAgentDesktop(
            string executable,
            string arguments,
            string currentDirectory,
            int timeoutMilliseconds)
        {
            IsolationSpawnResult result = new IsolationSpawnResult();
            PROCESS_INFORMATION information = new PROCESS_INFORMATION();
            try
            {
                if (!File.Exists(executable))
                {
                    result.Operation = WindowOperationResult.Fail(
                        "executable_not_found", "The executable does not exist.");
                    return result;
                }

                VirtualDesktopBinding binding = VirtualDesktopService.Ensure();
                result.ForegroundBefore = GetForegroundWindow();
                STARTUPINFO startup = new STARTUPINFO();
                startup.cb = Marshal.SizeOf(typeof(STARTUPINFO));
                startup.dwFlags = StartfUseShowWindow;
                startup.wShowWindow = SwMinimize;
                string commandText = "\"" + executable + "\"";
                if (!String.IsNullOrEmpty(arguments))
                {
                    commandText += " " + arguments;
                }
                StringBuilder command = new StringBuilder(commandText);
                bool created = CreateProcess(
                    executable,
                    command,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    false,
                    0,
                    IntPtr.Zero,
                    currentDirectory,
                    ref startup,
                    out information);
                if (!created)
                {
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }

                result.Process = Process.GetProcessById(information.dwProcessId);
                result.Window = WaitForTopWindow(
                    information.dwProcessId, timeoutMilliseconds);
                if (result.Window == IntPtr.Zero)
                {
                    result.Operation = WindowOperationResult.Fail(
                        "window_timeout", "The process did not create a top-level window.");
                    return result;
                }

                result.HiddenAtSpawn =
                    IsIconic(result.Window) || !IsWindowVisible(result.Window);
                result.ForegroundBeforeMove = GetForegroundWindow();
                result.ForegroundStableBeforeMove =
                    result.ForegroundBeforeMove == result.ForegroundBefore;
                if (!result.HiddenAtSpawn || !result.ForegroundStableBeforeMove)
                {
                    result.Operation = WindowOperationResult.Fail(
                        "isolation_failed",
                        "The process was visible or changed foreground before its move.");
                    return result;
                }

                VirtualDesktopService.MoveWindow(
                    result.Window, binding.DesktopGuid);
                RestoreWindow(result.Window);
                if (IsIconic(result.Window))
                {
                    result.Operation = WindowOperationResult.Fail(
                        "restore_failed",
                        "The moved window remained minimized after SW_RESTORE.");
                    return result;
                }
                RefreshRestoredLayout(result.Window);
                result.ForegroundAfterRestore = GetForegroundWindow();
                result.Operation = WindowOperationResult.Ok(
                    "Process moved to omo-agent and restored.",
                    result.Window,
                    binding.DesktopGuid.ToString("D"));
                return result;
            }
            catch (Exception error)
            {
                result.Operation = WindowOperationResult.Fail(
                    "spawn_failed",
                    error.GetType().Name + ": " + error.Message);
                return result;
            }
            finally
            {
                if (information.hThread != IntPtr.Zero)
                {
                    CloseHandle(information.hThread);
                }
                if (information.hProcess != IntPtr.Zero)
                {
                    CloseHandle(information.hProcess);
                }
            }
        }

        public static WindowOperationResult CapturePng(IntPtr hwnd, string path)
        {
            try
            {
                if (!IsWindow(hwnd))
                {
                    return WindowOperationResult.Fail(
                        "invalid_window", "The window handle is closed or invalid.");
                }
                RECT rect;
                if (!GetWindowRect(hwnd, out rect))
                {
                    return WindowOperationResult.Fail(
                        "window_rect_failed", "GetWindowRect failed.");
                }
                int width = rect.Right - rect.Left;
                int height = rect.Bottom - rect.Top;
                if (width <= 0 || height <= 0)
                {
                    return WindowOperationResult.Fail(
                        "invalid_dimensions", "The window has no drawable area.");
                }

                using (Bitmap bitmap = new Bitmap(width, height))
                using (Graphics graphics = Graphics.FromImage(bitmap))
                {
                    IntPtr dc = graphics.GetHdc();
                    bool printed;
                    try
                    {
                        printed = PrintWindow(hwnd, dc, 2);
                    }
                    finally
                    {
                        graphics.ReleaseHdc(dc);
                    }
                    if (!printed)
                    {
                        return WindowOperationResult.Fail(
                            "print_window_failed", "PrintWindow returned false.");
                    }
                    if (IsBlank(bitmap))
                    {
                        return WindowOperationResult.Fail(
                            "blank_frame", "Captured pixels have near-zero variance.");
                    }
                    string parent = Path.GetDirectoryName(path);
                    if (!String.IsNullOrEmpty(parent))
                    {
                        Directory.CreateDirectory(parent);
                    }
                    bitmap.Save(path, ImageFormat.Png);
                }
                return WindowOperationResult.Ok(
                    "PNG captured.", hwnd, path);
            }
            catch (Exception error)
            {
                return WindowOperationResult.Fail(
                    "capture_failed",
                    error.GetType().Name + ": " + error.Message);
            }
        }

        public static WindowOperationResult TypeText(IntPtr edit, string text)
        {
            return TypeText(edit, text, false);
        }

        public static WindowOperationResult TypeText(
            IntPtr edit,
            string text,
            bool clear)
        {
            try
            {
                if (!IsWindow(edit))
                {
                    return WindowOperationResult.Fail(
                        "invalid_window", "The edit handle is closed or invalid.");
                }
                if (clear)
                {
                    SendMessage(
                        edit, WmSetText, IntPtr.Zero, new StringBuilder(text));
                }
                int index;
                for (index = clear ? text.Length : 0;
                    index < text.Length;
                    index++)
                {
                    if (!PostMessage(
                        edit, WmChar, (IntPtr)text[index], IntPtr.Zero))
                    {
                        return WindowOperationResult.Fail(
                            "post_failed", "WM_CHAR could not be posted.");
                    }
                }
                Thread.Sleep(100);
                StringBuilder value = new StringBuilder(4096);
                SendMessage(
                    edit, WmGetText, (IntPtr)value.Capacity, value);
                return WindowOperationResult.Ok(
                    "WM_CHAR posted and WM_GETTEXT read back.",
                    edit,
                    value.ToString());
            }
            catch (Exception error)
            {
                return WindowOperationResult.Fail(
                    "type_failed",
                    error.GetType().Name + ": " + error.Message);
            }
        }

        public static WindowOperationResult Click(
            IntPtr parent,
            int clientX,
            int clientY)
        {
            return Click(parent, clientX, clientY, "left");
        }

        public static WindowOperationResult Click(
            IntPtr parent,
            int clientX,
            int clientY,
            string button)
        {
            try
            {
                if (!IsWindow(parent))
                {
                    return WindowOperationResult.Fail(
                        "invalid_window", "The parent handle is closed or invalid.");
                }
                POINT parentPoint = new POINT();
                parentPoint.X = clientX;
                parentPoint.Y = clientY;
                IntPtr child = ChildWindowFromPoint(parent, parentPoint);
                if (child == IntPtr.Zero || child == parent)
                {
                    return WindowOperationResult.Fail(
                        "child_not_found", "No child window exists at the point.");
                }
                POINT screenPoint = parentPoint;
                if (!ClientToScreen(parent, ref screenPoint) ||
                    !ScreenToClient(child, ref screenPoint))
                {
                    return WindowOperationResult.Fail(
                        "coordinate_failed", "Could not map coordinates to the child.");
                }
                IntPtr packed = MakeLParam(screenPoint.X, screenPoint.Y);
                bool right = String.Equals(
                    button, "right", StringComparison.OrdinalIgnoreCase);
                uint downMessage = right ? WmRButtonDown : WmLButtonDown;
                uint upMessage = right ? WmRButtonUp : WmLButtonUp;
                bool down = PostMessage(
                    child, downMessage, (IntPtr)(right ? 2 : 1), packed);
                bool up = PostMessage(
                    child, upMessage, IntPtr.Zero, packed);
                if (!down || !up)
                {
                    return WindowOperationResult.Fail(
                        "post_failed", "The click messages could not be posted.");
                }
                return WindowOperationResult.Ok(
                    "Click posted to hit-tested child.", child, "");
            }
            catch (Exception error)
            {
                return WindowOperationResult.Fail(
                    "click_failed",
                    error.GetType().Name + ": " + error.Message);
            }
        }

        public static WindowOperationResult Wheel(
            IntPtr hwnd,
            int clientX,
            int clientY,
            int delta)
        {
            if (!IsWindow(hwnd))
            {
                return WindowOperationResult.Fail(
                    "invalid_window", "The window handle is closed or invalid.");
            }
            POINT point = new POINT();
            point.X = clientX;
            point.Y = clientY;
            if (!ClientToScreen(hwnd, ref point))
            {
                return WindowOperationResult.Fail(
                    "coordinate_failed", "ClientToScreen failed.");
            }
            int wheel = unchecked(delta << 16);
            bool posted = PostMessage(
                hwnd,
                WmMouseWheel,
                (IntPtr)wheel,
                MakeLParam(point.X, point.Y));
            return posted
                ? WindowOperationResult.Ok("Wheel posted.", hwnd, delta.ToString())
                : WindowOperationResult.Fail("post_failed", "Wheel could not be posted.");
        }

        public static WindowOperationResult KeyWithModifiers(
            IntPtr hwnd,
            int virtualKey,
            bool control,
            bool shift)
        {
            return KeyWithModifiers(hwnd, virtualKey, control, false, shift);
        }

        public static WindowOperationResult KeyWithModifiers(
            IntPtr hwnd,
            int virtualKey,
            bool control,
            bool alt,
            bool shift)
        {
            if (!IsWindow(hwnd))
            {
                return WindowOperationResult.Fail(
                    "invalid_window", "The window handle is closed or invalid.");
            }
            bool success = true;
            if (control)
            {
                success = PostMessage(
                    hwnd, WmKeyDown, (IntPtr)0x11, IntPtr.Zero) && success;
            }
            if (alt)
            {
                success = PostMessage(
                    hwnd, WmKeyDown, (IntPtr)0x12, IntPtr.Zero) && success;
            }
            if (shift)
            {
                success = PostMessage(
                    hwnd, WmKeyDown, (IntPtr)0x10, IntPtr.Zero) && success;
            }
            success = PostMessage(
                hwnd, WmKeyDown, (IntPtr)virtualKey, IntPtr.Zero) && success;
            success = PostMessage(
                hwnd, WmKeyUp, (IntPtr)virtualKey, IntPtr.Zero) && success;
            if (shift)
            {
                success = PostMessage(
                    hwnd, WmKeyUp, (IntPtr)0x10, IntPtr.Zero) && success;
            }
            if (alt)
            {
                success = PostMessage(
                    hwnd, WmKeyUp, (IntPtr)0x12, IntPtr.Zero) && success;
            }
            if (control)
            {
                success = PostMessage(
                    hwnd, WmKeyUp, (IntPtr)0x11, IntPtr.Zero) && success;
            }
            return success
                ? WindowOperationResult.Ok(
                    "Key sequence posted.", hwnd, virtualKey.ToString())
                : WindowOperationResult.Fail(
                    "post_failed", "One or more key messages could not be posted.");
        }

        public static IntPtr FindTopWindow(int processId)
        {
            return WaitForTopWindow(processId, 1000);
        }

        public static IntPtr FindEditControl(IntPtr parent)
        {
            IntPtr found = IntPtr.Zero;
            EnumChildWindows(parent, delegate(IntPtr hwnd, IntPtr unused)
            {
                StringBuilder className = new StringBuilder(256);
                GetClassName(hwnd, className, className.Capacity);
                if (className.ToString().IndexOf(
                    "EDIT", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    found = hwnd;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        private static IntPtr WaitForTopWindow(int processId, int timeoutMilliseconds)
        {
            Stopwatch watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < timeoutMilliseconds)
            {
                IntPtr found = IntPtr.Zero;
                EnumWindows(delegate(IntPtr hwnd, IntPtr unused)
                {
                    int owner;
                    GetWindowThreadProcessId(hwnd, out owner);
                    if (owner == processId &&
                        IsWindowVisible(hwnd) &&
                        GetWindow(hwnd, 4) == IntPtr.Zero)
                    {
                        found = hwnd;
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);
                if (found != IntPtr.Zero)
                {
                    return found;
                }
                Thread.Sleep(50);
            }
            return IntPtr.Zero;
        }

        private static void RestoreWindow(IntPtr hwnd)
        {
            int attempt;
            Thread.Sleep(200);
            for (attempt = 0; attempt < 10; attempt++)
            {
                ShowWindow(hwnd, SwRestore);
                PostMessage(
                    hwnd, WmSysCommand, (IntPtr)ScRestore, IntPtr.Zero);
                Thread.Sleep(100);
                if (!IsIconic(hwnd))
                {
                    return;
                }
            }
        }

        private static void RefreshRestoredLayout(IntPtr hwnd)
        {
            RECT rect;
            if (GetWindowRect(hwnd, out rect))
            {
                SetWindowPos(
                    hwnd,
                    IntPtr.Zero,
                    rect.Left,
                    rect.Top,
                    rect.Right - rect.Left,
                    rect.Bottom - rect.Top,
                    0x0020 | 0x0004 | 0x0010);
                Thread.Sleep(100);
            }
        }

        private static bool IsBlank(Bitmap bitmap)
        {
            int minimum = 255;
            int maximum = 0;
            int x;
            int y;
            int xStep = Math.Max(1, bitmap.Width / 24);
            int yStep = Math.Max(1, bitmap.Height / 24);
            for (y = 0; y < bitmap.Height; y += yStep)
            {
                for (x = 0; x < bitmap.Width; x += xStep)
                {
                    Color pixel = bitmap.GetPixel(x, y);
                    int luminance =
                        (pixel.R * 299 + pixel.G * 587 + pixel.B * 114) / 1000;
                    minimum = Math.Min(minimum, luminance);
                    maximum = Math.Max(maximum, luminance);
                }
            }
            return maximum - minimum < 4;
        }

        private static IntPtr MakeLParam(int low, int high)
        {
            return (IntPtr)((high << 16) | (low & 0xffff));
        }
    }
}
