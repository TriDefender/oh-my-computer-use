using System;
using System.Collections.Generic;
using System.Threading;

// Pure rules for the human (per-action) input paths of the host. No UI, no
// pipe, no clock: every decision here is table-testable (qa/human-guard-test.cs)
// and the host only supplies the readings.
//
// 1. ActionContext  - what one human action captured when it started (the
//                     ORIGINAL lease and the exact identity of the child it
//                     was planned for) and whether a later reading is still
//                     the same child, console, helper and foreground window.
// 2. KeyRequest     - a cua_key request is a whole virtual-key number plus
//                     real booleans, or it is refused. vk:true is never a key.
// 3. WindowMap      - a window-relative fast click maps inside the child
//                     desktop or is refused; it is never silently placed
//                     somewhere else.

// Short codes, used unchanged as the pipe reply's "code".
internal static class StopCodes
{
    public const string Disarmed = "disarmed";
    public const string StaleInput = "stale_input";
    public const string NotConnected = "not_connected";
    public const string SessionChanged = "session_changed";
    public const string ConsoleChanged = "console_changed";
    public const string HelperChanged = "helper_changed";
    public const string FocusChanged = "focus_changed";
    public const string FocusUnverified = "focus_unverified";
    public const string ContextUnverified = "context_unverified";
    public const string CursorUnavailable = "cursor_unavailable";
    public const string CursorMoved = "cursor_moved";
    public const string RunTimeout = "run_timeout";
    public const string SendFailed = PacedTyping.StopSendFailed;
    public const string InvalidText = PacedTyping.StopInvalidText;
    public const string Aborted = PacedTyping.StopAborted;
    public const string Cancelled = PacedTyping.StopCancelled;
    public const string Invalidated = PacedTyping.StopInvalidated;
    public const string InputStuck = "input_stuck";
    public const string InputBusy = "input_busy";

    public static string Message(string code)
    {
        switch (code)
        {
            case Disarmed: return "AI input is cut.";
            case StaleInput: return "Discard this request. New actions require the current status lease.";
            case NotConnected: return "Child transport is not ready.";
            case SessionChanged: return "The child session changed; nothing further was sent.";
            case ConsoleChanged: return "The active console session changed; nothing further was sent.";
            case HelperChanged: return "The child session helper changed; nothing further was sent.";
            case FocusChanged: return "The child foreground window or focused control changed; nothing further was sent.";
            case "input_elevation_denied": return "The target is elevated above the child helper. For a click, use plain desktop x,y without hwnd.";
            case "input_degraded": return "Child injection failed cursor readback. Retry a Human move to check recovery, or reconnect the child session.";
            case "input_refused": return "The child desktop did not accept the input.";
            case FocusUnverified: return "The child foreground window could not be verified; nothing further was sent.";
            case ContextUnverified: return "The child session identity could not be verified; nothing was sent.";
            case CursorUnavailable: return "The child session's real cursor could not be read; nothing was sent.";
            case CursorMoved: return "The child cursor moved before the press; nothing was pressed.";
            case RunTimeout: return "The action exceeded its time budget; nothing further was sent.";
            case SendFailed: return "The child transport rejected an event; nothing further was sent.";
            case InvalidText: return "text holds an unpaired UTF-16 surrogate; nothing was sent.";
            case Aborted: return "The action was aborted by a failing check; nothing further was sent.";
            case Cancelled: return "The action was cancelled; nothing further was sent.";
            case InputStuck: return "Earlier input could not be released; nothing new is sent until it is.";
            case InputBusy: return "Another input action is running; nothing was queued or replayed.";
            default: return "The action was stopped; nothing further was sent.";
        }
    }
}

internal sealed class ActionContext
{
    // The lease the request carried. Never the gate's current lease.
    public string Lease;
    // Child session the action was planned for, and the console session that
    // was active when it started.
    public uint Session;
    public uint Console;
    public int HostSession;
    // The helper process that read the focus, and what it saw in the child.
    public int HelperPid;
    public int HelperSession;
    public long Foreground;
    public int ForegroundPid;
    // The thread that owns the foreground window and the control that really
    // has keyboard focus inside it (GetGUIThreadInfo.hwndFocus with its class
    // and control id). Two edit boxes in one window differ here, not in
    // Foreground.
    public int ForegroundThread;
    public long FocusHwnd;
    public string FocusClass;
    public int FocusCtrlId;
    // True only when the helper could name a focused control distinct from
    // the top-level window. Without it a same-window focus move (edit A ->
    // edit B) is invisible, so the reading cannot vouch for the focus.
    public bool FocusResolved;

