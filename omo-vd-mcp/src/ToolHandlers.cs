using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace OmoVirtualDesktopMcp
{
    internal sealed class ToolHandlers
    {
        private bool initialized;

        public object Call(
            object id,
            string name,
            IDictionary<string, object> arguments)
        {
            if (name == "vd_status")
            {
                if (arguments.Count != 0)
                {
                    return Invalid(id, "vd_status requires empty arguments.");
                }
                return Success(id, "omo-vd-mcp 0.1.0 is ready",
                    Pair("ready", true));
            }
            if (name == "vd_init")
            {
                if (arguments.Count != 0)
                {
                    return Invalid(id, "vd_init requires empty arguments.");
                }
                VirtualDesktopBinding binding = VirtualDesktopService.Ensure();
                initialized = true;
                Dictionary<string, object> details = BindingDetails(binding);
                return Success(
                    id,
                    "omo-agent desktop ready: " +
                        binding.DesktopGuid.ToString("D"),
                    details);
            }
            if (name == "vd_spawn")
            {
                return Spawn(id, arguments);
            }
            if (name == "vd_screenshot")
            {
                return WindowCall(id, arguments, Screenshot);
            }
            if (name == "vd_type")
            {
                return WindowCall(id, arguments, Type);
            }
            if (name == "vd_click")
            {
                return WindowCall(id, arguments, Click);
            }
            if (name == "vd_scroll")
            {
                return WindowCall(id, arguments, Scroll);
            }
            if (name == "vd_key")
            {
                return WindowCall(id, arguments, Key);
            }
            if (name == "vd_takeover")
            {
                if (arguments.Count != 0)
                {
                    return Invalid(id, "vd_takeover requires empty arguments.");
                }
                return Takeover(id);
            }
            if (name == "vd_cleanup")
            {
                return Cleanup(id, arguments);
            }
            return McpServer.Error(
                id, -32602, "Unknown tool", "unknown_tool",
                "The requested tool is not available.",
                "Call tools/list and use an advertised tool name.");
        }

        private object Spawn(
            object id,
            IDictionary<string, object> arguments)
        {
            string appPath;
            string args;
            if (!RequiredString(arguments, "appPath", out appPath) ||
                !OptionalString(arguments, "args", "", out args))
            {
                return Invalid(id, "vd_spawn requires appPath and optional args.");
            }
            string fullPath = Path.GetFullPath(appPath);
            IsolationSpawnResult spawn =
                WindowAutomation.SpawnOnAgentDesktop(
                    fullPath,
                    args,
                    Path.GetDirectoryName(fullPath),
                    10000);
            if (!spawn.Operation.Success)
            {
                return Failure(id, spawn.Operation.Code,
                    spawn.Operation.Message, "Check the executable and retry.");
            }
            TrackedProcess tracked = new TrackedProcess();
            tracked.ProcessId = spawn.Process.Id;
            tracked.StartTimeUtcTicks =
                spawn.Process.StartTime.ToUniversalTime().Ticks;
            tracked.ExecutablePath = fullPath;
            Guid desktopGuid;
            List<TrackedProcess> ignored;
            VirtualDesktopState.TryRead(out desktopGuid, out ignored);
            VirtualDesktopState.AddProcess(desktopGuid, tracked);
            Dictionary<string, object> details = new Dictionary<string, object>();
            details["pid"] = tracked.ProcessId;
            details["hwnd"] = spawn.Window.ToInt64();
            return Success(id, "Process spawned on omo-agent.", details);
        }

        private delegate WindowOperationResult WindowAction(
            IntPtr hwnd,
            IDictionary<string, object> arguments);

        private object WindowCall(
            object id,
            IDictionary<string, object> arguments,
            WindowAction action)
        {
            int pid;
            if (!RequiredInt(arguments, "pid", out pid))
            {
                return Invalid(id, "A numeric pid is required.");
            }
            IntPtr hwnd;
            string code;
            string message;
            if (!ResolveWindow(pid, out hwnd, out code, out message))
            {
                return Failure(id, code, message,
                    "Use the pid returned by vd_spawn on the omo desktop.");
            }
            WindowOperationResult operation = action(hwnd, arguments);
            if (!operation.Success)
            {
                string hint = operation.Code == "blank_frame"
                    ? "Use vd_takeover if the application cannot render off-screen."
                    : "Check the arguments and retry.";
                return Failure(
                    id, operation.Code, operation.Message, hint);
            }
            Dictionary<string, object> details =
                new Dictionary<string, object>();
            details["pid"] = pid;
            details["hwnd"] = hwnd.ToInt64();
            if (!String.IsNullOrEmpty(operation.Value))
            {
                details["value"] = operation.Value;
            }
            return Success(id, operation.Message, details);
        }

        private WindowOperationResult Screenshot(
            IntPtr hwnd,
            IDictionary<string, object> arguments)
        {
            string directory = Path.Combine(Path.GetTempPath(), "omo-vd");
            string path = Path.Combine(
                directory,
                "shot-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff") +
                    ".png");
            return WindowAutomation.CapturePng(hwnd, path);
        }

        private WindowOperationResult Type(
            IntPtr hwnd,
            IDictionary<string, object> arguments)
        {
            string text;
            bool clear;
            if (!RequiredString(arguments, "text", out text) ||
                !OptionalBool(arguments, "clear", false, out clear))
            {
                return WindowOperationResult.Fail(
                    "invalid_arguments",
                    "vd_type requires text and optional boolean clear.");
            }
            IntPtr edit = WindowAutomation.FindEditControl(hwnd);
            if (edit == IntPtr.Zero)
            {
                return WindowOperationResult.Fail(
                    "edit_not_found", "No child edit control was found.");
            }
            return WindowAutomation.TypeText(edit, text, clear);
        }

        private WindowOperationResult Click(
            IntPtr hwnd,
            IDictionary<string, object> arguments)
        {
            int x;
            int y;
            string button;
            if (!RequiredInt(arguments, "x", out x) ||
                !RequiredInt(arguments, "y", out y) ||
                !OptionalString(arguments, "button", "left", out button) ||
                (button != "left" && button != "right"))
            {
                return WindowOperationResult.Fail(
                    "invalid_arguments",
                    "vd_click requires x, y, and optional left/right button.");
            }
            return WindowAutomation.Click(hwnd, x, y, button);
        }

        private WindowOperationResult Scroll(
            IntPtr hwnd,
            IDictionary<string, object> arguments)
        {
            int delta;
            int x;
            int y;
            if (!RequiredInt(arguments, "delta", out delta) ||
                !OptionalInt(arguments, "x", 0, out x) ||
                !OptionalInt(arguments, "y", 0, out y))
            {
                return WindowOperationResult.Fail(
                    "invalid_arguments",
                    "vd_scroll requires delta and optional x/y.");
            }
            return WindowAutomation.Wheel(hwnd, x, y, delta);
        }

        private WindowOperationResult Key(
            IntPtr hwnd,
            IDictionary<string, object> arguments)
        {
            int vk;
            bool control;
            bool alt;
            bool shift;
            if (!RequiredInt(arguments, "vk", out vk) ||
                !OptionalBool(arguments, "ctrl", false, out control) ||
                !OptionalBool(arguments, "alt", false, out alt) ||
                !OptionalBool(arguments, "shift", false, out shift))
            {
                return WindowOperationResult.Fail(
                    "invalid_arguments",
                    "vd_key requires vk and optional modifier booleans.");
            }
            return WindowAutomation.KeyWithModifiers(
                hwnd, vk, control, alt, shift);
        }

        private object Takeover(object id)
        {
            if (!initialized)
            {
                return Failure(
                    id,
                    "not_initialized",
                    "vd_init must be called before vd_takeover.",
                    "Call vd_init first.");
            }
            Guid desktopGuid;
            if (!VirtualDesktopState.TryRead(out desktopGuid))
            {
                return Failure(
                    id, "desktop_not_found", "No omo desktop is recorded.",
                    "Call vd_init first.");
            }
            VirtualDesktopService.Takeover(desktopGuid);
            return Success(
                id, "Switched to the omo-agent desktop.",
                Pair("desktopGuid", desktopGuid.ToString("D")));
        }

        private object Cleanup(
            object id,
            IDictionary<string, object> arguments)
        {
            bool killApps;
            if (!OptionalBool(arguments, "killApps", false, out killApps))
            {
                return Invalid(id, "killApps must be boolean.");
            }
            Guid desktopGuid;
            List<TrackedProcess> processes;
            if (!VirtualDesktopState.TryRead(out desktopGuid, out processes))
            {
                return Failure(
                    id, "desktop_not_found", "No omo desktop is recorded.",
                    "Call vd_init first.");
            }
            List<string> warnings = new List<string>();
            List<TrackedProcess> remaining = new List<TrackedProcess>();
            int killed = 0;
            int index;
            for (index = 0; index < processes.Count; index++)
            {
                Process process;
                if (!IdentityMatches(processes[index], out process))
                {
                    warnings.Add(
                        "Skipped pid " + processes[index].ProcessId +
                        ": identity mismatch or process exited.");
                    continue;
                }
                using (process)
                {
                    if (killApps)
                    {
                        process.Kill();
                        process.WaitForExit(5000);
                        killed++;
                    }
                    else
                    {
                        remaining.Add(processes[index]);
                    }
                }
            }
            VirtualDesktopState.WriteProcesses(desktopGuid, remaining);
            bool removed = false;
            if (killApps && remaining.Count == 0)
            {
                VirtualDesktopService.Remove(desktopGuid);
                removed = true;
            }
            Dictionary<string, object> details =
                new Dictionary<string, object>();
            details["killed"] = killed;
            details["desktopRemoved"] = removed;
            details["warnings"] = warnings.ToArray();
            return Success(id, "Cleanup completed.", details);
        }

        private static bool ResolveWindow(
            int pid,
            out IntPtr hwnd,
            out string code,
            out string message)
        {
            hwnd = IntPtr.Zero;
            code = "process_not_tracked";
            message = "The pid is not tracked.";
            Guid desktopGuid;
            List<TrackedProcess> processes;
            if (!VirtualDesktopState.TryRead(out desktopGuid, out processes))
            {
                code = "desktop_not_found";
                message = "No omo desktop is recorded.";
                return false;
            }
            TrackedProcess tracked = processes.Find(delegate(TrackedProcess item)
            {
                return item.ProcessId == pid;
            });
            if (tracked == null)
            {
                return false;
            }
            Process process;
            if (!IdentityMatches(tracked, out process))
            {
                code = "process_identity_mismatch";
                message = "The pid no longer matches its tracked identity.";
                return false;
            }
            using (process)
            {
                hwnd = WindowAutomation.FindTopWindow(pid);
            }
            if (hwnd == IntPtr.Zero)
            {
                code = "window_not_found";
                message = "The process has no top-level window.";
                return false;
            }
            if (!VirtualDesktopService.WindowBelongsTo(hwnd, desktopGuid))
            {
                code = "wrong_desktop";
                message = "The window is not on the omo desktop.";
                return false;
            }
            return true;
        }

        private static bool IdentityMatches(
            TrackedProcess tracked,
            out Process process)
        {
            process = null;
            try
            {
                process = Process.GetProcessById(tracked.ProcessId);
                string actualPath = Path.GetFullPath(process.MainModule.FileName);
                long actualTicks = process.StartTime.ToUniversalTime().Ticks;
                if (actualTicks == tracked.StartTimeUtcTicks &&
                    String.Equals(
                        actualPath,
                        Path.GetFullPath(tracked.ExecutablePath),
                        StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                process.Dispose();
                process = null;
                return false;
            }
            catch
            {
                if (process != null)
                {
                    process.Dispose();
                    process = null;
                }
                return false;
            }
        }

        private static Dictionary<string, object> BindingDetails(
            VirtualDesktopBinding binding)
        {
            Dictionary<string, object> details =
                new Dictionary<string, object>();
            details["desktopGuid"] = binding.DesktopGuid.ToString("D");
            details["desktopName"] = "omo-agent";
            details["bindingMode"] = binding.BindingMode;
            details["nameAvailable"] = binding.NameAvailable;
            return details;
        }

        private static Dictionary<string, object> Pair(
            string name,
            object value)
        {
            Dictionary<string, object> result =
                new Dictionary<string, object>();
            result[name] = value;
            return result;
        }

        private static object Success(
            object id,
            string text,
            Dictionary<string, object> details)
        {
            Dictionary<string, object> result =
                new Dictionary<string, object>();
            result["content"] = new object[]
            {
                new Dictionary<string, object>
                {
                    { "type", "text" },
                    { "text", text }
                }
            };
            result["structuredContent"] = details;
            result["isError"] = false;
            return McpServer.Result(id, result);
        }

        private static object Failure(
            object id,
            string code,
            string message,
            string hint)
        {
            Dictionary<string, object> details =
                new Dictionary<string, object>();
            details["code"] = code;
            details["message"] = message;
            details["hint"] = hint;
            Dictionary<string, object> result =
                new Dictionary<string, object>();
            result["content"] = new object[]
            {
                new Dictionary<string, object>
                {
                    { "type", "text" },
                    { "text", code + ": " + message }
                }
            };
            result["structuredContent"] = details;
            result["isError"] = true;
            return McpServer.Result(id, result);
        }

        private static object Invalid(object id, string message)
        {
            return McpServer.Error(
                id, -32602, "Invalid params", "invalid_arguments",
                message, "Use the input schema returned by tools/list.");
        }

        private static bool RequiredString(
            IDictionary<string, object> values,
            string name,
            out string result)
        {
            object value;
            result = null;
            return values.TryGetValue(name, out value) &&
                (result = value as string) != null;
        }

        private static bool OptionalString(
            IDictionary<string, object> values,
            string name,
            string defaultValue,
            out string result)
        {
            object value;
            result = defaultValue;
            if (!values.TryGetValue(name, out value))
            {
                return true;
            }
            result = value as string;
            return result != null;
        }

        private static bool RequiredInt(
            IDictionary<string, object> values,
            string name,
            out int result)
        {
            object value;
            result = 0;
            return values.TryGetValue(name, out value) &&
                Int32.TryParse(Convert.ToString(value), out result);
        }

        private static bool OptionalInt(
            IDictionary<string, object> values,
            string name,
            int defaultValue,
            out int result)
        {
            object value;
            result = defaultValue;
            return !values.TryGetValue(name, out value) ||
                Int32.TryParse(Convert.ToString(value), out result);
        }

        private static bool OptionalBool(
            IDictionary<string, object> values,
            string name,
            bool defaultValue,
            out bool result)
        {
            object value;
            result = defaultValue;
            if (!values.TryGetValue(name, out value))
            {
                return true;
            }
            if (!(value is bool))
            {
                return false;
            }
            result = (bool)value;
            return true;
        }
    }
}
