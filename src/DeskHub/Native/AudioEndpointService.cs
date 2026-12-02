using System.Runtime.InteropServices;
using DeskHub.Services;

namespace DeskHub.Native;

/// <summary>An active Windows audio playback endpoint (speakers, headphones, monitor, etc.).</summary>
internal sealed record AudioPlaybackDevice(string Id, string FriendlyName, bool IsDefault);

/// <summary>
/// Pure COM Windows Core Audio endpoint enumerator &amp; default-output switcher
/// (IMMDeviceEnumerator + IPolicyConfig) — zero NuGet dependencies, live device notifications.
/// </summary>
internal sealed class AudioEndpointService : IDisposable
{
    private const int ERender = 0;
    private const int DeviceStateActive = 0x00000001;
    private const int ERoleConsole = 0;
    private const int ERoleMultimedia = 1;
    private const int ERoleCommunications = 2;

    private static readonly PropertyKey PkeyDeviceFriendlyName = new(
        new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);

    private readonly IMMDeviceEnumerator? _enumerator;
    private readonly NotificationClient? _client;
    private bool _disposed;

    public AudioEndpointService()
    {
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"));
            if (type is not null && Activator.CreateInstance(type) is IMMDeviceEnumerator enumerator)
            {
                _enumerator = enumerator;
                _client = new NotificationClient(() => AudioDevicesChanged?.Invoke(this, EventArgs.Empty));
                _enumerator.RegisterEndpointNotificationCallback(_client);
            }
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"AudioEndpointService init skipped: {ex.Message}");
        }
    }

    /// <summary>Raised on a COM callback thread whenever default playback device or endpoint state changes.</summary>
    public event EventHandler? AudioDevicesChanged;

    public string? GetDefaultPlaybackId()
    {
        if (_disposed || _enumerator is null) return null;
        try
        {
            if (_enumerator.GetDefaultAudioEndpoint(ERender, ERoleMultimedia, out var dev) == 0 && dev is not null)
            {
                try
                {
                    return dev.GetId(out var id) == 0 ? id : null;
                }
                finally
                {
                    Marshal.ReleaseComObject(dev);
                }
            }
        }
        catch (Exception)
        {
        }
        return null;
    }

    public List<AudioPlaybackDevice> GetPlaybackDevices()
    {
        var list = new List<AudioPlaybackDevice>();
        if (_disposed || _enumerator is null) return list;

        var defaultId = GetDefaultPlaybackId();
        try
        {
            if (_enumerator.EnumAudioEndpoints(ERender, DeviceStateActive, out var collection) != 0 || collection is null)
            {
                return list;
            }

            try
            {
                if (collection.GetCount(out var count) != 0) return list;
                for (uint i = 0; i < count; i++)
                {
                    if (collection.Item(i, out var dev) != 0 || dev is null) continue;
                    try
                    {
                        if (dev.GetId(out var id) != 0 || string.IsNullOrEmpty(id)) continue;
                        var name = ReadFriendlyName(dev);
                        if (string.IsNullOrWhiteSpace(name)) continue;
                        list.Add(new AudioPlaybackDevice(id, name, string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase)));
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(dev);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(collection);
            }
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"AudioEndpointService enumerate failed: {ex.Message}");
        }

        return list;
    }

    public bool SetDefaultPlaybackDevice(string endpointId)
    {
        if (_disposed || string.IsNullOrWhiteSpace(endpointId)) return false;

        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9"));
            if (type is null || Activator.CreateInstance(type) is not IPolicyConfig policy)
            {
                return false;
            }

            try
            {
                var r1 = policy.SetDefaultEndpoint(endpointId, ERoleConsole);
                var r2 = policy.SetDefaultEndpoint(endpointId, ERoleMultimedia);
                var r3 = policy.SetDefaultEndpoint(endpointId, ERoleCommunications);
                return r1 == 0 || r2 == 0 || r3 == 0;
            }
            finally
            {
                Marshal.ReleaseComObject(policy);
            }
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"SetDefaultPlaybackDevice failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>Matches a DeskHub Bluetooth audio device to its active Windows playback endpoint.</summary>
    public AudioPlaybackDevice? FindMatchingEndpoint(DeskDevice device, IReadOnlyList<AudioPlaybackDevice>? cached = null)
    {
        var endpoints = cached ?? GetPlaybackDevices();
        if (endpoints.Count == 0) return null;

        var candidates = new[] { device.DisplayName, device.DefaultModelName }
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Prefer Stereo/Headphones A2DP endpoint over Hands-Free AG Audio when both exist.
        AudioPlaybackDevice? best = null;
        var bestScore = -1;
        foreach (var ep in endpoints)
        {
            foreach (var name in candidates)
            {
                if (!ep.FriendlyName.Contains(name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var score = 10;
                if (ep.FriendlyName.Contains("Stereo", StringComparison.OrdinalIgnoreCase) ||
                    ep.FriendlyName.Contains("Headphones", StringComparison.OrdinalIgnoreCase))
                {
                    score += 5;
                }
                if (ep.FriendlyName.Contains("Hands-Free", StringComparison.OrdinalIgnoreCase))
                {
                    score -= 6;
                }
                if (ep.IsDefault)
                {
                    score += 1;
                }
                if (score > bestScore)
                {
                    bestScore = score;
                    best = ep;
                }
            }
        }

        return best;
    }

    /// <summary>
    /// Picks the best connected audio device matching <paramref name="predicate"/>:
    /// prefers whichever matching device is currently the default Windows playback output,
    /// falling back to the first matching device in list order.
    /// </summary>
    public DeskDevice? PickPreferredAudioDevice(IEnumerable<DeskDevice> devices, Func<DeskDevice, bool> predicate)
    {
        var matching = devices.Where(d => d.Connected && predicate(d)).ToList();
        if (matching.Count == 0) return null;
        if (matching.Count == 1) return matching[0];

        var endpoints = GetPlaybackDevices();
        if (endpoints.Count > 0)
        {
            foreach (var dev in matching)
            {
                if (FindMatchingEndpoint(dev, endpoints) is { IsDefault: true })
                {
                    return dev;
                }
            }
        }
        return matching[0];
    }

    private static string? ReadFriendlyName(IMMDevice dev)
    {
        if (dev.OpenPropertyStore(0 /* STGM_READ */, out var store) != 0 || store is null)
        {
            return null;
        }
        try
        {
            var key = PkeyDeviceFriendlyName;
            if (store.GetValue(ref key, out var prop) != 0)
            {
                return null;
            }
            try
            {
                return prop.vt == 31 /* VT_LPWSTR */ && prop.pwszVal != IntPtr.Zero
                    ? Marshal.PtrToStringUni(prop.pwszVal)
                    : null;
            }
            finally
            {
                PropVariantClear(ref prop);
            }
        }
        finally
        {
            Marshal.ReleaseComObject(store);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_enumerator is not null)
            {
                if (_client is not null)
                {
                    _enumerator.UnregisterEndpointNotificationCallback(_client);
                }
                Marshal.ReleaseComObject(_enumerator);
            }
        }
        catch (Exception)
        {
        }
    }

    // ---- COM declarations ----------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey(Guid fmtid, uint pid)
    {
        public Guid FmtId = fmtid;
        public uint Pid = pid;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr pwszVal;
        [FieldOffset(16)] public ulong padding;
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pvar);

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IMMDeviceCollection ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);
        [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient pClient);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient pClient);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint pcDevices);
        [PreserveSig] int Item(uint nDevice, out IMMDevice ppDevice);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        [PreserveSig] int OpenPropertyStore(int stgmAccess, out IPropertyStore ppProperties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
        [PreserveSig] int GetState(out int pdwState);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint cProps);
        [PreserveSig] int GetAt(uint iProp, out PropertyKey pkey);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant pv);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant propvar);
        [PreserveSig] int Commit();
    }

    [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMNotificationClient
    {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int newState);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string deviceId);
        [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string defaultDeviceId);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string deviceId, PropertyKey key);
    }

    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat(string pszDeviceName, IntPtr ppFormat);
        [PreserveSig] int GetDeviceFormat(string pszDeviceName, bool bDefault, IntPtr ppFormat);
        [PreserveSig] int ResetDeviceFormat(string pszDeviceName);
        [PreserveSig] int SetDeviceFormat(string pszDeviceName, IntPtr pEndpointFormat, IntPtr mixFormat);
        [PreserveSig] int GetProcessingPeriod(string pszDeviceName, bool bDefault, IntPtr pmftDefaultPeriod, IntPtr pmftMinimumPeriod);
        [PreserveSig] int SetProcessingPeriod(string pszDeviceName, IntPtr pmftPeriod);
        [PreserveSig] int GetShareMode(string pszDeviceName, IntPtr pMode);
        [PreserveSig] int SetShareMode(string pszDeviceName, IntPtr mode);
        [PreserveSig] int GetPropertyValue(string pszDeviceName, bool bFxStore, IntPtr key, IntPtr pv);
        [PreserveSig] int SetPropertyValue(string pszDeviceName, bool bFxStore, IntPtr key, IntPtr pv);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int role);
        [PreserveSig] int SetEndpointVisibility(string pszDeviceName, bool bVisible);
    }

    private sealed class NotificationClient(Action onChanged) : IMMNotificationClient
    {
        public int OnDeviceStateChanged(string deviceId, int newState) { onChanged(); return 0; }
        public int OnDeviceAdded(string deviceId) { onChanged(); return 0; }
        public int OnDeviceRemoved(string deviceId) { onChanged(); return 0; }
        public int OnDefaultDeviceChanged(int flow, int role, string defaultDeviceId)
        {
            if (flow == ERender && role == ERoleMultimedia) onChanged();
            return 0;
        }
        public int OnPropertyValueChanged(string deviceId, PropertyKey key) => 0;
    }
}
