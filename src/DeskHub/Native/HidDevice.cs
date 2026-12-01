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

/// <summary>A discovered Logitech USB HID++ 2.0 interface (Lightspeed, Unifying, Logi Bolt, or direct wired).</summary>
internal sealed record LogitechHidppEndpoint(ushort ProductId, string Path, bool SupportsLongReports, bool IsReceiver);

internal static class LogitechHidDevice
{
    /// <summary>
    /// Scans present Logitech USB HID interfaces (VID 0x046D, UsagePage 0xFF00) exposing
    /// HID++ long (20-byte, Usage 0x0002) or short (7-byte, Usage 0x0001) collections.
    /// Prefers the 20-byte long interface per PID when both exist.
    /// </summary>
    public static List<LogitechHidppEndpoint> EnumerateHidppEndpoints()
    {
        var vidTag = $"vid_{DeskHub.Core.Logitech.LogitechModels.VendorId:x4}&pid_";
        var byPid = new Dictionary<ushort, LogitechHidppEndpoint>();

        foreach (var path in HidDevice.EnumerateHidPaths())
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

            if (!HidDevice.TryGetCaps(path, out var caps))
            {
                continue;
            }

            // Logitech HID++ uses vendor-defined usage page 0xFF00 (long=0x0002/20B, short=0x0001/7B).
            if (caps.UsagePage != 0xFF00)
            {
                continue;
            }

            var isLong = caps.OutputReportByteLength >= DeskHub.Core.Logitech.HidppReport.LongLength &&
                         caps.InputReportByteLength >= DeskHub.Core.Logitech.HidppReport.LongLength;
            var isShort = caps.OutputReportByteLength >= DeskHub.Core.Logitech.HidppReport.ShortLength &&
                          caps.InputReportByteLength >= DeskHub.Core.Logitech.HidppReport.ShortLength;
            if (!isLong && !isShort)
            {
                continue;
            }

            var ep = new LogitechHidppEndpoint(
                pid, path, isLong, DeskHub.Core.Logitech.LogitechModels.IsReceiverPid(pid));

            if (!byPid.TryGetValue(pid, out var existing) || (!existing.SupportsLongReports && ep.SupportsLongReports))
            {
                byPid[pid] = ep;
            }
        }

        return [.. byPid.Values];
    }

    public static DeskHub.Core.Logitech.IHidppChannel? Open(ushort productId)
    {
        var ep = EnumerateHidppEndpoints().FirstOrDefault(e => e.ProductId == productId);
        return ep is null ? null : OpenEndpoint(ep);
    }

    public static DeskHub.Core.Logitech.IHidppChannel? OpenEndpoint(LogitechHidppEndpoint endpoint)
    {
        try
        {
            return new HidppUsbChannel(endpoint.Path, endpoint.SupportsLongReports);
        }
        catch (IOException)
        {
            return null;
        }
    }
}

/// <summary>Overlapped Win32 ReadFile/WriteFile channel for Logitech HID++ 2.0 reports with clean timeouts.</summary>
internal sealed class HidppUsbChannel : DeskHub.Core.Logitech.IHidppChannel
{
    private readonly SafeFileHandle _handle;
    private readonly IntPtr _readEvent;
    private readonly IntPtr _writeEvent;
    private readonly int _reportLength;
    private bool _disposed;

    public HidppUsbChannel(string path, bool supportsLongReports)
    {
        SupportsLongReports = supportsLongReports;
        _reportLength = supportsLongReports
            ? DeskHub.Core.Logitech.HidppReport.LongLength
            : DeskHub.Core.Logitech.HidppReport.ShortLength;

        _handle = NativeMethods.CreateFile(
            path,
            NativeMethods.GENERIC_READ | NativeMethods.GENERIC_WRITE,
            NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE,
            IntPtr.Zero,
            NativeMethods.OPEN_EXISTING,
            NativeMethods.FILE_FLAG_OVERLAPPED,
            IntPtr.Zero);

        if (_handle.IsInvalid)
        {
            var err = Marshal.GetLastWin32Error();
            _handle.Dispose();
            throw new IOException(new Win32Exception(err).Message);
        }

        _readEvent = NativeMethods.CreateEvent(IntPtr.Zero, true, false, null);
        _writeEvent = NativeMethods.CreateEvent(IntPtr.Zero, true, false, null);
    }

    public bool SupportsLongReports { get; }

    public void Write(byte[] report)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var buf = report;
        if (buf.Length != _reportLength)
        {
            buf = new byte[_reportLength];
            Array.Copy(report, buf, Math.Min(report.Length, _reportLength));
        }

        var overlapped = new System.Threading.NativeOverlapped { EventHandle = _writeEvent };
        if (!NativeMethods.WriteFile(_handle, buf, buf.Length, out _, ref overlapped))
        {
            var err = Marshal.GetLastWin32Error();
            if (err != NativeMethods.ERROR_IO_PENDING)
            {
                throw new IOException(new Win32Exception(err).Message);
            }

            if (NativeMethods.WaitForSingleObject(_writeEvent, 500) != NativeMethods.WAIT_OBJECT_0)
            {
                NativeMethods.CancelIoEx(_handle, IntPtr.Zero);
                throw new IOException("HID++ write timed out.");
            }

            if (!NativeMethods.GetOverlappedResult(_handle, ref overlapped, out _, false))
            {
                throw new IOException(new Win32Exception(Marshal.GetLastWin32Error()).Message);
            }
        }
    }

    public byte[]? Read(int timeoutMs)
    {
        if (_disposed) return null;

        var buf = new byte[_reportLength];
        var overlapped = new System.Threading.NativeOverlapped { EventHandle = _readEvent };
        if (!NativeMethods.ReadFile(_handle, buf, buf.Length, out var read, ref overlapped))
        {
            var err = Marshal.GetLastWin32Error();
            if (err != NativeMethods.ERROR_IO_PENDING)
            {
                throw new IOException(new Win32Exception(err).Message);
            }

            var wait = NativeMethods.WaitForSingleObject(_readEvent, (uint)Math.Max(1, timeoutMs));
            if (wait != NativeMethods.WAIT_OBJECT_0)
            {
                NativeMethods.CancelIoEx(_handle, IntPtr.Zero);
                NativeMethods.GetOverlappedResult(_handle, ref overlapped, out _, true);
                return null;
            }

            if (!NativeMethods.GetOverlappedResult(_handle, ref overlapped, out read, false))
            {
                return null;
            }
        }

        return read > 0 ? buf[..read] : null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { NativeMethods.CancelIoEx(_handle, IntPtr.Zero); } catch { }
        _handle.Dispose();
        if (_readEvent != IntPtr.Zero) NativeMethods.CloseHandle(_readEvent);
        if (_writeEvent != IntPtr.Zero) NativeMethods.CloseHandle(_writeEvent);
    }
}
