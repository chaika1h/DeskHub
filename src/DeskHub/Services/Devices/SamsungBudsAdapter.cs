using DeskHub.Core.Devices;
using DeskHub.Core.Samsung;

namespace DeskHub.Services.Devices;

internal sealed class SamsungBudsAdapter
    : IDeviceAdapter, IBatteryReporter, IAncControl, IGamingMode, IBluetoothConnection, ITouchpadLock
{
    private const string EarbudsGlyph = "\uE95B";
    private readonly AppSettings _settings;
    private readonly ulong _bluetoothAddress;
    private bool _disposed;

    public SamsungBudsAdapter(SavedDevice config, AppSettings settings, Func<string> getDisplayName)
    {
        _settings = settings;
        _bluetoothAddress = config.BluetoothAddress;
        Spec = DeviceCatalog.FindSamsungModel(config.ModelId);
        Service = new GalaxyBudsService(settings, config.BluetoothAddress, getDisplayName());
        Service.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        Service.NoiseModeChangedByDevice += (_, mode) =>
        {
            ExternalModeChanged?.Invoke(this, ToChange(mode));
            LegacyNoiseChanged?.Invoke(this, mode);
        };
        Service.BudsConnected += (_, state) =>
        {
            var parts = new List<string>();
            if (state.BatteryLeft is { } l) parts.Add($"L {Loc.Percent(l)}");
            if (state.BatteryRight is { } r) parts.Add($"R {Loc.Percent(r)}");
            var text = parts.Count > 0 ? $"{getDisplayName()} · {string.Join(" · ", parts)}" : getDisplayName();
            ConnectedToastRequested?.Invoke(this, (EarbudsGlyph, text));
        };
        Service.LowBattery += (_, info) => LowBatteryNotification?.Invoke(this, (
            Loc.T("BudsLowBatteryTitle"),
            Loc.F("BudsLowBatteryText", $"{getDisplayName()} ({info.Side})", info.Percent)));
    }

    public SamsungBudsSpec Spec { get; }
    public GalaxyBudsService Service { get; }

    public bool Connected => Service.Connected;
    public string DefaultModelName => Spec.DefaultName;
    public bool IsVerified => Spec.IsVerified;
    public string? BuiltInArtKey => Spec.BuiltInArtKey;
    public string? CustomCachedArtFile => null;
    public string StatusText => Service.StatusText;
    public string MetaText => Service.Connected && Service.State.NoiseMode is { } nm
        ? Loc.BudsNoiseName(nm)
        : " ";
    public string? FirmwareVersion => null;

    public int LowBatteryThreshold => _settings.AudioLowBatteryPercent;

    public BatteryReading ReadBattery()
    {
        var s = Service.State;
        if (!Service.Connected)
        {
            return new BatteryReading(PrimaryPercent: null, IsDualBud: true);
        }
        return new BatteryReading(
            PrimaryPercent: s.LowestBudBattery,
            IsDualBud: true,
            LeftPercent: s.BatteryLeft,
            RightPercent: s.BatteryRight,
            CasePercent: s.BatteryCase,
            IsChargingLeft: s.IsLeftCharging,
            IsChargingRight: s.IsRightCharging);
    }

    public bool SupportsNoiseControl => true;
    public string AmbientLabelKey => "AncAmbientShort";
    public string OsdGlyph => EarbudsGlyph;

    public NoiseControlMode? CurrentMode => Service.State.NoiseMode switch
    {
        BudsNoiseMode.Off => NoiseControlMode.Off,
        BudsNoiseMode.Anc => NoiseControlMode.Anc,
        BudsNoiseMode.Ambient => NoiseControlMode.Ambient,
        _ => null,
    };

    public IReadOnlyList<AncMenuOption> GetMenuOptions()
    {
        var cur = Service.State.NoiseMode;
        return
        [
            new("anc", Loc.T("AncOn"), cur == BudsNoiseMode.Anc),
            new("ambient", Loc.T("AncAmbient"), cur == BudsNoiseMode.Ambient),
            new("off", Loc.T("AncOff"), cur == BudsNoiseMode.Off),
        ];
    }

    public async Task<NoiseControlChange?> CycleModeAsync() =>
        await Service.CycleNoiseModeAsync() is { } mode ? ToChange(mode) : null;

    public async Task<NoiseControlChange?> SetModeAsync(NoiseControlMode mode, bool fromUserUi = true)
    {
        var native = mode switch
        {
            NoiseControlMode.Anc => BudsNoiseMode.Anc,
            NoiseControlMode.Ambient => BudsNoiseMode.Ambient,
            _ => BudsNoiseMode.Off,
        };
        return await Service.SetNoiseModeAsync(native, fromUserUi) ? ToChange(native) : null;
    }

    public Task<NoiseControlChange?> SelectMenuOptionAsync(string optionId) => optionId switch
    {
        "anc" => SetModeAsync(NoiseControlMode.Anc),
        "ambient" => SetModeAsync(NoiseControlMode.Ambient),
        "off" => SetModeAsync(NoiseControlMode.Off),
        _ => Task.FromResult<NoiseControlChange?>(null),
    };

    public object? CaptureAncSnapshot() => Service.State.NoiseMode;

    public async Task RestoreAncSnapshotAsync(object? snapshot)
    {
        if (snapshot is BudsNoiseMode nm)
        {
            await Service.SetNoiseModeAsync(nm, fromUserUi: true);
        }
    }

    public bool SupportsGamingMode => true;
    public bool? IsGamingModeEnabled => Service.State.GamingMode;
    public string ToggleLabelKey => "GamingMode";
    public Task<bool> SetGamingModeAsync(bool enabled) => Service.SetGamingModeAsync(enabled);

    public bool IsTouchpadLocked => Service.State.Touch.Locked;
    public Task<bool> SetTouchpadLockAsync(bool locked) => Service.SetTouchpadLockAsync(locked);

    public bool SupportsDisconnect => true;
    public Task<bool> ConnectAsync() => BluetoothAdapterHelpers.ConnectAsync(_bluetoothAddress, OnDevicesChanged, RefreshAsync);
    public Task<bool> DisconnectAsync() => Service.DisconnectAsync();

    public event EventHandler? Changed;
    public event EventHandler<NoiseControlChange>? ExternalModeChanged;
    internal event EventHandler<BudsNoiseMode>? LegacyNoiseChanged;
    public event EventHandler<string>? ModelIdDetected { add { } remove { } }
    public event EventHandler<(string Glyph, string Text)>? ConnectedToastRequested;
    public event EventHandler<(string Title, string Body)>? LowBatteryNotification;

    public void Start() => Service.Start();
    public void OnDevicesChanged() => Service.OnDevicesChanged();
    public void OnResumed() => Service.OnResumed();
    public void SetFastPolling(bool fast) { }
    public void RequestQuickSync() => Service.RequestQuickSync();
    public Task RefreshAsync() => Service.RefreshAsync();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Service.Dispose();
    }

    private static NoiseControlChange ToChange(BudsNoiseMode mode)
    {
        var unified = mode switch
        {
            BudsNoiseMode.Off => NoiseControlMode.Off,
            BudsNoiseMode.Ambient => NoiseControlMode.Ambient,
            _ => NoiseControlMode.Anc,
        };
        return new NoiseControlChange(unified, Loc.BudsNoiseName(mode), EarbudsGlyph);
    }
}
