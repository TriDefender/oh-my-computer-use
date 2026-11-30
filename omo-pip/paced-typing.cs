using System;
using System.Collections.Generic;
using System.Text;

// Clock, sleeper, validity check, cancellation and sender are supplied by the
// caller, so the pacing can be tested against a fake clock with zero real
// waiting. A production host supplies the real clock, a Sleep that pumps,
// the lease/session/focus check, the cut state and one SendInput call per
// unit.
internal interface ITypingHost
{
    // Monotonic milliseconds. May be any origin; only differences matter.
    long NowMs();

    // Blocks for roughly `milliseconds`, called in chunks of at most
    // PacedTyping.SleepChunkMs. May throw (a cut during a wait); Run turns
    // that into a stopped result with reason "aborted" and the exact prefix
    // already sent. The preferred channel is CancelReason.
    void Sleep(int milliseconds);

    // Lease still valid AND session unchanged AND focus unchanged. Called
    // exactly once per unit, immediately before that unit is sent. May
    // throw; Run turns that into "aborted" the same way.
    bool StillValid();

    // Sends one indivisible text unit. May throw; that ends the run with
    // stop reason "send_failed" and the unit counted as not sent. Run never
    // calls it again for the same unit.
    void SendUnit(string unit);

    // Short reason code for a false StillValid (e.g. "lease_cut",
    // "session_changed", "focus_changed"). Null or empty gives "invalidated".
    string StopReasonIfInvalid();

    // Explicit cancellation channel (the person's cut button). Returns null
    // while the run may go on, otherwise a short reason code such as
    // "lease_cut". Consulted before every Sleep chunk and before every unit,
    // so a cut during a wait stops the run within one chunk and the unit
    // whose wait was interrupted is NOT sent. Null when cancelled gives
    // "cancelled".
    string CancelReason();
}

// Outcome of one PacedTyping.Run. Run always returns a TypingResult (only a
// null host throws ArgumentNullException): Completed (whole text sent) or
// Stopped (nothing sent after the stop point; DispatchedText is the exact
// prefix SendUnit accepted and returned from).
internal sealed class TypingResult
{
    internal bool Completed { get; private set; }
    internal bool Stopped { get; private set; }

    // Null when completed. When stopped, one of: the host's code from
    // CancelReason (cut during a wait or before a unit) or "cancelled" when
    // the host gave none; the host's code from StopReasonIfInvalid or
    // "invalidated"; "send_failed" (SendUnit threw); "aborted" (the host's
    // clock, sleeper or validity check threw); "invalid_text" (input holds
    // an unpaired UTF-16 surrogate; nothing sent).
    internal string StopReason { get; private set; }

    // Units SendUnit accepted and returned from. A unit whose wait was
    // interrupted, a unit that was not sent because validity or cancellation
    // failed, and a unit whose SendUnit threw are all NOT counted.
    internal int DispatchedUnits { get; private set; }
    internal int TotalUnits { get; private set; }

    // Exactly the accepted units, concatenated. Never longer, never the
    // whole input unless the run completed.
    internal string DispatchedText { get; private set; }

    // host.NowMs() at the end minus at the start. 0 when the clock threw.
    internal long ElapsedMs { get; private set; }

    // False only when the host clock threw at some point in the run; then
    // ElapsedMs is 0 and must not be trusted. Dispatch counts and text are
    // unaffected. See the clock contract on PacedTyping.Run.
    internal bool ClockReliable { get; private set; }

    // The units the text was split into; DispatchedUnits is a prefix of it.
    // Empty when the input held an unpaired surrogate.
    internal string[] Units { get; private set; }

    // Audit, one entry per wait started. Delays[i] is the required wait
    // before unit i+1 (TypingDelay of the previous unit's base char) and
    // WaitedMs[i] the milliseconds actually spent in host.Sleep for it. The
    // wait is 0 when the clock had already passed the target (no catch-up).
    // When a run stops during or right after a wait there is one more entry
    // than DispatchedUnits - 1; the last wait led to no send.
    internal int[] Delays { get; private set; }
    internal int[] WaitedMs { get; private set; }

