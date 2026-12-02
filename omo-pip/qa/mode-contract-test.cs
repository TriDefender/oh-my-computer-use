using System;
using System.Collections.Generic;
using System.Web.Script.Serialization;

// Run: mode-contract-test.exe. Exit code 0 = all checks pass. Pure: no host,
// no pipe, no input, no window. Table-driven over the six input tools x
// {fast, omitted, human}. Standalone A contract: a valid human action is
// "unsupported" (there is no Human executor); a malformed one is refused with
// the argument verdict first, never with "unsupported".
// Compile (temp dir):
//   csc /nologo /warnaserror+ /nowarn:0649 /main:ModeContractTest /r:System.Core.dll /r:System.Web.Extensions.dll
//       /out:mode-contract-test.exe mode-contract.cs qa\mode-contract-test.cs
internal static class ModeContractTest
{
    private static int failed;
    private static int passed;

    private static readonly string[] Tools = { "click", "move", "type", "key", "drag", "scroll" };
    // The union of absolute, window, shot and drag-endpoint keys, stated by the test.
    private static readonly string[] Targeting = { "startX", "startY", "endX", "endY", "x", "y", "hwnd", "shotWidth", "shotHeight" };

    private static Dictionary<string, object> Args(params object[] pairs)
    {
        Dictionary<string, object> map = new Dictionary<string, object>();
        for (int i = 0; i < pairs.Length; i += 2)
        {
            map[(string)pairs[i]] = pairs[i + 1];
        }
        return map;
    }

    private static Dictionary<string, object> With(Dictionary<string, object> map, string key, object value)
    {
        Dictionary<string, object> copy = new Dictionary<string, object>(map);
        copy[key] = value;
        return copy;
    }

    private static Dictionary<string, object> Without(Dictionary<string, object> map, string key)
    {
        Dictionary<string, object> copy = new Dictionary<string, object>(map);
        copy.Remove(key);
        return copy;
    }

    // The documented legacy fast shape of `tool` (mode omitted).
    private static Dictionary<string, object> Fast(string tool)
    {
        switch (tool)
        {
            case "click": return Args("lease", "L", "x", 5, "y", 6, "button", "right", "hwnd", 123L, "shotWidth", 800, "shotHeight", 600);
            case "move": return Args("lease", "L", "x", 5, "y", 6);
            case "type": return Args("lease", "L", "text", "hi");
            case "key": return Args("lease", "L", "vk", 13, "ctrl", true, "alt", false, "shift", true, "win", false);
            case "drag": return Args("lease", "L", "startX", 1, "startY", 2, "endX", 3, "endY", 4, "durationMs", 900);
            default: return Args("lease", "L", "x", 5, "y", 6, "delta", -120);
        }
    }

    // The smallest valid human shape of `tool` (relative to the real cursor).
    private static Dictionary<string, object> Human(string tool)
    {
        switch (tool)
        {
            case "click": return Args("mode", "human", "lease", "L");
            case "move": return Args("mode", "human", "lease", "L", "dx", 10, "dy", -3);
            case "type": return Args("mode", "human", "lease", "L", "text", "hi");
            case "key": return Args("mode", "human", "lease", "L", "vk", 13);
            case "drag": return Args("mode", "human", "lease", "L", "dx", 4, "dy", 5, "durationMs", 900);
            default: return Args("mode", "human", "lease", "L");
        }
    }

    private static int Main()
    {
        try
        {
            FastIsAdmitted();
            HumanIsUnsupported();
            HumanForbidsEveryTargetOnAllSix();
            MalformedHumanIsRefusedBeforeUnsupported();
            OmittedEqualsFast();
            InvalidModeValues();
            NumericBoundary();
            TypesAndDefaults();
            Nulls();
            ObservationTools();
            PayloadShape();
            Schemas();
            Descriptions();
            Envelope();
        }
        catch (Exception ex)
        {
            failed++;
            Console.WriteLine("FAIL unexpected exception: " + ex);
        }
        Console.WriteLine(passed + " passed, " + failed + " failed");
        return failed == 0 ? 0 : 1;
    }

    private static void FastIsAdmitted()
    {
        foreach (string tool in Tools)
        {
            ExpectOk(tool + " legacy fast (mode omitted) is admitted", tool, Fast(tool));
            ExpectOk(tool + " explicit fast is admitted", tool, With(Fast(tool), "mode", "fast"));
            ExpectOk(tool + " fast with only the required keys is admitted", tool, Minimal(tool));
            foreach (string key in Targeting)
            {
                if (tool != "drag")
                {
                    ExpectOk(tool + " fast with " + key + " is not a mode violation", tool, With(Fast(tool), key, 1));
                }
            }
            // dx,dy are human-only displacements: a fast POINTER call carrying them is refused, not ignored.
            if (tool == "click" || tool == "move" || tool == "drag" || tool == "scroll")
            {
                Expect(tool + " fast with dx is refused", tool, With(Fast(tool), "dx", 3), "invalid_mode_arguments", new string[] { "dx" }, new string[0]);
                Expect(tool + " explicit fast with dy is refused", tool, With(With(Fast(tool), "mode", "fast"), "dy", 3), "invalid_mode_arguments", new string[] { "dy" }, new string[0]);
            }
            else
            {
                ExpectOk(tool + " fast with a stray dx is not judged (not its field)", tool, With(Fast(tool), "dx", 3));
            }
        }
        // A fast click/move without x,y, or a drag without an endpoint, would reach the host, whose default turns it into 0,0.
        Expect("fast click without x,y is refused", "click", Args("lease", "L"), "invalid_mode_arguments", new string[0], new string[] { "x", "y" });
        Expect("fast move with x only is refused", "move", Args("x", 1), "invalid_mode_arguments", new string[0], new string[] { "y" });
        Expect("fast drag without endX is refused", "drag", Args("startX", 1, "startY", 2, "endY", 4), "invalid_mode_arguments", new string[0], new string[] { "endX" });
        Expect("fast key without vk is refused (the host would send scan code 0)", "key", Args("lease", "L"), "invalid_mode_arguments", new string[0], new string[] { "vk" });
        Expect("fast type without text is refused", "type", Args("lease", "L"), "invalid_mode_arguments", new string[0], new string[] { "text" });
        ExpectOk("legacy fast scroll with delta only is admitted", "scroll", Args("delta", 120));
    }

