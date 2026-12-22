using DeskHub.Core.Devices;
using DeskHub.Core.Ipc;
using DeskHub.Core.Logitech;

namespace DeskHub.Services.Devices;

internal sealed class LogitechMouseAdapter : IDeviceAdapter, IBatteryReporter, IDpiControl
{
    private readonly SavedDevice _config;
    private readonly AppSettings _settings;
    private readonly LogitechMouseService _driver;
    private bool _disposed;

    public LogitechMouseAdapter(SavedDevice config, AppSettings settings, Func<string> getDisplayName, PeerLink? link = null)
    {
        _config = config;
        _settings = settings;
        _driver = new LogitechMouseService(config, settings);
        Service = link.Resolve<ILogitechMouse>(config, _driver);
        Service.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        _driver.DpiChanged += (_, dpi) => DpiChanged?.Invoke(this, dpi);
        _driver.LowBattery += (_, pct) => LowBatteryNotification?.Invoke(this, (
            Loc.T("LowBatteryTitle"),
            Loc.F("DeviceLowBatteryText", getDisplayName(), pct)));
        _driver.ModelDetected += (_, spec) => ModelIdDetected?.Invoke(this, spec.ModelId);
    }

    public LogitechMouseSpec Spec => DeviceCatalog.FindLogitechModel(_config.ModelId);
    public ILogitechMouse Service { get; }
    IDeviceService IDeviceAdapter.Service => Service;

    public bool Connected => Service.Connected;
    public string DefaultModelName => Spec.DefaultName;
    public bool IsVerified => Spec.IsVerified;
    public string? BuiltInArtKey => Spec.BuiltInArtKey;
    public string? CustomCachedArtFile => null;
    public string StatusText => Service.Connected ? Loc.T("Connected") : Service.Status;
    public string MetaText => Service.Connected && Service.Snapshot?.CurrentDpi is { } dpi
        ? $"{dpi} DPI"
        : " ";
    public string? FirmwareVersion => null;

    public int LowBatteryThreshold => _settings.LogitechLowBatteryPercent;

    /// <summary>What the mouse reported on its last probe; before that, the model's wired-only flag.</summary>
    public bool HasBattery => Service.Snapshot is { } snap ? snap.HasBatteryFeature : !Spec.IsWiredOnly;

    public BatteryReading ReadBattery()
    {
        var pct = Service.Connected ? Service.Battery : (Service.ReceiverPresent ? Service.Battery : null);
        var stale = !Service.Connected && pct is not null;
        return new BatteryReading(
            PrimaryPercent: pct,
            IsChargingPrimary: Service.IsCharging,
            IsStale: stale);
    }

    public (IReadOnlyList<int> Stages, int ActiveStage, int? PollingHz) GetQuickDpiInfo() =>
        (Service.DpiStages, Service.ActiveStageIndex, Service.Snapshot?.PollingRateHz);

    public Task<bool> SelectStageAsync(int oneBasedStage, bool showOsd = true) =>
        Service.SelectStageAsync(oneBasedStage, showOsd);

    public Task<bool> SetDpiDirectAsync(int dpi) =>
        Service.SetDpiAsync(dpi, showOsd: false);

    public Task<bool> SetPollingRateAsync(int hz) =>
        Service.SetPollingRateAsync(hz);

    public object? CaptureDpiSnapshot() =>
        new LogitechDpiSnapshot(Service.Snapshot?.CurrentDpi, Service.Snapshot?.PollingRateHz);

    public async Task RestoreDpiSnapshotAsync(object? snapshot)
    {
        if (snapshot is not LogitechDpiSnapshot snap)
        {
            return;
        }
        if (snap.Dpi is { } dpi) await Service.SetDpiAsync(dpi, showOsd: false);
        if (snap.PollingHz is { } hz) await Service.SetPollingRateAsync(hz);
    }

    public event EventHandler? Changed;
    public event EventHandler<DpiChange>? DpiChanged;
    public event EventHandler<string>? ModelIdDetected;
    public event EventHandler<(string Glyph, string Text)>? ConnectedToastRequested { add { } remove { } }
    public event EventHandler<(string Title, string Body)>? LowBatteryNotification;

    public void Start() => _driver.Start();
    public void OnDevicesChanged() => _driver.OnDevicesChanged();
    public void OnResumed() => _driver.OnResumed();
    public void SetFastPolling(bool fast) => Service.SetFastPolling(fast);
    public void RequestQuickSync() { }
    public Task RefreshAsync() => Service.RefreshBatteryAndDpiAsync();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _driver.Dispose();
    }

    private sealed record LogitechDpiSnapshot(int? Dpi, int? PollingHz);
}
