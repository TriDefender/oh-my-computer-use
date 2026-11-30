using System;
using System.Collections.Generic;
using System.Text;

// Standalone A protocol boundary: the per-action mode contract of the six
// cua_* input tools, plus the host ingress that applies it. Pure: no UI, no
// pipe, no host type, so it is compiled into BOTH the stdio bridge (the check
// before anything reaches the pipe) and the host (the same check again before
// anything is dispatched), and unit-tested without either.
//
// mode is chosen PER ACTION. Omitted mode is "fast". Nothing is cached or
// persisted: every call is judged on its own arguments only.
//
// This build has NO Human executor. A human action is therefore:
//   1. validated (forbidden targeting keys, required arguments, number and
//      type rules) and refused with invalid_mode / invalid_mode_arguments when
//      malformed, like any other call;
//   2. otherwise refused with the explicit code "unsupported". No input is
//      sent and the bridge does not even open the pipe to the host, whatever
//      the host claims to support.
// "human" never accepts absolute targets of any kind (x, y, hwnd, shotWidth,
// shotHeight, startX, startY, endX, endY) on any of the six tools.

internal sealed class ModeVerdict
{
    // null Code means the arguments are valid.
    public readonly string Code;
    public readonly string Message;
    public readonly string Tool;
    // Which forbidden keys were present / which required keys are missing or
    // null / which supplied keys are not a valid value. Never null.
    public readonly string[] Forbidden;
    public readonly string[] Missing;
    public readonly string[] Invalid;

    private static readonly string[] None = new string[0];

    internal ModeVerdict(string code, string message, string tool, string[] forbidden, string[] missing, string[] invalid)
    {
        Code = code;
        Message = message ?? "";
        Tool = tool ?? "";
        Forbidden = forbidden ?? None;
        Missing = missing ?? None;
        Invalid = invalid ?? None;
    }

    public bool Ok
    {
        get { return Code == null; }
    }

    // {"ok":false,"code":...,"message":...,"tool":...,"forbidden":[...],"missing":[...],"invalid":[...]}
    // A valid verdict serialises too (ok true, code null) instead of throwing.
    public string ToJson()
    {
        StringBuilder sb = new StringBuilder();
        sb.Append("{\"ok\":").Append(Ok ? "true" : "false").Append(",\"code\":");
        AppendString(sb, Code);
        sb.Append(",\"message\":");
        AppendString(sb, Message);
        sb.Append(",\"tool\":");
        AppendString(sb, Tool);
        sb.Append(",\"forbidden\":");
        AppendArray(sb, Forbidden);
        sb.Append(",\"missing\":");
        AppendArray(sb, Missing);
        sb.Append(",\"invalid\":");
        AppendArray(sb, Invalid);
        sb.Append('}');
        return sb.ToString();
    }

    private static void AppendArray(StringBuilder sb, string[] items)
    {
        sb.Append('[');
        for (int i = 0; i < items.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(',');
            }
            AppendString(sb, items[i]);
        }
        sb.Append(']');
    }

    private static void AppendString(StringBuilder sb, string value)
    {
        if (value == null)
        {
            sb.Append("null");
            return;
        }
        sb.Append('"');
        foreach (char c in value)
        {
            if (c == '"' || c == '\\')
            {
                sb.Append('\\');
                sb.Append(c);
            }
            else if (c < 0x20)
            {
                sb.Append("\\u");
                sb.Append(((int)c).ToString("x4"));
            }
            else
            {
                sb.Append(c);
            }
        }
        sb.Append('"');
    }
}

internal static class ModeContract
{
    public const string Fast = "fast";
    public const string Human = "human";
    public const string CodeInvalidMode = "invalid_mode";
    public const string CodeInvalidArguments = "invalid_mode_arguments";
    public const string CodeUnsupported = "unsupported";

    public const string RangeInt32 = "-2147483648..2147483647";
    public const string RangeInt16 = "-32768..32767";
    public const string RangeHandle = "1..9223372036854775807";
    public const string RangeVk = "1..254";
    public const string RangeDuration = "100..3000";

    public static readonly string[] InputTools = { "click", "move", "type", "key", "drag", "scroll" };
    // Every absolute targeting key a fast pointer tool reads (PipJson.Int(cmd, "<key>")),
    // in the order a verdict lists them.
    public static readonly string[] TargetingKeys = { "startX", "startY", "endX", "endY", "x", "y", "hwnd", "shotWidth", "shotHeight" };
    // Relative displacements: human-only, so a fast pointer call that carries them is refused, not ignored.
    public static readonly string[] RelativeKeys = { "dx", "dy" };
    private static readonly string[] None = new string[0];

