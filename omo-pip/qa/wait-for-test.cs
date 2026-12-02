using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

// Run: wait-for-test.exe
// Exit code 0 = all checks pass.
//
// cua_wait_for's polling loop against replies that CHANGE between polls. The
// bridge is driven in memory (PipMcp.Run) against a fake pipe host inside this
// process that owns a GUID pipe name (never the production "omo-pip") and
// answers from a reply QUEUE: the next queued reply while one is left, then the
// last one again. That is what the single constant reply of the fake host in
// mcp-boundary-test.cs cannot say: found:false then found:true, two transient
// rounds then success, a hash that changes once and then settles. The
// single-reply cases (validation, wire shapes per kind, scope_window_gone,
// three fatal codes beyond the first, found:true without a match object) are
// asserted there, not here; the loop-body range and one fatal code are
// asserted in both with the same expectations.
//
// Compile (temp dir):
//   csc /nologo /warnaserror+ /codepage:65001 /main:WaitForTest /r:System.Web.Extensions.dll /r:System.Core.dll
//       /out:wait-for-test.exe pip-mcp.cs mode-contract.cs qa\wait-for-test.cs
internal static class WaitForTest
{
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    private static int failed;
    private static int passed;
    private static QueueHost host;

    private const string Miss = "{\"ok\":true,\"result\":{\"found\":false}}";
    private const string Found = "{\"ok\":true,\"result\":{\"found\":true,\"window\":{\"hwnd\":7,\"title\":\"T\",\"class\":\"C\",\"x\":1,\"y\":2,\"w\":3,\"h\":4}}}";
    private const string Busy = "{\"ok\":false,\"code\":\"helper_unavailable\",\"message\":\"helper busy\"}";
    private const string Gone = "{\"ok\":false,\"code\":\"not_child_session\",\"message\":\"no child session\"}";

    private static int Main()
    {
        Json.MaxJsonLength = PipMcp.MaxReplyChars + 1024 * 1024;
        Stopwatch wall = Stopwatch.StartNew();
        using (host = new QueueHost(Guid.NewGuid().ToString("D")))
        {
            PipMcp.PipName = host.Name;
            try
            {
                AppearsOnTheSecondPoll();
                LoopBody();
                AbsentBothBranches();
                Transient();
                StableScreen();
                FatalAtOnce();
                CheckBeforeFirstPoll();
            }
            catch (Exception ex)
            {
                failed++;
                Console.WriteLine("FAIL unexpected exception: " + ex);
            }
        }
        int waitLines = 0;
        foreach (string line in host.AllLines())
        {
            waitLines += line.Contains("wait_for") ? 1 : 0;
        }
        Check("no pipe line of the whole run contains wait_for (" + host.AllLines().Length + " lines)", waitLines == 0 && host.AllLines().Length > 0);
        Console.WriteLine(passed + " passed, " + failed + " failed, " + wall.ElapsedMilliseconds + " ms");
        return failed == 0 ? 0 : 1;
    }

    private static string Call(string argsJson)
    {
        StringBuilder output = new StringBuilder();
        using (StringReader input = new StringReader("{\"jsonrpc\":\"2.0\",\"id\":21,\"method\":\"tools/call\",\"params\":{\"name\":\"cua_wait_for\",\"arguments\":" + argsJson + "}}\n"))
        using (StringWriter sink = new StringWriter(output))
        {
            PipMcp.Run(input, sink);
        }
        return output.ToString().TrimEnd('\r', '\n');
    }

    // The text block of one reply, parsed. A satisfied or timed-out wait is {ok:true,result:{...}}; a fatal one is flat {ok:false,code,...}.
    private static Dictionary<string, object> Payload(string whole)
    {
        Dictionary<string, object> root = (Dictionary<string, object>)Json.DeserializeObject(whole);
        object result;
        if (root == null || !root.TryGetValue("result", out result))
        {
            throw new Exception("no result: " + whole);
        }
        Dictionary<string, object> block = (Dictionary<string, object>)result;
        object[] content = (object[])block["content"];
        if (content.Length != 1 || (string)((Dictionary<string, object>)content[0])["type"] != "text")
        {
            throw new Exception("not exactly one text block: " + whole);
        }
        return new Dictionary<string, object> { { "isError", block["isError"] }, { "text", ((Dictionary<string, object>)content[0])["text"] } };
    }

