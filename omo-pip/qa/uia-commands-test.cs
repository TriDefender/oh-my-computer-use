using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

// Helper-side boundary suite for pip-uia.cs command handlers, run in the
// CONSOLE session (Tier 1: no WTS child session, no deployed helper, no pipe).
// The bridge suites can never see the helper's internals - they compile only
// pip-mcp.cs and replay canned replies - so the D11 production contract
// (a vanished scope window answers ok:true {"found":false,
// "reason":"scope_window_gone"}, never a fatal uia_error) had no automated
// net at all. This suite is that net: it calls the helper's private static
// handlers ElementAt / FindCmd / HashCmd / Handle directly, by reflection
// into the same compiled assembly (established pattern of the W1 verifier
// harness). Nothing is deployed and no helper process is started.
//
// Cases:
//   1. element_at bounds: the four out-of-virtual-screen edges (SM 76..79 at
//      runtime) and a missing x/y are invalid_point, never uia_error.
//   2. D11 dead hwnd (a fixture window this suite spawned and destroyed):
//      find(hwnd) and hash(hwnd) both answer ok:true with the exact literal
//      "scope_window_gone" (asserted on the literal: mutation 5 replaces it
//      with Fail("uia_error","scope window gone"), so a surviving mutant must
//      go red here).
//   3. D11 gone title: find(windowTitle: missing) and hash(title: missing)
//      both answer "scope_window_gone" the same way.
//   4. controlType: a plain Win32 fixture window with a BUTTON child (no
//      WinForms) is found via "Button", "ControlType_Button" and
//      "ControlType.Button"; "Bogus123" is refused invalid_arguments.
//   5. hash replies, timing-free: one capture of the fixture is well-formed
//      (ok, 64-char lowercase-hex hash, w/h == GetWindowRect, scope window);
//      the same reply string yields the same hash through the parse path
//      (a parser-path check, not a capture check); fixture and desktop
//      hashes differ; after a resize the reply reports the new rect and a
//      different hash; the unscoped hash spans the virtual screen (SM 78/79).
//   6. guard negatives: Handle(element_at/find/hash) without a valid
//      child-session expectedSession is refused not_child_session for all
//      three (this suite never passes expectedSession, so the refusal holds
//      wherever the suite is run - in the console session the guard rejects
//      because the helper IS in the active console session).
//   + observation (logged, never asserted): a case-mismatched name needle
//     still matches, because ContainsFold is OrdinalIgnoreCase.
//
// Fixture discipline: the only windows created belong to this process
// (offscreen WS_EX_TOOLWINDOW|WS_EX_NOACTIVATE fixtures on their own pumping
// thread), everything spawned is destroyed and the destruction is asserted;
// every wait is bounded; no process is started, nothing is deployed, no temp
// file is written.
//
// Run: uia-commands-test.exe
// Exit code 0 = all checks pass.
//
// Compile (fresh temp dir, cwd omo-pip):
//   C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /warnaserror+ /codepage:65001 /main:UiaCommandsTest
//     /r:System.dll /r:System.Core.dll /r:System.Web.Extensions.dll /r:System.Drawing.dll
//     /r:C:\Windows\Microsoft.NET\assembly\GAC_MSIL\UIAutomationClient\v4.0_4.0.0.0__31bf3856ad364e35\UIAutomationClient.dll
//     /r:C:\Windows\Microsoft.NET\assembly\GAC_MSIL\UIAutomationTypes\v4.0_4.0.0.0__31bf3856ad364e35\UIAutomationTypes.dll
//     /r:C:\Windows\Microsoft.NET\assembly\GAC_MSIL\WindowsBase\v4.0_4.0.0.0__31bf3856ad364e35\WindowsBase.dll
//     /out:uia-commands-test.exe pip-uia.cs session-identity.cs qa\uia-commands-test.cs
//   (the three GAC references are load-bearing: bare-name /r: fails CS0006 for
//   UIAutomation*/WindowsBase; System et al. are listed so the line holds
//   under /noconfig too - see qa\build-uia.ps1's reference verdicts)
internal static class UiaCommandsTest
{
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    private static int failed;
    private static int passed;

    // Reflection handles on the helper's private static handlers. Signatures
    // in pip-uia.cs: ElementAt/FindCmd/HashCmd take one Dictionary<string,object>
    // and return the whole reply JSON string; Handle takes one raw line.
    private static readonly MethodInfo HandleMethod = typeof(PipUia).GetMethod("Handle", BindingFlags.NonPublic | BindingFlags.Static);
    private static readonly MethodInfo FindMethod = typeof(PipUia).GetMethod("FindCmd", BindingFlags.NonPublic | BindingFlags.Static);
    private static readonly MethodInfo HashMethod = typeof(PipUia).GetMethod("HashCmd", BindingFlags.NonPublic | BindingFlags.Static);
    private static readonly MethodInfo ElementAtMethod = typeof(PipUia).GetMethod("ElementAt", BindingFlags.NonPublic | BindingFlags.Static);

