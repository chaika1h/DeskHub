using DeskHub.Core.Devices;
using DeskHub.Core.Soundcore;

namespace DeskHub.Services.Devices;

internal sealed class SoundcoreAudioAdapter : IDeviceAdapter, IBatteryReporter, IAncControl, IGamingMode, IBluetoothConnection
{
    private readonly AppSettings _settings;
    private readonly ulong _bluetoothAddress;
    private bool _disposed;

    public SoundcoreAudioAdapter(SavedDevice config, AppSettings settings, Func<string> getDisplayName)
    {
        _settings = settings;
        _bluetoothAddress = config.BluetoothAddress;
        Spec = DeviceCatalog.FindSoundcoreModel(config.ModelId);
        Service = new SoundcoreService(settings, config.BluetoothAddress, Spec, getDisplayName());
        Service.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        Service.ModelAutoDetected += (_, model) =>
        {
            Spec = model;
            ModelIdDetected?.Invoke(this, model.ModelId);
            LegacyModelDetected?.Invoke(this, model);
        };
        Service.AmbientChangedByDevice += (_, mode) =>
        {
            ExternalModeChanged?.Invoke(this, ToChange(mode));
            LegacyAmbientChanged?.Invoke(this, mode);
        };
        Service.DeviceConnected += (_, state) =>
        {
            string text;
            if (state.Model.IsEarbuds)
            {
                var parts = new List<string>();
                if (state.BatteryLeft is { } l) parts.Add($"L {Loc.Percent(l)}");
                if (state.BatteryRight is { } r) parts.Add($"R {Loc.Percent(r)}");
                text = parts.Count > 0 ? $"{getDisplayName()} · {string.Join(" · ", parts)}" : getDisplayName();
            }
            else
            {
                text = state.BatterySingle is { } p ? $"{getDisplayName()} · {Loc.Percent(p)}" : getDisplayName();
            }
            ConnectedToastRequested?.Invoke(this, (state.Model.IsEarbuds ? "\uE95B" : "\uE7F6", text));
        };
        Service.LowBattery += (_, info) => LowBatteryNotification?.Invoke(this, (
            Spec.IsEarbuds ? Loc.T("BudsLowBatteryTitle") : Loc.T("HeadphoneLowBatteryTitle"),
            info.Side is { } side
                ? Loc.F("BudsLowBatteryText", $"{getDisplayName()} ({side})", info.Percent)
                : Loc.F("DeviceLowBatteryText", getDisplayName(), info.Percent)));
    }

    public SoundcoreModelProfile Spec { get; private set; }
    public SoundcoreService Service { get; }

    public bool Connected => Service.Connected;
    public string DefaultModelName => Spec.DefaultName;
    public bool IsVerified => Spec.IsVerified;
    public string? BuiltInArtKey => Spec.ArtKey;
    public string? CustomCachedArtFile => null;
    public string StatusText => Service.StatusText;
    public string MetaText => Service.Connected && Service.State.AmbientMode is { } sm
        ? Loc.SoundcoreAmbientName(sm)
        : " ";
    public string? FirmwareVersion => Service.State.FirmwareVersion;

    public int LowBatteryThreshold => _settings.AudioLowBatteryPercent;

    public BatteryReading ReadBattery()
    {
        var s = Service.State;
        if (Spec.IsEarbuds)
        {
            if (!Service.Connected)
            {
                return new BatteryReading(PrimaryPercent: null, IsDualBud: true);
            }
            return new BatteryReading(
                PrimaryPercent: s.SummaryBatteryPercent,
                IsDualBud: true,
                LeftPercent: s.BatteryLeft,
                RightPercent: s.BatteryRight,
                CasePercent: s.BatteryCase,
                IsChargingLeft: s.IsChargingLeft,
                IsChargingRight: s.IsChargingRight);
        }

        return new BatteryReading(
            PrimaryPercent: Service.Connected ? s.SummaryBatteryPercent : null,
            IsChargingPrimary: s.IsChargingSingle);
    }

    public void ApplyManualModel(SoundcoreModelProfile model)
    {
        Spec = model;
        Service.ApplyManualModel(model);
    }

