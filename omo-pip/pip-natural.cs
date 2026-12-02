using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

// Per-action "human" input for PipForm. The mode is sent with every command
// (see mode-contract.cs) and never stored here: there is no global toggle, no
// sentinel file and no state carried from one action to the next.
//
// A human pointer action starts from the child session's REAL cursor, read
// through the helper at the start of the action, and only moves by relative
// steps that the helper performs inside the child session. The host process
// never moves the physical cursor and never sends an absolute position in
// human mode. It reports ok:true only when a final guarded readback of the
// real cursor is within HumanTolerancePx of the intended point.
internal sealed partial class PipForm
{
    // Read-only indicator of the mode of the action running now or last run.
    private Label modeIndicator;

    private Label CreateModeIndicator()
    {
        modeIndicator = new Label { Dock = DockStyle.Right, Width = 78, Text = "快速输入",
            TextAlign = ContentAlignment.MiddleCenter, BackColor = Color.FromArgb(55, 55, 60),
            ForeColor = Color.White, TabStop = false, AccessibleName = "Input mode indicator",
            AccessibleDescription = "Read-only. Shows the mode of the input action running now or last run. The agent chooses the mode per action; this label never changes it." };
        return modeIndicator;
    }

    // Pipe worker. Reflects the mode of the action about to run. It never
    // changes behaviour: the dispatch below reads the mode from the command.
    private void ShowModeIndicator(string mode)
    {
        // Test seam: a form without a window has no indicator.
        if (seamUi != null) return;
        if (IsDisposed || Disposing || !IsHandleCreated) return;
        bool human = mode == ModeContract.Human;
        try
        {
            BeginInvoke(new Action(delegate
            {
                if (modeIndicator.IsDisposed) return;
                modeIndicator.Text = human ? "自然输入" : "快速输入";
                modeIndicator.BackColor = human ? Color.DarkSlateBlue : Color.FromArgb(55, 55, 60);
            }));
        }
        catch (InvalidOperationException) { }
    }

    // ---- human pointer actions (pipe worker) -------------------------------------
    // Reached only through HostRoute.HumanMove, HumanClick and HumanScroll
    // (HostRouter.Run). A human drag is not a pointer action: it is routed to
    // DoDragOnWorker like a fast drag.

    // A human action is ok only if the final guarded readback of the real
    // child cursor is this close (Euclidean, px) to the intended point.
    private const double HumanTolerancePx = 2.0;
    private const int HumanRelMaxSends = 24;
    private const int HumanRelStepMs = 20;
    private const int HumanRelTimeoutMs = 8000;
    private const int HumanDragStepMs = 40;
    private const int HumanDragStepSends = 6;

    // What one human action captured when it started: the ORIGINAL lease and
    // the exact identity of the child it was planned for (session, console,
    // helper process, foreground window). All of it is re-checked before
    // every step; a reading that cannot be made stops the action.
    private sealed class HumanRun
    {
        public PipForm Form;
        public string Lease;
        public ActionContext Context;
        public RealCursor Start;
        public RealCursor LastFocus;
        // Before a press the foreground window must be the captured one. A
        // press may itself activate a window, so after it the focus is only
        // reported, not enforced (session, console, helper and lease still are).
        public bool StrictFocus = true;

        // Null when the context cannot be captured; `reply` then says why.
        public static HumanRun Begin(PipForm form, string lease, RealCursor start, out string reply)
        {
            reply = null;
            string code;
            ActionContext context = form.ReadContextBase(out code);
            if (context == null)
            {
                reply = HumanKeyboardStop(code, null);
                return null;
            }
            if (start.Session != context.Session || start.Pid <= 0)
            {
                reply = HumanKeyboardStop(StopCodes.HelperChanged, null);
                return null;
            }
            // Explicit FocusKnown guard: the helper must have resolved the
            // foreground window AND a focused control distinct from it.
            if (!start.FocusKnown || !start.FocusResolved)
            {
                reply = HumanKeyboardStop(StopCodes.FocusUnverified, null);
                return null;
            }
            context.Lease = lease;
            context.FillFocus(start.Pid, start.Session, start.Foreground, start.ForegroundPid, start.ForegroundThread,
                start.FocusHwnd, start.FocusClass, start.FocusCtrlId, start.FocusResolved);
            HumanRun run = new HumanRun();
            run.Form = form;
            run.Lease = lease;
            run.Context = context;
            run.Start = start;
            form.holdContext = context;
            form.gateChanged.Reset();
            return run;

        }