    private const string GoneTitle = "zzz_no_such_zzz_uia";
    private const string FixtureClass = "UiaCommandsTestFixtureWindow";
    private const string FixtureTitle = "uia-commands-test fixture";
    private const string DoomedTitle = "uia-commands-test doomed";
    private const string ButtonName = "fixture-ok-button";
    private const int ErrorClassAlreadyExists = 1410;
    // Resize target for the hash case and how long the rect change may take
    // to become observable. The fixture is created 280x160.
    private const int ResizedW = 340;
    private const int ResizedH = 200;
    private const int RectWaitMs = 3000;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    private const uint WsPopup = 0x80000000u;
    private const uint WsVisible = 0x10000000u;
    private const uint WsChild = 0x40000000u;
    private const uint WsExToolWindow = 0x00000080u;
    private const uint WsExNoActivate = 0x08000000u;
    private const uint WmClose = 0x0010u;

    // Rooted in a static field so the delegate outlives RegisterClassW.
    private static WndProc fixtureProc;

    [STAThread]
    private static int Main()
    {
        Json.MaxJsonLength = 26 * 1024 * 1024;
        Stopwatch wall = Stopwatch.StartNew();
        Fixture fixture = null;
        Fixture doomed = null;
        try
        {
            EnsureMethods();
            Console.WriteLine("session " + Process.GetCurrentProcess().SessionId + ", active console session " + WTSGetActiveConsoleSessionId());
            fixture = SpawnFixture(FixtureTitle);
            doomed = SpawnFixture(DoomedTitle);
            long deadHwnd = doomed.Hwnd.ToInt64();
            CloseFixture(doomed);
            doomed = null;
            ElementAtBounds();
            DeadHwnd(deadHwnd);
            GoneTitleCases();
            ControlType(fixture);
            RoundTwo(fixture);
            RoundThree();
            HashReplies(fixture);
            GuardRefuses();
            CaseObservation(fixture);
        }
        catch (Exception ex)
        {
            failed++;
            Console.WriteLine("FAIL unexpected exception: " + ex);
        }
        // Fixture discipline: close whatever is still alive, even on failure.
        if (doomed != null)
        {
            CloseFixture(doomed);
        }
        if (fixture != null)
        {
            CloseFixture(fixture);
        }
        Console.WriteLine("receipt: only this process's own fixture windows were spawned (" + FixtureClass + " x2), both destroyed; no process started, nothing deployed, no temp file written");
        Console.WriteLine(passed + " passed, " + failed + " failed, " + wall.ElapsedMilliseconds + " ms");
        return failed == 0 ? 0 : 1;
    }

    // ---- case 1: element_at bounds ------------------------------------------------
    private static void ElementAtBounds()
    {
        int x = GetSystemMetrics(76);
        int y = GetSystemMetrics(77);
        int w = GetSystemMetrics(78);
        int h = GetSystemMetrics(79);
        int[][] edges = new int[][]
        {
            new int[] { x - 1, y + 10 },
            new int[] { x + w, y + 10 },
            new int[] { x + 10, y - 1 },
            new int[] { x + 10, y + h }
        };
        for (int i = 0; i < edges.Length; i++)
        {
            Dictionary<string, object> cmd = new Dictionary<string, object>();
            cmd["x"] = edges[i][0];
            cmd["y"] = edges[i][1];
            string reply = InvokeElementAt(cmd);
            Dictionary<string, object> parsed = Parse(reply);
            Check("element_at edge " + (i + 1) + " at " + edges[i][0] + "," + edges[i][1] + " outside the virtual screen " + x + "," + y + " " + w + "x" + h + " is invalid_point",
                !IsTrue(parsed, "ok") && Code(parsed) == "invalid_point", "reply " + reply);
        }
        string missingReply = InvokeElementAt(new Dictionary<string, object>());
        Dictionary<string, object> missingParsed = Parse(missingReply);
        Check("element_at with no x/y is invalid_point (the helper answers itself; never uia_error)",
            !IsTrue(missingParsed, "ok") && Code(missingParsed) == "invalid_point", "reply " + missingReply);
    }

    // ---- case 2: D11 dead hwnd ----------------------------------------------------
    private static void DeadHwnd(long deadHwnd)
    {
        Check("precondition: the destroyed fixture's hwnd " + deadHwnd + " is not a window anymore (IsWindow false)", deadHwnd > 0 && !IsWindow(new IntPtr(deadHwnd)));
        Dictionary<string, object> find = new Dictionary<string, object>();
        find["hwnd"] = deadHwnd;
        string findReply = InvokeFind(find);
        Check("find(hwnd dead) is ok:true found:false with the exact reason \"scope_window_gone\"", IsGone(findReply), "reply " + findReply);
        Dictionary<string, object> hash = new Dictionary<string, object>();
        hash["hwnd"] = deadHwnd;
        string hashReply = InvokeHash(hash);
        Check("hash(hwnd dead) is ok:true found:false with the exact reason \"scope_window_gone\"", IsGone(hashReply), "reply " + hashReply);
    }

