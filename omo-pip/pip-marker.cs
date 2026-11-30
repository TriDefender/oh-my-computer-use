using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

// omo-pip-marker.exe — session startup silencer.
//
// A fresh child session inherits the console profile's startup noise: the
// shared HKCU makes Run keys and Startup folders fire in every session that
// logs on as the same user. Explorer decides per session via the volatile
// markers under HKCU\...\Explorer\SessionInfo\<sid>: on its own
// create-or-open of StartupHasBeenRun / RunStuffHasBeenRun, disposition
// REG_CREATED_NEW_KEY means "fresh session" and starts startup processing,
// while REG_OPENED_EXISTING_KEY skips it for this session alone.
//
// The host launches this helper right at startup, before it connects. We
// poll the session list and write those volatile markers the moment the
// child-session object exists — before authentication, before the shell,
// before the delayed startup pass — so explorer reads "already processed"
// and nothing auto-starts in the sandbox. Nothing is killed; the console
// session (a different sid) is untouched. Known residue: logon-trigger
// scheduled tasks are spawned by the Task Scheduler service, not explorer,
// and still run.
//
// A volatile subkey cannot be created by full path under a volatile parent
// (ERROR_BAD_PATHNAME); children must be created through the open parent
// handle, exactly as explorer does.
internal static class PipMarker
{
    private static readonly UIntPtr HKCU_ROOT = new UIntPtr(0x80000001u);
    private const uint REG_OPTION_VOLATILE = 0x00000001;
    private const uint KEY_WRITE_ACCESS = 0x20006;

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegCreateKeyExW(UIntPtr hKey, string subKey, uint reserved, string lpClass, uint options, uint samDesired, IntPtr securityAttributes, out UIntPtr resultKey, out uint disposition);

    [DllImport("advapi32.dll")]
    private static extern int RegCloseKey(UIntPtr key);

    [DllImport("wtsapi32.dll")]
    private static extern bool WTSGetChildSessionId(out uint sessionId);

    private static int Main()
    {
        string logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "omo-pip", "startup-marker-log.txt");
        DateTime deadline = DateTime.UtcNow.AddMinutes(3);
        while (DateTime.UtcNow < deadline)
        {
            uint sid;
            if (WTSGetChildSessionId(out sid) && sid != 4294967295)
            {
                string result = Mark(sid);
                Append(logPath, DateTime.Now.ToString("HH:mm:ss.fff") + " marker sid=" + sid + " " + result);
                if (result.IndexOf("(l=0", StringComparison.Ordinal) >= 0)
                {
                    return 0;
                }
            }
            Thread.Sleep(300);
        }
        Append(logPath, DateTime.Now.ToString("HH:mm:ss.fff") + " marker timed out without a child session");
        return 1;
    }

    private static string Mark(uint sid)
    {
        string sessionPath = "Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\SessionInfo\\" + sid;
        uint disposition;
        UIntPtr sessionKey;
        int status = RegCreateKeyExW(HKCU_ROOT, sessionPath, 0, null, REG_OPTION_VOLATILE, KEY_WRITE_ACCESS, IntPtr.Zero, out sessionKey, out disposition);
        string log = "session(l=" + status + ",d=" + disposition + ")";
        if (status != 0)
        {
            return log;
        }
        foreach (string name in new string[] { "StartupHasBeenRun", "RunStuffHasBeenRun" })
        {
            UIntPtr child;
            status = RegCreateKeyExW(sessionKey, name, 0, null, REG_OPTION_VOLATILE, KEY_WRITE_ACCESS, IntPtr.Zero, out child, out disposition);
            log += " " + name + "(l=" + status + ",d=" + disposition + ")";
            RegCloseKey(child);
        }
        RegCloseKey(sessionKey);
        return log;
    }

    private static void Append(string path, string line)
    {
        try
        {
            File.AppendAllText(path, line + "\r\n");
        }
        catch (Exception)
        {
        }
    }
}
