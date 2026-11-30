using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

// The human keyboard actions of the host, free of WinForms so they run on a
// synthetic host in qa/human-keyboard-test.cs, and on the real PipForm
// adapter through its seams in qa/human-adapter-test.cs. PipForm supplies the
// real host (IHumanKeyboardHost, pip-human-host.cs); the engine here is the
// same object in production and in the tests, and is reached through the
// production dispatch: HostRouter.Run -> IHostCommandTarget.HumanType /
// HumanKey -> PipForm.TypePaced / KeyPaced -> HumanKeyboard.
//
// What every run owes, in order, before EACH unit or chord step and again
// after EVERY wait:
//   cancel check (a cut or a handback seen from the worker thread),
//   context check (same child session, console, helper, foreground window and
//                  focused control as captured at the start; a reading that
//                  fails stops the run - it is never skipped),
//   lease check (the ORIGINAL lease of the request, on the UI thread),
//   and a check that has gone stale (older than MaxCheckToSendMs when the
//   send is about to happen) is repeated before the event goes out.
// Text goes through PacedTyping (paced-typing.cs): one extended grapheme
// cluster per beat, waits start at the completion of the previous unit, so a
// stall is never followed by a burst. There is no UTF-16 fallback path.
//
// Transport accounting (UnicodeLedger): a cluster is sent as one Unicode key
// event per UTF-16 code unit, down then up. The receipt counts what the
// transport ACKNOWLEDGED - events, code units, whole clusters - separately.
// A refused or ambiguous event stops the run with the exact state: code units
// whose key-up is still owed, whether a failed event may nevertheless have
// gone out, and which owed key-ups could then be released. Text is never
// re-sent. A release is only sent to the child the action was planned for.
//
// Receipts never contain the text: only counts. Nothing is ever replayed.

// What one Unicode key event did.
internal enum UnicodeOutcome
{
    // The transport acknowledged the event (hr >= 0).
    Accepted,
    // The transport refused it before anything went out (hr < 0).
    Refused,
    // The call failed ambiguously (it threw): the event may or may not have
    // gone out.
    Unknown
}

// Implemented by PipForm (production) and by the tests' synthetic sink.
internal interface IUnicodeSink
{
    UnicodeOutcome SendUnicode(ushort codeUnit, bool down);

    // Sends key-up for every code unit still owed one. Returns the ones whose
    // key-up was acknowledged. Must send nothing when the child is no longer
    // the one the action was planned for (the caller also refrains then).
    List<ushort> ReleaseUnicode(List<ushort> pending);
}

// Exact transport state of one typing run. Counts only, never text.
internal sealed class UnicodeLedger
{
    // Events the transport acknowledged (downs and ups).
    public int EventsAccepted;
    // Events refused before anything went out.
    public int EventsRefused;
    // Events whose outcome is unknown (the call threw).
    public int EventsUnknown;
    // Code units whose down AND up were acknowledged.
    public int CodeUnitsCompleted;
    // Code units whose down went out (or may have) and whose up did not.
    public readonly List<ushort> PendingUps = new List<ushort>();
    // Index of the unit (cluster) and code unit inside it where it stopped,
    // or -1 while nothing failed.
    public int StopUnit = -1;
    public int StopCodeUnit = -1;
    public bool StopWasDown;

    // A copy of the pending list for the release call.
    public List<ushort> PendingCopy()
    {
        return new List<ushort>(PendingUps);
    }
}

internal interface IHumanKeyboardHost
{
    // Monotonic milliseconds (Stopwatch). Any origin.
    long NowMs();

    // Blocks about `milliseconds`, never longer, and returns at once when the
    // gate changes (cut or handback). Called in chunks of at most
    // PacedTyping.SleepChunkMs. Never throws for a cut: the next
    // CancelReason / lease check reports it.
    void Sleep(int milliseconds);

    // Null while the run may go on, else "disarmed" or "stale_input" as seen
    // from the worker thread (cheap; the UI-thread check stays authoritative).
    string CancelReason();

    // Null while the child is the one this run was planned for (same session,
    // console, host, helper, foreground window AND focused control); else the
    // StopCodes code. A reading that cannot be made, or whose focus is not
    // resolved to a control, is a stop, not a pass.
    string ContextProblem();

    // UI thread: null, or "disarmed" / "not_connected" / "stale_input" for
    // the lease the request carried.
    string LeaseProblem();

    // The Unicode key-event transport.
    IUnicodeSink Unicode { get; }

    // May throw; the caller then treats the key as possibly down (a press) or
    // possibly still down (a release).
    void SendScan(int vk, bool down);