    // Message of the exception that stopped the run (SendUnit, or the host's
    // clock, sleeper or validity check), or null.
    internal string ErrorMessage { get; private set; }

    internal static TypingResult Stop(string reason, int total, string[] units, int sent, string dispatched,
        int[] delays, int[] waited, long elapsed, bool clockReliable, string error)
    {
        return new TypingResult
        {
            Completed = false,
            Stopped = true,
            StopReason = reason,
            TotalUnits = total,
            Units = units,
            DispatchedUnits = sent,
            DispatchedText = dispatched,
            Delays = delays,
            WaitedMs = waited,
            ElapsedMs = elapsed,
            ClockReliable = clockReliable,
            ErrorMessage = error
        };
    }

    internal static TypingResult Done(int total, string[] units, string dispatched, int[] delays, int[] waited, long elapsed,
        bool clockReliable)
    {
        return new TypingResult
        {
            Completed = true,
            Stopped = false,
            StopReason = null,
            TotalUnits = total,
            Units = units,
            DispatchedUnits = total,
            DispatchedText = dispatched,
            Delays = delays,
            WaitedMs = waited,
            ElapsedMs = elapsed,
            ClockReliable = clockReliable,
            ErrorMessage = null
        };
    }
}

// Deterministic, no-burst text pacing for the readable (Human) typing mode.
// No randomness, no jitter, no deliberate typos, no clipboard. Create one
// instance per run or reuse: it holds no state between runs.
internal sealed class PacedTyping
{
    // Longest single host.Sleep call, so a fake clock advances and a real
    // host gets a chance to see a cut every few milliseconds.
    internal const int SleepChunkMs = 10;

    internal const string StopInvalidated = "invalidated";
    internal const string StopSendFailed = "send_failed";
    internal const string StopInvalidText = "invalid_text";
    internal const string StopAborted = "aborted";
    internal const string StopCancelled = "cancelled";

