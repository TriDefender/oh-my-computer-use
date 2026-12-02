using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

internal static class LaunchProbe2
{
    private const uint ProcessCreateProcess = 0x0080;
    private const uint ExtendedStartupinfoPresent = 0x00080000;
    private const uint CreateNoWindow = 0x08000000;
    private const int ParentAttribute = 0x00020000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, ref IntPtr value, IntPtr size, IntPtr prev, IntPtr ret);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern void DeleteProcThreadAttributeList(IntPtr list);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcess(string app, string cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string dir, ref StartupInfoEx si, out ProcessInfo pi);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int cb;
        public IntPtr reserved;
        public IntPtr desktop;
        public IntPtr title;
        public int x, y, xsize, ysize, xcount, ycount, fill, flags;
        public short showWindow, reserved2;
        public IntPtr reserved3, stdin, stdout, stderr;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfoEx
    {
        public StartupInfo startup;
        public IntPtr attributeList;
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
        IntPtr parent = OpenProcess(ProcessCreateProcess, false, source.Id);
        Console.WriteLine("parent " + parent + " err=" + Marshal.GetLastWin32Error() + " pid=" + source.Id + " session=" + source.SessionId);
        if (parent == IntPtr.Zero)
        {
            return 2;
        }
        IntPtr size = IntPtr.Zero;
        InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
        IntPtr list = Marshal.AllocHGlobal(size);
        if (!InitializeProcThreadAttributeList(list, 1, 0, ref size))
        {
            Console.WriteLine("init attr err=" + Marshal.GetLastWin32Error());
            return 3;
        }
        if (!UpdateProcThreadAttribute(list, 0, (IntPtr)ParentAttribute, ref parent, (IntPtr)IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
        {
            Console.WriteLine("update attr err=" + Marshal.GetLastWin32Error());
            return 4;
        }
        StartupInfoEx si = new StartupInfoEx();
        si.startup.cb = Marshal.SizeOf(typeof(StartupInfoEx));
        si.attributeList = list;
        ProcessInfo pi;
        string cmd = "cmd.exe /c echo parent-ok>" + Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + "\\omo-pip\\launch-probe2.txt & ping -n 12 127.0.0.1 >nul";
        bool ok = CreateProcess(null, cmd, IntPtr.Zero, IntPtr.Zero, false, ExtendedStartupinfoPresent | CreateNoWindow, IntPtr.Zero, null, ref si, out pi);
        Console.WriteLine("create " + ok + " err=" + Marshal.GetLastWin32Error() + " pid=" + pi.pid);
        DeleteProcThreadAttributeList(list);
        if (!ok)
        {
            return 5;
        }
        Console.WriteLine("created pid=" + pi.pid);
        return 0;
    }
}
