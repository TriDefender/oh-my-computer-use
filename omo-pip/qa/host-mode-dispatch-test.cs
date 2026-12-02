using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

// Run: host-mode-dispatch-test.exe. Exit code 0 = all checks pass. Pure: the
// host's per-action dispatch decision (HostModeDecision.Decide) and the key
// chord cleanup (KeyChord) are table-tested without WinForms, a pipe or input.
// Decide is the host's third mode check; the same ModeContract rules are the
// bridge's second check, so the expectations here mirror mode-contract-test.
// Compile (temp dir):
//   csc /nologo /warnaserror+ /main:HostModeDispatchTest /r:System.Core.dll
//       /r:System.Web.Extensions.dll /out:host-mode-dispatch-test.exe
//       human-dispatch.cs mode-contract.cs qa\host-mode-dispatch-test.cs
internal static class HostModeDispatchTest
{
    private static int failed;
    private static int passed;

    private static Dictionary<string, object> Args(params object[] pairs)
    {
        Dictionary<string, object> map = new Dictionary<string, object>();
        for (int i = 0; i < pairs.Length; i += 2)
        {
            map[(string)pairs[i]] = pairs[i + 1];
        }
        return map;
    }

    private static Dictionary<string, object> Without(Dictionary<string, object> map, string key)
    {
        Dictionary<string, object> copy = new Dictionary<string, object>(map);
        copy.Remove(key);
        return copy;
    }

    private static int Main()
    {
        try
        {
            FastIsTheDefault();
            HumanMouse();
            HumanKeyboard();
            HumanRefusesEveryTargetOnAllSix();
            InvalidMode();
            ObservationTools();
            FastWithHumanKeys();
            NumericBoundary();
            KeyChordPlan();
            KeyChordCleanup();
        }
        catch (Exception ex)
        {
            failed++;
            Console.WriteLine("FAIL unexpected exception: " + ex);
        }
        Console.WriteLine(passed + " passed, " + failed + " failed");
        return failed == 0 ? 0 : 1;
    }

    // ---- dispatch table -----------------------------------------------------------

    private sealed class Row
    {
        public string Label;
        public string Command;
        public Dictionary<string, object> Args;
        public bool Valid;
        public string Mode;      // expected Mode when valid
        public string Code;      // expected ErrorCode when invalid
        public bool Mouse;
        public bool Relative;
        public bool Keyboard;
    }

    private static void Expect(Row row)
    {
        Dictionary<string, object> before = new Dictionary<string, object>(row.Args ?? new Dictionary<string, object>());
        row.Args = row.Args ?? new Dictionary<string, object>();
        HostModeDecision d = HostModeDecision.Decide(row.Command, row.Args);
        bool pass = d.IsValid == row.Valid && d.Command == (row.Command ?? "")
            && d.ErrorCode == (row.Valid ? null : row.Code)
            && (row.Valid ? d.Mode == row.Mode : d.Mode == null)
            && d.IsMouse == row.Mouse && d.UsesRelativeMotion == row.Relative && d.IsKeyboard == row.Keyboard
            && d.IsInputTool == ModeContract.IsInputTool(row.Command);
        // The decision must not touch the arguments: the command is forwarded as parsed.
        pass &= before.Count == row.Args.Count;
        foreach (KeyValuePair<string, object> pair in before)
        {
            object value;
            pass &= row.Args.TryGetValue(pair.Key, out value) && (value == null ? pair.Value == null : value.Equals(pair.Value));
        }
        if (row.Valid)
        {
            pass &= d.ToJson() == "{\"ok\":true}";
        }
        else
        {
            // Same shape the bridge answers with: ok, code, message, tool, lists.
            Dictionary<string, object> payload = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(d.ToJson());
            object ok;
            object code;
            object tool;
            object message;
            object forbidden;
            object missing;
            pass &= payload.TryGetValue("ok", out ok) && !(bool)ok
                && payload.TryGetValue("code", out code) && (string)code == row.Code
                && payload.TryGetValue("tool", out tool) && (string)tool == (row.Command ?? "")
                && payload.TryGetValue("message", out message) && ((string)message).Length > 0
                && payload.TryGetValue("forbidden", out forbidden) && payload.TryGetValue("missing", out missing)
                && ((System.Array)forbidden).Length == d.Verdict.Forbidden.Length
                && ((System.Array)missing).Length == d.Verdict.Missing.Length;
            // The bridge's verdict and the host's are one and the same.
            ModeVerdict bridge = ModeContract.Validate(row.Command, row.Args);
            pass &= bridge.ToJson() == d.ToJson();
        }
        Check(row.Label, pass);
    }