    // Sends `text` one unit per beat through `host`. Always returns a
    // TypingResult; only a null host throws. Nothing is ever re-sent: each
    // unit is passed to SendUnit at most once and there is no retry.
    // The caller is responsible for anything it must release afterwards
    // (held modifiers); this class never holds any.
    //
    // Clock contract (TypingResult.ClockReliable):
    //   - The start time is the FIRST host read. If it throws, the run stops
    //     at once: "aborted", ElapsedMs 0, ClockReliable false, nothing sent.
    //   - A clock read in the middle of the run that throws stops the run:
    //     "aborted" with the exact prefix accepted so far, ElapsedMs 0,
    //     ClockReliable false.
    //   - Only the final audit read (the one that computes ElapsedMs after
    //     every unit was sent or the run has already stopped) throwing does
    //     NOT change the outcome: Completed stays as dispatched, Stopped
    //     stays as stopped, ElapsedMs is 0 and ClockReliable is false.
    //   - Otherwise ElapsedMs is the difference of the first and last read
    //     and ClockReliable is true.
    internal TypingResult Run(string text, ITypingHost host)
    {
        if (host == null) throw new ArgumentNullException("host");

        string[] units = SplitUnits(text ?? string.Empty);
        int total = units == null ? 0 : units.Length;
        List<int> delays = new List<int>();
        List<int> waited = new List<int>();
        StringBuilder sent = new StringBuilder();
        int next = 0;          // the unit about to be sent
        long started;
        bool clockWorks = true;

        if (units == null)
        {
            return TypingResult.Stop(StopInvalidText, 0, new string[0], 0, string.Empty,
                new int[0], new int[0], 0, true, "text holds an unpaired UTF-16 surrogate");
        }

        try
        {
            started = host.NowMs();
        }
        catch (Exception ex)
        {
            return TypingResult.Stop(StopAborted, total, units, 0, string.Empty, new int[0], new int[0], 0, false, ex.Message);
        }

        try
        {
            long previousDone = started;
            while (next < total)
            {
                if (next > 0)
                {
                    // The wait starts when the previous send COMPLETED. When the
                    // clock is already past the target (a stall happened) nothing
                    // is slept and exactly this one unit goes out, after which the
                    // next wait is recomputed from this unit's completion. So a
                    // stall can never be followed by a burst.
                    int delay = DelayAfter(units[next - 1]);
                    delays.Add(delay);
                    int slept = 0;
                    waited.Add(0);
                    long target = previousDone + delay;
                    long now;
                    while ((now = ReadClock(host, ref clockWorks)) < target)
                    {
                        // A cut during the wait ends the run here; the unit
                        // this wait was for is not sent.
                        string cancelled = host.CancelReason();
                        if (cancelled != null)
                        {
                            return Finish(host, ref clockWorks, cancelled == string.Empty ? StopCancelled : cancelled, units, next,
                                sent.ToString(), delays, waited, started, null);
                        }
                        int chunk = (int)Math.Min(target - now, SleepChunkMs);
                        host.Sleep(chunk);
                        slept += chunk;
                        waited[waited.Count - 1] = slept;
                    }
                }

                string cancel = host.CancelReason();
                if (cancel != null)
                {
                    return Finish(host, ref clockWorks, cancel == string.Empty ? StopCancelled : cancel, units, next, sent.ToString(),
                        delays, waited, started, null);
                }

                if (!host.StillValid())
                {
                    string reason = host.StopReasonIfInvalid();
                    return Finish(host, ref clockWorks, string.IsNullOrEmpty(reason) ? StopInvalidated : reason, units, next, sent.ToString(),
                        delays, waited, started, null);
                }

                try
                {
                    host.SendUnit(units[next]);
                }
                catch (Exception ex)
                {
                    return Finish(host, ref clockWorks, StopSendFailed, units, next, sent.ToString(), delays, waited, started, ex.Message);
                }

                sent.Append(units[next]);
                next++;
                // The completion time only matters when another wait follows;
                // after the last unit the only remaining read is the audit.
                if (next < total) previousDone = ReadClock(host, ref clockWorks);
            }

            long elapsed = Elapsed(host, ref clockWorks, started);
            return TypingResult.Done(total, units, sent.ToString(), delays.ToArray(), waited.ToArray(), elapsed, clockWorks);
        }
        catch (Exception ex)
        {
            // The host's clock, sleeper or validity check threw (e.g. a cut
            // that aborts Sleep). Report what was accepted before that. A
            // clock read that threw has already marked the clock unreliable,
            // so a later good audit read cannot make ElapsedMs look valid.
            return TypingResult.Stop(StopAborted, total, units, next, sent.ToString(), delays.ToArray(), waited.ToArray(),
                clockWorks ? Elapsed(host, ref clockWorks, started) : 0, clockWorks, ex.Message);
        }
    }

    // A mid-run clock read. When it throws the clock is unreliable for the
    // rest of this run (ElapsedMs 0) and the exception goes on to stop it.
    private static long ReadClock(ITypingHost host, ref bool clockWorks)
    {
        try
        {
            return host.NowMs();
        }
        catch (Exception)
        {
            clockWorks = false;
            throw;
        }
    }

    // Builds a stopped result and reads the clock for ElapsedMs. If the clock
    // throws here too, ElapsedMs is 0, ClockReliable is false and the receipt
    // is still returned.
    private static TypingResult Finish(ITypingHost host, ref bool clockWorks, string reason, string[] units, int sent,
        string dispatched, List<int> delays, List<int> waited, long started, string error)
    {
        long elapsed = Elapsed(host, ref clockWorks, started);
        return TypingResult.Stop(reason, units.Length, units, sent, dispatched, delays.ToArray(), waited.ToArray(), elapsed, clockWorks, error);
    }

    private static long Elapsed(ITypingHost host, ref bool clockWorks, long started)
    {
        if (!clockWorks) return 0;
        try
        {
            return host.NowMs() - started;
        }
        catch (Exception)
        {
            clockWorks = false;
            return 0;
        }
    }