    private enum Kind { Int, Bool, Text, ClickButton, DragButton }

    private sealed class Field
    {
        public readonly string Key;
        public readonly Kind Kind;
        public readonly bool HumanRequired;
        public readonly bool FastRequired;

        internal Field(string key, ModeContract.Kind kind, bool humanRequired, bool fastRequired)
        {
            Key = key;
            Kind = kind;
            HumanRequired = humanRequired;
            FastRequired = fastRequired;
        }
    }

    private static readonly Dictionary<string, Field[]> Fields = BuildFields();
    // Tools whose fast branch refuses dx, dy.
    private static readonly Dictionary<string, bool> Relative = new Dictionary<string, bool> {
        { "click", true }, { "move", true }, { "drag", true }, { "scroll", true }
    };

    private static Dictionary<string, Field[]> BuildFields()
    {
        Dictionary<string, Field[]> fields = new Dictionary<string, Field[]>();
        fields["click"] = new Field[] {
            new Field("x", Kind.Int, false, true), new Field("y", Kind.Int, false, true),
            new Field("hwnd", Kind.Int, false, false), new Field("shotWidth", Kind.Int, false, false), new Field("shotHeight", Kind.Int, false, false),
            new Field("button", Kind.ClickButton, false, false) };
        fields["move"] = new Field[] {
            new Field("x", Kind.Int, false, true), new Field("y", Kind.Int, false, true),
            new Field("dx", Kind.Int, true, false), new Field("dy", Kind.Int, true, false) };
        fields["type"] = new Field[] { new Field("text", Kind.Text, true, true) };
        fields["key"] = new Field[] {
            new Field("vk", Kind.Int, true, true), new Field("ctrl", Kind.Bool, false, false), new Field("alt", Kind.Bool, false, false),
            new Field("shift", Kind.Bool, false, false), new Field("win", Kind.Bool, false, false) };
        fields["drag"] = new Field[] {
            new Field("startX", Kind.Int, false, true), new Field("startY", Kind.Int, false, true),
            new Field("endX", Kind.Int, false, true), new Field("endY", Kind.Int, false, true),
            new Field("dx", Kind.Int, true, false), new Field("dy", Kind.Int, true, false),
            new Field("durationMs", Kind.Int, false, false), new Field("button", Kind.DragButton, false, false) };
        fields["scroll"] = new Field[] {
            new Field("x", Kind.Int, false, false), new Field("y", Kind.Int, false, false), new Field("delta", Kind.Int, false, false) };
        return fields;
    }

    public static bool IsInputTool(string tool)
    {
        return tool != null && Fields.ContainsKey(tool);
    }

    // Keys the human branch refuses on every input tool, in canonical order (a copy per call).
    public static string[] HumanForbidden(string tool)
    {
        return IsInputTool(tool) ? (string[])TargetingKeys.Clone() : new string[0];
    }

    // Keys the fast branch refuses (dx, dy); empty for the keyboard tools and anything else.
    public static string[] FastForbidden(string tool)
    {
        bool relative;
        return tool != null && Relative.TryGetValue(tool, out relative) && relative ? (string[])RelativeKeys.Clone() : new string[0];
    }

    // The numeric fields of `tool` that the boundary judges, in the order a verdict lists them.
    public static string[] NumberFields(string tool)
    {
        Field[] fields;
        if (!IsInputTool(tool))
        {
            return new string[0];
        }
        fields = Fields[tool];
        List<string> keys = new List<string>();
        foreach (Field field in fields)
        {
            if (field.Kind == Kind.Int)
            {
                keys.Add(field.Key);
            }
        }
        return keys.ToArray();
    }

    // The inclusive domain of one numeric field.
    public static void NumberRange(string key, out long min, out long max)
    {
        if (key == "delta")
        {
            min = short.MinValue;
            max = short.MaxValue;
        }
        else if (key == "hwnd")
        {
            min = 1;
            max = long.MaxValue;
        }
        else if (key == "vk")
        {
            min = 1;
            max = 254;
        }
        else if (key == "durationMs")
        {
            min = 100;
            max = 3000;
        }
        else
        {
            min = int.MinValue;
            max = int.MaxValue;
        }
    }

