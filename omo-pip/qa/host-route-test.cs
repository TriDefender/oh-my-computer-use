using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using System.Web.Script.Serialization;

// Run: host-route-test.exe. Exit code 0 = all checks pass.
//
// Regressions for the host's route choice (task 2 review findings):
//   1. A human drag reached the generic human pointer action and ran its
//      default branch, a scroll. It must reach the drag handler, the pointer
//      group must be exactly move/click/scroll, and an unknown route must be
//      refused instead of becoming a scroll.
//   2. cua_status repeated a stale cached cursor when the child cursor could
//      not be observed (helper failed or cursor hidden). It must report null.
//
// This exe is compiled from the PRODUCTION host sources, not from a copy of
// the routing table: HostRouter.Run is the method PipForm.HandleCommand calls
// on the pipe worker, Select is what its UI-thread entry switches on, and
// StatusReply is the real form method. A recording IHostCommandTarget shows
// which production entry each command reaches; PipForm itself is bound to the
// same interface at compile time. Nothing here creates a window, a pipe, a
// helper or input: the form is an uninitialized instance (except the UI-path
// checks of HelperCommandsAreObservations, which use a constructed form that
// is never shown).
//
// Compile (temp dir), the full host source set plus this file:
//   csc /nologo /warnaserror+ /nowarn:0649 /main:HostRouteTest /r:System.Windows.Forms.dll /r:System.Drawing.dll
//       /r:System.Web.Extensions.dll /r:System.Core.dll /out:host-route-test.exe
//       pip-host.cs pip-ipc.cs input-gate.cs pip-drag.cs pip-pointer.cs pip-natural.cs pip-human-host.cs human-dispatch.cs
//       natural-input.cs mode-contract.cs paced-typing.cs grapheme-data.cs human-keyboard.cs human-guard.cs session-identity.cs qa/host-route-test.cs
internal static class HostRouteTest
{
    private static int failed;
    private static int passed;

    // The production target, recording what the route choice reached.
    private sealed class Recorder : IHostCommandTarget
    {
        internal readonly List<string> Log = new List<string>();
        internal Dictionary<string, object> Request;
        internal string Line;

        public readonly List<string> LaneLog = new List<string>();
        public string Busy;
        public string Lease;
        public string BeginInput(string lease) { LaneLog.Add("begin:" + lease); return Busy; }
        public string EndInput(string reply) { LaneLog.Add("end"); return reply; }
        public void ShowMode(string mode) { Log.Add("show:" + mode); }
        public string Status() { Log.Add("status"); return "R:status"; }
        public string Observe(string line) { Log.Add("observe"); Line = line; return "R:observe"; }
        public string Defer(string line) { Log.Add("defer"); Line = line; return "R:defer"; }
        public string Drag(Dictionary<string, object> request) { Log.Add("drag"); Request = request; return "R:drag"; }
        public string HumanPointer(HostRoute action, Dictionary<string, object> request) { Log.Add("pointer:" + action); Request = request; return "R:pointer:" + action; }
        public string FastType(Dictionary<string, object> request) { Log.Add("fasttype"); Request = request; return "R:fasttype"; }
        public string HumanType(Dictionary<string, object> request) { Log.Add("humantype"); Request = request; return "R:humantype"; }
        public string HumanKey(Dictionary<string, object> request) { Log.Add("humankey"); Request = request; return "R:humankey"; }
    }

    private static readonly string[] InputTools = { "click", "move", "type", "key", "drag", "scroll" };

