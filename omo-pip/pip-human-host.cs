using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

// PipForm's implementation of IHumanKeyboardHost (human-keyboard.cs): the real
// clock, the real gate, the real child session readings and the real sink.
// Split from pip-host.cs so the engine and its tests stay free of WinForms.
//
// Seams. Four fields are null in production and are set only by
// qa/human-adapter-test.cs (by reflection, on a form without a window) so
// the REAL adapter code runs offline: the UI marshaller, the input sink, the
// helper request and the session reading. Nothing else differs.
//
// Owed releases. Every key, Unicode code unit or mouse button whose down
// went out (or may have gone out) and whose up did not is recorded as an
// OwedRelease with its ACTUAL identity (the scan key, the code unit, the
// button type and position) and the destination it went to (child session,
// console session, helper process). An owed up is sent only by the one
// guarded cleanup (CleanupOwed), and only to a destination that is still,
// right now, positively the same one. A stale or invalid request never sends
// one; a cut may, because letting go is what the person asked for; a run may
// release what it itself owes. Whatever stays owed is kept and reported.
internal sealed partial class PipForm
{
    // Set on every cut/resume. A human action waiting between units wakes on
    // it at once instead of sleeping its whole slice.
    private readonly ManualResetEventSlim gateChanged = new ManualResetEventSlim(false);
    // Worker-thread mirrors of the gate (the gate itself is UI-thread only).
    // Written by OnKill after gate.Toggle(), read by HumanCancelReason.
    private volatile bool gateArmedMirror = true;
    private volatile string gateLeaseMirror;
    // Scan keys and Unicode code units still owed a key-up. UI thread only.
    private readonly List<OwedRelease> owed = new List<OwedRelease>();
    private readonly object owedSync = new object();
    // The destination of the human run in progress (its validated context);
    // downs sent meanwhile are recorded against it. Null for fast paths,
    // which record the session facts read at that moment instead.
    private ActionContext holdContext;
    private static readonly Stopwatch Monotonic = Stopwatch.StartNew();
    // One input action at a time; a second one is refused, never queued.
    private readonly InputLane inputLane = new InputLane();
    // What the admission of the current input action released or had to
    // withhold; merged into that action's reply by EndInput.
    private Dictionary<string, object> admissionCleanup;
    // Helper read inside a UI turn: short and without starting a helper, so
    // the UI thread is never held for long.
    private const int InTurnHelperMs = 600;

    // ---- seams (null in production) ------------------------------------------------
    private Func<Delegate, object> seamUi;
    private Func<IMsRdpInputSink> seamSink;
    private Func<string, int, bool, bool, string> seamHelper;
    private Func<SessionReading> seamSession;

    private sealed class FormHumanHost : IHumanKeyboardHost
    {
        private readonly PipForm form;
        private readonly ActionContext context;
        private readonly FormUnicodeSink unicode;
        private string sendRefusal;

        internal FormHumanHost(PipForm form, ActionContext context)
        {
            this.form = form;
            this.context = context;
            this.unicode = new FormUnicodeSink(form, context);
            form.holdContext = context;
            form.gateChanged.Reset();
        }

        public string SendRefusal
        {
            get { return sendRefusal ?? unicode.SendRefusal; }
        }

        public IUnicodeSink Unicode
        {
            get { return unicode; }
        }

        public long NowMs()
        {
            return Monotonic.ElapsedMilliseconds;
        }

        public void Sleep(int milliseconds)
        {
            form.SleepBounded(milliseconds);
        }

        public string CancelReason()
        {
            return form.HumanCancelReason(context.Lease);
        }

        public string ContextProblem()
        {
            return form.DestinationProblem(context, true, 4000, true);
        }

        public string LeaseProblem()
        {
            return form.OnUi(delegate { return form.RejectCode(context.Lease); });
        }

        public void SendScan(int vk, bool down)
        {
            sendRefusal = null;
            string stopped = form.OnUi(delegate
            {
                // Inside the serialized turn, after any queue wait. A press
                // (new input) also re-reads the destination and focus as they
                // are NOW. A release only needs the lease: it is the up of a
                // key this run pressed, and withholding it here would leave
                // that key down; the guarded cleanup decides about owed ups.
                string code = form.RejectCode(context.Lease);
                if (code == null) code = form.DestinationProblem(context, down, InTurnHelperMs, false);
                if (code != null)
                {
                    sendRefusal = code;
                    return code;
                }
                try
                {
                    form.SendScan(vk, down);
                }
                catch (Exception ex)
                {
                    // A press whose call failed ambiguously may be down: it is
                    // owed an up like any other. A refusal (hr < 0) is not.
                    ChildKeyRefusedException refused = ex as ChildKeyRefusedException;
                    if (refused != null) sendRefusal = refused.Message;
                    else if (ex is InvalidOperationException) sendRefusal = PacedTyping.StopSendFailed;
                    else if (down) form.Owe(new OwedRelease(OwedKind.Scan, vk));
                    throw;
                }
                return (string)null;
            });
            if (stopped != null) throw new InvalidOperationException("not sent: " + stopped);
        }

