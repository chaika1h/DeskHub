using DeskHub.Core.Devices;

namespace DeskHub.Services.Devices;

internal sealed class GenericBluetoothAdapter : IDeviceAdapter, IBatteryReporter, IBluetoothConnection
{
    private readonly AppSettings _settings;
    private readonly ulong _bluetoothAddress;
    private bool _disposed;

    public GenericBluetoothAdapter(SavedDevice config, AppSettings settings, Func<string> getDisplayName)
    {
        _settings = settings;
        _bluetoothAddress = config.BluetoothAddress;
        Service = new GenericBluetoothService(settings, config.BluetoothAddress, getDisplayName());
        Service.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        Service.DeviceConnected += (_, pct) =>
        {
            var text = pct is { } p ? $"{getDisplayName()} · {Loc.Percent(p)}" : getDisplayName();
            ConnectedToastRequested?.Invoke(this, ("\uE702", text));
        };
        Service.LowBattery += (_, pct) => LowBatteryNotification?.Invoke(this, (
            Loc.T("HeadphoneLowBatteryTitle"),
            Loc.F("DeviceLowBatteryText", getDisplayName(), pct)));
    }

    public GenericBluetoothService Service { get; }

    public bool Connected => Service.Connected;
    public string DefaultModelName => "Bluetooth Device";
    public bool IsVerified => true;
    public string? BuiltInArtKey => null;
    public string? CustomCachedArtFile => null;
    public string StatusText => Service.StatusText;
    public string MetaText => Service.Connected ? Loc.T("GenericBluetooth") : " ";
    public string? FirmwareVersion => null;

    public int LowBatteryThreshold => _settings.AudioLowBatteryPercent;

    public BatteryReading ReadBattery() =>
        new(PrimaryPercent: Service.Connected ? Service.BatteryPercent : null);

    public bool SupportsDisconnect => true;
    public Task<bool> ConnectAsync() => BluetoothAdapterHelpers.ConnectAsync(_bluetoothAddress, OnDevicesChanged, RefreshAsync);
    public Task<bool> DisconnectAsync() => Service.DisconnectAsync();

    public event EventHandler? Changed;
    public event EventHandler<string>? ModelIdDetected { add { } remove { } }
    public event EventHandler<(string Glyph, string Text)>? ConnectedToastRequested;
    public event EventHandler<(string Title, string Body)>? LowBatteryNotification;

    public void Start() => Service.Start();
    public void OnDevicesChanged() => Service.OnDevicesChanged();
    public void OnResumed() => Service.OnResumed();
    public void SetFastPolling(bool fast) { }
    public void RequestQuickSync() { }
    public Task RefreshAsync() => Service.RefreshAsync();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Service.Dispose();
    }
}
