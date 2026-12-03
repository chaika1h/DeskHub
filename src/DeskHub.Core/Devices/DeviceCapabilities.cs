using DeskHub.Core.Razer;

namespace DeskHub.Core.Devices;

/// <summary>Unified 3-way noise control mode shared across hotkeys, profiles, tray flyout, and OSD.</summary>
public enum NoiseControlMode
{
    Off,
    Anc,
    Ambient,
}

/// <summary>Result of a noise control mode change, ready for OSD rendering without brand-specific switches.</summary>
public sealed record NoiseControlChange(
    NoiseControlMode Mode,
    string DisplayLabel,
    string OsdGlyph);

/// <summary>One radio option exposed by a device's noise control submenu (e.g. ANC strength levels or 3-way modes).</summary>
public sealed record AncMenuOption(
    string Id,
    string Label,
    bool IsSelected);

/// <summary>Notification payload for a mouse DPI switch (button press or software stage change).</summary>
/// <param name="Stage">1-based stage index that now matches, when known.</param>
public sealed record DpiChange(DpiStage Dpi, int? Stage, int? StageCount);

/// <summary>
/// Normalized battery reading for both single-cell devices (mice, headphones, speakers) and
/// dual-bud true-wireless earbuds with optional charging case.
/// </summary>
public sealed record BatteryReading(
    int? PrimaryPercent,
    bool IsChargingPrimary = false,
    bool IsStale = false,
    bool IsDualBud = false,
    int? LeftPercent = null,
    int? RightPercent = null,
    int? CasePercent = null,
    bool IsChargingLeft = false,
    bool IsChargingRight = false)
{
    public static readonly BatteryReading Empty = new(PrimaryPercent: null);

    /// <summary>
    /// Evaluates whether any non-charging battery cell is at or below <paramref name="threshold"/>.
    /// </summary>
    public bool IsLowBattery(int threshold, bool connected)
    {
        if (IsDualBud)
        {
            if (!connected)
            {
                return false;
            }
            return (LeftPercent is { } l && !IsChargingLeft && l <= threshold) ||
                   (RightPercent is { } r && !IsChargingRight && r <= threshold);
        }

        if (IsChargingPrimary)
        {
            return false;
        }
        return PrimaryPercent is { } pct && pct <= threshold;
    }
}

/// <summary>Capability for any device that reports battery state.</summary>
public interface IBatteryReporter
{
    /// <summary>False for devices with no battery at all (e.g. a wired-only mouse), so the UI hides battery rows.</summary>
    bool HasBattery => true;

    int LowBatteryThreshold { get; }
    BatteryReading ReadBattery();
}

/// <summary>Capability for audio devices supporting Active Noise Cancellation / Transparency / Ambient modes.</summary>
public interface IAncControl
{
    bool SupportsNoiseControl { get; }
    NoiseControlMode? CurrentMode { get; }
    string AmbientLabelKey { get; }
    string OsdGlyph { get; }

    IReadOnlyList<AncMenuOption> GetMenuOptions();
    Task<NoiseControlChange?> CycleModeAsync();
    Task<NoiseControlChange?> SetModeAsync(NoiseControlMode mode, bool fromUserUi = true);
    Task<NoiseControlChange?> SelectMenuOptionAsync(string optionId);

    /// <summary>Captures brand-exact ANC state (e.g. Nothing ANC strength) for lossless Auto-Profile restore.</summary>
    object? CaptureAncSnapshot();
    Task RestoreAncSnapshotAsync(object? snapshot);

    event EventHandler<NoiseControlChange>? ExternalModeChanged;
}

/// <summary>Capability for audio devices with a Gaming / Low-Latency toggle.</summary>
public interface IGamingMode
{
    bool SupportsGamingMode { get; }
    bool? IsGamingModeEnabled { get; }
    string ToggleLabelKey { get; }
    Task<bool> SetGamingModeAsync(bool enabled);
}

/// <summary>Capability for mice with software-controllable DPI stages and polling rates.</summary>
public interface IDpiControl
{
    (IReadOnlyList<int> Stages, int ActiveStage, int? PollingHz) GetQuickDpiInfo();
    Task<bool> SelectStageAsync(int oneBasedStage, bool showOsd = true);
    Task<bool> SetDpiDirectAsync(int dpi);
    Task<bool> SetPollingRateAsync(int hz);

    /// <summary>Captures brand-exact DPI stages &amp; polling rate for lossless Auto-Profile restore.</summary>
    object? CaptureDpiSnapshot();
    Task RestoreDpiSnapshotAsync(object? snapshot);

    event EventHandler<DpiChange>? DpiChanged;
}

/// <summary>Capability for Bluetooth devices that support quick Windows Connect / Disconnect.</summary>
public interface IBluetoothConnection
{
    bool SupportsDisconnect { get; }
    Task<bool> ConnectAsync();
    Task<bool> DisconnectAsync();
}

/// <summary>Capability for earbuds with a hardware touchpad lock toggle.</summary>
public interface ITouchpadLock
{
    bool IsTouchpadLocked { get; }
    Task<bool> SetTouchpadLockAsync(bool locked);
}