        // The run's own cleanup: what it owes goes through the one guarded
        // cleanup; what could not be released is not in the returned list.
        public List<int> ReleaseKeys(List<int> held)
        {
            if (held.Count == 0) return new List<int>();
            return form.OnUi(delegate
            {
                form.CleanupOwed(CleanupAuthority.Run);
                List<int> released = new List<int>();
                foreach (int vk in held) if (!form.Owed(OwedKind.Scan, vk)) released.Add(vk);
                return released;
            });
        }
    }

    // The production Unicode transport. One event per call, on the UI thread
    // with the lease AND the destination judged in the same turn, after any
    // queue wait: a cut or a focus/session change that lands while the event
    // waited for the UI thread is seen before the event goes out. A refusal is
    // definite (nothing went out). An exception can be ambiguous. A
    // code unit whose down went out or may have gone out stays owed an up.
    private sealed class FormUnicodeSink : IUnicodeSink
    {
        private readonly PipForm form;
        private readonly ActionContext context;
        private string sendRefusal;

        internal FormUnicodeSink(PipForm form, ActionContext context)
        {
            this.form = form;
            this.context = context;
        }

        public string SendRefusal
        {
            get { return sendRefusal; }
        }

        public UnicodeOutcome SendUnicode(ushort codeUnit, bool down)
        {
            sendRefusal = null;
            UnicodeOutcome[] outcome = new UnicodeOutcome[1];
            string stopped = form.OnUi(delegate
            {
                string code = form.RejectCode(context.Lease);
                if (code == null) code = form.DestinationProblem(context, down, InTurnHelperMs, false);
                if (code != null)
                {
                    sendRefusal = code;
                    return code;
                }
                outcome[0] = form.SendUnicodeEvent(codeUnit, down, delegate(string reason) { sendRefusal = reason; });
                return (string)null;
            });
            if (stopped != null) return UnicodeOutcome.Refused;
            return outcome[0];
        }

        // Key-up for every owed code unit through the guarded cleanup. The
        // returned list holds only the ones really released.
        public List<ushort> ReleaseUnicode(List<ushort> pending)
        {
            List<ushort> released = new List<ushort>();
            if (pending.Count == 0) return released;
            form.OnUi(delegate
            {
                form.CleanupOwed(CleanupAuthority.Run);
                foreach (ushort code in pending) if (!form.Owed(OwedKind.Unicode, code)) released.Add(code);
                return true;
            });
            return released;
        }
    }

    // UI thread. One Unicode key event through the child helper, recording what is
    // held with its destination. Throws nothing: a transport exception is an
    // Unknown outcome.
    private UnicodeOutcome SendUnicodeEvent(ushort codeUnit, bool down, Action<string> refused = null)
    {
        try
        {
            if (seamSink == null) SendChildKey(codeUnit + 1, true, down);
            else
            {
                short keyUp = (short)(down ? 0 : -1);
                Input(delegate(IMsRdpInputSink sink) { return sink.SendKeyboardEvent(1, codeUnit, keyUp, 0, 0); }, down ? "unicode-down" : "unicode-up");
            }
        }
        catch (ChildKeyRefusedException ex)
        {
            if (refused != null) refused(ex.Message);
            return UnicodeOutcome.Refused;
        }
        catch (InvalidOperationException)
        {
            // The transport refused the event before sending it.
            return UnicodeOutcome.Refused;
        }
        catch (Exception)
        {
            // The call failed ambiguously: the event may or may not be out.
            if (down) Owe(new OwedRelease(OwedKind.Unicode, codeUnit));
            return UnicodeOutcome.Unknown;
        }
        if (down) Owe(new OwedRelease(OwedKind.Unicode, codeUnit));
        else Forget(OwedKind.Unicode, codeUnit);
        return UnicodeOutcome.Accepted;
    }

    // ---- owed releases and the one guarded cleanup -----------------------------------

    private void Owe(OwedRelease item)
    {
        if (item.Destination == null) item.Destination = DestinationNow();
        lock (owedSync) owed.Add(item);
    }

    private bool Owed(OwedKind kind, int key)
    {
        lock (owedSync) return owed.Exists(delegate(OwedRelease o) { return o.Kind == kind && o.Key == key; });
    }

    private void Forget(OwedKind kind, int key)
    {
        lock (owedSync) owed.RemoveAll(delegate(OwedRelease o) { return o.Kind == kind && o.Key == key; });
    }

