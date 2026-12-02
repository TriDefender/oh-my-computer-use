using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Windows.Forms;

// Left-button drag for PipForm, split from pip-host.cs. The pipe worker thread
// calls DoDragOnWorker; every event is sent from the UI thread, which owns the
// input gate, so the lease is checked before every single step. The physical
// cursor is never touched: all input goes through IMsRdpInputSink.

// Pure drag geometry and stepping, free of WinForms so qa/drag-plan-test.cs can
// compile it without a message loop.
internal sealed class PipDragPlan
{
    internal const int DefaultDurationMs = 400;
    internal const int MinDurationMs = 100;
    internal const int MaxDurationMs = 3000;
    internal const int StepIntervalMs = 16;
    internal const int MaxSteps = 150;

    internal readonly int StartX;
    internal readonly int StartY;
    internal readonly int EndX;
    internal readonly int EndY;
    internal readonly int DurationMs;
    // Move targets after the press, in order. The last one is exactly the end point.
    internal readonly List<KeyValuePair<int, int>> Points = new List<KeyValuePair<int, int>>();
    // Sleep between two steps; rounded so the whole path takes about DurationMs.
    internal readonly int IntervalMs;

    private PipDragPlan(int sx, int sy, int ex, int ey, int durationMs)
    {
        StartX = sx;
        StartY = sy;
        EndX = ex;
        EndY = ey;
        DurationMs = durationMs;
        int steps = Math.Max(1, Math.Min(MaxSteps, (durationMs + StepIntervalMs / 2) / StepIntervalMs));
        for (int i = 1; i <= steps; i++)
        {
            // Integer arithmetic keeps every sample inside the [start, end] box.
            int x = sx + (int)((long)(ex - sx) * i / steps);
            int y = sy + (int)((long)(ey - sy) * i / steps);
            Points.Add(new KeyValuePair<int, int>(x, y));
        }
        IntervalMs = Math.Max(1, durationMs / steps);
    }

    // Returns null and fills plan when the request is valid; otherwise an error message.
    // A supplied durationMs outside 100..3000 is refused, never clamped; absent means 400.
    internal static string TryCreate(int sx, int sy, int ex, int ey, bool hasDuration, int durationMs, int width, int height, out PipDragPlan plan)
    {
        plan = null;
        if (width < 1 || height < 1) return "Child desktop size is unknown.";
        if (sx < 0 || sx >= width || sy < 0 || sy >= height || ex < 0 || ex >= width || ey < 0 || ey >= height)
        {
            return "Outside native child desktop.";
        }
        if (hasDuration && (durationMs < MinDurationMs || durationMs > MaxDurationMs))
        {
            return "durationMs must be " + MinDurationMs + ".." + MaxDurationMs + ".";
        }
        plan = new PipDragPlan(sx, sy, ex, ey, hasDuration ? durationMs : DefaultDurationMs);
        return null;
    }

    // Calls step(index, x, y) for every point while it returns true. Returns the
    // number of points acknowledged; anything below Points.Count means the run
    // stopped early, at that index.
    internal int Run(Func<int, int, int, bool> step)
    {
        int done = 0;
        while (done < Points.Count)
        {
            if (!step(done, Points[done].Key, Points[done].Value)) break;
            done++;
        }
        return done;
    }
}

internal sealed partial class PipForm
{
    // dragLock guards the three fields below, shared between the pipe worker and the UI thread.
    private readonly object dragLock = new object();
    private bool dragBusy;
    private bool dragHeld;
    private int dragLastX;
    private int dragLastY;
    // While dragHeld: the button actually pressed and the destination it went
    // to, so the release is that button's up and goes only to that child.
    private OwedRelease dragOwed;