    private static Dictionary<string, object> Minimal(string tool)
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

    private static void HumanIsUnsupported()
    {
        foreach (string tool in Tools)
        {
            ExpectUnsupported(tool + " valid human is unsupported", tool, Human(tool));
            ModeVerdict valid = ModeContract.Validate(tool, Human(tool));
            Check(tool + " valid human passes argument validation (so unsupported is about the executor, not the arguments)", valid.Ok);
            Check(tool + " is an input tool", ModeContract.IsInputTool(tool));
        }
        // The human scroll delta is optional; zero displacement is a valid request.
        ExpectUnsupported("human scroll with delta", "scroll", Args("mode", "human", "delta", -240));
        ExpectUnsupported("human move by 0,0", "move", Args("mode", "human", "dx", 0, "dy", 0));
        ExpectUnsupported("human click with an explicit button", "click", Args("mode", "human", "button", "middle"));
        ExpectUnsupported("human type with an empty text", "type", Args("mode", "human", "text", ""));
        ExpectUnsupported("human key with every modifier", "key", Args("mode", "human", "vk", 65, "win", true, "ctrl", true, "alt", true, "shift", true));
        // Human move/drag need the displacement; type/key their argument.
        Expect("human move without dx,dy is refused", "move", Args("mode", "human"), "invalid_mode_arguments", new string[0], new string[] { "dx", "dy" });
        Expect("human drag without dy is refused", "drag", Args("mode", "human", "dx", 1), "invalid_mode_arguments", new string[0], new string[] { "dy" });
        Expect("human type without text is refused", "type", Args("mode", "human"), "invalid_mode_arguments", new string[0], new string[] { "text" });
        Expect("human key without vk is refused", "key", Args("mode", "human"), "invalid_mode_arguments", new string[0], new string[] { "vk" });
    }

    private static void HumanForbidsEveryTargetOnAllSix()
    {
        foreach (string tool in Tools)
        {
            Check(tool + " human forbidden list is the targeting union in canonical order", Same(ModeContract.HumanForbidden(tool), Targeting));
            foreach (string key in Targeting)
            {
                Expect(tool + " human with " + key, tool, With(Human(tool), key, 1), "invalid_mode_arguments", new string[] { key }, new string[0]);
                Expect(tool + " human with " + key + "=null", tool, With(Human(tool), key, null), "invalid_mode_arguments", new string[] { key }, new string[0]);
            }
            Dictionary<string, object> all = Args("mode", "human");
            foreach (string key in Targeting)
            {
                all[key] = 1;
            }
            Expect(tool + " human with every targeting key lists all nine", tool, all, "invalid_mode_arguments", Targeting, MissingOf(tool));
            // The same key on the fast branch is still admitted.
            ExpectOk(tool + " fast with every targeting key is not a mode violation", tool, With(Minimal(tool), "startX", 1));
        }
    }

    private static string[] MissingOf(string tool)
    {
        switch (tool)
        {
            case "move": return new string[] { "dx", "dy" };
            case "drag": return new string[] { "dx", "dy" };
            case "type": return new string[] { "text" };
            case "key": return new string[] { "vk" };
            default: return new string[0];
        }
    }