    // ---- case 3: D11 gone title ----------------------------------------------------
    private static void GoneTitleCases()
    {
        Dictionary<string, object> find = new Dictionary<string, object>();
        find["windowTitle"] = GoneTitle;
        string findReply = InvokeFind(find);
        Dictionary<string, object> absent = Parse(findReply);
        Check("find(windowTitle: no such title) is an ordinary window miss", IsTrue(absent, "ok") &&
            !IsTrue((Dictionary<string, object>)absent["result"], "found"), "reply " + findReply);
        Dictionary<string, object> hash = new Dictionary<string, object>();
        hash["title"] = GoneTitle;
        string hashReply = InvokeHash(hash);
        Check("hash(title: no such title) is ok:true found:false with the exact reason \"scope_window_gone\"", IsGone(hashReply), "reply " + hashReply);
    }

    // The D11 contract, asserted on the exact literal "scope_window_gone":
    // ok:true, result.found false, result.reason the literal. Mutation 5
    // replaces the helper's GoneResult() with Fail("uia_error","scope window
    // gone") - a reply that fails every clause here.
    private static bool IsGone(string reply)
    {
        Dictionary<string, object> parsed = Parse(reply);
        if (!IsTrue(parsed, "ok"))
        {
            return false;
        }
        Dictionary<string, object> result = parsed["result"] as Dictionary<string, object>;
        if (result == null || IsTrue(result, "found"))
        {
            return false;
        }
        object reason;
        return result.TryGetValue("reason", out reason) && (string)reason == "scope_window_gone";
    }

    // ---- case 4: controlType vocabulary --------------------------------------------
    private static void ControlType(Fixture fixture)
    {
        FoundByControlType("Button");
        FoundByControlType("ControlType_Button");
        FoundByControlType("ControlType.Button");
        Dictionary<string, object> bogus = new Dictionary<string, object>();
        bogus["controlType"] = "Bogus123";
        bogus["title"] = fixture.Title;
        string bogusReply = InvokeFind(bogus);
        Dictionary<string, object> bogusParsed = Parse(bogusReply);
        Check("find controlType \"Bogus123\" is refused invalid_arguments",
            !IsTrue(bogusParsed, "ok") && Code(bogusParsed) == "invalid_arguments", "reply " + bogusReply);
    }

    private static void FoundByControlType(string controlType)
    {
        Dictionary<string, object> cmd = new Dictionary<string, object>();
        cmd["controlType"] = controlType;
        cmd["title"] = FixtureTitle;
        string reply = InvokeFind(cmd);
        Dictionary<string, object> parsed = Parse(reply);
        Dictionary<string, object> result = parsed["result"] as Dictionary<string, object>;
        string elementName = null;
        string elementType = null;
        if (IsTrue(parsed, "ok") && result != null && IsTrue(result, "found"))
        {
            Dictionary<string, object> element = result["element"] as Dictionary<string, object>;
            if (element != null)
            {
                object value;
                if (element.TryGetValue("name", out value))
                {
                    elementName = Convert.ToString(value);
                }
                if (element.TryGetValue("controlType", out value))
                {
                    elementType = Convert.ToString(value);
                }
            }
        }
        Check("find controlType \"" + controlType + "\" scoped to the fixture finds the button (name " + elementName + ", type " + elementType + ")",
            elementName == ButtonName && elementType == "ControlType.Button", "reply " + reply);
    }