    private static void Valid(string label, string command, Dictionary<string, object> args, string mode, bool mouse, bool relative, bool keyboard)
    {
        Expect(new Row { Label = label, Command = command, Args = args, Valid = true, Mode = mode, Mouse = mouse, Relative = relative, Keyboard = keyboard });
    }

    private static void Invalid(string label, string command, Dictionary<string, object> args, string code)
    {
        Expect(new Row { Label = label + " -> " + code, Command = command, Args = args, Valid = false, Code = code });
    }

    private static readonly string[] InputTools = { "click", "move", "type", "key", "drag", "scroll" };

    private static void FastIsTheDefault()
    {
        Dictionary<string, object>[] fast = {
            Args("x", 5, "y", 6, "lease", "L"),
            Args("x", 5, "y", 6, "lease", "L"),
            Args("text", "hi", "lease", "L"),
            Args("vk", 13, "ctrl", true, "lease", "L"),
            Args("startX", 1, "startY", 2, "endX", 3, "endY", 4, "lease", "L"),
            Args("x", 1, "y", 2, "delta", 120, "lease", "L")
        };
        for (int i = 0; i < InputTools.Length; i++)
        {
            string tool = InputTools[i];
            Valid(tool + " with mode omitted is fast, plain sink path", tool, fast[i], "fast", false, false, false);
            Dictionary<string, object> explicitFast = new Dictionary<string, object>(fast[i]);
            explicitFast["mode"] = "fast";
            Valid(tool + " with mode fast is the same decision as omitted", tool, explicitFast, "fast", false, false, false);
            // Click and move need x,y in fast mode (the host would otherwise
            // default them to 0,0); the other four keep their host defaults.
            if (tool == "click" || tool == "move" || tool == "drag" || tool == "type" || tool == "key")
            {
                Invalid(tool + " with empty arguments is fast without its coordinates", tool, new Dictionary<string, object>(), "invalid_mode_arguments");
                Invalid(tool + " with null arguments is fast without its coordinates", tool, null, "invalid_mode_arguments");
            }
            else
            {
                Valid(tool + " with empty arguments is fast (host defaults apply later)", tool, new Dictionary<string, object>(), "fast", false, false, false);
                Valid(tool + " with null arguments is fast", tool, null, "fast", false, false, false);
            }
        }
        Valid("fast scroll with x,y omitted is still fast", "scroll", Args("delta", -120), "fast", false, false, false);
        Valid("fast click with hwnd and shot size is fast", "click", Args("x", 1, "y", 2, "hwnd", 9L, "shotWidth", 800, "shotHeight", 600), "fast", false, false, false);
    }