    // The destination a down goes to right now: the run's validated context
    // when there is one, else the session facts of this moment. Null when
    // even those cannot be read: such an item can never be released safely
    // and stays owed (reported as unverifiable).
    private ActionContext DestinationNow()
    {
        ActionContext run = holdContext;
        if (run != null)
        {
            return ActionContext.DestinationOf(run);
        }
        string code;
        return ReadContextBase(out code);
    }

    // True when `item`'s destination is still, right now, positively the
    // same one: same child session, console and host session, and (when the
    // helper was known) the same helper process, read right here. The
    // session facts are read AGAIN after the helper read, so a change that
    // happens during that read is seen too. Any doubt withholds the release.
    private bool DestinationStill(OwedRelease item, out string reason)
    {
        reason = null;
        ActionContext d = item.Destination;
        if (d == null)
        {
            reason = StopCodes.ContextUnverified;
            return false;
        }
        ActionContext now = ReadContextBase(out reason);
        if (now == null) return false;
        string changed = d.DestinationProblem(now);
        if (changed != null)
        {
            reason = changed;
            return false;
        }
        if (d.HelperPid > 0)
        {
            RealCursor helper = ReadRealCursor(d.Session, InTurnHelperMs, false);
            if (helper == null || helper.Pid <= 0)
            {
                reason = StopCodes.ContextUnverified;
                return false;
            }
            if (helper.Pid != d.HelperPid)
            {
                // A replacement helper can authorize cleanup only after
                // positively identifying the original control.
                now.FillFocus(helper.Pid, helper.Session, helper.Foreground, helper.ForegroundPid,
                    helper.ForegroundThread, helper.FocusHwnd, helper.FocusClass, helper.FocusCtrlId, helper.FocusResolved);
                if (helper.Session != d.Session || !helper.FocusResolved || !d.SameFocus(now))
                {
                    reason = StopCodes.HelperChanged;
                    return false;
                }
            }
            // The helper read took time: sample the session again.
            now = ReadContextBase(out reason);
            if (now == null) return false;
            changed = d.DestinationProblem(now);
            if (changed != null)
            {
                reason = changed;
                return false;
            }
        }
        return true;
    }

    // UI thread. The only place an owed up is sent.
    //   Request: a request whose lease was just validated (BeginInput).
    //   Cut:    the person's cut button (OnKill); no lease, the person asked
    //           to let go.
    //   Run:    the cleanup of the run that owes the items.
    // In every case only to a destination that is still the same one. What is
    // withheld or fails stays owed and is counted in the returned report.
    private Dictionary<string, object> CleanupOwed(CleanupAuthority authority)
    {
        int released = 0, withheld = 0, failed = 0;
        Dictionary<string, int> reasons = new Dictionary<string, int>();
        List<OwedRelease> snapshot;
        lock (owedSync) snapshot = new List<OwedRelease>(owed);
        // Last pressed first: the reverse of the press order.
        for (int i = snapshot.Count - 1; i >= 0; i--)
        {
            OwedRelease item = snapshot[i];
            string reason;
            if (!DestinationStill(item, out reason))
            {
                withheld++;
                Count(reasons, reason);
                continue;
            }
            try
            {
                if (item.Kind == OwedKind.Scan) SendScan(item.Key, false);
                else SendUnicodeEvent((ushort)item.Key, false);
                if (!Owed(item.Kind, item.Key)) released++;
                else failed++;
            }
            catch (Exception)
            {
                failed++;
                SetStatus("按键未释放，下次操作时重试");
            }
        }
        bool buttonHeld;
        lock (dragLock) buttonHeld = dragHeld;
        if (buttonHeld)
        {
            string reason = null;
            OwedRelease button;
            lock (dragLock) button = dragOwed;
            if (button != null && DestinationStill(button, out reason))
            {
                try
                {
                    ReleaseDrag();
                    lock (dragLock) buttonHeld = dragHeld;
                    if (buttonHeld) failed++; else released++;
                }
                catch (Exception)
                {
                    failed++;
                }
            }
            else
            {
                withheld++;
                Count(reasons, reason ?? StopCodes.ContextUnverified);
            }
        }
        if (released + withheld + failed == 0) return null;
        Dictionary<string, object> report = new Dictionary<string, object>();
        report["authority"] = authority.ToString().ToLowerInvariant();
        report["released"] = released;
        report["withheld"] = withheld;
        report["failed"] = failed;
        report["withheldReasons"] = reasons;
        return report;
    }

    private static void Count(Dictionary<string, int> reasons, string reason)
    {
        int n;
        reasons.TryGetValue(reason, out n);
        reasons[reason] = n + 1;
    }

    // Blocks at most `milliseconds` in 10 ms slices and returns at once when
    // the gate changes. Never throws.
    private void SleepBounded(int milliseconds)
    {
        long left = Math.Max(0, milliseconds);
        while (left > 0)
        {
            int chunk = (int)Math.Min(left, 10);
            if (gateChanged.Wait(chunk)) return;
            left -= chunk;
        }
    }

