using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

internal static class LaunchProbe
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenDuplicate = 0x0002;
    private const uint TokenQuery = 0x0008;
    private const uint TokenAssignPrimary = 0x0001;
    private const uint CreateUnicodeEnvironment = 0x00000400;
    private const uint CreateNoWindow = 0x08000000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attr, int level, int type, out IntPtr dup);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool CreateEnvironmentBlock(out IntPtr env, IntPtr token, bool inherit);

    [DllImport("userenv.dll")]
    private static extern bool DestroyEnvironmentBlock(IntPtr env);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessAsUser(IntPtr token, string app, string cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string dir, ref StartupInfo si, out ProcessInfo pi);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);

    private struct StartupInfo
    {
        public int cb;
        public string reserved;
        public string desktop;
        public string title;
        public int x, y, xs, ys, xc, yc, fill, flags;
        public short show, reserved2;
        public IntPtr reserved3, stdin, stdout, stderr;
    }

    private struct ProcessInfo
    {
        public IntPtr process;
        public IntPtr thread;
        public int pid;
        public int tid;
    }

    private static int Main()
    {
        Process source = null;
        foreach (Process p in Process.GetProcessesByName("explorer"))
        {
            if (p.SessionId != Process.GetCurrentProcess().SessionId)
            {
                source = p;
                break;
            }
        }
        if (source == null)
        {
            Console.WriteLine("no foreign explorer");
            return 1;
        }
        Console.WriteLine("explorer pid=" + source.Id + " session=" + source.SessionId);
        IntPtr proc = OpenProcess(ProcessQueryLimitedInformation, false, source.Id);
        Console.WriteLine("OpenProcess " + proc + " err=" + Marshal.GetLastWin32Error());
        IntPtr token;
        bool opened = OpenProcessToken(proc, TokenDuplicate | TokenQuery, out token);
        Console.WriteLine("OpenProcessToken " + opened + " err=" + Marshal.GetLastWin32Error());
        IntPtr dup;
        bool duped = DuplicateTokenEx(token, TokenAssignPrimary | TokenDuplicate | TokenQuery, IntPtr.Zero, 2, 1, out dup);
        Console.WriteLine("DuplicateTokenEx " + duped + " err=" + Marshal.GetLastWin32Error());
        IntPtr env;
        bool envOk = CreateEnvironmentBlock(out env, dup, false);
        Console.WriteLine("env " + envOk + " err=" + Marshal.GetLastWin32Error());
        StartupInfo si = new StartupInfo();
        si.cb = Marshal.SizeOf(typeof(StartupInfo));
        si.desktop = "winsta0\\default";
        ProcessInfo pi;
        string cmd = "cmd.exe /c echo pip-helper-ok > \"%LOCALAPPDATA%\\omo-pip\\launch-probe.txt\"";
        bool created = CreateProcessAsUser(dup, null, cmd, IntPtr.Zero, IntPtr.Zero, false, CreateUnicodeEnvironment | CreateNoWindow, env, null, ref si, out pi);
        Console.WriteLine("CreateProcessAsUser " + created + " err=" + Marshal.GetLastWin32Error() + " pid=" + pi.pid);
        if (env != IntPtr.Zero)
        {
            DestroyEnvironmentBlock(env);
        }
        return created ? 0 : 2;
    }
}
