using DeskHub.Core.Devices;
using DeskHub.Core.Ipc;
using DeskHub.Core.Logitech;
using DeskHub.Core.Nothing;
using DeskHub.Core.Razer;
using DeskHub.Core.Samsung;
using DeskHub.Core.Soundcore;

namespace DeskHub.Services.Devices;

/// <summary>
/// What pages and adapters may use of the service that talks to a device. The hardware belongs to the
/// tray process; in the window process these interfaces are mirrors (see <see cref="PeerLink"/>).
/// </summary>
internal interface IDeviceService
{
    bool Connected { get; }
    event EventHandler? Changed;
}

internal interface IRazerMouse : IDeviceService
{
    MouseSnapshot? Snapshot { get; }
    int? Battery { get; }
    string Status { get; }
    string? StatusDetail { get; }
    bool ReceiverPresent { get; }

    void SetFastPolling(bool fast);
    Task RefreshBatteryAsync();
    Task<MouseSnapshot?> RefreshAllAsync();

    // Writes return null on success, or a message to show.
    Task<string?> SetPollingRateAsync(int hz);
    Task<string?> SetSleepSecondsAsync(int seconds);
    Task<string?> SetLowBatteryPercentAsync(int percent);
    Task<string?> SetDpiStagesAsync(DpiStages stages);
    Task<string?> SetChemistryAsync(BatteryChemistry chemistry);
    Task<bool> SelectStageAsync(int oneBasedStage, bool showOsd);
}

internal interface ILogitechMouse : IDeviceService
{
    LogitechSnapshot? Snapshot { get; }
    int? Battery { get; }
    bool IsCharging { get; }
    string Status { get; }
    bool ReceiverPresent { get; }
    IReadOnlyList<int> DpiStages { get; }
    int ActiveStageIndex { get; }

    void SetFastPolling(bool fast);
    Task RefreshBatteryAndDpiAsync();
    Task<LogitechSnapshot?> RefreshAllAsync();
    Task<bool> SetDpiAsync(int dpi, bool showOsd = false);
    Task<bool> SelectStageAsync(int oneBasedStage, bool showOsd = false);
    void SaveDpiStages(IReadOnlyList<int> stages);
    Task<bool> SetPollingRateAsync(int hz);
}

/// <summary>A Bluetooth device that Windows can connect and disconnect.</summary>
internal interface IBluetoothDevice : IDeviceService
{
    string StatusText { get; }
    Task RefreshAsync();
    Task<bool> ConnectAsync();
    Task<bool> DisconnectAsync();
}

internal interface IGenericBluetooth : IBluetoothDevice
{
    int? BatteryPercent { get; }
}

internal interface INothingHeadphones : IBluetoothDevice
{
    NothingState State { get; }

    /// <summary>The noise-cancelling strength that was last used.</summary>
    NothingAncMode PreferredAnc { get; }

    void RequestQuickSync();
    Task<bool> SetAncModeAsync(NothingAncMode mode, bool fromUserUi = true);
    Task<NothingAncMode?> CycleAncModeAsync();
    Task<bool> SetEqPresetAsync(NothingEqPreset preset);
    Task<bool> SetCustomEqAsync(NothingCustomEq eq);
    Task<bool> SetSpatialModeAsync(NothingSpatialMode mode);
    Task<bool> SetLowLatencyAsync(bool enabled);
    Task<bool> SetPersonalSoundAsync(bool enabled);
}

internal interface IGalaxyBuds : IBluetoothDevice
{
    bool IsBuds2 { get; }
    BudsState State { get; }

