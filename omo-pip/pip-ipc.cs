using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal static class PipIpc
{
    internal const string PipeName = "omo-pip";

    internal static void Start(PipForm form)
    {
        Thread thread = new Thread(delegate() { Listen(form); });
        thread.IsBackground = true;
        thread.Name = "omo-pip-ipc";
        thread.Start();
    }

    // How many clients may be connected at once. A long human command holds
    // its connection for its whole run; with one instance every other client
    // (cua_status, screenshots, a second agent) waited behind it. With
    // several instances each connection is served on its own thread, so
    // observation tools stay available during a long human command. Input
    // is still one action at a time: a second input command is refused
    // (input_busy) by the host instead of being queued behind the first.
    internal const int MaxInstances = 4;

    private static void Listen(PipForm form)
    {
        while (true)
        {
            NamedPipeServerStream pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, MaxInstances, PipeTransmissionMode.Byte, PipeOptions.None);
                pipe.WaitForConnection();
            }
            catch (Exception ex)
            {
                form.SetStatus("IPC 错误: " + ex.Message);
                if (pipe != null) pipe.Dispose();
                Thread.Sleep(200);
                continue;
            }
            NamedPipeServerStream owned = pipe;
            Thread worker = new Thread(delegate() { Serve(form, owned); });
            worker.IsBackground = true;
            worker.Name = "omo-pip-client";
            worker.Start();
        }
    }

    // One connection: read one command line, answer, close. Never waits for
    // another client's command.
    private static void Serve(PipForm form, NamedPipeServerStream pipe)
    {
        try
        {
            using (pipe)
            {
                StreamReader reader = new StreamReader(pipe, Encoding.UTF8);
                StreamWriter writer = new StreamWriter(pipe, new UTF8Encoding(false));
                writer.AutoFlush = true;
                string line = reader.ReadLine();
                string reply = form.HandleCommand(line == null ? "" : line);
                writer.WriteLine(reply);
            }
        }
        catch (Exception ex)
        {
            form.SetStatus("IPC 错误: " + ex.Message);
        }
    }
}

internal static class PipInput
{
    [DllImport("user32.dll")]
    internal static extern uint MapVirtualKey(uint code, uint mapType);
}

internal static class PipJson
{
    private static readonly JavaScriptSerializer Serializer = new JavaScriptSerializer();

    internal static Dictionary<string, object> Parse(string line)
    {
        object raw = Serializer.DeserializeObject(line);
        Dictionary<string, object> map = raw as Dictionary<string, object>;
        if (map == null)
        {
            return new Dictionary<string, object>();
        }
        return map;
    }

    internal static string Of(Dictionary<string, object> map)
    {
        return Serializer.Serialize(map);
    }

    internal static string String(Dictionary<string, object> map, string key, string fallback)
    {
        object value;
        if (!map.TryGetValue(key, out value) || value == null)
        {
            return fallback;
        }
        return Convert.ToString(value);
    }

    internal static int Int(Dictionary<string, object> map, string key, int fallback)
    {
        object value;
        if (!map.TryGetValue(key, out value) || value == null)
        {
            return fallback;
        }
        return Convert.ToInt32(value);
    }

    internal static bool Bool(Dictionary<string, object> map, string key)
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
        return Convert.ToString(value) == "true";
    }

    internal static string Ok(object payload)
    {
        Dictionary<string, object> root = new Dictionary<string, object>();
        root["ok"] = true;
        root["result"] = payload;
        return Serializer.Serialize(root);
    }

    internal static string Fail(string code, string message)
    {
        Dictionary<string, object> root = new Dictionary<string, object>();
        root["ok"] = false;
        root["code"] = code;
        root["message"] = message;
        return Serializer.Serialize(root);
    }

    // Fail with a machine-readable reason next to the code. For not_connected,
    // the reason distinguishes connection setup from a pending Windows sign-in.
    internal static string FailReason(string code, string message, string reason)
    {
        Dictionary<string, object> root = new Dictionary<string, object>();
        root["ok"] = false;
        root["code"] = code;
        root["reason"] = reason;
        root["message"] = message;
        return Serializer.Serialize(root);
    }
}