    public bool SupportsNoiseControl => Spec.SupportsNoiseControl;
    public string AmbientLabelKey => "AncTransparency";
    public string OsdGlyph => Spec.IsEarbuds ? "\uE95B" : "\uE7F6";

    public NoiseControlMode? CurrentMode => Service.State.AmbientMode switch
    {
        SoundcoreAmbientMode.Normal => NoiseControlMode.Off,
        SoundcoreAmbientMode.NoiseCanceling => NoiseControlMode.Anc,
        SoundcoreAmbientMode.Transparency => NoiseControlMode.Ambient,
        _ => null,
    };

    public IReadOnlyList<AncMenuOption> GetMenuOptions()
    {
        if (!SupportsNoiseControl) return [];
        var cur = Service.State.AmbientMode;
        return
        [
            new("anc", Loc.T("AncOn"), cur == SoundcoreAmbientMode.NoiseCanceling),
            new("transparency", Loc.T("AncTransparency"), cur == SoundcoreAmbientMode.Transparency),
            new("normal", Loc.T("AncOff"), cur == SoundcoreAmbientMode.Normal),
        ];
    }

    public async Task<NoiseControlChange?> CycleModeAsync() =>
        SupportsNoiseControl && await Service.CycleAmbientModeAsync() is { } mode ? ToChange(mode) : null;

    public async Task<NoiseControlChange?> SetModeAsync(NoiseControlMode mode, bool fromUserUi = true)
    {
        if (!SupportsNoiseControl) return null;
        var native = mode switch
        {
            NoiseControlMode.Anc => SoundcoreAmbientMode.NoiseCanceling,
            NoiseControlMode.Ambient => SoundcoreAmbientMode.Transparency,
            _ => SoundcoreAmbientMode.Normal,
        };
        return await Service.SetAmbientModeAsync(native, fromUserUi) ? ToChange(native) : null;
    }

    public Task<NoiseControlChange?> SelectMenuOptionAsync(string optionId) => optionId switch
    {
        "anc" => SetModeAsync(NoiseControlMode.Anc),
        "transparency" => SetModeAsync(NoiseControlMode.Ambient),
        "normal" => SetModeAsync(NoiseControlMode.Off),
        _ => Task.FromResult<NoiseControlChange?>(null),
    };

    public object? CaptureAncSnapshot() => SupportsNoiseControl ? Service.State.AmbientMode : null;

    public async Task RestoreAncSnapshotAsync(object? snapshot)
    {
        if (SupportsNoiseControl && snapshot is SoundcoreAmbientMode am)
        {
            await Service.SetAmbientModeAsync(am, fromUserUi: true);
        }
    }

    public bool SupportsGamingMode => Spec.SupportsGamingMode;
    public bool? IsGamingModeEnabled => Service.State.GamingMode;
    public string ToggleLabelKey => "GamingMode";

    public Task<bool> SetGamingModeAsync(bool enabled) =>
        SupportsGamingMode ? Service.SetGamingModeAsync(enabled) : Task.FromResult(false);

    public bool SupportsDisconnect => true;
    public Task<bool> ConnectAsync() => BluetoothAdapterHelpers.ConnectAsync(_bluetoothAddress, OnDevicesChanged, RefreshAsync);
    public Task<bool> DisconnectAsync() => Service.DisconnectAsync();

    public event EventHandler? Changed;
    public event EventHandler<NoiseControlChange>? ExternalModeChanged;
    internal event EventHandler<SoundcoreAmbientMode>? LegacyAmbientChanged;
    internal event EventHandler<SoundcoreModelProfile>? LegacyModelDetected;
    public event EventHandler<string>? ModelIdDetected;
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

    private NoiseControlChange ToChange(SoundcoreAmbientMode mode)
    {
        var unified = mode switch
        {
            SoundcoreAmbientMode.Normal => NoiseControlMode.Off,
            SoundcoreAmbientMode.Transparency => NoiseControlMode.Ambient,
            _ => NoiseControlMode.Anc,
        };
        return new NoiseControlChange(unified, Loc.SoundcoreAmbientName(mode), OsdGlyph);
    }
}
