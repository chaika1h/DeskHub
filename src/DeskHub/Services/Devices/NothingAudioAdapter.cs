using DeskHub.Core.Devices;
using DeskHub.Core.Nothing;

namespace DeskHub.Services.Devices;

internal sealed class NothingAudioAdapter : IDeviceAdapter, IBatteryReporter, IAncControl, IGamingMode, IBluetoothConnection
{
    private const string HeadphoneGlyph = "\uE7F6";
    private readonly AppSettings _settings;
    private readonly ulong _bluetoothAddress;
    private NothingAncMode _lastAncStrength = NothingAncMode.Adaptive;
    private bool _disposed;

    public NothingAudioAdapter(SavedDevice config, AppSettings settings, Func<string> getDisplayName)
    {
        _settings = settings;
        _bluetoothAddress = config.BluetoothAddress;
        Spec = DeviceCatalog.FindNothingModel(config.ModelId);
        Service = new CmfHeadphoneService(settings, config.BluetoothAddress, getDisplayName());
        Service.Changed += (_, _) =>
        {
            RememberAncStrength();
            Changed?.Invoke(this, EventArgs.Empty);
        };
        Service.AncChangedByDevice += (_, mode) => ExternalModeChanged?.Invoke(this, ToChange(mode));
        Service.HeadsetConnected += (_, pct) =>
        {
            var text = pct is { } p ? $"{getDisplayName()} · {Loc.Percent(p)}" : getDisplayName();
            ConnectedToastRequested?.Invoke(this, (HeadphoneGlyph, text));
        };
        Service.LowBattery += (_, pct) => LowBatteryNotification?.Invoke(this, (
            Loc.T("HeadphoneLowBatteryTitle"),
            Loc.F("DeviceLowBatteryText", getDisplayName(), pct)));
    }

    public NothingAudioSpec Spec { get; }
    public CmfHeadphoneService Service { get; }

    public bool Connected => Service.Connected;
    public string DefaultModelName => Spec.DefaultName;
    public bool IsVerified => Spec.IsVerified;
    public string? BuiltInArtKey => Spec.BuiltInArtKey;
    public string? CustomCachedArtFile => null;
    public string StatusText => Service.StatusText;
    public string MetaText => Service.Connected && Service.State.AncMode is { } anc
        ? Loc.NothingAncName(anc)
        : " ";
    public string? FirmwareVersion => Service.State.FirmwareVersion;

    public int LowBatteryThreshold => _settings.AudioLowBatteryPercent;

    public BatteryReading ReadBattery() =>
        new(PrimaryPercent: Service.Connected ? Service.State.BatteryPercent : null,
            IsChargingPrimary: Service.State.IsCharging);

    public bool SupportsNoiseControl => true;
    public string AmbientLabelKey => "AncTransparency";
    public string OsdGlyph => HeadphoneGlyph;

    public NoiseControlMode? CurrentMode => Service.State.AncMode switch
    {
        NothingAncMode.Off => NoiseControlMode.Off,
        NothingAncMode.Transparency => NoiseControlMode.Ambient,
        { } => NoiseControlMode.Anc,
        null => null,
    };

    public IReadOnlyList<AncMenuOption> GetMenuOptions()
    {
        var cur = Service.State.AncMode;
        return
        [
            new("adaptive", Loc.T("AncAdaptive"), cur == NothingAncMode.Adaptive),
            new("high", Loc.T("AncHigh"), cur == NothingAncMode.High),
            new("mid", Loc.T("AncMid"), cur == NothingAncMode.Mid),
            new("low", Loc.T("AncLow"), cur == NothingAncMode.Low),
            new("transparency", Loc.T("AncTransparency"), cur == NothingAncMode.Transparency),
            new("off", Loc.T("AncOff"), cur == NothingAncMode.Off),
        ];
    }

    public async Task<NoiseControlChange?> CycleModeAsync() =>
        await Service.CycleAncModeAsync() is { } mode ? ToChange(mode) : null;

    /// <summary>Remembers the user's ANC strength (Low/Mid/High/Adaptive) so switching back to ANC restores it.</summary>
    private void RememberAncStrength()
    {
        if (Service.State.AncMode is { } mode && NothingProtocol.IsNoiseCancelling(mode))
        {
            _lastAncStrength = mode;
        }
    }

    public async Task<NoiseControlChange?> SetModeAsync(NoiseControlMode mode, bool fromUserUi = true)
    {
        RememberAncStrength();
        var native = mode switch
        {
            NoiseControlMode.Anc => _lastAncStrength,
            NoiseControlMode.Ambient => NothingAncMode.Transparency,
            _ => NothingAncMode.Off,
        };
        return await Service.SetAncModeAsync(native, fromUserUi) ? ToChange(native) : null;
    }

    public async Task<NoiseControlChange?> SelectMenuOptionAsync(string optionId)
    {
        NothingAncMode? native = optionId switch
        {
            "adaptive" => NothingAncMode.Adaptive,
            "high" => NothingAncMode.High,
            "mid" => NothingAncMode.Mid,
            "low" => NothingAncMode.Low,
            "transparency" => NothingAncMode.Transparency,
            "off" => NothingAncMode.Off,
            _ => null,
        };
        return native is { } m && await Service.SetAncModeAsync(m, fromUserUi: true) ? ToChange(m) : null;
    }

    public object? CaptureAncSnapshot() => Service.State.AncMode;

    public async Task RestoreAncSnapshotAsync(object? snapshot)
    {
        if (snapshot is NothingAncMode anc)
        {
            await Service.SetAncModeAsync(anc, fromUserUi: true);
        }
    }

    public bool SupportsGamingMode => true;
    public bool? IsGamingModeEnabled => Service.State.LowLatency;
    public string ToggleLabelKey => "LowLatency";
    public Task<bool> SetGamingModeAsync(bool enabled) => Service.SetLowLatencyAsync(enabled);

    public bool SupportsDisconnect => true;
    public Task<bool> ConnectAsync() => BluetoothAdapterHelpers.ConnectAsync(_bluetoothAddress, OnDevicesChanged, RefreshAsync);
    public Task<bool> DisconnectAsync() => Service.DisconnectAsync();

    public event EventHandler? Changed;
    public event EventHandler<NoiseControlChange>? ExternalModeChanged;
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

    private static NoiseControlChange ToChange(NothingAncMode mode)
    {
        var unified = mode switch
        {
            NothingAncMode.Off => NoiseControlMode.Off,
            NothingAncMode.Transparency => NoiseControlMode.Ambient,
            _ => NoiseControlMode.Anc,
        };
        return new NoiseControlChange(unified, Loc.NothingAncName(mode), HeadphoneGlyph);
    }
}