    // Required wait after a unit: TypingDelay of the unit's BASE character.
    // Walks by code point from the end and skips what attaches to a base:
    // combining marks and other Extend (variation selectors, skin tones,
    // tag characters), joiners, spacing marks and prepends, and the second
    // regional indicator of a flag. A supplementary base (any surrogate
    // pair) takes the base pace. A CRLF pair therefore counts as '\r'
    // (line boundary). "!" + a supplementary combining mark is still 260.
    internal static int DelayAfter(string unit)
    {
        if (string.IsNullOrEmpty(unit)) return 0;
        bool flag = false;
        for (int i = 0; i < unit.Length; i += CodePointLength(unit[i]))
        {
            if (IsRegionalIndicator(CodePointAt(unit, i))) flag = true;
        }
        for (int i = unit.Length - 1; i >= 0; )
        {
            int start = CodePointStart(unit, i);
            int cp = CodePointAt(unit, start);
            int props = GraphemeData.Props(cp);
            bool attaches = (props & (GraphemeData.Extend | GraphemeData.ZWJ | GraphemeData.SpacingMark | GraphemeData.Prepend)) != 0
                || (flag && start > 0 && IsRegionalIndicator(cp));
            if (!attaches) return NaturalInput.TypingDelay(unit[start]);
            i = start - 1;
        }
        return NaturalInput.TypingDelay(unit[0]);
    }

