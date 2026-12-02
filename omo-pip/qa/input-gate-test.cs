using System;
using System.Collections.Generic;
using System.Threading;

// Run: input-gate-test.exe. Exit code 0 = all checks pass.
internal static class InputGateTest
{
    private static int failed;
    private static int passed;

    private static int Main()
    {
        try
        {
            Fresh();
            Restart();
            CutResume();
            ResumeRefusesPreCutLease();
            LeaseIsUnpredictable();
            OffThreadIsRefused();
        }
        catch (Exception ex)
        {
            failed++;
            Console.WriteLine("FAIL unexpected exception: " + ex);
        }
        Console.WriteLine(passed + " passed, " + failed + " failed");
        return failed == 0 ? 0 : 1;
    }

    private static void Fresh()
    {
        InputGate gate = new InputGate();
        Check("fresh lease is a guid", IsGuid(gate.Lease));
        Check("armed on construction", gate.Armed);
        Check("fresh lease accepted", gate.Allows(gate.Lease));
        Check("empty refused", !gate.Allows(""));
        Check("null refused", !gate.Allows(null));
        Check("whitespace refused", !gate.Allows(" "));
        Check("unknown refused", !gate.Allows(Guid.NewGuid().ToString("D")));
        Check("lease is stable until Toggle", gate.Lease == gate.Lease);
        Check("case variant refused", !gate.Allows(gate.Lease.ToUpperInvariant()));
    }

    // A restarted host builds a new gate: anything planned before is stale.
    private static void Restart()
    {
        InputGate before = new InputGate();
        string stale = before.Lease;
        InputGate after = new InputGate();
        Check("restart issues a different lease", after.Lease != stale);
        Check("stale request after restart refused", !after.Allows(stale));
        Check("fresh request after restart accepted", after.Allows(after.Lease));
    }

    private static void CutResume()
    {
        InputGate gate = new InputGate();
        string preCut = gate.Lease;
        gate.Toggle();
        Check("toggle disarms", !gate.Armed);
        Check("cut issues a new lease", gate.Lease != preCut && IsGuid(gate.Lease));
        Check("old lease refused while cut", !gate.Allows(preCut));
        Check("new lease refused while cut", !gate.Allows(gate.Lease));
        string whileCut = gate.Lease;
        gate.Toggle();
        Check("second toggle re-arms", gate.Armed);
        Check("resume issues a new lease", gate.Lease != whileCut && gate.Lease != preCut && IsGuid(gate.Lease));
        Check("fresh lease accepted after resume", gate.Allows(gate.Lease));
        Check("lease from the cut period refused after resume", !gate.Allows(whileCut));
        Check("pre-cut lease refused after resume", !gate.Allows(preCut));
    }

    private static void ResumeRefusesPreCutLease()
    {
        InputGate gate = new InputGate();
        string[] history = new string[5];
        for (int i = 0; i < history.Length; i++)
        {
            history[i] = gate.Lease;
            gate.Toggle();
        }
        bool anyAccepted = false;
        bool anyReused = false;
        for (int i = 0; i < history.Length; i++)
        {
            anyAccepted |= gate.Allows(history[i]);
            anyReused |= gate.Lease == history[i];
        }
        Check("no earlier lease is accepted after 5 toggles", !anyAccepted);
        Check("no earlier lease is ever reissued", !anyReused);
        Check("disarmed again after 5 toggles", !gate.Armed);
    }

    private static void LeaseIsUnpredictable()
    {
        Dictionary<string, bool> seen = new Dictionary<string, bool>();
        InputGate gate = new InputGate();
        int distinct = 1;
        seen[gate.Lease] = true;
        for (int i = 0; i < 2000; i++)
        {
            gate.Toggle();
            if (!seen.ContainsKey(gate.Lease))
            {
                seen[gate.Lease] = true;
                distinct++;
            }
        }
        Check("2001 leases all distinct", distinct == 2001);
        Check("lease is 36 chars", gate.Lease.Length == 36);
    }

    private static void OffThreadIsRefused()
    {
        InputGate gate = new InputGate();
        string lease = gate.Lease;
        int errors = 0;
        Thread thread = new Thread(delegate()
        {
            try { string s = gate.Lease; Console.WriteLine(s); errors++; }
            catch (InvalidOperationException) { }
            try { bool b = gate.Armed; Console.WriteLine(b); errors++; }
            catch (InvalidOperationException) { }
            try { gate.Toggle(); errors++; }
            catch (InvalidOperationException) { }
            try { gate.Allows(lease); errors++; }
            catch (InvalidOperationException) { }
        });
        thread.Start();
        thread.Join();
        Check("all four members throw off the UI thread", errors == 0);
        Check("off-thread Toggle did not change state", gate.Armed && gate.Lease == lease);
    }

    private static bool IsGuid(string value)
    {
        Guid parsed;
        return !string.IsNullOrEmpty(value) && Guid.TryParseExact(value, "D", out parsed);
    }

    private static void Check(string name, bool ok)
    {
        if (ok)
        {
            passed++;
            Console.WriteLine("PASS " + name);
        }
        else
        {
            failed++;
            Console.WriteLine("FAIL " + name);
        }
    }
}
