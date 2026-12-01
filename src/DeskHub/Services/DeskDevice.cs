using System.Windows.Media;
using DeskHub.Core.Devices;
using DeskHub.Core.Logitech;
using DeskHub.Core.Nothing;
using DeskHub.Core.Samsung;
using DeskHub.Core.Soundcore;
using DeskHub.Native;
using DeskHub.Services.Devices;

namespace DeskHub.Services;

/// <summary>
/// One live managed peripheral instance in DeskHub, delegating hardware operations to its
/// per-brand <see cref="IDeviceAdapter"/> and exposing typed per-feature capability interfaces.
/// </summary>
internal sealed class DeskDevice : IDisposable
{
    private readonly IDeviceAdapter _adapter;
    private bool _disposed;

    public DeskDevice(SavedDevice config, AppSettings settings)
    {
        Config = config;
        _adapter = CreateAdapter(config, settings, () => DisplayName);

        _adapter.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        _adapter.ModelIdDetected += (_, modelId) => ModelIdDetected?.Invoke(this, modelId);
        _adapter.ConnectedToastRequested += (_, toast) => ConnectedToastRequested?.Invoke(this, toast);
        _adapter.LowBatteryNotification += (_, notif) => LowBatteryNotification?.Invoke(this, notif);

        if (_adapter is IDpiControl dpi)
        {
            dpi.DpiChanged += (_, change) => DpiChanged?.Invoke(this, change);
        }
        if (_adapter is IAncControl anc)
        {
            anc.ExternalModeChanged += (_, change) => AncModeChanged?.Invoke(this, change);
        }

        // Temporary forwarding until Commit 3 migrates DeviceManager/App/Tray consumers to unified events.
        if (_adapter is NothingAudioAdapter nothing)
        {
            nothing.LegacyAncChanged += (_, mode) => NothingAncChanged?.Invoke(this, mode);
        }
        else if (_adapter is SamsungBudsAdapter buds)
        {
            buds.LegacyNoiseChanged += (_, mode) => BudsNoiseChanged?.Invoke(this, mode);
        }
        else if (_adapter is SoundcoreAudioAdapter sc)
        {
            sc.LegacyAmbientChanged += (_, mode) => SoundcoreAmbientChanged?.Invoke(this, mode);
            sc.LegacyModelDetected += (_, model) => SoundcoreModelDetected?.Invoke(this, model);
        }
        else if (_adapter is LogitechMouseAdapter logi)
        {
            logi.Service.ModelDetected += (_, spec) => LogitechModelDetected?.Invoke(this, spec);
        }
    }

    private static IDeviceAdapter CreateAdapter(SavedDevice config, AppSettings settings, Func<string> getDisplayName) =>
        config.Kind switch
        {
            DeviceKind.RazerMouse => new RazerMouseAdapter(config, settings, getDisplayName),
            DeviceKind.LogitechMouse => new LogitechMouseAdapter(config, settings, getDisplayName),
            DeviceKind.NothingAudio => new NothingAudioAdapter(config, settings, getDisplayName),
            DeviceKind.SamsungBuds => new SamsungBudsAdapter(config, settings, getDisplayName),
            DeviceKind.SoundcoreAudio => new SoundcoreAudioAdapter(config, settings, getDisplayName),
            _ => new GenericBluetoothAdapter(config, settings, getDisplayName),
        };

    public SavedDevice Config { get; }
    public string Id => Config.Id;
    public DeviceKind Kind => Config.Kind;
    public string ModelId => Config.ModelId;
    public string DisplayName => string.IsNullOrWhiteSpace(Config.DisplayName) ? DefaultModelName : Config.DisplayName;
    public string? CustomArtFile => Config.CustomArtFile;

    // Typed per-feature capabilities (implemented only by adapters whose hardware supports them)
    public IBatteryReporter? Battery => _adapter as IBatteryReporter;
    public IAncControl? Anc => _adapter as IAncControl;
    public IGamingMode? GamingMode => _adapter as IGamingMode;
    public IDpiControl? Dpi => _adapter as IDpiControl;
    public IBluetoothConnection? Bluetooth => _adapter as IBluetoothConnection;
    public ITouchpadLock? TouchpadLock => _adapter as ITouchpadLock;

