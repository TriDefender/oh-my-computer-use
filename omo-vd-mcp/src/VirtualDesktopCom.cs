using System;
using System.Runtime.InteropServices;

namespace OmoVirtualDesktopMcp
{
    internal static class VirtualDesktopNative
    {
        [DllImport("combase.dll")]
        internal static extern IntPtr WindowsGetStringRawBuffer(
            IntPtr value,
            out uint length);

        [DllImport("combase.dll", CharSet = CharSet.Unicode)]
        internal static extern int WindowsCreateString(
            string source,
            int length,
            out IntPtr value);

        [DllImport("combase.dll")]
        internal static extern int WindowsDeleteString(IntPtr value);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
    internal interface IServiceProvider
    {
        [return: MarshalAs(UnmanagedType.Interface)]
        object QueryService(ref Guid service, ref Guid riid);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
    [Guid("372E1D3B-38D3-42E4-A15B-8AB2B178F513")]
    internal interface IApplicationView
    {
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("1841C6D7-4F9D-42C0-AF41-8747538F10E5")]
    internal interface IApplicationViewCollection
    {
        int GetViews(out IntPtr array);
        int GetViewsByZOrder(out IntPtr array);
        int GetViewsByAppUserModelId(string id, out IntPtr array);
        int GetViewForHwnd(
            IntPtr hwnd,
            [MarshalAs(UnmanagedType.Interface)] out object view);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("53F5CA0B-158F-4124-900C-057158060B27")]
    internal interface IVirtualDesktopManagerInternal
    {
        int GetCount();
        void MoveViewToDesktop(IntPtr view, IntPtr desktop);
        bool CanViewMoveDesktops(IntPtr view);
        [return: MarshalAs(UnmanagedType.Interface)]
        object GetCurrentDesktop();
        void GetDesktops([MarshalAs(UnmanagedType.Interface)] out object desktops);
        [PreserveSig]
        int GetAdjacentDesktop(IntPtr from, int direction, out IntPtr adjacent);
        void SwitchDesktop(IntPtr desktop);
        void ReservedDesktopChangeAndMoveForegroundView(IntPtr desktop);
        [return: MarshalAs(UnmanagedType.Interface)]
        IVirtualDesktop CreateDesktop();
        void MoveDesktop(IVirtualDesktop desktop, int index);
        void RemoveDesktop(IVirtualDesktop desktop, IVirtualDesktop fallback);
        [return: MarshalAs(UnmanagedType.Interface)]
        IVirtualDesktop FindDesktop(ref Guid desktopId);
        void GetDesktopSwitchIncludeExcludeViews(
            IVirtualDesktop desktop,
            out IntPtr includeViews,
            out IntPtr excludeViews);
        void SetDesktopName(IVirtualDesktop desktop, IntPtr name);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("3F07F4BE-B107-441A-AF0F-39D82529072C")]
    internal interface IVirtualDesktop
    {
        bool IsViewVisible(IntPtr view);
        Guid GetId();
        IntPtr GetName();
        IntPtr GetWallpaperPath();
        bool IsRemote();
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9")]
    internal interface IObjectArray
    {
        void GetCount(out int count);
        void GetAt(
            int index,
            ref Guid iid,
            [MarshalAs(UnmanagedType.Interface)] out object value);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B")]
    internal interface IVirtualDesktopManager
    {
        [PreserveSig]
        int IsWindowOnCurrentVirtualDesktop(
            IntPtr topLevelWindow,
            [MarshalAs(UnmanagedType.Bool)] out bool onCurrentDesktop);
        [PreserveSig]
        int GetWindowDesktopId(IntPtr topLevelWindow, out Guid desktopId);
        [PreserveSig]
        int MoveWindowToDesktop(IntPtr topLevelWindow, ref Guid desktopId);
    }
}