    // Worker thread. Cheap view of the gate for the original `lease`.
    private string HumanCancelReason(string lease)
    {
        if (!gateArmedMirror) return StopCodes.Disarmed;
        if (lease == null || !string.Equals(lease, gateLeaseMirror, StringComparison.Ordinal)) return StopCodes.StaleInput;
        return null;
    }

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    // The session facts of one moment.
    internal struct SessionReading
    {
        public uint Child;
        public bool ChildKnown;
        public uint Console;
        public bool ConsoleKnown;
        public int Self;
    }

    private SessionReading ReadSession()
    {
        if (seamSession != null) return seamSession();
        SessionReading reading = new SessionReading();
        reading.ChildKnown = WTSGetChildSessionId(out reading.Child);
        reading.Console = WTSGetActiveConsoleSessionId();
        reading.ConsoleKnown = reading.Console != SessionIdentity.None;
        reading.Self = Process.GetCurrentProcess().SessionId;
        return reading;
    }

    // Worker or UI thread. The session facts of this moment as a context
    // without focus, or null with `code`.
    private ActionContext ReadContextBase(out string code)
    {
        code = null;
        SessionReading reading = ReadSession();
        uint child = reading.Child;
        string problem = SessionIdentity.Problem((int)child, reading.Console, reading.ConsoleKnown, reading.ChildKnown, child);
        if (problem != null)
        {
            code = (!reading.ChildKnown || child == SessionIdentity.None || child == 0) ? StopCodes.SessionChanged
                : !reading.ConsoleKnown ? StopCodes.ConsoleChanged
                : StopCodes.ContextUnverified;
            return null;
        }
        if (reading.Self == (int)child)
        {
            code = StopCodes.ContextUnverified;
            return null;
        }
        ActionContext now = new ActionContext();
        now.Session = child;
        now.Console = reading.Console;
        now.HostSession = reading.Self;
        return now;
    }

    // Null while `context` is still exactly the child it was captured for
    // (session, console, host, helper, foreground window and focused control
    // when `strictFocus`); else the StopCodes code. The session facts are
    // read before and again after the helper read. Never touches the UI
    // thread, so it is safe inside a UI turn (no self-deadlock).
    private string DestinationProblem(ActionContext context, bool strictFocus, int helperMs, bool startHelper, Action<RealCursor> observeFocus = null)
    {
        string code;
        ActionContext now = ReadContextBase(out code);
        if (now == null) return code;
        RealCursor focus = ReadRealCursor(context.Session, helperMs, startHelper);
        if (observeFocus != null) observeFocus(focus);
        if (focus == null || focus.Pid <= 0) return StopCodes.FocusUnverified;
        if (!focus.FocusKnown) return StopCodes.FocusUnverified;
        now.FillFocus(focus.Pid, focus.Session, focus.Foreground, focus.ForegroundPid, focus.ForegroundThread,
            focus.FocusHwnd, focus.FocusClass, focus.FocusCtrlId, focus.FocusResolved);
        ActionContext again = ReadContextBase(out code);
        if (again == null) return code;
        string changed = now.DestinationProblem(again);
        if (changed != null) return changed;
        return context.Problem(now, strictFocus);
    }

    // UI thread. Null, or the code RejectInput would report for `lease`.
    private string RejectCode(string lease)
    {
        if (!armed) return StopCodes.Disarmed;
        if (!connected) return StopCodes.NotConnected;
        if (!gate.Allows(lease)) return StopCodes.StaleInput;
        return null;
    }

    // UI thread. True while an earlier action left a key, a Unicode code unit
    // or a mouse button down: the input is stuck and nothing new may start.
    private bool InputStuck()
    {
        lock (owedSync)
        {
            if (owed.Count > 0) return true;
        }
        lock (dragLock)
        {
            return dragHeld;
        }
    }

    // UI thread. The cut button's release: everything owed, only to a
    // destination that is still the same one.
    private void ReleaseHeldKeys()
    {
        CleanupOwed(CleanupAuthority.Cut);
    }
}

internal enum OwedKind
{
    Scan,
    Unicode,
    Button
}

internal enum CleanupAuthority
{
    Request,
    Cut,
    Run
}

// One key / code unit / button still owed an up, with its actual identity
// and the destination its down went to.
internal sealed class OwedRelease
{
    public readonly OwedKind Kind;
    // The scan virtual key, the Unicode code unit or the mouse button type.
    public readonly int Key;
    public ActionContext Destination;

    internal OwedRelease(OwedKind kind, int key)
    {
        Kind = kind;
        Key = key;
    }
}

internal sealed class ChildKeyRefusedException : InvalidOperationException
{
    public ChildKeyRefusedException(string reason) : base(reason) { }
}
