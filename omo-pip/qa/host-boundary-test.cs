using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Web.Script.Serialization;
using System.Windows.Forms;

// Run: host-boundary-test.exe. Exit code 0 = all checks pass.
//
// Standalone A boundary of the PRODUCTION host ingress. This exe is compiled
// from the full host source set. PipForm.HandleCommand(string) is the one
// method the pipe worker (PipIpc.Listen) hands every line to. There is no
// separate UI-thread half any more: the method itself has two paths
// (pip-host.cs HandleCommand):
//   - the worker path (seamUi set or InvokeRequired): HostModeDecision.Decide,
//     then HostRouter.Run, which admits the action through BeginInput (the
//     lease gate) before any route runs. Drag, type and every human action
//     exist only on this path.
//   - the UI-thread path (a constructed, never shown form): the routes the
//     worker defers, status and observations. A drag, a type or a human action
//     that arrives here is answered unknown_cmd.
// Both are exercised here on constructed, never shown forms: no window handle
// exists, no pipe listener starts (it begins in OnLoad, which only a Show
// raises), no helper is started, no input is sent, no sentinel file is read
// or written. The input gate is real (InputGate), so a refusal produced
// "before any input" is told apart from the gate's own answers (disarmed /
// not_connected). The worker path is taken through the documented test seam
// (seamUi, see pip-human-host.cs): the UI turns run on the calling thread.
//
// Every form here is armed and NOT connected (unless a check sets otherwise),
// so an admitted input action is always stopped by the gate before anything
// is shown, read or sent.
//
// No check here turns an exception into a pass: an exception in a section is
// a failure of that section.
//
// Compile (temp dir, cwd omo-pip, backslash paths):
//   csc /nologo /warnaserror+ /nowarn:0649 /codepage:65001 /main:HostBoundaryTest /r:System.Windows.Forms.dll /r:System.Drawing.dll
//       /r:System.Web.Extensions.dll /r:System.Core.dll /out:host-boundary-test.exe
//       pip-host.cs pip-ipc.cs input-gate.cs pip-drag.cs pip-pointer.cs pip-natural.cs natural-input.cs
//       human-dispatch.cs pip-human-host.cs human-guard.cs human-keyboard.cs paced-typing.cs grapheme-data.cs session-identity.cs
//       mode-contract.cs qa\host-boundary-test.cs
internal static class HostBoundaryTest
{
    private static int failed;
    private static int passed;
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

    private static readonly string[] Tools = { "click", "move", "type", "key", "drag", "scroll" };
    private static readonly string[] Targeting = { "startX", "startY", "endX", "endY", "x", "y", "hwnd", "shotWidth", "shotHeight" };
    // The envelope command of this build, stated by the test.
    private const string EnvelopeCommand = "a1";
    private const string CutMessage = "AI input is cut.";
    private const string NoTransportMessage = "Child transport is not ready.";
    private const string NoSessionMessage = "Child session is not connected."; // the Observe route's own refusal

    private static Dictionary<string, object> Args(params object[] pairs)
    {
        Dictionary<string, object> map = new Dictionary<string, object>();
        for (int i = 0; i < pairs.Length; i += 2)
        {
            map[(string)pairs[i]] = pairs[i + 1];
        }
        return map;
    }

    private static string Line(string command, Dictionary<string, object> args)
    {
        Dictionary<string, object> request = args == null ? new Dictionary<string, object>() : new Dictionary<string, object>(args);
        request["cmd"] = command;
        return Json.Serialize(request);
    }

    private static Dictionary<string, object> Parse(string reply)
    {
        return (Dictionary<string, object>)Json.DeserializeObject(reply);
    }

    private static string Code(string reply)
    {
        Dictionary<string, object> json = Parse(reply);
        object code;
        return json == null ? "<not json>" : json.TryGetValue("code", out code) ? Convert.ToString(code) : "<no code>";
    }

    // The gate's own refusal, byte for byte as the host writes it. not_connected
    // carries the sign-in reason, like every other not_connected reply.
    private static string GateReply(string code)
    {
        if (code == StopCodes.NotConnected)
        {
            return PipJson.FailReason(code, StopCodes.Message(code), "connecting");
        }
        return PipJson.Fail(code, StopCodes.Message(code));
    }

    // The documented legacy fast line of `tool`, exactly as the baseline bridge sent it.
    private static string Fast(string tool)
    {
        switch (tool)
        {
            case "click": return Line(tool, Args("lease", "L", "x", 5, "y", 6, "button", "right", "hwnd", 123L, "shotWidth", 800, "shotHeight", 600));
            case "move": return Line(tool, Args("lease", "L", "x", 5, "y", 6));
            case "type": return Line(tool, Args("lease", "L", "text", "hi"));
            case "key": return Line(tool, Args("lease", "L", "vk", 13, "ctrl", true));
            case "drag": return Line(tool, Args("lease", "L", "startX", 1, "startY", 2, "endX", 3, "endY", 4, "durationMs", 900));
            default: return Line(tool, Args("lease", "L", "x", 5, "y", 6, "delta", -120));
        }
    }

    // The same line with mode fast, where the caller put it.
    private static string ExplicitFast(string tool)
    {
        Dictionary<string, object> args = Args("mode", "fast");
        foreach (KeyValuePair<string, object> pair in Parse(Fast(tool)))
        {
            args[pair.Key] = pair.Value;
        }
        return Json.Serialize(args);
    }

    // The versioned envelope, stated by the test: the legacy line untouched inside.
    private static string Envelope(string innerLine)
    {
        return "{\"cmd\":\"" + EnvelopeCommand + "\",\"v\":1,\"a\":" + innerLine + "}";
    }

    // A schema-valid human request for `tool` (no targeting key, the relative
    // fields only where the contract has them).
    private static string Human(string tool)
    {
        switch (tool)
        {
            case "move": return Line(tool, Args("mode", "human", "lease", "L", "dx", 10, "dy", -3));
            case "type": return Line(tool, Args("mode", "human", "lease", "L", "text", "hi"));
            case "key": return Line(tool, Args("mode", "human", "lease", "L", "vk", 13));
            case "drag": return Line(tool, Args("mode", "human", "lease", "L", "dx", 4, "dy", 5));
            default: return Line(tool, Args("mode", "human", "lease", "L"));
        }
    }

    // The human route HostRouter.Select names for `tool`.
    private static HostRoute HumanRoute(string tool)
    {
        switch (tool)
        {
            case "move": return HostRoute.HumanMove;
            case "type": return HostRoute.HumanType;
            case "key": return HostRoute.HumanKey;
            case "drag": return HostRoute.HumanDrag;
            case "click": return HostRoute.HumanClick;
            default: return HostRoute.HumanScroll;
        }
    }