    // Pipe worker thread. Presses the left button at (startX,startY), moves to
    // (endX,endY) over durationMs and releases. Nothing is sent until every
    // field has been validated. The result reports the last acknowledged point.
    internal string DoDragOnWorker(Dictionary<string, object> cmd)
    {
        string lease = PipJson.String(cmd, "lease", "");
        // The mode is read from this command only (see mode-contract.cs).
        HostModeDecision decision = HostModeDecision.Decide("drag", cmd);
        if (!decision.IsValid)
        {
            return decision.ToJson();
        }
        if (decision.UsesRelativeMotion)
        {
            return DoHumanDragOnWorker(cmd, lease);
        }
        PipDragPlan plan;
        string problem = ParseDragPlan(cmd, out plan);
        if (problem != null)
        {
            return PipJson.Fail("invalid_argument", problem);
        }

        lock (dragLock)
        {
            if (dragBusy)
            {
                return PipJson.Fail("drag_busy", "Another drag is in progress.");
            }
            dragBusy = true;
        }
        Dictionary<string, object> result = new Dictionary<string, object>();
        int done = 0;
        string failure = null;
        bool pressSent = false;
        bool pressUnknown = false;
        try
        {
            string refused = OnUi(delegate
            {
                string denial = RejectInput(lease);
                if (denial != null) return denial;
                // A release that failed earlier is retried before a new press.
                ReleaseDrag();
                lock (dragLock)
                {
                    if (dragHeld) return PipJson.Fail("drag_stuck", "The previous drag is still held at " + dragLastX + "," + dragLastY + ". Cut and resume, then retry.");
                }
                // Mark as held before the press: if the press fails midway the
                // release still runs, which is the safe side of a missed button up.
                MoveAgentPointer((uint)plan.StartX, (uint)plan.StartY);
                lock (dragLock)
                {
                    dragHeld = true;
                    dragOwed = new OwedRelease(OwedKind.Button, 0) { Destination = DestinationNow() };
                    dragLastX = plan.StartX;
                    dragLastY = plan.StartY;
                }
                pressUnknown = true;
                Input(delegate(IMsRdpInputSink sink) { return sink.SendMouseButtonEvent(0, -1, (uint)plan.StartX, (uint)plan.StartY); }, "drag-down");
                pressSent = true;
                pressUnknown = false;
                return null;
            });
            if (refused != null)
            {
                failure = refused;
            }
            else
            {
                // Give the remote side one interval to see the press before motion starts.
                Thread.Sleep(plan.IntervalMs);
                Stopwatch clock = Stopwatch.StartNew();
                done = plan.Run(delegate(int index, int x, int y)
                {
                    int due = (index + 1) * plan.IntervalMs;
                    int wait = due - (int)clock.ElapsedMilliseconds;
                    if (wait > 0) Thread.Sleep(wait);
                    failure = OnUi(delegate
                    {
                        string denial = RejectInput(lease);
                        if (denial == null) DragStep(x, y);
                        return denial;
                    });
                    return failure == null;
                });
                // Let the last point settle before the button comes up.
                Thread.Sleep(plan.IntervalMs);
            }
        }
        catch (Exception ex)
        {
            failure = PipJson.Fail("error", ex.GetBaseException().Message);
        }
        finally
        {
            // Always let the UI thread release at the last acknowledged point. No step is replayed.
            try
            {
                OnUi(delegate { ReleaseDrag(); return true; });
            }
            catch (Exception ex)
            {
                if (failure == null) failure = PipJson.Fail("error", "drag release failed: " + ex.GetBaseException().Message);
            }
            lock (dragLock)
            {
                result["released"] = !dragHeld;
                result["lastX"] = dragLastX;
                result["lastY"] = dragLastY;
                if (releaseWithheld != null) result["releaseWithheld"] = releaseWithheld;
                dragBusy = false;
            }
        }
        result["startX"] = plan.StartX;
        result["startY"] = plan.StartY;
        result["endX"] = plan.EndX;
        result["endY"] = plan.EndY;
        result["steps"] = done;
        result["durationMs"] = plan.DurationMs;
        result["sent"] = pressSent || done > 0;
        result["pressSent"] = pressSent;
        result["pressUnknown"] = pressUnknown;
        if (!(bool)result["released"])
        {
            if (failure == null) failure = PipJson.Fail("drag_stuck", "Button release was not acknowledged.");
            Dictionary<string, object> parsed = PipJson.Parse(failure);
            parsed["result"] = result;
            return new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(parsed);
        }
        if (failure != null) return failure;
        if (done != plan.Points.Count) return PipJson.Fail("drag_incomplete", "Drag stopped at step " + done + ".");
        return PipJson.Ok(result);
    }