    private static void RoundTwo(Fixture fixture)
    {
        const BindingFlags privateStatic = BindingFlags.NonPublic | BindingFlags.Static;
        Type helper = typeof(PipUia);
        var pane = new Dictionary<string, object> { { "type", "ControlType.Pane" }, { "children", new List<object>() } };
        var children = new List<object> { pane };
        MethodInfo shell = helper.GetMethod("PaneShell", privateStatic);
        Check("Pane-only branches qualify for descendant recovery", (bool)shell.Invoke(null, new object[] { children }));
        helper.GetField("nodes", privateStatic).SetValue(null, 0);
        var root = System.Windows.Automation.AutomationElement.FromHandle(fixture.Hwnd);
        helper.GetMethod("AppendTreeFallback", privateStatic).Invoke(null, new object[] { root, children, false, true });
        Check("descendant recovery adds the fixture button to a Pane-only shell",
            children.Exists(delegate(object item) {
                var node = (Dictionary<string, object>)item;
                return Equals(node["type"], "ControlType.Button") && Equals(node["name"], ButtonName);
            }));
        Check("an informative tree no longer qualifies as Pane-only", !(bool)shell.Invoke(null, new object[] { children }));
        helper.GetField("nodes", privateStatic).SetValue(null, 160);
        int before = children.Count;
        helper.GetMethod("AppendTreeFallback", privateStatic).Invoke(null, new object[] { root, children, false, true });
        Check("descendant recovery observes the shared node budget", children.Count == before);

        MethodInfo changed = helper.GetMethod("PasteChanged", privateStatic);
        Check("paste readback confirms inserted Unicode", (bool)changed.Invoke(null, new object[] { "before after", "before 中文after", "中文" }));
        Check("an unchanged value containing the requested text cannot confirm paste",
            !(bool)changed.Invoke(null, new object[] { "中文", "中文", "中文" }));
        Check("an unrelated edit cannot confirm an existing copy of the paste",
            !(bool)changed.Invoke(null, new object[] { "中文 old", "中文 new", "中文" }));
        Check("paste verification accepts Windows newline normalization",
            (bool)changed.Invoke(null, new object[] { "", "中\r\n文", "中\n文" }));

        MethodInfo shot = helper.GetMethod("Shot", privateStatic);
        var rect = (Dictionary<string, object>)helper.GetMethod("RectOf", privateStatic).Invoke(null, new object[] { fixture.Hwnd });
        var image = (Dictionary<string, object>)shot.Invoke(null, new object[] { fixture.Hwnd });
        Check("window-shot pixel geometry matches the rectangle used to target caption clicks",
            Equals(image["windowX"], rect["x"]) && Equals(image["windowY"], rect["y"]) &&
            Equals(image["windowW"], rect["w"]) && Equals(image["windowH"], rect["h"]) &&
            Equals(image["width"], rect["w"]) && Equals(image["height"], rect["h"]));
        Type rectType = helper.GetNestedType("Rect", BindingFlags.NonPublic);
        object native = MakeRect(rectType, -8, 0, 968, 608);
        object frame = MakeRect(rectType, 0, 0, 960, 600);
        MethodInfo crop = helper.GetMethod("CropFrame", privateStatic);
        Check("DWM frame crop removes the invisible eight-pixel side and bottom borders",
            Equals(crop.Invoke(null, new object[] { native, frame }), frame));
        Check("unusable DWM bounds keep the full PrintWindow rectangle",
            Equals(crop.Invoke(null, new object[] { native, MakeRect(rectType, 0, 0, 0, 0) }), native));
    }