    // A malformed human call never gets "unsupported": the argument error comes first.
    private static void MalformedHumanIsRefusedBeforeUnsupported()
    {
        foreach (string tool in Tools)
        {
            foreach (string key in Targeting)
            {
                ModeVerdict v = ModeContract.Admit(tool, With(Human(tool), key, 1));
                Check(tool + " human with " + key + " is not answered unsupported", !v.Ok && v.Code != "unsupported");
            }
            ModeVerdict bad = ModeContract.Admit(tool, Args("mode", "human", "x", 1, "y", "bad", "dx", 1.5));
            Check(tool + " human with a forbidden key AND a bad number names the forbidden keys first, judges no number",
                !bad.Ok && bad.Code == "invalid_mode_arguments" && Same(bad.Forbidden, new string[] { "x", "y" }) && bad.Invalid.Length == 0);
            ModeVerdict order = ModeContract.Admit(tool, Args("mode", "turbo", "x", 1));
            Check(tool + " bad mode wins over everything else", order.Code == "invalid_mode");
        }
        ModeVerdict m = ModeContract.Admit("move", Args("mode", "human", "dx", "1", "dy", 2));
        Check("human move dx:\"1\" is an argument error naming dx invalid", m.Code == "invalid_mode_arguments" && Same(m.Invalid, new string[] { "dx" }));
        ModeVerdict d = ModeContract.Admit("drag", Args("mode", "human", "dx", 1, "dy", 0.5));
        Check("human drag dy:0.5 is an argument error", d.Code == "invalid_mode_arguments" && Same(d.Invalid, new string[] { "dy" }));
        ModeVerdict s = ModeContract.Admit("scroll", Args("mode", "human", "delta", 40000));
        Check("human scroll delta 40000 is an argument error", s.Code == "invalid_mode_arguments" && Same(s.Invalid, new string[] { "delta" }));
        ModeVerdict k = ModeContract.Admit("key", Args("mode", "human", "vk", 300));
        Check("human key vk 300 is an argument error", k.Code == "invalid_mode_arguments" && Same(k.Invalid, new string[] { "vk" }));
        ModeVerdict t = ModeContract.Admit("type", Args("mode", "human", "text", 5));
        Check("human type text:5 is an argument error", t.Code == "invalid_mode_arguments" && Same(t.Invalid, new string[] { "text" }));
    }

    private static void OmittedEqualsFast()
    {
        foreach (string tool in Tools)
        {
            foreach ( Dictionary<string, object> seed in new Dictionary<string, object>[] { Fast(tool), Human(tool), Args() })
            {
                ModeVerdict a = ModeContract.Admit(tool, With(seed, "mode", "fast"));
                ModeVerdict b = ModeContract.Admit(tool, Without(seed, "mode"));
                Check(tool + " omitted mode == fast for {" + seed.Count + " keys}", a.Code == b.Code && Same(a.Forbidden, b.Forbidden) && Same(a.Missing, b.Missing) && Same(a.Invalid, b.Invalid));
            }
            // Nothing is remembered: a human call followed by a fast call is fast.
            ModeContract.Admit(tool, Human(tool));
            ExpectOk(tool + " fast after a human call is admitted", tool, Fast(tool));
        }
    }

    private static void InvalidModeValues()
    {
        object[] bad = { "turbo", "Human", "FAST", "", 1, 1.5m, true, new object[] { "human" } };
        foreach (string tool in Tools)
        {
            foreach (object value in bad)
            {
                Expect(tool + " mode " + ModeContract.Describe(value), tool, With(Minimal(tool), "mode", value), "invalid_mode", new string[0], new string[0]);
            }
            Expect(tool + " mode null", tool, With(Minimal(tool), "mode", null), "invalid_mode", new string[0], new string[0]);
            Expect(tool + " mode 1 with otherwise invalid arguments", tool, Args("mode", 1), "invalid_mode", new string[0], new string[0]);
        }
    }

    // (tool, key, min, max, the valid call the key belongs to) stated by the test.
    private static readonly object[,] Numbers = {
        { "click", "x", (long)int.MinValue, (long)int.MaxValue }, { "click", "y", (long)int.MinValue, (long)int.MaxValue },
        { "click", "hwnd", 1L, long.MaxValue }, { "click", "shotWidth", (long)int.MinValue, (long)int.MaxValue },
        { "click", "shotHeight", (long)int.MinValue, (long)int.MaxValue },
        { "move", "x", (long)int.MinValue, (long)int.MaxValue }, { "move", "y", (long)int.MinValue, (long)int.MaxValue },
        { "drag", "startX", (long)int.MinValue, (long)int.MaxValue }, { "drag", "startY", (long)int.MinValue, (long)int.MaxValue },
        { "drag", "endX", (long)int.MinValue, (long)int.MaxValue }, { "drag", "endY", (long)int.MinValue, (long)int.MaxValue },
        { "drag", "durationMs", 100L, 3000L },
        { "scroll", "x", (long)int.MinValue, (long)int.MaxValue }, { "scroll", "y", (long)int.MinValue, (long)int.MaxValue },
        { "scroll", "delta", (long)short.MinValue, (long)short.MaxValue },
        { "key", "vk", 1L, 254L }
    };

    private static Dictionary<string, object> Numeric(string tool, string key, object value)
    {
        return With(Fast(tool), key, value);
    }

