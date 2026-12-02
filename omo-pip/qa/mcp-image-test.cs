using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

// Run: mcp-image-test.exe. Exit code 0 = all checks pass. No live pip host and no
// input are used: a fake pipe server inside this process answers the bridge, and
// the bridge's stdin/stdout are redirected in memory.
// Compile (temp dir):
//   csc /nologo /main:PipMcpImageTest /r:System.Web.Extensions.dll /out:mcp-image-test.exe pip-mcp.cs mode-contract.cs mcp-image-test.cs
internal static class PipMcpImageTest
{
    private const string Png1x1 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==";
    private static readonly byte[] PngHeader = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
    private static readonly string PipeName = "omo-pip-mcp-image-test-" + Guid.NewGuid().ToString("N");
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    private static int failed;
    private static int passed;

    private static int Main()
    {
        Json.MaxJsonLength = PipMcp.MaxReplyChars + 1024 * 1024;
        PipMcp.PipName = PipeName;
        StartFakeHost();
        try
        {
            Descriptions();
            ShotSuccess();
            ScreenshotSuccessWithScope();
            WhitespaceBase64IsNormalised();
            MissingData();
            BadBase64();
            NotPng();
            UnsupportedMime();
            Oversize();
            HostFailure();
            BadReplyJson();
            ClickStaysText();
            LargeImageSurvives();
            ProtocolNoise();
            PipeDown();
        }
        catch (Exception ex)
        {
            failed++;
            Console.WriteLine("FAIL unexpected exception: " + ex);
        }
        Console.WriteLine(passed + " passed, " + failed + " failed");
        return failed == 0 ? 0 : 1;
    }

    private static void Descriptions()
    {
        Dictionary<string, object> tools = FindResult(Send(Make(1, "tools/list", null)));
        Dictionary<string, string> desc = new Dictionary<string, string>();
        foreach (object item in tools["tools"] as object[])
        {
            Dictionary<string, object> tool = (Dictionary<string, object>)item;
            desc[Convert.ToString(tool["name"])] = Convert.ToString(tool["description"]);
        }
        Check("drag tool is advertised", desc.ContainsKey("cua_drag"));
        Check("window_shot describes native window pixels", desc["cua_window_shot"].Contains("native window pixels"));
        Check("screenshot describes native desktop pixels", desc["cua_screenshot"].Contains("native desktop pixels"));
        Check("no tool says it captures the whole scaled pip view", NoDescriptionContains(desc, "whole scaled pip view"));
        Check("window_shot keeps shotWidth guidance", desc["cua_window_shot"].Contains("shotWidth/shotHeight"));
    }

    private static bool NoDescriptionContains(Dictionary<string, string> desc, string text)
    {
        foreach (string value in desc.Values)
        {
            if (value.Contains(text))
            {
                return false;
            }
        }
        return true;
    }

    private static void ShotSuccess()
    {
        Dictionary<string, object> result = Shot(new Dictionary<string, object> {
            { "path", "C:\\Users\\secret\\AppData\\Local\\Temp\\omo-pip\\win-1.png" },
            { "data", Png1x1 },
            { "mimeType", "image/png" },
            { "hwnd", 1234L },
            { "width", 800 },
            { "height", 600 },
            { "windowX", 10 },
            { "windowY", 20 },
            { "windowW", 800 },
            { "windowH", 600 }
        });
        object[] content = (object[])result["content"];
        Check("shot success is not isError", !(bool)result["isError"]);
        Check("shot success has 2 content blocks", content.Length == 2);
        Dictionary<string, object> image = (Dictionary<string, object>)content[0];
        Check("block 0 is image", Convert.ToString(image["type"]) == "image");
        Check("mimeType is image/png", Convert.ToString(image["mimeType"]) == "image/png");
        Check("data is bare base64 png", Convert.ToString(image["data"]) == Png1x1);
        Check("image has only type/mimeType/data", image.Count == 3);
        string meta = Convert.ToString(((Dictionary<string, object>)content[1])["type"]) == "text"
            ? Convert.ToString(((Dictionary<string, object>)content[1])["text"]) : "";
        Check("block 1 is text", meta.Length > 0);
        Check("metadata text is compact", meta.Length < 300);
        Check("metadata has width", meta.Contains("\"width\":800"));
        Check("metadata has height", meta.Contains("\"height\":600"));
        Check("metadata has hwnd", meta.Contains("\"hwnd\":1234"));
        Check("metadata has windowW/windowH", meta.Contains("\"windowW\":800") && meta.Contains("\"windowH\":600"));
        Check("metadata has no data", !meta.Contains("\"data\"") && !meta.Contains("iVBOR"));
        Check("metadata has no path", !meta.Contains("path") && !meta.Contains("secret"));
    }