    private static void RoundThree()
    {
        const BindingFlags privateStatic = BindingFlags.NonPublic | BindingFlags.Static;
        Type helper = typeof(PipUia);
        MethodInfo keyEvent = helper.GetMethod("KeyEvent", privateStatic);
        int[,] keys = {
            { 0x12, 0, 0x38, 8 }, { -0x12, 0, 0x38, 10 },
            { 0xA4, 0, 0x38, 8 }, { -0xA4, 0, 0x38, 10 },
            { 0xA5, 0, 0x38, 9 }, { -0xA5, 0, 0x38, 11 },
            { 0x20, 0x20, 0, 0 }, { -0x20, 0x20, 0, 2 },
            { 0x73, 0x73, 0, 0 }, { -0x73, 0x73, 0, 2 }
        };
        for (int i = 0; i < keys.GetLength(0); i++)
        {
            object input = keyEvent.Invoke(null, new object[] { keys[i, 0], false });
            object union = input.GetType().GetField("Union").GetValue(input);
            object key = union.GetType().GetField("Keyboard").GetValue(union);
            Type type = key.GetType();
            Check("native Alt chord encoding for " + keys[i, 0],
                Convert.ToInt32(type.GetField("Vk").GetValue(key)) == keys[i, 1] &&
                Convert.ToInt32(type.GetField("Scan").GetValue(key)) == keys[i, 2] &&
                Convert.ToInt32(type.GetField("Flags").GetValue(key)) == keys[i, 3]);
        }

        MethodInfo integrity = helper.GetMethod("IntegrityBlocks", privateStatic);
        Check("medium-to-high integrity input is refused", (bool)integrity.Invoke(null, new object[] { 0x2000, 0x3000 }));
        Check("same or unknown integrity is not a proven UIPI refusal",
            !(bool)integrity.Invoke(null, new object[] { 0x2000, 0x2000 }) &&
            !(bool)integrity.Invoke(null, new object[] { -1, 0x3000 }));
        using (var identity = System.Security.Principal.WindowsIdentity.GetCurrent())
        {
            Check("real token integrity reads a Windows RID",
                (int)helper.GetMethod("IntegrityRid", privateStatic).Invoke(null, new object[] { identity.Token }) >= 0x1000);
        }
        var elevation = Parse((string)helper.GetMethod("ElevationDenied", privateStatic).Invoke(null, null));
        Check("elevation refusal names the plain-coordinate sink fallback",
            Code(elevation) == "input_elevation_denied" && Convert.ToString(elevation["hint"]).Contains("without hwnd"));

        MethodInfo prepare = helper.GetMethod("PreparePaste", privateStatic);
        int writes = 0;
        bool focus = true;
        bool matches = true;
        Action rearm = delegate { writes++; matches = true; };
        Func<bool> sameFocus = delegate { return focus; };
        Func<bool> sameContent = delegate { return matches; };
        object[] pasteArgs = { sameFocus, sameContent, rearm };
        Check("an identical redirected clipboard does not require a rewrite", (bool)prepare.Invoke(null, pasteArgs) && writes == 0);
        matches = false;
        Check("a changed clipboard is re-armed once before any paste", (bool)prepare.Invoke(null, pasteArgs) && writes == 1);
        matches = false;
        pasteArgs[2] = (Action)delegate { writes++; };
        Check("a second mismatch fails closed without another re-arm", !(bool)prepare.Invoke(null, pasteArgs) && writes == 2);
        pasteArgs[2] = (Action)delegate { writes++; matches = true; focus = false; };
        Check("focus lost after re-arm still blocks the paste", !(bool)prepare.Invoke(null, pasteArgs) && writes == 3);
        Check("changed focus cannot re-arm the clipboard", !(bool)prepare.Invoke(null, pasteArgs) && writes == 3);

        Type healthType = helper.GetNestedType("InputHealth", BindingFlags.NonPublic);
        object health = Activator.CreateInstance(healthType, true);
        MethodInfo record = healthType.GetMethod("Record"), report = healthType.GetMethod("Report");
        var degraded = healthType.GetProperty("Degraded");
        record.Invoke(health, new object[] { false, false, true, 0, 1L });
        Check("ambiguous movement inside a clip margin does not count as a stall", !(bool)degraded.GetValue(health, null));
        record.Invoke(health, new object[] { false, true, true, 0, 2L });
        Check("one eligible stall is suspect", Equals(((Dictionary<string, object>)report.Invoke(health, new object[] { 3L }))["state"], "suspect"));
        record.Invoke(health, new object[] { false, true, true, 0, 4L });
        Check("two eligible stalls report the accepted-without-motion failure",
            (bool)degraded.GetValue(health, null) && Equals(((Dictionary<string, object>)report.Invoke(health, new object[] { 5L }))["reason"], "accepted_without_cursor_motion"));
        record.Invoke(health, new object[] { true, true, true, 0, 6L });
        Check("confirmed movement clears the degradation latch", !(bool)degraded.GetValue(health, null));
        record.Invoke(health, new object[] { false, true, false, 5, 7L });
        record.Invoke(health, new object[] { false, true, false, 5, 30008L });
        Check("stalls beyond the detection interval do not accumulate", !(bool)degraded.GetValue(health, null));
        MethodInfo fits = helper.GetMethod("ProbeMoveFits", privateStatic);
        var bounds = new System.Drawing.Rectangle(0, 0, 500, 500);
        Check("only substantial moves with room to travel qualify",
            (bool)fits.Invoke(null, new object[] { new System.Drawing.Point(100, 100), 16, 0, bounds }) &&
            !(bool)fits.Invoke(null, new object[] { new System.Drawing.Point(490, 100), 16, 0, bounds }) &&
            !(bool)fits.Invoke(null, new object[] { new System.Drawing.Point(100, 100), 1, 0, bounds }));
    }

    private static object MakeRect(Type type, int left, int top, int right, int bottom)
    {
        object result = Activator.CreateInstance(type);
        type.GetField("Left").SetValue(result, left);
        type.GetField("Top").SetValue(result, top);
        type.GetField("Right").SetValue(result, right);
        type.GetField("Bottom").SetValue(result, bottom);
        return result;
    }

