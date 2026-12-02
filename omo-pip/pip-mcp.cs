using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

// stdio JSON-RPC bridge between an MCP client and the omo-pip host pipe.
// Screenshot replies that carry `result.data` (bare base64 PNG) are returned
// as MCP image content plus a small metadata text block. This bridge never
// opens `result.path` or any other file path it is handed.
// The per-action mode boundary (mode-contract.cs) runs before anything reaches
// the pipe: tools/list publishes its schemas, and tools/call answers a
// malformed input call with its verdict and a valid human call with
// "unsupported" without opening the pipe.
internal static class PipMcp
{
    // Serialized reply ceiling. Larger image replies degrade to a text error.
    internal const int MaxReplyChars = 24 * 1024 * 1024;
    // Base64 payload ceiling; leaves room for the JSON-RPC envelope and metadata.
    internal const int MaxImageChars = 20 * 1024 * 1024;
    private const string PngMime = "image/png";
    private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

    internal static string PipName = "omo-pip";

    private static readonly JavaScriptSerializer Json = CreateJson();

    private static JavaScriptSerializer CreateJson()
    {
        JavaScriptSerializer serializer = new JavaScriptSerializer();
        serializer.MaxJsonLength = MaxReplyChars + 1024 * 1024;
        return serializer;
    }

    internal static bool StopHostOnEof;

