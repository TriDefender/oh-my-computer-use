using System;

// Pure session identity rule, shared by the host (pip-host.cs) and the child
// session helper (pip-uia.cs) so both refuse on exactly the same conditions.
// No P/Invoke lives here: the callers read the WTS values and pass them in.
//
// An action may run for a child session only when
//   - the acting process is in an interactive session (id > 0),
//   - the active console session is KNOWN and is not the acting session, and
//   - the expected child session is given, known, and is the acting one.
// An unknown console id fails closed: without it nobody can prove the
// process is not about to touch the person's own desktop.
internal static class SessionIdentity
{
    public const uint None = 0xFFFFFFFF;

    // Null when the process may act, otherwise the reason it must not.
    public static string Problem(int own, uint console, bool consoleKnown, bool expectedGiven, uint expected)
    {
        if (own <= 0)
        {
            return "runs in session " + own + ", not an interactive child session";
        }
        if (!consoleKnown || console == None)
        {
            return "runs without a known active console session; refusing to act";
        }
        if ((uint)own == console)
        {
            return "runs in the active console session " + own + ", refusing to touch the host desktop";
        }
        if (!expectedGiven)
        {
            return "the expected child session was not identified";
        }
        if (expected == None)
        {
            return "the expected session is unknown (-1)";
        }
        if (expected != (uint)own)
        {
            return "expected child session " + expected + " but this process runs in session " + own;
        }
        return null;
    }

    // The host's view: `child` is what WTSGetChildSessionId answers and the
    // process the host is about to drive is expected to be in it. `self` is
    // the host's own session: the child must be a different session.
    public static string HostProblem(int self, uint child, bool childKnown, uint console, bool consoleKnown)
    {
        if (!childKnown || child == None || child == 0)
        {
            return "No separate child session.";
        }
        string problem = Problem((int)child, console, consoleKnown, true, child);
        if (problem != null)
        {
            return "Child session " + child + " " + problem + ".";
        }
        if (self == (int)child)
        {
            return "The child session is the host's own session " + self + "; nothing is sent.";
        }
        return null;
    }
}