    private static void ScreenshotSuccessWithScope()
    {
        Dictionary<string, object> result = Shot(new Dictionary<string, object> {
            { "scope", "desktop" },
            { "data", Png1x1 },
            { "mimeType", "image/png" },
            { "width", 1920 },
            { "height", 1080 },
            { "desktopWidth", 1920 },
            { "desktopHeight", 1080 }
        });
        string whole = Json.Serialize(result);
        object[] content = (object[])result["content"];
        Check("screenshot with scope returns image", content.Length == 2 && Convert.ToString(((Dictionary<string, object>)content[0])["type"]) == "image");
        string meta = Convert.ToString(((Dictionary<string, object>)content[1])["text"]);
        Check("metadata carries scope", meta.Contains("\"scope\":\"desktop\""));
        Check("metadata carries desktopWidth", meta.Contains("\"desktopWidth\":1920"));
        Check("result serializes compactly", whole.Length < 1000);
    }

    private static void WhitespaceBase64IsNormalised()
    {
        Dictionary<string, object> result = Shot(new Dictionary<string, object> {
            { "data", Png1x1.Substring(0, 40) + "\r\n" + Png1x1.Substring(40) },
            { "width", 1 },
            { "height", 1 }
        });
        object[] content = (object[])result["content"];
        Check("wrapped base64 still yields an image", content.Length == 2);
        Check("wrapped base64 is returned bare", Convert.ToString(((Dictionary<string, object>)content[0])["data"]) == Png1x1);
    }

    private static void MissingData()
    {
        ExpectImageError("ok without data", "image_missing", new Dictionary<string, object> { { "path", "C:\\temp\\shot.png" }, { "width", 4 } });
        ExpectImageError("data null", "image_missing", new Dictionary<string, object> { { "data", null } });
        ExpectImageError("data empty", "image_empty", new Dictionary<string, object> { { "data", "" } });
        ExpectImageError("ok without result object", "image_missing", null, true);
    }

    private static void BadBase64()
    {
        ExpectImageError("data not base64", "image_invalid", new Dictionary<string, object> { { "data", "not*base64*" } });
        ExpectImageError("data bad length", "image_invalid", new Dictionary<string, object> { { "data", Png1x1 + "A" } });
    }