    internal static int Main()
    {
        // One explicit test switch, --pipe:<guid>: an isolated pipe name for the
        // bridge built by the offline suites. Any other switch is refused before
        // anything is opened, so a mistyped one can never reach a real host.
        // Without a switch the bridge talks to "omo-pip" as always.
        string[] args = Environment.GetCommandLineArgs();
        bool testPipe = false;
        for (int i = 1; i < args.Length; i++)
        {
            if (!args[i].StartsWith("-", StringComparison.Ordinal))
            {
                continue;
            }
            Guid pipe;
            // Exactly the D form (8-4-4-4-12 hex digits, case-insensitive): Guid.TryParse alone
            // would also take braces, parentheses and bare hex.
            if (args[i].StartsWith("--pipe:", StringComparison.Ordinal) && Guid.TryParse(args[i].Substring(7), out pipe)
                && string.Equals(pipe.ToString("D"), args[i].Substring(7), StringComparison.OrdinalIgnoreCase))
            {
                PipName = pipe.ToString("D");
                testPipe = true;
                continue;
            }
            Console.Error.WriteLine("unsupported argument; the only switch is --pipe:<guid>");
            return 2;
        }
        // A production bridge exists to serve one harness over stdio. When that
        // stdin hits end-of-input the harness is gone, and the pip window would
        // otherwise outlive its only driver; the offline suites keep the old
        // behavior via --pipe, where a host may outlive one bridge process.
        StopHostOnEof = !testPipe;
        return Run(
            new StreamReader(Console.OpenStandardInput(), Encoding.UTF8),
            new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true });
    }

    // Reads one JSON-RPC request per line until end of input.
    internal static int Run(TextReader reader, TextWriter writer)
    {
        string line;
        while ((line = reader.ReadLine()) != null)
        {
            if (line.Length == 0)
            {
                continue;
            }
            Respond(writer, line);
        }
        if (StopHostOnEof)
        {
            StopHostOnHarnessExit();
        }
        return 0;
    }

    // stdin hit end-of-input: the harness that spawned this bridge is gone.
    // Take the pip window down with it — the child session stays logged on,
    // so the next cua_up reattaches to it instead of logging in again. Best
    // effort and silent: there is no client left to answer to.
    private static void StopHostOnHarnessExit()
    {
        try
        {
            Process host = RunningHost(HostExe());
            if (host == null)
            {
                return;
            }
            try
            {
                Pipe("{\"cmd\":\"shutdown\"}");
            }
            catch (Exception)
            {
                // A host that is already gone needs no shutdown request.
            }
            host.WaitForExit(10000);
        }
        catch (Exception)
        {
        }
    }

    // One request line in, exactly one reply line out. Nothing here may throw.
    private static void Respond(TextWriter writer, string line)
    {
        object raw;
        try
        {
            raw = Json.DeserializeObject(line);
        }
        catch
        {
            writer.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":null,\"error\":{\"code\":-32700,\"message\":\"parse_error\"}}");
            return;
        }
        Dictionary<string, object> msg = raw as Dictionary<string, object>;
        if (msg == null || !msg.ContainsKey("id"))
        {
            return;
        }
        object id;
        msg.TryGetValue("id", out id);
        string method = Convert.ToString(msg["method"]);
        object result;
        if (method == "initialize")
        {
            result = Init();
        }
        else if (method == "tools/list")
        {
            result = Tools();
        }
        else if (method == "tools/call")
        {
            result = SafeCall(msg);
        }
        else
        {
            writer.WriteLine("{\"jsonrpc\":\"2.0\",\"id\":" + Json.Serialize(id) + ",\"error\":{\"code\":-32601,\"message\":\"method_not_found\"}}");
            return;
        }
        string reply = Reply(id, result);
        if (reply.Length > MaxReplyChars)
        {
            reply = Reply(id, TextResult("pipe_error: reply exceeded " + MaxReplyChars + " chars; no image returned", true));
        }
        writer.WriteLine(reply);
    }

    private static string Reply(object id, object result)
    {
        Dictionary<string, object> root = new Dictionary<string, object>();
        root["jsonrpc"] = "2.0";
        root["id"] = id;
        root["result"] = result;
        return Json.Serialize(root);
    }

    private static Dictionary<string, object> Init()
    {
        Dictionary<string, object> info = new Dictionary<string, object>();
        info["name"] = "omo-pip";
        info["version"] = "0.1.0";
        Dictionary<string, object> caps = new Dictionary<string, object>();
        caps["tools"] = new Dictionary<string, object>();
        Dictionary<string, object> result = new Dictionary<string, object>();
        result["protocolVersion"] = "2024-11-05";
        result["capabilities"] = caps;
        result["serverInfo"] = info;
        return result;
    }

    // Observation tools take no mode. The schema says so (`not required mode`) so a
    // client-side check agrees with the bridge, which refuses a mode on them.
    private const string NoMode = ",\"not\":{\"required\":[\"mode\"]}";

    private static Dictionary<string, object> Tools()
    {
        // Input tools: the per-action mode contract (mode-contract.cs) builds the
        // schema and the description, so what tools/list publishes cannot drift
        // from what Call enforces.
        string click = ModeContract.InputSchema("click");
        string move = ModeContract.InputSchema("move");
        string type = ModeContract.InputSchema("type");
        string key = ModeContract.InputSchema("key");
        string drag = ModeContract.InputSchema("drag");
        string scroll = ModeContract.InputSchema("scroll");
        string mode = ModeContract.ModeNote;
        string lease = " REQUIRED: send the `lease` from the most recent cua_status result. Missing, stale or unknown leases are rejected; call cua_status again and re-plan, never resend the old command.";
        string windows = "{\"type\":\"object\"" + NoMode + "}";
        string tree = "{\"type\":\"object\",\"properties\":{\"hwnd\":{\"type\":\"integer\"},\"title\":{\"type\":\"string\"},\"depth\":{\"type\":\"integer\"}}" + NoMode + "}";
        string shot = "{\"type\":\"object\",\"properties\":{\"hwnd\":{\"type\":\"integer\"},\"title\":{\"type\":\"string\"}}" + NoMode + "}";
        string screenshot = "{\"type\":\"object\"" + NoMode + "}";
        string elementAt = "{\"type\":\"object\",\"properties\":{\"x\":{\"type\":\"integer\",\"minimum\":-2147483648,\"maximum\":2147483647},\"y\":{\"type\":\"integer\",\"minimum\":-2147483648,\"maximum\":2147483647}},\"required\":[\"x\",\"y\"]" + NoMode + "}";
        string waitFor = "{\"type\":\"object\",\"properties\":{\"kind\":{\"type\":\"string\",\"enum\":[\"window\",\"text\",\"element\",\"stable\"]},\"title\":{\"type\":\"string\"},\"text\":{\"type\":\"string\"},\"automationId\":{\"type\":\"string\"},\"name\":{\"type\":\"string\"},\"controlType\":{\"type\":\"string\"},\"hwnd\":{\"type\":\"integer\",\"minimum\":1,\"maximum\":9223372036854775807},\"timeoutMs\":{\"type\":\"integer\",\"minimum\":0,\"maximum\":15000},\"pollMs\":{\"type\":\"integer\",\"minimum\":100,\"maximum\":5000},\"absent\":{\"type\":\"boolean\"}},\"required\":[\"kind\"]" + NoMode + "}";
        object[] tools = new object[] {
            Tool("cua_status", "Report connection, armed state, current input lease and host capabilities. humanMode identifies executor support; cursor is the current guarded observation or null. When connected is false, reason=connecting means the connection or sign-in state is still being established. reason=wait_auth_login means a person must finish Windows sign-in in the pip window.", windows),
            Tool("cua_windows", "List visible top-level windows inside the child session. Prefer this before a full screenshot.", windows),
            Tool("cua_tree", "Read the UI Automation tree for a window in the child session. This is the DOM-like path. Pass hwnd from cua_windows, or title. depth defaults to 3. If a Chromium tree is sparse, try cua_element_at or cua_wait_for with text or element.", tree),
            Tool("cua_window_shot", "Capture one program window inside the child session at native window pixels (windowW x windowH, no scaling), returned as an image/png content block plus a compact metadata text block: width, height, hwnd, windowX, windowY, windowW, windowH. Pass hwnd or title. Coordinates are relative to the captured visible frame. Use the returned width/height as shotWidth/shotHeight when clicking.", shot),
            Tool("cua_screenshot", "Capture the child session desktop at native desktop pixels (desktopWidth x desktopHeight), not the scaled pip view, returned as an image/png content block plus a compact metadata text block: width, height, desktopWidth, desktopHeight. Coordinates are native desktop pixels. Use only when cua_tree and cua_window_shot cannot see the target.", screenshot),
            Tool("cua_element_at", "Report the UI Automation control at one point of the child session desktop. x,y are native desktop pixels in the same coordinate space as cua_screenshot (virtual-screen origin); no image is returned. Returns found, controlType, name, automationId, class, bounding rect, enabled/offscreen/focused, and the top-level window (hwnd,title) under the point — found:false still names that window. Prefer cua_tree for structure and cua_wait_for for appearance; use this when you must know what is at a specific pixel before cua_click. After a wait_for, use cua_tree or cua_window_shot to inspect the result.", elementAt),
            Tool("cua_wait_for", "Wait until a window, a UI text/control, or a stable screen appears — one call and one text reply instead of polling cua_screenshot. kind=window waits for a top-level window title substring; Windows Start is a shell overlay, so use cua_screenshot to verify it; kind=text waits for a UI Automation name substring (substring containment, not equality — pass the exact text cua_tree shows; matching ignores letter case; pass hwnd/title to scope it: an unscoped search walks the desktop tree bounded at 160 nodes like cua_tree and can miss an element beyond that bound); kind=element waits for at least one of automationId/name/controlType (controlType must be one of the standard UIA types — pass what cua_tree shows, e.g. ControlType.Window; anything else ends the wait immediately with an error); kind=stable waits for two consecutive identical captures (scope with hwnd/title when a blinking caret never settles). timeoutMs 0..15000 (default 5000; 0 = check once; kind=stable needs a timeoutMs above 0), pollMs 100..5000 (default 250; kind=stable defaults to 500 and needs at least 400). Returns satisfied:true/false with elapsedMs and polls; a timeout is a normal answer (ok:true, with reason when a scoped window disappeared), not an error. absent:true inverts window/text/element: the wait is satisfied when the target is gone, and a scope window that disappears satisfies it immediately. When satisfied, inspect the result with cua_tree or cua_window_shot. Tool calls are serialized: this call blocks the omo-pip channel until it returns. Against an older host or helper without these commands, the wait ends immediately with that unknown_cmd error; an unknown controlType likewise ends it immediately with invalid_arguments.", waitFor),
            Tool("cua_click", "Click inside the child session. x,y are native child-desktop pixels with or without hwnd. hwnd verifies the hit belongs to that window. To use image-relative x,y with hwnd, explicitly supply at least one positive shot dimension (shotWidth/shotHeight) from cua_window_shot. Does not move the physical cursor. button is left, right or middle." + lease + mode, click),
            Tool("cua_move", "Move the pointer inside the pip session only. x,y are native desktop pixels from cua_screenshot." + lease + mode, move),
            Tool("cua_type", "Type Unicode text into the pip session. Does not use the physical keyboard. Pure ASCII goes out as key events; non-ASCII text travels via the child session's clipboard (set by the helper, then pasted) because some targets mangle injected unicode characters." + lease + mode, type),
            Tool("cua_key", "Send a virtual key into the pip session. vk is a Windows virtual-key code (1..254); ctrl, alt, shift and win are booleans." + lease + mode, key),
            Tool("cua_drag", "Hold the left mouse button, drag in a straight line, then release inside the child desktop. Both points are native desktop pixels, not window-local pixels. For a native window shot add windowX/windowY to both points. Cutting AI control stops the drag at the current point." + lease + mode, drag),
            Tool("cua_scroll", "Scroll inside the pip session. x,y are native desktop pixels; delta is a wheel amount, typically 120 or -120." + lease + mode, scroll),
            Tool("cua_up", "Start the pip window (the child desktop). Until it is running, no other omo-pip tool can work: start it once, then use cua_status. Idempotent: reports running:true and started:false when it is already up. If status.connected is false, use status.reason to distinguish connecting from wait_auth_login.", windows),
            Tool("cua_down", "Stop the pip window. Idempotent: reports stopped:false when it is already down. The bridge stays connected to the MCP client, so cua_up brings it back.", windows)
        };
        Dictionary<string, object> result = new Dictionary<string, object>();
        result["tools"] = tools;
        return result;
    }

    private static Dictionary<string, object> Tool(string name, string description, string schemaJson)
    {
        Dictionary<string, object> tool = new Dictionary<string, object>();
        tool["name"] = name;
        tool["description"] = description;
        tool["inputSchema"] = Json.DeserializeObject(schemaJson);
        return tool;
    }

    private static Dictionary<string, object> SafeCall(Dictionary<string, object> msg)
    {
        try
        {
            return Call(msg);
        }
        catch (Exception ex)
        {
            return TextResult(Fail("bridge_error", ex.GetBaseException().Message), true);
        }
    }

    private static Dictionary<string, object> Call(Dictionary<string, object> msg)
    {
        Dictionary<string, object> prms = msg["params"] as Dictionary<string, object>;
        object nameValue = null;
        if (prms != null)
        {
            prms.TryGetValue("name", out nameValue);
        }
        string name = nameValue == null ? "" : Convert.ToString(nameValue);
        Dictionary<string, object> args = new Dictionary<string, object>();
        object given;
        if (prms != null && prms.TryGetValue("arguments", out given))
        {
            args = given as Dictionary<string, object>;
            if (args == null)
            {
                return TextResult(Fail("bad_request", "arguments must be an object"), true);
            }
        }
        string cmdName = name.StartsWith("cua_") ? name.Substring(4) : name;
        if (cmdName == "window_shot")
        {
            cmdName = "shot";
        }
        // The mode boundary, BEFORE the pipe: a malformed call is answered with its
        // verdict, a valid human call with "unsupported" (no Human executor in
        // this build), and neither one opens the pipe, whatever the host supports.
        ModeVerdict verdict = ModeContract.Validate(cmdName, args);
        if (!verdict.Ok)
        {
            return TextResult(verdict.ToJson(), true);
        }
        ModeContract.NormaliseNumbers(args);
        // The two bridge-side observation tools own their argument checks: the
        // mode contract only judges the six input tools, so element_at and
        // wait_for are validated here - before any pipe connection - with the
        // same strictness: nothing is coerced, nothing is silently ignored.
        WaitRequest wait;
        string invalidArguments = ValidateObservation(cmdName, args, out wait);
        if (invalidArguments != null)
        {
            return TextResult(invalidArguments, true);
        }
        // cua_up / cua_down are lifecycle, not input: handled by the bridge
        // before the pipe, because cua_up exists exactly when there is no host
        // to talk to.
        if (cmdName == "up" || cmdName == "down")
        {
            return Lifecycle(cmdName);
        }
        // cua_wait_for never travels the pipe as itself: the loop below polls
        // plain find/hash observations and answers exactly one text reply.
        if (cmdName == "wait_for")
        {
            return WaitFor(wait);
        }
        args["cmd"] = cmdName;
        // Input commands travel in the versioned envelope (HostIngress): a host
        // without it answers unknown_cmd without acting, and this bridge then
        // answers incompatible_host. It never sends the raw legacy command, so
        // no fast action can reach a host that would apply its own input-mode
        // toggle to it. Observations stay raw: every host understands them and
        // their replies are passed through untouched.
        bool versioned = ModeContract.IsInputTool(cmdName);
        string line = versioned ? HostIngress.Wrap(args) : Json.Serialize(args);
        string reply;
        try
        {
            reply = Pipe(line);
        }
        catch (Exception ex)
        {
            reply = PipeDown(ex);
        }
        Dictionary<string, object> parsed = Parse(reply);
        bool ok = parsed != null && IsTrue(parsed, "ok");
        if (!ok && versioned && parsed != null && parsed.ContainsKey("code") && Convert.ToString(parsed["code"]) == "unknown_cmd")
        {
            reply = HostIngress.IncompatibleHost(cmdName);
        }
        if (!ok)
        {
            return TextResult(parsed == null ? Fail("bad_reply", reply) : reply, true);
        }
        if (cmdName == "shot" || cmdName == "screenshot")
        {
            return ImageResult(name, cmdName, parsed);
        }
        return TextResult(reply, false);
    }

    // `result.data` is the bare base64 PNG written by the host/helper. Every other
    // key of `result` except `path` is echoed as compact metadata. Any problem with
    // the payload yields an error text block instead of a broken image.
    internal static Dictionary<string, object> ImageResult(string tool, string cmdName, Dictionary<string, object> parsed)
    {
        Dictionary<string, object> meta = new Dictionary<string, object>();
        meta["tool"] = tool;
        Dictionary<string, object> result = parsed["result"] as Dictionary<string, object>;
        if (result != null)
        {
            foreach (KeyValuePair<string, object> pair in result)
            {
                if (pair.Key == "data" || pair.Key == "path")
                {
                    continue;
                }
                meta[pair.Key] = pair.Value;
            }
        }
        string data = result != null && result.ContainsKey("data") && result["data"] != null ? Convert.ToString(result["data"]) : null;
        string code = ImageProblem(result, ref data);
        if (code != null)
        {
            meta["error"] = code;
            meta["message"] = "No image returned: " + code + ". Treat this as a failed capture, not as an empty picture.";
            return TextResult(Json.Serialize(meta), true);
        }
        Dictionary<string, object> image = new Dictionary<string, object>();
        image["type"] = "image";
        image["mimeType"] = PngMime;
        image["data"] = data;
        Dictionary<string, object> text = new Dictionary<string, object>();
        text["type"] = "text";
        text["text"] = Json.Serialize(meta);
        Dictionary<string, object> content = new Dictionary<string, object>();
        content["content"] = new object[] { image, text };
        content["isError"] = false;
        return content;
    }

    // Returns null when the payload is usable, otherwise a short reason code.
    private static string ImageProblem(Dictionary<string, object> result, ref string data)
    {
        if (result == null)
        {
            return "image_missing";
        }
        if (result.ContainsKey("mimeType") && result["mimeType"] != null && Convert.ToString(result["mimeType"]) != PngMime)
        {
            return "image_unsupported_mime";
        }
        if (data == null)
        {
            return "image_missing";
        }
        if (data.IndexOfAny(new char[] { ' ', '\t', '\r', '\n' }) >= 0)
        {
            data = data.Replace("\r", "").Replace("\n", "").Replace("\t", "");
        }
        if (data.Length == 0)
        {
            return "image_empty";
        }
        if (data.Length > MaxImageChars)
        {
            return "image_oversize";
        }
        if (data.Length % 4 != 0)
        {
            return "image_invalid";
        }
        try
        {
            byte[] bytes = Convert.FromBase64String(data);
            if (bytes.Length <= PngSignature.Length)
            {
                return "image_invalid";
            }
            for (int i = 0; i < PngSignature.Length; i++)
            {
                if (bytes[i] != PngSignature[i])
                {
                    return "image_invalid";
                }
            }
        }
        catch
        {
            return "image_invalid";
        }
        return null;
    }

    private static Dictionary<string, object> TextResult(string text, bool isError)
    {
        Dictionary<string, object> item = new Dictionary<string, object>();
        item["type"] = "text";
        item["text"] = text;
        Dictionary<string, object> result = new Dictionary<string, object>();
        result["content"] = new object[] { item };
        result["isError"] = isError;
        return result;
    }

    private static string Fail(string code, string message)
    {
        Dictionary<string, object> root = new Dictionary<string, object>();
        root["ok"] = false;
        root["code"] = code;
        root["message"] = message == null ? "" : message;
        return Json.Serialize(root);
    }

    private static string Ok(Dictionary<string, object> result)
    {
        Dictionary<string, object> root = new Dictionary<string, object>();
        root["ok"] = true;
        root["result"] = result;
        return Json.Serialize(root);
    }

    private static Dictionary<string, object> Parse(string reply)
    {
        try
        {
            return Json.DeserializeObject(reply) as Dictionary<string, object>;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsTrue(Dictionary<string, object> map, string key)
    {
        object value;
        if (!map.TryGetValue(key, out value) || value == null)
        {
            return false;
        }
        if (value is bool)
        {
            return (bool)value;
        }
        try
        {
            return Convert.ToString(value) == "true";
        }
        catch
        {
            return false;
        }
    }

    private static string PipeDown(Exception error)
    {
        string state = "The host pipe did not answer.";
        if (PipName == "omo-pip")
        {
            try
            {
                using (Process host = RunningHost(HostExe()))
                {
                    if (host == null) state = "The host is not running.";
                }
            }
            catch (Exception)
            {
                // Keep the pipe error if the process inventory is unavailable.
            }
        }
        return Fail("pip_down", state + " Start omo-pip-keep.exe or call cua_up, then read cua_status for the current lease. " +
            error.GetBaseException().Message);
    }

    private static string Pipe(string line)
    {
        using (NamedPipeClientStream client = new NamedPipeClientStream(".", PipName, PipeDirection.InOut))
        {
            client.Connect(1500);
            // The writer is deliberately not disposed before the reply is read back:
            // its closing flush against a pipe the host has already closed raises
            // ERROR_NO_DATA and would turn a good reply into a spurious pip_down.
            StreamWriter writer = new StreamWriter(client, new UTF8Encoding(false));
            writer.AutoFlush = true;
            writer.WriteLine(line);
            string reply = new StreamReader(client, Encoding.UTF8).ReadLine();
            return reply == null ? Fail("empty", "no reply") : reply;
        }
    }

    // ---- pip window lifecycle (cua_up / cua_down) ---------------------------------
    //
    // The host lives next to this bridge. cua_up starts it and waits until it
    // answers a status request; cua_down asks it to close and waits for the
    // process to exit. Neither force-kills: a host that does not stop is
    // reported as host_stop_timeout instead of being terminated behind the
    // caller's back.

    private static string HostExe()
    {
        return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "omo-pip-keep.exe");
    }

    private static Process RunningHost(string exe)
    {
        Process[] all = Process.GetProcessesByName("omo-pip-keep");
        foreach (Process p in all)
        {
            try
            {
                if (string.Equals(p.MainModule.FileName, exe, StringComparison.OrdinalIgnoreCase))
                {
                    return p;
                }
            }
            catch (Exception)
            {
                // An unreadable image path is not proof that this is our host.
            }
        }
        foreach (Process p in all)
        {
            p.Dispose();
        }
        return null;
    }

    private static Dictionary<string, object> Lifecycle(string which)
    {
        string exe = HostExe();
        Process running = RunningHost(exe);
        if (which == "up")
        {
            if (running == null && !File.Exists(exe))
            {
                return TextResult(Fail("host_missing", "No omo-pip-keep.exe next to the bridge at " + exe), true);
            }
            bool started = false;
            if (running == null)
            {
                ProcessStartInfo info = new ProcessStartInfo(exe);
                info.UseShellExecute = false;
                info.WorkingDirectory = Path.GetDirectoryName(exe);
                running = Process.Start(info);
                started = true;
            }
            // Ready = the host answers a normal status request (it answers even
            // before the child session is connected).
            string status = null;
            for (int i = 0; i < 80; i++)
            {
                try
                {
                    string reply = Pipe("{\"cmd\":\"status\"}");
                    Dictionary<string, object> parsed = Parse(reply);
                    if (parsed != null && IsTrue(parsed, "ok"))
                    {
                        status = reply;
                        break;
                    }
                }
                catch (Exception)
                {
                    // Not listening yet.
                }
                if (running.HasExited)
                {
                    return TextResult(Fail("host_exited", "The pip window exited during start-up (another instance or a start-up error)."), true);
                }
                Thread.Sleep(250);
            }
            if (status == null)
            {
                return TextResult(Fail("host_start_timeout", "The pip window started but did not answer within 20 s."), true);
            }
            Dictionary<string, object> result = new Dictionary<string, object>();
            result["running"] = true;
            result["started"] = started;
            try { result["pid"] = running.Id; } catch (Exception) { }
            result["status"] = Parse(status)["result"];
            return TextResult(Ok(result), false);
        }
        // down
        if (running == null)
        {
            Dictionary<string, object> result = new Dictionary<string, object>();
            result["running"] = false;
            result["stopped"] = false;
            result["alreadyDown"] = true;
            return TextResult(Ok(result), false);
        }
        int pid = 0;
        try { pid = running.Id; } catch (Exception) { }
        try
        {
            Pipe("{\"cmd\":\"shutdown\"}");
        }
        catch (Exception)
        {
            // A host that is already gone needs no shutdown request.
        }
        if (!running.WaitForExit(10000))
        {
            return TextResult(Fail("host_stop_timeout", "The pip window did not exit within 10 s; it was not killed."), true);
        }
        Dictionary<string, object> stopped = new Dictionary<string, object>();
        stopped["running"] = false;
        stopped["stopped"] = true;
        stopped["pid"] = pid;
        return TextResult(Ok(stopped), false);
    }

    // ---- bridge-side observation: cua_element_at / cua_wait_for --------------------
    //
    // Both tools are judged here, before anything reaches the pipe: a malformed
    // call is answered with invalid_arguments and connects zero times, exactly
    // like the mode contract's refusals. element_at then travels as a bare
    // observation line like every other observation. wait_for never travels at
    // all (its own command name is never put on the wire): the loop below sends
    // plain find/hash observations and answers the caller with exactly one
    // small text block, so one call replaces a poll of screenshots.

    // One validated cua_wait_for call: the kind predicate, its per-kind fields
    // and an optional hwnd/title scope.
    private sealed class WaitRequest
    {
        public string Kind;
        public string Title;        // kind=window: the waited-for title; other kinds: optional scope
        public string Text;         // kind=text: the waited-for UI Automation name substring
        public string AutomationId; // kind=element: any of these three, at least one
        public string Name;
        public string ControlType;
        public long Hwnd;           // optional scope; meaningful only when HasHwnd
        public bool HasHwnd;
        public int TimeoutMs;
        public int PollMs;
        public bool Absent;
    }

    // Codes that end a wait immediately: the child session or the helper is
    // truly gone or refuses, so no further poll can succeed. The check command
    // is the same on every poll, so a permanent refusal is final at poll 1:
    // unknown_cmd (a host that predates find/hash), invalid_arguments (a
    // controlType the helper does not know) and wrong_session (pid/session
    // mismatch) would otherwise re-poll until the timeout and read as "the
    // window never appeared". Transient codes are tolerated twice in a row (a
    // slow unscoped search must not look like a helper failure) and are
    // counted as slowPolls; anything else is tolerated up to the timeout.
    private static readonly string[] FatalWaitCodes = { "not_child_session", "no_child", "no_helper", "not_connected", "invalid_point", "uia_error", "bad_request", "unknown_cmd", "invalid_arguments", "wrong_session" };
    private static readonly string[] TransientWaitCodes = { "helper_unavailable", "pip_down" };

    // Allowed arguments per kind; anything outside the whitelist is refused,
    // never silently ignored (a mistyped predicate must fail fast, not burn
    // the whole timeout).
    private static readonly Dictionary<string, string[]> WaitForFields = new Dictionary<string, string[]> {
        { "window", new string[] { "title", "timeoutMs", "pollMs", "absent" } },
        { "text", new string[] { "text", "hwnd", "title", "timeoutMs", "pollMs", "absent" } },
        { "element", new string[] { "automationId", "name", "controlType", "hwnd", "title", "timeoutMs", "pollMs", "absent" } },
        { "stable", new string[] { "hwnd", "title", "timeoutMs", "pollMs" } }
    };

    // Null when cmdName is not one of the two observation tools or its
    // arguments are valid; otherwise the invalid_arguments reply. For a valid
    // wait_for, `wait` carries the parsed arguments.
    private static string ValidateObservation(string cmdName, Dictionary<string, object> args, out WaitRequest wait)
    {
        wait = null;
        if (cmdName == "element_at")
        {
            return ElementAtProblem(args);
        }
        if (cmdName == "wait_for")
        {
            return WaitForProblem(args, out wait);
        }
        return null;
    }

    // cua_element_at(x,y): both coordinates are required native desktop pixels
    // as finite whole JSON numbers inside int32. Missing, non-integral and
    // out-of-range values are refused before any pipe connection.
    private static string ElementAtProblem(Dictionary<string, object> args)
    {
        List<string> missing = new List<string>();
        List<string> invalid = new List<string>();
        IntArgument(args, "x", int.MinValue, int.MaxValue, missing, invalid);
        IntArgument(args, "y", int.MinValue, int.MaxValue, missing, invalid);
        if (missing.Count == 0 && invalid.Count == 0)
        {
            return null;
        }
        string message = "cua_element_at(x,y): requires x and y as native desktop pixels in " + ModeContract.RangeInt32;
        if (missing.Count > 0)
        {
            message += "; missing: " + JoinKeys(missing);
        }
        if (invalid.Count > 0)
        {
            message += "; not finite whole JSON numbers inside the range: " + JoinKeys(invalid);
        }
        return Fail("invalid_arguments", message + "; nothing is coerced");
    }

    // cua_wait_for: kind decides which fields exist. Refused here, with zero
    // pipe connections: an unknown kind, any field outside the kind's
    // whitelist, a missing predicate, malformed numbers (timeoutMs 0..15000,
    // pollMs 100..5000, hwnd 1..long.MaxValue), non-empty strings, and the
    // stable-only rules (no absent, timeoutMs above 0, pollMs of at least 400).
    private static string WaitForProblem(Dictionary<string, object> args, out WaitRequest plan)
    {
        plan = new WaitRequest();
        object kindValue;
        args.TryGetValue("kind", out kindValue);
        string kind = kindValue as string;
        if (kind == null || !WaitForFields.ContainsKey(kind))
        {
            return Fail("invalid_arguments", "cua_wait_for requires kind as one of window, text, element, stable; got " + ModeContract.Describe(kindValue));
        }
        string[] allowed = WaitForFields[kind];
        List<string> outside = new List<string>();
        foreach (KeyValuePair<string, object> pair in args)
        {
            if (pair.Key != "kind" && Array.IndexOf(allowed, pair.Key) < 0)
            {
                outside.Add(pair.Key);
            }
        }
        if (outside.Count > 0)
        {
            return Fail("invalid_arguments", "cua_wait_for kind \"" + kind + "\" allows only " + JoinKeys(new List<string>(allowed)) + " (plus kind); not allowed: " + JoinKeys(outside));
        }
        List<string> missing = new List<string>();
        List<string> invalid = new List<string>();
        plan.Kind = kind;
        plan.Title = OptionalText(args, "title", invalid);
        plan.Text = OptionalText(args, "text", invalid);
        plan.AutomationId = OptionalText(args, "automationId", invalid);
        plan.Name = OptionalText(args, "name", invalid);
        plan.ControlType = OptionalText(args, "controlType", invalid);
        long hwnd = OptionalInt(args, "hwnd", 1, long.MaxValue, 0, invalid);
        plan.HasHwnd = hwnd > 0;
        plan.Hwnd = hwnd;
        plan.TimeoutMs = (int)OptionalInt(args, "timeoutMs", 0, 15000, 5000, invalid);
        plan.PollMs = (int)OptionalInt(args, "pollMs", 100, 5000, kind == "stable" ? 500 : 250, invalid);
        object absent;
        if (args.TryGetValue("absent", out absent) && absent != null)
        {
            if (absent is bool)
            {
                plan.Absent = (bool)absent;
            }
            else
            {
                invalid.Add("absent");
            }
        }
        if (kind == "window" && plan.Title == null)
        {
            missing.Add("title");
        }
        if (kind == "text" && plan.Text == null)
        {
            missing.Add("text");
        }
        if (kind == "element" && plan.AutomationId == null && plan.Name == null && plan.ControlType == null)
        {
            missing.Add("one of automationId, name, controlType");
        }
        if (missing.Count > 0 || invalid.Count > 0)
        {
            return WaitForRefused(kind, missing, invalid);
        }
        if (kind == "stable" && plan.TimeoutMs == 0)
        {
            return Fail("invalid_arguments", "cua_wait_for kind \"stable\" needs a timeoutMs above 0: a single capture can never be compared against a second one");
        }
        if (kind == "stable" && plan.PollMs < 400)
        {
            return Fail("invalid_arguments", "cua_wait_for kind \"stable\" needs pollMs of at least 400 (got " + plan.PollMs + "): adjacent captures need real render time");
        }
        return null;
    }

    private static string WaitForRefused(string kind, List<string> missing, List<string> invalid)
    {
        string message = "cua_wait_for kind \"" + kind + "\"";
        if (missing.Count > 0)
        {
            message += "; requires " + JoinKeys(missing);
        }
        if (invalid.Count > 0)
        {
            message += "; not a non-empty string, boolean or finite whole JSON number inside its schema range (nothing is coerced): " + JoinKeys(invalid);
        }
        return Fail("invalid_arguments", message);
    }

    // The cua_wait_for polling loop. Every poll sends one plain observation
    // line and judges it; the wait command itself never reaches the host.
    // The first check happens before any sleep, so timeoutMs 0 is exactly one
    // check. A fatal code ends the wait as an error reply; a timeout is a
    // normal ok:true answer (satisfied:false, timedOut:true), not an error.
    private static Dictionary<string, object> WaitFor(WaitRequest plan)
    {
        Stopwatch clock = Stopwatch.StartNew();
        string checkCommand = CheckCommand(plan);
        int polls = 0;
        int slowPolls = 0;
        int consecutiveSlow = 0;
        string previousHash = null;
        bool haveHash = false;
        string reason = null;
        while (true)
        {
            polls++;
            string reply;
            try
            {
                reply = Pipe(checkCommand);
            }
            catch (Exception ex)
            {
                reply = PipeDown(ex);
            }
            Dictionary<string, object> parsed = Parse(reply);
            bool ok = parsed != null && IsTrue(parsed, "ok");
            if (!ok)
            {
                string code = parsed != null && parsed.ContainsKey("code") ? Convert.ToString(parsed["code"]) : "";
                bool transient = Array.IndexOf(TransientWaitCodes, code) >= 0;
                if (Array.IndexOf(FatalWaitCodes, code) >= 0 || (transient && ++consecutiveSlow > 2))
                {
                    return TextResult(WaitFailed(code, MessageOf(parsed), clock.ElapsedMilliseconds, polls, slowPolls), true);
                }
                if (transient)
                {
                    slowPolls++;
                }
            }
            else
            {
                consecutiveSlow = 0;
                Dictionary<string, object> result = parsed["result"] as Dictionary<string, object>;
                bool found = result != null && IsTrue(result, "found");
                string miss = result != null && result.ContainsKey("reason") ? Convert.ToString(result["reason"]) : null;
                reason = null;
                if (result != null && !found && miss == "scope_window_gone")
                {
                    // The observed scope window disappeared. Waiting for its
                    // absence is success; otherwise keep polling (it may only
                    // be restarting) and say why nothing was seen on timeout.
                    if (plan.Absent)
                    {
                        return TextResult(Ok(Satisfied(plan.Kind, clock.ElapsedMilliseconds, polls, slowPolls, null)), false);
                    }
                    reason = miss;
                    haveHash = false;
                }
                else if (plan.Kind == "stable")
                {
                    string hash = result != null && result.ContainsKey("hash") && result["hash"] != null ? Convert.ToString(result["hash"]) : null;
                    if (hash != null)
                    {
                        if (haveHash && hash == previousHash)
                        {
                            return TextResult(Ok(Satisfied(plan.Kind, clock.ElapsedMilliseconds, polls, slowPolls, StableMatch(result))), false);
                        }
                        // The first sample only sets the baseline: satisfaction
                        // is two consecutive equal hashes, never one.
                        previousHash = hash;
                        haveHash = true;
                    }
                }
                else if (found != plan.Absent)
                {
                    // window/text/element: found satisfies; found:false
                    // satisfies a wait for absence (absent inverts).
                    return TextResult(Ok(Satisfied(plan.Kind, clock.ElapsedMilliseconds, polls, slowPolls, plan.Absent ? null : MatchOf(plan.Kind, result))), false);
                }
            }
            long elapsed = clock.ElapsedMilliseconds;
            if (elapsed >= plan.TimeoutMs)
            {
                return TextResult(Ok(TimedOut(plan.Kind, elapsed, polls, slowPolls, reason)), false);
            }
            int sleep = (int)Math.Min(plan.TimeoutMs - elapsed, plan.PollMs);
            if (sleep > 0)
            {
                Thread.Sleep(sleep);
            }
        }
    }

    // The observation line for one poll. kind=window searches a title;
    // kind=text searches a UI Automation name substring; kind=element matches
    // automationId, name and/or controlType; kind=stable hashes the screen. A
    // given hwnd/title narrows the searched tree or the captured screen.
    private static string CheckCommand(WaitRequest plan)
    {
        Dictionary<string, object> cmd = new Dictionary<string, object>();
        cmd["cmd"] = plan.Kind == "stable" ? "hash" : "find";
        if (plan.Kind == "window")
        {
            cmd["windowTitle"] = plan.Title;
        }
        if (plan.Text != null)
        {
            cmd["text"] = plan.Text;
        }
        if (plan.AutomationId != null)
        {
            cmd["automationId"] = plan.AutomationId;
        }
        if (plan.Name != null)
        {
            cmd["name"] = plan.Name;
        }
        if (plan.ControlType != null)
        {
            cmd["controlType"] = plan.ControlType;
        }
        if (plan.HasHwnd)
        {
            cmd["hwnd"] = plan.Hwnd >= int.MinValue && plan.Hwnd <= int.MaxValue ? (object)(int)plan.Hwnd : plan.Hwnd;
        }
        if (plan.Kind != "window" && plan.Title != null)
        {
            cmd["title"] = plan.Title;
        }
        return Json.Serialize(cmd);
    }

    // match payload: window -> the find reply's window object, text/element ->
    // the element object as-is, stable -> {hash,w,h,scope} of the capture that
    // confirmed the stable screen.
    private static object MatchOf(string kind, Dictionary<string, object> result)
    {
        Dictionary<string, object> nested = result != null ? result[kind == "window" ? "window" : "element"] as Dictionary<string, object> : null;
        return nested != null ? (object)nested : result;
    }

    private static object StableMatch(Dictionary<string, object> result)
    {
        Dictionary<string, object> match = new Dictionary<string, object>();
        foreach (string key in new string[] { "hash", "w", "h", "scope" })
        {
            object value;
            if (result.TryGetValue(key, out value) && value != null)
            {
                match[key] = value;
            }
        }
        return match;
    }

    private static Dictionary<string, object> Satisfied(string kind, long elapsedMs, int polls, int slowPolls, object match)
    {
        Dictionary<string, object> result = new Dictionary<string, object>();
        result["satisfied"] = true;
        result["kind"] = kind;
        result["elapsedMs"] = elapsedMs;
        result["polls"] = polls;
        result["slowPolls"] = slowPolls;
        result["match"] = match;
        return result;
    }

    private static Dictionary<string, object> TimedOut(string kind, long elapsedMs, int polls, int slowPolls, string reason)
    {
        Dictionary<string, object> result = new Dictionary<string, object>();
        result["satisfied"] = false;
        result["timedOut"] = true;
        result["kind"] = kind;
        result["elapsedMs"] = elapsedMs;
        result["polls"] = polls;
        result["slowPolls"] = slowPolls;
        result["reason"] = reason ?? "timeout";
        return result;
    }

    // {"ok":false,"code":...,"message":...,"elapsedMs":...,"polls":...,"slowPolls":...}
    private static string WaitFailed(string code, string message, long elapsedMs, int polls, int slowPolls)
    {
        Dictionary<string, object> root = new Dictionary<string, object>();
        root["ok"] = false;
        root["code"] = code;
        root["message"] = message == null ? "" : message;
        root["elapsedMs"] = elapsedMs;
        root["polls"] = polls;
        root["slowPolls"] = slowPolls;
        return Json.Serialize(root);
    }

    private static string MessageOf(Dictionary<string, object> parsed)
    {
        object message;
        return parsed != null && parsed.TryGetValue("message", out message) && message != null ? Convert.ToString(message) : "";
    }

    // Reads one required whole-number key inside [min,max]. An absent or null
    // key is recorded in `missing`; a present key that is not a whole number
    // inside the range (bool, string, NaN, fractional, out of range) is
    // recorded in `invalid`. Nothing is coerced (ModeContract.TryNumber).
    private static void IntArgument(Dictionary<string, object> args, string key, long min, long max, List<string> missing, List<string> invalid)
    {
        object value;
        if (!args.TryGetValue(key, out value) || value == null)
        {
            missing.Add(key);
            return;
        }
        long number;
        if (!ModeContract.TryNumber(value, min, max, out number))
        {
            invalid.Add(key);
        }
    }

    // Reads one optional whole-number key inside [min,max]; absence is fine
    // (the fallback is returned), a present but malformed value is recorded
    // in `invalid`. Nothing is coerced.
    private static long OptionalInt(Dictionary<string, object> args, string key, long min, long max, long fallback, List<string> invalid)
    {
        object value;
        if (!args.TryGetValue(key, out value) || value == null)
        {
            return fallback;
        }
        long number;
        if (!ModeContract.TryNumber(value, min, max, out number))
        {
            invalid.Add(key);
            return fallback;
        }
        return number;
    }

    // Reads one optional non-empty string key; absence is fine (null is
    // returned), a present but empty or non-string value is recorded in
    // `invalid`.
    private static string OptionalText(Dictionary<string, object> args, string key, List<string> invalid)
    {
        object value;
        if (!args.TryGetValue(key, out value) || value == null)
        {
            return null;
        }
        string text = value as string;
        if (text == null || text.Length == 0)
        {
            invalid.Add(key);
            return null;
        }
        return text;
    }

    private static string JoinKeys(List<string> keys)
    {
        StringBuilder names = new StringBuilder();
        for (int i = 0; i < keys.Count; i++)
        {
            if (i > 0)
            {
                names.Append(", ");
            }
            names.Append(keys[i]);
        }
        return names.ToString();
    }
}