    // The schema bounds of one numeric field, for the published tool schema.
    public static string Bounds(string key)
    {
        if (key == "delta")
        {
            return RangeInt16;
        }
        if (key == "hwnd")
        {
            return RangeHandle;
        }
        if (key == "vk")
        {
            return RangeVk;
        }
        if (key == "durationMs")
        {
            return RangeDuration;
        }
        return RangeInt32;
    }

    // True only for a real finite whole JSON number inside [min, max]: int,
    // long, short, byte-sized integers, or a decimal/double with no fractional
    // part. bool, string, null, NaN, Infinity, ulong and anything out of range
    // are false: nothing is coerced, converted or rounded. `number` is 0 then.
    public static bool TryNumber(object value, long min, long max, out long number)
    {
        number = 0;
        if (value is int)
        {
            number = (int)value;
        }
        else if (value is long)
        {
            number = (long)value;
        }
        else if (value is short)
        {
            number = (short)value;
        }
        else if (value is byte)
        {
            number = (byte)value;
        }
        else if (value is sbyte)
        {
            number = (sbyte)value;
        }
        else if (value is ushort)
        {
            number = (ushort)value;
        }
        else if (value is uint)
        {
            number = (uint)value;
        }
        else if (value is decimal)
        {
            decimal d = (decimal)value;
            if (decimal.Truncate(d) != d || d < long.MinValue || d > long.MaxValue)
            {
                return false;
            }
            number = (long)d;
        }
        else if (value is double)
        {
            double d = (double)value;
            if (double.IsNaN(d) || double.IsInfinity(d) || d != Math.Floor(d) || d < -9.2e18 || d >= 9.2e18)
            {
                return false;
            }
            number = (long)d;
        }
        else
        {
            return false;
        }
        return number >= min && number <= max;
    }

    public static bool IsNumber(object value, long min, long max)
    {
        long n;
        return TryNumber(value, min, max, out n);
    }

    // "fast" when omitted, "human" when asked, null when the value is neither.
    public static string ReadMode(IDictionary<string, object> args)
    {
        object value;
        if (args == null || !args.TryGetValue("mode", out value))
        {
            return Fast;
        }
        string mode = value as string;
        if (mode == Fast || mode == Human)
        {
            return mode;
        }
        return null;
    }

    public static string Describe(object value)
    {
        if (value == null)
        {
            return "null";
        }
        string text;
        try
        {
            text = Convert.ToString(value);
        }
        catch
        {
            text = value.GetType().Name;
        }
        if (text.Length > 40)
        {
            text = text.Substring(0, 40) + "...";
        }
        return value is string ? "\"" + text + "\"" : text;
    }

    // Validates the per-action mode and the mode-specific arguments of one
    // tool call. `tool` is the short command name (click, move, ...). A valid
    // human call is Ok here: Admit turns it into "unsupported".
    public static ModeVerdict Validate(string tool, IDictionary<string, object> args)
    {
        if (args == null)
        {
            args = new Dictionary<string, object>();
        }
        string name = tool ?? "";

        if (!IsInputTool(name))
        {
            // Observation tools have no mode; a caller that sends one is confused about the contract.
            if (args.ContainsKey("mode"))
            {
                object raw;
                args.TryGetValue("mode", out raw);
                if (ReadMode(args) == null)
                {
                    return InvalidMode(name, raw);
                }
                return new ModeVerdict(CodeInvalidArguments,
                    "cua_" + name + " takes no mode; mode is per input action (cua_click, cua_move, cua_type, cua_key, cua_drag, cua_scroll)",
                    name, new string[] { "mode" }, None, None);
            }
            return new ModeVerdict(null, "", name, None, None, None);
        }

        object modeValue;
        args.TryGetValue("mode", out modeValue);
        string mode = ReadMode(args);
        if (mode == null)
        {
            return InvalidMode(name, modeValue);
        }
        Field[] fields = Fields[name];

        if (mode == Fast)
        {
            bool relative;
            if (Relative.TryGetValue(name, out relative) && relative && (args.ContainsKey("dx") || args.ContainsKey("dy")))
            {
                string[] present = Present(RelativeKeys, args);
                return new ModeVerdict(CodeInvalidArguments,
                    "cua_" + name + " mode \"fast\" forbids " + Join(present) + "; dx,dy are human-only relative displacements",
                    name, present, None, None);
            }
            List<string> absent = Absent(fields, false, args);
            if (absent.Count > 0)
            {
                // A fast click/move without x,y would reach the host, whose default turns a missing x/y into 0,0;
                // a key without vk would send scan code 0.
                return new ModeVerdict(CodeInvalidArguments,
                    "cua_" + name + " mode \"fast\" requires " + Join(absent) + "; send them with the mode omitted or set to \"fast\"",
                    name, None, absent.ToArray(), None);
            }
            return JudgeOrOk(fields, args, name, "fast");
        }

        string[] forbidden = Present(TargetingKeys, args);
        List<string> missing = Absent(fields, true, args);
        if (forbidden.Length == 0 && missing.Count == 0)
        {
            return JudgeOrOk(fields, args, name, "human");
        }
        StringBuilder message = new StringBuilder();
        message.Append("cua_").Append(name).Append(" mode \"human\" ");
        if (forbidden.Length > 0)
        {
            message.Append("forbids ").Append(Join(forbidden));
        }
        if (missing.Count > 0)
        {
            if (forbidden.Length > 0)
            {
                message.Append("; ");
            }
            message.Append("requires ").Append(Join(missing.ToArray()));
        }
        return new ModeVerdict(CodeInvalidArguments, message.ToString(), name, forbidden, missing.ToArray(), None);
    }