    private static void HumanMouse()
    {
        // click: no coordinates of any kind.
        foreach (string key in new string[] { "x", "y", "hwnd", "shotWidth", "shotHeight" })
        {
            Invalid("human click with " + key, "click", Args("mode", "human", key, 1, "lease", "L"), "invalid_mode_arguments");
            Invalid("human click with " + key + "=null", "click", Args("mode", "human", key, null), "invalid_mode_arguments");
        }
        Invalid("human click with x and y and hwnd", "click", Args("mode", "human", "x", 1, "y", 2, "hwnd", 3), "invalid_mode_arguments");
        Valid("human click with button only", "click", Args("mode", "human", "lease", "L", "button", "right"), "human", true, false, false);
        Valid("human click with nothing but the mode", "click", Args("mode", "human"), "human", true, false, false);

        // move: dx/dy required as integers, nothing absolute.
        Invalid("human move without dx", "move", Args("mode", "human", "dy", 3), "invalid_mode_arguments");
        Invalid("human move without dy", "move", Args("mode", "human", "dx", 3), "invalid_mode_arguments");
        Invalid("human move without dx and dy", "move", Args("mode", "human", "lease", "L"), "invalid_mode_arguments");
        Invalid("human move with dx=null", "move", Args("mode", "human", "dx", null, "dy", 3), "invalid_mode_arguments");
        Invalid("human move with dx=1.5", "move", Args("mode", "human", "dx", 1.5m, "dy", 3), "invalid_mode_arguments");
        Invalid("human move with dy=\"3\"", "move", Args("mode", "human", "dx", 1, "dy", "3"), "invalid_mode_arguments");
        foreach (string key in new string[] { "x", "y", "hwnd", "shotWidth", "shotHeight" })
        {
            Invalid("human move with dx,dy and " + key, "move", Args("mode", "human", "dx", 1, "dy", 2, key, 1), "invalid_mode_arguments");
        }
        Invalid("human move with x,y and no dx/dy (forbidden and missing)", "move", Args("mode", "human", "x", 1, "y", 2), "invalid_mode_arguments");
        Valid("human move with dx,dy", "move", Args("mode", "human", "dx", 180, "dy", -120, "lease", "L"), "human", true, true, false);
        Valid("human move by 0,0", "move", Args("mode", "human", "dx", 0, "dy", 0), "human", true, true, false);
        Invalid("human move with a long dx beyond Int32", "move", Args("mode", "human", "dx", 5000000000L, "dy", 0), "invalid_mode_arguments");
        Valid("human move with dx at Int32 boundaries", "move", Args("mode", "human", "dx", int.MaxValue, "dy", int.MinValue), "human", true, true, false);
        Valid("human move with a whole decimal dy", "move", Args("mode", "human", "dx", 1, "dy", 2.0m), "human", true, true, false);

        // drag: dx/dy required, absolute endpoints forbidden, duration allowed.
        Invalid("human drag without dx/dy", "drag", Args("mode", "human", "lease", "L"), "invalid_mode_arguments");
        Invalid("human drag with dx only", "drag", Args("mode", "human", "dx", 5), "invalid_mode_arguments");
        foreach (string key in new string[] { "startX", "startY", "endX", "endY", "hwnd", "shotWidth", "shotHeight" })
        {
            Invalid("human drag with " + key, "drag", Args("mode", "human", "dx", 1, "dy", 2, key, 1), "invalid_mode_arguments");
        }
        Invalid("human drag with absolute endpoints only", "drag", Args("mode", "human", "startX", 1, "startY", 2, "endX", 3, "endY", 4), "invalid_mode_arguments");
        Valid("human drag with dx,dy", "drag", Args("mode", "human", "dx", 200, "dy", 60), "human", true, true, false);
        Valid("human drag with dx,dy,durationMs,button", "drag", Args("mode", "human", "dx", 200, "dy", 60, "durationMs", 3000, "button", "left", "lease", "L"), "human", true, true, false);

        // scroll: current position only, optional delta.
        foreach (string key in new string[] { "x", "y", "hwnd" })
        {
            Invalid("human scroll with " + key, "scroll", Args("mode", "human", key, 1), "invalid_mode_arguments");
        }
        Invalid("human scroll with delta=1.5", "scroll", Args("mode", "human", "delta", 1.5m), "invalid_mode_arguments");
        Valid("human scroll without delta", "scroll", Args("mode", "human", "lease", "L"), "human", true, false, false);
        Valid("human scroll with delta", "scroll", Args("mode", "human", "delta", -240), "human", true, false, false);
    }