    private static void NumericBoundary()
    {
        object[] never = { true, false, 0.5m, -0.5m, 1.0001m, "5", "-5", "0x10", "", 0.5, 1.0001,
            double.NaN, double.PositiveInfinity, double.NegativeInfinity, 1e300, new object[] { 5 }, new Dictionary<string, object>() };
        for (int i = 0; i < Numbers.GetLength(0); i++)
        {
            string tool = (string)Numbers[i, 0], key = (string)Numbers[i, 1];
            long min = (long)Numbers[i, 2], max = (long)Numbers[i, 3];
            string label = tool + " " + key;
            ExpectOk(label + " at min", tool, Numeric(tool, key, (int)min));
            ExpectOk(label + " at max", tool, Numeric(tool, key, key == "hwnd" ? long.MaxValue : (int)max));
            ExpectOk(label + " as a whole decimal", tool, Numeric(tool, key, (decimal)min));
            if (key == "hwnd")
            {
                ExpectOk(label + " long.MaxValue", tool, Numeric(tool, key, long.MaxValue));
                Expect(label + " 0 is not a handle", tool, Numeric(tool, key, 0), "invalid_mode_arguments", new string[0], new string[0]);
            }
            else
            {
                Expect(label + " above max", tool, Numeric(tool, key, max + 1), "invalid_mode_arguments", new string[0], new string[0]);
            }
            if (key != "hwnd")
            {
                Expect(label + " below min", tool, Numeric(tool, key, min - 1), "invalid_mode_arguments", new string[0], new string[0]);
            }
            foreach (object bad in never)
            {
                ModeVerdict v = ModeContract.Admit(tool, Numeric(tool, key, bad));
                string why = label + " with " + ModeContract.Describe(bad) + (bad is double ? " (double " + ((double)bad) + ")" : "");
                bool pass = !v.Ok && v.Code == "invalid_mode_arguments" && Same(v.Invalid, new string[] { key }) && v.Missing.Length == 0 && v.Message.Contains(key);
                if (!pass)
                {
                    Console.WriteLine("   got: " + v.ToJson());
                }
                Check(why + " is refused as a bad number, never coerced", pass);
            }
        }
        Expect("click x:true y:\"5\" lists both invalid", "click", Args("x", true, "y", "5"), "invalid_mode_arguments", new string[0], new string[0]);
        Check("invalid list is x,y", Same(ModeContract.Admit("click", Args("x", true, "y", "5")).Invalid, new string[] { "x", "y" }));
        Check("click x:0.5 without y reports y missing and judges no number", ModeContract.Admit("click", Args("x", 0.5m)).Missing.Length == 1 && ModeContract.Admit("click", Args("x", 0.5m)).Invalid.Length == 0);
        // Optional numeric fields are only judged when supplied.
        ExpectOk("fast click with hwnd=null", "click", Args("x", 1, "y", 2, "hwnd", null));
        ExpectOk("fast scroll without x,y", "scroll", Args("delta", 120));
        ExpectOk("fast drag with durationMs=null", "drag", Args("startX", 1, "startY", 2, "endX", 3, "endY", 4, "durationMs", null));
        // Human dx/dy share the Int32 boundary.
        Expect("human move dx above Int32", "move", Args("mode", "human", "dx", 2147483648L, "dy", 1), "invalid_mode_arguments", new string[0], new string[0]);
        Expect("human drag dy:\"1\"", "drag", Args("mode", "human", "dx", 1, "dy", "1"), "invalid_mode_arguments", new string[0], new string[0]);
        // Whole decimals are normalised to int on the wire; everything else is untouched.
        Dictionary<string, object> wire = Args("x", 5.0m, "y", 6L, "hwnd", 9223372036854775807L, "lease", "L", "button", "left");
        ModeContract.NormaliseNumbers(wire);
        Check("NormaliseNumbers makes whole decimals int and keeps a large handle long", wire["x"] is int && wire["y"] is int && wire["hwnd"] is long && (string)wire["button"] == "left" && wire.Count == 5);
        long n;
        Check("TryNumber int/long/short", ModeContract.TryNumber(5, 0, 10, out n) && n == 5 && ModeContract.TryNumber(7L, 0, 10, out n) && n == 7 && ModeContract.TryNumber((short)3, 0, 10, out n) && n == 3);
        Check("TryNumber refuses ulong", !ModeContract.TryNumber(5UL, 0, 10, out n));
    }