    // What the bridge and the host both ask: the verdict of a malformed call,
    // "unsupported" for a valid human call, or Ok for a fast one.
    public static ModeVerdict Admit(string tool, IDictionary<string, object> args)
    {
        ModeVerdict verdict = Validate(tool, args);
        if (verdict.Ok && ReadMode(args) == Human)
        {
            return Unsupported(tool ?? "");
        }
        return verdict;
    }

    public static ModeVerdict Unsupported(string tool)
    {
        return new ModeVerdict(CodeUnsupported,
            "cua_" + (tool ?? "") + " mode \"human\" is unsupported in this build: there is no Human executor, so no input was sent to the child session. Omit mode or pass mode \"fast\".",
            tool ?? "", None, None, None);
    }

    // Supplied fields that are not a valid value for their kind, in field order.
    private static List<string> BadFields(Field[] fields, IDictionary<string, object> args)
    {
        List<string> bad = new List<string>();
        foreach (Field field in fields)
        {
            object value;
            if (!args.TryGetValue(field.Key, out value) || value == null)
            {
                continue;
            }
            bool ok;
            switch (field.Kind)
            {
                case Kind.Bool:
                    ok = value is bool;
                    break;
                case Kind.Text:
                    ok = value is string;
                    break;
                case Kind.ClickButton:
                    ok = value is string && ((string)value == "left" || (string)value == "right" || (string)value == "middle");
                    break;
                case Kind.DragButton:
                    ok = value is string && (string)value == "left";
                    break;
                default:
                    long min, max, number;
                    NumberRange(field.Key, out min, out max);
                    ok = TryNumber(value, min, max, out number);
                    break;
            }
            if (!ok)
            {
                bad.Add(field.Key);
            }
        }
        return bad;
    }

    private static ModeVerdict JudgeOrOk(Field[] fields, IDictionary<string, object> args, string name, string mode)
    {
        List<string> bad = BadFields(fields, args);
        if (bad.Count == 0)
        {
            return new ModeVerdict(null, "", name, None, None, None);
        }
        return new ModeVerdict(CodeInvalidArguments,
            "cua_" + name + " mode \"" + mode + "\" requires " + DescribeRanges(bad)
            + " as finite whole JSON numbers inside their range, booleans as booleans, buttons as left/right/middle (left for a drag), text as a string; nothing is coerced",
            name, None, None, bad.ToArray());
    }

    // Required keys (for the mode) that are absent or null.
    private static List<string> Absent(Field[] fields, bool human, IDictionary<string, object> args)
    {
        List<string> absent = new List<string>();
        foreach (Field field in fields)
        {
            bool required = human ? field.HumanRequired : field.FastRequired;
            object value;
            if (required && (!args.TryGetValue(field.Key, out value) || value == null))
            {
                absent.Add(field.Key);
            }
        }
        return absent;
    }