    private static Dictionary<string, object> Detail(Dictionary<string, object> payload)
    {
        Dictionary<string, object> parsed = (Dictionary<string, object>)Json.DeserializeObject((string)payload["text"]);
        object nested;
        return parsed.TryGetValue("result", out nested) ? (Dictionary<string, object>)nested : parsed;
    }

    private static int Int(Dictionary<string, object> map, string key)
    {
        return Convert.ToInt32(map[key]);
    }

    // One wait against a reply queue: polls inside [min,max], exactly one pipe connection per poll.
    private static Dictionary<string, object> Wait(string label, string[] replies, string argsJson, int min, int max)
    {
        host.Enqueue(replies);
        Dictionary<string, object> payload = Payload(Call(argsJson));
        Dictionary<string, object> detail = Detail(payload);
        int polls = Int(detail, "polls");
        bool pass = polls >= min && polls <= max && host.Count == polls && detail.ContainsKey("slowPolls") && detail.ContainsKey("elapsedMs");
        if (!pass)
        {
            Console.WriteLine("   got: " + payload["text"] + " connections " + host.Count);
        }
        Check(label + ": polls in " + min + ".." + max + " (got " + polls + "), one connection per poll", pass);
        return payload;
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

    private static bool Satisfied(Dictionary<string, object> payload, bool expected, bool error)
    {
        Dictionary<string, object> parsed = (Dictionary<string, object>)Json.DeserializeObject((string)payload["text"]);
        Dictionary<string, object> detail = Detail(payload);
        return (bool)payload["isError"] == error && (bool)parsed["ok"] == !error && (bool)detail["satisfied"] == expected;
    }

    private static Dictionary<string, object> Match(Dictionary<string, object> payload)
    {
        return (Dictionary<string, object>)Detail(payload)["match"];
    }

    private static void AppearsOnTheSecondPoll()
    {
        // The first poll misses, the second one finds: satisfied with the host's window object intact.
        Dictionary<string, object> payload = Wait("window appears on poll 2", new string[] { Miss, Found }, "{\"kind\":\"window\",\"title\":\"T\",\"timeoutMs\":400,\"pollMs\":100}", 2, 2);
        Check("window appears on poll 2: satisfied, isError false, ok true", Satisfied(payload, true, false));
        Dictionary<string, object> match = Match(payload);
        Check("window appears on poll 2: match is the found window (hwnd 7, title T, class C)", Int(match, "hwnd") == 7 && (string)match["title"] == "T" && (string)match["class"] == "C" && Int(match, "w") == 3);
        string[] lines = host.Lines();
        Check("window appears on poll 2: both wire lines are exactly {\"cmd\":\"find\",\"windowTitle\":\"T\"}", lines.Length == 2 && lines[0] == "{\"cmd\":\"find\",\"windowTitle\":\"T\"}" && lines[1] == lines[0]);
        Check("window appears on poll 2: no slow polls", Int(Detail(payload), "slowPolls") == 0);
        // A miss, then a text hit scoped by hwnd: the scope travels on every line.
        payload = Wait("text appears on poll 2 with hwnd scope", new string[] { Miss, "{\"ok\":true,\"result\":{\"found\":true,\"element\":{\"name\":\"Ready\",\"controlType\":\"Text\"}}}" }, "{\"kind\":\"text\",\"text\":\"Ready\",\"hwnd\":7,\"timeoutMs\":400,\"pollMs\":100}", 2, 2);
        Check("text appears on poll 2: satisfied, match is the element object", Satisfied(payload, true, false) && (string)Match(payload)["name"] == "Ready");
        lines = host.Lines();
        Check("text appears on poll 2: both wire lines are exactly {\"cmd\":\"find\",\"text\":\"Ready\",\"hwnd\":7}", lines.Length == 2 && lines[0] == "{\"cmd\":\"find\",\"text\":\"Ready\",\"hwnd\":7}" && lines[1] == lines[0]);
        // The hit is never early: a miss on poll 2 and a hit on poll 3.
        payload = Wait("window appears on poll 3", new string[] { Miss, Miss, Found }, "{\"kind\":\"window\",\"title\":\"T\",\"timeoutMs\":1500,\"pollMs\":100}", 3, 3);
        Check("window appears on poll 3: satisfied", Satisfied(payload, true, false));
        // timeoutMs 0 is exactly one check: a miss on it is the timeout.
        payload = Wait("timeoutMs 0 with a miss", new string[] { Miss }, "{\"kind\":\"window\",\"title\":\"T\",\"timeoutMs\":0}", 1, 1);
        Check("timeoutMs 0 with a miss: timed out after one check", Satisfied(payload, false, false) && (bool)Detail(payload)["timedOut"]);
    }

    private static void LoopBody()
    {
        // Every poll misses for timeoutMs 400 at pollMs 100: the timeout is a normal answer, never an error.
        Dictionary<string, object> payload = Wait("loop body, all miss", new string[] { Miss }, "{\"kind\":\"window\",\"title\":\"T\",\"timeoutMs\":400,\"pollMs\":100}", 2, 6);
        Dictionary<string, object> detail = Detail(payload);
        Check("loop body: ok:true satisfied:false timedOut:true, isError false, reason timeout, kind kept",
            Satisfied(payload, false, false) && (bool)detail["timedOut"] && Equals(detail["reason"], "timeout") && (string)detail["kind"] == "window");
        Check("loop body: elapsedMs is at least the timeout (" + detail["elapsedMs"] + ")", Int(detail, "elapsedMs") >= 400);
        Check("loop body: slowPolls 0", Int(detail, "slowPolls") == 0);
        bool plain = true;
        foreach (string line in host.Lines())
        {
            plain &= line == "{\"cmd\":\"find\",\"windowTitle\":\"T\"}";
        }
        Check("loop body: every wire line is the same plain find", plain);
    }

    private static void AbsentBothBranches()
    {
        // absent inverts: still present -> never satisfied; gone -> satisfied at once with no match.
        Dictionary<string, object> payload = Wait("absent:true while present", new string[] { Found }, "{\"kind\":\"window\",\"title\":\"T\",\"timeoutMs\":400,\"pollMs\":100,\"absent\":true}", 2, 6);
        Check("absent:true while the window is present: timeout satisfied:false", Satisfied(payload, false, false) && (bool)Detail(payload)["timedOut"]);
        payload = Wait("absent:true once gone", new string[] { Found, Miss }, "{\"kind\":\"window\",\"title\":\"T\",\"timeoutMs\":400,\"pollMs\":100,\"absent\":true}", 2, 2);
        Check("absent:true, present then gone: satisfied on poll 2 with match null", Satisfied(payload, true, false) && Detail(payload)["match"] == null);
    }

    private static void Transient()
    {
        // helper_unavailable is tolerated twice in a row and counted; the third hit ends the wait as an error.
        Dictionary<string, object> payload = Wait("transient x2 then found", new string[] { Busy, Busy, Found }, "{\"kind\":\"window\",\"title\":\"T\",\"timeoutMs\":1500,\"pollMs\":100}", 3, 3);
        Check("helper_unavailable x2 then found: satisfied, slowPolls 2, match intact", Satisfied(payload, true, false) && Int(Detail(payload), "slowPolls") == 2 && Int(Match(payload), "hwnd") == 7);
        // The counter is consecutive, not total: one good poll resets it.
        payload = Wait("transient x2, one miss, transient x2, found", new string[] { Busy, Busy, Miss, Busy, Busy, Found }, "{\"kind\":\"window\",\"title\":\"T\",\"timeoutMs\":1500,\"pollMs\":100}", 6, 6);
        Check("helper_unavailable x2, a miss, x2 again, found: satisfied on poll 6 (the count is consecutive), slowPolls 4", Satisfied(payload, true, false) && Int(Detail(payload), "slowPolls") == 4);
        payload = Wait("transient x3", new string[] { Busy }, "{\"kind\":\"window\",\"title\":\"T\",\"timeoutMs\":1500,\"pollMs\":100}", 3, 3);
        Dictionary<string, object> parsed = (Dictionary<string, object>)Json.DeserializeObject((string)payload["text"]);
        Check("helper_unavailable x3: isError ok:false code helper_unavailable, polls 3, slowPolls 2, flat payload",
            (bool)payload["isError"] && !(bool)parsed["ok"] && (string)parsed["code"] == "helper_unavailable" && Int(parsed, "slowPolls") == 2 && Int(parsed, "polls") == 3 && !parsed.ContainsKey("result"));
    }

    private static void StableScreen()
    {
        const string H1 = "{\"ok\":true,\"result\":{\"hash\":\"h1\",\"w\":100,\"h\":200,\"scope\":{\"title\":\"T\"}}}";
        const string H2 = "{\"ok\":true,\"result\":{\"hash\":\"h2\",\"w\":100,\"h\":200,\"scope\":{\"title\":\"T\"}}}";
        string args = "{\"kind\":\"stable\",\"title\":\"T\",\"timeoutMs\":1500,\"pollMs\":400}";
        // The first capture only sets the baseline: two equal ones satisfy.
        Dictionary<string, object> payload = Wait("stable h1,h1", new string[] { H1 }, args, 2, 2);
        Dictionary<string, object> match = Match(payload);
        Check("stable [h1,h1]: satisfied on poll 2, match is {hash,w,h,scope} of the confirming capture",
            Satisfied(payload, true, false) && (string)match["hash"] == "h1" && Int(match, "w") == 100 && Int(match, "h") == 200 && match.Count == 4 && (string)((Dictionary<string, object>)match["scope"])["title"] == "T");
        bool plain = true;
        foreach (string line in host.Lines())
        {
            plain &= line == "{\"cmd\":\"hash\",\"title\":\"T\"}";
        }
        Check("stable wire lines are exactly {\"cmd\":\"hash\",\"title\":\"T\"}", plain && host.Lines().Length == 2);
        // A changed hash only moves the baseline.
        payload = Wait("stable h1,h2,h2", new string[] { H1, H2 }, args, 3, 3);
        Check("stable [h1,h2,h2]: satisfied on poll 3 with the settled hash h2", Satisfied(payload, true, false) && (string)Match(payload)["hash"] == "h2");
        // Two different captures, then none: the baseline only moves, so the wait runs out of time.
        payload = Wait("stable h1,h2 then no capture", new string[] { H1, H2, Miss }, args, 3, 6);
        Check("stable [h1,h2,none...]: timeout satisfied:false, isError false, no match", Satisfied(payload, false, false) && (bool)Detail(payload)["timedOut"] && !Detail(payload).ContainsKey("match"));
    }

    // Mutation-3 net: the timeout check sits AFTER the poll in the loop, so
    // every delay-invariant assertion in this file (timeoutMs 0 with polls==1,
    // the loop-body 2..6 ranges) still passes if the loop slept BEFORE its
    // first poll. This case pins check-before-sleep by timing. The host
    // delays its first reply by 150 ms; the wait is timeoutMs 0 (one check)
    // and pollMs is the 250 ms default. The arithmetic:
    //   poll-first (the real loop): reply delay only -> elapsedMs ~= 150,
    //     far under the 250 ms bound;
    //   sleep-first (the mutant): Thread.Sleep(250) at loop top, then the
    //     150 ms reply -> elapsedMs >= 400, over the bound.
    // So elapsedMs < 250 passes only when the FIRST poll precedes every
    // sleep (100 ms of scheduling slack on top of the 150 ms reply delay).
    private static void CheckBeforeFirstPoll()
    {
        host.Enqueue(new string[] { Found }, 150);
        Dictionary<string, object> payload = Payload(Call("{\"kind\":\"window\",\"title\":\"T\",\"timeoutMs\":0}"));
        Dictionary<string, object> detail = Detail(payload);
        int polls = Int(detail, "polls");
        int elapsedMs = Int(detail, "elapsedMs");
        Check("timeoutMs 0, first reply delayed 150 ms: one poll, one connection, satisfied, and elapsedMs " + elapsedMs + " < 250 (the 250 ms default pollMs sleep must not precede the first poll)",
            polls == 1 && host.Count == 1 && Satisfied(payload, true, false) && elapsedMs < 250,
            "polls " + polls + ", connections " + host.Count + ", text " + payload["text"]);
    }

    private static void FatalAtOnce()
    {
        // A fatal code is final at the first reply: no second poll of the identical check.
        Dictionary<string, object> payload = Wait("fatal not_child_session on poll 1", new string[] { Gone, Found }, "{\"kind\":\"window\",\"title\":\"T\",\"timeoutMs\":1500,\"pollMs\":100}", 1, 1);
        Dictionary<string, object> parsed = (Dictionary<string, object>)Json.DeserializeObject((string)payload["text"]);
        Check("fatal first reply: isError ok:false code kept, message kept, flat payload with elapsedMs/polls/slowPolls, the queued found never reached",
            (bool)payload["isError"] && !(bool)parsed["ok"] && (string)parsed["code"] == "not_child_session" && (string)parsed["message"] == "no child session"
            && Int(parsed, "polls") == 1 && Int(parsed, "slowPolls") == 0 && parsed.ContainsKey("elapsedMs") && !parsed.ContainsKey("result") && host.Lines().Length == 1);
    }

    // A fake pipe host with a reply queue on its own GUID pipe. Each request
    // takes the next queued reply while one is left, then the last one again.
    // Nothing is read from disk and nothing else is answered.
    private sealed class QueueHost : IDisposable
    {
        public readonly string Name;
        private readonly Queue<string> queue = new Queue<string>();
        private string last;
        private string pending;
        private int firstReplyDelayMs;
        private readonly List<string> lines = new List<string>();
        private readonly List<string> all = new List<string>();
        private readonly Thread thread;
        private volatile bool stop;

        internal QueueHost(string name)
        {
            Name = name;
            thread = new Thread(delegate()
            {
                while (!stop)
                {
                    try
                    {
                        using (NamedPipeServerStream server = new NamedPipeServerStream(Name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
                        {
                            IAsyncResult waiting = server.BeginWaitForConnection(null, null);
                            while (!waiting.IsCompleted)
                            {
                                if (stop)
                                {
                                    return;
                                }
                                Thread.Sleep(5);
                            }
                            server.EndWaitForConnection(waiting);
                            using (StreamReader reader = new StreamReader(server, Encoding.UTF8))
                            using (StreamWriter writer = new StreamWriter(server, new UTF8Encoding(false)))
                            {
                                string request = reader.ReadLine();
                                string reply = Take(request);
                                writer.AutoFlush = true;
                                writer.WriteLine(reply);
                            }
                        }
                    }
                    catch (IOException)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("FAIL queue host " + Name + ": " + ex.Message);
                        failed++;
                        return;
                    }
                }
            });
            thread.IsBackground = true;
            thread.Start();
        }

        // Arms the queue for the next wait and forgets the lines of the previous one (the whole run keeps its own log).
        public void Enqueue(string[] replies)
        {
            Enqueue(replies, 0);
        }

        // Arms the queue and, when firstReplyDelayMs is above zero, makes the
        // reply path of this wait's FIRST request sleep that long before
        // answering (a slow helper answer, timed from inside the host thread).
        public void Enqueue(string[] replies, int firstReplyDelayMs)
        {
            lock (queue)
            {
                this.firstReplyDelayMs = firstReplyDelayMs;
                queue.Clear();
                last = null;
                pending = replies.Length > 0 ? replies[replies.Length - 1] : Miss;
                foreach (string reply in replies)
                {
                    queue.Enqueue(reply);
                }
                lines.Clear();
            }
        }

        private string Take(string request)
        {
            lock (queue)
            {
                int delay = lines.Count == 0 ? firstReplyDelayMs : 0;
                lines.Add(request);
                all.Add(request);
                if (queue.Count > 0)
                {
                    last = queue.Dequeue();
                }
                if (delay > 0)
                {
                    // The whole wait is one synchronous pipe call here, so
                    // nobody else contends on the lock while this sleeps.
                    Thread.Sleep(delay);
                }
                return last ?? pending ?? Miss;
            }
        }

        public int Count
        {
            get
            {
                lock (queue)
                {
                    return lines.Count;
                }
            }
        }

        public string[] Lines()
        {
            lock (queue)
            {
                return lines.ToArray();
            }
        }

        public string[] AllLines()
        {
            lock (queue)
            {
                return all.ToArray();
            }
        }

        public void Dispose()
        {
            stop = true;
            if (!thread.Join(5000))
            {
                Console.WriteLine("FAIL queue host " + Name + " did not stop");
                failed++;
            }
        }
    }
}
