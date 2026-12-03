namespace DeskHub.Core.Logitech;

/// <summary>Battery snapshot decoded from HID++ 2.0 (0x1004 / 0x1000 / 0x1001).</summary>
public sealed record LogitechBatteryInfo(int Percent, bool IsCharging, int? Millivolts);

/// <summary>Supported DPI range or discrete list returned by 0x2201 AdjustableDpi.</summary>
public sealed record LogitechDpiRange(
    int MinDpi,
    int MaxDpi,
    int StepDpi,
    IReadOnlyList<int> DiscreteValues)
{
    public int Clamp(int dpi)
    {
        if (DiscreteValues.Count > 0)
        {
            return DiscreteValues.OrderBy(v => Math.Abs(v - dpi)).First();
        }
        var clamped = Math.Clamp(dpi, MinDpi, MaxDpi);
        if (StepDpi > 1)
        {
            var offset = clamped - MinDpi;
            clamped = MinDpi + (int)Math.Round((double)offset / StepDpi) * StepDpi;
            clamped = Math.Clamp(clamped, MinDpi, MaxDpi);
        }
        return clamped;
    }
}

/// <summary>Live full state snapshot for a Logitech HID++ 2.0 mouse.</summary>
public sealed record LogitechSnapshot(
    string DeviceName,
    byte DeviceIndex,
    LogitechBatteryInfo? Battery,
    int? CurrentDpi,
    int? DefaultDpi,
    LogitechDpiRange? DpiRange,
    int? PollingRateHz,
    IReadOnlyList<int> SupportedPollingRatesHz,
    bool SupportsOnboardProfiles,
    bool? IsOnboardMode,
    bool HasBatteryFeature = true);

/// <summary>Metadata &amp; artwork mapping for a Logitech mouse model.</summary>
/// <param name="IsWiredOnly">
/// Cable-only mouse with no battery. Only used until the first HID++ probe, which reports
/// whether the mouse actually has a battery feature.
/// </param>
public sealed record LogitechMouseSpec(
    string ModelId,
    string DefaultName,
    string BuiltInArtKey,
    int MaxPollingHz = 1000,
    bool IsVerified = false,
    bool IsWiredOnly = false);

/// <summary>Catalog of Logitech USB receivers, direct wired mice, and model-to-art matching.</summary>
public static class LogitechModels
{
    public const ushort VendorId = 0x046D;

    /// <summary>Known Logitech multi-slot / Lightspeed / Unifying / Logi Bolt USB receiver PIDs.</summary>
    public static IReadOnlySet<ushort> ReceiverPids { get; } = new HashSet<ushort>
    {
        0xC52B, // Unifying Receiver
        0xC52F, // Nano Receiver
        0xC532, // Unifying Receiver (variant)
        0xC539, // Lightspeed Receiver (G Pro / G703 / G903 / G502)
        0xC53A, // PowerPlay Wireless Charging System
        0xC53F, // Lightspeed Receiver (G305 / G304)
        0xC541, // Lightspeed Receiver (G604)
        0xC545, // Lightspeed Receiver (G303 Shroud)
        0xC547, // Lightspeed Receiver (G Pro X Superlight / G502 X)
        0xC548, // Logi Bolt Receiver (MX Master 3S / MX Anywhere 3S)
        0xC54D, // Lightspeed Receiver (G Pro X Superlight 2 / G Pro 2)
        0xC54E, // Lightspeed 8K Receiver
        0xC550, // Lightspeed Receiver (Pro X Superlight 2 DEX / newer)
    };

    /// <summary>Known Logitech wired/direct USB mouse PIDs (when plugged in via USB cable).</summary>
    public static IReadOnlyDictionary<ushort, string> WiredMousePids { get; } = new Dictionary<ushort, string>
    {
        [0xC088] = "g-pro-wireless",
        [0xC08B] = "g502-lightspeed",
        [0xC08C] = "g703-lightspeed",
        [0xC08D] = "g903-lightspeed",
        [0xC094] = "g-pro-x-superlight",
        [0xC096] = "g502-x-plus",
        [0xC097] = "g502-x-lightspeed",
        [0xC09B] = "g-pro-x-superlight-2",
        // G102 / G103 / G203 (Prodigy and LIGHTSYNC), per libratbag's logitech-g102-g203.device.
        [0xC084] = "g102-g203",
        [0xC092] = "g102-g203",
        [0xC09D] = "g102-g203",
        [0x4074] = "g305-lightspeed",
        [0x4093] = "g-pro-x-superlight",
        [0x40A4] = "g-pro-x-superlight-2",
        [0xB023] = "mx-master-3",
        [0xB034] = "mx-master-3s",
        [0xB025] = "mx-anywhere-3",
        [0xB037] = "mx-anywhere-3s",
    };

