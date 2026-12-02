using System;
using System.Runtime.InteropServices;

internal static class Probe
{
    [DllImport("ole32.dll")]
    private static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, uint ctx, ref Guid iid, out IntPtr punk);

    [STAThread]
    private static int Main()
    {
        string[] ids = new string[] {
            "7cacbd7b-0d99-468f-ac33-22e495c0afe5",
            "3523c2fb-4031-44e4-9a3b-f1e94986ee7f",
            "ace575fd-1fcf-4074-9401-ebab990fa9de",
            "6AE29350-321B-42be-BBE5-12FB5270C0DE",
            "4eb2f086-c818-447e-b32c-c51ce2b30d31",
            "d2ea46a7-c2bf-426b-af24-e19c44456399",
            "54d38bf7-b1ef-4479-9674-1bd6ea465258",
            "A3BC03A0-041D-42E3-AD22-882B7865C9C5",
            "8B918B82-7985-4C24-89DF-C33AD2BBFBCD",
            "A0C63C30-F08D-4AB4-907C-34905D770C7D",
            "1DF7C823-B2D4-4B54-975A-F2AC5D7CF8B8",
            "3F859AA3-C2D4-4FAA-B0E4-FD0C9C4E5E3A",
            "945EE98E-B376-4EC2-B2E5-64C9410F93B7",
            "C0EFA91A-EEB7-41C7-97FA-F0ED645EFB24"
        };
        Guid iid = new Guid("00000000-0000-0000-C000-000000000046");
        for (int i = 0; i < ids.Length; i++)
        {
            Guid clsid = new Guid(ids[i]);
            IntPtr punk;
            int hr = CoCreateInstance(ref clsid, IntPtr.Zero, 1, ref iid, out punk);
            Console.WriteLine(ids[i] + " hr=0x" + hr.ToString("X8") + " punk=" + punk);
            if (punk != IntPtr.Zero)
            {
                Marshal.Release(punk);
            }
        }
        return 0;
    }
}
