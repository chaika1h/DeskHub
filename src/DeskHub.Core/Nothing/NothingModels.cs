namespace DeskHub.Core.Nothing;

/// <summary>Constants for Nothing / CMF audio devices (specifically CMF Headphone Pro, B175).</summary>
public static class NothingConstants
{
    /// <summary>Nothing NT Link Bluetooth RFCOMM service class UUID.</summary>
    public static readonly Guid ControlServiceUuid = new("aeac4a03-dff5-498f-843a-34487cf133eb");

    /// <summary>Google Fast Pair Message Stream UUID used for passive model-id reads.</summary>
    public static readonly Guid FastPairServiceUuid = new("df21fe2c-2515-4fdb-8886-f12c4d67927c");

    /// <summary>Fast Pair 3-byte model IDs for CMF Headphone Pro (B175: green, white, black).</summary>
    public static readonly IReadOnlySet<string> CmfHeadphoneProModelIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "563DA5",
        "73C9EB",
        "1EFB39",
    };

    public const int MinCustomEqGain = -6;
    public const int MaxCustomEqGain = 6;
}

/// <summary>Noise control mode wire codes for CMF Headphone Pro (B175).</summary>
public enum NothingAncMode : byte
{
    High = 0x01,
    Mid = 0x02,
    Low = 0x03,
    Adaptive = 0x04,
    Off = 0x05,
    Transparency = 0x07,
}

/// <summary>Listening-mode EQ presets for CMF Headphone Pro (B175).</summary>
public enum NothingEqPreset : byte
{
    DiracOpteo = 0,
    Rock = 1,
    Electronic = 2,
    Pop = 3,
    Vocals = 4,
    Classical = 5,
    Custom = 6,
}

/// <summary>Spatial audio stage modes for CMF Headphone Pro (B175).</summary>
public enum NothingSpatialMode : byte
{
    Off = 0x00,
    Concert = 0x02,
    Cinema = 0x03,
}

/// <summary>3-band custom equalizer gains in dB (-6 to +6).</summary>
public sealed record NothingCustomEq(int Bass, int Mid, int Treble)
{
    public static readonly NothingCustomEq Flat = new(0, 0, 0);

    public NothingCustomEq Clamped() => new(
        Math.Clamp(Bass, NothingConstants.MinCustomEqGain, NothingConstants.MaxCustomEqGain),
        Math.Clamp(Mid, NothingConstants.MinCustomEqGain, NothingConstants.MaxCustomEqGain),
        Math.Clamp(Treble, NothingConstants.MinCustomEqGain, NothingConstants.MaxCustomEqGain));
}

/// <summary>Known live state of the CMF Headphone Pro.</summary>
public sealed record NothingState
{
    public int? BatteryPercent { get; init; }
    public bool IsCharging { get; init; }
    public NothingAncMode? AncMode { get; init; }
    public NothingEqPreset? EqPreset { get; init; }
    public NothingCustomEq CustomEq { get; init; } = NothingCustomEq.Flat;
    public NothingSpatialMode? SpatialMode { get; init; }
    public bool? LowLatency { get; init; }
    public bool? PersonalSound { get; init; }
    public string? FirmwareVersion { get; init; }
}

/// <summary>Nothing NT Link 16-bit command IDs (little-endian on the wire).</summary>
public static class NothingCommandIds
{
    // Safe reads (0xC0xx -> 0x40xx replies)
    public const ushort ReadBattery = 0xC007;
    public const ushort ReplyBattery = 0x4007;
    public const ushort PushBattery = 0xE001;

    public const ushort ReadAnc = 0xC01E;
    public const ushort ReplyAnc = 0x401E;
    public const ushort PushAnc = 0xE003;
    public const ushort PushAncAlt = 0x6003;

    public const ushort ReadLowLatency = 0xC041;
    public const ushort ReplyLowLatency = 0x4041;

    public const ushort ReadFirmware = 0xC042;
    public const ushort ReplyFirmware = 0x4042;

    public const ushort ReadCustomEq = 0xC044;
    public const ushort ReplyCustomEq = 0x4044;

    public const ushort ReadSpatial = 0xC04F;
    public const ushort ReplySpatial = 0x404F;

    public const ushort ReadEqPreset = 0xC050;
    public const ushort ReplyEqPreset = 0x4050;

    public const ushort ReadPersonalSound = 0xC05A;
    public const ushort ReplyPersonalSound = 0x405A;
    public const ushort PushPersonalSound = 0xE019;

    // Setting writes (0xF0xx)
    public const ushort WriteUtcTime = 0xF00A;
    public const ushort WriteAnc = 0xF00F;
    public const ushort WriteEqPreset = 0xF01D;
    public const ushort WriteLowLatency = 0xF040;
    public const ushort WriteCustomEq = 0xF041;
    public const ushort WriteSpatial = 0xF052;
    public const ushort WritePersonalSound = 0xF05C;
}
