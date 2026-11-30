using System;
using System.Threading;

// Input lease gate. A command carries the lease printed by the latest cua_status.
// The lease changes on every cut/resume and on every host start, so a command that
// was planned against an older cua_status is refused instead of replayed.
// Construct on the UI thread; Lease, Armed, Toggle and Allows are UI-thread only.
internal sealed class InputGate
{
    private readonly int ownerThread = Thread.CurrentThread.ManagedThreadId;
    private string lease = Guid.NewGuid().ToString("D");
    private bool armed = true;

    internal string Lease
    {
        get
        {
            CheckThread();
            return lease;
        }
    }

    internal bool Armed
    {
        get
        {
            CheckThread();
            return armed;
        }
    }

    // Cut when armed, resume when cut. Always issues a fresh lease, in both directions.
    internal void Toggle()
    {
        CheckThread();
        armed = !armed;
        lease = Guid.NewGuid().ToString("D");
    }

    // True only when the caller passes exactly the current lease and AI control is armed.
    internal bool Allows(string candidate)
    {
        CheckThread();
        return armed && !string.IsNullOrEmpty(candidate) && string.Equals(candidate, lease, StringComparison.Ordinal);
    }

    private void CheckThread()
    {
        if (Thread.CurrentThread.ManagedThreadId != ownerThread)
        {
            throw new InvalidOperationException("InputGate must be used on the UI thread that created it.");
        }
    }
}
