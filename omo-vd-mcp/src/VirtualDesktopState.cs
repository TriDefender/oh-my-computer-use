using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace OmoVirtualDesktopMcp
{
    internal sealed class TrackedProcess
    {
        public int ProcessId;
        public long StartTimeUtcTicks;
        public string ExecutablePath;
    }

    internal static class VirtualDesktopState
    {
        private static readonly object Sync = new object();

        public static bool TryRead(out Guid desktopGuid)
        {
            List<TrackedProcess> ignored;
            return TryRead(out desktopGuid, out ignored);
        }

        public static bool TryRead(
            out Guid desktopGuid,
            out List<TrackedProcess> processes)
        {
            lock (Sync)
            {
                desktopGuid = Guid.Empty;
                processes = new List<TrackedProcess>();
                IDictionary<string, object> state = ReadState();
                object value;
                if (state == null ||
                    !state.TryGetValue("desktopGuid", out value) ||
                    !(value is string) ||
                    !Guid.TryParse((string)value, out desktopGuid))
                {
                    return false;
                }
                object entriesValue;
                object[] entries;
                if (state.TryGetValue("processes", out entriesValue) &&
                    (entries = entriesValue as object[]) != null)
                {
                    int index;
                    for (index = 0; index < entries.Length; index++)
                    {
                        IDictionary<string, object> entry =
                            entries[index] as IDictionary<string, object>;
                        TrackedProcess process;
                        if (TryParseProcess(entry, out process))
                        {
                            processes.Add(process);
                        }
                    }
                }
                return true;
            }
        }

        public static void Write(Guid desktopGuid)
        {
            lock (Sync)
            {
                Guid ignored;
                List<TrackedProcess> processes;
                if (!TryRead(out ignored, out processes))
                {
                    processes = new List<TrackedProcess>();
                }
                WriteState(desktopGuid, processes);
            }
        }

        public static void AddProcess(Guid desktopGuid, TrackedProcess process)
        {
            lock (Sync)
            {
                Guid ignored;
                List<TrackedProcess> processes;
                if (!TryRead(out ignored, out processes))
                {
                    processes = new List<TrackedProcess>();
                }
                processes.RemoveAll(delegate(TrackedProcess item)
                {
                    return item.ProcessId == process.ProcessId;
                });
                processes.Add(process);
                WriteState(desktopGuid, processes);
            }
        }

        public static void WriteProcesses(
            Guid desktopGuid,
            List<TrackedProcess> processes)
        {
            lock (Sync)
            {
                WriteState(desktopGuid, processes);
            }
        }

        public static string PathName()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "omo-vd-mcp",
                "state.json");
        }

        private static IDictionary<string, object> ReadState()
        {
            string path = PathName();
            if (!File.Exists(path))
            {
                return null;
            }
            try
            {
                return new JavaScriptSerializer().DeserializeObject(
                    File.ReadAllText(path)) as IDictionary<string, object>;
            }
            catch (Exception error)
            {
                Logger.Write("state.read_failed", error);
                return null;
            }
        }

        private static bool TryParseProcess(
            IDictionary<string, object> entry,
            out TrackedProcess process)
        {
            process = null;
            object pidValue;
            object ticksValue;
            object pathValue;
            int pid;
            long ticks;
            if (entry == null ||
                !entry.TryGetValue("pid", out pidValue) ||
                !Int32.TryParse(Convert.ToString(pidValue), out pid) ||
                !entry.TryGetValue("startTimeUtcTicks", out ticksValue) ||
                !Int64.TryParse(Convert.ToString(ticksValue), out ticks) ||
                !entry.TryGetValue("exePath", out pathValue) ||
                !(pathValue is string))
            {
                return false;
            }
            process = new TrackedProcess();
            process.ProcessId = pid;
            process.StartTimeUtcTicks = ticks;
            process.ExecutablePath = (string)pathValue;
            return true;
        }

        private static void WriteState(
            Guid desktopGuid,
            List<TrackedProcess> processes)
        {
            string path = PathName();
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            List<object> entries = new List<object>();
            int index;
            for (index = 0; index < processes.Count; index++)
            {
                Dictionary<string, object> entry =
                    new Dictionary<string, object>();
                entry["pid"] = processes[index].ProcessId;
                entry["startTimeUtcTicks"] = processes[index].StartTimeUtcTicks;
                entry["exePath"] = processes[index].ExecutablePath;
                entries.Add(entry);
            }
            Dictionary<string, object> state = new Dictionary<string, object>();
            state["desktopGuid"] = desktopGuid.ToString("D");
            state["processes"] = entries.ToArray();
            string json = new JavaScriptSerializer().Serialize(state);
            string temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temporaryPath, json);
            try
            {
                if (File.Exists(path))
                {
                    File.Replace(temporaryPath, path, null);
                }
                else
                {
                    File.Move(temporaryPath, path);
                }
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }
    }
}
