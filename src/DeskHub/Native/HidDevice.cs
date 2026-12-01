using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

using DeskHub.Core.Razer;

namespace DeskHub.Native;

/// <summary>Finds the Viper receiver's Razer control collection and opens it.</summary>
internal static class HidDevice
{
    public static string? FindViperPath() => FindRazerPath(ViperCommands.ProductId);

    /// <summary>
    /// Returns the device path of a Razer mouse's control collection:
    /// usage page 0x0001, usage 0x0002 (mouse), 91-byte feature reports.
    /// </summary>
    public static string? FindRazerPath(ushort productId)
    {
        var vidPid = $"vid_{ViperCommands.VendorId:x4}&pid_{productId:x4}";
        string? fallback = null;

        foreach (var path in EnumerateHidPaths())
        {
            if (!path.Contains(vidPid, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!TryGetCaps(path, out var caps) || caps.FeatureReportByteLength != RazerReport.Length)
            {
                continue;
            }

            if (caps.UsagePage == 0x0001 && caps.Usage == 0x0002)
            {
                return path;
            }
            fallback ??= path;
        }

        return fallback;
    }

    public static IFeatureChannel? OpenViper() => OpenRazer(ViperCommands.ProductId);

    public static IFeatureChannel? OpenRazer(ushort productId)
    {
        var path = FindRazerPath(productId);
        return path is null ? null : new HidFeatureChannel(path);
    }

    /// <summary>
    /// Scans all present USB HID devices for Razer mice (VID 1532) exposing a 91-byte Razer feature report.
    /// </summary>
    public static List<ushort> EnumerateConnectedRazerPids()
    {
        var vidTag = $"vid_{ViperCommands.VendorId:x4}&pid_";
        var found = new HashSet<ushort>();

        foreach (var path in EnumerateHidPaths())
        {
            var idx = path.IndexOf(vidTag, StringComparison.OrdinalIgnoreCase);
            if (idx < 0 || idx + vidTag.Length + 4 > path.Length)
            {
                continue;
            }

            var hex = path.AsSpan(idx + vidTag.Length, 4);
            if (!ushort.TryParse(hex, System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out var pid))
            {
                continue;
            }

            if (found.Contains(pid))
            {
                continue;
            }

            if (TryGetCaps(path, out var caps) && caps.FeatureReportByteLength == RazerReport.Length)
            {
                found.Add(pid);
            }
        }

        return [.. found];
    }

    internal static IEnumerable<string> EnumerateHidPaths()
    {
        NativeMethods.HidD_GetHidGuid(out var hidGuid);
        var set = NativeMethods.SetupDiGetClassDevs(
            ref hidGuid, IntPtr.Zero, IntPtr.Zero,
            NativeMethods.DIGCF_PRESENT | NativeMethods.DIGCF_DEVICEINTERFACE);
        if (set == NativeMethods.InvalidHandleValue)
        {
            yield break;
        }

        try
        {
            for (uint index = 0; ; index++)
            {
                var data = new NativeMethods.SP_DEVICE_INTERFACE_DATA
                {
                    cbSize = Marshal.SizeOf<NativeMethods.SP_DEVICE_INTERFACE_DATA>(),
                };
                if (!NativeMethods.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, index, ref data))
                {
                    break;
                }

                var path = GetInterfacePath(set, ref data);
                if (path is not null)
                {
                    yield return path;
                }
            }
        }
        finally
        {
            NativeMethods.SetupDiDestroyDeviceInfoList(set);
        }
    }

    private static string? GetInterfacePath(IntPtr set, ref NativeMethods.SP_DEVICE_INTERFACE_DATA data)
    {
        NativeMethods.SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out var required, IntPtr.Zero);
        if (required == 0)
        {
            return null;
        }

        var buffer = Marshal.AllocHGlobal((int)required);
        try
        {
            // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W: 8 on 64-bit, 6 on 32-bit.
            Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6);
            if (!NativeMethods.SetupDiGetDeviceInterfaceDetail(set, ref data, buffer, required, out _, IntPtr.Zero))
            {
                return null;
            }
            return Marshal.PtrToStringUni(buffer + 4);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    internal static bool TryGetCaps(string path, out NativeMethods.HIDP_CAPS caps)
    {
        caps = default;
        // Zero access is enough to read capabilities, even for collections Windows holds open.
        using var handle = NativeMethods.CreateFile(
            path, 0, NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE,
            IntPtr.Zero, NativeMethods.OPEN_EXISTING, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            return false;
        }

        if (!NativeMethods.HidD_GetPreparsedData(handle, out var preparsed))
        {
            return false;
        }

        try
        {
            return NativeMethods.HidP_GetCaps(preparsed, out caps) == NativeMethods.HIDP_STATUS_SUCCESS;
        }
        finally
        {
            NativeMethods.HidD_FreePreparsedData(preparsed);
        }
    }
}

internal sealed class HidFeatureChannel : IFeatureChannel
{
    private readonly SafeFileHandle _handle;

    public HidFeatureChannel(string path)
    {
        // Prefer write access; fall back to zero access, which still allows feature
        // reports on the mouse collection that Windows itself keeps open.
        _handle = NativeMethods.CreateFile(
            path, NativeMethods.GENERIC_WRITE, NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE,
            IntPtr.Zero, NativeMethods.OPEN_EXISTING, 0, IntPtr.Zero);
        if (_handle.IsInvalid)
        {
            _handle.Dispose();
            _handle = NativeMethods.CreateFile(
                path, 0, NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE,
                IntPtr.Zero, NativeMethods.OPEN_EXISTING, 0, IntPtr.Zero);
        }
        if (_handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            _handle.Dispose();
            throw new IOException(new Win32Exception(error).Message);
        }
    }

    public void SetFeature(byte[] report)
    {
        if (!NativeMethods.HidD_SetFeature(_handle, report, report.Length))
        {
            throw new IOException(new Win32Exception(Marshal.GetLastWin32Error()).Message);
        }
    }

    public void GetFeature(byte[] report)
    {
        if (!NativeMethods.HidD_GetFeature(_handle, report, report.Length))
        {
            throw new IOException(new Win32Exception(Marshal.GetLastWin32Error()).Message);
        }
    }

    public void Dispose() => _handle.Dispose();
}