    private static void HumanKeyboard()
    {
        Invalid("human type without text", "type", Args("mode", "human", "lease", "L"), "invalid_mode_arguments");
        Invalid("human type with text=null", "type", Args("mode", "human", "text", null), "invalid_mode_arguments");
        Valid("human type with text", "type", Args("mode", "human", "text", "CUT-", "lease", "L"), "human", false, false, true);
        Valid("human key with vk", "key", Args("mode", "human", "vk", 65), "human", false, false, true);
        Valid("human key with ctrl", "key", Args("mode", "human", "vk", 65, "ctrl", true, "lease", "L"), "human", false, false, true);
        Valid("human key with every modifier", "key", Args("mode", "human", "vk", 65, "win", true, "ctrl", true, "alt", true, "shift", true), "human", false, false, true);
        // dx/dy mean nothing to the keyboard: an unknown key is not the contract's business.
        Valid("human type with a stray dx is not a mode violation", "type", Args("mode", "human", "text", "a", "dx", 3), "human", false, false, true);
        // The lease is checked by the gate, not by the mode contract.
        Valid("human move with a stale lease string is a valid mode decision", "move", Args("mode", "human", "dx", 1, "dy", 2, "lease", "stale"), "human", true, true, false);
    }

    private static void InvalidMode()
    {
        object[] bad = { "turbo", "Human", "FAST", "", 1, 1.5, true, new object[] { "human" } };
        foreach (string tool in InputTools)
        {
            foreach (object value in bad)
            {
                Invalid(tool + " mode " + ModeContract.Describe(value), tool, Args("mode", value, "x", 1, "y", 2, "dx", 1, "dy", 2, "text", "a", "vk", 65, "lease", "L"), "invalid_mode");
            }
            Invalid(tool + " mode null", tool, Args("mode", null), "invalid_mode");
            // Mode is decided first: a bad mode wins over missing/forbidden keys.
            Invalid(tool + " mode 1 with otherwise invalid arguments", tool, Args("mode", 1), "invalid_mode");
        }
        Invalid("mode is case sensitive on move", "move", Args("mode", "Human", "dx", 1, "dy", 2), "invalid_mode");
    }

    private static void ObservationTools()
    {
        foreach (string tool in new string[] { "status", "windows", "tree", "shot", "screenshot", "window_shot", "rect" })
        {
            Valid("observation " + tool + " without mode is a plain pass-through decision", tool, Args("hwnd", 1), null, false, false, false);
            Invalid("observation " + tool + " with mode fast", tool, Args("mode", "fast"), "invalid_mode_arguments");
            Invalid("observation " + tool + " with mode human", tool, Args("mode", "human"), "invalid_mode_arguments");
            Invalid("observation " + tool + " with mode 3", tool, Args("mode", 3), "invalid_mode");
            Invalid("observation " + tool + " with mode null", tool, Args("mode", null), "invalid_mode");
        }
        Valid("unknown command is not an input tool and has no mode", "nope", Args("x", 1), null, false, false, false);
        Valid("empty command is not an input tool", "", new Dictionary<string, object>(), null, false, false, false);
        Valid("null command without mode is not an input tool", null, new Dictionary<string, object>(), null, false, false, false);
        Invalid("null command that sends a mode is rejected", null, Args("mode", "human"), "invalid_mode_arguments");
        Invalid("unknown command that sends a mode is rejected like an observation tool", "nope", Args("mode", "human"), "invalid_mode_arguments");
    }