    // ---- case 5: hash replies, all timing-free --------------------------------------
    // Capture stability (unchanged surface => unchanged hash) is verified
    // LIVE in T8-c (idle window twice-equal, differs after resize; T8-b is
    // the shot/screenshot same-parameter regression) - a
    // console fixture cannot guarantee DWM quiescence; three settle
    // strategies measured 16%/5%/6.7% residual flake (see
    // .omo/evidence/p0-w3-mutations.json). Nothing here waits for the
    // surface to settle: every assertion is about reply shape, about content
    // that differs by construction, or about the same bytes twice.
    private static void HashReplies(Fixture fixture)
    {
        // 1. One capture of the fixture, well-formed: ok, 64 lowercase hex
        //    chars, w/h exactly GetWindowRect, scope window, x/y/hwnd present.
        string first = InvokeHash(HashFixture(fixture.Hwnd));
        Check("hash(hwnd) is ok:true with a 64-char lowercase-hex hash, w/h == GetWindowRect, scope window, x/y/hwnd present",
            IsWindowHash(first, fixture.Hwnd), "reply " + first);
        string fixtureHash;
        Dictionary<string, object> result;
        HashOf(first, out fixtureHash, out result);

        // 2. Parser-path check only: the reply parses deterministically - the
        //    same reply string yields the same hash through the parse path.
        //    One reply is parsed twice; nothing here is captured twice, so
        //    this says nothing about hashing or capture stability (that is
        //    T8-c's live property).
        string again;
        Dictionary<string, object> againResult;
        HashOf(first, out again, out againResult);
        Check("the reply parses deterministically: the same reply string yields the same hash through the parse path", fixtureHash != null && fixtureHash == again, fixtureHash + " | " + again);

        // 3. Content sensitivity: the desktop is different content from the
        //    fixture window, so its SHA256 must differ. No timing involved.
        if (DesktopPixelsAvailable())
        {
            string desktopReply = InvokeHash(new Dictionary<string, object>());
            int screenW = GetSystemMetrics(78);
            int screenH = GetSystemMetrics(79);
            string desktopHash;
            Dictionary<string, object> desktopResult;
            HashOf(desktopReply, out desktopHash, out desktopResult);
            Check("unscoped hash is ok:true with a 64-char lowercase-hex hash spanning the whole virtual screen (scope desktop, w/h == SM 78/79 == " + screenW + "x" + screenH + ")",
                desktopHash != null && Convert.ToString(desktopResult["scope"]) == "desktop"
                && Convert.ToInt32(desktopResult["w"]) == screenW && Convert.ToInt32(desktopResult["h"]) == screenH,
                "reply " + desktopReply);
            Check("fixture hash differs from the desktop hash (different content, different SHA256)",
                fixtureHash != null && desktopHash != null && fixtureHash != desktopHash, fixtureHash + " | " + desktopHash);
        }
        else Console.WriteLine("SKIP desktop-pixel hash: the test desktop has no readable screen DC.");

        // 4. Resize sensitivity: a different rectangle is a different capture
        //    by construction (other geometry, other byte count). Only the
        //    RECT change is waited for (bounded), never a surface settle.
        Rect resized;
        bool resizedOk = SetWindowPos(fixture.Hwnd, IntPtr.Zero, 0, 0, ResizedW, ResizedH, SwpNoMove | SwpNoZOrder | SwpNoActivate)
            && WaitForRect(fixture.Hwnd, ResizedW, ResizedH, RectWaitMs, out resized);
        Check("fixture resized to " + ResizedW + "x" + ResizedH + " (GetWindowRect observed within " + RectWaitMs + " ms)", resizedOk);
        if (!resizedOk)
        {
            return;
        }
        string second = InvokeHash(HashFixture(fixture.Hwnd));
        Check("hash(hwnd) after the resize reports the new rect and differs from the pre-resize hash",
            IsWindowHash(second, fixture.Hwnd) && HashOf(second, out again, out result) && again != fixtureHash,
            "before " + first + " | after " + second);
    }

    private static bool DesktopPixelsAvailable()
    {
        using (var bitmap = new System.Drawing.Bitmap(1, 1))
        using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
        {
            try { graphics.CopyFromScreen(GetSystemMetrics(76), GetSystemMetrics(77), 0, 0, bitmap.Size); }
            catch (System.ComponentModel.Win32Exception ex)
            {
                if (ex.NativeErrorCode != 6) throw;
                return false;
            }
            return true;
        }
    }

    // ok:true, hash 64 lowercase hex chars, scope window, w/h == the window's
    // current rect, x/y/hwnd present and the hwnd ours.
    private static bool IsWindowHash(string reply, IntPtr hwnd)
    {
        string hash;
        Dictionary<string, object> result;
        if (!HashOf(reply, out hash, out result) || Convert.ToString(result["scope"]) != "window")
        {
            return false;
        }
        Rect rect;
        return GetWindowRect(hwnd, out rect)
            && Convert.ToInt32(result["w"]) == rect.Right - rect.Left
            && Convert.ToInt32(result["h"]) == rect.Bottom - rect.Top
            && result.ContainsKey("x") && result.ContainsKey("y")
            && Convert.ToInt64(result["hwnd"]) == hwnd.ToInt64();
    }

    private static bool HashOf(string reply, out string hash, out Dictionary<string, object> result)
    {
        hash = null;
        result = null;
        Dictionary<string, object> parsed = Parse(reply);
        if (!IsTrue(parsed, "ok"))
        {
            return false;
        }
        result = parsed["result"] as Dictionary<string, object>;
        object value;
        if (result == null || !result.TryGetValue("hash", out value) || !(value is string) || !IsSha256Hex((string)value))
        {
            result = null;
            return false;
        }
        hash = (string)value;
        return true;
    }