    // Sends key-up for every held key without a lease. Returns the ones whose
    // key-up was acknowledged (a subset of `held`).
    List<int> ReleaseKeys(List<int> held);

    // When a send was refused INSIDE the UI-thread critical section (the
    // lease or gate changed between the last check and the send), or because
    // the last check had gone stale, the code it was refused with; nothing
    // went out. Null after a send that went out or failed in the transport.
    string SendRefusal { get; }
}

// The per-code-unit transport step of one cluster.
internal static class UnicodeDispatch
{
    // Sends `unit` code unit by code unit, down then up, recording every
    // outcome in `ledger`. Returns null when the whole cluster was
    // acknowledged; otherwise the outcome that stopped it (the ledger holds
    // the position). Never sends anything twice: a failed event ends here.
    public static UnicodeOutcome? SendUnit(string unit, IUnicodeSink sink, UnicodeLedger ledger, int unitIndex)
    {
        if (string.IsNullOrEmpty(unit)) return null;
        for (int i = 0; i < unit.Length; i++)
        {
            ushort code = unit[i];
            UnicodeOutcome down = Send(sink, code, true, ledger);
            if (down != UnicodeOutcome.Accepted)
            {
                Stop(ledger, unitIndex, i, true, down);
                if (down == UnicodeOutcome.Unknown) ledger.PendingUps.Add(code);
                return down;
            }
            UnicodeOutcome up = Send(sink, code, false, ledger);
            if (up != UnicodeOutcome.Accepted)
            {
                // The key is down for sure: its up is owed.
                Stop(ledger, unitIndex, i, false, up);
                ledger.PendingUps.Add(code);
                return up;
            }
            ledger.CodeUnitsCompleted++;
        }
        return null;
    }

    private static UnicodeOutcome Send(IUnicodeSink sink, ushort code, bool down, UnicodeLedger ledger)
    {
        UnicodeOutcome outcome;
        try
        {
            outcome = sink.SendUnicode(code, down);
        }
        catch (Exception)
        {
            outcome = UnicodeOutcome.Unknown;
        }
        if (outcome == UnicodeOutcome.Accepted) ledger.EventsAccepted++;
        else if (outcome == UnicodeOutcome.Refused) ledger.EventsRefused++;
        else ledger.EventsUnknown++;
        return outcome;
    }

    private static void Stop(UnicodeLedger ledger, int unit, int codeUnit, bool wasDown, UnicodeOutcome outcome)
    {
        ledger.StopUnit = unit;
        ledger.StopCodeUnit = codeUnit;
        ledger.StopWasDown = wasDown;
    }
}

internal static class HumanKeyboard
{
    internal const int KeyStepMs = 15;

    // A validity check older than this when the send is about to happen is
    // repeated first: the UI thread may have been busy since the check.
    internal const long MaxCheckToSendMs = 50;

    // Run budget: a generous allowance per unit on top of a fixed reserve.
    // Beyond it the run stops with run_timeout instead of waiting forever.
    private const long BudgetBaseMs = 60000;
    private const long BudgetPerUnitMs = 2000;