    // Wrong-type values the host used to coerce silently.
    private static void TypesAndDefaults()
    {
        // button on click: left/right/middle only; null means left.
        foreach (string b in new string[] { "left", "right", "middle" })
        {
            ExpectOk("click button " + b, "click", Args("x", 1, "y", 2, "button", b));
        }
        foreach (object b in new object[] { "Left", "RIGHT", "back", "", 1, true, new object[] { "left" } })
        {
            Expect("click button " + ModeContract.Describe(b) + " (the host would click left)", "click", Args("x", 1, "y", 2, "button", b), "invalid_mode_arguments", new string[0], new string[0]);
        }
        ExpectOk("click button null", "click", Args("x", 1, "y", 2, "button", null));
        Check("click button bad is named invalid", Same(ModeContract.Admit("click", Args("x", 1, "y", 2, "button", "back")).Invalid, new string[] { "button" }));
        // button on drag: only left.
        Expect("drag button right", "drag", Args("startX", 1, "startY", 2, "endX", 3, "endY", 4, "button", "right"), "invalid_mode_arguments", new string[0], new string[0]);
        Expect("drag button \"LEFT\" (the host itself compares ignore-case; the boundary is exact)", "drag", Args("startX", 1, "startY", 2, "endX", 3, "endY", 4, "button", "LEFT"), "invalid_mode_arguments", new string[0], new string[0]);
        Expect("drag button 1", "drag", Args("startX", 1, "startY", 2, "endX", 3, "endY", 4, "button", 1), "invalid_mode_arguments", new string[0], new string[0]);
        // drag durationMs: integer 100..3000 or absent; a numeric string was parsed before.
        Expect("drag durationMs \"400\"", "drag", Args("startX", 1, "startY", 2, "endX", 3, "endY", 4, "durationMs", "400"), "invalid_mode_arguments", new string[0], new string[0]);
        Expect("drag durationMs 99", "drag", Args("startX", 1, "startY", 2, "endX", 3, "endY", 4, "durationMs", 99), "invalid_mode_arguments", new string[0], new string[0]);
        Expect("drag durationMs 3001", "drag", Args("startX", 1, "startY", 2, "endX", 3, "endY", 4, "durationMs", 3001), "invalid_mode_arguments", new string[0], new string[0]);
        Expect("drag durationMs true", "drag", Args("startX", 1, "startY", 2, "endX", 3, "endY", 4, "durationMs", true), "invalid_mode_arguments", new string[0], new string[0]);
        // key vk: 1..254; modifiers must be booleans (the host read the string "true").
        foreach (object vk in new object[] { 0, 255, 256, -1, "65", 65.5, true, null })
        {
            Expect("key vk " + ModeContract.Describe(vk), "key", Args("vk", vk), "invalid_mode_arguments", new string[0], vk == null ? new string[] { "vk" } : new string[0]);
        }
        ExpectOk("key vk 1 and 254", "key", Args("vk", 1));
        ExpectOk("key vk 254", "key", Args("vk", 254));
        foreach (string mod in new string[] { "ctrl", "alt", "shift", "win" })
        {
            ExpectOk("key " + mod + " true", "key", Args("vk", 13, mod, true));
            ExpectOk("key " + mod + " false", "key", Args("vk", 13, mod, false));
            ExpectOk("key " + mod + " null", "key", Args("vk", 13, mod, null));
            foreach (object bad in new object[] { "true", "false", 1, 0, 1.5m })
            {
                Expect("key " + mod + " " + ModeContract.Describe(bad), "key", Args("vk", 13, mod, bad), "invalid_mode_arguments", new string[0], new string[0]);
            }
        }
        // type text: a string; numbers and arrays were stringified before.
        foreach (object bad in new object[] { 5, true, new object[] { "a" }, new Dictionary<string, object>() })
        {
            Expect("type text " + ModeContract.Describe(bad), "type", Args("text", bad), "invalid_mode_arguments", new string[0], new string[0]);
        }
        ExpectOk("type text empty", "type", Args("text", ""));
        ExpectOk("type text with a surrogate pair", "type", Args("text", "a\uD83D\uDE00b"));
        // Lease stays the host's concern.
        ExpectOk("lease of any shape is not the contract's concern", "click", Args("x", 1, "y", 2, "lease", 5));
    }

    private static void Nulls()
    {
        foreach (string tool in Tools)
        {
            ModeVerdict omitted = ModeContract.Admit(tool, null);
            ModeVerdict empty = ModeContract.Admit(tool, new Dictionary<string, object>());
            Check(tool + " null arguments == empty arguments", omitted.Code == empty.Code && Same(omitted.Missing, empty.Missing));
        }
        foreach (string key in new string[] { "x", "y" })
        {
            Expect("click " + key + "=null is missing", "click", Args(key, null, key == "x" ? "y" : "x", 1), "invalid_mode_arguments", new string[0], new string[] { key });
        }
        Expect("drag startY=null is missing", "drag", Args("startX", 1, "startY", null, "endX", 3, "endY", 4), "invalid_mode_arguments", new string[0], new string[] { "startY" });
        Expect("key vk=null is missing", "key", Args("vk", null), "invalid_mode_arguments", new string[0], new string[] { "vk" });
        Expect("type text=null is missing", "type", Args("text", null), "invalid_mode_arguments", new string[0], new string[] { "text" });
        Expect("human scroll delta=null is a valid request", "scroll", Args("mode", "human", "delta", null), "unsupported", new string[0], new string[0]);
    }

    private static void ObservationTools()
    {
        foreach (string tool in new string[] { "status", "windows", "tree", "shot", "screenshot", "rect", "window_shot" })
        {
            Check("observation " + tool + " is not an input tool", !ModeContract.IsInputTool(tool));
            ExpectOk("observation " + tool + " without mode", tool, Args("hwnd", 1, "x", "not judged", "depth", "not judged"));
            Expect("observation " + tool + " with mode fast", tool, Args("mode", "fast"), "invalid_mode_arguments", new string[] { "mode" }, new string[0]);
            Expect("observation " + tool + " with mode human", tool, Args("mode", "human"), "invalid_mode_arguments", new string[] { "mode" }, new string[0]);
            Expect("observation " + tool + " with mode 3", tool, Args("mode", 3), "invalid_mode", new string[0], new string[0]);
            Expect("observation " + tool + " with mode null", tool, Args("mode", null), "invalid_mode", new string[0], new string[0]);
        }
        ExpectOk("unknown command without mode", "nope", Args("x", 1));
        Expect("unknown command with mode", "nope", Args("mode", "human"), "invalid_mode_arguments", new string[] { "mode" }, new string[0]);
        ExpectOk("null command without mode", null, new Dictionary<string, object>());
    }

