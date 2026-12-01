using System.Text.Json.Serialization;

namespace DeskHub.Core.Profiles;

/// <summary>When an auto-profile becomes active and reverts.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ProfileTriggerMode>))]
public enum ProfileTriggerMode
{
    /// <summary>Active from process launch until exit (stays active when Alt-Tabbing to Discord/browser).</summary>
    WhileRunning,

    /// <summary>Active only while the process owns the foreground window (switches on Alt-Tab).</summary>
    WhileFocused,
}

/// <summary>Three-state toggle action inside an Auto-Profile.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ProfileTriState>))]
public enum ProfileTriState
{
    Unchanged,
    On,
    Off,
}

/// <summary>Noise-control target action inside an Auto-Profile.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ProfileNoiseAction>))]
public enum ProfileNoiseAction
{
    Unchanged,
    Anc,
    Transparency,
    Off,
}

/// <summary>
/// A user-configured Game / App Auto-Profile that applies peripheral and audio settings
/// when a target executable runs or gains focus, and restores the previous state afterward.
/// </summary>
public sealed class AutoProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;

    /// <summary>Target executable name (with or without .exe), e.g. "VALORANT-Win64-Shipping.exe" or "cs2".</summary>
    public string ProcessName { get; set; } = string.Empty;

    public ProfileTriggerMode TriggerMode { get; set; } = ProfileTriggerMode.WhileRunning;

    // Optional peripheral actions (null / Unchanged = leave untouched)
    public int? MouseDpi { get; set; }
    public int? MousePollingHz { get; set; }
    public ProfileTriState GamingLowLatency { get; set; } = ProfileTriState.Unchanged;
    public ProfileNoiseAction NoiseControl { get; set; } = ProfileNoiseAction.Unchanged;

    /// <summary>Windows audio playback endpoint ID to switch to (null = leave unchanged).</summary>
    public string? AudioOutputEndpointId { get; set; }

    /// <summary>Cached friendly name of the selected audio output endpoint for UI display.</summary>
    public string? AudioOutputName { get; set; }

    public bool HasAnyAction =>
        MouseDpi is > 0 ||
        MousePollingHz is > 0 ||
        GamingLowLatency != ProfileTriState.Unchanged ||
        NoiseControl != ProfileNoiseAction.Unchanged ||
        !string.IsNullOrWhiteSpace(AudioOutputEndpointId);

    public AutoProfile Clone(bool newId = false) => new()
    {
        Id = newId ? Guid.NewGuid().ToString("N")[..10] : Id,
        Name = Name,
        Enabled = Enabled,
        ProcessName = ProcessName,
        TriggerMode = TriggerMode,
        MouseDpi = MouseDpi,
        MousePollingHz = MousePollingHz,
        GamingLowLatency = GamingLowLatency,
        NoiseControl = NoiseControl,
        AudioOutputEndpointId = AudioOutputEndpointId,
        AudioOutputName = AudioOutputName,
    };
}

/// <summary>
/// Pure deterministic resolver for Game / App Auto-Profiles:
/// WhileFocused matches take priority over WhileRunning matches; list order breaks ties.
/// </summary>
public static class AutoProfileResolver
{
    /// <summary>Normalizes a process path or filename to lowercase without the ".exe" suffix.</summary>
    public static string NormalizeProcessName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var trimmed = raw.Trim();
        var slash = Math.Max(trimmed.LastIndexOf('\\'), trimmed.LastIndexOf('/'));
        if (slash >= 0 && slash + 1 < trimmed.Length)
        {
            trimmed = trimmed[(slash + 1)..];
        }

        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4];
        }

        return trimmed.Trim().ToLowerInvariant();
    }

    /// <summary>
    /// Selects the highest-priority enabled profile matching either the focused window
    /// or currently running processes.
    /// </summary>
    public static AutoProfile? Resolve(
        IReadOnlyList<AutoProfile> profiles,
        string? focusedProcessName,
        IReadOnlySet<string> runningProcessNames)
    {
        var focused = NormalizeProcessName(focusedProcessName);

        // 1. Focused-trigger profiles take precedence over background running profiles.
        if (focused.Length > 0)
        {
            foreach (var p in profiles)
            {
                if (!p.Enabled || p.TriggerMode != ProfileTriggerMode.WhileFocused)
                {
                    continue;
                }
                var target = NormalizeProcessName(p.ProcessName);
                if (target.Length > 0 && string.Equals(target, focused, StringComparison.Ordinal))
                {
                    return p;
                }
            }
        }

        // 2. Running-trigger profiles (also match if the focused app itself is a WhileRunning profile).
        foreach (var p in profiles)
        {
            if (!p.Enabled || p.TriggerMode != ProfileTriggerMode.WhileRunning)
            {
                continue;
            }
            var target = NormalizeProcessName(p.ProcessName);
            if (target.Length == 0)
            {
                continue;
            }
            if ((focused.Length > 0 && string.Equals(target, focused, StringComparison.Ordinal)) ||
                runningProcessNames.Contains(target))
            {
                return p;
            }
        }

        return null;
    }
}