    // Arguments each input tool accepts in human mode (mode-contract.cs).
    private static Dictionary<string, object> HumanArgs(string tool)
    {
        switch (tool)
        {
            case "click": return Args("button", "left");
            case "move": return Args("dx", 180, "dy", -120);
            case "type": return Args("text", "hi");
            case "key": return Args("vk", 65);
            case "drag": return Args("dx", 200, "dy", 60);
            case "scroll": return Args("delta", -240);
        }
        throw new ArgumentOutOfRangeException("tool");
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

    private static string Line(string command, Dictionary<string, object> args)
    {
        Dictionary<string, object> request = args == null ? new Dictionary<string, object>() : new Dictionary<string, object>(args);
        request["cmd"] = command;
        return new JavaScriptSerializer().Serialize(request);
    }

    private static Dictionary<string, object> Json(string reply)
    {
        return (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(reply);
    }

    private static string Code(string reply)
    {
        object code;
        Dictionary<string, object> json = Json(reply);
        return json.TryGetValue("code", out code) ? Convert.ToString(code) : "<no code>";
    }

    // What the production pipe worker does with `line`: the same call
    // PipForm.HandleCommand makes after its contract check.
    private static string Run(Recorder target, string line)
    {
        Dictionary<string, object> request = PipJson.Parse(line);
        string command = PipJson.String(request, "cmd", "");
        return HostRouter.Run(target, HostModeDecision.Decide(command, request), line);
    }

    private static string Joined(List<string> log)
    {
        return string.Join(",", log.ToArray());
    }

    [STAThread]
    private static int Main()
    {
        try
        {
            ProductionBinding();
            HumanDragIsADrag();
            PointerGroupIsExactlyMoveClickScroll();
            PointerNameFailsClosed();
            NothingDefaultToAnything();
            BusyInputIsRefusedNotQueued();
            RefusedAndUnknownSendNothing();
            CheckboxARefusalsRunNothing();
            BadNumbersRunNothing();
            FastAndObservationRoutes();
            LineIsNeverRestamped();
            HelperCommandsAreObservations();
            StatusCursorFromHelperReply();
            StatusInfoReportsWhatWasObserved();
            RealStatusReplyNeverRepeatsACachedCursor();
        }
        catch (Exception ex)
        {
            failed++;
            Console.WriteLine("FAIL unexpected exception: " + ex);
        }
        Console.WriteLine(passed + " passed, " + failed + " failed");
        return failed == 0 ? 0 : 1;
    }

    // The form the pipe serves is bound to the target the router calls, and
    // the human pointer action takes a route, not a free-form command name.
    private static void ProductionBinding()
    {
        Check("PipForm implements the router's IHostCommandTarget", typeof(PipForm).GetInterface("IHostCommandTarget") != null);
        MethodInfo pointer = typeof(PipForm).GetMethod("HumanPointerAction", BindingFlags.NonPublic | BindingFlags.Instance);
        ParameterInfo[] parameters = pointer == null ? new ParameterInfo[0] : pointer.GetParameters();
        Check("PipForm.HumanPointerAction takes (HostRoute route, request) so a drag cannot be passed off as a pointer command",
            pointer != null && parameters.Length == 2 && parameters[0].ParameterType == typeof(HostRoute)
            && typeof(Dictionary<string, object>).IsAssignableFrom(parameters[1].ParameterType));
        Check("HostRouter, HostStatus and the decision are compiled into this test from the production sources",
            typeof(HostRouter).Assembly == typeof(PipForm).Assembly && typeof(HostStatus).Assembly == typeof(HostModeDecision).Assembly);
    }

    private static void HumanDragIsADrag()
    {
        Recorder target = new Recorder();
        string line = Line("drag", Args("mode", "human", "dx", 200, "dy", 60, "lease", "L"));
        string reply = Run(target, line);
        Check("human drag: reply comes from the drag handler", reply == "R:drag");
        Check("human drag: the drag handler is reached, not the generic pointer action (log " + Joined(target.Log) + ")",
            Joined(target.Log) == "show:human,drag");
        Check("human drag: the request reaches the drag handler with cmd, mode, dx, dy and lease untouched",
            Convert.ToString(target.Request["cmd"]) == "drag" && Convert.ToString(target.Request["mode"]) == "human"
            && Convert.ToInt32(target.Request["dx"]) == 200 && Convert.ToInt32(target.Request["dy"]) == 60
            && Convert.ToString(target.Request["lease"]) == "L" && target.Request.Count == 5);

        // The contract alone does not separate drag from the pointer tools:
        // the host route has to. Recorded so the test says what it is guarding.
        HostModeDecision decision = HostModeDecision.Decide("drag", PipJson.Parse(line));
        Check("human drag is in the contract's IsMouse group, so IsMouse alone cannot be the pointer route",
            decision.IsMouse && decision.UsesRelativeMotion && decision.IsValid);

        target = new Recorder();
        line = Line("drag", Args("mode", "human", "dx", 0, "dy", 0, "durationMs", 3000, "button", "left"));
        reply = Run(target, line);
        Check("human drag with durationMs, button and a zero displacement is still the drag handler",
            reply == "R:drag" && Joined(target.Log) == "show:human,drag" && Convert.ToInt32(target.Request["durationMs"]) == 3000);

        target = new Recorder();
        reply = Run(target, Line("drag", Args("mode", "human", "dx", -2000000000L, "dy", 7)));
        Check("human drag with a long dx inside Int32 is still the drag handler", reply == "R:drag" && Joined(target.Log) == "show:human,drag");

        target = new Recorder();
        reply = Run(target, Line("drag", Args("mode", "fast", "startX", 1, "startY", 2, "endX", 3, "endY", 4)));
        Check("fast drag: the drag handler with the fast request (DoDragOnWorker reads the mode)", reply == "R:drag" && Joined(target.Log) == "show:fast,drag");

        target = new Recorder();
        reply = Run(target, Line("drag", Args("startX", 1, "startY", 2, "endX", 3, "endY", 4)));
        Check("drag with mode omitted is the fast drag handler", reply == "R:drag" && Joined(target.Log) == "show:fast,drag");
    }

    // Every input tool in human mode, driven through the production Run. Only
    // move, click and scroll may reach the human pointer entry, each under its
    // own name; the list is the outcome, not an expectation copied beforehand.
    private static void PointerGroupIsExactlyMoveClickScroll()
    {
        List<string> reached = new List<string>();
        for (int i = 0; i < InputTools.Length; i++)
        {
            string tool = InputTools[i];
            Dictionary<string, object> args = HumanArgs(tool);
            args["mode"] = "human";
            Recorder target = new Recorder();
            string reply = Run(target, Line(tool, args));
            Check("human " + tool + ": the mode indicator is shown exactly once, before the route (" + Joined(target.Log) + ")",
                target.Log.Count >= 2 && target.Log[0] == "show:human");
            Check("human " + tool + ": reply names the handler that ran (" + reply + ")", reply.StartsWith("R:") && target.Log.Count == 2);
            foreach (string entry in target.Log)
            {
                if (entry.StartsWith("pointer:")) reached.Add(tool + "=" + entry.Substring(8));
            }
        }
        reached.Sort(StringComparer.Ordinal);
        Check("human pointer group is exactly click, move, scroll under their own names (got " + Joined(reached) + ")",
            Joined(reached) == "click=HumanClick,move=HumanMove,scroll=HumanScroll");
        Check("drag is not in the human pointer group", !reached.Exists(delegate(string item) { return item.StartsWith("drag"); }));
    }

    private static void PointerNameFailsClosed()
    {
        List<string> named = new List<string>();
        foreach (HostRoute route in (HostRoute[])Enum.GetValues(typeof(HostRoute)))
        {
            string name = HostRouter.HumanPointerName(route);
            if (name != null) named.Add(route + "=" + name);
            if (route != HostRoute.HumanMove && route != HostRoute.HumanClick && route != HostRoute.HumanScroll)
            {
                Check("route " + route + " names no human pointer action", name == null);
            }
        }
        named.Sort(StringComparer.Ordinal);
        Check("only HumanClick, HumanMove and HumanScroll name a pointer action (got " + Joined(named) + ")",
            Joined(named) == "HumanClick=click,HumanMove=move,HumanScroll=scroll");
        Check("HumanDrag names no human pointer action, so it can never be read as a scroll", HostRouter.HumanPointerName(HostRoute.HumanDrag) == null);
        Check("Unknown names no human pointer action", HostRouter.HumanPointerName(HostRoute.Unknown) == null);
        Check("an unlisted route value ((HostRoute)999) names no human pointer action", HostRouter.HumanPointerName((HostRoute)999) == null);
        Check("HumanMove is the move", HostRouter.HumanPointerName(HostRoute.HumanMove) == "move");
        Check("HumanClick is the click", HostRouter.HumanPointerName(HostRoute.HumanClick) == "click");
        Check("HumanScroll is the scroll", HostRouter.HumanPointerName(HostRoute.HumanScroll) == "scroll");
    }

    // No valid input command is Unknown on either entry, in any mode.
    private static void NothingDefaultToAnything()
    {
        object[] modes = { null, "fast", "human" };
        for (int i = 0; i < InputTools.Length; i++)
        {
            for (int m = 0; m < modes.Length; m++)
            {
                string tool = InputTools[i];
                Dictionary<string, object> args = modes[m] as string == "human" ? HumanArgs(tool) : FastArgs(tool);
                if (modes[m] != null) args["mode"] = modes[m];
                HostRoute route = HostRouter.Select(HostModeDecision.Decide(tool, args));
                Check(tool + " mode " + (modes[m] ?? "omitted") + " selects " + route,
                    route != HostRoute.Unknown && route != HostRoute.Refused && route.ToString().EndsWith(tool.Substring(0, 1).ToUpperInvariant() + tool.Substring(1), StringComparison.Ordinal));
            }
        }
        Check("status is Status", HostRouter.Select(HostModeDecision.Decide("status", null)) == HostRoute.Status);
        Check("an unknown command is Unknown", HostRouter.Select(HostModeDecision.Decide("nope", Args("x", 1))) == HostRoute.Unknown);
        Check("an empty command is Unknown", HostRouter.Select(HostModeDecision.Decide("", new Dictionary<string, object>())) == HostRoute.Unknown);
        Check("a null command is Unknown", HostRouter.Select(HostModeDecision.Decide(null, new Dictionary<string, object>())) == HostRoute.Unknown);
        Check("a command with a mode-like spelling is Unknown, not fast", HostRouter.Select(HostModeDecision.Decide("Drag", Args("dx", 1, "dy", 2))) == HostRoute.Unknown);
        Check("a refused decision routes to Refused", HostRouter.Select(HostModeDecision.Decide("drag", Args("mode", "turbo"))) == HostRoute.Refused);
    }

    // A second input command that arrives while one runs is refused at once
    // with the host's reply: nothing is shown, read or queued for later.
    // Observation commands never touch the lane.
    private static void BusyInputIsRefusedNotQueued()
    {
        InputLane lane = new InputLane();
        Check("lane: enter succeeds when free", lane.TryEnter() && lane.Busy);
        Check("lane: a second enter is refused while busy", !lane.TryEnter());
        lane.Exit();
        Check("lane: free again after exit", !lane.Busy && lane.TryEnter());
        lane.Exit();

        foreach (string tool in InputTools)
        {
            Recorder target = new Recorder();
            target.Busy = "BUSY:" + tool;
            string line = Line(tool, Args("mode", "human", "text", "hi", "vk", 65, "dx", 1, "dy", 2, "button", "left", "delta", 120, "lease", "L"));
            string reply = Run(target, line);
            Check("busy lane: human " + tool + " is refused with the host's reply and nothing runs (" + Joined(target.Log) + ")",
                reply == "BUSY:" + tool && target.Log.Count == 0 && target.Request == null);
            target = new Recorder();
            target.Busy = "BUSY:" + tool;
            reply = Run(target, Line(tool, FastArgs(tool)));
            Check("busy lane: fast " + tool + " is refused with the host's reply and nothing runs", reply == "BUSY:" + tool && target.Log.Count == 0);
            target = new Recorder();
            target.Busy = "BUSY";
            reply = Run(target, Line("status", null));
            Check("busy lane: status never touches the lane (" + string.Join(",", target.LaneLog.ToArray()) + ")",
                reply == "R:status" && target.LaneLog.Count == 0);
        }
        Recorder once = new Recorder();
        Run(once, Line("type", Args("mode", "human", "text", "hi")));
        Check("lane: an admitted input action is entered and left exactly once (" + string.Join(",", once.LaneLog.ToArray()) + ")",
            string.Join(",", once.LaneLog.ToArray()) == "begin:,end");
        once = new Recorder();
        Run(once, Line("drag", Args("mode", "human", "dx", 1, "dy", 2, "startX", 3)));
        Check("lane: a refused contract never enters the lane", once.LaneLog.Count == 0);
    }

    private static Dictionary<string, object> FastArgs(string tool)
    {
        switch (tool)
        {
            case "click": return Args("x", 5, "y", 6);
            case "move": return Args("x", 5, "y", 6);
            case "type": return Args("text", "hi");
            case "key": return Args("vk", 13);
            case "drag": return Args("startX", 1, "startY", 2, "endX", 3, "endY", 4);
            case "scroll": return Args("x", 1, "y", 2, "delta", 120);
        }
        throw new ArgumentOutOfRangeException("tool");
    }

    // A contract violation is the verdict and nothing runs; a command the host
    // does not know is unknown_cmd and nothing runs, in any mode.
    private static void RefusedAndUnknownSendNothing()
    {
        string[] refused = {
            Line("drag", Args("mode", "human", "dx", 1, "dy", 2, "startX", 3)),
            Line("drag", Args("mode", "human", "startX", 1, "startY", 2, "endX", 3, "endY", 4)),
            Line("drag", Args("mode", "human")),
            Line("drag", Args("mode", "human", "dx", 1.5, "dy", 2)),
            Line("scroll", Args("mode", "human", "x", 10)),
            Line("move", Args("mode", "turbo", "dx", 1, "dy", 2)),
            Line("click", Args("mode", "human", "x", 1)),
            Line("drag", Args("mode", "fast", "startX", 1, "startY", 2, "endX", 3, "endY", 4, "dx", 3)),
            Line("nope", Args("x", 1, "mode", "human")),
            "{\"cmd\":\"\",\"mode\":\"human\"}"
        };
        for (int i = 0; i < refused.Length; i++)
        {
            Recorder target = new Recorder();
            string line = refused[i];
            string reply = Run(target, line);
            Dictionary<string, object> request = PipJson.Parse(line);
            string verdict = HostModeDecision.Decide(PipJson.String(request, "cmd", ""), request).ToJson();
            bool ok = Json(reply).ContainsKey("code") && !(bool)Json(reply)["ok"];
            Check("refused " + line + ": reply is the contract verdict and nothing runs (" + Joined(target.Log) + ")",
                reply == verdict && target.Log.Count == 0 && ok);
        }

        // (An unknown command that also sends a mode is the contract's refusal, see
    // above. A line that is not JSON is answered by HandleCommand's own catch.)
        string[] unknown = { "{\"cmd\":\"nope\",\"x\":1}", "{\"cmd\":\"\"}", "{\"cmd\":null}", Line("Drag", Args("dx", 1, "dy", 2)) };
        for (int i = 0; i < unknown.Length; i++)
        {
            Recorder target = new Recorder();
            string line = unknown[i];
            string reply = Run(target, line);
            bool isUnknown = Code(reply) == "unknown_cmd" && !(bool)Json(reply)["ok"] && target.Log.Count == 0;
            Check("unknown " + line + " -> unknown_cmd, nothing runs (" + Joined(target.Log) + ")", isUnknown);
        }
    }

    // Checkbox A: through the production worker route, every targeting key on
    // every human tool and every mis-targeted fast click/move/scroll is the
    // contract's verdict, and no handler, indicator or lease check is reached.
    private static void CheckboxARefusalsRunNothing()
    {
        string[] targeting = { "startX", "startY", "endX", "endY", "x", "y", "hwnd", "shotWidth", "shotHeight" };
        int refused = 0;
        for (int i = 0; i < InputTools.Length; i++)
        {
            foreach (string key in targeting)
            {
                Dictionary<string, object> args = HumanArgs(InputTools[i], "mode", "human", "lease", "L");
                args[key] = 1;
                refused += RefusedThroughRouter(InputTools[i], args, new string[] { key }, new string[0]);
                // Even null: present is present.
                args[key] = null;
                refused += RefusedThroughRouter(InputTools[i], args, new string[] { key }, new string[0]);
            }
            // The same valid human shape with no targeting key still runs.
            Recorder ok = new Recorder();
            string reply = Run(ok, Line(InputTools[i], HumanArgs(InputTools[i], "mode", "human", "lease", "L")));
            Check("checkbox A: human " + InputTools[i] + " without targeting keys still reaches its handler (" + Joined(ok.Log) + ")",
                reply.StartsWith("R:") && ok.Log.Count == 2 && ok.Log[0] == "show:human");
        }
        Check("checkbox A: 108 human targeting refusals were exercised", refused == 108);

        refused = 0;
        refused += RefusedThroughRouter("click", Args("lease", "L"), new string[0], new string[] { "x", "y" });
        refused += RefusedThroughRouter("click", Args("mode", "fast", "button", "left"), new string[0], new string[] { "x", "y" });
        refused += RefusedThroughRouter("click", Args("x", 1), new string[0], new string[] { "y" });
        refused += RefusedThroughRouter("click", Args("x", null, "y", 2), new string[0], new string[] { "x" });
        refused += RefusedThroughRouter("click", Args("x", 1, "y", 2, "dx", 3, "dy", 4, "lease", "L"), new string[] { "dx", "dy" }, new string[0]);
        refused += RefusedThroughRouter("click", Args("x", 1, "y", 2, "dx", 3, "lease", "L"), new string[] { "dx" }, new string[0]);
        refused += RefusedThroughRouter("move", Args("lease", "L"), new string[0], new string[] { "x", "y" });
        refused += RefusedThroughRouter("move", Args("x", 1, "y", 2, "dx", 3, "lease", "L"), new string[] { "dx" }, new string[0]);
        refused += RefusedThroughRouter("scroll", Args("delta", 120, "dy", -3, "lease", "L"), new string[] { "dy" }, new string[0]);
        refused += RefusedThroughRouter("drag", Args("startX", 1, "startY", 2, "endX", 3, "endY", 4, "dx", 3, "lease", "L"), new string[] { "dx" }, new string[0]);
        refused += RefusedThroughRouter("drag", Args("startY", 2, "endX", 3, "endY", 4, "lease", "L"), new string[0], new string[] { "startX" });
        Check("checkbox A: 11 mis-targeted fast refusals were exercised", refused == 11);

        // Documented legacy fast payloads still reach exactly their handler.
        Recorder legacy = new Recorder();
        Check("checkbox A: legacy fast scroll with delta only is deferred", Run(legacy, Line("scroll", Args("delta", -120))) == "R:defer" && Joined(legacy.Log) == "show:fast,defer");
        legacy = new Recorder();
        Check("checkbox A: legacy fast click with hwnd/shot size is deferred", Run(legacy, Line("click", Args("x", 5, "y", 6, "hwnd", 9L, "shotWidth", 800, "shotHeight", 600, "button", "right"))) == "R:defer");
        legacy = new Recorder();
        Check("checkbox A: legacy fast drag with endpoints is the drag handler", Run(legacy, Line("drag", Args("startX", 1, "startY", 2, "endX", 3, "endY", 4, "durationMs", 900))) == "R:drag");
        legacy = new Recorder();
        Check("checkbox A: fast type with a stray dx is still fast typing", Run(legacy, Line("type", Args("text", "a", "dx", 3))) == "R:fasttype" && Joined(legacy.Log) == "show:fast,fasttype");
    }

    // One refusal through HostRouter.Run with a fresh recorder. Returns 1 when
    // the reply is the verdict with the expected lists and nothing ran.
    private static int RefusedThroughRouter(string tool, Dictionary<string, object> args, string[] forbidden, string[] missing)
    {
        Recorder target = new Recorder();
        string line = Line(tool, args);
        string reply = Run(target, line);
        Dictionary<string, object> request = PipJson.Parse(line);
        string verdict = HostModeDecision.Decide(PipJson.String(request, "cmd", ""), request).ToJson();
        // A handler reply (not JSON) means the call ran: that is the failure.
        Dictionary<string, object> json = reply.StartsWith("{", StringComparison.Ordinal) ? Json(reply) as Dictionary<string, object> : null;
        if (json == null || !json.ContainsKey("forbidden") || !json.ContainsKey("missing"))
        {
            Check("checkbox A refused " + line + " (ran instead: " + reply + ", " + Joined(target.Log) + ")", false);
            return 0;
        }
        object[] gotForbidden = (object[])json["forbidden"];
        object[] gotMissing = (object[])json["missing"];
        bool lists = gotForbidden.Length == forbidden.Length && gotMissing.Length == missing.Length;
        for (int i = 0; lists && i < forbidden.Length; i++)
        {
            lists &= Convert.ToString(gotForbidden[i]) == forbidden[i];
        }
        for (int i = 0; lists && i < missing.Length; i++)
        {
            lists &= Convert.ToString(gotMissing[i]) == missing[i];
        }
        bool pass = reply == verdict && target.Log.Count == 0 && target.Request == null && target.Line == null
            && !(bool)json["ok"] && Convert.ToString(json["code"]) == "invalid_mode_arguments" && Convert.ToString(json["tool"]) == tool && lists;
        Check("checkbox A refused " + line + " (" + Joined(target.Log) + ")", pass);
        return pass ? 1 : 0;
    }

    private static Dictionary<string, object> HumanArgs(string tool, params object[] extra)
    {
        Dictionary<string, object> args = HumanArgs(tool);
        for (int i = 0; i < extra.Length; i += 2)
        {
            args[(string)extra[i]] = extra[i + 1];
        }
        return args;
    }

    // attempt 2: through the production worker route, a coordinate that is not
    // a finite whole JSON number in range is the contract's verdict and nothing
    // runs; the documented valid payloads still reach their handler. The lines
    // are raw JSON so the host's own PipJson.Parse decides the runtime type.
    private static void BadNumbersRunNothing()
    {
        string[][] badLines = {
            new[] { "{\"cmd\":\"click\",\"x\":false,\"y\":false,\"lease\":\"L\"}", "x,y" },
            new[] { "{\"cmd\":\"click\",\"x\":true,\"y\":6,\"lease\":\"L\"}", "x" },
            new[] { "{\"cmd\":\"click\",\"x\":0.5,\"y\":6,\"lease\":\"L\"}", "x" },
            new[] { "{\"cmd\":\"click\",\"x\":5,\"y\":6.0001,\"lease\":\"L\"}", "y" },
            new[] { "{\"cmd\":\"click\",\"x\":\"5\",\"y\":\"6\",\"lease\":\"L\"}", "x,y" },
            new[] { "{\"cmd\":\"click\",\"x\":2147483648,\"y\":6,\"lease\":\"L\"}", "x" },
            new[] { "{\"cmd\":\"click\",\"x\":-2147483649,\"y\":6,\"lease\":\"L\"}", "x" },
            new[] { "{\"cmd\":\"click\",\"x\":1e30,\"y\":6,\"lease\":\"L\"}", "x" },
            new[] { "{\"cmd\":\"click\",\"x\":5,\"y\":6,\"hwnd\":0,\"lease\":\"L\"}", "hwnd" },
            new[] { "{\"cmd\":\"click\",\"x\":5,\"y\":6,\"hwnd\":\"123\",\"lease\":\"L\"}", "hwnd" },
            new[] { "{\"cmd\":\"click\",\"x\":5,\"y\":6,\"hwnd\":9,\"shotWidth\":0.5,\"lease\":\"L\"}", "shotWidth" },
            new[] { "{\"cmd\":\"click\",\"x\":5,\"y\":6,\"hwnd\":9,\"shotHeight\":false,\"lease\":\"L\"}", "shotHeight" },
            new[] { "{\"cmd\":\"click\",\"x\":5,\"y\":6,\"hwnd\":9,\"shotWidth\":2147483648,\"lease\":\"L\"}", "shotWidth" },
            new[] { "{\"cmd\":\"move\",\"x\":1.5,\"y\":6,\"lease\":\"L\"}", "x" },
            new[] { "{\"cmd\":\"move\",\"mode\":\"fast\",\"x\":5,\"y\":true,\"lease\":\"L\"}", "y" },
            new[] { "{\"cmd\":\"drag\",\"startX\":1.5,\"startY\":2,\"endX\":3,\"endY\":4,\"lease\":\"L\"}", "startX" },
            new[] { "{\"cmd\":\"drag\",\"startX\":1,\"startY\":2,\"endX\":3,\"endY\":\"4\",\"lease\":\"L\"}", "endY" },
            new[] { "{\"cmd\":\"drag\",\"startX\":2147483648,\"startY\":2,\"endX\":3,\"endY\":4,\"lease\":\"L\"}", "startX" },
            new[] { "{\"cmd\":\"scroll\",\"x\":1,\"y\":2,\"delta\":40000,\"lease\":\"L\"}", "delta" },
            new[] { "{\"cmd\":\"scroll\",\"x\":1,\"y\":2,\"delta\":32768,\"lease\":\"L\"}", "delta" },
            new[] { "{\"cmd\":\"scroll\",\"delta\":\"120\",\"lease\":\"L\"}", "delta" },
            new[] { "{\"cmd\":\"scroll\",\"x\":false,\"y\":2,\"delta\":120,\"lease\":\"L\"}", "x" },
            new[] { "{\"cmd\":\"move\",\"mode\":\"human\",\"dx\":2147483648,\"dy\":1,\"lease\":\"L\"}", "dx" },
            new[] { "{\"cmd\":\"move\",\"mode\":\"human\",\"dx\":0.5,\"dy\":1,\"lease\":\"L\"}", "dx" },
            new[] { "{\"cmd\":\"move\",\"mode\":\"human\",\"dx\":\"1\",\"dy\":true,\"lease\":\"L\"}", "dx,dy" },
            new[] { "{\"cmd\":\"drag\",\"mode\":\"human\",\"dx\":1,\"dy\":0.5,\"lease\":\"L\"}", "dy" },
            new[] { "{\"cmd\":\"scroll\",\"mode\":\"human\",\"delta\":40000,\"lease\":\"L\"}", "delta" },
            new[] { "{\"cmd\":\"scroll\",\"mode\":\"human\",\"delta\":32768,\"lease\":\"L\"}", "delta" },
            new[] { "{\"cmd\":\"scroll\",\"mode\":\"human\",\"delta\":\"-120\",\"lease\":\"L\"}", "delta" }
        };
        int refused = 0;
        foreach (string[] row in badLines)
        {
            Recorder target = new Recorder();
            string reply = Run(target, row[0]);
            Dictionary<string, object> request = PipJson.Parse(row[0]);
            string verdict = HostModeDecision.Decide(PipJson.String(request, "cmd", ""), request).ToJson();
            bool pass = reply == verdict && target.Log.Count == 0 && target.Request == null && target.Line == null
                && verdict.Contains("\"ok\":false") && verdict.Contains("\"invalid_mode_arguments\"") && verdict.Contains("\"invalid\":[");
            foreach (string key in row[1].Split(','))
            {
                pass &= verdict.Contains("\"" + key + "\"");
            }
            refused += pass ? 1 : 0;
            Check("bad number " + row[0] + " (" + (target.Log.Count == 0 ? "nothing ran" : "RAN: " + Joined(target.Log)) + ")", pass);
        }
        Check("bad numbers: all " + badLines.Length + " refusals were exercised", refused == badLines.Length);

        // Documented valid payloads still reach exactly their handler, with
        // whole decimals and both boundaries accepted.
        Recorder ok = new Recorder();
        Check("bad numbers: legacy fast click with hwnd/shot size is deferred", Run(ok, "{\"cmd\":\"click\",\"x\":5,\"y\":6,\"hwnd\":123,\"shotWidth\":800,\"shotHeight\":600,\"button\":\"right\",\"lease\":\"L\"}") == "R:defer");
        ok = new Recorder();
        Check("bad numbers: fast click x:5.0 y:-2147483648 x:2147483647 is deferred", Run(ok, "{\"cmd\":\"click\",\"x\":5.0,\"y\":-2147483648,\"lease\":\"L\"}") == "R:defer" && Run(ok, "{\"cmd\":\"click\",\"x\":2147483647,\"y\":6,\"lease\":\"L\"}") == "R:defer");
        ok = new Recorder();
        Check("bad numbers: legacy fast scroll with delta -32768 only is deferred", Run(ok, "{\"cmd\":\"scroll\",\"delta\":-32768,\"lease\":\"L\"}") == "R:defer");
        ok = new Recorder();
        Check("bad numbers: fast drag endpoints at the boundaries reach the drag handler", Run(ok, "{\"cmd\":\"drag\",\"startX\":-2147483648,\"startY\":2147483647,\"endX\":0,\"endY\":1,\"lease\":\"L\"}") == "R:drag");
        ok = new Recorder();
        Check("bad numbers: human move dx:4.0 dy:-2147483648 reaches the move", Run(ok, "{\"cmd\":\"move\",\"mode\":\"human\",\"dx\":4.0,\"dy\":-2147483648,\"lease\":\"L\"}") == "R:pointer:HumanMove" && Joined(ok.Log) == "show:human,pointer:HumanMove");
        ok = new Recorder();
        Check("bad numbers: human scroll delta 32767 reaches the scroll", Run(ok, "{\"cmd\":\"scroll\",\"mode\":\"human\",\"delta\":32767,\"lease\":\"L\"}") == "R:pointer:HumanScroll");

        // Values no JSON text can carry, given straight to the decision.
        foreach (object value in new object[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, 1e300, -1e300, 0.5, true, "5", 2147483648L, 2147483648m })
        {
            Dictionary<string, object> request = Args("cmd", "click", "x", value, "y", 6, "lease", "L");
            Recorder target = new Recorder();
            string reply = Run(target, new JavaScriptSerializer().Serialize(request));
            Check("bad number click x=" + (value is double ? ((double)value).ToString("R") : ModeContract.Describe(value)) + " (decided directly) runs nothing (" + Joined(target.Log) + ")",
                !HostModeDecision.Decide("click", request).IsValid && reply.Contains("\"invalid\":[\"x\"]") && target.Log.Count == 0);
        }
    }

    private static void FastAndObservationRoutes()
    {
        string[] defer = { Line("move", Args("x", 1, "y", 2)), Line("click", Args("x", 1, "y", 2, "button", "right")),
            Line("scroll", Args("x", 1, "y", 2, "delta", 120)), Line("key", Args("vk", 13, "ctrl", true)),
            Line("move", Args("mode", "fast", "x", 1, "y", 2)), Line("rect", Args("hwnd", 9L)), "{\"cmd\":\"window_shot\",\"hwnd\":9}" };
        for (int i = 0; i < defer.Length; i++)
        {
            Recorder target = new Recorder();
            string line = defer[i];
            string reply = Run(target, line);
            Check("fast/ui " + line + " -> deferred to the UI thread entry", reply == "R:defer" && target.Line == line);
        }
        Recorder fast = new Recorder();
        Check("fast type -> the fast typing worker", Run(fast, Line("type", Args("text", "ab"))) == "R:fasttype" && Joined(fast.Log) == "show:fast,fasttype");
        fast = new Recorder();
        Check("human type -> paced typing", Run(fast, Line("type", Args("mode", "human", "text", "ab"))) == "R:humantype" && Joined(fast.Log) == "show:human,humantype");
        fast = new Recorder();
        Check("human key -> the paced key chord", Run(fast, Line("key", Args("mode", "human", "vk", 65, "ctrl", true))) == "R:humankey" && Joined(fast.Log) == "show:human,humankey");
        string[] observe = { "status", "screenshot", "shot", "windows", "tree", "element_at", "find", "hash" };
        for (int i = 0; i < observe.Length; i++)
        {
            fast = new Recorder();
            string line = Line(observe[i], observe[i] == "shot" || observe[i] == "window_shot" ? Args("hwnd", 9L) : null);
            string reply = Run(fast, line);
            bool expected = observe[i] == "status" ? reply == "R:status" : reply == "R:observe" && fast.Line == line;
            Check(observe[i] + " -> " + (observe[i] == "status" ? "status" : "the helper, line untouched") + ", no mode shown (" + Joined(fast.Log) + ")",
                expected && !fast.Log.Exists(delegate(string entry) { return entry.StartsWith("show:"); }));
        }
        Check("window_shot is deferred and no mode is shown", Run(new Recorder(), "{\"cmd\":\"window_shot\",\"hwnd\":9}") == "R:defer");
    }

    private static void LineIsNeverRestamped()
    {
        Recorder target = new Recorder();
        string line = "{\"lease\":\"L\",\"cmd\":\"drag\",\"mode\":\"human\",\"dy\":-3,\"dx\":4}";
        Run(target, line);
        Check("human drag: the request dictionary is the parsed line (cmd, mode, dx, dy, lease), nothing added",
            target.Request.Count == 5 && Convert.ToString(target.Request["cmd"]) == "drag" && Convert.ToInt32(target.Request["dy"]) == -3);
        target = new Recorder();
        string observe = "{\"cmd\":\"tree\",\"hwnd\":12345}";
        Run(target, observe);
        Check("tree: the helper gets the line byte for byte", target.Line == observe);
    }

    // ---- W1 helper commands (element_at, find, hash) -----------------------------
    //
    // The bridge sends these as bare JSON to the host and the host hands them
    // to the helper as observations: no envelope, no reshaping, no mode. The
    // helper command cua_wait_for polls inside the bridge and never reaches the
    // host, so its name must stay unknown here.

    // Lines shaped like the bridge's (pip-mcp.cs): element_at is the direct
    // observation; find and hash are what cua_wait_for polls with. The last
    // one has its keys out of order and carries a foreign key, so "byte for
    // byte" is what is compared, not a re-serialization.
    private static readonly string[] HelperLines = {
        "{\"cmd\":\"element_at\",\"x\":120,\"y\":80}",
        "{\"cmd\":\"find\",\"text\":\"OK\",\"hwnd\":9}",
        "{\"scope\":\"window\",\"hwnd\":9,\"cmd\":\"hash\"}"
    };

    private static void HelperCommandsAreObservations()
    {
        string[] names = { "element_at", "find", "hash" };
        for (int i = 0; i < names.Length; i++)
        {
            string name = names[i];
            string line = HelperLines[i];

            // Pure route: the contract admits them without a mode and Select
            // puts them on the Observe route, with windows/tree.
            HostModeDecision decision = HostModeDecision.Decide(name, PipJson.Parse(line));
            Check(name + " is admitted by the contract as an observation (valid, no input tool, no mode)",
                decision.IsValid && !decision.IsInputTool && decision.Mode == null);
            Check(name + " selects the Observe route", HostRouter.Select(decision) == HostRoute.Observe);

            // Worker route: forwarded to the helper command channel untouched.
            Recorder target = new Recorder();
            string reply = Run(target, line);
            Check(name + ": forwarded to the helper byte for byte, no envelope, no reshaping (" + target.Line + ")",
                reply == "R:observe" && target.Line == line && Joined(target.Log) == "observe");
            Check(name + ": nothing shown and the input lane never entered (observation class)",
                !target.Log.Exists(delegate(string entry) { return entry.StartsWith("show:"); }) && target.LaneLog.Count == 0);
            // No mode was injected: the line the helper gets is the line sent.
            Check(name + ": no mode injected (the helper line has no \"mode\")", target.Line.IndexOf("\"mode\"", StringComparison.Ordinal) < 0);

            // The contract refuses a mode on an observation instead of stripping it.
            string withMode = "{\"cmd\":\"" + name + "\",\"mode\":\"fast\",\"x\":1}";
            Recorder refused = new Recorder();
            string verdict = Run(refused, withMode);
            Check(name + " with a mode: refused by the contract, not stripped, nothing runs (" + verdict + ")",
                Code(verdict) == "invalid_mode_arguments" && refused.Log.Count == 0 && refused.Line == null);

            // The real form, worker path (seamUi): IHostCommandTarget.Observe
            // hands the untouched line to AskHelper and returns the helper's
            // reply untouched.
            List<string> asked = new List<string>();
            PipForm worker = HelperForm(true, true, delegate(string sent, ref string replyOut)
            {
                asked.Add(sent);
                replyOut = "{\"ok\":true,\"result\":{\"helper\":\"said " + sent + "\"}}";
            });
            string helperReply = worker.HandleCommand(line);
            Check(name + ": the real form sends the bridge line to the helper byte for byte and returns the helper reply byte for byte",
                asked.Count == 1 && asked[0] == line && helperReply == "{\"ok\":true,\"result\":{\"helper\":\"said " + line + "\"}}");

            // Worker path without a child session or helper: the helper's own
            // failure is the host's reply, as for screenshot/shot.
            PipForm noChild = HelperForm(true, true, delegate(string sent, ref string replyOut)
            {
                replyOut = PipJson.Fail("no_child", "No separate child session.");
            });
            Check(name + ": no child session -> no_child from the helper, nothing else", Code(noChild.HandleCommand(line)) == "no_child");
            PipForm noHelper = HelperForm(true, true, delegate(string sent, ref string replyOut)
            {
                replyOut = PipJson.Fail("no_helper", "The child session helper is not running.");
            });
            Check(name + ": helper not running -> no_helper from the helper, nothing else", Code(noHelper.HandleCommand(line)) == "no_helper");

            // UI thread path on a form that is not connected. Only windows and
            // tree are exempt; these three are refused before any helper call.
            PipForm ui = HelperForm(false, false, delegate(string sent, ref string replyOut)
            {
                asked.Add("UI PATH ASKED THE HELPER: " + sent);
                replyOut = "R:observe";
            });
            string uiReply = ui.HandleCommand(line);
            Check(name + ": UI path, not connected -> not_connected, the helper is not asked (" + uiReply + ")",
                Code(uiReply) == "not_connected" && asked.Count == 1);
            Check(name + ": UI path, not connected -> the Observe refusal text",
                uiReply == PipJson.FailReason("not_connected", "Child session is not connected.", "connecting"));

            // The same refusal on the worker route when the form is not connected.
            PipForm workerOffline = HelperForm(false, true, delegate(string sent, ref string replyOut) { replyOut = "R:observe"; });
            Check(name + ": worker path, not connected -> not_connected, the helper is not asked",
                Code(workerOffline.HandleCommand(line)) == "not_connected");
        }

        // Negative: names that are not listed still fall through, including
        // wait_for, which is bridge-internal and must never reach the host.
        string[] unlisted = { "wait_for", "element", "cua_element_at", "find_hash" };
        for (int i = 0; i < unlisted.Length; i++)
        {
            string name = unlisted[i];
            string line = "{\"cmd\":\"" + name + "\",\"x\":1}";
            HostModeDecision decision = HostModeDecision.Decide(name, PipJson.Parse(line));
            Recorder target = new Recorder();
            string reply = Run(target, line);
            Check(name + ": admitted by the contract but Unknown -> unknown_cmd, nothing runs (" + Joined(target.Log) + ")",
                decision.IsValid && HostRouter.Select(decision) == HostRoute.Unknown
                && Code(reply) == "unknown_cmd" && target.Log.Count == 0 && target.Line == null);
            PipForm worker = HelperForm(true, true, delegate(string sent, ref string replyOut) { replyOut = "R:observe"; });
            Check(name + ": worker path -> unknown_cmd even when connected, the helper is not asked",
                Code(worker.HandleCommand(line)) == "unknown_cmd");
            PipForm ui = HelperForm(true, false, delegate(string sent, ref string replyOut) { replyOut = "R:observe"; });
            Check(name + ": UI path -> unknown_cmd even when connected, the helper is not asked",
                Code(ui.HandleCommand(line)) == "unknown_cmd");
        }
    }

    // An uninitialized PipForm (worker path) or a constructed, never shown one
    // (UI path): no window, no pipe.
    // `worker` sets seamUi so HandleCommand takes the worker path; without it
    // the form takes the UI-thread path (no window handle, so InvokeRequired
    // is false). `seamHelper` scripts the child helper on both, so no check
    // ever looks for a real child session.
    private static PipForm HelperForm(bool isConnected, bool worker, HelperScript helper)
    {
        // The UI-thread path cannot run on an uninitialized form (Control
        // needs its internal state for InvokeRequired), so that one is a real,
        // never shown form, as in host-boundary-test.
        bool hadCache;
        PipForm form = worker ? BareForm(out hadCache) : new PipForm();
        SetField(form, "connected", isConnected);
        FieldInfo seamUi = typeof(PipForm).GetField("seamUi", BindingFlags.NonPublic | BindingFlags.Instance);
        FieldInfo seamHelper = typeof(PipForm).GetField("seamHelper", BindingFlags.NonPublic | BindingFlags.Instance);
        if (seamUi == null || seamHelper == null)
        {
            throw new MissingFieldException("PipForm", "seamUi/seamHelper");
        }
        if (worker)
        {
            seamUi.SetValue(form, new Func<Delegate, object>(delegate(Delegate call) { return call.DynamicInvoke(); }));
        }
        // Without a script the helper seam refuses loudly: a route that reaches
        // the helper where the test expects a refusal fails instead of passing.
        seamHelper.SetValue(form, new Func<string, int, bool, bool, string>(delegate(string sent, int timeout, bool start, bool abort)
        {
            if (helper == null) return PipJson.Fail("test_error", "the helper was asked without a script: " + sent);
            string replyOut = null;
            helper(sent, ref replyOut);
            return replyOut;
        }));
        return form;
    }

    private delegate void HelperScript(string sent, ref string reply);

    // ---- status cursor ------------------------------------------------------------

    // ---- status cursor ------------------------------------------------------------

    private static void StatusCursorFromHelperReply()
    {
        object cursor = HostStatus.CursorFromHelperReply("{\"ok\":true,\"result\":{\"x\":37,\"y\":52,\"visible\":true,\"sessionId\":3,\"pid\":4}}");
        Dictionary<string, object> point = cursor as Dictionary<string, object>;
        Check("helper cursor ok and visible -> the point", point != null && Convert.ToInt32(point["x"]) == 37 && Convert.ToInt32(point["y"]) == 52);
        Check("helper cursor hidden -> null", HostStatus.CursorFromHelperReply("{\"ok\":true,\"result\":{\"x\":37,\"y\":52,\"visible\":false}}") == null);
        Check("helper cursor without visible -> null", HostStatus.CursorFromHelperReply("{\"ok\":true,\"result\":{\"x\":37,\"y\":52}}") == null);
        Check("helper cursor visible as the string \"false\" -> null", HostStatus.CursorFromHelperReply("{\"ok\":true,\"result\":{\"x\":37,\"y\":52,\"visible\":\"false\"}}") == null);
        Check("helper failure -> null", HostStatus.CursorFromHelperReply("{\"ok\":false,\"code\":\"no_helper\",\"message\":\"x\"}") == null);
        Check("helper error with a stale-looking result -> null", HostStatus.CursorFromHelperReply("{\"ok\":false,\"result\":{\"x\":37,\"y\":52,\"visible\":true}}") == null);
        Check("helper reply without result -> null", HostStatus.CursorFromHelperReply("{\"ok\":true}") == null);
        Check("helper reply with a result lacking y -> null", HostStatus.CursorFromHelperReply("{\"ok\":true,\"result\":{\"x\":37,\"visible\":true}}") == null);
        Check("helper reply with a non-numeric x -> null", HostStatus.CursorFromHelperReply("{\"ok\":true,\"result\":{\"x\":\"a\",\"y\":1,\"visible\":true}}") == null);
        Check("empty helper reply -> null", HostStatus.CursorFromHelperReply("") == null);
        Check("null helper reply -> null", HostStatus.CursorFromHelperReply(null) == null);
        Check("malformed helper reply -> null", HostStatus.CursorFromHelperReply("{\"ok\":tru") == null);
        Check("helper reply that is not an object -> null", HostStatus.CursorFromHelperReply("[1,2]") == null);
    }

    private static void StatusInfoReportsWhatWasObserved()
    {
        Dictionary<string, object> info = HostStatus.Info(true, 480, 302, 1920, 1080, true, "L", null, null);
        object cursor;
        bool has = info.TryGetValue("cursor", out cursor);
        Check("status info: a null observation is the key cursor:null (not dropped, not replaced)", has && cursor == null);
        Dictionary<string, object> seen = Args("x", 37, "y", 52);
        info = HostStatus.Info(false, 480, 302, 1920, 1080, true, null, seen, "connecting");
        Check("status info: an observed point is reported as is", ReferenceEquals(info["cursor"], seen));
        Check("status info keeps the other fields", (bool)info["running"] && !(bool)info["connected"] && !(bool)info["humanInput"]
            && Convert.ToString(info["modeModel"]) == "per-action" && Convert.ToString(info["input"]) == "IMsRdpInputSink"
            && Convert.ToInt32(info["desktopWidth"]) == 1920 && info["lease"] == null);
        Check("status info: lease passes through when connected and armed", Convert.ToString(HostStatus.Info(true, 1, 1, 1920, 1080, true, "L", null, null)["lease"]) == "L");
    }

    // The real PipForm.StatusReply on an uninitialized form (no window, no
    // handle, no pipe). If the host keeps a "last confirmed cursor" cache, it
    // is primed with (100,200) first: a failed observation must still report
    // no cursor, never that older position.
    private static void RealStatusReplyNeverRepeatsACachedCursor()
    {
        bool hadCache;
        PipForm form = BareForm(out hadCache);
        MethodInfo reply = typeof(PipForm).GetMethod("StatusReply", BindingFlags.NonPublic | BindingFlags.Instance);
        Check("PipForm.StatusReply(object) exists", reply != null);
        if (reply == null) return;
        Dictionary<string, object> result = (Dictionary<string, object>)Json((string)reply.Invoke(form, new object[] { null }))["result"];
        object cursor;
        bool has = result.TryGetValue("cursor", out cursor);
        Check("real StatusReply after a failed or hidden observation reports cursor:null (host keeps a cursor cache: " + hadCache + ", reply has " + (has ? (cursor == null ? "cursor:null" : "a stale cursor") : "no cursor key") + ")",
            has && cursor == null);
        Dictionary<string, object> seen = Args("x", 37, "y", 52);
        result = (Dictionary<string, object>)Json((string)reply.Invoke(form, new object[] { seen }))["result"];
        Dictionary<string, object> point = result["cursor"] as Dictionary<string, object>;
        Check("real StatusReply with an observed point reports that point",
            point != null && Convert.ToInt32(point["x"]) == 37 && Convert.ToInt32(point["y"]) == 52);
        FieldInfo cache = typeof(PipForm).GetField("confirmed", BindingFlags.NonPublic | BindingFlags.Instance);
        Check("the host keeps no confirmed-cursor cache a status reply could fall back to", cache == null);
    }

    private static PipForm BareForm(out bool hadCache)
    {
        PipForm form = (PipForm)FormatterServices.GetUninitializedObject(typeof(PipForm));
        FieldInfo cache = typeof(PipForm).GetField("confirmed", BindingFlags.NonPublic | BindingFlags.Instance);
        hadCache = cache != null;
        SetField(form, "connected", false);
        SetField(form, "desktopWidth", 1920);
        SetField(form, "desktopHeight", 1080);
        SetField(form, "gate", new InputGate());
        SetField(form, "cursorLock", new object());
        RdpAx rdp = (RdpAx)FormatterServices.GetUninitializedObject(typeof(RdpAx));
        SetField(rdp, "clientWidth", 480);
        SetField(rdp, "clientHeight", 302);
        SetField(form, "rdp", rdp);
        if (hadCache)
        {
            SetField(form, "confirmed", true);
            SetField(form, "confirmedX", 100);
            SetField(form, "confirmedY", 200);
        }
        return form;
    }

    private static void SetField(object target, string name, object value)
    {
        FieldInfo field = target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);
        if (field != null) field.SetValue(target, value);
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