    // cua_type, human mode. `text` is the request's text.
    public static string Type(string text, IHumanKeyboardHost host)
    {
        if (host == null) throw new ArgumentNullException("host");
        text = text ?? string.Empty;
        string[] units = PacedTyping.SplitUnits(text);
        int total = units == null ? 0 : units.Length;
        UnicodeLedger ledger = new UnicodeLedger();
        TypingHost pacing = new TypingHost(host, BudgetBaseMs + BudgetPerUnitMs * Math.Max(1, total), ledger);
        TypingResult result = new PacedTyping().Run(text, pacing);

        string code = result.StopReason;
        if (code == PacedTyping.StopSendFailed)
        {
            // Refused by a check (inside the send turn, or a stale check
            // repeated before the event): nothing went out, and the real
            // reason is the check's code, not a transport failure.
            code = host.SendRefusal ?? pacing.Refusal ?? code;
        }

        Dictionary<string, object> receipt = new Dictionary<string, object>();
        // Exactly the prefix the child transport accepted, as lengths. The
        // text itself is not reported: it may be the person's own content.
        int confirmed = result.DispatchedText.Length;
        receipt["confirmed"] = confirmed;
        receipt["remaining"] = text.Length - confirmed;
        receipt["dispatchedUnits"] = result.DispatchedUnits;
        receipt["totalUnits"] = total;
        receipt["eventsAccepted"] = ledger.EventsAccepted;
        receipt["codeUnitsCompleted"] = ledger.CodeUnitsCompleted;
        if (!result.Completed)
        {
            receipt["eventsRefused"] = ledger.EventsRefused;
            receipt["eventsUnknown"] = ledger.EventsUnknown;
            receipt["stoppedAtUnit"] = ledger.StopUnit;
            receipt["stoppedAtCodeUnit"] = ledger.StopCodeUnit;
            receipt["stoppedOnDown"] = ledger.StopWasDown;
            if (ledger.EventsUnknown > 0)
            {
                // The stopped event may or may not have reached the child.
                receipt["outcomeUncertain"] = true;
            }
            // Owed key-ups: released only when the child is still the planned
            // one; otherwise they stay owed and are reported as such.
            int owed = ledger.PendingUps.Count;
            int released = 0;
            if (owed > 0 && !StopCodesExtensions.ContextLost(code))
            {
                try
                {
                    List<ushort> done = host.Unicode.ReleaseUnicode(ledger.PendingCopy());
                    released = done == null ? 0 : done.Count;
                }
                catch (Exception)
                {
                    released = 0;
                }
            }
            receipt["keyUpsOwed"] = owed;
            receipt["keyUpsReleased"] = released;
            receipt["keyUpsUnreleased"] = owed - released;
        }
        if (result.Completed)
        {
            Dictionary<string, object> ok = new Dictionary<string, object>();
            ok["length"] = text.Length;
            ok["units"] = total;
            ok["eventsAccepted"] = ledger.EventsAccepted;
            return PipJson.Ok(ok);
        }
        return Stop(code, receipt);
    }

    // cua_key, human mode: one logical chord (modifiers, key, modifiers up)
    // sent step by step with the same checks as typing. On any stop every
    // key the chord may still hold gets its key-up before the reply is built;
    // a key-up that failed leaves the key held and the chord NOT completed.
    public static string Key(KeyRequest key, IHumanKeyboardHost host)
    {
        if (host == null) throw new ArgumentNullException("host");
        if (key == null)
        {
            return Stop(PacedTyping.StopInvalidated, new Dictionary<string, object> { { "step", 0 }, { "released", new int[0] }, { "unreleased", new int[0] } });
        }
        KeyChord chord = key.Chord();
        TypingHost budget = new TypingHost(host, BudgetBaseMs + BudgetPerUnitMs * chord.Steps.Count, new UnicodeLedger());
        int sent = 0;          // steps acknowledged
        try
        {
            for (int i = 0; i < chord.Steps.Count; i++)
            {
                if (i > 0)
                {
                    string early = Wait(host, KeyStepMs, budget);
                    if (early != null) return StopChord(host, chord, sent, i, early, null);
                }
                // After the wait (or at the very start): the same three checks.
                string stop = host.CancelReason() ?? budget.Exceeded() ?? host.ContextProblem() ?? host.LeaseProblem();
                if (stop != null)
                {
                    return StopChord(host, chord, sent, i, stop, null);
                }
                try
                {
                    host.SendScan(chord.Steps[i].Vk, chord.Steps[i].Down);
                    sent = i + 1;
                }
                catch (Exception ex)
                {
                    if (host.SendRefusal != null)
                    {
                        // Refused before the event: this key was not sent.
                        return StopChord(host, chord, sent, i, host.SendRefusal, null);
                    }
                    // The event may have gone out before the transport failed.
                    // A press that may have gone out leaves the key possibly
                    // down; a release that may have gone out leaves it
                    // possibly still down. Either way the key is owed a
                    // key-up and the step is not counted as done.
                    return StopChord(host, chord, chord.Steps[i].Down ? i + 1 : i, i, PacedTyping.StopSendFailed, ex.GetBaseException().Message);
                }
            }
        }
        catch (Exception ex)
        {
            // A check itself failed (window gone, clock). Still release.
            return StopChord(host, chord, sent, Math.Min(sent, chord.Steps.Count), PacedTyping.StopAborted, ex.GetBaseException().Message);
        }
        Dictionary<string, object> ok = new Dictionary<string, object>();
        ok["vk"] = key.Vk;
        return PipJson.Ok(ok);
    }

    // Blocks up to `ms` in small chunks, consulting cancellation and the
    // budget before every chunk. Null when the time passed, else the stop code.
    private static string Wait(IHumanKeyboardHost host, int ms, TypingHost budget)
    {
        long started = host.NowMs();
        while (true)
        {
            string stop = host.CancelReason() ?? budget.Exceeded();
            if (stop != null) return stop;
            long left = ms - (host.NowMs() - started);
            if (left <= 0) return null;
            int chunk = (int)Math.Min(left, PacedTyping.SleepChunkMs);
            if (chunk < 1) chunk = 1;
            host.Sleep(chunk);
        }
    }

