namespace DeskHub.Core.Samsung;

/// <summary>Constants for Samsung Galaxy Buds 2 (SM-R177).</summary>
public static class BudsConstants
{
    /// <summary>Samsung SppNew RFCOMM service UUID used by Galaxy Buds 2 and newer.</summary>
    public static readonly Guid SppNewUuid = new("2e73a4ad-332d-41fc-90e2-16bef06523f2");

    /// <summary>Vendor UUID prefix whose trailing 4 hex digits carry the Samsung device model id.</summary>
    public const string DeviceIdUuidPrefix = "d908aab5-7a90-4cbe-8641-86a553db";

    /// <summary>Known Galaxy Buds 2 hardware model IDs.</summary>
    public static readonly IReadOnlySet<int> Buds2DeviceIds = new HashSet<int>
    {
        313, 314, 315, 316, 317, 318, 319, 320, 321, 14337,
    };

    public const int MinAmbientVolume = 0;
    public const int MaxAmbientVolume = 2;

    public const int MinAudioBalance = 0;
    public const int CenterAudioBalance = 16;
    public const int MaxAudioBalance = 32;
}

/// <summary>Noise control modes on Galaxy Buds 2.</summary>
public enum BudsNoiseMode : byte
{
    Off = 0,
    Anc = 1,
    Ambient = 2,
}

/// <summary>Built-in equalizer presets on Galaxy Buds 2.</summary>
public enum BudsEqPreset : byte
{
    Normal = 0,
    BassBoost = 1,
    Soft = 2,
    Dynamic = 3,
    Clear = 4,
    TrebleBoost = 5,
}

/// <summary>Touch-and-hold action mapping for each earbud (Samsung StandardTouchMap).</summary>
public enum BudsTouchHoldAction : byte
{
    VoiceAssistant = 1,
    NoiseControl = 2,
    Volume = 3,
    Spotify = 4,
}

/// <summary>
/// Which two noise modes a touch-and-hold "Noise controls" gesture switches between
/// (Samsung "Switch noise controls"), set per earbud.
/// </summary>
public enum BudsNoiseCycle : byte
{
    AncAmbient,
    AncOff,
    AmbientOff,
}

/// <summary>Placement / wearing state reported for each earbud.</summary>
public enum BudsPlacement : byte
{
    Disconnected = 0,
    Wearing = 1,
    Idle = 2,
    InOpenCase = 3,
    InClosedCase = 4,
    Charging = 5,
}

/// <summary>Touchpad lock and per-gesture enable flags (preserved when locking/unlocking).</summary>
public sealed record BudsTouchConfig(
    bool Locked = false,
    bool SingleTap = true,
    bool DoubleTap = true,
    bool TripleTap = true,
    bool TouchHold = true,
    bool DoubleTapCall = true,
    bool TouchHoldCall = true);

/// <summary>Known live state of the Samsung Galaxy Buds 2.</summary>
public sealed record BudsState
{
    public int? BatteryLeft { get; init; }
    public int? BatteryRight { get; init; }
    public int? BatteryCase { get; init; }
    public bool IsLeftCharging { get; init; }
    public bool IsRightCharging { get; init; }
    public bool IsCaseCharging { get; init; }
    public BudsPlacement PlacementLeft { get; init; } = BudsPlacement.Disconnected;
    public BudsPlacement PlacementRight { get; init; } = BudsPlacement.Disconnected;
    public BudsNoiseMode? NoiseMode { get; init; }
    public int AmbientVolume { get; init; } = 1;
    public bool ExtraHighAmbient { get; init; }
    public bool NoiseControlsWithOneEarbud { get; init; }
    public BudsEqPreset EqPreset { get; init; } = BudsEqPreset.Normal;
    public int AudioBalance { get; init; } = BudsConstants.CenterAudioBalance;
    public bool GamingMode { get; init; }
    public BudsTouchConfig Touch { get; init; } = new();
    public BudsTouchHoldAction TouchHoldLeft { get; init; } = BudsTouchHoldAction.NoiseControl;
    public BudsTouchHoldAction TouchHoldRight { get; init; } = BudsTouchHoldAction.NoiseControl;
    /// <summary>Touch-and-hold noise cycle per earbud; null until reported by the buds (Buds 2 only).</summary>
    public BudsNoiseCycle? TouchNoiseCycleLeft { get; init; }
    public BudsNoiseCycle? TouchNoiseCycleRight { get; init; }
    public bool OutsideDoubleTap { get; init; }
    public bool SeamlessConnection { get; init; }
    public bool FindMyEarbudsActive { get; init; }
    public string? FirmwareVersion { get; init; }
    public int Revision { get; init; }

    /// <summary>Lowest connected earbud battery, for summary badges and notifications.</summary>
    public int? LowestBudBattery
    {
        get
        {
            var left = PlacementLeft != BudsPlacement.Disconnected ? BatteryLeft : null;
            var right = PlacementRight != BudsPlacement.Disconnected ? BatteryRight : null;
            return (left, right) switch
            {
                (int l, int r) => Math.Min(l, r),
                (int l, null) => l,
                (null, int r) => r,
                _ => BatteryLeft ?? BatteryRight,
            };
        }
    }
}

/// <summary>Samsung SPP message IDs used for Galaxy Buds 2 daily controls.</summary>
public static class BudsMsgIds
{
    public const byte Ack = 66;
    public const byte StatusUpdated = 96;
    public const byte ExtendedStatusUpdated = 97;
    public const byte VersionInfo = 99;
    public const byte SetAncWithOneEarbud = 111;
    public const byte NoiseControlsUpdate = 119;
    public const byte NoiseControls = 120;
    public const byte SetTouchAndHoldNoiseControls = 121; // "Switch noise controls" cycle, per earbud
    public const byte AmbientVolume = 132;
    public const byte AdjustSoundSync = 133; // Gaming / Low Latency mode
    public const byte Equalizer = 134;
    public const byte ManagerInfo = 136;
    public const byte SetHearingEnhancements = 143; // L/R audio balance (0..32, center 16)
    public const byte LockTouchpad = 144;
    public const byte TouchUpdated = 145;
    public const byte SetTouchpadOption = 146; // Left & right touch-and-hold actions
    public const byte OutsideDoubleTap = 149; // Double-tap earbud edge for volume
    public const byte ExtraHighAmbient = 150; // Extra-loud ambient sound
    public const byte FindMyEarbudsStart = 160;
    public const byte FindMyEarbudsStop = 161;
    public const byte SetSeamlessConnection = 175;
}