    private static void FastWithHumanKeys()
    {
        // The bridge refuses these; the host's third check must agree byte for byte.
        Invalid("fast move with dx,dy", "move", Args("mode", "fast", "x", 1, "y", 2, "dx", 3, "dy", 4), "invalid_mode_arguments");
        Invalid("fast move (omitted) with dx,dy", "move", Args("x", 1, "y", 2, "dx", 3, "dy", 4), "invalid_mode_arguments");
        Invalid("fast drag with dx", "drag", Args("mode", "fast", "startX", 1, "startY", 2, "endX", 3, "endY", 4, "dx", 3), "invalid_mode_arguments");
        Invalid("fast scroll with dx,dy", "scroll", Args("delta", 120, "x", 1, "y", 2, "dx", 3, "dy", 4), "invalid_mode_arguments");
        Invalid("fast click with dx,dy", "click", Args("mode", "fast", "x", 1, "y", 2, "dx", 3, "dy", 4), "invalid_mode_arguments");
        Invalid("fast click without x,y", "click", Args("lease", "L"), "invalid_mode_arguments");
        Invalid("fast click without x,y (explicit)", "click", Args("mode", "fast", "button", "left"), "invalid_mode_arguments");
        Invalid("fast click with y=null", "click", Args("x", 1, "y", null), "invalid_mode_arguments");
        Invalid("fast move without x,y", "move", Args("lease", "L"), "invalid_mode_arguments");
        Invalid("fast drag without endX", "drag", Args("startX", 1, "startY", 2, "endY", 4, "lease", "L"), "invalid_mode_arguments");
        Invalid("fast drag with startY=null", "drag", Args("startX", 1, "startY", null, "endX", 3, "endY", 4), "invalid_mode_arguments");
        Valid("fast type with dx is not a mode violation (unknown key)", "type", Args("mode", "fast", "text", "a", "dx", 3), "fast", false, false, false);
    }

    // Checkbox A: every targeting key (absolute, window, shot, drag endpoint)
    // is refused in human mode by all six tools, the keyboard tools included.
    private static void HumanRefusesEveryTargetOnAllSix()
    {
        string[] targeting = { "startX", "startY", "endX", "endY", "x", "y", "hwnd", "shotWidth", "shotHeight" };
        Dictionary<string, object>[] human = {
            Args("mode", "human", "button", "left"),
            Args("mode", "human", "dx", 180, "dy", -120),
            Args("mode", "human", "text", "hi"),
            Args("mode", "human", "vk", 65),
            Args("mode", "human", "dx", 200, "dy", 60),
            Args("mode", "human", "delta", -240)
        };
        for (int i = 0; i < InputTools.Length; i++)
        {
            foreach (string key in targeting)
            {
                Dictionary<string, object> args = new Dictionary<string, object>(human[i]);
                args[key] = 1;
                Invalid("human " + InputTools[i] + " with " + key, InputTools[i], args, "invalid_mode_arguments");
                HostModeDecision d = HostModeDecision.Decide(InputTools[i], args);
                Check("human " + InputTools[i] + " with " + key + " lists exactly that key",
                    !d.IsValid && d.Verdict.Forbidden.Length == 1 && d.Verdict.Forbidden[0] == key && d.Verdict.Missing.Length == 0
                    && d.Mode == null && !d.IsMouse && !d.IsKeyboard && !d.UsesRelativeMotion);
            }
            // The same key on the fast branch is still a plain fast decision.
            Dictionary<string, object> fast = FastShape(InputTools[i]);
            fast["startX"] = 1;
            Valid("fast " + InputTools[i] + " with startX is still fast", InputTools[i], fast, "fast", false, false, false);
        }
    }

    private static Dictionary<string, object> FastShape(string tool)
    {
        switch (tool)
        {
            case "click": return Args("x", 5, "y", 6);
            case "move": return Args("x", 5, "y", 6);
            case "type": return Args("text", "hi");
            case "key": return Args("vk", 13);
            case "drag": return Args("startX", 1, "startY", 2, "endX", 3, "endY", 4);
            default: return Args("delta", 120);
        }
    }