    private static string[] Present(string[] keys, IDictionary<string, object> args)
    {
        List<string> present = new List<string>();
        foreach (string key in keys)
        {
            if (args.ContainsKey(key))
            {
                present.Add(key);
            }
        }
        return present.ToArray();
    }

    // "x and y in -2147483648..2147483647" / "x in A..B, delta in C..D".
    private static string DescribeRanges(List<string> keys)
    {
        StringBuilder sb = new StringBuilder();
        string range = null;
        List<string> group = new List<string>();
        for (int i = 0; i <= keys.Count; i++)
        {
            string next = i < keys.Count ? Bounds(keys[i]) : null;
            if (i == keys.Count || (range != null && next != range))
            {
                if (sb.Length > 0)
                {
                    sb.Append(", ");
                }
                sb.Append(Join(group)).Append(" in ").Append(range);
                group.Clear();
            }
            if (i == keys.Count)
            {
                break;
            }
            range = next;
            group.Add(keys[i]);
        }
        return sb.ToString();
    }

    private static ModeVerdict InvalidMode(string name, object value)
    {
        return new ModeVerdict(CodeInvalidMode,
            "mode must be \"fast\" or \"human\" (omitted = fast); got " + Describe(value),
            name, None, None, None);
    }

    private static string Join(List<string> keys)
    {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < keys.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(keys.Count == 2 ? " and " : ", ");
            }
            sb.Append(keys[i]);
        }
        return sb.ToString();
    }

    private static string Join(string[] keys)
    {
        return Join(new List<string>(keys));
    }

    // ---- wire normalisation -----------------------------------------------------------

    private static readonly string[] NumberKeys = Concat(TargetingKeys, Concat(RelativeKeys, new string[] { "delta", "vk", "durationMs" }));

    // Called only AFTER Validate said Ok, so the pipe line carries plain ints
    // whatever numeric type the deserializer produced (a whole decimal 3.0
    // becomes int 3). `mode` and every other argument are left untouched; a
    // legacy integer payload is therefore byte-identical to before.
    public static void NormaliseNumbers(IDictionary<string, object> args)
    {
        if (args == null)
        {
            return;
        }
        long n, min, max;
        foreach (string key in NumberKeys)
        {
            object value;
            NumberRange(key, out min, out max);
            if (args.TryGetValue(key, out value) && value != null && TryNumber(value, min, max, out n))
            {
                args[key] = n >= int.MinValue && n <= int.MaxValue ? (object)(int)n : n;
            }
        }
    }

    private static string[] Concat(string[] first, string[] second)
    {
        string[] all = new string[first.Length + second.Length];
        first.CopyTo(all, 0);
        second.CopyTo(all, first.Length);
        return all;
    }

    // ---- published schemas -------------------------------------------------------------

    // Appended to the description of every input tool so the description cannot
    // promise more than the runtime does.
    public const string ModeNote = " Mode is per action. Omitted means fast. Human uses relative motion, the current child pointer, and interruptible paced keyboard input. All input uses the versioned envelope. Unsupported hosts refuse rather than falling back; do not automatically retry.";

    private static string Int(string key)
    {
        return Int(key, false);
    }

    // An optional field also accepts null: the runtime reads a null as "not
    // supplied" for everything that is not required.
    private static string Int(string key, bool nullable)
    {
        long min, max;
        NumberRange(key, out min, out max);
        return "\"" + key + "\":{\"type\":" + (nullable ? "[\"integer\",\"null\"]" : "\"integer\"") + ",\"minimum\":" + min + ",\"maximum\":" + max + ",\"description\":\"" + Bounds(key) + "\"}";
    }

    private static string Bool(string key)
    {
        return "\"" + key + "\":{\"type\":[\"boolean\",\"null\"]}";
    }

    // The inputSchema of one input tool, as JSON text. Two branches: the fast
    // one (mode omitted or "fast", with the legacy required keys) and the
    // human one (mode "human" required, every targeting key forbidden, the
    // relative arguments required). Both are validation statements only; the
    // runtime answer for the human branch is "unsupported".
    public static string InputSchema(string tool)
    {
        string lease = "\"lease\":{\"type\":\"string\",\"description\":\"Current input lease from the latest cua_status result. Required. Changes on cut/resume and on pip restart.\"}";
        string props;
        string fastRequired;
        string fastNot = "";
        string humanRequired;
        switch (tool)
        {
            case "click":
                props = lease + "," + Int("x") + "," + Int("y") + ",\"button\":{\"type\":[\"string\",\"null\"],\"enum\":[\"left\",\"right\",\"middle\",null]}," + Int("hwnd", true) + "," + Int("shotWidth", true) + "," + Int("shotHeight", true);
                fastRequired = "\"required\":[\"x\",\"y\"]";
                humanRequired = "\"required\":[\"mode\"]";
                break;
            case "move":
                props = lease + "," + Int("x") + "," + Int("y") + "," + Int("dx", true) + "," + Int("dy", true);
                fastRequired = "\"required\":[\"x\",\"y\"]";
                humanRequired = "\"required\":[\"mode\",\"dx\",\"dy\"]";
                break;
            case "type":
                props = lease + ",\"text\":{\"type\":\"string\",\"description\":\"Unicode text to type into the child session.\"}";
                fastRequired = "\"required\":[\"text\"]";
                humanRequired = "\"required\":[\"mode\",\"text\"]";
                break;
            case "key":
                props = lease + "," + Int("vk") + "," + Bool("ctrl") + "," + Bool("alt") + "," + Bool("shift") + "," + Bool("win");
                fastRequired = "\"required\":[\"vk\"]";
                humanRequired = "\"required\":[\"mode\",\"vk\"]";
                break;
            case "drag":
                props = lease + "," + Int("startX") + "," + Int("startY") + "," + Int("endX") + "," + Int("endY") + "," + Int("dx", true) + "," + Int("dy", true)
                    + ",\"durationMs\":{\"type\":[\"integer\",\"null\"],\"minimum\":100,\"maximum\":3000,\"default\":400},\"button\":{\"type\":[\"string\",\"null\"],\"enum\":[\"left\",null]}";
                fastRequired = "\"required\":[\"lease\",\"startX\",\"startY\",\"endX\",\"endY\"]";
                humanRequired = "\"required\":[\"mode\",\"dx\",\"dy\"]";
                break;
            default:
                props = lease + "," + Int("x", true) + "," + Int("y", true) + "," + Int("delta", true);
                fastRequired = "\"required\":[\"delta\"]";
                humanRequired = "\"required\":[\"mode\"]";
                break;
        }
        if (Relative.ContainsKey(tool))
        {
            fastNot = ",\"not\":{\"anyOf\":[{\"required\":[\"dx\"]},{\"required\":[\"dy\"]}]}";
        }
        StringBuilder humanNot = new StringBuilder("\"not\":{\"anyOf\":[");
        for (int i = 0; i < TargetingKeys.Length; i++)
        {
            if (i > 0)
            {
                humanNot.Append(',');
            }
            humanNot.Append("{\"required\":[\"").Append(TargetingKeys[i]).Append("\"]}");
        }
        humanNot.Append("]}");
        string mode = "\"mode\":{\"type\":\"string\",\"enum\":[\"fast\",\"human\"],\"description\":\"Omit for Fast. Human requires a compatible child-session executor.\"}";
        return "{\"type\":\"object\",\"properties\":{" + mode + "," + props + "},\"oneOf\":["
            + "{\"properties\":{\"mode\":{\"enum\":[\"fast\"]}}," + fastRequired + fastNot + "},"
            + "{\"properties\":{\"mode\":{\"enum\":[\"human\"]}}," + humanRequired + "," + humanNot + "}"
            + "]}";
    }
}

