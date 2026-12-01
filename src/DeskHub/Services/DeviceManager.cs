using DeskHub.Core.Devices;
using DeskHub.Core.Logitech;
using DeskHub.Core.Nothing;
using DeskHub.Core.Razer;
using DeskHub.Core.Samsung;
using DeskHub.Core.Soundcore;
using DeskHub.Native;

namespace DeskHub.Services;

/// <summary>A peripheral found during USB HID / Bluetooth scanning in the Add Device flow.</summary>
internal sealed record DiscoveredDevice(
    string Id,
    DeviceKind Kind,
    string ModelId,
    string Name,
    ulong BluetoothAddress,
    ushort UsbPid,
    bool Connected,
    string? BuiltInArtKey,
    bool AlreadyAdded,
    byte HidppDeviceIndex = HidppReport.DirectDeviceIndex)
{
    public bool IsFullControl => Kind != DeviceKind.GenericBluetooth;
}

/// <summary>
/// Manages the user's dynamic list of DeskHub peripherals: first-run auto-detection / migration,
/// live USB + Bluetooth scanning, Add/Remove/Rename/Reorder/Custom-Art persistence, and event fan-out.
/// </summary>
internal sealed class DeviceManager : IDisposable
{
    private readonly AppSettings _settings;
    private readonly List<DeskDevice> _devices = [];
    private bool _disposed;

    public DeviceManager(AppSettings settings)
    {
        _settings = settings;
        RazerArtService.ArtReady += OnRazerArtReady;
    }

    private void OnRazerArtReady(ushort canonicalPid)
    {
        if (_disposed)
        {
            return;
        }
        foreach (var device in _devices)
        {
            if (device.Kind == DeviceKind.RazerMouse &&
                device.RazerSpec is not null &&
                RazerArtUrls.CanonicalPid(device.RazerSpec.ProductId) == canonicalPid)
            {
                DeviceUpdated?.Invoke(this, device);
            }
        }
    }

    public IReadOnlyList<DeskDevice> Devices => _devices;

    public event EventHandler? RosterChanged;
    public event EventHandler<DeskDevice>? DeviceUpdated;
    public event EventHandler<(DeskDevice Device, DpiChange Change)>? DpiChanged;
    public event EventHandler<(DeskDevice Device, NothingAncMode Mode)>? NothingAncChanged;
    public event EventHandler<(DeskDevice Device, BudsNoiseMode Mode)>? BudsNoiseChanged;
    public event EventHandler<(DeskDevice Device, SoundcoreAmbientMode Mode)>? SoundcoreAmbientChanged;
    public event EventHandler<(string Glyph, string Text)>? ConnectedToastRequested;
    public event EventHandler<(string Title, string Body)>? LowBatteryNotification;

