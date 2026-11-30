using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace OmoVirtualDesktopMcp
{
    internal sealed class VirtualDesktopBinding
    {
        public Guid DesktopGuid;
        public string BindingMode;
        public bool NameAvailable;
    }

    internal static class VirtualDesktopService
    {
        private static readonly object Sync = new object();
        private static readonly Guid ImmersiveShell =
            new Guid("C2F03A33-21F5-47FA-B4BB-156362A2F239");
        private static readonly Guid ManagerService =
            new Guid("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B");
        private static readonly Guid ManagerInterface =
            new Guid("53F5CA0B-158F-4124-900C-057158060B27");
        private static readonly Guid DesktopInterface =
            new Guid("3F07F4BE-B107-441A-AF0F-39D82529072C");
        private static readonly Guid ViewCollectionService =
            new Guid("1841C6D7-4F9D-42C0-AF41-8747538F10E5");
        private static readonly Guid PublicManager =
            new Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A");

        public static VirtualDesktopBinding Ensure()
        {
            lock (Sync)
            {
                object shellObject = Activator.CreateInstance(
                    Type.GetTypeFromCLSID(ImmersiveShell));
                IServiceProvider serviceProvider = (IServiceProvider)shellObject;
                Guid service = ManagerService;
                Guid interfaceId = ManagerInterface;
                object managerObject = serviceProvider.QueryService(
                    ref service, ref interfaceId);
                IVirtualDesktopManagerInternal manager =
                    (IVirtualDesktopManagerInternal)managerObject;

                object arrayObject;
                manager.GetDesktops(out arrayObject);
                IObjectArray desktops = (IObjectArray)arrayObject;
                try
                {
                    return EnsureWithDesktops(manager, desktops);
                }
                finally
                {
                    ReleaseComObject(arrayObject);
                    ReleaseComObject(managerObject);
                    ReleaseComObject(shellObject);
                }
            }
        }

        public static void MoveWindow(IntPtr hwnd, Guid desktopGuid)
        {
            lock (Sync)
            {
                object shellObject = null;
                object managerObject = null;
                object viewsObject = null;
                object desktopObject = null;
                object viewObject = null;
                IntPtr desktopPointer = IntPtr.Zero;
                IntPtr viewPointer = IntPtr.Zero;
                try
                {
                    shellObject = Activator.CreateInstance(
                        Type.GetTypeFromCLSID(ImmersiveShell));
                    IServiceProvider serviceProvider = (IServiceProvider)shellObject;
                    Guid managerService = ManagerService;
                    Guid managerInterface = ManagerInterface;
                    managerObject = serviceProvider.QueryService(
                        ref managerService, ref managerInterface);
                    IVirtualDesktopManagerInternal manager =
                        (IVirtualDesktopManagerInternal)managerObject;

                    Guid viewService = ViewCollectionService;
                    Guid viewInterface = ViewCollectionService;
                    viewsObject = serviceProvider.QueryService(
                        ref viewService, ref viewInterface);
                    IApplicationViewCollection views =
                        (IApplicationViewCollection)viewsObject;

                    Guid targetGuid = desktopGuid;
                    desktopObject = manager.FindDesktop(ref targetGuid);
                    if (desktopObject == null)
                    {
                        throw new InvalidOperationException(
                            "The target virtual desktop was not found.");
                    }

                    int result = GetViewWithRetry(views, hwnd, out viewObject);
                    if (result != 0 || viewObject == null)
                    {
                        throw new COMException(
                            "GetViewForHwnd failed.", result);
                    }

                    desktopPointer = Marshal.GetIUnknownForObject(desktopObject);
                    viewPointer = Marshal.GetIUnknownForObject(viewObject);
                    manager.MoveViewToDesktop(viewPointer, desktopPointer);
                }
                finally
                {
                    if (viewPointer != IntPtr.Zero)
                    {
                        Marshal.Release(viewPointer);
                    }
                    if (desktopPointer != IntPtr.Zero)
                    {
                        Marshal.Release(desktopPointer);
                    }
                    ReleaseComObject(viewObject);
                    ReleaseComObject(desktopObject);
                    ReleaseComObject(viewsObject);
                    ReleaseComObject(managerObject);
                    ReleaseComObject(shellObject);
                }
            }
        }

        public static bool WindowBelongsTo(IntPtr hwnd, Guid desktopGuid)
        {
            object managerObject = Activator.CreateInstance(
                Type.GetTypeFromCLSID(PublicManager));
            try
            {
                IVirtualDesktopManager manager =
                    (IVirtualDesktopManager)managerObject;
                Guid actual;
                int result = manager.GetWindowDesktopId(hwnd, out actual);
                return result == 0 && actual == desktopGuid;
            }
            finally
            {
                ReleaseComObject(managerObject);
            }
        }

        public static void Takeover(Guid desktopGuid)
        {
            WithManager(delegate(IVirtualDesktopManagerInternal manager)
            {
                IVirtualDesktop desktop = manager.FindDesktop(ref desktopGuid);
                try
                {
                    if (desktop == null)
                    {
                        throw new InvalidOperationException(
                            "The omo-agent desktop no longer exists.");
                    }
                    IntPtr pointer = Marshal.GetIUnknownForObject(desktop);
                    try
                    {
                        manager.SwitchDesktop(pointer);
                    }
                    finally
                    {
                        Marshal.Release(pointer);
                    }
                }
                finally
                {
                    ReleaseComObject(desktop);
                }
            });
        }

        public static void Remove(Guid desktopGuid)
        {
            WithManager(delegate(IVirtualDesktopManagerInternal manager)
            {
                object arrayObject;
                manager.GetDesktops(out arrayObject);
                IObjectArray desktops = (IObjectArray)arrayObject;
                object fallbackObject = null;
                IVirtualDesktop target = null;
                try
                {
                    int count;
                    desktops.GetCount(out count);
                    if (count < 2)
                    {
                        return;
                    }
                    Guid iid = DesktopInterface;
                    desktops.GetAt(0, ref iid, out fallbackObject);
                    IVirtualDesktop fallback = (IVirtualDesktop)fallbackObject;
                    if (fallback.GetId() == desktopGuid)
                    {
                        throw new InvalidOperationException(
                            "Desktop 0 cannot be removed.");
                    }
                    target = manager.FindDesktop(ref desktopGuid);
                    if (target != null)
                    {
                        manager.RemoveDesktop(target, fallback);
                    }
                }
                finally
                {
                    ReleaseComObject(target);
                    ReleaseComObject(fallbackObject);
                    ReleaseComObject(arrayObject);
                }
            });
        }

        private delegate void ManagerAction(
            IVirtualDesktopManagerInternal manager);

        private static void WithManager(ManagerAction action)
        {
            lock (Sync)
            {
                object shellObject = null;
                object managerObject = null;
                try
                {
                    shellObject = Activator.CreateInstance(
                        Type.GetTypeFromCLSID(ImmersiveShell));
                    IServiceProvider provider = (IServiceProvider)shellObject;
                    Guid service = ManagerService;
                    Guid interfaceId = ManagerInterface;
                    managerObject = provider.QueryService(
                        ref service, ref interfaceId);
                    action((IVirtualDesktopManagerInternal)managerObject);
                }
                finally
                {
                    ReleaseComObject(managerObject);
                    ReleaseComObject(shellObject);
                }
            }
        }

        private static int GetViewWithRetry(
            IApplicationViewCollection views,
            IntPtr hwnd,
            out object view)
        {
            int attempt;
            int result = unchecked((int)0x8002802B);
            view = null;
            for (attempt = 0; attempt < 50; attempt++)
            {
                try
                {
                    result = views.GetViewForHwnd(hwnd, out view);
                    if (result == 0 && view != null)
                    {
                        return result;
                    }
                }
                catch (COMException error)
                {
                    result = error.ErrorCode;
                }
                Thread.Sleep(100);
            }
            return result;
        }

        private static VirtualDesktopBinding EnsureWithDesktops(
            IVirtualDesktopManagerInternal manager,
            IObjectArray desktops)
        {
            int count;
            desktops.GetCount(out count);
            List<IVirtualDesktop> entries = ReadDesktops(desktops, count);
            try
            {
                bool namesWork = VirtualDesktopName.Probe(entries);
                if (namesWork)
                {
                    try
                    {
                        IVirtualDesktop named = VirtualDesktopName.Find(entries);
                        if (named != null)
                        {
                            return Bind(named, "name", true);
                        }
                    }
                    catch (Exception error)
                    {
                        Logger.Write("desktop.get_name_unavailable", error);
                        namesWork = false;
                    }
                }

                IVirtualDesktop saved = FindSavedDesktop(manager, entries);
                if (saved != null)
                {
                    return Bind(saved, "guid", namesWork);
                }

                IVirtualDesktop created = manager.CreateDesktop();
                entries.Add(created);
                if (namesWork)
                {
                    VirtualDesktopName.TrySet(manager, created);
                }
                return Bind(created, namesWork ? "name" : "guid", namesWork);
            }
            finally
            {
                int index;
                for (index = 0; index < entries.Count; index++)
                {
                    ReleaseComObject(entries[index]);
                }
            }
        }

        private static List<IVirtualDesktop> ReadDesktops(
            IObjectArray desktops,
            int count)
        {
            List<IVirtualDesktop> result = new List<IVirtualDesktop>();
            int index;
            for (index = 0; index < count; index++)
            {
                object desktopObject;
                Guid iid = DesktopInterface;
                desktops.GetAt(index, ref iid, out desktopObject);
                result.Add((IVirtualDesktop)desktopObject);
            }
            return result;
        }

        private static IVirtualDesktop FindSavedDesktop(
            IVirtualDesktopManagerInternal manager,
            List<IVirtualDesktop> desktops)
        {
            Guid savedGuid;
            if (!VirtualDesktopState.TryRead(out savedGuid))
            {
                return null;
            }

            int index;
            for (index = 0; index < desktops.Count; index++)
            {
                if (desktops[index].GetId() == savedGuid)
                {
                    return desktops[index];
                }
            }

            try
            {
                IVirtualDesktop found = manager.FindDesktop(ref savedGuid);
                if (found != null && found.GetId() == savedGuid)
                {
                    desktops.Add(found);
                    return found;
                }
                ReleaseComObject(found);
            }
            catch (COMException)
            {
            }
            return null;
        }

        private static VirtualDesktopBinding Bind(
            IVirtualDesktop desktop,
            string bindingMode,
            bool nameAvailable)
        {
            Guid id = desktop.GetId();
            VirtualDesktopState.Write(id);
            VirtualDesktopBinding binding = new VirtualDesktopBinding();
            binding.DesktopGuid = id;
            binding.BindingMode = bindingMode;
            binding.NameAvailable = nameAvailable;
            return binding;
        }

        private static void ReleaseComObject(object value)
        {
            if (value != null && Marshal.IsComObject(value))
            {
                Marshal.ReleaseComObject(value);
            }
        }

    }
}