    // The chord cleanup: key-up for everything possibly still held, without a
    // lease, and only while the child is still the planned one.
    private static string StopChord(IHumanKeyboardHost host, KeyChord chord, int sent, int step, string code, string detail)
    {
        List<int> held = chord.HeldAfter(sent);
        List<int> released = new List<int>();
        List<int> unreleased = new List<int>(held);
        if (held.Count > 0 && !StopCodesExtensions.ContextLost(code))
        {
            try
            {
                released = host.ReleaseKeys(held) ?? new List<int>();
            }
            catch (Exception)
            {
                // Reported as unreleased; the host's own cut path retries them.
            }
        }
        foreach (int vk in released)
        {
            unreleased.Remove(vk);
        }
        Dictionary<string, object> receipt = new Dictionary<string, object>();
        receipt["step"] = step;
        receipt["steps"] = sent;
        receipt["released"] = released.ToArray();
        receipt["unreleased"] = unreleased.ToArray();
        if (detail != null) receipt["detail"] = detail;
        return Stop(code ?? PacedTyping.StopInvalidated, receipt);
    }

    // {"ok":false,"code":...,"message":...} plus `extra` at the root.
    private static string Stop(string code, Dictionary<string, object> extra)
    {
        Dictionary<string, object> root = new Dictionary<string, object>();
        root["ok"] = false;
        root["code"] = code;
        root["message"] = StopCodes.Message(code);
        foreach (KeyValuePair<string, object> pair in extra)
        {
            root[pair.Key] = pair.Value;
        }
        return new JavaScriptSerializer().Serialize(root);
    }

    // PacedTyping's view of the host.
    private sealed class TypingHost : ITypingHost
    {
        private readonly IHumanKeyboardHost owner;
        private readonly UnicodeLedger ledger;
        private readonly long budgetMs;
        private long started = -1;
        private long validAt = long.MinValue;
        private bool validOnce;
        private string invalid;
        private string refusal;
        private int unitsSent;

        internal TypingHost(IHumanKeyboardHost owner, long budgetMs, UnicodeLedger ledger)
        {
            this.owner = owner;
            this.budgetMs = budgetMs;
            this.ledger = ledger;
        }

        // Null while inside the budget, else run_timeout.
        internal string Exceeded()
        {
            if (started < 0) started = owner.NowMs();
            return owner.NowMs() - started > budgetMs ? StopCodes.RunTimeout : null;
        }

        // The code of a check repeated right before a send that failed it.
        internal string Refusal
        {
            get { return refusal; }
        }

        public long NowMs()
        {
            long now = owner.NowMs();
            if (started < 0) started = now;
            return now;
        }

        public void Sleep(int milliseconds)
        {
            // PacedTyping never asks for more than SleepChunkMs; a host that
            // sleeps longer is bounded here so a cut is seen within one chunk.
            int left = Math.Max(0, milliseconds);
            while (left > 0)
            {
                int chunk = (int)Math.Min(left, PacedTyping.SleepChunkMs);
                owner.Sleep(chunk);
                left -= chunk;
            }
        }

        public string CancelReason()
        {
            return owner.CancelReason() ?? Exceeded();
        }

        public bool StillValid()
        {
            invalid = owner.ContextProblem() ?? owner.LeaseProblem();
            validAt = owner.NowMs();
            validOnce = true;
            return invalid == null;
        }

        public string StopReasonIfInvalid()
        {
            return invalid ?? PacedTyping.StopInvalidated;
        }

        public void SendUnit(string unit)
        {
            // The check-to-send interval: when the last check is stale by the
            // time the event goes out, repeat it first.
            if (validOnce && owner.NowMs() - validAt > MaxCheckToSendMs)
            {
                invalid = owner.ContextProblem() ?? owner.LeaseProblem();
                validAt = owner.NowMs();
                if (invalid != null)
                {
                    refusal = invalid;
                    throw new InvalidOperationException("not sent: stale check, " + invalid);
                }
            }
            // PacedTyping hands the units over in order, one call each.
            UnicodeOutcome? stopped = UnicodeDispatch.SendUnit(unit, owner.Unicode, ledger, unitsSent);
            unitsSent++;
            if (stopped != null)
            {
                throw new InvalidOperationException("not sent: unicode " + stopped);
            }
        }
    }
}