    // The fast route HostRouter.Select names for `tool`.
    private static HostRoute FastRoute(string tool)
    {
        switch (tool)
        {
            case "move": return HostRoute.FastMove;
            case "type": return HostRoute.FastType;
            case "key": return HostRoute.FastKey;
            case "drag": return HostRoute.FastDrag;
            case "click": return HostRoute.FastClick;
            default: return HostRoute.FastScroll;
        }
    }

    // Routes only the pipe worker runs. The UI thread answers unknown_cmd.
    private static bool WorkerOnly(HostRoute route)
    {
        return route == HostRoute.FastDrag || route == HostRoute.HumanDrag || route == HostRoute.FastType || route == HostRoute.HumanType
            || route == HostRoute.HumanKey || route == HostRoute.HumanMove || route == HostRoute.HumanClick || route == HostRoute.HumanScroll;
    }

    private static HostModeDecision Decide(string line)
    {
        Dictionary<string, object> request = PipJson.Parse(line);
        return HostModeDecision.Decide(PipJson.String(request, "cmd", ""), request);
    }

    private static string Unknown(string command)
    {
        return PipJson.Fail("unknown_cmd", command);
    }

    [STAThread]
    private static int Main()
    {
        Section("production seam", ProductionSeam);
        Section("ingress", IngressIsIdenticalForEveryCommand);
        Section("before any input", IngressRunsBeforeTheGateAndAnyInput);
        Section("envelope", EnvelopeDispatchesTheExactInnerLine);
        Section("unknown command on the baseline seam", UnknownCommandIsRefusedWithoutInput);
        Section("pacing", FastIsNeverPaced);
        Section("status", StatusIsHonest);
        Section("child sign-in rule", ChildSignInRule);
        Section("observations", ObservationsPass);
        Section("pointer marker math", PointerMarkerTables);
        Section("round 2 and 3 input", RoundTwoInput);
        Console.WriteLine(passed + " passed, " + failed + " failed");
        return failed == 0 ? 0 : 1;
    }

    // One section failing with an exception must not hide the others, and is a failure.
    private static void Section(string name, Action body)
    {
        try
        {
            body();
        }
        catch (Exception ex)
        {
            failed++;
            Console.WriteLine("FAIL " + name + ": unexpected exception " + ex.GetBaseException().GetType().Name + " " + ex.GetBaseException().Message);
        }
    }

    // ---- the seam ------------------------------------------------------------------

    private static Type Ingress
    {
        get { return typeof(PipForm).Assembly.GetType("HostIngress"); }
    }

    private static MethodInfo TypePaced
    {
        get
        {
            return typeof(PipForm).GetMethod("TypePaced", BindingFlags.NonPublic | BindingFlags.Instance, null, new Type[] { typeof(Dictionary<string, object>) }, null);
        }
    }

    private static MethodInfo KeyPaced
    {
        get
        {
            return typeof(PipForm).GetMethod("KeyPaced", BindingFlags.NonPublic | BindingFlags.Instance, null, new Type[] { typeof(Dictionary<string, object>) }, null);
        }
    }

