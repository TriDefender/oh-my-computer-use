using System;
using System.Collections.Generic;

namespace OmoVirtualDesktopMcp
{
    internal sealed class McpServer
    {
        private readonly ToolHandlers tools = new ToolHandlers();

        public object Handle(IDictionary<string, object> request)
        {
            object id = request.ContainsKey("id") ? request["id"] : null;
            bool notification = !request.ContainsKey("id");
            object jsonRpc;
            object methodValue;

            if (!request.TryGetValue("jsonrpc", out jsonRpc) ||
                !String.Equals(jsonRpc as string, "2.0", StringComparison.Ordinal) ||
                !request.TryGetValue("method", out methodValue) ||
                !(methodValue is string))
            {
                if (notification)
                {
                    return null;
                }
                return Error(
                    id,
                    -32600,
                    "Invalid Request",
                    "invalid_request",
                    "A JSON-RPC 2.0 method is required.",
                    "Include jsonrpc \"2.0\" and a string method.");
            }

            string method = (string)methodValue;
            Logger.Method(method);

            if (notification)
            {
                return null;
            }

            if (method == "initialize")
            {
                return Result(id, InitializeResult());
            }
            if (method == "tools/list")
            {
                return Result(id, ToolsListResult());
            }
            if (method == "tools/call")
            {
                return HandleToolCall(id, request);
            }

            return Error(
                id,
                -32601,
                "Method not found",
                "method_not_found",
                "The requested method is not supported.",
                "Use initialize, tools/list, or tools/call.");
        }

        private object HandleToolCall(object id, IDictionary<string, object> request)
        {
            object paramsValue;
            IDictionary<string, object> parameters;
            object nameValue;

            if (!request.TryGetValue("params", out paramsValue) ||
                (parameters = paramsValue as IDictionary<string, object>) == null ||
                !parameters.TryGetValue("name", out nameValue) ||
                !(nameValue is string))
            {
                return Error(
                    id,
                    -32602,
                    "Invalid params",
                    "invalid_params",
                    "tools/call requires a string tool name.",
                    "Pass params with the name returned by tools/list.");
            }

            string name = (string)nameValue;
            object argumentsValue;
            IDictionary<string, object> arguments;
            if (!parameters.TryGetValue("arguments", out argumentsValue) ||
                (arguments =
                    argumentsValue as IDictionary<string, object>) == null)
            {
                return Error(
                    id, -32602, "Invalid params", "invalid_arguments",
                    "tools/call requires an arguments object.",
                    "Pass arguments matching the advertised input schema.");
            }
            return tools.Call(id, name, arguments);
        }

        private static object InitializeResult()
        {
            Dictionary<string, object> serverInfo = new Dictionary<string, object>();
            serverInfo["name"] = "omo-vd-mcp";
            serverInfo["version"] = "0.1.0";

            Dictionary<string, object> capabilities = new Dictionary<string, object>();
            capabilities["tools"] = new Dictionary<string, object>();

            Dictionary<string, object> result = new Dictionary<string, object>();
            result["protocolVersion"] = "2024-11-05";
            result["capabilities"] = capabilities;
            result["serverInfo"] = serverInfo;
            return result;
        }

        private static object ToolsListResult()
        {
            Dictionary<string, object> result = new Dictionary<string, object>();
            result["tools"] = new object[]
            {
                Tool("vd_status", "Report server readiness.", Schema(null, null)),
                Tool("vd_init", "Ensure the omo-agent desktop exists.",
                    Schema(null, null)),
                Tool("vd_spawn", "Spawn an app on the omo-agent desktop.",
                    Schema(
                        new string[] { "appPath" },
                        Props(
                            "appPath", "string",
                            "args", "string"))),
                Tool("vd_screenshot", "Capture a tracked app window.",
                    Schema(new string[] { "pid" }, Props("pid", "integer"))),
                Tool("vd_type", "Type into a tracked app edit control.",
                    Schema(
                        new string[] { "pid", "text" },
                        Props(
                            "pid", "integer",
                            "text", "string",
                            "clear", "boolean"))),
                Tool("vd_click", "Post a child-window click.",
                    Schema(
                        new string[] { "pid", "x", "y" },
                        Props(
                            "pid", "integer",
                            "x", "integer",
                            "y", "integer",
                            "button", "string"))),
                Tool("vd_scroll", "Post a mouse-wheel message.",
                    Schema(
                        new string[] { "pid", "delta" },
                        Props(
                            "pid", "integer",
                            "delta", "integer",
                            "x", "integer",
                            "y", "integer"))),
                Tool("vd_key", "Post a virtual key with modifiers.",
                    Schema(
                        new string[] { "pid", "vk" },
                        Props(
                            "pid", "integer",
                            "vk", "integer",
                            "ctrl", "boolean",
                            "alt", "boolean",
                            "shift", "boolean"))),
                Tool("vd_takeover", "Switch visibly to the omo-agent desktop.",
                    Schema(null, null)),
                Tool("vd_cleanup", "Clean tracked apps and optionally desktop.",
                    Schema(null, Props("killApps", "boolean")))
            };
            return result;
        }

        private static Dictionary<string, object> Tool(
            string name,
            string description,
            Dictionary<string, object> schema)
        {
            Dictionary<string, object> tool = new Dictionary<string, object>();
            tool["name"] = name;
            tool["description"] = description;
            tool["inputSchema"] = schema;
            return tool;
        }

        private static Dictionary<string, object> Schema(
            string[] required,
            Dictionary<string, object> properties)
        {
            Dictionary<string, object> schema =
                new Dictionary<string, object>();
            schema["type"] = "object";
            schema["properties"] = properties ??
                new Dictionary<string, object>();
            if (required != null)
            {
                schema["required"] = required;
            }
            schema["additionalProperties"] = false;
            return schema;
        }

        private static Dictionary<string, object> Props(params string[] values)
        {
            Dictionary<string, object> properties =
                new Dictionary<string, object>();
            int index;
            for (index = 0; index < values.Length; index += 2)
            {
                properties[values[index]] = new Dictionary<string, object>
                {
                    { "type", values[index + 1] }
                };
            }
            return properties;
        }

        internal static object Result(object id, object result)
        {
            Dictionary<string, object> response = new Dictionary<string, object>();
            response["jsonrpc"] = "2.0";
            response["id"] = id;
            response["result"] = result;
            return response;
        }

        public static object Error(
            object id,
            int jsonRpcCode,
            string jsonRpcMessage,
            string code,
            string message,
            string hint)
        {
            Dictionary<string, object> data = new Dictionary<string, object>();
            data["code"] = code;
            data["message"] = message;
            data["hint"] = hint;

            Dictionary<string, object> error = new Dictionary<string, object>();
            error["code"] = jsonRpcCode;
            error["message"] = jsonRpcMessage;
            error["data"] = data;

            Dictionary<string, object> response = new Dictionary<string, object>();
            response["jsonrpc"] = "2.0";
            response["id"] = id;
            response["error"] = error;
            return response;
        }
    }
}