    public bool IsMouse => Dpi is not null;
    public bool IsBluetoothAudio => Bluetooth is not null;
    public bool SupportsAncCycle => Anc is { SupportsNoiseControl: true };
    public bool SupportsGamingToggle => GamingMode is { SupportsGamingMode: true };
    public bool SupportsDisconnect => Bluetooth is { SupportsDisconnect: true };

    // Brand-specific detail-page accessors (retained for MainWindow detail pages until the v0.9 page split)
    public RazerMouseSpec? RazerSpec => (_adapter as RazerMouseAdapter)?.Spec;
    public LogitechMouseSpec? LogitechSpec => (_adapter as LogitechMouseAdapter)?.Spec;
    public NothingAudioSpec? NothingSpec => (_adapter as NothingAudioAdapter)?.Spec;
    public SamsungBudsSpec? SamsungSpec => (_adapter as SamsungBudsAdapter)?.Spec;
    public SoundcoreModelProfile? SoundcoreSpec => (_adapter as SoundcoreAudioAdapter)?.Spec;

    public MouseService? Mouse => (_adapter as RazerMouseAdapter)?.Service;
    public LogitechMouseService? Logitech => (_adapter as LogitechMouseAdapter)?.Service;
    public CmfHeadphoneService? Nothing => (_adapter as NothingAudioAdapter)?.Service;
    public GalaxyBudsService? Buds => (_adapter as SamsungBudsAdapter)?.Service;
    public SoundcoreService? Soundcore => (_adapter as SoundcoreAudioAdapter)?.Service;
    public GenericBluetoothService? GenericBt => (_adapter as GenericBluetoothAdapter)?.Service;

    // Adapter-delegated identity & status
    public string DefaultModelName => _adapter.DefaultModelName;
    public string SafeModelName => _adapter.DefaultModelName;
    public bool IsVerified => _adapter.IsVerified;
    public string? BuiltInArtKey => _adapter.BuiltInArtKey;
    public bool Connected => _adapter.Connected;
    public string StatusText => _adapter.StatusText;
    public string MetaText => _adapter.MetaText;
    public string? FirmwareVersion => _adapter.FirmwareVersion;

    // Normalized battery summary & display formatting (single implementation for all brands)
    public BatteryReading CurrentBattery => Battery?.ReadBattery() ?? BatteryReading.Empty;
    public int? SummaryBatteryPercent => CurrentBattery.PrimaryPercent;
    public int LowBatteryThreshold => Battery?.LowBatteryThreshold ?? 20;
    public bool IsBatteryStale => CurrentBattery.IsStale;
    public bool IsLowBattery => CurrentBattery.IsLowBattery(LowBatteryThreshold, Connected);

    public string BatteryDisplayText
    {
        get
        {
            var b = CurrentBattery;
            if (b.IsDualBud)
            {
                if (!Connected || (b.LeftPercent is null && b.RightPercent is null))
                {
                    return "—";
                }
                var parts = new List<string>(2);
                if (b.LeftPercent is { } l) parts.Add($"L {Loc.Percent(l)}");
                if (b.RightPercent is { } r) parts.Add($"R {Loc.Percent(r)}");
                return string.Join(" · ", parts);
            }
            return b.PrimaryPercent is { } pct ? Loc.Percent(pct) : "—";
        }
    }

    public string SidebarBatteryText => SummaryBatteryPercent is { } pct ? Loc.Percent(pct) : string.Empty;

    public string TraySummaryLine
    {
        get
        {
            var b = CurrentBattery;
            if (b.IsDualBud)
            {
                if (!Connected)
                {
                    return $"{DisplayName} · {StatusText}";
                }
                var parts = new List<string>(3);
                if (b.LeftPercent is { } l) parts.Add($"L {Loc.Percent(l)}");
                if (b.RightPercent is { } r) parts.Add($"R {Loc.Percent(r)}");
                if (b.CasePercent is { } c) parts.Add($"{Loc.T("CaseBattery")} {Loc.Percent(c)}");
                return parts.Count > 0
                    ? $"{DisplayName} · {string.Join(" · ", parts)}"
                    : $"{DisplayName} · {Loc.T("Connected")}";
            }

            if (b.IsStale && b.PrimaryPercent is { } stalePct)
            {
                return $"{DisplayName} · {Loc.Percent(stalePct)} ({Loc.T("Disconnected")})";
            }
            if (!Connected)
            {
                return $"{DisplayName} · {StatusText}";
            }
            return b.PrimaryPercent is { } p
                ? $"{DisplayName} · {Loc.Percent(p)}"
                : $"{DisplayName} · {Loc.T("Connected")}";
        }
    }