    public static IReadOnlyList<LogitechMouseSpec> Models { get; } =
    [
        new("g-pro-x-superlight-2", "G Pro X Superlight 2", "logi_superlight", 8000),
        new("g-pro-x-superlight-2-dex", "G Pro X Superlight 2 DEX", "logi_superlight", 8000),
        new("g-pro-x-superlight", "G Pro X Superlight", "logi_superlight", 1000),
        new("g-pro-wireless", "G Pro Wireless", "logi_superlight", 1000),
        new("g305-lightspeed", "G305 Lightspeed", "logi_g305", 1000),
        new("g502-x-plus", "G502 X Plus", "logi_g502x", 1000),
        new("g502-x-lightspeed", "G502 X Lightspeed", "logi_g502x", 1000),
        new("g502-lightspeed", "G502 Lightspeed", "logi_g502x", 1000),
        new("g703-lightspeed", "G703 Lightspeed", "logi_generic", 1000),
        new("g903-lightspeed", "G903 Lightspeed", "logi_g502x", 1000),
        new("mx-master-3s", "MX Master 3S", "logi_mxmaster", 125),
        new("mx-master-3", "MX Master 3", "logi_mxmaster", 125),
        new("mx-anywhere-3s", "MX Anywhere 3S", "logi_mxmaster", 125),
        new("mx-anywhere-3", "MX Anywhere 3", "logi_mxmaster", 125),
        new("g102-g203", "G102 / G203", "logi_generic", 1000, IsWiredOnly: true),
        new("logitech-generic", "Logitech Mouse", "logi_generic", 1000),
    ];

    public static bool IsReceiverPid(ushort pid) => ReceiverPids.Contains(pid);

    public static LogitechMouseSpec FindByModelId(string? modelId) =>
        Models.FirstOrDefault(m => string.Equals(m.ModelId, modelId, StringComparison.OrdinalIgnoreCase))
        ?? Models[^1];

    /// <summary>Matches a live HID++ 2.0 device name (or USB PID) to the closest LogitechMouseSpec.</summary>
    public static LogitechMouseSpec MatchByNameOrPid(string? deviceName, ushort usbPid)
    {
        if (!string.IsNullOrWhiteSpace(deviceName))
        {
            var n = deviceName.Trim();
            if (n.Contains("Superlight 2", StringComparison.OrdinalIgnoreCase) && n.Contains("DEX", StringComparison.OrdinalIgnoreCase))
                return FindByModelId("g-pro-x-superlight-2-dex");
            if (n.Contains("Superlight 2", StringComparison.OrdinalIgnoreCase) || n.Contains("PRO X 2", StringComparison.OrdinalIgnoreCase))
                return FindByModelId("g-pro-x-superlight-2");
            if (n.Contains("Superlight", StringComparison.OrdinalIgnoreCase) || n.Contains("PRO X", StringComparison.OrdinalIgnoreCase))
                return FindByModelId("g-pro-x-superlight");
            if (n.Contains("G Pro", StringComparison.OrdinalIgnoreCase) || n.Contains("PRO Wireless", StringComparison.OrdinalIgnoreCase))
                return FindByModelId("g-pro-wireless");
            if (n.Contains("G305", StringComparison.OrdinalIgnoreCase) || n.Contains("G304", StringComparison.OrdinalIgnoreCase))
                return FindByModelId("g305-lightspeed");
            if (n.Contains("G102", StringComparison.OrdinalIgnoreCase) || n.Contains("G103", StringComparison.OrdinalIgnoreCase) ||
                n.Contains("G203", StringComparison.OrdinalIgnoreCase))
                return FindByModelId("g102-g203");
            if (n.Contains("G502 X Plus", StringComparison.OrdinalIgnoreCase))
                return FindByModelId("g502-x-plus");
            if (n.Contains("G502 X", StringComparison.OrdinalIgnoreCase))
                return FindByModelId("g502-x-lightspeed");
            if (n.Contains("G502", StringComparison.OrdinalIgnoreCase))
                return FindByModelId("g502-lightspeed");
            if (n.Contains("G703", StringComparison.OrdinalIgnoreCase))
                return FindByModelId("g703-lightspeed");
            if (n.Contains("G903", StringComparison.OrdinalIgnoreCase))
                return FindByModelId("g903-lightspeed");
            if (n.Contains("MX Master 3S", StringComparison.OrdinalIgnoreCase))
                return FindByModelId("mx-master-3s");
            if (n.Contains("MX Master", StringComparison.OrdinalIgnoreCase))
                return FindByModelId("mx-master-3");
            if (n.Contains("MX Anywhere 3S", StringComparison.OrdinalIgnoreCase))
                return FindByModelId("mx-anywhere-3s");
            if (n.Contains("MX Anywhere", StringComparison.OrdinalIgnoreCase))
                return FindByModelId("mx-anywhere-3");
        }

        if (WiredMousePids.TryGetValue(usbPid, out var modelId))
        {
            return FindByModelId(modelId);
        }

        return FindByModelId("logitech-generic");
    }
}
