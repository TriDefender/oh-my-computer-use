using System;
using System.Collections.Generic;
internal sealed class HostModeDecision
{
    internal readonly string Command;
    // "fast" or "human" when IsValid, else null.
    internal readonly string Mode;
    internal readonly bool IsValid;
    // True for the six input tools; observation commands have no mode.
    internal readonly bool IsInputTool;
    // Human click/move/drag/scroll: the action starts from the child session's
    // real cursor, read at the start of the action.
    internal readonly bool IsMouse;
    // Human move/drag: the pointer travels by relative motion inside the child session.
    internal readonly bool UsesRelativeMotion;
    // Human type/key: per-unit lease check and TypingDelay pacing.
    internal readonly bool IsKeyboard;
    // Null when valid; otherwise the contract's verdict (code, message, lists).
    internal readonly ModeVerdict Verdict;

    private HostModeDecision(string command, string mode, bool input, bool mouse, bool relative, bool keyboard, ModeVerdict verdict)
    {
        Command = command;
        Mode = mode;
        IsValid = verdict.Ok;
        IsInputTool = input;
        IsMouse = mouse;
        UsesRelativeMotion = relative;
        IsKeyboard = keyboard;
        Verdict = verdict;
    }

    public string ErrorCode
    {
        get { return IsValid ? null : Verdict.Code; }
    }

    // Same shape the bridge returns, so a caller sees one error format whether
    // the bridge or the host refused the call.
    public string ToJson()
    {
        return IsValid ? "{\"ok\":true}" : Verdict.ToJson();
    }

    // `command` is the host's short command name (click, move, type, key, drag,
    // scroll, status, windows, tree, shot, rect, screenshot, window_shot).
    public static HostModeDecision Decide(string command, IDictionary<string, object> args)
    {
        string name = command == null ? "" : command;
        bool input = ModeContract.IsInputTool(name);
        ModeVerdict verdict = ModeContract.Validate(name, args);
        if (!verdict.Ok)
        {
            return new HostModeDecision(name, null, input, false, false, false, verdict);
        }
        bool human = input && ModeContract.ReadMode(args) == ModeContract.Human;
        bool mouse = human && (name == "click" || name == "move" || name == "drag" || name == "scroll");
        bool relative = human && (name == "move" || name == "drag");
        bool keyboard = human && (name == "type" || name == "key");
        // An observation tool has no mode at all.
        return new HostModeDecision(name, input ? ModeContract.ReadMode(args) : null, input, mouse, relative, keyboard, verdict);
    }
}

// One cua_key chord as an ordered list of press/release steps, and the answer to
// "which keys are still down if the chord stops here". Pure, so the modifier
// cleanup is table-tested without a sink.
internal sealed class KeyChord
{
    internal const int VkShift = 0x10;
    internal const int VkControl = 0x11;
    internal const int VkMenu = 0x12;
    internal const int VkLwin = 0x5B;

    internal sealed class Step
    {
        public readonly int Vk;
        public readonly bool Down;

        internal Step(int vk, bool down)
        {
            Vk = vk;
            Down = down;
        }
    }

    // Modifiers in the order they are pressed; released in reverse order.
    internal static readonly int[] ModifierOrder = { VkLwin, VkControl, VkMenu, VkShift };

    // Press and release steps in order. Never null.
    internal readonly List<Step> Steps = new List<Step>();

    private KeyChord()
    {
    }

    // The same sequence the fast path sends: win, ctrl, alt, shift down, key
    // down and up, then shift, alt, ctrl, win up.
    internal static KeyChord Create(int vk, bool win, bool ctrl, bool alt, bool shift)
    {
        KeyChord chord = new KeyChord();
        if (win) chord.Press(VkLwin);
        if (ctrl) chord.Press(VkControl);
        if (alt) chord.Press(VkMenu);
        if (shift) chord.Press(VkShift);
        chord.Press(vk);
        chord.Release(vk);
        if (shift) chord.Release(VkShift);
        if (alt) chord.Release(VkMenu);
        if (ctrl) chord.Release(VkControl);
        if (win) chord.Release(VkLwin);
        return chord;
    }

    private void Press(int vk)
    {
        Steps.Add(new Step(vk, true));
    }

    private void Release(int vk)
    {
        Steps.Add(new Step(vk, false));
    }

    // Keys still held after the first `done` steps ran (0..Steps.Count), last
    // pressed first. These are the key-up events an interrupted chord owes.
    internal List<int> HeldAfter(int done)
    {
        List<int> held = new List<int>();
        for (int i = 0; i < done && i < Steps.Count; i++)
        {
            Step step = Steps[i];
            held.RemoveAll(delegate(int vk) { return vk == step.Vk; });
            if (step.Down)
            {
                held.Add(step.Vk);
            }
        }
        held.Reverse();
        return held;
    }

    // The release steps for everything held after `done` steps, in the order
    // they must be sent. Empty when nothing is held.
    internal List<Step> CleanupAfter(int done)
    {
        List<Step> cleanup = new List<Step>();
        foreach (int vk in HeldAfter(done))
        {
            cleanup.Add(new Step(vk, false));
        }
        return cleanup;
    }
}
