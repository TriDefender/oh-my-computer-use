using System;
using System.IO;
using System.Runtime.InteropServices;

internal static class EnableChild
{
    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSEnableChildSessions(bool enable);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSIsChildSessionsEnabled(out bool enabled);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSGetChildSessionId(out uint sessionId);

    private static int Main()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "omo-pip");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "child-session.txt");
        bool enabled;
        WTSIsChildSessionsEnabled(out enabled);
        bool ok = WTSEnableChildSessions(true);
        int err = Marshal.GetLastWin32Error();
        WTSIsChildSessionsEnabled(out enabled);
        uint sid = 0;
        bool got = WTSGetChildSessionId(out sid);
        int err2 = Marshal.GetLastWin32Error();
        string text = "enable_ok=" + ok + "\r\nenable_err=" + err + "\r\nenabled=" + enabled + "\r\ngot_sid=" + got + "\r\nsid=" + sid + "\r\nsid_err=" + err2 + "\r\n";
        File.WriteAllText(path, text);
        Console.Write(text);
        return ok || enabled ? 0 : 1;
    }
}
