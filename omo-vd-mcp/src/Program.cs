using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace OmoVirtualDesktopMcp
{
    internal static class Program
    {
        private static int Main()
        {
            Console.InputEncoding = Encoding.UTF8;
            Console.OutputEncoding = new UTF8Encoding(false);

            JavaScriptSerializer serializer = new JavaScriptSerializer();
            McpServer server = new McpServer();
            string line;

            while ((line = Console.ReadLine()) != null)
            {
                IDictionary<string, object> request;
                try
                {
                    request = serializer.DeserializeObject(line) as IDictionary<string, object>;
                    if (request == null)
                    {
                        throw new InvalidOperationException("The JSON value is not an object.");
                    }
                }
                catch (Exception ex)
                {
                    Logger.Write("request.invalid", ex);
                    WriteResponse(serializer, McpServer.Error(
                        null,
                        -32700,
                        "Parse error",
                        "parse_error",
                        "Input must be one JSON-RPC object per line.",
                        "Send valid newline-delimited JSON."));
                    continue;
                }

                object response;
                try
                {
                    response = server.Handle(request);
                }
                catch (Exception ex)
                {
                    object id = request.ContainsKey("id") ? request["id"] : null;
                    Logger.Write("request.failed", ex);
                    response = McpServer.Error(
                        id,
                        -32603,
                        "Internal error",
                        "internal_error",
                        "The request could not be completed.",
                        "Check the server log and retry.");
                }

                if (response != null)
                {
                    WriteResponse(serializer, response);
                }
            }

            return 0;
        }

        private static void WriteResponse(JavaScriptSerializer serializer, object response)
        {
            Console.WriteLine(serializer.Serialize(response));
            Console.Out.Flush();
        }
    }

    internal static class Logger
    {
        private const long MaxBytes = 1024L * 1024L;
        private static readonly object Sync = new object();

        public static void Write(string eventName, Exception error)
        {
            string message = DateTime.UtcNow.ToString("o") + " " + eventName;
            if (error != null)
            {
                message += " " + error.GetType().Name;
            }

            try
            {
                Console.Error.WriteLine(message);
            }
            catch (IOException)
            {
            }

            try
            {
                lock (Sync)
                {
                    string directory = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "omo-vd-mcp");
                    Directory.CreateDirectory(directory);
                    string path = Path.Combine(directory, "log.txt");
                    RollIfNeeded(path);
                    File.AppendAllText(path, message + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch (Exception fileError)
            {
                try
                {
                    Console.Error.WriteLine(
                        DateTime.UtcNow.ToString("o") + " log.failed " +
                        fileError.GetType().Name);
                }
                catch (IOException)
                {
                }
            }
        }

        public static void Method(string method)
        {
            Write("method." + method, null);
        }

        private static void RollIfNeeded(string path)
        {
            if (!File.Exists(path) || new FileInfo(path).Length < MaxBytes)
            {
                return;
            }

            string rolledPath = path + ".1";
            if (File.Exists(rolledPath))
            {
                File.Delete(rolledPath);
            }
            File.Move(path, rolledPath);
        }
    }
}