    void RequestQuickSync();
    Task<bool> SetNoiseModeAsync(BudsNoiseMode mode, bool fromUserUi = true);
    Task<BudsNoiseMode?> CycleNoiseModeAsync();
    Task<bool> SetAmbientVolumeAsync(int level);
    Task<bool> SetEqPresetAsync(BudsEqPreset preset);
    Task<bool> SetGamingModeAsync(bool enabled);
    Task<bool> SetTouchpadLockAsync(bool locked);
    Task<bool> SetSeamlessConnectionAsync(bool enabled);
    Task<bool> SetExtraHighAmbientAsync(bool enabled);
    Task<bool> SetAncWithOneEarbudAsync(bool enabled);
    Task<bool> SetAudioBalanceAsync(int balance);
    Task<bool> SetTouchHoldOptionsAsync(BudsTouchHoldAction left, BudsTouchHoldAction right);
    Task<bool> SetTouchHoldNoiseCycleAsync(BudsNoiseCycle left, BudsNoiseCycle right);
    Task<bool> SetOutsideDoubleTapAsync(bool enabled);
    Task<bool> SetFindMyEarbudsAsync(bool start);
}

internal interface ISoundcoreAudio : IBluetoothDevice
{
    SoundcoreModelProfile Model { get; }
    SoundcoreState State { get; }

    void RequestQuickSync();
    void ApplyManualModel(SoundcoreModelProfile model);
    Task<bool> SetAmbientModeAsync(SoundcoreAmbientMode mode, bool fromUserUi = true);
    Task<SoundcoreAmbientMode?> CycleAmbientModeAsync();
    Task<bool> SetAncSubModeAsync(SoundcoreAncSubMode subMode);
    Task<bool> SetAncModeKindAsync(SoundcoreAncModeKind kind);
    Task<bool> SetAncLevelAsync(int level);
    Task<bool> SetTransparencyModeAsync(SoundcoreTransparencyMode mode);
    Task<bool> SetWindNoiseAsync(bool enabled);
    Task<bool> SetEqPresetAsync(ushort presetId);
    Task<bool> SetCustomEqAsync(short[] eightBands);
    Task<bool> SetGamingModeAsync(bool enabled);
    Task<bool> SetDualConnectionAsync(bool enabled);
    Task<bool> SetWearingDetectionAsync(bool enabled);
    Task<bool> SetLdacAsync(bool enabled);
    Task<bool> SetEasyChatAsync(bool enabled);
    Task<bool> SetSoundFieldAsync(bool enabled);
    Task<bool> SetVoicePickupAsync(bool enabled);
    Task<bool> SetTouchToneAsync(bool enabled);
    Task<bool> SetLowBatteryPromptAsync(bool enabled);
    Task<bool> SetInEarToneAsync(bool enabled);
    Task<bool> SetAutoPowerOffAsync(bool enabled, int durationIndex);
    Task<bool> SetVolumeLimitAsync(bool enabled, int db);
    Task<bool> SetFindDeviceAsync(bool active);
}

/// <summary>Moves device services between the processes.</summary>
internal static class DeviceServiceLink
{
    /// <summary>In the tray process: lets the window process use the service of this device.</summary>
    public static void ExposeDevice(this PeerLink link, DeskDevice device)
    {
        if (device.Service is { } service)
        {
            link.Expose(TargetFor(device.Id), ContractOf(service), service);
        }
    }

    public static void WithdrawDevice(this PeerLink link, string deviceId) => link.Withdraw(TargetFor(deviceId));

    /// <summary>
    /// Returns <paramref name="local"/> itself, or in the window process (where <paramref name="link"/>
    /// is set) a mirror of the same device's service in the tray process.
    /// </summary>
    public static T Resolve<T>(this PeerLink? link, SavedDevice config, T local) where T : class, IDeviceService =>
        link is null ? local : link.Mirror(TargetFor(config.Id), local);

    /// <summary>The most specific device interface that a service implements.</summary>
    public static Type ContractOf(IDeviceService service) =>
        service.GetType().GetInterfaces()
            .Where(i => typeof(IDeviceService).IsAssignableFrom(i))
            .MaxBy(i => i.GetInterfaces().Length)!;

    private static string TargetFor(string deviceId) => "device:" + deviceId;
}