        // Inside the press turn, after any queue wait: the destination and
        // focus as they are NOW (short helper read, no helper start).
        public string InTurnProblem()
        {
            return Form.DestinationProblem(Context, StrictFocus, InTurnHelperMs, false, RecordFocus);
        }

        private void RecordFocus(RealCursor focus) { LastFocus = focus; }

        // Null while the action may continue; else the StopCodes code.
        public string Code()
        {
            string stop = Form.HumanCancelReason(Lease) ?? Form.DestinationProblem(Context, StrictFocus, 4000, true, RecordFocus);
            if (stop != null) return stop;
            return Form.OnUi(delegate { return Form.RejectCode(Lease); });
        }

        // Null while the action may continue; else the pipe reply to return.
        public string Check()
        {
            string stop = Code();
            return stop == null ? null : HumanKeyboardStop(stop, null);
        }
    }

    private static double Distance(int dx, int dy)
    {
        return Math.Sqrt((double)dx * dx + (double)dy * dy);
    }

    private static string FailWith(string code, string message, Dictionary<string, object> extra)
    {
        Dictionary<string, object> root = new Dictionary<string, object>();
        root["ok"] = false;
        root["code"] = code;
        root["message"] = message;
        if (extra != null)
        {
            foreach (KeyValuePair<string, object> pair in extra)
            {
                root[pair.Key] = pair.Value;
            }
        }
        return new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(root);
    }

    // `action` is the host route (HostRoute.HumanMove, HumanClick or
    // HumanScroll). Any other route is refused before the lease or the cursor
    // is touched: there is no default human pointer action.
    private string HumanPointerAction(HostRoute action, Dictionary<string, object> cmd)
    {
        string name = HostRouter.HumanPointerName(action);
        if (name == null)
        {
            return PipJson.Fail("unknown_cmd", "The host has no human pointer action for route " + action + "; nothing was sent.");
        }
        string lease = PipJson.String(cmd, "lease", "");
        string denied = OnUi(delegate { return RejectInput(lease); });
        if (denied != null) return WithSent(denied, false, false);
        // Never trust the cached pointer marker: the person may have moved the
        // child cursor during a cut. Start from where it really is now.
        RealCursor start = ReadRealCursor(null);
        if (start == null || !start.Visible)
        {
            return FailWith(StopCodes.CursorUnavailable, StopCodes.Message(StopCodes.CursorUnavailable), Facts(false, false));
        }
        string refused;
        HumanRun run = HumanRun.Begin(this, lease, start, out refused);
        if (run == null) return WithSent(refused, false, false);
        if (name == "move") return HumanMove(run, cmd);
        if (name == "click") return HumanClick(run, cmd);
        if (name == "scroll") return HumanScroll(run, cmd);
        return PipJson.Fail("unknown_cmd", "The host has no human pointer action named " + name + "; nothing was sent.");
    }

    private string HumanMove(HumanRun run, Dictionary<string, object> cmd)
    {
        int dx = PipJson.Int(cmd, "dx", 0);
        int dy = PipJson.Int(cmd, "dy", 0);
        RealCursor end;
        Dictionary<string, object> travel;
        string failure = Travel(run, dx, dy, HumanRelMaxSends, HumanRelStepMs, out end, out travel);
        if (failure != null) return failure;
        Dictionary<string, object> facts = Facts(true, false);
        facts["helperSends"] = PipJson.Int(travel, "sends", 0);
        return ConfirmPoint(run, dx, dy, end, travel, facts);
    }

    // What went out, for every pointer reply: `sent` is true only when an
    // event was acknowledged; `sentUnknown` is true when an event may have
    // gone out (the transport threw). Both false means nothing was sent.
    private static Dictionary<string, object> Facts(bool sent, bool sentUnknown)
    {
        Dictionary<string, object> facts = new Dictionary<string, object>();
        facts["sent"] = sent;
        facts["sentUnknown"] = sentUnknown;
        return facts;
    }

    private static string WithSent(string reply, bool sent, bool sentUnknown)
    {
        Dictionary<string, object> root = PipJson.Parse(reply);
        root["sent"] = sent;
        root["sentUnknown"] = sentUnknown;
        return new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(root);
    }