    // Pipe worker. Human drag: the LEFT button is pressed where the child
    // session's real cursor is, the cursor travels by relative helper steps
    // along the line to start + (dx,dy) over durationMs, and the button is
    // released at the last confirmed real position. On a cut it stops there;
    // nothing is replayed and nothing absolute is ever sent.
    private string DoHumanDragOnWorker(Dictionary<string, object> cmd, string lease)
    {
        int dx = PipJson.Int(cmd, "dx", 0);
        int dy = PipJson.Int(cmd, "dy", 0);
        bool hasDuration = cmd.ContainsKey("durationMs") && cmd["durationMs"] != null;
        int duration = 0;
        if (hasDuration && (!TryInt(cmd, "durationMs", out duration) || duration < PipDragPlan.MinDurationMs || duration > PipDragPlan.MaxDurationMs))
        {
            return PipJson.Fail("invalid_argument", "durationMs must be " + PipDragPlan.MinDurationMs + ".." + PipDragPlan.MaxDurationMs + ".");
        }
        if (!hasDuration) duration = PipDragPlan.DefaultDurationMs;
        string button = PipJson.String(cmd, "button", "left");
        if (!string.Equals(button, "left", StringComparison.OrdinalIgnoreCase))
        {
            return PipJson.Fail("invalid_argument", "Only the left button can drag.");
        }
        string denied = OnUi(delegate { return RejectInput(lease); });
        if (denied != null) return denied;

        lock (dragLock)
        {
            if (dragBusy)
            {
                return PipJson.Fail("drag_busy", "Another drag is in progress.");
            }
            dragBusy = true;
        }
        Dictionary<string, object> result = new Dictionary<string, object>();
        string failure = null;
        bool pressSent = false;
        bool pressUnknown = false;
        RealCursor start = null;
        RealCursor last = null;
        HumanRun run = null;
        Dictionary<string, object> lastTravel = null;
        List<object> path = new List<object>();
        int steps = Math.Max(1, Math.Min(PipDragPlan.MaxSteps, (duration + HumanDragStepMs / 2) / HumanDragStepMs));
        int intervalMs = Math.Max(1, duration / steps);
        int done = 0;
        try
        {
            start = ReadRealCursor(null);
            if (start == null || !start.Visible)
            {
                failure = PipJson.Fail("cursor_unavailable", "The child session's real cursor could not be read; nothing was sent.");
            }
            else
            {
                string notCaptured;
                run = HumanRun.Begin(this, lease, start, out notCaptured);
                if (run == null)
                {
                    failure = DragFocusFailure(notCaptured, start);
                }
                else
                {
                    int sx = start.X;
                    int sy = start.Y;
                    string refused = OnUi(delegate
                    {
                        string refusal = RejectCode(lease) ?? run.InTurnProblem();
                        if (refusal != null) return HumanKeyboardStop(refusal, null);
                        // A release that failed earlier is retried before a new press.
                        ReleaseDrag();
                        lock (dragLock)
                        {
                            if (dragHeld) return PipJson.Fail("drag_stuck", "The previous drag is still held at " + dragLastX + "," + dragLastY + ". Cut and resume, then retry.");
                            // Marked as held before the press: a failed press still gets the release.
                            dragHeld = true;
                            dragOwed = new OwedRelease(OwedKind.Button, 0) { Destination = ActionContext.DestinationOf(run.Context) };
                            dragLastX = sx;
                            dragLastY = sy;
                        }
                        MarkRealPointer(sx, sy);
                        pressUnknown = true;
                        Input(delegate(IMsRdpInputSink sink) { return sink.SendMouseButtonEvent(0, -1, (uint)sx, (uint)sy); }, "human-drag-down");
                        pressSent = true;
                        pressUnknown = false;
                        return null;
                    });
                    if (refused != null)
                    {
                        failure = DragFocusFailure(refused, run.LastFocus);
                    }
                    else
                    {
                        // The press itself may activate the window under the cursor:
                        // from here the foreground is reported, the session,
                        // console, helper and lease are still enforced per step.
                        run.StrictFocus = false;
                        // Give the remote side one interval to see the press before motion starts.
                        SleepBounded(intervalMs);
                        Stopwatch clock = Stopwatch.StartNew();
                        last = start;
                        for (int i = 1; i <= steps; i++)
                        {
                            // Integer arithmetic keeps every step target on the [start, end] line.
                            int stepX = sx + (int)((long)dx * i / steps);
                            int stepY = sy + (int)((long)dy * i / steps);
                            RealCursor stepEnd;
                            Dictionary<string, object> travel;
                            failure = Travel(run, stepX - last.X, stepY - last.Y, HumanDragStepSends, 10, out stepEnd, out travel);
                            if (failure != null)
                            {
                                failure = DragFocusFailure(failure, run.LastFocus);
                                break;
                            }
                            last = stepEnd;
                            lastTravel = travel;
                            done = i;
                            path.Add(Point(stepEnd.X, stepEnd.Y));
                            int lx = stepEnd.X;
                            int ly = stepEnd.Y;
                            OnUi(delegate
                            {
                                lock (dragLock)
                                {
                                    dragLastX = lx;
                                    dragLastY = ly;
                                }
                                MarkRealPointer(lx, ly);
                                return true;
                            });
                            int due = i * intervalMs;
                            int wait = due - (int)clock.ElapsedMilliseconds;
                            // Bounded and cut-interruptible: the next Travel step
                            // re-checks the gate and the context before it moves.
                            if (wait > 0) SleepBounded(wait);
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            // A sink refusal (hr < 0) is a transport failure of the event in
            // flight: nothing went out, so the press is not unknown. Anything
            // else is an error and the press may have gone out.
            if (ex.GetBaseException() is InvalidOperationException && !pressSent)
            {
                // The press itself was refused: nothing went out, so nothing
                // is held and the cleanup below sends no button-up.
                pressUnknown = false;
                lock (dragLock)
                {
                    dragHeld = false;
                    dragOwed = null;
                }
            }
            failure = PipJson.Fail(ex.GetBaseException() is InvalidOperationException ? PacedTyping.StopSendFailed : "error", ex.GetBaseException().Message);
        }
        finally
        {
            // Always let the UI thread release at the last acknowledged real position. No step is replayed.
            try
            {
                OnUi(delegate { ReleaseDrag(); return true; });
            }
            catch (Exception ex)
            {
                if (failure == null) failure = PipJson.Fail("error", "drag release failed: " + ex.GetBaseException().Message);
            }
            lock (dragLock)
            {
                result["released"] = !dragHeld;
                result["lastX"] = dragLastX;
                result["lastY"] = dragLastY;
                if (releaseWithheld != null) result["releaseWithheld"] = releaseWithheld;
                dragBusy = false;
            }
        }
        result["sent"] = pressSent || done > 0;
        if (start == null)
        {
            // Nothing was pressed: the failure above says why.
            return FailWithResult(failure ?? PipJson.Fail(StopCodes.CursorUnavailable, "The child session's real cursor could not be read."), result);
        }
        long tx = (long)start.X + dx;
        long ty = (long)start.Y + dy;
        result["startX"] = start.X;
        result["startY"] = start.Y;
        result["endX"] = tx;
        result["endY"] = ty;
        result["steps"] = done;
        result["durationMs"] = duration;
        result["path"] = path;
        object health;
        if (lastTravel != null && lastTravel.TryGetValue("inputHealth", out health)) result["inputHealth"] = health;
        // What really went out: the press (acknowledged, or unknown when the
        // transport threw), the move steps acknowledged by the helper, and
        // whether the button-up was acknowledged (released, above).
        result["sent"] = pressSent || done > 0;
        result["pressSent"] = pressSent;
        result["pressUnknown"] = pressUnknown;
        if (last != null && run != null)
        {
            result["focusChanged"] = !run.Context.SameFocus(Reading(run.Context.Session, last));
        }
        if (!(bool)result["released"])
        {
            if (failure == null) failure = PipJson.Fail("drag_stuck", "Button release was not acknowledged.");
        }
        if (failure != null)
        {
            // The failure code stays (disarmed, stale_input, ...); the result says where it really stopped.
            // The root's sent facts are the DRAG's (press, steps), not those of the one step that failed.
            Dictionary<string, object> parsed = PipJson.Parse(failure);
            bool stepUnknown = IsTrue(parsed, "sentUnknown");
            parsed["result"] = result;
            parsed["sent"] = result["sent"];
            parsed["sentUnknown"] = pressUnknown || stepUnknown;
            parsed["pressSent"] = pressSent;
            return new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(parsed);
        }
        if (last == null)
        {
            return PipJson.Fail("cursor_unavailable", "The drag did not run.");
        }
        long rx = tx - last.X;
        long ry = ty - last.Y;
        int rsx = (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, rx));
        int rsy = (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, ry));
        double error = Distance(rsx, rsy);
        result["errorPx"] = Math.Round(error, 3);
        if (done != steps || error > HumanTolerancePx)
        {
            Dictionary<string, object> miss = new Dictionary<string, object>();
            miss["lastConfirmed"] = Point(last.X, last.Y);
            miss["residual"] = Point(rsx, rsy);
            miss["errorPx"] = Math.Round(error, 3);
            miss["stopReason"] = lastTravel == null ? "not_started" : PipJson.String(lastTravel, "stopReason", "readback_moved");
            miss["target"] = Point((int)Math.Max(int.MinValue, Math.Min(int.MaxValue, tx)), (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, ty)));
            miss["result"] = result;
            return FailWith("target_missed", "The drag ended " + Math.Round(error, 1) + " px short of the intended point. The button was released there.", miss);
        }
        return PipJson.Ok(result);
    }

    private static string DragFocusFailure(string failure, RealCursor cursor)
    {
        Dictionary<string, object> reply = ParseReply(failure);
        if (cursor == null || !cursor.ForegroundKnown || !cursor.FocusQuerySucceeded || cursor.FocusResolved ||
            reply == null || PipJson.String(reply, "code", "") != StopCodes.FocusUnverified) return failure;
        reply["reason"] = "focus_hwnd_unresolvable_class";
        if (!string.IsNullOrEmpty(cursor.FocusClass)) reply["focusClass"] = cursor.FocusClass;
        reply["hint"] = "Use a Fast-mode drag or Shift+arrow keys for text selection.";
        return PipJson.Of(reply);
    }

    private string ParseDragPlan(Dictionary<string, object> cmd, out PipDragPlan plan)
    {
        plan = null;
        int sx, sy, ex, ey;
        if (!TryInt(cmd, "startX", out sx) || !TryInt(cmd, "startY", out sy) || !TryInt(cmd, "endX", out ex) || !TryInt(cmd, "endY", out ey))
        {
            return "startX, startY, endX and endY are required integers.";
        }
        string button = PipJson.String(cmd, "button", "left");
        if (!string.Equals(button, "left", StringComparison.OrdinalIgnoreCase))
        {
            return "Only the left button can drag.";
        }
        bool hasDuration = cmd.ContainsKey("durationMs") && cmd["durationMs"] != null;
        int duration = 0;
        if (hasDuration && !TryInt(cmd, "durationMs", out duration))
        {
            return "durationMs must be an integer.";
        }
        return PipDragPlan.TryCreate(sx, sy, ex, ey, hasDuration, duration, desktopWidth, desktopHeight, out plan);
    }

    // True only for a whole number that fits in int. A fractional or non-numeric value is refused, not rounded.
    private static bool TryInt(Dictionary<string, object> cmd, string key, out int value)
    {
        value = 0;
        object raw;
        if (!cmd.TryGetValue(key, out raw) || raw == null) return false;
        long whole;
        if (!TryWhole(raw, out whole) || whole < int.MinValue || whole > int.MaxValue) return false;
        value = (int)whole;
        return true;
    }

    private static bool TryWhole(object raw, out long whole)
    {
        whole = 0;
        if (raw is int) whole = (int)raw;
        else if (raw is short) whole = (short)raw;
        else if (raw is long) whole = (long)raw;
        else if (raw is decimal)
        {
            decimal m = (decimal)raw;
            if (decimal.Truncate(m) != m) return false;
            if (m < long.MinValue || m > long.MaxValue) return false;
            whole = (long)m;
        }
        else if (raw is double)
        {
            double d = (double)raw;
            if (d != Math.Floor(d) || d < long.MinValue || d >= long.MaxValue) return false;
            whole = (long)d;
        }
        else if (raw is string) return long.TryParse((string)raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out whole);
        else return false;
        return true;
    }

    // A failure reply with the drag's factual result attached at the root.
    private static string FailWithResult(string failure, Dictionary<string, object> result)
    {
        Dictionary<string, object> root = PipJson.Parse(failure);
        foreach (KeyValuePair<string, object> pair in result)
        {
            root[pair.Key] = pair.Value;
        }
        return new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(root);
    }

    // UI thread only: one acknowledged move. The marker and the last acknowledged point move together.
    private void DragStep(int x, int y)
    {
        MoveAgentPointer((uint)x, (uint)y);
        lock (dragLock)
        {
            dragLastX = x;
            dragLastY = y;
        }
    }

    // UI thread only. Releases the left button at the last acknowledged point and
    // never re-sends a drag step. The lease is not required: letting go is what a
    // cut asks for. If the release fails the state is kept so the next call retries.
    internal void ReleaseDrag()
    {
        int x, y, button;
        OwedRelease owedButton;
        lock (dragLock)
        {
            if (!dragHeld) return;
            x = dragLastX;
            y = dragLastY;
            button = dragOwed == null ? 0 : dragOwed.Key;
            owedButton = dragOwed;
        }
        // The run's own release (the "Run" authority): only to the child the
        // button was pressed in. A changed or unverifiable destination keeps
        // the button owed; it is reported and a later guarded cleanup (cut,
        // or the next valid request) releases it when the child is the same.
        string reason;
        if (owedButton != null && !DestinationStill(owedButton, out reason))
        {
            releaseWithheld = reason;
            SetStatus("拖动未释放：目标会话已变化");
            return;
        }
        releaseWithheld = null;
        try
        {
            Input(delegate(IMsRdpInputSink sink) { return sink.SendMouseButtonEvent(button, 0, (uint)x, (uint)y); }, "drag-up");
        }
        catch (Exception)
        {
            SetStatus("拖动未释放，下次操作时重试");
            return;
        }
        lock (dragLock)
        {
            dragHeld = false;
            dragOwed = null;
        }
    }

    // Why the last ReleaseDrag sent nothing (a StopCodes code), or null.
    private string releaseWithheld;

    private T OnUi<T>(Func<T> call)
    {
        // Test seam (qa/human-adapter-test.cs): run the turn on the calling
        // thread. Null in production.
        if (seamUi != null) return (T)seamUi(call);
        if (IsDisposed || !IsHandleCreated || Disposing) throw new InvalidOperationException("pip window is gone");
        return (T)Invoke(call);
    }
}
