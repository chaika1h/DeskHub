using System.Windows.Threading;
using DeskHub.Core.Devices;
using DeskHub.Core.Razer;
using DeskHub.Native;

namespace DeskHub.Services.Devices;

internal sealed class RazerMouseAdapter : IDeviceAdapter, IBatteryReporter, IDpiControl
{
    private readonly HidEventListener _hidEvents;
    private readonly DispatcherTimer _hidEventsRestart;
    private bool _disposed;

    public RazerMouseAdapter(SavedDevice config, AppSettings settings, Func<string> getDisplayName)
    {
        Spec = DeviceCatalog.FindRazerByModelIdOrPid(config.ModelId, config.UsbPid);
        Service = new MouseService(settings, Spec.ProductId);
        Service.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        Service.DpiChanged += (_, dpi) => DpiChanged?.Invoke(this, dpi);
        Service.LowBattery += (_, pct) => LowBatteryNotification?.Invoke(this, (
            Loc.T("LowBatteryTitle"),
            Loc.F("DeviceLowBatteryText", getDisplayName(), pct)));

        _hidEvents = new HidEventListener(Spec.ProductId);
        _hidEvents.ReportReceived += _ => Service.OnDeviceEvent();
        _hidEventsRestart = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _hidEventsRestart.Tick += (_, _) =>
        {
            _hidEventsRestart.Stop();
            _hidEvents.Restart();
        };
        Service.Reconnected += (_, _) => _hidEvents.Restart();
    }

    public RazerMouseSpec Spec { get; }
    public MouseService Service { get; }

    public bool Connected => Service.Connected;
    public string DefaultModelName => Spec.DefaultName;
    public bool IsVerified => Spec.IsVerified;
    public string? BuiltInArtKey => Spec.BuiltInArtKey;
    public string? CustomCachedArtFile => RazerArtService.GetCachedFileName(Spec.ProductId);
    public string StatusText => Service.Connected ? Loc.T("Connected") : Service.Status;
    public string MetaText => Service.Connected && Service.Snapshot?.CurrentDpi is { } dpi
        ? $"{StageRow.Format(dpi)} DPI"
        : " ";
    public string? FirmwareVersion => null;

    public int LowBatteryThreshold => Service.Snapshot?.LowBatteryPercent ?? 10;

    public BatteryReading ReadBattery()
    {
        var pct = Service.Connected ? Service.Battery : (Service.ReceiverPresent ? Service.Battery : null);
        var stale = !Service.Connected && pct is not null;
        return new BatteryReading(PrimaryPercent: pct, IsStale: stale);
    }

    public (IReadOnlyList<int> Stages, int ActiveStage, int? PollingHz) GetQuickDpiInfo()
    {
        if (Service.Snapshot is not { } snap)
        {
            return ([], 0, null);
        }
        var stages = snap.DpiStages?.Stages.Select(s => s.X).ToList() ?? [];
        return (stages, snap.DpiStages?.ActiveStage ?? 0, snap.PollingRateHz);
    }

    public async Task<bool> SelectStageAsync(int oneBasedStage, bool showOsd = true)
    {
        if (Service.Snapshot?.DpiStages is not { } stages || oneBasedStage < 1 || oneBasedStage > stages.Stages.Count)
        {
            return false;
        }
        var err = await Service.SetDpiStagesAsync(stages with { ActiveStage = oneBasedStage });
        if (err is null && showOsd)
        {
            DpiChanged?.Invoke(this, new DpiChange(stages.Stages[oneBasedStage - 1], oneBasedStage, stages.Stages.Count));
        }
        return err is null;
    }

    public async Task<bool> SetDpiDirectAsync(int dpi)
    {
        if (Service.Snapshot?.DpiStages is not { } stages)
        {
            return false;
        }
        for (var i = 0; i < stages.Stages.Count; i++)
        {
            if (stages.Stages[i].X == dpi && stages.Stages[i].Y == dpi)
            {
                return await Service.SetDpiStagesAsync(stages with { ActiveStage = i + 1 }) is null;
            }
        }
        var list = stages.Stages.ToList();
        var activeIdx = Math.Clamp(stages.ActiveStage - 1, 0, Math.Max(0, list.Count - 1));
        if (list.Count > 0)
        {
            list[activeIdx] = new DpiStage(dpi, dpi);
            return await Service.SetDpiStagesAsync(new DpiStages(activeIdx + 1, list)) is null;
        }
        return false;
    }

    public async Task<bool> SetPollingRateAsync(int hz) =>
        await Service.SetPollingRateAsync(hz) is null;

    public object? CaptureDpiSnapshot() =>
        new RazerDpiSnapshot(Service.Snapshot?.DpiStages, Service.Snapshot?.PollingRateHz);

    public async Task RestoreDpiSnapshotAsync(object? snapshot)
    {
        if (snapshot is not RazerDpiSnapshot snap)
        {
            return;
        }
        if (snap.Stages is not null) await Service.SetDpiStagesAsync(snap.Stages);
        if (snap.PollingHz is { } hz) await Service.SetPollingRateAsync(hz);
    }

    public event EventHandler? Changed;
    public event EventHandler<DpiChange>? DpiChanged;
    public event EventHandler<string>? ModelIdDetected { add { } remove { } }
    public event EventHandler<(string Glyph, string Text)>? ConnectedToastRequested { add { } remove { } }
    public event EventHandler<(string Title, string Body)>? LowBatteryNotification;

    public void Start()
    {
        _ = RazerArtService.EnsureCachedAsync(Spec.ProductId);
        Service.Start();
        _hidEvents.Restart();
    }

    public void OnDevicesChanged()
    {
        Service.OnDevicesChanged();
        _hidEventsRestart.Stop();
        _hidEventsRestart.Start();
    }

    public void OnResumed()
    {
        Service.OnResumed();
        _hidEventsRestart.Stop();
        _hidEventsRestart.Start();
    }

    public void SetFastPolling(bool fast) => Service.SetFastPolling(fast);
    public void RequestQuickSync() { }
    public Task RefreshAsync() => Service.RefreshBatteryAsync();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _hidEventsRestart.Stop();
        _hidEvents.Dispose();
        Service.Dispose();
    }

    private sealed record RazerDpiSnapshot(DpiStages? Stages, int? PollingHz);
}