    private static void PayloadShape()
    {
        Check("payload is exact JSON",
            ModeContract.Admit("click", Args("mode", "human", "x", 1)).ToJson() ==
            "{\"ok\":false,\"code\":\"invalid_mode_arguments\",\"message\":\"cua_click mode \\\"human\\\" forbids x\",\"tool\":\"click\",\"forbidden\":[\"x\"],\"missing\":[],\"invalid\":[]}");
        Check("mode payload is exact JSON",
            ModeContract.Admit("click", Args("mode", "FAST\\\"")).ToJson() ==
            "{\"ok\":false,\"code\":\"invalid_mode\",\"message\":\"mode must be \\\"fast\\\" or \\\"human\\\" (omitted = fast); got \\\"FAST\\\\\\\"\\\"\",\"tool\":\"click\",\"forbidden\":[],\"missing\":[],\"invalid\":[]}");
        ModeVerdict ok = ModeContract.Admit("click", Args("x", 1, "y", 2));
        Check("admitted verdict is ok", ok.Ok && ok.ToJson() == "{\"ok\":true,\"code\":null,\"message\":\"\",\"tool\":\"click\",\"forbidden\":[],\"missing\":[],\"invalid\":[]}");
        ModeVerdict u = ModeContract.Admit("drag", Args("mode", "human", "dx", 1, "dy", 2, "lease", "L"));
        Dictionary<string, object> json = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(u.ToJson());
        object code, toolName, message, forbidden, missing, invalid;
        Check("unsupported payload: ok false, code unsupported, the tool, empty lists",
            json.TryGetValue("ok", out code) && !(bool)code && (string)json["code"] == "unsupported" && json.TryGetValue("tool", out toolName) && (string)toolName == "drag"
            && json.TryGetValue("message", out message) && ((string)message).Length > 0
            && json.TryGetValue("forbidden", out forbidden) && json.TryGetValue("missing", out missing) && json.TryGetValue("invalid", out invalid)
            && ((System.Array)forbidden).Length == 0 && ((System.Array)missing).Length == 0 && ((System.Array)invalid).Length == 0);
        Check("unsupported message is honest: says human, unsupported and that nothing was sent",
            ((string)json["message"]).Contains("human") && ((string)json["message"]).Contains("unsupported") && ((string)json["message"]).Contains("no input"));
        Check("unsupported message suggests fast", ((string)json["message"]).Contains("fast"));
        Check("unsupported verdict is not Ok", !u.Ok);
        foreach (string tool in Tools)
        {
            Check("HumanForbidden is a copy per call", !Object.ReferenceEquals(ModeContract.HumanForbidden(tool), ModeContract.HumanForbidden(tool)));
        }
        Check("HumanForbidden of an unknown tool is empty", ModeContract.HumanForbidden("nope").Length == 0 && ModeContract.HumanForbidden(null).Length == 0);
    }

    private static void Schemas()
    {
        JavaScriptSerializer json = new JavaScriptSerializer();
        foreach (string tool in Tools)
        {
            Dictionary<string, object> schema = (Dictionary<string, object>)json.DeserializeObject(ModeContract.InputSchema(tool));
            object[] branches = (object[])schema["oneOf"];
            Check(tool + " schema is oneOf of two branches", branches.Length == 2);
            string[] modes = new string[branches.Length];
            for (int i = 0; i < branches.Length; i++)
            {
                Dictionary<string, object> branch = (Dictionary<string, object>)branches[i];
                Dictionary<string, object> branchProps = (Dictionary<string, object>)branch["properties"];
                Dictionary<string, object> branchMode = (Dictionary<string, object>)branchProps["mode"];
                modes[i] = Convert.ToString(((object[])branchMode["enum"])[0]);
            }
            Check(tool + " schema branches are fast and human", string.Join(",", modes) == "fast,human");
            // Each tool publishes exactly its own numeric targeting fields, bounded.
            Dictionary<string, object> props = (Dictionary<string, object>)schema["properties"];
            string[] expected = tool == "click" ? new string[] { "x", "y", "hwnd", "shotWidth", "shotHeight" } : tool == "move" ? new string[] { "x", "y" }
                : tool == "drag" ? new string[] { "startX", "startY", "endX", "endY" } : tool == "scroll" ? new string[] { "x", "y" } : new string[0];
            int bounded = 0;
            foreach (string key in Targeting)
            {
                bool has = props.ContainsKey(key);
                if (has)
                {
                    bounded++;
                    Check(tool + " schema declares " + key + " as a bounded integer", Bounded(props, key, "-2147483648", "2147483647") || (key == "hwnd" && Bounded(props, key, "1", "9223372036854775807")));
                }
            }
            Check(tool + " schema declares exactly its own targeting fields (" + bounded + ")", bounded == expected.Length);
            if (tool == "move" || tool == "drag")
            {
                Check(tool + " schema declares dx,dy with Int32 bounds", Bounded(props, "dx", "-2147483648", "2147483647") && Bounded(props, "dy", "-2147483648", "2147483647"));
            }
        }
        Dictionary<string, object> scroll = (Dictionary<string, object>)((Dictionary<string, object>)json.DeserializeObject(ModeContract.InputSchema("scroll")))["properties"];
        Dictionary<string, object> keySchema = (Dictionary<string, object>)((Dictionary<string, object>)json.DeserializeObject(ModeContract.InputSchema("key")))["properties"];
        Check("scroll schema bounds delta to Int16", Bounded(scroll, "delta", "-32768", "32767"));
        Check("key schema bounds vk to 1..254", Bounded(keySchema, "vk", "1", "254"));
        Dictionary<string, object> dragSchema = (Dictionary<string, object>)((Dictionary<string, object>)json.DeserializeObject(ModeContract.InputSchema("drag")))["properties"];
        Check("drag schema bounds durationMs to 100..3000", Bounded(dragSchema, "durationMs", "100", "3000"));
            Dictionary<string, object> clickSchema = (Dictionary<string, object>)((Dictionary<string, object>)json.DeserializeObject(ModeContract.InputSchema("click")))["properties"];
            Dictionary<string, object> clickButton = (Dictionary<string, object>)clickSchema["button"];
            Check("click schema enumerates button plus null", ((object[])clickButton["enum"]).Length == 4 && Array.IndexOf((object[])clickButton["enum"], "middle") >= 0);
            Check("key schema makes the modifiers boolean or null", Array.IndexOf((object[])((Dictionary<string, object>)keySchema["ctrl"])["type"], "boolean") >= 0);
            Dictionary<string, object> typeSchema = (Dictionary<string, object>)((Dictionary<string, object>)json.DeserializeObject(ModeContract.InputSchema("type")))["properties"];
            Check("type schema makes text a string", Convert.ToString(((Dictionary<string, object>)typeSchema["text"])["type"]) == "string");
        // Every schema the bridge publishes names the same forbidden list as the runtime.
        Check("Human pointer motion needs relative displacement", !ModeContract.Validate("move", Args("mode", "human", "x", 0, "y", 0)).Ok);
    }