    // Guarded current click: the button goes down and up where the child
    // cursor REALLY is now, never where it was when the action started. One
    // press, one release, never a retry; every failure says what went out.
    private string HumanClick(HumanRun run, Dictionary<string, object> cmd)
    {
        string button = PipJson.String(cmd, "button", "left");
        int type = button == "right" ? 1 : button == "middle" ? 2 : 0;
        // 1. The cursor is read again right before the press. If it is not
        //    exactly where this action started, nothing is pressed.
        RealCursor now = ReadRealCursor(run.Context.Session);
        if (now == null || !now.Visible)
        {
            return FailWith(StopCodes.CursorUnavailable, StopCodes.Message(StopCodes.CursorUnavailable), Facts(false, false));
        }
        if (now.Pid != run.Context.HelperPid)
        {
            return FailWith(StopCodes.HelperChanged, StopCodes.Message(StopCodes.HelperChanged), Facts(false, false));
        }
        if (now.X != run.Start.X || now.Y != run.Start.Y)
        {
            Dictionary<string, object> moved = Facts(false, false);
            moved["current"] = Point(now.X, now.Y);
            return FailWith(StopCodes.CursorMoved, "The child cursor is now at " + now.X + "," + now.Y + "; nothing was pressed.", moved);
        }
        if (now.X < 0 || now.Y < 0 || now.X >= desktopWidth || now.Y >= desktopHeight)
        {
            // Never retargeted to a clamped or default point.
            return FailWith("invalid_argument", "The child cursor is outside the native child desktop; nothing was pressed.", Facts(false, false));
        }
        // 2. Same child, console, helper, focused control and lease.
        string stop = run.Code();
        if (stop != null) return HumanKeyboardStop(stop, Facts(false, false));

        uint x = (uint)now.X;
        uint y = (uint)now.Y;
        bool[] state = new bool[3];   // downSent, upSent, unknown
        bool inFlight = false;        // an event is being sent right now (a throw then is ambiguous)
        string failure = null;
        try
        {
            // 3. The lease is checked again inside the UI turn that presses.
            string denied = OnUi(delegate
            {
                string refusal = RejectCode(run.Lease) ?? run.InTurnProblem();
                if (refusal != null) return HumanKeyboardStop(refusal, null);
                // Marked as held before the press, with the ACTUAL button and
                // its destination: a press or release that fails still gets
                // that button's up in the cleanup below (never another's).
                lock (dragLock)
                {
                    dragHeld = true;
                    dragOwed = new OwedRelease(OwedKind.Button, type);
                    dragOwed.Destination = ActionContext.DestinationOf(run.Context);
                    dragLastX = now.X;
                    dragLastY = now.Y;
                }
                inFlight = true;
                Input(delegate(IMsRdpInputSink sink) { return sink.SendMouseButtonEvent(type, -1, x, y); }, "human-down");
                state[0] = true;
                inFlight = false;
                inFlight = true;
                Input(delegate(IMsRdpInputSink sink) { return sink.SendMouseButtonEvent(type, 0, x, y); }, "human-up");
                state[1] = true;
                inFlight = false;
                lock (dragLock)
                {
                    dragHeld = false;
                }
                return null;
            });
            failure = denied;
        }
        catch (Exception ex)
        {
            // A refused event (the sink answered hr < 0) went out for sure
            // not; any other throw is ambiguous: the event in flight may or
            // may not be out.
            state[2] = inFlight && !(ex.GetBaseException() is InvalidOperationException);
            failure = PipJson.Fail(PacedTyping.StopSendFailed, StopCodes.Message(PacedTyping.StopSendFailed));
            failure = WithDetail(failure, ex.GetBaseException().Message);
        }
        bool buttonReleased = state[1];
        // A button-up is owed only when the press went out or may have gone
        // out; a refused press (nothing went out) owes nothing.
        bool pressWentOut = state[0] || (state[2] && !state[0]);
        if (!state[1] && pressWentOut)
        {
            // Cleanup, not a retry of the click: one button-up for a button
            // that may be down. Its outcome is reported.
            try
            {
                OnUi(delegate { ReleaseDrag(); return true; });
            }
            catch (Exception)
            {
                // Stays held; BeginInput refuses further input until released.
            }
            lock (dragLock)
            {
                buttonReleased = !dragHeld;
            }
        }
        if (!state[1] && !pressWentOut)
        {
            // The press was refused before anything went out: nothing is held.
            lock (dragLock)
            {
                dragHeld = false;
            }
            buttonReleased = true;
        }
        Dictionary<string, object> facts = Facts(state[0] || state[1], state[2]);
        facts["downSent"] = state[0];
        facts["upSent"] = state[1];
        facts["buttonReleased"] = buttonReleased;
        if (failure != null)
        {
            return Merge(failure, facts);
        }
        RealCursor end = ReadRealCursor(run.Context.Session);
        if (end == null || !end.Visible)
        {
            // Honest: the click went out, but where the cursor is now is unknown.
            facts["start"] = Point(run.Start.X, run.Start.Y);
            return FailWith(StopCodes.CursorUnavailable, "The click was sent but the child cursor could not be read back.", facts);
        }
        facts["clicked"] = Point(end.X, end.Y);
        facts["button"] = button;
        return ConfirmPoint(run, 0, 0, end, null, facts);
    }

