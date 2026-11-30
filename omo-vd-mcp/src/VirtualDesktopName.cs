using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace OmoVirtualDesktopMcp
{
    internal static class VirtualDesktopName
    {
        private const string Expected = "omo-agent";

        public static bool Probe(List<IVirtualDesktop> desktops)
        {
            if (desktops.Count == 0)
            {
                return false;
            }

            try
            {
                string ignored = Read(desktops[0]);
                return IsSane(ignored);
            }
            catch (Exception error)
            {
                Logger.Write("desktop.get_name_unavailable", error);
                return false;
            }
        }

        public static IVirtualDesktop Find(List<IVirtualDesktop> desktops)
        {
            int index;
            for (index = 0; index < desktops.Count; index++)
            {
                string name = Read(desktops[index]);
                if (!IsSane(name))
                {
                    throw new InvalidOperationException(
                        "A virtual desktop returned an invalid name.");
                }
                if (String.Equals(name, Expected, StringComparison.Ordinal))
                {
                    return desktops[index];
                }
            }
            return null;
        }

        public static void TrySet(
            IVirtualDesktopManagerInternal manager,
            IVirtualDesktop desktop)
        {
            IntPtr value = IntPtr.Zero;
            try
            {
                int result = VirtualDesktopNative.WindowsCreateString(
                    Expected, Expected.Length, out value);
                Marshal.ThrowExceptionForHR(result);
                manager.SetDesktopName(desktop, value);
            }
            catch (Exception error)
            {
                Logger.Write("desktop.set_name_failed", error);
            }
            finally
            {
                if (value != IntPtr.Zero)
                {
                    VirtualDesktopNative.WindowsDeleteString(value);
                }
            }
        }

        private static string Read(IVirtualDesktop desktop)
        {
            IntPtr value = desktop.GetName();
            if (value == IntPtr.Zero)
            {
                return String.Empty;
            }

            uint length;
            IntPtr buffer = VirtualDesktopNative.WindowsGetStringRawBuffer(
                value, out length);
            if (buffer == IntPtr.Zero || length > 1024)
            {
                throw new InvalidOperationException("Invalid desktop name HSTRING.");
            }
            return Marshal.PtrToStringUni(buffer, checked((int)length));
        }

        private static bool IsSane(string value)
        {
            if (value == null || value.Length > 1024)
            {
                return false;
            }

            int index;
            for (index = 0; index < value.Length; index++)
            {
                char character = value[index];
                if ((character < 32 && character != '\t') ||
                    (Char.IsSurrogate(character) &&
                     (index + 1 >= value.Length ||
                      !Char.IsSurrogatePair(character, value[index + 1]))))
                {
                    return false;
                }
                if (Char.IsHighSurrogate(character))
                {
                    index++;
                }
            }
            return true;
        }
    }
}