    // attempt 2: the host's third check refuses every non-number, non-finite
    // or out-of-range coordinate before a route exists; the verdict is the
    // bridge's byte for byte.
    private static void NumericBoundary()
    {
        object[] never = { true, false, 0.5m, "5", 0.5, 1.25, double.NaN, double.PositiveInfinity, double.NegativeInfinity, 1e300, -1e300,
            2147483648L, -2147483649L, 2147483648m, uint.MaxValue, new object[] { 1 } };
        // (tool, key, mode) of every supplied numeric field that places the
        // pointer or sizes a shot; the test states the shapes itself.
        object[][] shapes = {
            new object[] { Args("x", 5, "y", 6, "lease", "L"), new string[] { "y", "hwnd", "shotWidth", "shotHeight" } },
            new object[] { Args("mode", "human", "dx", 5, "dy", 6, "lease", "L"), new string[] { "dx", "dy" } },
            new object[] { Args("mode", "human", "vk", 65), new string[0] },
            new object[] { Args("mode", "human", "vk", 65, "ctrl", true), new string[0] },
            new object[] { Args("startX", 1, "startY", 2, "endX", 3, "endY", 4, "lease", "L"), new string[] { "startX", "startY", "endX", "endY" } },
            new object[] { Args("x", 5, "y", 6, "delta", 120, "lease", "L"), new string[] { "x", "y", "delta" } }
        };
        for (int t = 0; t < InputTools.Length; t++)
        {
            string tool = InputTools[t];
            Dictionary<string, object> shape = (Dictionary<string, object>)shapes[t][0];
            foreach (string key in (string[])shapes[t][1])
            {
                foreach (object bad in never)
                {
                    // A handle above Int32 is still a handle: only non-numbers,
                    // negatives and zero are bad for hwnd.
                    if (key == "hwnd" && (bad is long || bad is uint || bad is decimal || bad is int))
                    {
                        continue;
                    }
                    Dictionary<string, object> args = new Dictionary<string, object>(shape);
                    args[key] = bad;
                    string label = tool + " " + key + "=" + (bad is double ? ((double)bad).ToString("R") : ModeContract.Describe(bad));
                    Invalid(label, tool, args, "invalid_mode_arguments");
                    HostModeDecision d = HostModeDecision.Decide(tool, args);
                    string verdict = d.ToJson();
                    Check(label + " is named in the verdict's invalid list and nothing is routed",
                        verdict.Contains("\"invalid\":[\"" + key + "\"]") && !d.IsMouse && !d.IsKeyboard && !d.UsesRelativeMotion && d.Mode == null);
                }
                // Both boundaries of the domain are valid decisions.
                long min = key == "delta" ? short.MinValue : key == "hwnd" ? 1 : int.MinValue;
                long max = key == "delta" ? short.MaxValue : key == "hwnd" ? long.MaxValue : int.MaxValue;
                foreach (long edge in new long[] { min, max })
                {
                    Dictionary<string, object> args = new Dictionary<string, object>(shape);
                    args[key] = edge;
                    Check(tool + " " + key + "=" + edge + " is a valid decision", HostModeDecision.Decide(tool, args).IsValid);
                }
                if (key != "hwnd")
                {
                    Dictionary<string, object> args = new Dictionary<string, object>(shape);
                    args[key] = 0;
                    Check(tool + " " + key + "=0 is a valid decision", HostModeDecision.Decide(tool, args).IsValid);
                }
                else
                {
                    Dictionary<string, object> args = new Dictionary<string, object>(shape);
                    args[key] = 0;
                    Invalid(tool + " hwnd=0", tool, args, "invalid_mode_arguments");
                    args[key] = -1;
                    Invalid(tool + " hwnd=-1", tool, args, "invalid_mode_arguments");
                    args[key] = "123";
                    Invalid(tool + " hwnd=\"123\"", tool, args, "invalid_mode_arguments");
                    args[key] = 2147483648L;
                    Check(tool + " hwnd above Int32 is a valid handle", HostModeDecision.Decide(tool, args).IsValid);
                }
            }
        }
        // Human drag's own dx/dy: the same Int32 boundary as the human move.
        foreach (object bad in never)
        {
            if (bad is int)
            {
                continue;
            }
            Dictionary<string, object> args = Args("mode", "human", "dx", bad, "dy", 1, "lease", "L");
            Invalid("human drag dx=" + (bad is double ? ((double)bad).ToString("R") : ModeContract.Describe(bad)), "drag", args, "invalid_mode_arguments");
        }
        Valid("human drag dx at Int32 boundaries", "drag", Args("mode", "human", "dx", int.MinValue, "dy", int.MaxValue), "human", true, true, false);
        Invalid("fast click with x:false y:false", "click", Args("x", false, "y", false, "lease", "L"), "invalid_mode_arguments");
        Invalid("fast click with hwnd 0", "click", Args("x", 1, "y", 2, "hwnd", 0), "invalid_mode_arguments");
        Invalid("fast click with hwnd \"123\"", "click", Args("x", 1, "y", 2, "hwnd", "123"), "invalid_mode_arguments");
        Invalid("fast scroll delta 40000", "scroll", Args("x", 1, "y", 2, "delta", 40000), "invalid_mode_arguments");
        Invalid("human scroll delta 40000", "scroll", Args("mode", "human", "delta", 40000), "invalid_mode_arguments");
        Valid("fast scroll delta -32768", "scroll", Args("x", 1, "y", 2, "delta", -32768), "fast", false, false, false);
        Valid("legacy fast click with hwnd/shot size", "click", Args("x", 1, "y", 2, "hwnd", 9L, "shotWidth", 800, "shotHeight", 600), "fast", false, false, false);
    }