    private string HumanScroll(HumanRun run, Dictionary<string, object> cmd)
    {
        int delta = PipJson.Int(cmd, "delta", 120);
        if (delta < short.MinValue || delta > short.MaxValue)
        {
            return PipJson.Fail("invalid_argument", "Wheel delta must fit a signed 16-bit event.");
        }
        int[] parts = NaturalInput.WheelParts(delta);
        int sent = 0;
        bool unknown = false;
        string failure = null;
        string detail = null;
        for (int i = 0; i < parts.Length; ++i)
        {
            if (i > 0) SleepBounded(40);
            // After the wait: the same checks as before the first part.
            string stop = run.Code();
            if (stop != null)
            {
                failure = HumanKeyboardStop(stop, null);
                break;
            }
            ushort part = unchecked((ushort)parts[i]);
            bool inFlight = false;
            string denied;
            try
            {
                denied = OnUi(delegate
                {
                    string refusal = RejectCode(run.Lease) ?? run.InTurnProblem();
                    if (refusal != null) return HumanKeyboardStop(refusal, null);
                    inFlight = true;
                    Input(delegate(IMsRdpInputSink sink) { return sink.SendMouseWheelEvent(part); }, "human-wheel");
                    inFlight = false;
                    return null;
                });
            }
            catch (Exception ex)
            {
                unknown = inFlight && !(ex.GetBaseException() is InvalidOperationException);
                detail = ex.GetBaseException().Message;
                failure = PipJson.Fail(PacedTyping.StopSendFailed, StopCodes.Message(PacedTyping.StopSendFailed));
                break;
            }
            if (denied != null)
            {
                failure = denied;
                break;
            }
            sent = i + 1;
        }
        Dictionary<string, object> facts = Facts(sent > 0, unknown);
        facts["partsSent"] = sent;
        facts["partsTotal"] = parts.Length;
        facts["delta"] = delta;
        if (failure != null)
        {
            // No retry: the parts that went out are reported and the run ends.
            return Merge(detail == null ? failure : WithDetail(failure, detail), facts);
        }
        RealCursor end = ReadRealCursor(run.Context.Session);
        if (end == null || !end.Visible)
        {
            return FailWith(StopCodes.CursorUnavailable, "The wheel was sent but the child cursor could not be read back.", facts);
        }
        return ConfirmPoint(run, 0, 0, end, null, facts);
    }

    private static string WithDetail(string reply, string detail)
    {
        Dictionary<string, object> root = PipJson.Parse(reply);
        root["detail"] = detail;
        return new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(root);
    }

    // A failure reply with the factual fields merged in (facts win).
    private static string Merge(string reply, Dictionary<string, object> facts)
    {
        Dictionary<string, object> root = PipJson.Parse(reply);
        foreach (KeyValuePair<string, object> pair in facts)
        {
            root[pair.Key] = pair.Value;
        }
        return new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(root);
    }

    // An ActionContext view of one helper reading (session, helper, focus).
    private static ActionContext Reading(uint session, RealCursor reading)
    {
        ActionContext now = new ActionContext();
        now.Session = session;
        now.Console = 0;
        if (reading.FocusKnown) now.FillFocus(reading.Pid, reading.Session, reading.Foreground, reading.ForegroundPid, reading.ForegroundThread,
            reading.FocusHwnd, reading.FocusClass, reading.FocusCtrlId, reading.FocusResolved);
        return now;
    }

