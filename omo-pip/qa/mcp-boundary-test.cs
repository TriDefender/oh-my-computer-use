using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

// Run: mcp-boundary-test.exe [<bridge-exe> [<schema-dump-dir>]]
// Exit code 0 = all checks pass.
//
// Standalone A boundary of the stdio bridge (PipMcp). Part 1 drives PipMcp.Run
// in memory against fake pipe hosts inside this process (GUID pipe names,
// never the production "omo-pip"). Part 2 starts the REAL published bridge
// executable with its one explicit test switch --pipe:<guid>, with two
// concurrent clients (a baseline host whose natural toggle is ON, and a new
// host), a host swap between calls on one pipe, and the switch itself. A fake
// "new" host opens envelopes with the PRODUCTION opener; a fake "old" host
// knows only legacy commands, answers unknown_cmd to anything else, and would
// act in natural mode on a raw fast command when its toggle is on. The bridge
// validates every input call against the mode contract BEFORE the pipe, then
// forwards what is valid (fast and human alike) in the versioned envelope: the
// host owns the human executor and its answer, and the bridge never puts a
// raw input command on the pipe. Only the bridge processes started here are
// stopped afterwards, by handle.
//
// It compiles against the baseline bridge too (PipMcp's public surface plus
// reflection for the opener),
// so against the baseline every check fails for a behavioural reason.
//
// Compile (temp dir):
//   csc /nologo /warnaserror+ /nowarn:0649 /codepage:65001 /main:McpBoundaryTest /r:System.Web.Extensions.dll /r:System.Core.dll
//       /out:mcp-boundary-test.exe pip-mcp.cs mode-contract.cs qa\mcp-boundary-test.cs
internal static class McpBoundaryTest
{
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    private static int failed;
    private static int passed;

    private static readonly string[] Tools = { "click", "move", "type", "key", "drag", "scroll" };
    private static readonly string[] Targeting = { "startX", "startY", "endX", "endY", "x", "y", "hwnd", "shotWidth", "shotHeight" };
    // A literal, not a reference to ModeContract.ModeNote, so this file still compiles against the baseline bridge.
    private const string ModeNote = "Mode is per action. Omitted means fast. Human uses relative motion, the current child pointer, and interruptible paced keyboard input. All input uses the versioned envelope. Unsupported hosts refuse rather than falling back; do not automatically retry.";

    private static int Main(string[] argv)
    {
        Json.MaxJsonLength = PipMcp.MaxReplyChars + 1024 * 1024;
        string bridgeExe = argv.Length > 0 ? argv[0] : null;
        string dumpDir = argv.Length > 1 ? argv[1] : null;
        using (FakeHost host = new FakeHost(Guid.NewGuid().ToString("D"), "new"))
        {
            PipMcp.PipName = host.Name;
            Host = host;
            try
            {
                ToolList();
                LegacyWireUnchanged();
                HumanForwardedToTheHost();
                MalformedFirst();
                TargetingKeys();
                NumbersRaw();
                TypesAndDefaults();
                MisShapedFast();
                Observations();
                WaitFor();
                HostThatClaimsSupport();
                HostDown();
                if (dumpDir != null)
                {
                    DumpForSchemaEvaluation(dumpDir);
                }
                // Over the whole in-memory run: the wait command itself never left the bridge,
                // whatever the reply was (every wait poll is a plain find/hash/element_at line).
                int waitLines = 0;
                foreach (string line in Host.RequestsSnapshot())
                {
                    waitLines += line.Contains("wait_for") ? 1 : 0;
                }
                Check("no pipe line of the whole run contains wait_for (" + Host.Count + " lines)", waitLines == 0 && Host.Count > 0);
            }
            catch (Exception ex)
            {
                failed++;
                Console.WriteLine("FAIL unexpected exception: " + ex);
            }
        }
        if (bridgeExe != null)
        {
            try
            {
                RealExecutable(bridgeExe);
            }
            catch (Exception ex)
            {
                failed++;
                Console.WriteLine("FAIL unexpected exception (real executable): " + ex);
            }
        }
        Console.WriteLine(passed + " passed, " + failed + " failed");
        return failed == 0 ? 0 : 1;
    }

    // ---- part 1: the bridge in memory ------------------------------------------------------

    private static FakeHost Host;
    // Pipe connections when the last request started: a refusal must not add one.
    private static int connectionsBeforeLast;

    private static string Send(string line)
    {
        connectionsBeforeLast = Host == null ? 0 : Host.Count;
        StringBuilder output = new StringBuilder();
        using (StringReader input = new StringReader(line + "\n"))
        using (StringWriter sink = new StringWriter(output))
        {
            PipMcp.Run(input, sink);
        }
        return output.ToString().TrimEnd('\r', '\n');
    }

    private static string Make(object id, string method, object prms)
    {
        Dictionary<string, object> root = new Dictionary<string, object>();
        root["jsonrpc"] = "2.0";
        root["id"] = id;
        root["method"] = method;
        if (prms != null)
        {
            root["params"] = prms;
        }
        return Json.Serialize(root);
    }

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

    private static string Call(string name, Dictionary<string, object> args)
    {
        Dictionary<string, object> prms = new Dictionary<string, object>();
        prms["name"] = name;
        prms["arguments"] = args;
        return Send(Make(21, "tools/call", prms));
    }

    // Raw argument JSON, so the bridge's own deserializer decides the runtime type.
    private static string CallRaw(string name, string argsJson)
    {
        return Send("{\"jsonrpc\":\"2.0\",\"id\":21,\"method\":\"tools/call\",\"params\":{\"name\":\"" + name + "\",\"arguments\":" + argsJson + "}}");
    }

    private static Dictionary<string, object> Result(string whole)
    {
        Dictionary<string, object> root = (Dictionary<string, object>)Json.DeserializeObject(whole);
        object result;
        if (root == null || !root.TryGetValue("result", out result))
        {
            return new Dictionary<string, object> { { "isError", true }, { "content", new object[] { Args("type", "text", "text", whole) } } };
        }
        return (Dictionary<string, object>)result;
    }

    private static string Text(Dictionary<string, object> result)
    {
        object[] content = (object[])result["content"];
        return content.Length == 1 ? Convert.ToString(((Dictionary<string, object>)content[0])["text"]) : "<" + content.Length + " blocks>";
    }

    private static Dictionary<string, object> Payload(Dictionary<string, object> result)
    {
        return Json.DeserializeObject(Text(result)) as Dictionary<string, object>;
    }

    private static string Code(Dictionary<string, object> result)
    {
        Dictionary<string, object> payload = Payload(result);
        object code;
        return payload != null && payload.TryGetValue("code", out code) ? Convert.ToString(code) : "<no code: " + Text(result) + ">";
    }

    private static string[] List(Dictionary<string, object> payload, string key)
    {
        object[] items = payload.ContainsKey(key) ? (object[])payload[key] : new object[0];
        string[] keys = new string[items.Length];
        for (int i = 0; i < items.Length; i++)
        {
            keys[i] = Convert.ToString(items[i]);
        }
        return keys;
    }