    private static void NotPng()
    {
        ExpectImageError("data is a jpeg", "image_invalid", new Dictionary<string, object> { { "data", Convert.ToBase64String(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4, 5, 6, 7, 8 }) } });
        ExpectImageError("data is a png signature only", "image_invalid", new Dictionary<string, object> { { "data", Convert.ToBase64String(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }) } });
    }

    private static void UnsupportedMime()
    {
        ExpectImageError("mime image/jpeg refused", "image_unsupported_mime", new Dictionary<string, object> { { "data", Png1x1 }, { "mimeType", "image/jpeg" } });
    }

    private static void Oversize()
    {
        string big = Png1x1 + new string('A', PipMcp.MaxImageChars);
        Dictionary<string, object> result = Shot(new Dictionary<string, object> { { "data", big }, { "width", 1 }, { "height", 1 }, { "path", "C:\\big.png" } });
        string whole = Json.Serialize(result);
        object[] content = (object[])result["content"];
        Check("oversize is isError", (bool)result["isError"]);
        Check("oversize has text only", content.Length == 1);
        Check("oversize reports image_oversize", whole.Contains("image_oversize"));
        Check("oversize keeps width metadata", Convert.ToString(((Dictionary<string, object>)content[0])["text"]).Contains("\"width\":1"));
        Check("oversize leaks no base64", !whole.Contains(Png1x1));
        Check("oversize leaks no path", !whole.Contains("big.png"));
        Check("oversize reply stays under the ceiling", whole.Length < 2000);
    }

    private static void HostFailure()
    {
        Dictionary<string, object> result = Shot(null, false);
        string text = Convert.ToString(((Dictionary<string, object>)((object[])result["content"])[0])["text"]);
        Check("ok:false is isError", (bool)result["isError"]);
        Check("ok:false is text only", ((object[])result["content"]).Length == 1);
        Check("ok:false passes the host reply through", text.Contains("\"code\":\"not_connected\""));
    }

    private static void BadReplyJson()
    {
        Dictionary<string, object> result = Shot(null, false, true);
        string text = Convert.ToString(((Dictionary<string, object>)((object[])result["content"])[0])["text"]);
        Check("garbage reply is isError", (bool)result["isError"]);
        Check("garbage reply reports bad_reply", text.Contains("bad_reply"));
        Check("bridge still answers after garbage", ((object[])Shot(new Dictionary<string, object> { { "data", Png1x1 } })["content"]).Length == 2);
    }

    private static void ClickStaysText()
    {
        Dictionary<string, object> reply = FindResult(Send(Make(7, "tools/call", Make("cua_click", new Dictionary<string, object> { { "x", 5 }, { "y", 6 }, { "lease", "L" } }))));
        object[] content = (object[])reply["content"];
        Check("click success is one text block", content.Length == 1 && Convert.ToString(((Dictionary<string, object>)content[0])["type"]) == "text");
        Check("click success is not isError", !(bool)reply["isError"]);
        Check("click cmd reached host as click", LastRequest.Contains("\"cmd\":\"click\""));
        Check("lease passed through", LastRequest.Contains("\"lease\":\"L\""));
    }

    private static void LargeImageSurvives()
    {
        // ~18 Mi base64 of a well-formed PNG stream, under MaxImageChars, whole
        // reply under the 24 Mi ceiling.
        byte[] bytes = new byte[13 * 1024 * 1024];
        Array.Copy(PngHeader, bytes, PngHeader.Length);
        string big = Convert.ToBase64String(bytes);
        Dictionary<string, object> result = Shot(new Dictionary<string, object> { { "data", big }, { "width", 3840 }, { "height", 2160 } });
        object[] content = (object[])result["content"];
        Check("18Mi image is an image block", content.Length == 2 && Convert.ToString(((Dictionary<string, object>)content[0])["type"]) == "image");
        Check("18Mi image data is intact", Convert.ToString(((Dictionary<string, object>)content[0])["data"]).Length == big.Length);
        Check("18Mi image data is verbatim", Convert.ToString(((Dictionary<string, object>)content[0])["data"]) == big);
        Check("18Mi image is not isError", !(bool)result["isError"]);
    }

    private static void ProtocolNoise()
    {
        Check("bad json line gets parse_error", Send("{not json").Contains("-32700"));
        Check("unknown method gets method_not_found", Send(Make(3, "nope", null)).Contains("-32601"));
        Dictionary<string, object> bad = FindResult(Send(Make(4, "tools/call", Make("cua_nope", null))));
        Check("unknown tool surfaces host error as isError", (bool)bad["isError"]);
        Dictionary<string, object> badArgs = FindResult(Send("{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/call\",\"params\":{\"name\":\"cua_screenshot\",\"arguments\":[1]}}"));
        Check("array arguments rejected without crash", (bool)badArgs["isError"]);
        Dictionary<string, object> noParams = FindResult(Send("{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"tools/call\"}"));
        Check("missing params rejected without crash", (bool)noParams["isError"]);
        Check("initialize answers", Send(Make(8, "initialize", null)).Contains("\"protocolVersion\":\"2024-11-05\""));
        Check("bridge alive after noise", ((object[])Shot(new Dictionary<string, object> { { "data", Png1x1 } })["content"]).Length == 2);
    }

    // ---- harness -----------------------------------------------------------------

    private static string LastRequest;

    // Sends `cua_window_shot` (hwnd 1234) and returns the MCP result object.
    // With noResult the fake host answers an ok:false failure; with garbage it
    // answers raw non-JSON text.
    private static Dictionary<string, object> Shot(Dictionary<string, object> pipeResult, bool ok = true, bool garbage = false)
    {
        if (garbage)
        {
            Reply = "<html>not json";
        }
        else if (ok)
        {
            Dictionary<string, object> root = new Dictionary<string, object>();
            root["ok"] = true;
            root["result"] = pipeResult;
            Reply = Json.Serialize(root);
        }
        else
        {
            Reply = "{\"ok\":false,\"code\":\"not_connected\",\"message\":\"Child session is not logged in yet.\"}";
        }
        return FindResult(Send(Make(2, "tools/call", Make("cua_window_shot", new Dictionary<string, object> { { "hwnd", 1234 } }))));
    }

    private static void ExpectImageError(string name, string code, Dictionary<string, object> pipeResult, bool nullResult = false)
    {
        Dictionary<string, object> result = Shot(pipeResult);
        string whole = Json.Serialize(result);
        object[] content = (object[])result["content"];
        string text = content.Length == 1 ? Convert.ToString(((Dictionary<string, object>)content[0])["text"]) : "";
        bool pass = (bool)result["isError"] && content.Length == 1 && text.Contains("\"error\":\"" + code + "\"");
        if (pipeResult != null && pipeResult.ContainsKey("path"))
        {
            pass &= !whole.Contains("secret");
        }
        if (pipeResult != null && pipeResult.ContainsKey("data") && pipeResult["data"] is string && ((string)pipeResult["data"]).Length > 16)
        {
            pass &= !whole.Contains("iVBOR") && !whole.Contains("not*base64*");
        }
        Check(name + " -> " + code, pass);
    }

    private static string Reply = "{\"ok\":true,\"result\":{}}";

    private static void StartFakeHost()
    {
        Thread thread = new Thread(delegate()
        {
            while (true)
            {
                try
                {
                    using (NamedPipeServerStream server = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte))
                    using (StreamReader reader = new StreamReader(server, Encoding.UTF8))
                    using (StreamWriter writer = new StreamWriter(server, new UTF8Encoding(false)))
                    {
                        server.WaitForConnection();
                        LastRequest = reader.ReadLine();
                        writer.AutoFlush = true;
                        writer.WriteLine(Reply);
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine("FAIL fake host: " + ex.Message);
                    failed++;
                    return;
                }
            }
        });
        thread.IsBackground = true;
        thread.Start();
    }

    private static string Send(string line)
    {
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

    private static object Make(string name, object args)
    {
        Dictionary<string, object> prms = new Dictionary<string, object>();
        prms["name"] = name;
        prms["arguments"] = args;
        return prms;
    }

    private static Dictionary<string, object> FindResult(string line)
    {
        Dictionary<string, object> root = (Dictionary<string, object>)Json.DeserializeObject(line);
        return (Dictionary<string, object>)root["result"];
    }

    private static void PipeDown()
    {
        string live = PipMcp.PipName;
        PipMcp.PipName = PipeName + "-absent";
        try
        {
            string whole = Send(Make(9, "tools/call", Make("cua_screenshot", new Dictionary<string, object>())));
            Check("no host reports pip_down as isError", whole.Contains("pip_down") && whole.Contains("\"isError\":true"));
        }
        finally
        {
            PipMcp.PipName = live;
        }
        Check("bridge alive after pip_down", ((object[])Shot(new Dictionary<string, object> { { "data", Png1x1 } })["content"]).Length == 2);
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