    private static bool HasInstanceMethod(string name)
    {
        return typeof(PipForm).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance, null, new Type[] { typeof(string) }, null) != null;
    }

    // What the production ingress answers for `line`: null (admitted) or the refusal.
    private static string Admit(string line)
    {
        Type seam = Ingress;
        if (seam == null)
        {
            return "<no HostIngress type>";
        }
        MethodInfo admit = seam.GetMethod("Admit", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static, null, new Type[] { typeof(string) }, null);
        if (admit == null)
        {
            return "<no HostIngress.Admit(string)>";
        }
        return (string)admit.Invoke(null, new object[] { line });
    }

    // The real entry. An exception propagates and fails the section.
    private static string Entry(PipForm form, string line)
    {
        return form.HandleCommand(line);
    }

    private static void ProductionSeam()
    {
        Check("HostIngress is compiled into the production host assembly", Ingress != null);
        Check("HandleCommand(string) is the one entry the pipe worker calls (no separate UI half any more)", HasInstanceMethod("HandleCommand") && !HasInstanceMethod("HandleCommandOnUi"));
        Check("the per-call pacing flag (PacedRequested) is gone: pacing is a route property now", typeof(PipForm).GetMethod("PacedRequested", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static) == null);
        Check("PipForm.TypePaced(Dictionary) exists: what the HumanType route runs", TypePaced != null);
        Check("PipForm.KeyPaced(Dictionary) exists: what the HumanKey route runs", KeyPaced != null);
        Check("the host keeps no sentinel flag (human-input.enabled is neither read nor obeyed)", typeof(PipForm).GetField("naturalMode", BindingFlags.NonPublic | BindingFlags.Instance) == null);
        PipForm form = Constructed();
        foreach (string tool in Tools)
        {
            string human = Human(tool);
            string reply = Entry(form, human);
            Check("refused human " + tool + " is answered by the real entry without a window (" + Code(reply) + ")", reply == Admit(human) && Code(reply) == "unsupported");
            string malformed = Line(tool, Args("mode", "human", "x", 1));
            reply = Entry(form, malformed);
            Check("malformed human " + tool + " is answered by the real entry with the seam's bytes", reply == Admit(malformed) && Code(reply) == "invalid_mode_arguments");
        }
        string fast = Entry(form, Fast("click"));
        Check("raw fast click is admitted by the seam and reaches the gate (" + Code(fast) + ")", Admit(Fast("click")) == null && fast == GateReply("not_connected"));
        string status = Entry(form, "{\"cmd\":\"status\"}");
        Check("status is admitted and answered ok", Admit("{\"cmd\":\"status\"}") == null && status.StartsWith("{\"ok\":true", StringComparison.Ordinal));
        string notJson = Entry(form, "{not json");
        Check("a non-JSON line is not an envelope and gets the host's own parse error", Code(notJson) == "error");
        string notObject = Entry(form, "[1,2]");
        Check("a line that is not an object parses to no command and is answered unknown_cmd with an empty name (" + Code(notObject) + ")", notObject == Unknown(""));
        form.Dispose();
    }

    // ---- ingress ----------------------------------------------------------------------

    private static void IngressIsIdenticalForEveryCommand()
    {
        PipForm form = Constructed();
        List<string> lines = new List<string>();
        foreach (string tool in Tools)
        {
            lines.Add(Human(tool));
            lines.Add(Fast(tool));
            lines.Add(ExplicitFast(tool));
            lines.Add(Line(tool, Args("mode", "turbo")));
            foreach (string key in Targeting)
            {
                lines.Add(Line(tool, Args("mode", "human", key, 1)));
            }
            lines.Add(Line(tool, Args("mode", "fast", "x", true, "y", "5")));
            if (tool != "type" && tool != "key")
            {
                lines.Add(Line(tool, Args("mode", "human", "dx", 1.5, "dy", 2)));
            }
            lines.Add(Line(tool, Args("mode", "human", "x", "bad", "dx", 1.5)));
        }
        lines.Add("{\"cmd\":\"status\"}");
        lines.Add("{\"cmd\":\"shot\",\"hwnd\":9}");
        lines.Add(Line("status", Args("mode", "human")));
        int unsupported = 0, invalid = 0, gate = 0, refusedByEntry = 0, unknown = 0;
        foreach (string line in lines)
        {
            string reply = Entry(form, line);
            string code = Code(reply);
            if (Admit(line) != null)
            {
                refusedByEntry++;
            }
            if (code == "unsupported") unsupported++;
            else if (code == "invalid_mode_arguments" || code == "invalid_mode") invalid++;
            else if (code == "disarmed" || code == "not_connected" || code == "stale_input") gate++;
            else if (code == "unknown_cmd") unknown++;
        }
        // 6 valid human -> unsupported; a human click/scroll carrying dx:1.5 is not judged (dx is not their field) -> unsupported too (8)
        Check("every valid human line is answered unsupported (" + unsupported + ")", unsupported == 8);
        // per tool: turbo + 9 targeting + bad fast + x:"bad" = 12 (72), + dx 1.5 on move/drag only (2) + status with mode = 75
        Check("every malformed line is answered with the argument verdict (" + invalid + ")", invalid == 75);
        // UI-thread entry: 6 omitted + 6 explicit fast + shot. click/move/key/scroll (8 lines) and shot reach the gate;
        // type and drag (4 lines) are worker-only routes there and are answered unknown_cmd.
        Check("every valid fast line the UI thread serves reached the gate (" + gate + ")", gate == 9);
        Check("type and drag on the UI thread are unknown_cmd, never a gate answer (" + unknown + ")", unknown == 4);
        // 6 human + 6 turbo + 54 targeting + 6 bad fast + 6 x:"bad" + 2 dx 1.5 + status with mode = 83
        Check("every refusal is produced by the real entry, before the thread marshal (" + refusedByEntry + ")", refusedByEntry == 83);
        // The same admitted fast lines on the worker path (what the pipe worker really runs):
        // all twelve reach the gate, which answers not_connected on an armed, disconnected form.
        PipForm worker = Worker();
        int reached = 0;
        foreach (string tool in Tools)
        {
            foreach (string inner in new string[] { Fast(tool), ExplicitFast(tool) })
            {
                if (Entry(worker, inner) == GateReply("not_connected")) reached++;
            }
        }
        Check("every valid fast line on the worker path reached the gate (" + reached + ")", reached == 12);
        worker.Dispose();
        foreach (string tool in Tools)
        {
            Dictionary<string, object> u = Parse(Entry(form, Human(tool)));
            Check("human " + tool + " unsupported payload names the tool and is not ok", !(bool)u["ok"] && Convert.ToString(u["tool"]) == tool && ((string)u["message"]).Contains("no input was sent"));
            Dictionary<string, object> f = Parse(Entry(form, Line(tool, Args("mode", "human", "x", 1))));
            Check("human " + tool + " with x is the argument verdict with forbidden [x]", Convert.ToString(f["code"]) == "invalid_mode_arguments" && ((object[])f["forbidden"]).Length == 1);
        }
        Check("status with a mode is refused before it is answered", Code(Entry(form, Line("status", Args("mode", "human")))) == "invalid_mode_arguments");
        form.Dispose();
    }

    // ---- before any input ---------------------------------------------------------------

    private static void IngressRunsBeforeTheGateAndAnyInput()
    {
        PipForm cut = Constructed();
        Gate(cut).Toggle();
        PipForm cutWorker = Worker();
        Gate(cutWorker).Toggle();
        foreach (string tool in Tools)
        {
            string human = Entry(cut, Human(tool));
            Check("cut: valid human " + tool + " is unsupported, not disarmed (the ingress ran first)", human == Admit(Human(tool)) && Code(human) == "unsupported" && !(bool)Parse(human)["ok"]);
            string malformed = Entry(cut, Line(tool, Args("mode", "human", "y", 1)));
            Check("cut: malformed human " + tool + " is the argument verdict, not unsupported and not disarmed", Code(malformed) == "invalid_mode_arguments");
            foreach (string inner in new string[] { Fast(tool), ExplicitFast(tool) })
            {
                string label = (inner.Contains("\"mode\":\"fast\"") ? "explicit" : "omitted") + " fast " + tool;
                // Worker path: the gate itself refuses the admitted action, before anything else.
                string onWorker = Entry(cutWorker, inner);
                Check("cut: " + label + " on the worker path is stopped by the gate (" + Code(onWorker) + ")", onWorker == GateReply("disarmed"));
                // UI-thread path: the four deferred routes reach the gate; type and drag are worker-only there.
                string expected = WorkerOnly(FastRoute(tool)) ? Unknown(tool) : GateReply("disarmed");
                string onUi = Entry(cut, inner);
                Check("cut: " + label + " on the UI thread is " + Code(expected) + " (" + Code(onUi) + ")", onUi == expected);
            }
        }
        Check("seam refuses a valid human line with the same bytes as the entry", Admit(Human("drag")) == Entry(cut, Human("drag")));
        cut.Dispose();
        cutWorker.Dispose();
        // The gate still runs for an admitted fast line: the ingress does not replace it. (The form
        // is armed but not connected, so the gate answers not_connected before it looks at the lease.)
        PipForm armed = Constructed();
        Check("armed, not connected: the gate answers not_connected for an admitted fast line", Entry(armed, Line("click", Args("lease", "stale", "x", 1, "y", 2))) == GateReply("not_connected"));
        Dictionary<string, object> gateJson = Parse(Entry(armed, Line("click", Args("lease", "L", "x", 1, "y", 2))));
        object gateReason;
        Check("the gate's not_connected names connecting", gateJson.TryGetValue("reason", out gateReason) && Convert.ToString(gateReason) == "connecting");
        Check("the human twin is unsupported, not a gate answer", Code(Entry(armed, Line("click", Args("lease", "stale", "mode", "human")))) == "unsupported");
        PipForm armedWorker = Worker();
        int noTransport = 0;
        foreach (string tool in Tools)
        {
            foreach (string inner in new string[] { Fast(tool), ExplicitFast(tool) })
            {
                if (Entry(armedWorker, inner) == GateReply("not_connected")) noTransport++;
            }
        }
        // RejectCode looks at armed, then connected, then the lease: a stale lease is not judged on a disconnected form.
        Check("armed, not connected: every fast line on the worker path is not_connected before the lease (" + noTransport + ")", noTransport == 12);
        Check("armed, not connected, stale lease: still not_connected (connected is looked at before the lease)", Entry(armedWorker, Line("click", Args("lease", "stale", "x", 1, "y", 2))) == GateReply("not_connected"));
        Check("human inside the envelope, armed and disconnected: not_connected, the same gate as fast", Entry(armedWorker, Envelope(Human("type"))) == GateReply("not_connected"));
        armed.Dispose();
        armedWorker.Dispose();
    }

    // ---- the versioned envelope ---------------------------------------------------------

    // The envelope is opened and the inner line is dispatched exactly as the raw
    // legacy line would be: same answer, byte for byte, omitted and explicit,
    // fast and human alike, on both paths.
    private static void EnvelopeDispatchesTheExactInnerLine()
    {
        PipForm cut = Worker();
        Gate(cut).Toggle();
        PipForm armed = Worker();
        PipForm cutUi = Constructed();
        Gate(cutUi).Toggle();
        foreach (string tool in Tools)
        {
            foreach (string inner in new string[] { Fast(tool), ExplicitFast(tool) })
            {
                string label = (inner.Contains("\"mode\":\"fast\"") ? "explicit" : "omitted") + " fast " + tool;
                string viaEnvelope = Entry(cut, Envelope(inner));
                string viaRaw = Entry(cut, inner);
                // Worker path: BeginInput admits for the lease and the cut gate refuses.
                Check("envelope " + label + " on the worker path: the gate answer equals the raw line's and is disarmed (" + Code(viaEnvelope) + ")",
                    viaEnvelope == viaRaw && viaEnvelope == GateReply("disarmed"));
                Check("envelope " + label + " on an armed, disconnected worker form reaches the gate (" + Code(Entry(armed, Envelope(inner))) + ")",
                    Entry(armed, Envelope(inner)) == GateReply("not_connected"));
                string expectedUi = WorkerOnly(FastRoute(tool)) ? Unknown(tool) : GateReply("disarmed");
                string uiEnvelope = Entry(cutUi, Envelope(inner));
                Check("envelope " + label + " on the UI thread is the raw line's answer (" + Code(uiEnvelope) + ")",
                    uiEnvelope == Entry(cutUi, inner) && uiEnvelope == expectedUi);
            }
            // A schema-valid human request inside the envelope is forwarded: the ingress
            // does not refuse it (the raw twin is refused unsupported), the route choice
            // names the human route, and the gate then stops it like any input action.
            string humanInner = Human(tool);
            HostModeDecision decision = Decide(humanInner);
            string humanInside = Envelope(humanInner);
            string humanReply = Entry(cut, humanInside);
            Check("envelope with a human " + tool + " inside: the inner request is valid, mode human, route " + HumanRoute(tool),
                decision.IsValid && decision.Mode == ModeContract.Human && decision.IsInputTool && HostRouter.Select(decision) == HumanRoute(tool));
            Check("envelope with a human " + tool + " inside is forwarded past the ingress and stopped by the cut gate (" + Code(humanReply) + ")",
                Code(Admit(humanInner)) == "unsupported" && humanReply == GateReply("disarmed"));
            Check("envelope with a human " + tool + " inside carries no unsupported payload", !humanReply.Contains("unsupported") && !humanReply.Contains("\"tool\"") && !humanReply.Contains("bad_envelope"));
            Check("envelope with a human " + tool + " inside, armed and disconnected: not_connected (" + Code(Entry(armed, humanInside)) + ")",
                Entry(armed, humanInside) == GateReply("not_connected"));
            Check("envelope with a human " + tool + " inside on the UI thread is unknown_cmd: the UI thread runs no human route",
                Entry(cutUi, humanInside) == Unknown(tool));
            string turboInside = Envelope(Line(tool, Args("mode", "turbo", "x", 1, "y", 2)));
            Check("envelope with an unknown mode inside is invalid_mode", Code(Entry(cut, turboInside)) == "invalid_mode");
            string malformedInside = Envelope(tool == "scroll" ? "{\"cmd\":\"scroll\",\"delta\":40000}" : "{\"cmd\":\"" + tool + "\"}");
            Check("envelope with a malformed " + tool + " inside is the argument verdict", Code(Entry(cut, malformedInside)) == "invalid_mode_arguments");
        }
        // Malformed envelopes are refused before the gate and before anything else, on a cut form too.
        string good = Fast("click");
        Check("control: a well-formed envelope is not bad_envelope", Entry(cut, Envelope(good)) == GateReply("disarmed"));
        string[] malformed = {
            "{\"cmd\":\"a1\",\"v\":1,\"a\":" + good + ",\"mode\":\"fast\"}",
            "{\"cmd\":\"a1\",\"a\":" + good + "}",
            "{\"cmd\":\"a1\",\"v\":2,\"a\":" + good + "}",
            "{\"cmd\":\"a1\",\"v\":\"1\",\"a\":" + good + "}",
            "{\"cmd\":\"a1\",\"v\":1,\"a\":[" + good + "]}",
            "{\"cmd\":\"a1\",\"v\":1,\"a\":{}}",
            "{\"cmd\":\"a1\",\"v\":1,\"a\":" + Envelope(good) + "}",
            "{\"cmd\":\"a1\",\"v\":1,\"a\":{\"cmd\":\"status\"}}",
            "{\"cmd\":\"a1\",\"v\":1}",
            "{\"cmd\":\"a1\"}"
        };
        foreach (string line in malformed)
        {
            string reply = Entry(cut, line);
            Dictionary<string, object> payload = Parse(reply);
            Check("malformed envelope " + line.Substring(0, Math.Min(60, line.Length)) + " -> bad_envelope before the gate (" + Code(reply) + ")",
                Code(reply) == "bad_envelope" && !(bool)payload["ok"] && !payload.ContainsKey("result") && ((string)payload["message"]).StartsWith("Malformed input envelope"));
        }
        // The gate was never consulted by a malformed envelope: a click is still cut.
        Check("the gate is still cut after the malformed envelopes", Entry(cut, Fast("click")) == GateReply("disarmed"));
        // Raw legacy fast lines (an old bridge, a direct pipe client) are accepted exactly as before:
        // on the worker path every tool is dispatched to the gate; on the UI thread type and drag
        // are worker-only routes (the same answer they would get raw from the UI thread).
        int dispatched = 0;
        foreach (string tool in Tools)
        {
            if (Entry(cut, Fast(tool)) == GateReply("disarmed")) dispatched++;
        }
        Check("raw legacy fast is still dispatched through the real entry on the worker path (" + dispatched + ")", dispatched == 6);
        Check("raw legacy explicit fast drag on the worker path: armed and disconnected -> not_connected", Entry(armed, ExplicitFast("drag")) == GateReply("not_connected"));
        Check("raw legacy explicit fast drag on the UI thread is unknown_cmd (worker-only route), as the envelope answers", Entry(cutUi, ExplicitFast("drag")) == Unknown("drag") && Entry(cutUi, Envelope(ExplicitFast("drag"))) == Unknown("drag"));
        cut.Dispose();
        armed.Dispose();
        cutUi.Dispose();
    }

    // The property the envelope relies on, asked of whatever host is compiled in
    // through its real entry on a constructed (never shown) form: an unknown
    // command is refused by name, and the gate is not touched. Against the
    // baseline this is the red evidence: the baseline host answers unknown_cmd
    // to the a1 envelope itself, so it would send nothing for it.
    private static void UnknownCommandIsRefusedWithoutInput()
    {
        PipForm form = Constructed();
        Set(form, "connected", true);
        Gate(form).Toggle();
        string envelope = Envelope(Fast("click"));
        string explicitEnvelope = Envelope(ExplicitFast("click"));
        string unknown = Entry(form, "{\"cmd\":\"zz\",\"x\":1,\"y\":2,\"lease\":\"stale\"}");
        string viaEnvelope = Entry(form, envelope);
        string viaExplicit = Entry(form, explicitEnvelope);
        Console.WriteLine("   unknown-command probe on the compiled host (connected, gate cut): zz -> " + Code(unknown) + " ; a1 envelope (omitted fast) -> " + Code(viaEnvelope) + " ; a1 envelope (explicit fast) -> " + Code(viaExplicit));
        Check("an unknown command on a connected host is unknown_cmd", unknown == Unknown("zz"));
        Check("the unknown command did not reach the gate (a click is still cut)", Entry(form, Fast("click")) == GateReply("disarmed"));
        // This build implements the envelope: it is opened and dispatched (here: cut by the gate), never unknown_cmd.
        Check("the a1 envelope (omitted fast) is opened and dispatched by this host, not answered unknown_cmd", viaEnvelope == GateReply("disarmed"));
        Check("and the explicit-fast envelope likewise", viaExplicit == GateReply("disarmed"));
        Check("the envelope did not bypass the gate either", viaEnvelope == GateReply("disarmed") && viaExplicit == GateReply("disarmed"));
        // A disconnected host answers an unknown command not_connected, before the name is even looked at;
        // that is still zero input, and the bridge passes it through as the host's own answer.
        PipForm offline = Constructed();
        Check("an unknown command on a disconnected host is not_connected", Entry(offline, envelope) == GateReply("not_connected"));
        form.Dispose();
        offline.Dispose();
    }

    // ---- fast is never paced -------------------------------------------------------------

    // Pacing is no longer a flag on the request: the route choice names it.
    // Human type/key are the paced routes (HostRoute.HumanType / HumanKey run
    // PipForm.TypePaced / KeyPaced); every fast route is a different route.
    private static void FastIsNeverPaced()
    {
        Check("TypePaced exists", TypePaced != null);
        Check("KeyPaced exists", KeyPaced != null);
        foreach (string tool in Tools)
        {
            HostModeDecision omitted = Decide(Fast(tool));
            HostModeDecision explicitResult = Decide(ExplicitFast(tool));
            Check("fast " + tool + " (omitted) is valid, mode fast, not paced, route " + FastRoute(tool),
                omitted.IsValid && omitted.Mode == ModeContract.Fast && !omitted.IsKeyboard && HostRouter.Select(omitted) == FastRoute(tool));
            Check("fast " + tool + " (explicit) is valid, mode fast, not paced, the same route",
                explicitResult.IsValid && explicitResult.Mode == ModeContract.Fast && !explicitResult.IsKeyboard && HostRouter.Select(explicitResult) == FastRoute(tool));
            HostModeDecision human = Decide(Human(tool));
            bool paced = tool == "type" || tool == "key";
            Check("human " + tool + " is valid, mode human, route " + HumanRoute(tool) + (paced ? " (paced)" : " (not paced)"),
                human.IsValid && human.Mode == ModeContract.Human && human.IsInputTool && HostRouter.Select(human) == HumanRoute(tool) && human.IsKeyboard == paced);
        }
        Check("human type is routed to the paced typing method", TypePaced != null && HostRouter.Select(Decide(Human("type"))) == HostRoute.HumanType);
        Check("human key is routed to the paced chord method", KeyPaced != null && HostRouter.Select(Decide(Human("key"))) == HostRoute.HumanKey);
        Check("fast type and fast drag are worker routes, distinct from their human twins", FastRoute("type") == HostRoute.FastType && FastRoute("drag") == HostRoute.FastDrag
            && HostRoute.FastType != HostRoute.HumanType && HostRoute.FastDrag != HostRoute.HumanDrag);
    }

    // ---- status -----------------------------------------------------------------------------

    private static void StatusIsHonest()
    {
        PipForm form = Constructed();
        string reply = Entry(form, "{\"cmd\":\"status\"}");
        Dictionary<string, object> root = Parse(reply);
        Check("status is ok", (bool)root["ok"]);
        Dictionary<string, object> info = (Dictionary<string, object>)root["result"];
        object width, height;
        Check("status keeps the legacy keys", (bool)info["running"] && !(bool)info["connected"] && (bool)info["armed"]
            && Convert.ToInt32(info["desktopWidth"]) == 1920 && Convert.ToInt32(info["desktopHeight"]) == 1080 && Convert.ToString(info["input"]) == "IMsRdpInputSink"
            && info.TryGetValue("width", out width) && info.TryGetValue("height", out height) && info.ContainsKey("lease") && info["lease"] == null);
        object value;
        Check("humanInput is false (kept for compatibility; there is no global mode)", info.TryGetValue("humanInput", out value) && value is bool && !(bool)value);
        Check("modeModel says per-action and humanMode says supported", info.TryGetValue("modeModel", out value) && Convert.ToString(value) == "per-action"
            && info.TryGetValue("humanMode", out value) && Convert.ToString(value) == "supported");
        Check("cursor is reported as unavailable (null), never a cached point", info.TryGetValue("cursor", out value) && value == null);
        Check("a newly disconnected status reports connecting", info.TryGetValue("reason", out value) && Convert.ToString(value) == "connecting");
        Check("two status calls in a row are identical (nothing cached)", Entry(form, "{\"cmd\":\"status\"}") == reply);
        Check("no cursor cache field exists on the form", typeof(PipForm).GetField("confirmed", BindingFlags.NonPublic | BindingFlags.Instance) == null);
        form.Dispose();
    }

    private static void ChildSignInRule()
    {
        using (PipForm form = Constructed())
        {
            const string shot = "{\"cmd\":\"shot\",\"hwnd\":9}";
            Check("disconnected shot first reports connecting", Convert.ToString(Parse(Entry(form, shot))["reason"]) == "connecting");
            Set(form, "connectionReason", "wait_auth_login");
            Check("disconnected shot reports a pending sign-in independently", Convert.ToString(Parse(Entry(form, shot))["reason"]) == "wait_auth_login");
        }
    }

    private static void RoundTwoInput()
    {
        using (PipForm form = Worker())
        {
            Set(form, "connected", true);
            var commands = new List<string>();
            bool acknowledge = true;
            bool confirmPaste = true;
            Set(form, "seamHelper", new Func<string, int, bool, bool, string>(delegate(string line, int ms, bool start, bool abortable)
            {
                Dictionary<string, object> cmd = Parse(line);
                string name = Convert.ToString(cmd["cmd"]);
                commands.Add(name);
                if (name == "clip") return PipJson.Ok(Args("token", "paste-fixture"));
                if (name == "clip_verify") return confirmPaste ? PipJson.Ok(Args("verified", true)) : PipJson.Fail("paste_unverified", "unchanged");
                object[] events = (object[])cmd["events"];
                Check("child keyboard request carries no pointer coordinates", !cmd.ContainsKey("x") && !cmd.ContainsKey("y"));
                if (cmd.ContainsKey("pasteToken"))
                    Check("paste sends exactly one complete Ctrl+V chord", Convert.ToString(cmd["pasteToken"]) == "paste-fixture" &&
                        events.Length == 4 && (int)events[0] == 17 && (int)events[1] == 86 && (int)events[2] == -86 && (int)events[3] == -17);
                return PipJson.Ok(Args("sent", acknowledge ? events.Length : 0));
            }));
            MethodInfo key = typeof(PipForm).GetMethod("DoKey", BindingFlags.NonPublic | BindingFlags.Instance);
            Check("Fast key succeeds on full child acknowledgement", (bool)Parse((string)key.Invoke(form, new object[] { Args("vk", 65) }))["ok"]);
            KeyRequest altSpace;
            string keyError;
            KeyRequest.TryParse(Args("vk", 32, "alt", true), out altSpace, out keyError);
            var steps = altSpace.Chord().Steps;
            Check("the shared Fast and Human Alt+Space chord keeps Alt held over the space pair",
                steps.Count == 4 && steps[0].Vk == 18 && steps[0].Down &&
                steps[1].Vk == 32 && steps[1].Down && steps[2].Vk == 32 && !steps[2].Down &&
                steps[3].Vk == 18 && !steps[3].Down);
            acknowledge = false;
            Check("Fast key rejects a false-success empty acknowledgement", Code((string)key.Invoke(form, new object[] { Args("vk", 65) })) == "input_sink_dead");
            acknowledge = true;
            MethodInfo paste = typeof(PipForm).GetMethod("PasteText", BindingFlags.NonPublic | BindingFlags.Instance);
            commands.Clear();
            string reply = (string)paste.Invoke(form, new object[] { "中文", Gate(form).Lease });
            Check("clipboard success requires a post-paste readback", (bool)Parse(reply)["ok"] && commands.Count == 3 && commands[2] == "clip_verify");
            commands.Clear();
            confirmPaste = false;
            reply = (string)paste.Invoke(form, new object[] { "中文", Gate(form).Lease });
            Check("unchanged clipboard target returns paste_unverified without replaying Ctrl+V",
                Code(reply) == "paste_unverified" && commands.FindAll(delegate(string name) { return name == "keyboard"; }).Count == 1);
        }

        using (PipForm form = Worker())
        {
            var commands = new List<string>();
            Set(form, "seamHelper", new Func<string, int, bool, bool, string>(delegate(string line, int ms, bool start, bool abortable)
            {
                Dictionary<string, object> cmd = Parse(line);
                string name = Convert.ToString(cmd["cmd"]);
                commands.Add(name);
                if (name == "rect") return PipJson.Ok(Args("x", 40, "y", 30, "w", 960, "h", 600));
                Check("caption click uses the visible-frame origin and native child pixels", name == "window_click" &&
                    Convert.ToInt32(cmd["x"]) == 976 && Convert.ToInt32(cmd["y"]) == 45 && Convert.ToInt64(cmd["hwnd"]) == 123);
                return PipJson.Fail("target_missed", "fixture covered");
            }));
            MethodInfo click = typeof(PipForm).GetMethod("DoClick", BindingFlags.NonPublic | BindingFlags.Instance);
            string reply = (string)click.Invoke(form, new object[] { Args("hwnd", 123, "x", 936, "y", 15, "shotWidth", 960, "shotHeight", 600) });
            Check("a covered caption click reports the helper refusal without a sink retry",
                Code(reply) == "target_missed" && commands.Count == 2);
            commands.Clear();
            reply = (string)click.Invoke(form, new object[] { Args("hwnd", 123, "x", 976, "y", 45) });
            Check("hwnd-only targeting passes desktop pixels without a second origin offset",
                Code(reply) == "target_missed" && commands.Count == 1 && commands[0] == "window_click");

            Set(form, "seamHelper", new Func<string, int, bool, bool, string>(delegate
            {
                return "{\"ok\":false,\"code\":\"input_elevation_denied\",\"hint\":\"without hwnd\"}";
            }));
            reply = (string)click.Invoke(form, new object[] { Args("hwnd", 123, "x", 976, "y", 45) });
            Check("elevation refusal from hwnd click keeps the sink hint",
                Code(reply) == "input_elevation_denied" && Convert.ToString(Parse(reply)["hint"]) == "without hwnd");
            MethodInfo key = typeof(PipForm).GetMethod("DoKey", BindingFlags.NonPublic | BindingFlags.Instance);
            reply = (string)key.Invoke(form, new object[] { Args("vk", 65) });
            Check("elevation refusal from Fast key stays explicit", Code(reply) == "input_elevation_denied");

        }

        string healthReply = "{\"ok\":true,\"result\":{\"visible\":false,\"inputHealth\":{\"state\":\"input_degraded\"}}}";
        var health = HostStatus.InputHealthFromHelperReply(healthReply) as Dictionary<string, object>;
        Check("input degradation is reported even when the cursor is hidden",
            HostStatus.CursorFromHelperReply(healthReply) == null && health != null && Equals(health["state"], "input_degraded"));
        Check("an unavailable helper does not replay cached health", HostStatus.InputHealthFromHelperReply(null) == null);
        Type cursor = typeof(PipForm).GetNestedType("RealCursor", BindingFlags.NonPublic);
        object reading = Activator.CreateInstance(cursor, true);
        cursor.GetField("ForegroundKnown").SetValue(reading, true);
        cursor.GetField("FocusQuerySucceeded").SetValue(reading, true);
        cursor.GetField("FocusClass").SetValue(reading, "RichEditD2D");
        MethodInfo describe = typeof(PipForm).GetMethod("DragFocusFailure", BindingFlags.NonPublic | BindingFlags.Static);
        string failure = PipJson.Fail("focus_unverified", "focus");
        Dictionary<string, object> rich = Parse((string)describe.Invoke(null, new object[] { failure, reading }));
        Check("unresolved focus retains the guard code and gives a RichEditD2D recovery hint", Convert.ToString(rich["code"]) == "focus_unverified" &&
            Convert.ToString(rich["reason"]) == "focus_hwnd_unresolvable_class" && Convert.ToString(rich["focusClass"]) == "RichEditD2D" &&
            Convert.ToString(rich["hint"]).Contains("Fast-mode"));
        cursor.GetField("ForegroundKnown").SetValue(reading, false);
        Check("an unavailable foreground keeps the generic focus failure", (string)describe.Invoke(null, new object[] { failure, reading }) == failure);
    }

    // Every observation the UI thread answers without the helper. windows and tree
    // are NOT exercised: on this form they would go on to AskHelper (a helper
    // lookup and, if none runs, a scheduled-task launch), which this test must
    // never trigger. Their admission is covered by the seam (null) above.
    private static void ObservationsPass()
    {
        PipForm form = Constructed();
        foreach (string line in new string[] { "{\"cmd\":\"windows\"}", "{\"cmd\":\"tree\",\"hwnd\":9,\"depth\":3}", "{\"cmd\":\"shot\",\"hwnd\":9}", "{\"cmd\":\"screenshot\"}" })
        {
            Check("observation " + line + " is admitted by the seam (null)", Admit(line) == null);
            HostModeDecision decision = Decide(line);
            Check("observation " + line + " is valid, has no mode and is an Observe route (" + HostRouter.Select(decision) + ")",
                decision.IsValid && decision.Mode == null && !decision.IsInputTool && HostRouter.Select(decision) == HostRoute.Observe);
        }
        Check("shot gets the host's own not_connected (" + Code(Entry(form, "{\"cmd\":\"shot\",\"hwnd\":9}")) + ")", Entry(form, "{\"cmd\":\"shot\",\"hwnd\":9}") == PipJson.FailReason("not_connected", NoSessionMessage, "connecting"));
        Check("screenshot likewise", Entry(form, "{\"cmd\":\"screenshot\"}") == PipJson.FailReason("not_connected", NoSessionMessage, "connecting"));
        form.Dispose();
    }

    // ---- pointer marker -----------------------------------------------------------------
    //
    // The letterbox and point mapping of the agent pointer marker, as pure
    // functions: no window handle, no RDP control, no desktop. Expected values
    // are worked out by hand from the formula each function must carry:
    //   ComputeContentBounds: scale = min(painter.W / dw, painter.H / dh), w/h
    //     rounded, centred on the painter, intersected with it; dw or dh <= 0
    //     hands the painter back untouched.
    //   MapDesktopToContent: the desktop point clamped to [0, dim - 1], scaled
    //     by the same min ratio, Math.Round'ed, offset by the content origin.

    private static void PointerMarkerTables()
    {
        // (name, painter, desktopWidth, desktopHeight, expected content)
        object[][] letterbox = {
            new object[] { "desktop wider than the painter: bars top and bottom", new Rectangle(0, 0, 400, 400), 1920, 1080, new Rectangle(0, 87, 400, 225) },
            new object[] { "desktop taller than the painter: bars left and right", new Rectangle(0, 0, 400, 400), 1080, 1920, new Rectangle(87, 0, 225, 400) },
            new object[] { "exact fit: the painter itself", new Rectangle(0, 0, 400, 225), 1920, 1080, new Rectangle(0, 0, 400, 225) },
            new object[] { "exact fit keeps the screen origin", new Rectangle(31, 17, 400, 225), 1920, 1080, new Rectangle(31, 17, 400, 225) },
            new object[] { "desktop width <= 0: the painter comes back untouched", new Rectangle(5, 6, 400, 400), 0, 1080, new Rectangle(5, 6, 400, 400) },
            new object[] { "desktop height <= 0: the painter comes back untouched", new Rectangle(5, 6, 400, 400), 1920, -1, new Rectangle(5, 6, 400, 400) },
            new object[] { "both desktop dimensions <= 0: the painter comes back untouched", new Rectangle(5, 6, 400, 400), 0, 0, new Rectangle(5, 6, 400, 400) },
            new object[] { "wider desktop on a screen-offset painter", new Rectangle(100, 50, 800, 450), 1920, 1080, new Rectangle(100, 50, 800, 450) },
            new object[] { "wider desktop, height rounds up", new Rectangle(10, 20, 300, 200), 1920, 1080, new Rectangle(10, 35, 300, 169) },
            new object[] { "taller desktop, width rounds up", new Rectangle(0, 0, 200, 300), 1080, 1920, new Rectangle(15, 0, 169, 300) },
            new object[] { "tiny painter", new Rectangle(0, 0, 10, 10), 1920, 1080, new Rectangle(0, 2, 10, 6) },
            new object[] { "a 1x1 desktop scales up to the whole painter", new Rectangle(3, 4, 100, 100), 1, 1, new Rectangle(3, 4, 100, 100) }
        };
        foreach (object[] row in letterbox)
        {
            Rectangle got = PipForm.ComputeContentBounds((Rectangle)row[1], (int)row[2], (int)row[3]);
            Check("ComputeContentBounds " + row[0] + " -> " + got, got == (Rectangle)row[4]);
        }

        // (name, dx, dy, desktopWidth, desktopHeight, content, expected point)
        object[][] mapping = {
            new object[] { "origin", 0u, 0u, 1920, 1080, new Rectangle(100, 50, 400, 225), new Point(100, 50) },
            new object[] { "centre", 960u, 520u, 1920, 1080, new Rectangle(100, 50, 400, 225), new Point(300, 158) },
            new object[] { "last pixel maps to the last content pixel", 1919u, 1079u, 1920, 1080, new Rectangle(100, 50, 400, 225), new Point(500, 275) },
            new object[] { "bottom-right clamp: one past the edge is pulled back", 1920u, 1080u, 1920, 1080, new Rectangle(100, 50, 400, 225), new Point(500, 275) },
            new object[] { "bottom-right clamp: uint.MaxValue is pulled back", uint.MaxValue, uint.MaxValue, 1920, 1080, new Rectangle(100, 50, 400, 225), new Point(500, 275) },
            new object[] { "x clamps on its own, y does not", 9999u, 500u, 1920, 1080, new Rectangle(100, 50, 400, 225), new Point(500, 154) },
            new object[] { "unit scale: the offset is added", 500u, 300u, 1920, 1080, new Rectangle(10, 20, 1920, 1080), new Point(510, 320) },
            new object[] { "half scale, .5 rounds up to even", 11u, 3u, 20, 20, new Rectangle(0, 0, 10, 10), new Point(6, 2) },
            new object[] { "half scale, .5 rounds down to even", 13u, 1u, 20, 20, new Rectangle(0, 0, 10, 10), new Point(6, 0) },
            new object[] { "desktop <= 0: scale 1 per axis, the point is clamped to the origin", 500u, 500u, 0, -7, new Rectangle(100, 50, 400, 225), new Point(100, 50) },
            new object[] { "height <= 0: y is clamped to 0, x scales by the width", 500u, 500u, 1920, 0, new Rectangle(0, 0, 400, 225), new Point(104, 0) },
            new object[] { "the marker content of a 400x400 painter", 960u, 500u, 1920, 1080, PipForm.ComputeContentBounds(new Rectangle(0, 0, 400, 400), 1920, 1080), new Point(200, 191) }
        };
        foreach (object[] row in mapping)
        {
            Point got = PipForm.MapDesktopToContent((uint)row[1], (uint)row[2], (int)row[3], (int)row[4], (Rectangle)row[5]);
            Check("MapDesktopToContent " + row[0] + " -> " + got, got == (Point)row[6]);
        }
        Check("letterbox table has at least 12 rows (" + letterbox.Length + ")", letterbox.Length >= 12);
        Check("mapping table has at least 12 rows (" + mapping.Length + ")", mapping.Length >= 12);

        // The marker's window traits, on a constructed (never shown) marker.
        Type markerType = typeof(PipForm).GetNestedType("PointerMarker", BindingFlags.NonPublic);
        Check("PointerMarker is a nested private Form of PipForm", markerType != null && typeof(Form).IsAssignableFrom(markerType));
        if (markerType == null) return;
        Form marker = (Form)Activator.CreateInstance(markerType, true);
        try
        {
            PropertyInfo createParams = markerType.GetProperty("CreateParams", BindingFlags.NonPublic | BindingFlags.Instance);
            int exStyle = createParams == null ? 0 : ((CreateParams)createParams.GetValue(marker, null)).ExStyle;
            int wanted = 0x08000080 | 0x00080000 | 0x20;
            Check("marker ExStyle carries TOOLWINDOW | NOACTIVATE | LAYERED | TRANSPARENT (0x" + exStyle.ToString("X") + ")", (exStyle & wanted) == wanted);
            PropertyInfo noActivate = markerType.GetProperty("ShowWithoutActivation", BindingFlags.NonPublic | BindingFlags.Instance);
            Check("marker never activates the window it is shown over", noActivate != null && (bool)noActivate.GetValue(marker, null));
            Check("marker has no taskbar slot", !marker.ShowInTaskbar);
            PaintCheck(markerType, marker, 2, 8, "a body below 3 draws nothing and raises nothing", false);
            PaintCheck(markerType, marker, 16, 38, "a normal body paints the marker", true);
        }
        finally
        {
            marker.Dispose();
        }
    }

    // OnPaint driven through reflection onto an in-memory bitmap: no window is
    // shown and no screen is read. `drawn` is whether any pixel was touched.
    private static void PaintCheck(Type markerType, Form marker, int body, int outer, string name, bool drawn)
    {
        int touched = -1;
        Exception error = null;
        try
        {
            markerType.GetMethod("SetBody", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(marker, new object[] { body });
            using (Bitmap surface = new Bitmap(outer, outer))
            {
                using (Graphics g = Graphics.FromImage(surface))
                {
                    using (PaintEventArgs e = new PaintEventArgs(g, new Rectangle(0, 0, outer, outer)))
                    {
                        markerType.GetMethod("OnPaint", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(marker, new object[] { e });
                    }
                }
                touched = 0;
                for (int y = 0; y < outer; y++)
                {
                    for (int x = 0; x < outer; x++)
                    {
                        if (surface.GetPixel(x, y).A != 0) touched++;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            error = ex.GetBaseException();
        }
        Check("OnPaint with Body=" + body + ": " + name + " (" + (error == null ? "no exception" : error.GetType().Name) + ", " + touched + " pixels touched)", error == null && (touched > 0) == drawn);
    }

    // ---- harness ----------------------------------------------------------------------------

    // A PipForm from its real constructor on this thread, armed and not
    // connected. Its controls are created but never shown: no window handle
    // exists, so InvokeRequired is false and the real entry runs its UI-thread
    // path without a marshal. Nothing is started: the pipe listener begins in
    // OnLoad, which only a Show raises.
    private static PipForm Constructed()
    {
        return new PipForm();
    }

    // The same form on the pipe worker's path: the documented test seam
    // (seamUi, null in production, set only by tests) makes HandleCommand take
    // the worker path and runs every UI turn on the calling thread. Nothing
    // else differs from a production worker's call.
    private static PipForm Worker()
    {
        PipForm form = Constructed();
        FieldInfo seam = typeof(PipForm).GetField("seamUi", BindingFlags.NonPublic | BindingFlags.Instance);
        if (seam == null)
        {
            throw new MissingFieldException("PipForm", "seamUi");
        }
        FieldInfo lane = typeof(PipForm).GetField("inputLane", BindingFlags.NonPublic | BindingFlags.Instance);
        if (lane == null || lane.GetValue(form) == null)
        {
            throw new InvalidOperationException("PipForm has no input lane");
        }
        seam.SetValue(form, new Func<Delegate, object>(delegate(Delegate call) { return call.DynamicInvoke(); }));
        return form;
    }

    private static InputGate Gate(PipForm form)
    {
        return (InputGate)typeof(PipForm).GetField("gate", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(form);
    }

    private static void Set(object target, string name, object value)
    {
        FieldInfo field = target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
        if (field != null)
        {
            field.SetValue(target, value);
        }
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