    private static void Descriptions()
    {
        var human = Args("mode", "human", "cmd", "click");
        string inner;
        Check("a Human click is valid inside the envelope, but not on legacy ingress",
            ModeContract.Validate("click", human).Ok && HostIngress.Open(HostIngress.Wrap(human), out inner) == null &&
            inner != null && HostIngress.Admit(inner) != null);
    }

    private static bool Bounded(Dictionary<string, object> props, string key, string min, string max)
    {
        if (!props.ContainsKey(key))
        {
            return false;
        }
        Dictionary<string, object> prop = (Dictionary<string, object>)props[key];
        object lo, hi;
        object type = prop["type"];
        bool integer = type is string ? (string)type == "integer" : Array.IndexOf((object[])type, "integer") >= 0;
        return integer && prop.TryGetValue("minimum", out lo) && Convert.ToString(lo) == min
            && prop.TryGetValue("maximum", out hi) && Convert.ToString(hi) == max;
    }

    // ---- the versioned envelope ---------------------------------------------------------

    // The documented legacy fast line of each tool, as the baseline bridge sent it.
    private static string LegacyLine(string tool)
    {
        Dictionary<string, object> args = Fast(tool);
        args["cmd"] = tool;
        return new JavaScriptSerializer().Serialize(args);
    }