    // Splits text into extended grapheme clusters (UAX #29 text elements).
    // The properties come from GraphemeData (generated from the Unicode
    // Character Database); the rules are exactly UAX #29, in order:
    //   GB3   CR x LF
    //   GB4   (Control | CR | LF) /
    //   GB5   / (Control | CR | LF)
    //   GB6   L x (L | V | LV | LVT)
    //   GB7   (LV | V) x (V | T)
    //   GB8   (LVT | T) x T
    //   GB9   x (Extend | ZWJ)
    //   GB9a  x SpacingMark
    //   GB9b  Prepend x
    //   GB9c  InCB=Consonant [InCB=Extend | InCB=Linker]* InCB=Linker
    //         [InCB=Extend | InCB=Linker]* x InCB=Consonant   (Indic conjuncts;
    //         matched partially, see IncbState)
    //   GB11  ExtPict Extend* ZWJ x ExtPict   (emoji ZWJ sequences)
    //   GB12/13  RI RI x RI, in pairs         (flags)
    //   GB999 break everywhere else
    // There is no rule beyond these: tag sequences hold together because
    // tags are Extend, and a virama holds a consonant only through GB9c.
    // Returns null when the text holds an unpaired surrogate; such text is
    // never sent.
    internal static string[] SplitUnits(string text)
    {
        if (string.IsNullOrEmpty(text)) return new string[0];

        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1])) return null;
                i++;
            }
            else if (char.IsLowSurrogate(c))
            {
                return null;
            }
        }

        List<string> units = new List<string>(text.Length);
        int start = 0;
        int at = CodePointLength(text[0]);
        int prevCp = CodePointAt(text, 0);
        int prevProps = GraphemeData.Props(prevCp);
        bool epExtend = (prevProps & GraphemeData.Extended_Pictographic) != 0;   // ExtPict Extend* so far
        bool afterZwj = false;                                                     // the previous code point is a ZWJ
        bool linkable = false;                                                     // that ZWJ follows ExtPict Extend*
        int incb = IncbState(prevProps, 0);                                        // GB9c: 2 once a linker was seen in the trailing InCB run
        int riRun = (prevProps & GraphemeData.Regional_Indicator) != 0 ? 1 : 0;
        while (at < text.Length)
        {
            int cp = CodePointAt(text, at);
            int props = GraphemeData.Props(cp);
            if (!Joins(prevCp, prevProps, cp, props, linkable, incb, riRun))
            {
                units.Add(text.Substring(start, at - start));
                start = at;
            }
            // State after `cp` joins the cluster.
            bool isExtend = (props & GraphemeData.Extend) != 0;
            bool isZwj = (props & GraphemeData.ZWJ) != 0;
            incb = IncbState(props, incb);
            if (isExtend)
            {
                // Extend keeps the emoji base state.
            }
            else if (isZwj)
            {
                // A joiner links only when the cluster so far is
                // ExtPict Extend* and no earlier joiner is pending.
                linkable = epExtend && !afterZwj;
                afterZwj = true;
            }
            else
            {
                epExtend = (props & GraphemeData.Extended_Pictographic) != 0;
                afterZwj = false;
            }
            riRun = (props & GraphemeData.Regional_Indicator) != 0 ? riRun + 1 : 0;
            prevCp = cp;
            prevProps = props;
            at += CodePointLength(text[at]);
        }
        units.Add(text.Substring(start));
        return units.ToArray();
    }

    // GB9c state after `props` joins a cluster whose state was `before`:
    // a linker makes the run "linking", an InCB Extend keeps whatever run
    // there is, anything else (a consonant included) ends it. The leading
    // consonant of the rule's regex is NOT required: GraphemeBreakTest
    // lines 179, 859, 875 and 879 (Unicode 18.0.0) mark "003F x 094D x 0924",
    // "094D x 0915" and "1CF5 x 0995" as GB9c joins ([9.3]), so the regex is
    // applied with partial-match semantics and only "linker seen since the
    // last character outside InCB" is tracked.
    private static int IncbState(int props, int before)
    {
        if ((props & GraphemeData.InCB_Linker) != 0) return 2;
        if ((props & GraphemeData.InCB_Extend) != 0) return before;
        return 0;
    }

    // True when there is NO break between the previous code point and the
    // next one. `linkable` says the cluster so far is ExtPict Extend* (so a
    // ZWJ right before `next` links), `incb` is the GB9c state ending at
    // the previous code point, `riRunBefore` counts the regional indicators
    // ending at the previous code point.
    private static bool Joins(int prevCp, int prevProps, int cp, int props, bool linkable, int incb, int riRunBefore)
    {
        int control = GraphemeData.Control | GraphemeData.CR | GraphemeData.LF;
        if (prevCp == '\r' && cp == '\n') return true;                                             // GB3
        if ((prevProps & control) != 0) return false;                                              // GB4
        if ((props & control) != 0) return false;                                                  // GB5
        if ((prevProps & GraphemeData.L) != 0
            && (props & (GraphemeData.L | GraphemeData.V | GraphemeData.LV | GraphemeData.LVT)) != 0) return true;   // GB6
        if ((prevProps & (GraphemeData.LV | GraphemeData.V)) != 0 && (props & (GraphemeData.V | GraphemeData.T)) != 0) return true;   // GB7
        if ((prevProps & (GraphemeData.LVT | GraphemeData.T)) != 0 && (props & GraphemeData.T) != 0) return true;   // GB8
        if ((props & (GraphemeData.Extend | GraphemeData.ZWJ)) != 0) return true;                  // GB9
        if ((props & GraphemeData.SpacingMark) != 0) return true;                                  // GB9a
        if ((prevProps & GraphemeData.Prepend) != 0) return true;                                  // GB9b
        if (incb == 2 && (props & GraphemeData.InCB_Consonant) != 0) return true;                  // GB9c
        if ((prevProps & GraphemeData.ZWJ) != 0 && linkable && (props & GraphemeData.Extended_Pictographic) != 0) return true;   // GB11
        if ((prevProps & GraphemeData.Regional_Indicator) != 0 && (props & GraphemeData.Regional_Indicator) != 0
            && riRunBefore % 2 == 1) return true;                                                 // GB12/GB13
        return false;                                                                             // GB999
    }

    private static int CodePointAt(string text, int index)
    {
        char c = text[index];
        if (char.IsHighSurrogate(c) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
        {
            return char.ConvertToUtf32(c, text[index + 1]);
        }
        return c;
    }

    private static int CodePointLength(char lead)
    {
        return char.IsSurrogate(lead) ? 2 : 1;
    }

    // Index of the code point that owns the UTF-16 unit at `index`.
    private static int CodePointStart(string text, int index)
    {
        return index > 0 && char.IsLowSurrogate(text[index]) && char.IsHighSurrogate(text[index - 1]) ? index - 1 : index;
    }

    private static bool IsRegionalIndicator(int codePoint)
    {
        return (GraphemeData.Props(codePoint) & GraphemeData.Regional_Indicator) != 0;
    }
}