// The host's ingress: the versioned envelope and the mode check that
// PipForm.HandleCommand applies to a pipe line before it marshals to the UI
// thread, before the lease gate and before any input.
//
// Mixed-version gap this closes: a baseline host ignores "mode" and applies its
// own persisted "natural input" toggle to any raw fast command it receives.
// So the new bridge never puts a raw input command on the pipe. It wraps the
// exact legacy payload in an envelope whose outer command ("a1") exists only
// in this standalone build:
//
//   {"cmd":"a1","v":1,"a":{<the legacy line, keys and order untouched>}}
//
// A host that implements the envelope opens it and dispatches the inner line
// under the normal ingress, lease gate and dispatch. A baseline host does not
// know "a1": it answers unknown_cmd and sends nothing. The bridge turns that
// answer into "incompatible_host" and never retries the command raw. Raw fast
// commands are still accepted by the new host (an old bridge, or a direct pipe
// client, sends them), which is the documented trade-off: the envelope protects
// new bridge -> old host, the one direction where input could be mis-executed.
internal static class HostIngress
{
    public const string Command = "a1";
    public const int Version = 1;
    public const string CodeBadEnvelope = "bad_envelope";
    public const string CodeIncompatibleHost = "incompatible_host";

    // The envelope for one admitted input command. `inner` is the legacy
    // arguments dictionary exactly as it would have been sent raw (cmd last,
    // no mode added).
    public static string Wrap(IDictionary<string, object> inner)
    {
        Dictionary<string, object> outer = new Dictionary<string, object>();
        outer["cmd"] = Command;
        outer["v"] = Version;
        outer["a"] = inner;
        return new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(outer);
    }