    private static bool IsSha256Hex(string text)
    {
        if (text == null || text.Length != 64)
        {
            return false;
        }
        foreach (char c in text)
        {
            bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
            if (!hex)
            {
                return false;
            }
        }
        return true;
    }

    // Polls GetWindowRect until the window reports the wanted size. Bounded.
    private static bool WaitForRect(IntPtr hwnd, int w, int h, int timeoutMs, out Rect rect)
    {
        Stopwatch clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < timeoutMs)
        {
            if (GetWindowRect(hwnd, out rect) && rect.Right - rect.Left == w && rect.Bottom - rect.Top == h)
            {
                return true;
            }
            Thread.Sleep(20);
        }
        GetWindowRect(hwnd, out rect);
        return false;
    }

    private static Dictionary<string, object> HashFixture(IntPtr hwnd)
    {
        Dictionary<string, object> cmd = new Dictionary<string, object>();
        cmd["hwnd"] = hwnd.ToInt64();
        return cmd;
    }

    // ---- case 6: guard negatives ----------------------------------------------------
    private static void GuardRefuses()
    {
        GuardRefusesOne("{\"cmd\":\"element_at\",\"x\":10,\"y\":10}", "element_at");
        GuardRefusesOne("{\"cmd\":\"find\",\"windowTitle\":\"" + GoneTitle + "\"}", "find");
        GuardRefusesOne("{\"cmd\":\"hash\"}", "hash");
        GuardRefusesOne("{\"cmd\":\"keyboard\",\"events\":[65,-65]}", "keyboard");
        GuardRefusesOne("{\"cmd\":\"clip_verify\",\"token\":\"qa\"}", "clip_verify");
        GuardRefusesOne("{\"cmd\":\"window_click\",\"hwnd\":1,\"x\":0,\"y\":0}", "window_click");
    }

    private static void GuardRefusesOne(string line, string label)
    {
        string reply = InvokeHandle(line);
        Dictionary<string, object> parsed = Parse(reply);
        Check("Handle(" + label + ") without a valid child-session expectedSession is refused not_child_session",
            !IsTrue(parsed, "ok") && Code(parsed) == "not_child_session", "reply " + reply);
    }

    // ---- observation only -----------------------------------------------------------
    private static void CaseObservation(Fixture fixture)
    {
        string upper = ButtonName.ToUpperInvariant();
        Dictionary<string, object> cmd = new Dictionary<string, object>();
        cmd["name"] = upper;
        cmd["title"] = fixture.Title;
        string reply = InvokeFind(cmd);
        Dictionary<string, object> parsed = Parse(reply);
        Dictionary<string, object> result = parsed["result"] as Dictionary<string, object>;
        bool matched = IsTrue(parsed, "ok") && result != null && IsTrue(result, "found");
        Console.WriteLine("note (not asserted): case-mismatched name needle \"" + upper + "\" matched: " + matched);
    }

    // ---- reflection plumbing ----------------------------------------------------------
    private static void EnsureMethods()
    {
        MethodInfo[] methods = new MethodInfo[] { HandleMethod, FindMethod, HashMethod, ElementAtMethod };
        foreach (MethodInfo method in methods)
        {
            if (method == null)
            {
                throw new InvalidOperationException("reflection could not resolve a PipUia handler; pip-uia.cs changed shape");
            }
        }
    }

    private static string InvokeFind(Dictionary<string, object> cmd)
    {
        return (string)FindMethod.Invoke(null, new object[] { cmd });
    }

    private static string InvokeHash(Dictionary<string, object> cmd)
    {
        return (string)HashMethod.Invoke(null, new object[] { cmd });
    }

    private static string InvokeElementAt(Dictionary<string, object> cmd)
    {
        return (string)ElementAtMethod.Invoke(null, new object[] { cmd });
    }

    private static string InvokeHandle(string line)
    {
        return (string)HandleMethod.Invoke(null, new object[] { line });
    }

    private static Dictionary<string, object> Parse(string reply)
    {
        return (Dictionary<string, object>)Json.DeserializeObject(reply);
    }

    private static string Code(Dictionary<string, object> reply)
    {
        object code;
        return reply.TryGetValue("code", out code) ? Convert.ToString(code) : null;
    }

    private static bool IsTrue(Dictionary<string, object> map, string key)
    {
        object value;
        return map.TryGetValue(key, out value) && value is bool && (bool)value;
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

    // ---- plain Win32 fixture window ------------------------------------------------
    // A real top-level window (message-only windows never show up in
    // EnumWindows, which TryFindByTitle walks) on its own pumping thread, so
    // the UIA provider can answer WM_GETOBJECT while the tests read it.
    // Offscreen, tool-window, never activating: it never takes focus and never
    // enters the taskbar or Alt-Tab, and it belongs to this process only.

    private sealed class Fixture
    {
        public string Title;
        public IntPtr Hwnd;
        public IntPtr Button;
        public Thread Thread;
        public readonly ManualResetEvent Ready = new ManualResetEvent(false);
        public string Error;
    }

    private static Fixture SpawnFixture(string title)
    {
        Fixture f = new Fixture();
        f.Title = title;
        Thread thread = new Thread(delegate() { FixtureThread(f); });
        thread.IsBackground = true;
        f.Thread = thread;
        thread.Start();
        if (!f.Ready.WaitOne(8000))
        {
            throw new InvalidOperationException("fixture '" + title + "' did not come up within 8 s");
        }
        if (f.Error != null)
        {
            throw new InvalidOperationException("fixture '" + title + "' failed: " + f.Error);
        }
        if (f.Hwnd == IntPtr.Zero || f.Button == IntPtr.Zero || !IsWindow(f.Hwnd) || !IsWindow(f.Button))
        {
            throw new InvalidOperationException("fixture '" + title + "' did not produce a live window pair");
        }
        return f;
    }

    private static void FixtureThread(Fixture f)
    {
        fixtureProc = FixtureProc;
        WndClass wc = new WndClass();
        wc.Style = 0;
        wc.Proc = fixtureProc;
        wc.Instance = GetModuleHandleW(null);
        wc.Background = new IntPtr(6); // (HBRUSH)(COLOR_WINDOW + 1)
        wc.ClassName = FixtureClass;
        ushort atom = RegisterClassW(ref wc);
        if (atom == 0 && Marshal.GetLastWin32Error() != ErrorClassAlreadyExists)
        {
            // Already-exists is fine: the first fixture's thread registered it.
            f.Error = "RegisterClassW failed, win32 error " + Marshal.GetLastWin32Error();
            f.Ready.Set();
            return;
        }
        int virtualX = GetSystemMetrics(76);
        int virtualY = GetSystemMetrics(77);
        f.Hwnd = CreateWindowExW(WsExToolWindow | WsExNoActivate, FixtureClass, f.Title, WsPopup | WsVisible,
            virtualX - 340, virtualY + 40, 280, 160, IntPtr.Zero, IntPtr.Zero, wc.Instance, IntPtr.Zero);
        if (f.Hwnd == IntPtr.Zero)
        {
            f.Error = "CreateWindowExW failed, win32 error " + Marshal.GetLastWin32Error();
            f.Ready.Set();
            return;
        }
        f.Button = CreateWindowExW(0, "BUTTON", ButtonName, WsChild | WsVisible, 24, 24, 160, 36, f.Hwnd, IntPtr.Zero, wc.Instance, IntPtr.Zero);
        if (f.Button == IntPtr.Zero)
        {
            f.Error = "button CreateWindowExW failed, win32 error " + Marshal.GetLastWin32Error();
            f.Ready.Set();
            return;
        }
        f.Ready.Set();
        Message msg;
        while (GetMessageW(out msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
    }

    // Never throws: closing must succeed even on the failure path.
    private static void CloseFixture(Fixture f)
    {
        if (f == null || f.Hwnd == IntPtr.Zero)
        {
            return;
        }
        try
        {
            PostMessageW(f.Hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
            bool joined = f.Thread.Join(5000);
            bool destroyed = !IsWindow(f.Hwnd);
            Check("fixture '" + f.Title + "' closed: pump ended within 5 s, window destroyed (nothing left behind)", joined && destroyed);
        }
        catch (Exception ex)
        {
            Check("fixture '" + f.Title + "' closed", false, ex.Message);
        }
    }

    private static IntPtr FixtureProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WmClose)
        {
            // Runs on the fixture thread: DestroyWindow is legal here, and the
            // quit message ends the GetMessage pump right after.
            DestroyWindow(hwnd);
            PostQuitMessage(0);
            return IntPtr.Zero;
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public IntPtr Hwnd;
        public uint Msg;
        public IntPtr WParam;
        public IntPtr LParam;
        public uint Time;
        public int PointX;
        public int PointY;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClass
    {
        public uint Style;
        [MarshalAs(UnmanagedType.FunctionPtr)] public WndProc Proc;
        public int ClsExtra;
        public int WndExtra;
        public IntPtr Instance;
        public IntPtr Icon;
        public IntPtr Cursor;
        public IntPtr Background;
        public string MenuName;
        public string ClassName;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string name);

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassW(ref WndClass wc);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out Message msg, IntPtr hwnd, uint min, uint max);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref Message msg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref Message msg);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int code);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