    // ---- key chord plan and cleanup -----------------------------------------------

    private static string Describe(List<KeyChord.Step> steps)
    {
        List<string> parts = new List<string>();
        foreach (KeyChord.Step step in steps)
        {
            parts.Add((step.Down ? "+" : "-") + step.Vk);
        }
        return string.Join(" ", parts.ToArray());
    }

    private static string DescribeKeys(List<int> keys)
    {
        return string.Join(",", keys.ConvertAll(new Converter<int, string>(delegate(int key) { return key.ToString(); })).ToArray());
    }

    private static void KeyChordPlan()
    {
        Check("plain key: down then up only", Describe(KeyChord.Create(65, false, false, false, false).Steps) == "+65 -65");
        Check("plain key plan has 2 steps", KeyChord.Create(65, false, false, false, false).Steps.Count == 2);
        Check("ctrl chord: ctrl down, key down, key up, ctrl up", Describe(KeyChord.Create(65, false, true, false, false).Steps) == "+17 +65 -65 -17");
        Check("shift chord order", Describe(KeyChord.Create(65, false, false, false, true).Steps) == "+16 +65 -65 -16");
        Check("alt chord order", Describe(KeyChord.Create(65, false, false, true, false).Steps) == "+18 +65 -65 -18");
        Check("win chord order", Describe(KeyChord.Create(65, true, false, false, false).Steps) == "+91 +65 -65 -91");
        KeyChord all = KeyChord.Create(9, true, true, true, true);
        Check("all modifiers: pressed win,ctrl,alt,shift and released in reverse", Describe(all.Steps) == "+91 +17 +18 +16 +9 -9 -16 -18 -17 -91");
        Check("all modifiers: 10 steps", all.Steps.Count == 10);
        Check("modifier order constant is win,ctrl,alt,shift", KeyChord.ModifierOrder.Length == 4 && KeyChord.ModifierOrder[0] == 0x5B && KeyChord.ModifierOrder[1] == 0x11 && KeyChord.ModifierOrder[2] == 0x12 && KeyChord.ModifierOrder[3] == 0x10);
        Check("modifier constants match the host's VK codes", KeyChord.VkShift == 0x10 && KeyChord.VkControl == 0x11 && KeyChord.VkMenu == 0x12 && KeyChord.VkLwin == 0x5B);
        Check("chord order is independent of which modifiers are set: ctrl+shift", Describe(KeyChord.Create(65, false, true, false, true).Steps) == "+17 +16 +65 -65 -16 -17");
        bool everyDownHasUp = true;
        foreach (KeyChord.Step step in all.Steps)
        {
            if (step.Down && !all.Steps.Exists(delegate(KeyChord.Step other) { return !other.Down && other.Vk == step.Vk; }))
            {
                everyDownHasUp = false;
            }
        }
        Check("every pressed key in the plan has a release", everyDownHasUp);
        // The plan is the same sequence the fast path sends (PipForm.DoKey):
        // win, ctrl, alt, shift down; key down/up; shift, alt, ctrl, win up.
        Check("plan matches the fast path order for ctrl+shift", Describe(KeyChord.Create(0x41, false, true, false, true).Steps) == "+17 +16 +65 -65 -16 -17");
    }