    // True when `line` is addressed to this build's envelope command.
    public static bool IsEnveloped(string line)
    {
        Dictionary<string, object> request;
        return TryParse(line, out request) && request.ContainsKey("cmd") && Convert.ToString(request["cmd"]) == Command;
    }

    // Opens an envelope. Null and innerLine = the legacy line when the envelope
    // is well formed; null and innerLine = null when the line is not enveloped
    // (a raw command, handled by the caller as before); the refusal as JSON
    // text when it is addressed to "a1" but malformed. Strict: exactly the
    // keys cmd, v, a; v the whole number 1; a an object whose cmd is one of the
    // six input tools (so no nested envelope and no observation inside); the
    // inner mode is judged by the normal ingress afterwards.
    public static string Open(string line, out string innerLine)
    {
        innerLine = null;
        Dictionary<string, object> request;
        if (!TryParse(line, out request) || !request.ContainsKey("cmd") || Convert.ToString(request["cmd"]) != Command)
        {
            return null;
        }
        if (request.Count != 3 || !request.ContainsKey("v") || !request.ContainsKey("a"))
        {
            return BadEnvelope("an envelope carries exactly cmd, v and a");
        }
        object version;
        long number;
        request.TryGetValue("v", out version);
        if (version == null || !ModeContract.TryNumber(version, Version, Version, out number))
        {
            return BadEnvelope("v must be the whole number " + Version);
        }
        object body;
        request.TryGetValue("a", out body);
        Dictionary<string, object> inner = body as Dictionary<string, object>;
        if (inner == null)
        {
            return BadEnvelope("a must be an object");
        }
        object innerCommand;
        string name = inner.TryGetValue("cmd", out innerCommand) && innerCommand is string ? (string)innerCommand : null;
        if (!ModeContract.IsInputTool(name))
        {
            return BadEnvelope("a.cmd must be one of the six input commands (click, move, type, key, drag, scroll)");
        }
        innerLine = new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(inner);
        return null;
    }

    public static string IncompatibleHost(string tool)
    {
        Dictionary<string, object> root = new Dictionary<string, object>();
        root["ok"] = false;
        root["code"] = CodeIncompatibleHost;
        root["message"] = "The omo-pip host on this pipe does not implement the versioned input ingress (envelope " + Command + "/" + Version + "), so cua_" + tool
            + " was not sent: an older host would apply its own input-mode toggle to a fast command. No input was sent and nothing was retried. Observations still work; input needs the matching host build.";
        root["tool"] = tool;
        return new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(root);
    }

    private static string BadEnvelope(string why)
    {
        Dictionary<string, object> root = new Dictionary<string, object>();
        root["ok"] = false;
        root["code"] = CodeBadEnvelope;
        root["message"] = "Malformed input envelope: " + why + ". Nothing was dispatched.";
        return new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(root);
    }

    private static bool TryParse(string line, out Dictionary<string, object> request)
    {
        try
        {
            request = new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(line) as Dictionary<string, object>;
        }
        catch (Exception)
        {
            request = null;
        }
        return request != null;
    }

    // Null when the line is admitted (the caller dispatches it as before); the
    // refusal as JSON text otherwise. A line that is not JSON is admitted too:
    // the caller's own parse keeps answering it exactly as it always did.
    public static string Admit(string line)
    {
        Dictionary<string, object> request;
        try
        {
            request = new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(line) as Dictionary<string, object>;
        }
        catch (Exception)
        {
            return null;
        }
        if (request == null)
        {
            return null;
        }
        object command;
        string name = request.TryGetValue("cmd", out command) && command != null ? Convert.ToString(command) : "";
        ModeVerdict verdict = ModeContract.Admit(name, request);
        return verdict.Ok ? null : verdict.ToJson();
    }
}