    public string? TrayTooltipLine
    {
        get
        {
            var b = CurrentBattery;
            if (b.IsDualBud)
            {
                if (!Connected || (b.LeftPercent is null && b.RightPercent is null))
                {
                    return null;
                }
                var parts = new List<string>(2);
                if (b.LeftPercent is { } l) parts.Add($"L {Loc.Percent(l)}");
                if (b.RightPercent is { } r) parts.Add($"R {Loc.Percent(r)}");
                return $"{DisplayName}: {string.Join(" ", parts)}";
            }
            return b.PrimaryPercent is { } p ? $"{DisplayName}: {Loc.Percent(p)}" : null;
        }
    }

    public string BluetoothAddressFormatted => Config.BluetoothAddress != 0
        ? BluetoothRfcomm.FormatAddress(Config.BluetoothAddress)
        : "—";

    public ImageSource? GetArtwork(bool active)
    {
        var customOrCached = !string.IsNullOrWhiteSpace(CustomArtFile)
            ? CustomArtFile
            : _adapter.CustomCachedArtFile;
        return DeviceArt.TryGet(BuiltInArtKey, customOrCached, active);
    }

    public void SetSoundcoreModel(SoundcoreModelProfile model)
    {
        if (_adapter is not SoundcoreAudioAdapter sc) return;
        Config.ModelId = model.ModelId;
        sc.ApplyManualModel(model);
    }

    public (IReadOnlyList<int> Stages, int ActiveStage, int? PollingHz) GetQuickDpiInfo() =>
        Dpi?.GetQuickDpiInfo() ?? ([], 0, null);

    public Task<bool> SelectDpiStageAsync(int oneBasedStage, bool showOsd = true) =>
        Dpi?.SelectStageAsync(oneBasedStage, showOsd) ?? Task.FromResult(false);

    public Task<bool> SetDpiDirectAsync(int dpi) =>
        Dpi?.SetDpiDirectAsync(dpi) ?? Task.FromResult(false);

    public Task<bool> SetPollingRateAsync(int hz) =>
        Dpi?.SetPollingRateAsync(hz) ?? Task.FromResult(false);

    public event EventHandler? Changed;
    public event EventHandler<DpiChange>? DpiChanged;
    public event EventHandler<NoiseControlChange>? AncModeChanged;
    public event EventHandler<string>? ModelIdDetected;
    public event EventHandler<(string Glyph, string Text)>? ConnectedToastRequested;
    public event EventHandler<(string Title, string Body)>? LowBatteryNotification;

    // Temporary legacy events removed in Commit 3
    public event EventHandler<NothingAncMode>? NothingAncChanged;
    public event EventHandler<BudsNoiseMode>? BudsNoiseChanged;
    public event EventHandler<SoundcoreAmbientMode>? SoundcoreAmbientChanged;
    public event EventHandler<SoundcoreModelProfile>? SoundcoreModelDetected;
    public event EventHandler<LogitechMouseSpec>? LogitechModelDetected;

    public void Start() => _adapter.Start();
    public void OnDevicesChanged() => _adapter.OnDevicesChanged();
    public void OnResumed() => _adapter.OnResumed();
    public void SetFastPolling(bool fast) => _adapter.SetFastPolling(fast);
    public void RequestQuickSync() => _adapter.RequestQuickSync();
    public Task RefreshAsync() => _adapter.RefreshAsync();
    public Task<bool> ConnectAsync() => Bluetooth?.ConnectAsync() ?? Task.FromResult(false);
    public Task<bool> DisconnectAsync() => Bluetooth?.DisconnectAsync() ?? Task.FromResult(false);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _adapter.Dispose();
    }
}