    // Moves the real cursor by (dx,dy) through the helper's bounded relative
    // loop, then re-reads it. Null on success; otherwise the reply to return,
    // always stating what may have gone out:
    //   sent:false        nothing was sent (a check failed before the move,
    //                      or the helper refused the command outright);
    //   sentUnknown:true  the round trip broke after the request was written,
    //                      so the helper may have moved the cursor;
    //   sent:true         the helper moved the cursor (sends = its count).
    // A cut is noticed twice: the helper stops when the host cancels the round
    // trip (its pipe closes between two sends), and the context and lease are
    // re-checked here before anything else happens. A round trip that broke
    // after the request was written is never repeated.
    private string Travel(HumanRun run, int dx, int dy, int maxSends, int stepMs, out RealCursor end, out Dictionary<string, object> travel)
    {
        end = null;
        travel = null;
        string stopped = run.Check();
        if (stopped != null) return WithSent(stopped, false, false);
        Dictionary<string, object> request = new Dictionary<string, object>();
        request["cmd"] = "relmove";
        request["dx"] = dx;
        request["dy"] = dy;
        request["maxSends"] = maxSends;
        request["tolerancePx"] = (int)HumanTolerancePx;
        request["stepMs"] = stepMs;
        string raw;
        bool wrote = true;
        try
        {
            raw = AskHelper(new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(request), HumanRelTimeoutMs, true, true);
        }
        catch (Exception ex)
        {
            // A cut cancelled the round trip (OperationCanceledException) or the
            // pipe broke. Not a miss and never retried: the lease decides the code.
            if (!(ex is OperationCanceledException) && !(ex is IOException) && !(ex is ObjectDisposedException) && !(ex is TimeoutException)) throw;
            raw = null;
            wrote = false;
        }
        Dictionary<string, object> reply = ParseReply(raw);
        if (reply == null || !IsTrue(reply, "ok"))
        {
            string denial = run.Code();
            bool helperRefused = reply != null;
            Dictionary<string, object> facts = Facts(false, !helperRefused && !wrote);
            if (denial != null) return Merge(HumanKeyboardStop(denial, null), facts);
            return FailWith("helper_unavailable", "The relative move did not run: " + (reply == null ? "no reply" : PipJson.String(reply, "code", "error") + " " + PipJson.String(reply, "message", "")), facts);
        }
        travel = reply["result"] as Dictionary<string, object>;
        if (travel == null)
        {
            return FailWith("helper_unavailable", "The relative move returned no result.", Facts(true, true));
        }
        int sends = PipJson.Int(travel, "sends", 0);
        Dictionary<string, object> moved = Facts(sends > 0, false);
        moved["helperSends"] = sends;
        stopped = run.Code();
        if (stopped != null) return Merge(HumanKeyboardStop(stopped, null), moved);
        // The marker follows the real readback below, never the sent value.
        end = ReadRealCursor(run.Context.Session);
        if (end == null || !end.Visible || end.Pid != run.Context.HelperPid)
        {
            return FailWith(StopCodes.CursorUnavailable, "The child cursor moved but its final position could not be read.", moved);
        }
        return null;
    }

    // The success contract: ok only when the real cursor, as read back, is
    // within tolerance of start + (dx,dy). Otherwise target_missed with the
    // last confirmed position; no retry, no fallback. `extra` carries what
    // went out, so a miss after sending is never read as a pre-send refusal.
    private string ConfirmPoint(HumanRun run, int dx, int dy, RealCursor end, Dictionary<string, object> travel, Dictionary<string, object> extra)
    {
        int ex = end.X;
        int ey = end.Y;
        int lx = ex;
        int ly = ey;
        try
        {
            OnUi(delegate { MarkRealPointer(lx, ly); return true; });
        }
        catch (Exception)
        {
            // The marker is cosmetic; the receipt below is the truth.
        }
        long tx = (long)run.Start.X + dx;
        long ty = (long)run.Start.Y + dy;
        int rx = (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, tx - ex));
        int ry = (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, ty - ey));
        double error = Distance(rx, ry);
        string stopReason = travel == null ? "readback_moved" : PipJson.String(travel, "stopReason", "readback_moved");
        Dictionary<string, object> result = extra == null ? new Dictionary<string, object>() : new Dictionary<string, object>(extra);
        if (error > HumanTolerancePx)
        {
            result["lastConfirmed"] = Point(ex, ey);
            result["residual"] = Point(rx, ry);
            result["errorPx"] = Math.Round(error, 3);
            result["stopReason"] = stopReason;
            object health;
            if (travel != null && travel.TryGetValue("inputHealth", out health)) result["inputHealth"] = health;
            result["target"] = Point((int)Math.Max(int.MinValue, Math.Min(int.MaxValue, tx)), (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, ty)));
            result["start"] = Point(run.Start.X, run.Start.Y);
            return FailWith("target_missed", "The child cursor is " + Math.Round(error, 1) + " px from the intended point (" + stopReason + "). Nothing else was sent.", result);
        }
        if (travel != null)
        {
            foreach (KeyValuePair<string, object> pair in travel)
            {
                if (!result.ContainsKey(pair.Key)) result[pair.Key] = pair.Value;
            }
        }
        result["x"] = ex;
        result["y"] = ey;
        result["start"] = Point(run.Start.X, run.Start.Y);
        result["target"] = Point((int)Math.Max(int.MinValue, Math.Min(int.MaxValue, tx)), (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, ty)));
        result["errorPx"] = Math.Round(error, 3);
        return PipJson.Ok(result);
    }
}