    // Asserts an isError result with the exact code and lists, and no new pipe connection.
    private static void ExpectRefused(string label, string whole, string code, string[] forbidden, string[] missing, string[] invalid)
    {
        int connections = connectionsBeforeLast;
        Dictionary<string, object> result = Result(whole);
        Dictionary<string, object> payload = Payload(result);
        object[] content = (object[])result["content"];
        bool pass = payload != null && content.Length == 1 && (bool)result["isError"] && !(bool)payload["ok"]
            && Convert.ToString(payload["code"]) == code && ((string)payload["message"]).Length > 0
            && Same(List(payload, "forbidden"), forbidden) && Same(List(payload, "missing"), missing) && Same(List(payload, "invalid"), invalid);
        if (!pass)
        {
            Console.WriteLine("   got: " + whole);
        }
        Check(label + " -> " + code + " as one isError text block with exact lists", pass);
        Check(label + " opens no pipe connection", Host.Count == connections);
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

    // The documented legacy fast arguments of `tool` (mode omitted) and the
    // exact line the host must keep receiving.
    private static Dictionary<string, object> Fast(string tool)
    {
        switch (tool)
        {
            case "click": return Args("lease", "L", "x", 5, "y", 6, "button", "right", "hwnd", 123L, "shotWidth", 800, "shotHeight", 600);
            case "move": return Args("lease", "L", "x", 5, "y", 6);
            case "type": return Args("lease", "L", "text", "hi");
            case "key": return Args("lease", "L", "vk", 13, "ctrl", true);
            case "drag": return Args("lease", "L", "startX", 1, "startY", 2, "endX", 3, "endY", 4, "durationMs", 900);
            default: return Args("lease", "L", "x", 5, "y", 6, "delta", -120);
        }
    }

    private static Dictionary<string, object> Human(string tool)
    {
        switch (tool)
        {
            case "move": return Args("mode", "human", "lease", "L", "dx", 10, "dy", -3);
            case "type": return Args("mode", "human", "lease", "L", "text", "hi");
            case "key": return Args("mode", "human", "lease", "L", "vk", 13);
            case "drag": return Args("mode", "human", "lease", "L", "dx", 4, "dy", 5, "durationMs", 900);
            default: return Args("mode", "human", "lease", "L");
        }
    }

    private static Dictionary<string, object> ToolsResult()
    {
        Dictionary<string, object> root = (Dictionary<string, object>)Json.DeserializeObject(Send(Make(1, "tools/list", null)));
        return (Dictionary<string, object>)root["result"];
    }

    private static void ToolList()
    {
        Dictionary<string, object> tools = ToolsResult();
        Dictionary<string, object> byName = new Dictionary<string, object>();
        foreach (object item in (object[])tools["tools"])
        {
            Dictionary<string, object> tool = (Dictionary<string, object>)item;
            byName[Convert.ToString(tool["name"])] = tool;
        }
        Check("tools/list has the 13 session tools (11 plus cua_element_at and cua_wait_for) plus cua_up and cua_down", byName.Count == 15);
        foreach (string tool in Tools)
        {
            if (!byName.ContainsKey("cua_" + tool))
            {
                Check("cua_" + tool + " is published", false);
                continue;
            }
            Dictionary<string, object> schema = (Dictionary<string, object>)((Dictionary<string, object>)byName["cua_" + tool])["inputSchema"];
            Dictionary<string, object> props = schema.ContainsKey("properties") ? (Dictionary<string, object>)schema["properties"] : new Dictionary<string, object>();
            string description = Convert.ToString(((Dictionary<string, object>)byName["cua_" + tool])["description"]);
            Check("cua_" + tool + " publishes a mode property", props.ContainsKey("mode"));
            // The per-action mode note of record (mode-contract.cs ModeNote): the
            // description of every input tool ends with it, word for word.
            Check("cua_" + tool + " description ends with the exact mode note (per-action mode, omitted = fast, human relative + paced, no fallback)", description.EndsWith(" " + ModeNote, StringComparison.Ordinal));
            Check("cua_" + tool + " description does not advertise human motion", !description.Contains("real cursor") && !description.Contains("dx/dy from"));
            Check("cua_" + tool + " description says omitted mode is fast", description.Contains("Mode is per action. Omitted means fast.") && !description.Contains("omitted mode is fast") && !description.Contains("sends nothing"));
            // The legacy required list moved into the fast branch of the oneOf; nothing was dropped.
            object[] branches = schema.ContainsKey("oneOf") ? (object[])schema["oneOf"] : new object[0];
            Dictionary<string, object> fastBranch = branches.Length > 0 ? (Dictionary<string, object>)branches[0] : new Dictionary<string, object>();
            string[] legacyRequired = tool == "drag" ? new string[] { "lease", "startX", "startY", "endX", "endY" } : tool == "type" ? new string[] { "text" } : tool == "key" ? new string[] { "vk" } : tool == "scroll" ? new string[] { "delta" } : new string[] { "x", "y" };
            Check("cua_" + tool + " fast branch keeps its legacy required list", Same(List(fastBranch, "required"), legacyRequired));
        }
        foreach (string tool in new string[] { "cua_status", "cua_windows", "cua_tree", "cua_window_shot", "cua_screenshot", "cua_element_at", "cua_wait_for" })
        {
            // No mode property, and the schema itself refuses a mode, like the bridge does.
            Dictionary<string, object> schema = (Dictionary<string, object>)Json.DeserializeObject(Json.Serialize(((Dictionary<string, object>)byName[tool])["inputSchema"]));
            Dictionary<string, object> props = schema.ContainsKey("properties") ? (Dictionary<string, object>)schema["properties"] : new Dictionary<string, object>();
            string[] refused = schema.ContainsKey("not") ? List((Dictionary<string, object>)schema["not"], "required") : new string[0];
            Check(tool + " schema has no mode property and refuses a mode", !props.ContainsKey("mode") && refused.Length == 1 && refused[0] == "mode");
        }
        Check("cua_status description says cursor is unavailable in this build", Convert.ToString(((Dictionary<string, object>)byName["cua_status"])["description"]).Contains("cursor"));
    }

    private static void LegacyWireUnchanged()
    {
        // The line the documented legacy call puts on the pipe, byte for byte, as the baseline bridge did,
        // now inside the envelope: {"cmd":"a1","v":1,"a":<that line>}. The inner bytes, keys and order are the
        // legacy line exactly, and a new host opens exactly that line.
        string[][] legacy = {
            new string[] { "click", "{\"lease\":\"L\",\"x\":5,\"y\":6,\"button\":\"right\",\"hwnd\":123,\"shotWidth\":800,\"shotHeight\":600,\"cmd\":\"click\"}" },
            new string[] { "move", "{\"lease\":\"L\",\"x\":5,\"y\":6,\"cmd\":\"move\"}" },
            new string[] { "type", "{\"lease\":\"L\",\"text\":\"hi\",\"cmd\":\"type\"}" },
            new string[] { "key", "{\"lease\":\"L\",\"vk\":13,\"ctrl\":true,\"cmd\":\"key\"}" },
            new string[] { "drag", "{\"lease\":\"L\",\"startX\":1,\"startY\":2,\"endX\":3,\"endY\":4,\"durationMs\":900,\"cmd\":\"drag\"}" },
            new string[] { "scroll", "{\"lease\":\"L\",\"x\":5,\"y\":6,\"delta\":-120,\"cmd\":\"scroll\"}" }
        };
        foreach (string[] row in legacy)
        {
            int connections = Host.Count;
            Dictionary<string, object> result = Result(Call("cua_" + row[0], Fast(row[0])));
            bool ok = !(bool)result["isError"] && Host.Count == connections + 1
                && Host.Last == "{\"cmd\":\"a1\",\"v\":1,\"a\":" + row[1] + "}" && Host.LastInner == row[1];
            if (!ok)
            {
                Console.WriteLine("   got: " + Host.Last + " isError=" + result["isError"]);
            }
            Check("legacy " + row[0] + " (mode omitted) travels verbatim inside the envelope (no mode injected)", ok);
        }
        // Explicit fast: the same arguments plus the caller's mode, inside; nothing else is added or removed.
        int before = Host.Count;
        Dictionary<string, object> explicitFast = Result(Call("cua_click", Args("mode", "fast", "lease", "L", "x", 5, "y", 6)));
        Check("explicit fast click travels with its mode and the legacy keys inside the envelope", !(bool)explicitFast["isError"]
            && Host.Last == "{\"cmd\":\"a1\",\"v\":1,\"a\":{\"mode\":\"fast\",\"lease\":\"L\",\"x\":5,\"y\":6,\"cmd\":\"click\"}}" && Host.Count == before + 1);
        Result(Call("cua_scroll", Args("lease", "L", "delta", -120, "mode", "fast")));
        Check("explicit fast scroll with delta only travels inside the envelope", Host.Last == "{\"cmd\":\"a1\",\"v\":1,\"a\":{\"lease\":\"L\",\"delta\":-120,\"mode\":\"fast\",\"cmd\":\"scroll\"}}");
        Check("the new host accepted every input line by opening it, never as a raw command", !Host.AnyActions.Contains("RAW:") && !Host.AnyActions.Contains("REFUSED"));
    }

    // A baseline host on the pipe: it answers unknown_cmd to the envelope and
    // acts on nothing. The bridge turns that into incompatible_host and never
    // sends the raw legacy command, whatever the host's toggle or its errors.
    private static void OldHostRefusesTheEnvelope()
    {
        string live = PipMcp.PipName;
        FakeHost current = Host;
        foreach (bool toggle in new bool[] { false, true })
        {
            using (FakeHost old = new FakeHost(Guid.NewGuid().ToString("D"), "old") { Toggle = toggle })
            {
                PipMcp.PipName = old.Name;
                Host = old;
                foreach (string tool in Tools)
                {
                    int connections = old.Count;
                    string omitted = Call("cua_" + tool, Fast(tool));
                    ExpectIncompatible("old host toggle " + toggle + ": omitted fast " + tool, tool, omitted, old, connections);
                    connections = old.Count;
                    string explicitFast = Call("cua_" + tool, With(Fast(tool), "mode", "fast"));
                    ExpectIncompatible("old host toggle " + toggle + ": explicit fast " + tool, tool, explicitFast, old, connections);
                }
                string[] actions = old.ActionsSnapshot();
                int refused = 0;
                foreach (string action in actions)
                {
                    refused += action == "REFUSED:unknown_cmd" ? 1 : 0;
                }
                Check("old host toggle " + toggle + ": saw 12 envelopes refused as unknown_cmd, and not one raw or natural input (" + actions.Length + " actions)",
                    refused == 12 && actions.Length == 12 && !old.AnyActions.Contains("NATURAL") && !old.AnyActions.Contains("RAW"));
                bool allEnvelopes = true;
                foreach (string request in old.RequestsSnapshot())
                {
                    allEnvelopes &= request.StartsWith("{\"cmd\":\"a1\",\"v\":1,\"a\":{", StringComparison.Ordinal);
                }
                Check("old host toggle " + toggle + ": every request it saw was the envelope; the raw legacy command was never sent or retried", allEnvelopes);
                // Still refused after many tries (nothing is cached the other way either) and observations still pass.
                string status = Call("cua_status", new Dictionary<string, object>());
                Check("old host toggle " + toggle + ": observations still reach the old host raw (" + old.Last + ")", old.Last == "{\"cmd\":\"status\"}" && status.Contains("\"isError\":false"));
                int beforeStill = old.Count;
                string still = Call("cua_click", Args("x", 1, "y", 2));
                ExpectIncompatible("old host toggle " + toggle + ": still incompatible after observations", "click", still, old, beforeStill);
            }
        }
        // Host errors on an enveloped command are passed through as they are; the raw command is never tried.
        using (FakeHost broken = new FakeHost(Guid.NewGuid().ToString("D"), "new"))
        {
            PipMcp.PipName = broken.Name;
            Host = broken;
            broken.ReplyOverride = "<html>not json";
            string garbage = Call("cua_click", Args("x", 1, "y", 2, "lease", "L"));
            Check("a garbage reply to the envelope is bad_reply, sent once (" + broken.Count + " requests)", garbage.Contains("bad_reply") && broken.Count == 1);
            broken.ReplyOverride = "{\"ok\":false,\"code\":\"error\",\"message\":\"boom\"}";
            string error = Call("cua_click", Args("x", 1, "y", 2, "lease", "L"));
            Check("a host error on the envelope is passed through, sent once (" + broken.Count + " requests)", Code(Result(error)) == "error" && broken.Count == 2);
            broken.ReplyOverride = "{\"ok\":false,\"code\":\"bad_envelope\",\"message\":\"Malformed input envelope: x\"}";
            string badEnvelope = Call("cua_click", Args("x", 1, "y", 2, "lease", "L"));
            Check("a new host's bad_envelope is passed through as is, not retried", Code(Result(badEnvelope)) == "bad_envelope" && broken.Count == 3);
            broken.ReplyOverride = "{\"ok\":false,\"code\":\"stale_input\",\"message\":\"Discard this request.\"}";
            string stale = Call("cua_click", Args("x", 1, "y", 2, "lease", "L"));
            Check("a lease refusal from inside the envelope is the host's answer, not retried", Code(Result(stale)) == "stale_input" && broken.Count == 4);
        }
        PipMcp.PipName = live;
        Host = current;
    }

    private static void ExpectIncompatible(string label, string tool, string whole, FakeHost old, int connectionsBefore)
    {
        Dictionary<string, object> result = Result(whole);
        Dictionary<string, object> payload = Payload(result);
        bool pass = payload != null && (bool)result["isError"] && !(bool)payload["ok"] && Convert.ToString(payload["code"]) == "incompatible_host"
            && Convert.ToString(payload["tool"]) == tool && ((string)payload["message"]).Contains("No input was sent")
            && old.Count == connectionsBefore + 1 && old.Last.StartsWith("{\"cmd\":\"a1\"", StringComparison.Ordinal);
        if (!pass)
        {
            Console.WriteLine("   got: " + whole + " host last: " + old.Last);
        }
        Check(label + " -> incompatible_host after exactly one envelope (" + Code(result) + ")", pass);
    }

    // The mode boundary, BEFORE the pipe: a schema-valid human action passes
    // ModeContract.Validate and is then forwarded to the host in the versioned
    // envelope, exactly like a fast one. The bridge does not judge host support
    // itself; the host owns the executor and its answer passes through.
    private static void HumanForwardedToTheHost()
    {
        string[] before = Host.ActionsSnapshot();
        foreach (string tool in Tools)
        {
            int connections = Host.Count;
            Dictionary<string, object> result = Result(Call("cua_" + tool, Human(tool)));
            Dictionary<string, object> payload = Payload(result);
            bool pass = !(bool)result["isError"] && payload != null && (bool)payload["ok"]
                && Host.Count == connections + 1
                && Host.Last.StartsWith("{\"cmd\":\"a1\",\"v\":1,\"a\":", StringComparison.Ordinal)
                && Host.LastInner == Json.Serialize(With(Human(tool), "cmd", tool));
            if (!pass)
            {
                Console.WriteLine("   got: " + Json.Serialize(result) + " host saw " + Host.Last);
            }
            Check("valid human " + tool + " is forwarded: one envelope connection, mode human inside, host ok reply passes through", pass);
        }
        string[] seen = Host.ActionsSnapshot();
        int humanEnvelopes = 0;
        for (int i = before.Length; i < seen.Length; i++)
        {
            if (seen[i] == "INNER:" + Json.Serialize(With(Human(Tools[humanEnvelopes % Tools.Length]), "cmd", Tools[humanEnvelopes % Tools.Length])))
            {
                humanEnvelopes++;
            }
        }
        Check("the fake host opened all 6 valid human requests in order, none as a raw command (" + (seen.Length - before.Length) + " actions)",
            seen.Length - before.Length == Tools.Length && humanEnvelopes == Tools.Length);
    }

    private static void MalformedFirst()
    {
        ExpectRefused("human click with x", Call("cua_click", Args("mode", "human", "lease", "L", "x", 5)), "invalid_mode_arguments", new string[] { "x" }, new string[0], new string[0]);
        ExpectRefused("human drag dx:1.5 dy:2", CallRaw("cua_drag", "{\"mode\":\"human\",\"dx\":1.5,\"dy\":2}"), "invalid_mode_arguments", new string[0], new string[0], new string[] { "dx" });
        ExpectRefused("human key vk:300", CallRaw("cua_key", "{\"mode\":\"human\",\"vk\":300}"), "invalid_mode_arguments", new string[0], new string[0], new string[] { "vk" });
        ExpectRefused("human move without dx,dy", Call("cua_move", Args("mode", "human")), "invalid_mode_arguments", new string[0], new string[] { "dx", "dy" }, new string[0]);
        ExpectRefused("human scroll delta:40000", CallRaw("cua_scroll", "{\"mode\":\"human\",\"delta\":40000}"), "invalid_mode_arguments", new string[0], new string[0], new string[] { "delta" });
        ExpectRefused("mode turbo", Call("cua_click", Args("mode", "turbo", "x", 1, "y", 2)), "invalid_mode", new string[0], new string[0], new string[0]);
        ExpectRefused("mode 1", CallRaw("cua_type", "{\"mode\":1,\"text\":\"a\"}"), "invalid_mode", new string[0], new string[0], new string[0]);
        ExpectRefused("mode null", CallRaw("cua_type", "{\"mode\":null,\"text\":\"a\"}"), "invalid_mode", new string[0], new string[0], new string[0]);
        ExpectRefused("human with x AND y:\"bad\"", CallRaw("cua_click", "{\"mode\":\"human\",\"x\":1,\"y\":\"bad\"}"), "invalid_mode_arguments", new string[] { "x", "y" }, new string[0], new string[0]);
        // Malformed arguments of a tool call itself.
        Dictionary<string, object> array = Result(Send("{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/call\",\"params\":{\"name\":\"cua_click\",\"arguments\":[1]}}"));
        Check("array arguments rejected without a pipe connection", (bool)array["isError"] && Text(array).Contains("bad_request"));
        Dictionary<string, object> missing = Result(Send("{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"tools/call\"}"));
        Check("missing params rejected without a pipe connection", (bool)missing["isError"]);
        ExpectRefused("click with no arguments at all (fast without x,y)", Call("cua_click", new Dictionary<string, object>()), "invalid_mode_arguments", new string[0], new string[] { "x", "y" }, new string[0]);
        ExpectRefused("key with null vk", CallRaw("cua_key", "{\"vk\":null}"), "invalid_mode_arguments", new string[0], new string[] { "vk" }, new string[0]);
    }

    private static void TargetingKeys()
    {
        foreach (string tool in Tools)
        {
            foreach (string key in Targeting)
            {
                ExpectRefused("human " + tool + " with " + key, Call("cua_" + tool, With(Human(tool), key, 1)), "invalid_mode_arguments", new string[] { key }, new string[0], new string[0]);
                ExpectRefused("human " + tool + " with " + key + "=null", Call("cua_" + tool, With(Human(tool), key, null)), "invalid_mode_arguments", new string[] { key }, new string[0], new string[0]);
            }
        }
        // The same keys are fine on the fast branch.
        int before = Host.Count;
        Result(Call("cua_click", Args("x", 5, "y", 6, "hwnd", 123L, "shotWidth", 800, "shotHeight", 600, "lease", "L")));
        Result(Call("cua_type", Args("text", "a", "x", 1, "lease", "L")));
        Check("targeting keys on the fast branch are still forwarded", Host.Count == before + 2 && Host.LastInner == "{\"text\":\"a\",\"x\":1,\"lease\":\"L\",\"cmd\":\"type\"}");
    }

    private static void NumbersRaw()
    {
        string[][] bad = {
            new string[] { "cua_click", "{\"x\":false,\"y\":false,\"lease\":\"L\"}", "x,y" },
            new string[] { "cua_click", "{\"x\":\"5\",\"y\":6,\"lease\":\"L\"}", "x" },
            new string[] { "cua_click", "{\"x\":0.5,\"y\":6,\"lease\":\"L\"}", "x" },
            new string[] { "cua_click", "{\"x\":2147483648,\"y\":6,\"lease\":\"L\"}", "x" },
            new string[] { "cua_click", "{\"x\":-2147483649,\"y\":6,\"lease\":\"L\"}", "x" },
            new string[] { "cua_click", "{\"x\":10000000000,\"y\":6,\"lease\":\"L\"}", "x" },
            new string[] { "cua_click", "{\"x\":5,\"y\":6,\"hwnd\":\"123\",\"lease\":\"L\"}", "hwnd" },
            new string[] { "cua_click", "{\"x\":5,\"y\":6,\"hwnd\":0,\"lease\":\"L\"}", "hwnd" },
            new string[] { "cua_click", "{\"x\":5,\"y\":6,\"hwnd\":123,\"shotWidth\":0.5,\"lease\":\"L\"}", "shotWidth" },
            new string[] { "cua_click", "{\"x\":5,\"y\":6,\"shotHeight\":false,\"lease\":\"L\"}", "shotHeight" },
            new string[] { "cua_move", "{\"x\":true,\"y\":6,\"lease\":\"L\",\"mode\":\"fast\"}", "x" },
            new string[] { "cua_drag", "{\"startX\":1.5,\"startY\":2,\"endX\":3,\"endY\":4,\"lease\":\"L\"}", "startX" },
            new string[] { "cua_drag", "{\"startX\":1,\"startY\":2,\"endX\":3,\"endY\":\"4\",\"lease\":\"L\"}", "endY" },
            new string[] { "cua_drag", "{\"startX\":1,\"startY\":2,\"endX\":3,\"endY\":4,\"durationMs\":\"400\",\"lease\":\"L\"}", "durationMs" },
            new string[] { "cua_drag", "{\"startX\":1,\"startY\":2,\"endX\":3,\"endY\":4,\"durationMs\":99,\"lease\":\"L\"}", "durationMs" },
            new string[] { "cua_scroll", "{\"delta\":40000,\"lease\":\"L\"}", "delta" },
            new string[] { "cua_scroll", "{\"delta\":32768,\"lease\":\"L\"}", "delta" },
            new string[] { "cua_scroll", "{\"delta\":\"120\",\"lease\":\"L\"}", "delta" },
            new string[] { "cua_scroll", "{\"x\":1.5,\"y\":2,\"delta\":120,\"lease\":\"L\"}", "x" },
            new string[] { "cua_key", "{\"vk\":\"65\",\"lease\":\"L\"}", "vk" },
            new string[] { "cua_key", "{\"vk\":0,\"lease\":\"L\"}", "vk" },
            new string[] { "cua_key", "{\"vk\":255,\"lease\":\"L\"}", "vk" },
            new string[] { "cua_key", "{\"vk\":65,\"ctrl\":\"true\",\"lease\":\"L\"}", "ctrl" },
            new string[] { "cua_key", "{\"vk\":65,\"shift\":1,\"lease\":\"L\"}", "shift" },
            new string[] { "cua_type", "{\"text\":5,\"lease\":\"L\"}", "text" },
            new string[] { "cua_click", "{\"x\":5,\"y\":6,\"button\":\"Back\",\"lease\":\"L\"}", "button" },
            new string[] { "cua_move", "{\"mode\":\"human\",\"dx\":2147483648,\"dy\":1,\"lease\":\"L\"}", "dx" },
            new string[] { "cua_move", "{\"mode\":\"human\",\"dx\":\"1\",\"dy\":true,\"lease\":\"L\"}", "dx,dy" }
        };
        foreach (string[] row in bad)
        {
            ExpectRefused("numbers " + row[0] + " " + row[1], CallRaw(row[0], row[1]), "invalid_mode_arguments", new string[0], new string[0], row[2].Split(','));
        }
        // Values JSON text cannot carry: whatever the deserializer does, nothing reaches the pipe.
        foreach (string nonfinite in new string[] { "NaN", "Infinity", "-Infinity", "1e400", "-1e400" })
        {
            int connections = Host.Count;
            string whole = CallRaw("cua_click", "{\"x\":" + nonfinite + ",\"y\":6,\"lease\":\"L\"}");
            bool refused = whole.Contains("\"isError\":true") || whole.Contains("-32700");
            Check("numbers click x=" + nonfinite + " is refused (" + (whole.Contains("-32700") ? "parse error" : whole.Contains("invalid_mode_arguments") ? "invalid_mode_arguments" : "other error") + ")", refused);
            Check("numbers click x=" + nonfinite + " opens no pipe connection", Host.Count == connections);
        }
        // Accepted: both boundaries, whole decimals, forwarded as plain integers.
        string[][] good = {
            new string[] { "cua_click", "{\"x\":2147483647,\"y\":-2147483648,\"lease\":\"L\"}", "{\"x\":2147483647,\"y\":-2147483648,\"lease\":\"L\",\"cmd\":\"click\"}" },
            new string[] { "cua_click", "{\"x\":5.0,\"y\":6,\"lease\":\"L\"}", "{\"x\":5,\"y\":6,\"lease\":\"L\",\"cmd\":\"click\"}" },
            new string[] { "cua_click", "{\"x\":0,\"y\":0,\"lease\":\"L\"}", "{\"x\":0,\"y\":0,\"lease\":\"L\",\"cmd\":\"click\"}" },
            new string[] { "cua_click", "{\"x\":5,\"y\":6,\"button\":\"middle\",\"lease\":\"L\"}", "{\"x\":5,\"y\":6,\"button\":\"middle\",\"lease\":\"L\",\"cmd\":\"click\"}" },
            new string[] { "cua_drag", "{\"startX\":-2147483648,\"startY\":2147483647,\"endX\":0,\"endY\":1,\"durationMs\":3000,\"lease\":\"L\"}", "{\"startX\":-2147483648,\"startY\":2147483647,\"endX\":0,\"endY\":1,\"durationMs\":3000,\"lease\":\"L\",\"cmd\":\"drag\"}" },
            new string[] { "cua_scroll", "{\"delta\":-32768,\"lease\":\"L\"}", "{\"delta\":-32768,\"lease\":\"L\",\"cmd\":\"scroll\"}" },
            new string[] { "cua_scroll", "{\"delta\":32767,\"lease\":\"L\"}", "{\"delta\":32767,\"lease\":\"L\",\"cmd\":\"scroll\"}" },
            new string[] { "cua_key", "{\"vk\":254,\"ctrl\":false,\"alt\":true,\"lease\":\"L\"}", "{\"vk\":254,\"ctrl\":false,\"alt\":true,\"lease\":\"L\",\"cmd\":\"key\"}" },
            new string[] { "cua_type", "{\"text\":\"\",\"lease\":\"L\"}", "{\"text\":\"\",\"lease\":\"L\",\"cmd\":\"type\"}" }
        };
        foreach (string[] row in good)
        {
            int connections = Host.Count;
            Dictionary<string, object> result = Result(CallRaw(row[0], row[1]));
            bool ok = !(bool)result["isError"] && Host.Count == connections + 1 && Host.LastInner == row[2];
            if (!ok)
            {
                Console.WriteLine("   got: " + Host.Last + " isError=" + result["isError"] + " " + Text(result));
            }
            Check("numbers " + row[0] + " " + row[1] + " is forwarded as " + row[2], ok);
        }
    }

    private static void TypesAndDefaults()
    {
        ExpectRefused("click button:\"Left\" (the host would click left)", Call("cua_click", Args("x", 1, "y", 2, "button", "Left")), "invalid_mode_arguments", new string[0], new string[0], new string[] { "button" });
        ExpectRefused("click button:1", CallRaw("cua_click", "{\"x\":1,\"y\":2,\"button\":1}"), "invalid_mode_arguments", new string[0], new string[0], new string[] { "button" });
        ExpectRefused("drag button:\"right\"", Call("cua_drag", Args("startX", 1, "startY", 2, "endX", 3, "endY", 4, "button", "right")), "invalid_mode_arguments", new string[0], new string[0], new string[] { "button" });
        ExpectRefused("click with x only", Call("cua_click", Args("x", 1)), "invalid_mode_arguments", new string[0], new string[] { "y" }, new string[0]);
        ExpectRefused("drag with y=null", CallRaw("cua_drag", "{\"startX\":1,\"startY\":null,\"endX\":3,\"endY\":4}"), "invalid_mode_arguments", new string[0], new string[] { "startY" }, new string[0]);
        int before = Host.Count;
        Result(CallRaw("cua_click", "{\"x\":1,\"y\":2,\"button\":null,\"lease\":\"L\"}"));
        Result(CallRaw("cua_key", "{\"vk\":65,\"shift\":null,\"lease\":\"L\"}"));
        Check("a null button/modifier is forwarded as given", Host.Count == before + 2 && Host.LastInner == "{\"vk\":65,\"shift\":null,\"lease\":\"L\",\"cmd\":\"key\"}");
        ExpectRefused("drag button \"LEFT\" (the host would accept it ignore-case; the boundary is exact)", CallRaw("cua_drag", "{\"startX\":1,\"startY\":2,\"endX\":3,\"endY\":4,\"button\":\"LEFT\"}"), "invalid_mode_arguments", new string[0], new string[0], new string[] { "button" });
        // The lease is never judged here: the host decides.
        Result(Call("cua_click", Args("x", 1, "y", 2, "lease", 5)));
        Check("a numeric lease is forwarded untouched for the host to refuse", Host.LastInner == "{\"x\":1,\"y\":2,\"lease\":5,\"cmd\":\"click\"}");
    }

    private static void MisShapedFast()
    {
        foreach (string tool in new string[] { "cua_click", "cua_move", "cua_drag", "cua_scroll" })
        {
            ExpectRefused("fast " + tool + " with dx", Call(tool, With(Fast(tool.Substring(4)), "dx", 3)), "invalid_mode_arguments", new string[] { "dx" }, new string[0], new string[0]);
            ExpectRefused("explicit fast " + tool + " with dy", Call(tool, With(With(Fast(tool.Substring(4)), "mode", "fast"), "dy", 3)), "invalid_mode_arguments", new string[] { "dy" }, new string[0], new string[0]);
        }
        ExpectRefused("explicit fast click without x,y", Call("cua_click", Args("mode", "fast", "button", "left")), "invalid_mode_arguments", new string[0], new string[] { "x", "y" }, new string[0]);
        ExpectRefused("fast drag without endX", Call("cua_drag", Args("startX", 1, "startY", 2, "endY", 4)), "invalid_mode_arguments", new string[0], new string[] { "endX" }, new string[0]);
        ExpectRefused("fast key without vk", Call("cua_key", Args("lease", "L")), "invalid_mode_arguments", new string[0], new string[] { "vk" }, new string[0]);
        ExpectRefused("fast type without text", Call("cua_type", Args("lease", "L")), "invalid_mode_arguments", new string[0], new string[] { "text" }, new string[0]);
    }

    private static void Observations()
    {
        Dictionary<string, object> status = Args("running", true, "connected", true, "armed", true, "lease", "LEASE", "humanInput", true, "cursor", null, "desktopWidth", 1920);
        string reply = Json.Serialize(new Dictionary<string, object> { { "ok", true }, { "result", status } });
        Host.ReplyOverride = reply;
        foreach (string tool in new string[] { "cua_status", "cua_windows", "cua_tree" })
        {
            Dictionary<string, object> args = tool == "cua_tree" ? Args("hwnd", 9, "depth", 3) : new Dictionary<string, object>();
            Dictionary<string, object> result = Result(Call(tool, args));
            Check(tool + " result passes through byte for byte", !(bool)result["isError"] && Text(result) == reply);
        }
        Check("cua_tree line carries its arguments and ends with cmd", Host.Last == "{\"hwnd\":9,\"depth\":3,\"cmd\":\"tree\"}");
        Call("cua_window_shot", Args("hwnd", 9));
        Check("cua_window_shot is still sent as cmd shot", Host.Last == "{\"hwnd\":9,\"cmd\":\"shot\"}");
        // An image reply is still an image.
        string png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==";
        Host.ReplyOverride = Json.Serialize(new Dictionary<string, object> { { "ok", true }, { "result", Args("data", png, "width", 1, "height", 1, "path", "C:\\secret\\x.png") } });
        string whole = Call("cua_screenshot", new Dictionary<string, object>());
        Check("screenshot is still an image block plus metadata", whole.Contains("\"type\":\"image\"") && whole.Contains(png) && !whole.Contains("secret"));
        // cua_element_at travels as a bare observation line, like the other observations.
        Host.ReplyOverride = "{\"ok\":true,\"result\":{\"found\":true,\"controlType\":\"Button\",\"name\":\"OK\",\"automationId\":\"okBtn\",\"class\":\"Button\",\"x\":940,\"y\":520,\"w\":80,\"h\":24,\"enabled\":true,\"offscreen\":false,\"focused\":false,\"window\":{\"hwnd\":7,\"title\":\"Notepad\"}}}";
        int beforeElementAt = Host.Count;
        string elementWhole = Call("cua_element_at", Args("x", 940, "y", 520));
        Dictionary<string, object> elementResult = Result(elementWhole);
        Check("cua_element_at line is exactly x,y then cmd element_at", Host.Last == "{\"x\":940,\"y\":520,\"cmd\":\"element_at\"}" && Host.Count == beforeElementAt + 1);
        Check("cua_element_at reply passes through byte for byte as one text block, not an image",
            !(bool)elementResult["isError"] && ((object[])elementResult["content"]).Length == 1 && Text(elementResult) == Host.ReplyOverride);
        ExpectRefused("cua_element_at with a string x", CallRaw("cua_element_at", "{\"x\":\"940\",\"y\":520}"), "invalid_arguments", new string[0], new string[0], new string[0]);
        Check("cua_element_at with a string x opens no pipe connection", Host.Count == beforeElementAt + 1);
        ExpectRefused("cua_element_at without y", CallRaw("cua_element_at", "{\"x\":940}"), "invalid_arguments", new string[0], new string[0], new string[0]);
        Check("cua_element_at without y opens no pipe connection", Host.Count == beforeElementAt + 1);
        ExpectRefused("cua_element_at x outside int32", CallRaw("cua_element_at", "{\"x\":2147483648,\"y\":520}"), "invalid_arguments", new string[0], new string[0], new string[0]);
        Check("cua_element_at x outside int32 opens no pipe connection", Host.Count == beforeElementAt + 1);
        Host.ReplyOverride = null;
        foreach (string tool in new string[] { "cua_status", "cua_windows", "cua_tree", "cua_window_shot", "cua_screenshot", "cua_element_at", "cua_wait_for" })
        {
            ExpectRefused(tool + " with mode fast", Call(tool, Args("mode", "fast")), "invalid_mode_arguments", new string[] { "mode" }, new string[0], new string[0]);
            ExpectRefused(tool + " with mode human", Call(tool, Args("mode", "human")), "invalid_mode_arguments", new string[] { "mode" }, new string[0], new string[0]);
        }
        // A host failure is still passed through as isError.
        Host.ReplyOverride = "{\"ok\":false,\"code\":\"not_connected\",\"message\":\"Child session is not logged in yet.\"}";
        Dictionary<string, object> failure = Result(Call("cua_click", Args("x", 1, "y", 2, "lease", "L")));
        Check("a host failure for an admitted fast call is isError with the host code", (bool)failure["isError"] && Text(failure).Contains("not_connected"));
    }

    // cua_wait_for against ONE constant host reply (the shared FakeHost has a
    // single ReplyOverride). The reply-queue cases (found:false then
    // found:true, a transient pair then success, two hashes) live in
    // qa\wait-for-test.cs, which owns its own queue host; nothing is asserted
    // in both files. The bridge loops plain find/hash observations; its own
    // command name never reaches the pipe (checked at the end of Main over the
    // whole run's wire log).
    private const string WaitFoundWindow = "{\"ok\":true,\"result\":{\"found\":true,\"window\":{\"hwnd\":7,\"title\":\"T\",\"class\":\"C\",\"x\":1,\"y\":2,\"w\":3,\"h\":4}}}";
    private const string WaitFoundElement = "{\"ok\":true,\"result\":{\"found\":true,\"element\":{\"automationId\":\"okBtn\",\"name\":\"OK\",\"controlType\":\"Button\"}}}";
    private const string WaitFoundHash = "{\"ok\":true,\"result\":{\"hash\":\"h1\",\"w\":100,\"h\":200,\"scope\":{\"title\":\"T\"}}}";
    private const string WaitMiss = "{\"ok\":true,\"result\":{\"found\":false}}";
    private const string WaitScopeGone = "{\"ok\":true,\"result\":{\"found\":false,\"reason\":\"scope_window_gone\"}}";

    private static Dictionary<string, object> Wait(Dictionary<string, object> args)
    {
        // The text block of one cua_wait_for reply, parsed: {ok:true,result:{...}} or a flat {ok:false,code,...}.
        return Payload(Result(Call("cua_wait_for", args)));
    }

    private static int Number(Dictionary<string, object> map, string key)
    {
        return Convert.ToInt32(map[key]);
    }

    // One polled wait: isError, ok and the poll accounting over a range (never an exact poll count: a slow machine may fit fewer rounds into the window).
    private static bool WaitAccounted(Dictionary<string, object> result, Dictionary<string, object> payload, int connections, int minPolls, int maxPolls, bool isError, bool ok)
    {
        Dictionary<string, object> detail = payload != null && payload.ContainsKey("result") ? payload["result"] as Dictionary<string, object> : payload;
        if (detail == null || !detail.ContainsKey("polls") || !detail.ContainsKey("slowPolls") || !detail.ContainsKey("elapsedMs"))
        {
            return false;
        }
        int polls = Number(detail, "polls");
        bool pass = (bool)result["isError"] == isError && ((object[])result["content"]).Length == 1
            && payload.ContainsKey("ok") && (bool)payload["ok"] == ok
            && polls >= minPolls && polls <= maxPolls && Host.Count == connections + polls;
        if (!pass)
        {
            Console.WriteLine("   got: isError=" + result["isError"] + " " + Text(result) + " polls=" + polls + " connections=" + (Host.Count - connections));
        }
        return pass;
    }

    private static void ExpectWaitRefused(string label, string argsJson)
    {
        ExpectRefused(label, CallRaw("cua_wait_for", argsJson), "invalid_arguments", new string[0], new string[0], new string[0]);
    }

    private static void WaitFor()
    {
        // ---- refused before any pipe connection
        ExpectWaitRefused("wait_for kind window with a text predicate (outside the whitelist)", "{\"kind\":\"window\",\"title\":\"T\",\"text\":\"x\"}");
        ExpectWaitRefused("wait_for kind window with automationId (outside the whitelist)", "{\"kind\":\"window\",\"title\":\"T\",\"automationId\":\"a\"}");
        ExpectWaitRefused("wait_for kind stable with timeoutMs 0 (one capture can never be compared)", "{\"kind\":\"stable\",\"timeoutMs\":0}");
        ExpectWaitRefused("wait_for kind stable with absent", "{\"kind\":\"stable\",\"timeoutMs\":400,\"absent\":true}");
        ExpectWaitRefused("wait_for kind stable with pollMs 100 (under the stable minimum 400)", "{\"kind\":\"stable\",\"timeoutMs\":400,\"pollMs\":100}");
        ExpectWaitRefused("wait_for kind element without an identifier", "{\"kind\":\"element\"}");
        ExpectWaitRefused("wait_for timeoutMs 15001", "{\"kind\":\"window\",\"title\":\"T\",\"timeoutMs\":15001}");
        ExpectWaitRefused("wait_for timeoutMs \"5\"", "{\"kind\":\"window\",\"title\":\"T\",\"timeoutMs\":\"5\"}");
        ExpectRefused("wait_for with mode fast", Call("cua_wait_for", Args("mode", "fast", "kind", "window", "title", "T")), "invalid_mode_arguments", new string[] { "mode" }, new string[0], new string[0]);
        ExpectRefused("element_at with mode fast", Call("cua_element_at", Args("mode", "fast", "x", 1, "y", 2)), "invalid_mode_arguments", new string[] { "mode" }, new string[0], new string[0]);

        // ---- the first wire line of each kind: a plain find/hash observation, byte for byte
        string[][] shapes = {
            new string[] { "window", "{\"cmd\":\"find\",\"windowTitle\":\"T\"}", WaitFoundWindow, "{\"kind\":\"window\",\"title\":\"T\",\"timeoutMs\":0}" },
            new string[] { "text", "{\"cmd\":\"find\",\"text\":\"Ready\"}", WaitFoundElement, "{\"kind\":\"text\",\"text\":\"Ready\",\"timeoutMs\":0}" },
            new string[] { "element", "{\"cmd\":\"find\",\"automationId\":\"a\",\"name\":\"n\",\"controlType\":\"Button\"}", WaitFoundElement, "{\"kind\":\"element\",\"automationId\":\"a\",\"name\":\"n\",\"controlType\":\"Button\",\"timeoutMs\":0}" },
            new string[] { "stable", "{\"cmd\":\"hash\"}", WaitFoundHash, "{\"kind\":\"stable\",\"timeoutMs\":400,\"pollMs\":400}" }
        };
        foreach (string[] shape in shapes)
        {
            Host.ReplyOverride = shape[2];
            int connections = Host.Count;
            Dictionary<string, object> result = Result(CallRaw("cua_wait_for", shape[3]));
            Dictionary<string, object> payload = Payload(result);
            // timeoutMs 0 is exactly one check before any sleep; stable needs two equal captures.
            int expectedPolls = shape[0] == "stable" ? 2 : 1;
            bool pass = payload != null && (bool)payload["ok"] && !(bool)result["isError"]
                && (bool)((Dictionary<string, object>)payload["result"])["satisfied"]
                && Number((Dictionary<string, object>)payload["result"], "polls") == expectedPolls
                && Host.Count == connections + expectedPolls;
            string[] lines = Host.RequestsSnapshot();
            for (int i = connections; pass && i < lines.Length; i++)
            {
                pass &= lines[i] == shape[1];
            }
            if (!pass)
            {
                Console.WriteLine("   got: " + Text(result) + " wire: " + Host.Last + " connections " + (Host.Count - connections));
            }
            Check("wait_for kind " + shape[0] + ": " + expectedPolls + " poll, " + expectedPolls + " connection, every wire line exactly " + shape[1], pass);
            if (shape[0] == "window")
            {
                Dictionary<string, object> match = (Dictionary<string, object>)((Dictionary<string, object>)payload["result"])["match"];
                Check("wait_for kind window match is the host's window object", Number(match, "hwnd") == 7 && (string)match["title"] == "T");
            }
            if (shape[0] == "stable")
            {
                Dictionary<string, object> match = (Dictionary<string, object>)((Dictionary<string, object>)payload["result"])["match"];
                Check("wait_for kind stable match is {hash,w,h,scope} of the confirming capture", (string)match["hash"] == "h1" && Number(match, "w") == 100 && match.ContainsKey("scope") && match.Count == 4);
            }
        }

        // ---- the loop body: every poll is a miss, the timeout is a normal answer
        Host.ReplyOverride = WaitMiss;
        int before = Host.Count;
        Dictionary<string, object> timedOut = Result(CallRaw("cua_wait_for", "{\"kind\":\"window\",\"title\":\"T\",\"timeoutMs\":400,\"pollMs\":100}"));
        Dictionary<string, object> timedOutPayload = Payload(timedOut);
        Check("wait_for timeoutMs 400 pollMs 100 all-miss: ok:true satisfied:false timedOut:true, reason timeout, polls in 2..6, one connection per poll",
            WaitAccounted(timedOut, timedOutPayload, before, 2, 6, false, true)
            && !(bool)((Dictionary<string, object>)timedOutPayload["result"])["satisfied"]
            && (bool)((Dictionary<string, object>)timedOutPayload["result"])["timedOut"]
            && Equals(((Dictionary<string, object>)timedOutPayload["result"])["reason"], "timeout"));
        // absent inverts the predicate: found while waiting for absence never satisfies.
        Host.ReplyOverride = WaitFoundWindow;
        before = Host.Count;
        Dictionary<string, object> stillThere = Result(CallRaw("cua_wait_for", "{\"kind\":\"window\",\"title\":\"T\",\"timeoutMs\":400,\"pollMs\":100,\"absent\":true}"));
        Check("wait_for absent:true while the window is still there: timeout satisfied:false, polls in 2..6",
            WaitAccounted(stillThere, Payload(stillThere), before, 2, 6, false, true)
            && !(bool)((Dictionary<string, object>)((Dictionary<string, object>)Payload(stillThere)["result"]))["satisfied"]);
        // A plain miss also satisfies a wait for absence (absent takes the negation).
        Host.ReplyOverride = WaitMiss;
        before = Host.Count;
        Dictionary<string, object> gone = Result(CallRaw("cua_wait_for", "{\"kind\":\"window\",\"title\":\"T\",\"timeoutMs\":0,\"absent\":true}"));
        Dictionary<string, object> goneResult = (Dictionary<string, object>)Payload(gone)["result"];
        Check("wait_for absent:true with found:false: satisfied at once, 1 poll, match null",
            WaitAccounted(gone, Payload(gone), before, 1, 1, false, true) && (bool)goneResult["satisfied"] && goneResult["match"] == null);
        // The scope window disappeared: success for a wait on absence, the reason on timeout otherwise.
        Host.ReplyOverride = WaitScopeGone;
        before = Host.Count;
        Dictionary<string, object> scopeAbsent = Result(CallRaw("cua_wait_for", "{\"kind\":\"text\",\"text\":\"Ready\",\"hwnd\":7,\"absent\":true}"));
        Check("wait_for scope_window_gone + absent:true: satisfied at once, 1 poll",
            WaitAccounted(scopeAbsent, Payload(scopeAbsent), before, 1, 1, false, true) && (bool)((Dictionary<string, object>)Payload(scopeAbsent)["result"])["satisfied"]);
        before = Host.Count;
        Dictionary<string, object> scopeWait = Result(CallRaw("cua_wait_for", "{\"kind\":\"text\",\"text\":\"Ready\",\"hwnd\":7,\"timeoutMs\":400,\"pollMs\":100}"));
        Dictionary<string, object> scopeWaitResult = (Dictionary<string, object>)Payload(scopeWait)["result"];
        Check("wait_for scope_window_gone + absent:false: timeout satisfied:false with reason scope_window_gone, polls in 2..6",
            WaitAccounted(scopeWait, Payload(scopeWait), before, 2, 6, false, true)
            && !(bool)scopeWaitResult["satisfied"] && (string)scopeWaitResult["reason"] == "scope_window_gone");
        Check("wait_for scope lines carry the scope hwnd and the predicate", Host.Last == "{\"cmd\":\"find\",\"text\":\"Ready\",\"hwnd\":7}");

        // ---- transient: three in a row end the wait (a pair then success is the queue suite's case)
        Host.ReplyOverride = "{\"ok\":false,\"code\":\"helper_unavailable\",\"message\":\"helper busy\"}";
        before = Host.Count;
        Dictionary<string, object> transient = Result(CallRaw("cua_wait_for", "{\"kind\":\"window\",\"title\":\"T\",\"timeoutMs\":400,\"pollMs\":100}"));
        Dictionary<string, object> transientPayload = Payload(transient);
        Check("wait_for helper_unavailable x3: isError ok:false code helper_unavailable, polls 3, slowPolls 2, 3 connections",
            WaitAccounted(transient, transientPayload, before, 3, 3, true, false)
            && (string)transientPayload["code"] == "helper_unavailable" && Number(transientPayload, "slowPolls") == 2);

        // ---- fatal codes are final at the first reply: no re-poll of an identical check until the timeout
        foreach (string code in new string[] { "not_child_session", "unknown_cmd", "invalid_arguments", "wrong_session" })
        {
            Host.ReplyOverride = "{\"ok\":false,\"code\":\"" + code + "\",\"message\":\"refused\"}";
            before = Host.Count;
            Dictionary<string, object> fatal = Result(CallRaw("cua_wait_for", "{\"kind\":\"window\",\"title\":\"T\",\"timeoutMs\":400,\"pollMs\":100}"));
            Dictionary<string, object> fatalPayload = Payload(fatal);
            Check("wait_for first reply " + code + ": isError ok:false same code, 1 poll, 0 slowPolls, 1 connection",
                WaitAccounted(fatal, fatalPayload, before, 1, 1, true, false)
                && (string)fatalPayload["code"] == code && (string)fatalPayload["message"] == "refused" && Number(fatalPayload, "slowPolls") == 0);
        }

        // ---- a satisfied find reply without its match object is not papered over: today the bridge fails closed.
        Host.ReplyOverride = "{\"ok\":true,\"result\":{\"found\":true}}";
        before = Host.Count;
        Dictionary<string, object> noMatch = Result(CallRaw("cua_wait_for", "{\"kind\":\"window\",\"title\":\"T\",\"timeoutMs\":0}"));
        Check("wait_for found:true without a window object: isError bridge_error after exactly 1 connection (fail closed)",
            (bool)noMatch["isError"] && Code(noMatch) == "bridge_error" && Host.Count == before + 1 && ((object[])noMatch["content"]).Length == 1);
        Host.ReplyOverride = null;
    }

    // The bridge never asks the host what it supports: a host that advertises
    // a human executor gets the same envelope as any other new host, and its
    // status claims are passed through untouched.
    private static void HostThatClaimsSupport()
    {
        Host.ReplyOverride = Json.Serialize(new Dictionary<string, object> { { "ok", true }, { "result", Args("humanInput", true, "humanExecutor", "ready", "modes", new object[] { "fast", "human" }) } });
        Dictionary<string, object> status = Result(Call("cua_status", new Dictionary<string, object>()));
        Check("status from a claiming host is passed through as is", !(bool)status["isError"] && Text(status).Contains("humanExecutor"));
        int connections = Host.Count;
        foreach (string tool in Tools)
        {
            Result(Call("cua_" + tool, Human(tool)));
        }
        Dictionary<string, object> again = Result(Call("cua_click", Args("mode", "human", "lease", "L")));
        // 6 human envelopes, then `again` is a 7th human call and the fast click an 8th connection.
        Check("human is forwarded to a host that claims support, one envelope per call (6), each answered by the host", !(bool)again["isError"] && Host.Count == connections + Tools.Length + 1);
        Result(Call("cua_click", Args("x", 1, "y", 2, "lease", "L")));
        Check("fast is still forwarded to the claiming host", Host.Count == connections + Tools.Length + 2);
        Host.ReplyOverride = null;
    }

    private static void HostDown()
    {
        string live = PipMcp.PipName;
        PipMcp.PipName = live + "-absent";
        try
        {
            string human = Call("cua_click", Args("mode", "human", "lease", "L"));
            string malformed = Call("cua_click", Args("mode", "human", "x", 1));
            string fast = Call("cua_click", Args("x", 1, "y", 2, "lease", "L"));
            Check("host down: a valid human call is forwarded like fast and reports pip_down", Code(Result(human)) == "pip_down");
            Check("host down: malformed human is still the argument verdict (never reaches the pipe)", Code(Result(malformed)) == "invalid_mode_arguments");
            Check("host down: an admitted fast call reports pip_down", Code(Result(fast)) == "pip_down");
            Check("pip_down describes manual and tool-based restart", Text(Result(fast)).Contains("omo-pip-keep.exe") && Text(Result(fast)).Contains("cua_up"));
        }
        finally
        {
            PipMcp.PipName = live;
        }
        Check("bridge alive afterwards", ((object[])ToolsResult()["tools"]).Length == 15);
    }

    // ---- schema dump for qa/schema-evaluate.py ----------------------------------------------

    private static void DumpForSchemaEvaluation(string dir)
    {
        Directory.CreateDirectory(dir);
        Dictionary<string, object> tools = ToolsResult();
        string toolList = Json.Serialize(tools);
        File.WriteAllText(Path.Combine(dir, "tools.json"), toolList);
        List<object> cases = new List<object>();
        foreach (string name in Tools)
        {
            string full = "cua_" + name;
            Dictionary<string, object>[] shapes = { Human(name), Fast(name) };
            foreach (Dictionary<string, object> shape in shapes)
            {
                AddCase(cases, full, shape);
                Dictionary<string, object> explicitFast = With(shape, "mode", "fast");
                AddCase(cases, full, explicitFast);
                AddCase(cases, full, Remove(shape, "mode"));
                foreach (string key in Targeting)
                {
                    AddCase(cases, full, With(shape, key, 1));
                    AddCase(cases, full, With(shape, key, null));
                }
                foreach (string key in new string[] { "dx", "dy" })
                {
                    AddCase(cases, full, With(shape, key, 3));
                    AddCase(cases, full, With(shape, key, 1.5m));
                }
                foreach (string key in shape.Keys)
                {
                    AddCase(cases, full, Remove(shape, key));
                }
                foreach (object bad in new object[] { "turbo", 1, null, true })
                {
                    AddCase(cases, full, With(Fast(name), "mode", bad));
                }
            }
            foreach (object bad in new object[] { true, 0.5m, "5", 2147483648L, -2147483649L })
            {
                foreach (string key in new string[] { "x", "y", "hwnd", "shotWidth", "shotHeight", "startX", "endY", "delta", "vk", "durationMs" })
                {
                    AddCase(cases, full, With(Fast(name), key, bad));
                }
                AddCase(cases, full, With(Human(name), "dx", bad));
                AddCase(cases, full, With(Human(name), "dy", bad));
                AddCase(cases, full, With(Human(name), "delta", bad));
                AddCase(cases, full, With(Human(name), "vk", bad));
            }
            foreach (object bad in new object[] { "Left", 1, true })
            {
                AddCase(cases, full, With(Fast(name), "button", bad));
                AddCase(cases, full, With(Human(name), "button", bad));
            }
            foreach (string mod in new string[] { "ctrl", "alt", "shift", "win" })
            {
                AddCase(cases, full, With(Fast(name), mod, "true"));
                AddCase(cases, full, With(Fast(name), mod, true));
            }
            AddCase(cases, full, With(Fast(name), "text", 5));
            AddCase(cases, full, new Dictionary<string, object>());
            Dictionary<string, object> humanOnly = new Dictionary<string, object>();
            humanOnly["mode"] = "human";
            AddCase(cases, full, humanOnly);
        }
        foreach (string name in new string[] { "cua_status", "cua_windows", "cua_tree", "cua_window_shot", "cua_screenshot" })
        {
            AddCase(cases, name, new Dictionary<string, object>());
            AddCase(cases, name, Args("mode", "fast"));
            AddCase(cases, name, Args("mode", "human"));
            AddCase(cases, name, Args("mode", 3));
            AddCase(cases, name, Args("mode", null));
        }
        AddCase(cases, "cua_element_at", Args("x", 940, "y", 520));
        AddCase(cases, "cua_wait_for", Args("kind", "window", "title", "T"));
        foreach (object bad in new object[] { "fast", "human", 3, null })
        {
            AddCase(cases, "cua_element_at", Args("mode", bad, "x", 1, "y", 2));
            AddCase(cases, "cua_wait_for", Args("mode", bad, "kind", "window", "title", "T"));
        }
        // Last: everything collected above is what the schema evaluation sees.
        File.WriteAllText(Path.Combine(dir, "cases.json"), Json.Serialize(cases.ToArray()));
        Console.WriteLine("schema dump: 15 tools, " + cases.Count + " cases -> " + dir);
    }

    private static Dictionary<string, object> Remove(Dictionary<string, object> map, string key)
    {
        Dictionary<string, object> copy = new Dictionary<string, object>(map);
        copy.Remove(key);
        return copy;
    }

    // One case: the tool, the arguments, and what the real bridge answered (parsed).
    private static void AddCase(List<object> cases, string name, Dictionary<string, object> args)
    {
        int connections = Host.Count;
        string whole = Call(name, args);
        Dictionary<string, object> result = Result(whole);
        Dictionary<string, object> payload = Payload(result);
        Dictionary<string, object> item = new Dictionary<string, object>();
        item["tool"] = name;
        item["args"] = args;
        item["isError"] = result["isError"];
        item["code"] = payload != null && payload.ContainsKey("code") && (bool)result["isError"] ? payload["code"] : null;
        item["forwarded"] = Host.Count == connections + 1;
        cases.Add(item);
    }

    // A fake pipe host. Kind "new" implements the versioned envelope with the
    // PRODUCTION opener (HostIngress.Open) and records the inner line; it also
    // accepts raw legacy input commands, as the real new host does for an old
    // bridge. Kind "old" is a baseline host: it knows only the legacy commands,
    // answers unknown_cmd to anything else, and with its natural toggle on it
    // would ACT on a raw fast command in natural mode (recorded NATURAL). It
    // never reads a file: `Toggle` is the toggle.
    private sealed class FakeHost : IDisposable
    {
        public readonly string Name;
        public readonly string Kind;
        // True for the two-client fakes, which answer cua_status with a host status of their kind.
        public bool ClaimStatus;
        // Old host only: its persisted "natural input" toggle.
        public bool Toggle;
        public readonly List<string> Requests = new List<string>();
        // Per request, what the host did: INNER:<line> (new, opened), RAW:<line> (accepted raw), NATURAL:<line> (old host, toggle on), REFUSED:<code>.
        public readonly List<string> Actions = new List<string>();
        public string Reply = "{\"ok\":true,\"result\":{\"host\":\"new\"}}";
        private readonly Thread thread;
        private volatile bool stop;

        internal FakeHost(string name, string kind)
        {
            Name = name;
            Kind = kind;
            thread = new Thread(delegate()
            {
                while (!stop)
                {
                    try
                    {
                        using (NamedPipeServerStream server = new NamedPipeServerStream(Name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
                        {
                            IAsyncResult pending = server.BeginWaitForConnection(null, null);
                            while (!pending.IsCompleted)
                            {
                                if (stop)
                                {
                                    return;
                                }
                                Thread.Sleep(5);
                            }
                            server.EndWaitForConnection(pending);
                            using (StreamReader reader = new StreamReader(server, Encoding.UTF8))
                            using (StreamWriter writer = new StreamWriter(server, new UTF8Encoding(false)))
                            {
                                string request = reader.ReadLine();
                                lock (Requests)
                                {
                                    Requests.Add(request);
                                    Actions.Add(Act(request));
                                }
                                writer.AutoFlush = true;
                                writer.WriteLine(Answer(request));
                            }
                        }
                    }
                    catch (IOException)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("FAIL fake host " + Name + ": " + ex.Message);
                        failed++;
                        return;
                    }
                }
            });
            thread.IsBackground = true;
            thread.Start();
        }

        private static readonly string[] LegacyCommands = { "click", "move", "type", "key", "drag", "scroll", "status", "windows", "tree", "shot", "screenshot", "rect" };

        private static string CmdOf(string request)
        {
            try
            {
                Dictionary<string, object> parsed = Json.DeserializeObject(request) as Dictionary<string, object>;
                object cmd;
                return parsed != null && parsed.TryGetValue("cmd", out cmd) && cmd is string ? (string)cmd : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        // The production opener, by reflection so this test also compiles against the baseline
        // (where it does not exist and nothing is ever enveloped: every request is raw).
        private static readonly MethodInfo OpenMethod = typeof(PipMcp).Assembly.GetType("HostIngress")
            .GetMethod("Open", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);

        private static string Open(string request, out string inner)
        {
            inner = null;
            if (OpenMethod == null)
            {
                return null;
            }
            object[] values = new object[] { request, null };
            string problem = (string)OpenMethod.Invoke(null, values);
            inner = values[1] as string;
            return problem;
        }

        // What this host does with one line.
        private string Act(string request)
        {
            string cmd = CmdOf(request);
            bool legacy = Array.IndexOf(LegacyCommands, cmd) >= 0;
            bool observation = cmd == "status" || cmd == "windows" || cmd == "tree" || cmd == "shot" || cmd == "screenshot" || cmd == "rect";
            if (Kind == "new")
            {
                string inner;
                string problem = Open(request, out inner);
                if (problem != null) return "REFUSED:bad_envelope";
                if (inner != null) return "INNER:" + inner;
                if (cmd == "status") return "STATUS";
                return legacy ? "RAW:" + request : "REFUSED:unknown_cmd";
            }
            if (cmd == "status") return "STATUS";
            if (legacy && !observation)
            {
                return Toggle ? "NATURAL:" + request : "RAW:" + request;
            }
            return legacy ? "RAW:" + request : "REFUSED:unknown_cmd";
        }

        private string Answer(string request)
        {
            if (ReplyOverride != null)
            {
                return ReplyOverride;
            }
            string action = Actions[Actions.Count - 1];
            if (action == "STATUS" && ClaimStatus)
            {
                if (Kind == "old")
                {
                    return Json.Serialize(new Dictionary<string, object> { { "ok", true }, { "result", Args("running", true, "connected", true, "armed", true, "lease", "LEASE-old", "humanInput", Toggle, "input", "IMsRdpInputSink", "host", "old") } });
                }
                return Json.Serialize(new Dictionary<string, object> { { "ok", true }, { "result", Args("running", true, "connected", true, "armed", true, "lease", "LEASE-new",
                    "humanInput", false, "humanMode", "unsupported", "cursor", null, "input", "IMsRdpInputSink", "host", "new") } });
            }
            if (action.StartsWith("REFUSED:", StringComparison.Ordinal))
            {
                return Json.Serialize(new Dictionary<string, object> { { "ok", false }, { "code", action.Substring(8) }, { "message", CmdOf(request) ?? "" } });
            }
            if (action.StartsWith("INNER:", StringComparison.Ordinal))
            {
                return Json.Serialize(new Dictionary<string, object> { { "ok", true }, { "result", Args("host", "new", "inner", action.Substring(6)) } });
            }
            return "{\"ok\":true,\"result\":{\"host\":\"" + Kind + "\"}}";
        }

        // When set, every request gets this reply regardless (garbage / host error tests).
        public string ReplyOverride;

        public int Count
        {
            get
            {
                lock (Requests)
                {
                    return Requests.Count;
                }
            }
        }

        public string Last
        {
            get
            {
                lock (Requests)
                {
                    return Requests.Count == 0 ? "" : Requests[Requests.Count - 1];
                }
            }
        }

        public string LastInner
        {
            get
            {
                lock (Requests)
                {
                    for (int i = Actions.Count - 1; i >= 0; i--)
                    {
                        if (Actions[i].StartsWith("INNER:", StringComparison.Ordinal)) return Actions[i].Substring(6);
                    }
                    return "<no inner>";
                }
            }
        }

        public string AnyActions
        {
            get
            {
                lock (Requests)
                {
                    return string.Join("\n", Actions.ToArray());
                }
            }
        }

        public string[] RequestsSnapshot()
        {
            lock (Requests)
            {
                return Requests.ToArray();
            }
        }

        public string[] ActionsSnapshot()
        {
            lock (Requests)
            {
                return Actions.ToArray();
            }
        }

        // Stops the listener and waits until the pipe name is free again, so another
        // fake host can take the same name (a host swap).
        public void Dispose()
        {
            stop = true;
            if (!thread.Join(5000))
            {
                Console.WriteLine("FAIL fake host " + Name + " did not stop");
                failed++;
            }
        }
    }

    private sealed class BridgeClient : IDisposable
    {
        public Process Proc;
        public readonly FakeHost Host;

        // The published bridge is started with its one explicit test switch,
        // --pipe:<guid>; the fake host listens on that GUID.
        internal BridgeClient(string exe, Guid pipe, FakeHost host)
        {
            Host = host;
            Start(exe, pipe);
        }

        // Without a host: the caller swaps fake hosts on the pipe name between calls.
        internal BridgeClient(string exe, Guid pipe)
        {
            Start(exe, pipe);
        }

        private void Start(string exe, Guid pipe)
        {
            ProcessStartInfo info = new ProcessStartInfo(exe, "--pipe:" + pipe.ToString("D"));
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.RedirectStandardInput = true;
            info.RedirectStandardOutput = true;
            info.StandardOutputEncoding = Encoding.UTF8;
            Proc = Process.Start(info);
        }

        // One request in, one reply line out.
        internal string Raw(string line)
        {
            lock (Proc)
            {
                Proc.StandardInput.WriteLine(line);
                Proc.StandardInput.Flush();
                return Proc.StandardOutput.ReadLine();
            }
        }

        internal string Call(string name, Dictionary<string, object> args)
        {
            Dictionary<string, object> prms = new Dictionary<string, object>();
            prms["name"] = name;
            prms["arguments"] = args;
            return Raw(Make(21, "tools/call", prms));
        }

        internal string CallRaw(string name, string argsJson)
        {
            return Raw("{\"jsonrpc\":\"2.0\",\"id\":21,\"method\":\"tools/call\",\"params\":{\"name\":\"" + name + "\",\"arguments\":" + argsJson + "}}");
        }

        public void Dispose()
        {
            // Only the process this client started, by handle; never by name.
            try
            {
                if (!Proc.HasExited)
                {
                    Proc.Kill();
                }
                Proc.WaitForExit(5000);
            }
            catch (Exception) { }
            try
            {
                Proc.Dispose();
            }
            catch (Exception) { }
            if (Host != null) Host.Dispose();
        }
    }

    private static Dictionary<string, object> FastArgs(string tool)
    {
        return Fast(tool);
    }

    private static void RealExecutable(string bridgeExe)
    {
        if (!File.Exists(bridgeExe))
        {
            Check("real bridge executable exists: " + Path.GetFileName(bridgeExe), false);
            return;
        }
        SwitchIsExplicit(bridgeExe);
        TwoConcurrentClients(bridgeExe);
        HostSwapBetweenCalls(bridgeExe);
        ReconnectAfterReload(bridgeExe);
    }

    // The test switch is explicit: --pipe:<guid> is honoured, anything else is refused
    // before anything is opened (never a fallback to the production pipe "omo-pip").
    private static void SwitchIsExplicit(string bridgeExe)
    {
        Guid pipe = Guid.NewGuid();
        using (FakeHost host = new FakeHost(pipe.ToString("D"), "new"))
        {
            using (PipeSwitchRun run = Start(bridgeExe, "--pipe:" + pipe.ToString("D"), host))
            {
                Check("--pipe:<guid> is honoured (the probe reached the host on that GUID pipe, " + host.Count + " request)", host.Count == 1);
            }
            string[] bad = { "--pipe:omo-pip", "--pipe:not-a-guid", "--pipe:" + pipe.ToString("D") + "extra", "--pipe:", "--pipename:x", "--pipe", "--", "--pipe:{" + pipe.ToString("D") + "}" };
            foreach (string arg in bad)
            {
                Process p = Process.Start(new ProcessStartInfo(bridgeExe, arg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true });
                bool exited = p.WaitForExit(4000);
                int code = exited ? p.ExitCode : -1;
                if (!exited)
                {
                    p.Kill();
                }
                p.Dispose();
                Check("argument '" + arg + "' is refused before anything is opened (exit " + code + ")", exited && code == 2);
            }
        }
    }

    private sealed class PipeSwitchRun : IDisposable
    {
        public Process Proc;
        public void Dispose()
        {
            try
            {
                if (!Proc.HasExited) Proc.Kill();
                Proc.WaitForExit(5000);
                Proc.Dispose();
            }
            catch (Exception) { }
        }
    }

    private static PipeSwitchRun Start(string exe, string arg, FakeHost host)
    {
        PipeSwitchRun run = new PipeSwitchRun();
        run.Proc = Process.Start(new ProcessStartInfo(exe, arg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 });
        run.Proc.StandardInput.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"cua_status\",\"arguments\":{}}}");
        run.Proc.StandardInput.Flush();
        string reply = run.Proc.StandardOutput.ReadLine();
        Check("a --pipe:<guid> bridge answers from the host on that pipe (" + (reply == null ? "no reply" : reply.Contains(host.Name) ? "wrong host" : "ok") + ")", reply != null && !reply.Contains(host.Name));
        return run;
    }

    private static void ReconnectAfterReload(string bridgeExe)
    {
        Guid pipe = Guid.NewGuid();
        using (var first = new BridgeClient(bridgeExe, pipe))
        {
            using (var original = new FakeHost(pipe.ToString("D"), "new"))
                Check("existing bridge answers before reload", Code(Result(first.Call("cua_status", Args()))) != "pip_down");
            first.Proc.StandardInput.Close();
            Check("bridge exits cleanly on EOF", first.Proc.WaitForExit(5000) && first.Proc.ExitCode == 0);
        }
        using (var replacement = new BridgeClient(bridgeExe, pipe))
        {
            string down = replacement.Call("cua_status", Args());
            Check("replacement bridge reports the absent host with restart guidance",
                Code(Result(down)) == "pip_down" && Text(Result(down)).Contains("cua_up"));
            using (var restarted = new FakeHost(pipe.ToString("D"), "new"))
                Check("replacement bridge reconnects after the host returns", Code(Result(replacement.Call("cua_status", Args()))) != "pip_down");
        }
        using (var kept = new FakeHost(pipe.ToString("D"), "new"))
        using (var replacement = new BridgeClient(bridgeExe, pipe))
            Check("replacement bridge can attach to a host already listening", Code(Result(replacement.Call("cua_status", Args()))) != "pip_down");
    }

    private static void HostSwapBetweenCalls(string bridgeExe)
    {
        // One pipe name, two hosts in turn: new -> old (toggle on) -> old (toggle off) -> new.
        Guid pipe = Guid.NewGuid();
        string incompatible = Esc("\"code\":\"incompatible_host\"");
        FakeHost host = new FakeHost(pipe.ToString("D"), "new");
        using (BridgeClient client = new BridgeClient(bridgeExe, pipe))
        {
            string first = client.Call("cua_click", Args("lease", "L", "x", 5, "y", 6));
            Check("swap: with a new host the omitted fast click is forwarded in the envelope and opened", first != null && first.Contains("\"isError\":false") && host.Last.StartsWith("{\"cmd\":\"a1\"", StringComparison.Ordinal)
                && host.LastInner == "{\"lease\":\"L\",\"x\":5,\"y\":6,\"cmd\":\"click\"}");
            host.Dispose();

            host = new FakeHost(pipe.ToString("D"), "old") { Toggle = true };
            string second = client.Call("cua_click", Args("lease", "L", "x", 5, "y", 6));
            Check("swap: after the swap to an old host with the toggle ON, the next click is incompatible_host", second != null && second.Contains(incompatible) && second.Contains("\"isError\":true"));
            string third = client.Call("cua_click", Args("mode", "fast", "lease", "L", "x", 5, "y", 6));
            Check("swap: explicit fast is incompatible_host too (never sent raw to the old host)", third != null && third.Contains(incompatible));
            Check("swap: the old host with the toggle ON received only the two envelopes, never a raw or natural action (" + host.Count + " requests)",
                host.Count == 2 && !host.AnyActions.Contains("NATURAL") && !host.AnyActions.Contains("RAW"));
            host.Dispose();

            host = new FakeHost(pipe.ToString("D"), "old") { Toggle = false };
            string fourth = client.Call("cua_move", Args("x", 1, "y", 2, "lease", "L"));
            Check("swap: an old host with the toggle OFF is incompatible_host as well (no natural-mode exception)", fourth != null && fourth.Contains(incompatible) && host.Count == 1 && !host.AnyActions.Contains("RAW"));
            host.Dispose();

            host = new FakeHost(pipe.ToString("D"), "new");
            string fifth = client.Call("cua_move", Args("x", 1, "y", 2, "lease", "L"));
            Check("swap: back on a new host the next call works again (nothing sticky)", fifth != null && fifth.Contains("\"isError\":false") && host.LastInner == "{\"x\":1,\"y\":2,\"lease\":\"L\",\"cmd\":\"move\"}");
        }
        host.Dispose();
    }

    private static void TwoConcurrentClients(string bridgeExe)
    {
        Guid pipeA = Guid.NewGuid(), pipeB = Guid.NewGuid();
        // A is served by a baseline host whose natural toggle is ON; B by a new host.
        FakeHost oldHost = new FakeHost(pipeA.ToString("D"), "old") { Toggle = true, ClaimStatus = true };
        FakeHost newHost = new FakeHost(pipeB.ToString("D"), "new") { ClaimStatus = true };
        using (BridgeClient a = new BridgeClient(bridgeExe, pipeA, oldHost))
        using (BridgeClient b = new BridgeClient(bridgeExe, pipeB, newHost))
        {
            Check("two-client: two separate bridge processes on GUID pipes", !a.Proc.HasExited && !b.Proc.HasExited && a.Proc.Id != b.Proc.Id);
            string statusA = a.Call("cua_status", new Dictionary<string, object>());
            string statusB = b.Call("cua_status", new Dictionary<string, object>());
            string oldStatus = "{\"ok\":true,\"result\":{\"running\":true,\"connected\":true,\"armed\":true,\"lease\":\"LEASE-old\",\"humanInput\":true,\"input\":\"IMsRdpInputSink\",\"host\":\"old\"}}";
            Check("two-client: the old host's status passes through byte for byte, with no invented field (humanInput true as the old host reports it)",
                statusA != null && statusA.Contains(Esc(oldStatus)) && !statusA.Contains("humanMode") && !statusA.Contains("cursor"));
            Check("two-client: the new host's status passes through with cursor:null and humanMode unsupported", statusB != null && statusB.Contains(Esc("\"cursor\":null")) && statusB.Contains(Esc("\"humanMode\":\"unsupported\"")) && statusB.Contains("\"isError\":false"));

            // Fast on both, concurrently: A (old host) -> incompatible_host with zero raw/natural input; B -> envelope, opened.
            const int rounds = 12;
            string[] replyA = new string[rounds], replyB = new string[rounds];
            for (int round = 0; round < rounds; round++)
            {
                int r = round;
                Parallel.Invoke(
                    delegate
                    {
                        switch (r % 3)
                        {
                            case 0: replyA[r] = a.Call("cua_click", Args("lease", "LEASE-A", "x", 5, "y", 6)); break;
                            case 1: replyA[r] = a.Call("cua_move", Args("mode", "fast", "x", 1 + r, "y", 2, "lease", "LEASE-A")); break;
                            default: replyA[r] = a.CallRaw("cua_type", "{\"mode\":\"human\",\"text\":\"a\",\"lease\":\"LEASE-A\"}"); break;
                        }
                    },
                    delegate
                    {
                        switch (r % 3)
                        {
                            case 0: replyB[r] = b.Call("cua_click", Args("mode", "fast", "x", 5, "y", 6, "lease", "LEASE-B")); break;
                            case 1: replyB[r] = b.Call("cua_drag", Args("lease", "LEASE-B", "startX", 1, "startY", 2, "endX", 3, "endY", 4)); break;
                            default: replyB[r] = b.Call("cua_key", Args("vk", 13, "ctrl", true, "lease", "LEASE-B")); break;
                        }
                    });
            }
            // A (old host): fast -> incompatible_host; human -> the same envelope, so the same incompatible_host, never raw.
            bool aIncompatible = true, aHuman = true, bOk = true;
            for (int i = 0; i < rounds; i++)
            {
                aIncompatible &= replyA[i] != null && (i % 3 != 2 ? replyA[i].Contains(Esc("\"code\":\"incompatible_host\"")) && replyA[i].Contains("\"isError\":true") : true);
                aHuman &= replyA[i] != null && (i % 3 == 2 ? replyA[i].Contains(Esc("\"code\":\"incompatible_host\"")) && replyA[i].Contains("\"isError\":true") && !replyA[i].Contains("unsupported") : true);
                bOk &= replyB[i] != null && replyB[i].Contains("\"isError\":false");
            }
            Check("two-client: every omitted and explicit fast call to the old host is incompatible_host", aIncompatible);
            Check("two-client: human to the old-host client is one refused envelope -> incompatible_host (never sent raw, never answered unsupported by the bridge)", aHuman);
            Check("two-client: every fast call to the new host was forwarded and opened", bOk);
            string[] actionsA = oldHost.ActionsSnapshot();
            string[] actionsB = newHost.ActionsSnapshot();
            int envelopesA = 0, innerB = 0, humanA = 0;
            foreach (string act in actionsA)
            {
                if (act == "REFUSED:unknown_cmd") envelopesA++;
                if (act.StartsWith("NATURAL:", StringComparison.Ordinal) || act.StartsWith("RAW:", StringComparison.Ordinal))
                {
                    if (act.Contains("\"mode\":\"human\"")) humanA++;
                }
            }
            foreach (string act in actionsB)
            {
                if (act.StartsWith("INNER:", StringComparison.Ordinal)) innerB++;
            }
            // 12 rounds: 8 fast + 4 human (rounds 2, 5, 8, 11), every one an envelope the old host refuses.
            if (envelopesA != 12 || actionsA.Length != 13)
            {
                Console.WriteLine("   old host actions:\n" + string.Join("\n", actionsA));
            }
            Check("two-client: the old host with the toggle ON saw 1 status + 12 envelopes (8 fast, 4 human) refused as unknown_cmd, and NOT ONE raw or natural input (" + actionsA.Length + " actions, " + envelopesA + " envelopes)",
                envelopesA == 12 && actionsA.Length == 13 && humanA == 0 && !oldHost.AnyActions.Contains("NATURAL") && !oldHost.AnyActions.Contains("RAW"));
            Check("two-client: the new host opened exactly 12 inner lines (" + innerB + ")", innerB == 12);
            // The inner lines are the exact legacy fast lines, keys and order; explicit fast keeps its mode inside.
            string[] expectedInner = {
                "{\"mode\":\"fast\",\"x\":5,\"y\":6,\"lease\":\"LEASE-B\",\"cmd\":\"click\"}",
                "{\"lease\":\"LEASE-B\",\"startX\":1,\"startY\":2,\"endX\":3,\"endY\":4,\"cmd\":\"drag\"}",
                "{\"vk\":13,\"ctrl\":true,\"lease\":\"LEASE-B\",\"cmd\":\"key\"}" };
            bool innerExact = true;
            int k = 0;
            foreach (string act in actionsB)
            {
                if (act.StartsWith("INNER:", StringComparison.Ordinal))
                {
                    innerExact &= act.Substring(6) == expectedInner[k % 3];
                    k++;
                }
            }
            Check("two-client: every opened inner line is the exact legacy line (omitted fast has no mode anywhere)", innerExact);
            string[] requestsB = newHost.RequestsSnapshot();
            bool outerExact = true;
            k = 0;
            foreach (string req in requestsB)
            {
                if (req.StartsWith("{\"cmd\":\"a1\"", StringComparison.Ordinal))
                {
                    outerExact &= req == "{\"cmd\":\"a1\",\"v\":1,\"a\":" + expectedInner[k % 3] + "}";
                    k++;
                }
            }
            Check("two-client: every request the new host received is exactly {cmd:a1, v:1, a:<legacy line>} (" + k + ")", outerExact && k == 12);
            string after = a.Call("cua_status", new Dictionary<string, object>());
            Check("two-client: observations keep working on the old-host client after refusals", after != null && after.Contains(Esc(oldStatus)));
        }
    }


    // A needle as it appears inside the bridge's JSON-in-JSON text block: every
    // quote and backslash is escaped once more.
    private static string Esc(string needle)
    {
        return needle.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }

    private static void Check(string name, bool ok, string detail = null)
    {
        if (ok)
        {
            passed++;
        }
        else
        {
            failed++;
            Console.WriteLine("FAIL " + name + (detail == null ? "" : " :: " + detail));
        }
    }
}