    // A reading with only the session facts (what can be read without the
    // helper) is finished by Fill; until then the focus is unverified.
    public bool FocusKnown;

    public void Fill(int helperPid, int helperSession, long foreground, int foregroundPid)
    {
        FillFocus(helperPid, helperSession, foreground, foregroundPid, 0, 0, null, 0, false);
    }

    // The full reading. A false `resolved` keeps FocusKnown false: an
    // unresolved focus is an unknown focus.
    public void FillFocus(int helperPid, int helperSession, long foreground, int foregroundPid, int foregroundThread,
        long focusHwnd, string focusClass, int focusCtrlId, bool resolved)
    {
        HelperPid = helperPid;
        HelperSession = helperSession;
        Foreground = foreground;
        ForegroundPid = foregroundPid;
        ForegroundThread = foregroundThread;
        FocusHwnd = focusHwnd;
        FocusClass = focusClass;
        FocusCtrlId = focusCtrlId;
        FocusResolved = resolved;
        FocusKnown = resolved;
    }

    // Null when `now` is the same child, console, host, helper and (when
    // `strictFocus`) the same foreground window as this capture; otherwise the
    // StopCodes code that says what changed. A null or incomplete reading is
    // never accepted: it is focus_unverified / context_unverified.
    public string Problem(ActionContext now, bool strictFocus)
    {
        if (now == null) return StopCodes.ContextUnverified;
        if (now.Session != Session) return StopCodes.SessionChanged;
        if (now.Console != Console) return StopCodes.ConsoleChanged;
        if (now.HostSession != HostSession) return StopCodes.ContextUnverified;
        if (!now.FocusKnown)
        {
            return strictFocus ? StopCodes.FocusUnverified : null;
        }
        if (now.HelperSession != Session || now.HelperPid <= 0) return StopCodes.HelperChanged;
        if (now.HelperPid != HelperPid) return StopCodes.HelperChanged;
        if (strictFocus && !SameFocus(now))
        {
            return StopCodes.FocusChanged;
        }
        return null;
    }

    // The destination part of a context (child session, console, host
    // session, helper process) without any focus: what an owed release is
    // recorded against.
    public static ActionContext DestinationOf(ActionContext context)
    {
        ActionContext d = new ActionContext();
        d.Session = context.Session;
        d.Console = context.Console;
        d.HostSession = context.HostSession;
        d.HelperPid = context.HelperPid;
        d.FocusKnown = context.FocusKnown;
        d.Foreground = context.Foreground;
        d.ForegroundPid = context.ForegroundPid;
        d.ForegroundThread = context.ForegroundThread;
        d.FocusHwnd = context.FocusHwnd;
        d.FocusCtrlId = context.FocusCtrlId;
        d.FocusClass = context.FocusClass;
        return d;
    }

    // Null when the reading names the same child session, console and host
    // session as this destination; else the StopCodes code. Focus is not
    // compared: a key-up is not aimed at a control.
    public string DestinationProblem(ActionContext now)
    {
        if (now == null) return StopCodes.ContextUnverified;
        if (now.Session != Session) return StopCodes.SessionChanged;
        if (now.Console != Console) return StopCodes.ConsoleChanged;
        if (now.HostSession != HostSession) return StopCodes.ContextUnverified;
        return null;
    }

    // True when "now" names the same foreground window, thread and focused
    // control as this capture (both resolved). A null or unresolved reading
    // control as this capture (both resolved). A null or unresolved reading
    // is never the same focus.
    public bool SameFocus(ActionContext now)
    {
        return now != null && now.FocusKnown && FocusKnown
            && now.Foreground == Foreground && now.ForegroundPid == ForegroundPid
            && now.ForegroundThread == ForegroundThread
            && now.FocusHwnd == FocusHwnd && now.FocusCtrlId == FocusCtrlId
            && string.Equals(now.FocusClass, FocusClass, StringComparison.Ordinal);
    }
}

// (see the comment on TryParse for the accepted shapes).
internal sealed class KeyRequest
{
    public const int MinVk = 1;
    public const int MaxVk = 254;

    public readonly int Vk;
    public readonly bool Win;
    public readonly bool Ctrl;
    public readonly bool Alt;
    public readonly bool Shift;

    private KeyRequest(int vk, bool win, bool ctrl, bool alt, bool shift)
    {
        Vk = vk;
        Win = win;
        Ctrl = ctrl;
        Alt = alt;
        Shift = shift;
    }