    private static void CleanupAt(string label, KeyChord chord, int done, string expectedHeld, string expectedCleanup)
    {
        List<int> held = chord.HeldAfter(done);
        List<KeyChord.Step> cleanup = chord.CleanupAfter(done);
        bool pass = DescribeKeys(held) == expectedHeld && Describe(cleanup) == expectedCleanup;
        foreach (KeyChord.Step step in cleanup)
        {
            pass &= !step.Down;
        }
        // Done past the end behaves like the end; negative like zero.
        pass &= DescribeKeys(chord.HeldAfter(chord.Steps.Count + 5)) == DescribeKeys(chord.HeldAfter(chord.Steps.Count)) && chord.HeldAfter(-1).Count == 0;
        Check(label + ": after " + done + " steps held=[" + expectedHeld + "] cleanup=\"" + expectedCleanup + "\"", pass);
    }

    private static void KeyChordCleanup()
    {
        KeyChord plain = KeyChord.Create(65, false, false, false, false);
        CleanupAt("plain key", plain, 0, "", "");
        CleanupAt("plain key", plain, 1, "65", "-65");
        CleanupAt("plain key", plain, 2, "", "");

        KeyChord ctrl = KeyChord.Create(65, false, true, false, false);
        CleanupAt("ctrl chord", ctrl, 0, "", "");
        CleanupAt("ctrl chord", ctrl, 1, "17", "-17");
        CleanupAt("ctrl chord", ctrl, 2, "65,17", "-65 -17");
        CleanupAt("ctrl chord", ctrl, 3, "17", "-17");
        CleanupAt("ctrl chord", ctrl, 4, "", "");

        KeyChord all = KeyChord.Create(9, true, true, true, true);
        CleanupAt("all modifiers", all, 0, "", "");
        CleanupAt("all modifiers", all, 1, "91", "-91");
        CleanupAt("all modifiers", all, 2, "17,91", "-17 -91");
        CleanupAt("all modifiers", all, 3, "18,17,91", "-18 -17 -91");
        CleanupAt("all modifiers", all, 4, "16,18,17,91", "-16 -18 -17 -91");
        CleanupAt("all modifiers", all, 5, "9,16,18,17,91", "-9 -16 -18 -17 -91");
        CleanupAt("all modifiers", all, 6, "16,18,17,91", "-16 -18 -17 -91");
        CleanupAt("all modifiers", all, 7, "18,17,91", "-18 -17 -91");
        CleanupAt("all modifiers", all, 8, "17,91", "-17 -91");
        CleanupAt("all modifiers", all, 9, "91", "-91");
        CleanupAt("all modifiers", all, 10, "", "");

        // A cut before anything ran owes nothing; a cut right after a modifier
        // press owes exactly that modifier.
        Check("cut after the first step of a win chord releases win", Describe(KeyChord.Create(65, true, false, false, false).CleanupAfter(1)) == "-91");
        // A key that is itself a modifier is tracked as one key, not twice.
        KeyChord ctrlAsKey = KeyChord.Create(0x11, false, true, false, false);
        Check("ctrl pressed as the key and as modifier: held list has it once", DescribeKeys(ctrlAsKey.HeldAfter(2)) == "17" && Describe(ctrlAsKey.CleanupAfter(2)) == "-17");
        Check("ctrl as key: nothing held after the chord", ctrlAsKey.CleanupAfter(4).Count == 0);
        Check("cleanup never contains a press", !all.CleanupAfter(5).Exists(delegate(KeyChord.Step step) { return step.Down; }));
        // Independent plans: creating one chord does not change another.
        KeyChord a = KeyChord.Create(65, false, true, false, false);
        KeyChord.Create(66, true, true, true, true);
        Check("plans do not share state", Describe(a.Steps) == "+17 +65 -65 -17" && DescribeKeys(a.HeldAfter(1)) == "17");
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