    public DeskDevice? FindById(string? id) =>
        string.IsNullOrEmpty(id) ? null : _devices.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.Ordinal));

    /// <summary>
    /// Loads the saved device list from settings.json, or runs first-run auto-discovery / v0.3.x
    /// migration when no device list has been saved yet.
    /// </summary>
    public void Initialize()
    {
        if (_settings.Devices is null)
        {
            _settings.Devices = AutoDiscoverInitialDevices();
            MigrateLegacyTrayPin();
            _settings.Save();
        }
        else if (string.IsNullOrEmpty(_settings.TrayPinnedDeviceId) && _settings.TrayPinnedDevice != TrayPinnedDevice.None)
        {
            MigrateLegacyTrayPin();
            _settings.Save();
        }

        foreach (var saved in _settings.Devices)
        {
            if (string.IsNullOrWhiteSpace(saved.Id) || _devices.Any(d => d.Id == saved.Id))
            {
                continue;
            }
            AttachAndStart(saved);
        }
    }

    private List<SavedDevice> AutoDiscoverInitialDevices()
    {
        var list = new List<SavedDevice>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);

        void TryAdd(SavedDevice dev)
        {
            if (seenIds.Add(dev.Id))
            {
                list.Add(dev);
            }
        }

        // 1. Connected Razer wireless mice via USB HID.
        try
        {
            foreach (var pid in HidDevice.EnumerateConnectedRazerPids())
            {
                var spec = DeviceCatalog.FindRazerByPid(pid);
                if (spec is null)
                {
                    continue;
                }
                TryAdd(new SavedDevice
                {
                    Id = DeviceCatalog.MakeRazerId(spec.ProductId),
                    Kind = DeviceKind.RazerMouse,
                    ModelId = spec.ModelId,
                    DisplayName = spec.DefaultName,
                    UsbPid = spec.ProductId,
                });
            }
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"Initial Razer scan error: {ex.Message}");
        }

        // 1b. Connected Logitech HID++ 2.0 mice (Lightspeed, Unifying, Logi Bolt, wired).
        try
        {
            foreach (var ep in LogitechHidDevice.EnumerateHidppEndpoints())
            {
                using var ch = LogitechHidDevice.OpenEndpoint(ep);
                if (ch is null) continue;
                foreach (var probed in LogitechMouse.ProbeChannel(ch, ep.IsReceiver))
                {
                    var spec = LogitechModels.MatchByNameOrPid(probed.Name, ep.ProductId);
                    TryAdd(new SavedDevice
                    {
                        Id = DeviceCatalog.MakeLogitechId(ep.ProductId, probed.DeviceIndex),
                        Kind = DeviceKind.LogitechMouse,
                        ModelId = spec.ModelId,
                        DisplayName = string.IsNullOrWhiteSpace(probed.Name) ? spec.DefaultName : probed.Name,
                        UsbPid = ep.ProductId,
                        HidppDeviceIndex = probed.DeviceIndex,
                    });
                }
            }
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"Initial Logitech scan error: {ex.Message}");
        }

        // 2. Paired supported Bluetooth audio gear (Nothing/CMF, Samsung Galaxy Buds, Soundcore).
        try
        {
            foreach (var bt in BluetoothRfcomm.EnumeratePairedDevices())
            {
                var info = DeviceCatalog.ClassifyBluetooth(bt.Name, bt.Services);
                if (info.Kind == DeviceKind.GenericBluetooth)
                {
                    continue;
                }
                TryAdd(new SavedDevice
                {
                    Id = DeviceCatalog.MakeBluetoothId(bt.Address),
                    Kind = info.Kind,
                    ModelId = info.ModelId,
                    DisplayName = info.DefaultName,
                    BluetoothAddress = bt.Address,
                });
            }
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"Initial Bluetooth scan error: {ex.Message}");
        }

        DeviceLog.Write($"First-run auto-discovery found {list.Count} supported device(s).");
        return list;
    }

    private void MigrateLegacyTrayPin()
    {
        if (!string.IsNullOrEmpty(_settings.TrayPinnedDeviceId) || _settings.TrayPinnedDevice == TrayPinnedDevice.None)
        {
            return;
        }

        var kind = _settings.TrayPinnedDevice switch
        {
            TrayPinnedDevice.Viper => (DeviceKind?)DeviceKind.RazerMouse,
            TrayPinnedDevice.CmfHeadphonePro => DeviceKind.NothingAudio,
            TrayPinnedDevice.GalaxyBuds2 => DeviceKind.SamsungBuds,
            _ => null,
        };

        if (kind is { } targetKind && _settings.Devices is { } saved)
        {
            var match = saved.FirstOrDefault(d => d.Kind == targetKind);
            if (match is not null)
            {
                _settings.TrayPinnedDeviceId = match.Id;
            }
        }
        _settings.TrayPinnedDevice = TrayPinnedDevice.None;
    }

    /// <summary>Scans currently connected Razer + Logitech USB HID mice and all paired Windows Bluetooth devices.</summary>
    public Task<List<DiscoveredDevice>> ScanAvailableAsync()
    {
        var existingIds = _devices.Select(d => d.Id).ToHashSet(StringComparer.Ordinal);
        return Task.Run(() =>
        {
            var results = new List<DiscoveredDevice>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            // 1. Connected Razer HID mice (known catalog models + any 91-byte Razer HID mouse).
            try
            {
                foreach (var pid in HidDevice.EnumerateConnectedRazerPids())
                {
                    var spec = DeviceCatalog.FindRazerByModelIdOrPid(null, pid);
                    var id = DeviceCatalog.MakeRazerId(pid);
                    if (!seen.Add(id)) continue;

                    results.Add(new DiscoveredDevice(
                        Id: id,
                        Kind: DeviceKind.RazerMouse,
                        ModelId: spec.ModelId,
                        Name: spec.DefaultName,
                        BluetoothAddress: 0,
                        UsbPid: pid,
                        Connected: true,
                        BuiltInArtKey: spec.BuiltInArtKey,
                        AlreadyAdded: existingIds.Contains(id)));
                }
            }
            catch (Exception ex)
            {
                DeviceLog.Write($"Add-device Razer scan error: {ex.Message}");
            }

            // 1b. Connected Logitech HID++ 2.0 mice (Lightspeed, Unifying, Logi Bolt, wired).
            try
            {
                foreach (var ep in LogitechHidDevice.EnumerateHidppEndpoints())
                {
                    using var ch = LogitechHidDevice.OpenEndpoint(ep);
                    if (ch is null) continue;
                    foreach (var probed in LogitechMouse.ProbeChannel(ch, ep.IsReceiver))
                    {
                        var id = DeviceCatalog.MakeLogitechId(ep.ProductId, probed.DeviceIndex);
                        if (!seen.Add(id)) continue;

                        var spec = LogitechModels.MatchByNameOrPid(probed.Name, ep.ProductId);
                        results.Add(new DiscoveredDevice(
                            Id: id,
                            Kind: DeviceKind.LogitechMouse,
                            ModelId: spec.ModelId,
                            Name: string.IsNullOrWhiteSpace(probed.Name) ? spec.DefaultName : probed.Name,
                            BluetoothAddress: 0,
                            UsbPid: ep.ProductId,
                            Connected: true,
                            BuiltInArtKey: spec.BuiltInArtKey,
                            AlreadyAdded: existingIds.Contains(id),
                            HidppDeviceIndex: probed.DeviceIndex));
                    }
                }
            }
            catch (Exception ex)
            {
                DeviceLog.Write($"Add-device Logitech scan error: {ex.Message}");
            }

            // 2. All paired Windows Bluetooth devices (auto-classified into Nothing/CMF, Samsung Buds, Soundcore, or Generic BT).
            try
            {
                foreach (var bt in BluetoothRfcomm.EnumeratePairedDevices())
                {
                    var id = DeviceCatalog.MakeBluetoothId(bt.Address);
                    if (!seen.Add(id)) continue;

                    var info = DeviceCatalog.ClassifyBluetooth(bt.Name, bt.Services);
                    results.Add(new DiscoveredDevice(
                        Id: id,
                        Kind: info.Kind,
                        ModelId: info.ModelId,
                        Name: info.DefaultName,
                        BluetoothAddress: bt.Address,
                        UsbPid: 0,
                        Connected: bt.Connected,
                        BuiltInArtKey: info.BuiltInArtKey,
                        AlreadyAdded: existingIds.Contains(id)));
                }
            }
            catch (Exception ex)
            {
                DeviceLog.Write($"Add-device Bluetooth scan error: {ex.Message}");
            }

            // Sort: Full-control first, not-yet-added first, connected first, then alphabetical.
            return results
                .OrderByDescending(d => d.IsFullControl)
                .ThenBy(d => d.AlreadyAdded)
                .ThenByDescending(d => d.Connected)
                .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        });
    }

    public DeskDevice AddDevice(DiscoveredDevice discovered)
    {
        var existing = FindById(discovered.Id);
        if (existing is not null)
        {
            return existing;
        }

        var saved = new SavedDevice
        {
            Id = discovered.Id,
            Kind = discovered.Kind,
            ModelId = discovered.ModelId,
            DisplayName = discovered.Name,
            BluetoothAddress = discovered.BluetoothAddress,
            UsbPid = discovered.UsbPid,
            HidppDeviceIndex = discovered.HidppDeviceIndex,
        };

        _settings.Devices ??= [];
        _settings.Devices.Add(saved);
        _settings.Save();

        var device = AttachAndStart(saved);
        var safeId = DeskHub.Core.Diagnostics.LogRedactor.SanitizeDeviceId(device.Id, _settings.GetOrCreateLogSalt());
        DeviceLog.Write($"Added device: {device.SafeModelName} ({device.Kind}, id={safeId})");
        RosterChanged?.Invoke(this, EventArgs.Empty);
        return device;
    }

    public bool RemoveDevice(string id)
    {
        var idx = _devices.FindIndex(d => string.Equals(d.Id, id, StringComparison.Ordinal));
        if (idx < 0)
        {
            return false;
        }

        var device = _devices[idx];
        _devices.RemoveAt(idx);
        device.Dispose();
        DeviceArt.DeleteCustomArt(device.CustomArtFile);

        _settings.Devices?.RemoveAll(d => string.Equals(d.Id, id, StringComparison.Ordinal));
        if (string.Equals(_settings.TrayPinnedDeviceId, id, StringComparison.Ordinal))
        {
            _settings.TrayPinnedDeviceId = null;
        }
        _settings.Save();

        var safeId = DeskHub.Core.Diagnostics.LogRedactor.SanitizeDeviceId(id, _settings.GetOrCreateLogSalt());
        DeviceLog.Write($"Removed device: {device.SafeModelName} (id={safeId})");
        RosterChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool RenameDevice(string id, string newName)
    {
        var device = FindById(id);
        var trimmed = newName.Trim();
        if (device is null || string.IsNullOrWhiteSpace(trimmed))
        {
            return false;
        }

        device.Config.DisplayName = trimmed;
        _settings.Save();
        RosterChanged?.Invoke(this, EventArgs.Empty);
        DeviceUpdated?.Invoke(this, device);
        return true;
    }

    public bool SetCustomArt(string id, string? sourceFilePath)
    {
        var device = FindById(id);
        if (device is null)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(sourceFilePath))
        {
            DeviceArt.DeleteCustomArt(device.Config.CustomArtFile);
            device.Config.CustomArtFile = null;
        }
        else
        {
            device.Config.CustomArtFile = DeviceArt.ImportCustomArt(id, sourceFilePath, device.Config.CustomArtFile);
        }

        _settings.Save();
        RosterChanged?.Invoke(this, EventArgs.Empty);
        DeviceUpdated?.Invoke(this, device);
        return true;
    }

    public bool MoveDevice(string id, int delta)
    {
        var idx = _devices.FindIndex(d => string.Equals(d.Id, id, StringComparison.Ordinal));
        var target = idx + delta;
        if (idx < 0 || target < 0 || target >= _devices.Count)
        {
            return false;
        }

        var item = _devices[idx];
        _devices.RemoveAt(idx);
        _devices.Insert(target, item);

        if (_settings.Devices is { } saved && idx < saved.Count && target < saved.Count)
        {
            var cfg = saved[idx];
            saved.RemoveAt(idx);
            saved.Insert(target, cfg);
            _settings.Save();
        }

        RosterChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public int IndexOf(string id) => _devices.FindIndex(d => string.Equals(d.Id, id, StringComparison.Ordinal));

    public void OnDevicesChanged()
    {
        foreach (var d in _devices) d.OnDevicesChanged();
    }

    public void OnResumed()
    {
        foreach (var d in _devices) d.OnResumed();
    }

    public void SetFastMousePolling(bool fast)
    {
        foreach (var d in _devices) d.SetFastPolling(fast);
    }

    public void RequestQuickSyncAll()
    {
        foreach (var d in _devices) d.RequestQuickSync();
    }

    public Task RefreshAllAsync() =>
        Task.WhenAll(_devices.Select(d => d.RefreshAsync()));

    public bool SetSoundcoreModel(string id, string modelId)
    {
        var device = FindById(id);
        if (device is null || device.Kind != DeviceKind.SoundcoreAudio)
        {
            return false;
        }

        var profile = SoundcoreModels.FindByModelId(modelId);
        device.SetSoundcoreModel(profile);
        _settings.Save();
        RosterChanged?.Invoke(this, EventArgs.Empty);
        DeviceUpdated?.Invoke(this, device);
        return true;
    }

    public async Task<(DeskDevice Device, NothingAncMode? NothingMode, BudsNoiseMode? BudsMode, SoundcoreAmbientMode? SoundcoreMode)?> CycleActiveAncAsync()
    {
        foreach (var d in _devices)
        {
            if (!d.Connected || !d.SupportsAncCycle)
            {
                continue;
            }
            if (d.Kind == DeviceKind.NothingAudio && d.Nothing is not null)
            {
                var mode = await d.Nothing.CycleAncModeAsync();
                return mode is not null ? (d, mode, null, null) : null;
            }
            if (d.Kind == DeviceKind.SamsungBuds && d.Buds is not null)
            {
                var mode = await d.Buds.CycleNoiseModeAsync();
                return mode is not null ? (d, null, mode, null) : null;
            }
            if (d.Kind == DeviceKind.SoundcoreAudio && d.Soundcore is not null)
            {
                var mode = await d.Soundcore.CycleAmbientModeAsync();
                return mode is not null ? (d, null, null, mode) : null;
            }
        }
        return null;
    }

    public async Task<(DeskDevice Device, bool Enabled)?> ToggleActiveGamingModeAsync()
    {
        foreach (var d in _devices)
        {
            if (!d.Connected || !d.SupportsGamingToggle)
            {
                continue;
            }
            if (d.Kind == DeviceKind.NothingAudio && d.Nothing is { } cmf)
            {
                var next = cmf.State.LowLatency != true;
                return await cmf.SetLowLatencyAsync(next) ? (d, next) : null;
            }
            if (d.Kind == DeviceKind.SamsungBuds && d.Buds is { } buds)
            {
                var next = !buds.State.GamingMode;
                return await buds.SetGamingModeAsync(next) ? (d, next) : null;
            }
            if (d.Kind == DeviceKind.SoundcoreAudio && d.Soundcore is { } sc && d.SoundcoreSpec?.SupportsGamingMode == true)
            {
                var next = sc.State.GamingMode != true;
                return await sc.SetGamingModeAsync(next) ? (d, next) : null;
            }
        }
        return null;
    }

    /// <summary>
    /// Seeds synthetic devices into the roster for headless WPF UI tests without starting USB/Bluetooth
    /// discovery threads or overwriting settings.json.
    /// </summary>
    internal void SeedWithoutStarting(IEnumerable<SavedDevice> devices)
    {
        foreach (var saved in devices)
        {
            if (string.IsNullOrWhiteSpace(saved.Id) || _devices.Any(d => d.Id == saved.Id))
            {
                continue;
            }
            AttachDevice(saved, start: false);
        }
        RosterChanged?.Invoke(this, EventArgs.Empty);
    }

    private DeskDevice AttachAndStart(SavedDevice saved) => AttachDevice(saved, start: true);

    private DeskDevice AttachDevice(SavedDevice saved, bool start)
    {
        var device = new DeskDevice(saved, _settings);
        device.Changed += (_, _) => DeviceUpdated?.Invoke(this, device);
        device.DpiChanged += (_, dpi) => DpiChanged?.Invoke(this, (device, dpi));
        device.NothingAncChanged += (_, mode) => NothingAncChanged?.Invoke(this, (device, mode));
        device.BudsNoiseChanged += (_, mode) => BudsNoiseChanged?.Invoke(this, (device, mode));
        device.SoundcoreAmbientChanged += (_, mode) => SoundcoreAmbientChanged?.Invoke(this, (device, mode));
        device.SoundcoreModelDetected += (_, model) =>
        {
            if (!string.Equals(device.Config.ModelId, model.ModelId, StringComparison.Ordinal))
            {
                device.Config.ModelId = model.ModelId;
                _settings.Save();
                RosterChanged?.Invoke(this, EventArgs.Empty);
            }
            DeviceUpdated?.Invoke(this, device);
        };
        device.LogitechModelDetected += (_, spec) =>
        {
            if (!string.Equals(device.Config.ModelId, spec.ModelId, StringComparison.Ordinal))
            {
                device.Config.ModelId = spec.ModelId;
                _settings.Save();
                RosterChanged?.Invoke(this, EventArgs.Empty);
            }
            DeviceUpdated?.Invoke(this, device);
        };
        device.ConnectedToastRequested += (_, toast) => ConnectedToastRequested?.Invoke(this, toast);
        device.LowBatteryNotification += (_, notif) => LowBatteryNotification?.Invoke(this, notif);
        _devices.Add(device);
        if (start)
        {
            device.Start();
        }
        return device;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        RazerArtService.ArtReady -= OnRazerArtReady;
        foreach (var d in _devices)
        {
            d.Dispose();
        }
        _devices.Clear();
    }
}