    public KeyChord Chord()
    {
        return KeyChord.Create(Vk, Win, Ctrl, Alt, Shift);
    }

    // True only for a request whose vk is a whole number in 1..254 and whose
    // modifiers are absent, null, booleans, or the strings "true"/"false"
    // (the legacy encoding PipJson.Bool accepts). Anything else - true, a
    // fraction, a numeric string, 0, 255 - is refused with `problem`, and the
    // caller sends nothing. A boolean vk is the documented failure: without
    // this check Convert.ToInt32(true) is 1, a mouse-button keystroke.
    public static bool TryParse(IDictionary<string, object> request, out KeyRequest key, out string problem)
    {
        key = null;
        problem = null;
        if (request == null)
        {
            problem = "key requires vk (1..254) and boolean modifiers.";
            return false;
        }
        object raw;
        long vk;
        if (!request.TryGetValue("vk", out raw) || raw == null || !ModeContract.TryNumber(raw, MinVk, MaxVk, out vk))
        {
            problem = "vk must be a whole number in " + MinVk + ".." + MaxVk + "; booleans, strings and fractions are refused, never coerced.";
            return false;
        }
        bool win, ctrl, alt, shift;
        if (!TryModifier(request, "win", out win, out problem) || !TryModifier(request, "ctrl", out ctrl, out problem)
            || !TryModifier(request, "alt", out alt, out problem) || !TryModifier(request, "shift", out shift, out problem))
        {
            return false;
        }
        key = new KeyRequest((int)vk, win, ctrl, alt, shift);
        return true;
    }

    private static bool TryModifier(IDictionary<string, object> request, string name, out bool value, out string problem)
    {
        value = false;
        problem = null;
        object raw;
        if (!request.TryGetValue(name, out raw) || raw == null)
        {
            return true;
        }
        if (raw is bool)
        {
            value = (bool)raw;
            return true;
        }
        string text = raw as string;
        if (text == "true")
        {
            value = true;
            return true;
        }
        if (text == "false")
        {
            return true;
        }
        problem = name + " must be true or false; got " + ModeContract.Describe(raw) + ".";
        return false;
    }
}

internal static class WindowMap
{
    // Maps a window-relative point (x,y in a shotWidth x shotHeight image of
    // the window at left,top sized w x h) to native child desktop coordinates.
    // The documented fallback (a shot size below 1 means the window size) is
    // kept. Everything else that would not land on the child desktop is a
    // problem, never a point somewhere else: a zero or negative window size,
    // a negative result, a point past the desktop.
    public static string TryMap(int left, int top, int w, int h, int x, int y, int shotWidth, int shotHeight,
        int desktopWidth, int desktopHeight, out uint dx, out uint dy)
    {
        dx = 0;
        dy = 0;
        if (w < 1 || h < 1) return "window rect unavailable";
        if (desktopWidth < 1 || desktopHeight < 1) return "Child desktop size is unknown.";
        int sw = shotWidth < 1 ? w : shotWidth;
        int sh = shotHeight < 1 ? h : shotHeight;
        long px = left + (long)x * w / sw;
        long py = top + (long)y * h / sh;
        if (px < 0 || py < 0 || px >= desktopWidth || py >= desktopHeight)
        {
            return "Outside native child desktop.";
        }
        dx = (uint)px;
        dy = (uint)py;
        return null;
    }
}

// True for stop codes that mean the child the action was planned for is no
// longer the one that would receive an event: nothing may be sent to it any
// more, not even a release. A release then stays owed and is reported.
internal static class StopCodesExtensions
{
    public static bool ContextLost(string code)
    {
        return code == StopCodes.SessionChanged || code == StopCodes.ConsoleChanged || code == StopCodes.HelperChanged
            || code == StopCodes.ContextUnverified;
    }
}

// One input action at a time per host. A second input command that arrives
// while one runs is refused (input_busy), never queued: a queued command
// would run later against a lease and a child state nobody re-checked.
// Observation commands do not use the lane. Thread-safe, no UI.
internal sealed class InputLane
{
    private int busy;

    public bool TryEnter()
    {
        return Interlocked.CompareExchange(ref busy, 1, 0) == 0;
    }

    public void Exit()
    {
        Interlocked.Exchange(ref busy, 0);
    }

    public bool Busy
    {
        get { return Interlocked.CompareExchange(ref busy, 0, 0) == 1; }
    }
}