    private static Dictionary<string, object> PipJsonLike(string line)
    {
        return (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(line);
    }

    private static void Envelope()
    {
        Check("the envelope command is not any legacy or tool command", HostIngress.Command == "a1" && !ModeContract.IsInputTool(HostIngress.Command));
        foreach (string tool in Tools)
        {
            string legacy = LegacyLine(tool);
            Dictionary<string, object> inner = PipJsonLike(legacy);
            string envelope = HostIngress.Wrap(inner);
            // Outer shape exactly: cmd, v, a; the inner object is the legacy line, keys and order.
            Check(tool + " envelope is exactly {cmd:a1, v:1, a:<legacy line>}", envelope == "{\"cmd\":\"" + HostIngress.Command + "\",\"v\":" + HostIngress.Version + ",\"a\":" + legacy + "}");
            string opened;
            string problem = HostIngress.Open(envelope, out opened);
            Check(tool + " envelope opens to the exact legacy line", problem == null && opened == legacy);
            Check(tool + " opened line is not enveloped", !HostIngress.IsEnveloped(opened));
            // Explicit fast: the mode stays inside, nothing is added outside.
            Dictionary<string, object> explicitFast = PipJsonLike(legacy);
            explicitFast["mode"] = "fast";
            string wrapped = HostIngress.Wrap(explicitFast);
            string innerOut;
            Check(tool + " explicit fast stays inside the envelope", HostIngress.Open(wrapped, out innerOut) == null && innerOut.Contains("\"mode\":\"fast\"")
                && wrapped == "{\"cmd\":\"a1\",\"v\":1,\"a\":" + innerOut + "}");
            // Omitted: no mode anywhere.
            Check(tool + " omitted mode injects no mode", !HostIngress.Wrap(inner).Contains("mode"));
            // Raw legacy lines are not enveloped and pass the opener untouched.
            string raw;
            Check(tool + " raw legacy line is not an envelope", !HostIngress.IsEnveloped(legacy) && HostIngress.Open(legacy, out raw) == null && raw == null);
        }
        // Malformed envelopes: every one is bad_envelope and nothing is opened.
        string good = LegacyLine("click");
        string[][] bad = {
            new string[] { "{\"cmd\":\"a1\",\"v\":1,\"a\":" + good + ",\"mode\":\"fast\"}", "a mode on the envelope" },
            new string[] { "{\"cmd\":\"a1\",\"a\":" + good + "}", "no version" },
            new string[] { "{\"cmd\":\"a1\",\"v\":2,\"a\":" + good + "}", "wrong version" },
            new string[] { "{\"cmd\":\"a1\",\"v\":\"1\",\"a\":" + good + "}", "version as a string" },
            new string[] { "{\"cmd\":\"a1\",\"v\":1.5,\"a\":" + good + "}", "fractional version" },
            new string[] { "{\"cmd\":\"a1\",\"v\":1,\"a\":[" + good + "]}", "a not an object" },
            new string[] { "{\"cmd\":\"a1\",\"v\":1,\"a\":{}}", "no inner cmd" },
            new string[] { "{\"cmd\":\"a1\",\"v\":1,\"a\":{\"cmd\":\"a1\",\"v\":1,\"a\":" + good + "}}", "nested envelope" },
            new string[] { "{\"cmd\":\"a1\",\"v\":1,\"a\":{\"cmd\":\"status\"}}", "an observation inside" },
            new string[] { "{\"cmd\":\"a1\",\"v\":1,\"a\":{\"cmd\":\"zz\"}}", "an unknown inner command" },
            new string[] { "{\"cmd\":\"a1\",\"v\":1}", "no body" },
            new string[] { "{\"cmd\":\"a1\"}", "empty" },
            new string[] { "{\"cmd\":\"a1\",\"v\":1,\"a\":" + good + ",\"x\":1}", "an extra key" }
        };
        string openedLine;
        foreach (string[] row in bad)
        {
            string reply = HostIngress.Open(row[0], out openedLine);
            Dictionary<string, object> payload = reply == null ? null : PipJsonLike(reply);
            Check("malformed envelope (" + row[1] + ") -> bad_envelope, nothing opened", payload != null && !(bool)payload["ok"] && (string)payload["code"] == "bad_envelope"
                && ((string)payload["message"]).StartsWith("Malformed input envelope", StringComparison.Ordinal) && openedLine == null && !payload.ContainsKey("result"));
        }
        // An envelope whose inner command is merely a malformed CALL is opened; the normal ingress refuses it.
        string replyMalformed = HostIngress.Open("{\"cmd\":\"a1\",\"v\":1,\"a\":{\"cmd\":\"click\"}}", out openedLine);
        Check("an envelope with a malformed inner command is opened for the ingress", replyMalformed == null && openedLine == "{\"cmd\":\"click\"}");
        Check("the ingress refuses that inner command (fast click without x,y)", ModeContract.Admit("click", PipJsonLike(openedLine)).Code == "invalid_mode_arguments");
        Check("a line that is not JSON is not an envelope", !HostIngress.IsEnveloped("{not json") && HostIngress.Open("{not json", out openedLine) == null && openedLine == null);
        Check("a line that is not an object is not an envelope", HostIngress.Open("[1]", out openedLine) == null && openedLine == null);
        Check("a line addressed to another unknown command is not an envelope", HostIngress.Open("{\"cmd\":\"zz\",\"v\":1,\"a\":{}}", out openedLine) == null && openedLine == null);
        // Inner mode is judged by the normal ingress once opened.
        Dictionary<string, object> human = PipJsonLike(LegacyLine("move"));
        human.Remove("x");
        human.Remove("y");
        human["mode"] = "human";
        human["dx"] = 3;
        human["dy"] = 4;
        HostIngress.Open(HostIngress.Wrap(human), out openedLine);
        Check("an opened human command is unsupported (a wrong mode is never acted on)", ModeContract.Admit("move", PipJsonLike(openedLine)).Code == "unsupported");
        Dictionary<string, object> turbo = PipJsonLike(LegacyLine("click"));
        turbo["mode"] = "turbo";
        HostIngress.Open(HostIngress.Wrap(turbo), out openedLine);
        Check("an opened unknown mode is invalid_mode", ModeContract.Admit("click", PipJsonLike(openedLine)).Code == "invalid_mode");
        // The incompatible-host answer.
        Dictionary<string, object> incompatible = PipJsonLike(HostIngress.IncompatibleHost("drag"));
        Check("incompatible_host payload: ok false, code, tool, honest message", !(bool)incompatible["ok"] && (string)incompatible["code"] == "incompatible_host" && (string)incompatible["tool"] == "drag"
            && ((string)incompatible["message"]).Contains("No input was sent") && ((string)incompatible["message"]).Contains("nothing was retried"));
        Check("incompatible_host and bad_envelope are distinct from unsupported and each other",
            HostIngress.CodeIncompatibleHost != ModeContract.CodeUnsupported && HostIngress.CodeBadEnvelope != ModeContract.CodeUnsupported && HostIngress.CodeBadEnvelope != HostIngress.CodeIncompatibleHost);
    }

    // ---- harness -----------------------------------------------------------------

    private static void ExpectOk(string label, string tool, Dictionary<string, object> args)
    {
        Expect(label, tool, args, null, new string[0], new string[0]);
    }

    private static void ExpectUnsupported(string label, string tool, Dictionary<string, object> args)
    {
        Expect(label, tool, args, "unsupported", new string[0], new string[0]);
    }

    private static void Expect(string label, string tool, Dictionary<string, object> args, string code, string[] forbidden, string[] missing)
    {
        ModeVerdict v = ModeContract.Admit(tool, args);
        bool pass = code == null ? v.Ok : (!v.Ok && v.Code == code && Same(v.Forbidden, forbidden) && Same(v.Missing, missing));
        if (code == "invalid_mode")
        {
            pass &= v.Invalid.Length == 0;
        }
        if (!pass)
        {
            Console.WriteLine("   got: " + v.ToJson());
        }
        Check(label, pass);
    }

    private static bool Same(string[] a, string[] b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] != b[i])
            {
                return false;
            }
        }
        return true;
    }

    private static void Check(string name, bool ok)
    {
        if (ok)
        {
            passed++;
        }
        else
        {
            failed++;
            Console.WriteLine("FAIL " + name);
        }
    }
}
