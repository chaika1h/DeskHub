using DeskHub.Core.Logitech;
using DeskHub.Core.Nothing;
using DeskHub.Core.Razer;
using DeskHub.Core.Samsung;
using DeskHub.Core.Soundcore;

namespace DeskHub.Core.Devices;

/// <summary>Protocol driver family that powers a DeskHub device.</summary>
public enum DeviceKind
{
    RazerMouse,
    LogitechMouse,
    NothingAudio,
    SamsungBuds,
    SoundcoreAudio,
    GenericBluetooth,
}

/// <summary>Metadata &amp; capabilities for a supported Razer wireless mouse model.</summary>
/// <remarks>
/// Razer mice ship no bundled artwork: the app shows a vector mouse until the official render for the
/// product ID has been downloaded and cached (RazerArtService).
/// </remarks>
public sealed record RazerMouseSpec(
    string ModelId,
    string DefaultName,
    ushort ProductId,
    bool SupportsChemistry,
    string? BuiltInArtKey = null,
    bool IsVerified = false);

/// <summary>Metadata &amp; capabilities for a supported Nothing / CMF audio model.</summary>
public sealed record NothingAudioSpec(
    string ModelId,
    string DefaultName,
    bool SupportsSpatial,
    bool SupportsPersonalSound,
    bool SupportsCustomEq,
    string? BuiltInArtKey,
    bool IsVerified = false);

/// <summary>Metadata &amp; capabilities for a supported Samsung Galaxy Buds model.</summary>
public sealed record SamsungBudsSpec(
    string ModelId,
    string DefaultName,
    IReadOnlySet<int> DeviceIds,
    string BuiltInArtKey,
    string LeftArtKey,
    string RightArtKey,
    bool IsVerified = false);

/// <summary>Classification result for a paired Bluetooth device during discovery.</summary>
public sealed record BluetoothClassification(
    DeviceKind Kind,
    string ModelId,
    string DefaultName,
    string? BuiltInArtKey);

/// <summary>
/// Built-in catalog of supported Razer wireless mice, Nothing / CMF audio gear, and
/// Samsung Galaxy Buds models, plus automatic classification for discovery and Add Device.
/// </summary>
public static class DeviceCatalog
{
    public const string GenericBluetoothModelId = "generic-bt";

    /// <summary>Supported Razer wireless mice sharing the 90-byte Razer HID protocol (tx 0x1F).</summary>
    public static IReadOnlyList<RazerMouseSpec> RazerMice { get; } =
    [
        new("viper-v3-hyperspeed", "Viper V3 HyperSpeed", ViperCommands.ProductId, SupportsChemistry: true, IsVerified: true),
        new("viper-v3-pro", "Viper V3 Pro", 0x00C1, SupportsChemistry: false),
        new("viper-v3-pro-wired", "Viper V3 Pro (Wired)", 0x00C0, SupportsChemistry: false),
        new("viper-v2-pro", "Viper V2 Pro", 0x00A6, SupportsChemistry: false),
        new("viper-v2-pro-wired", "Viper V2 Pro (Wired)", 0x00A5, SupportsChemistry: false),
        new("deathadder-v3-pro", "DeathAdder V3 Pro", 0x00B7, SupportsChemistry: false),
        new("deathadder-v3-pro-wired", "DeathAdder V3 Pro (Wired)", 0x00B6, SupportsChemistry: false),
        new("deathadder-v3-hyperspeed", "DeathAdder V3 HyperSpeed", 0x00C5, SupportsChemistry: false),
        new("deathadder-v3-hyperspeed-wired", "DeathAdder V3 HyperSpeed (Wired)", 0x00C4, SupportsChemistry: false),
        new("basilisk-v3-pro", "Basilisk V3 Pro", 0x00AB, SupportsChemistry: false),
        new("basilisk-v3-pro-wired", "Basilisk V3 Pro (Wired)", 0x00AA, SupportsChemistry: false),
        new("basilisk-v3-x-hyperspeed", "Basilisk V3 X HyperSpeed", 0x00B9, SupportsChemistry: true),
        new("cobra-pro", "Cobra Pro", 0x00B0, SupportsChemistry: false),
        new("cobra-pro-wired", "Cobra Pro (Wired)", 0x00AF, SupportsChemistry: false),
        new("orochi-v2", "Orochi V2", 0x0094, SupportsChemistry: true),
    ];

    /// <summary>Supported Nothing / CMF audio models sharing the Nothing NT Link RFCOMM protocol.</summary>
    public static IReadOnlyList<NothingAudioSpec> NothingAudioModels { get; } =
    [
        new("cmf-headphone-pro", "CMF Headphone Pro", SupportsSpatial: true, SupportsPersonalSound: true, SupportsCustomEq: true, "cmf_pro", IsVerified: true),
        new("nothing-headphone-1", "Nothing Headphone (1)", SupportsSpatial: true, SupportsPersonalSound: false, SupportsCustomEq: true, "nothing_headphone1"),
        new("nothing-ear", "Nothing Ear", SupportsSpatial: false, SupportsPersonalSound: false, SupportsCustomEq: true, "nothing_ear"),
        new("nothing-ear-a", "Nothing Ear (a)", SupportsSpatial: false, SupportsPersonalSound: false, SupportsCustomEq: true, "nothing_ear_a"),
        new("cmf-buds", "CMF Buds", SupportsSpatial: false, SupportsPersonalSound: false, SupportsCustomEq: true, "cmf_buds"),
    ];

    /// <summary>Supported Samsung Galaxy Buds models sharing the Samsung SppNew RFCOMM protocol.</summary>
    public static IReadOnlyList<SamsungBudsSpec> SamsungBudsModels { get; } =
    [
        new("buds2", "Galaxy Buds 2", BudsConstants.Buds2DeviceIds, "buds2_hero", "buds2_left", "buds2_right", IsVerified: true),
        new("buds2-pro", "Galaxy Buds 2 Pro", new HashSet<int> { 325, 326, 327, 328 }, "buds2_pro_hero", "buds2_pro_left", "buds2_pro_right"),
        new("buds-pro", "Galaxy Buds Pro", new HashSet<int> { 298, 299, 300, 301 }, "buds_pro_hero", "buds_pro_left", "buds_pro_right"),
        new("buds-fe", "Galaxy Buds FE", new HashSet<int> { 330, 331 }, "buds_fe_hero", "buds_fe_left", "buds_fe_right"),
        new("buds-live", "Galaxy Buds Live", new HashSet<int> { 278, 279, 280, 281, 282, 283, 284 }, "buds_live_hero", "buds_live_left", "buds_live_right"),
        new("buds-plus", "Galaxy Buds+", new HashSet<int> { 258, 259, 260, 261, 262, 263, 264, 265, 266 }, "buds_plus_hero", "buds_plus_left", "buds_plus_right"),
        new("buds3", "Galaxy Buds 3", new HashSet<int> { 333, 334 }, "buds3_hero", "buds3_left", "buds3_right"),
        new("buds3-pro", "Galaxy Buds 3 Pro", new HashSet<int> { 340, 341 }, "buds3_pro_hero", "buds3_pro_left", "buds3_pro_right"),
    ];

    public static RazerMouseSpec? FindRazerByPid(ushort productId) =>
        RazerMice.FirstOrDefault(m => m.ProductId == productId);

    public static RazerMouseSpec FindRazerByModelIdOrPid(string? modelId, ushort productId) =>
        RazerMice.FirstOrDefault(m => string.Equals(m.ModelId, modelId, StringComparison.OrdinalIgnoreCase))
        ?? FindRazerByPid(productId)
        ?? new RazerMouseSpec(
            $"razer-{productId:x4}",
            $"Razer Mouse ({productId:X4})",
            productId == 0 ? ViperCommands.ProductId : productId,
            SupportsChemistry: false);

    public static NothingAudioSpec FindNothingModel(string? modelId) =>
        NothingAudioModels.FirstOrDefault(m => string.Equals(m.ModelId, modelId, StringComparison.OrdinalIgnoreCase))
        ?? NothingAudioModels[0];

    public const string GenericSamsungBudsModelId = "buds-generic";

    /// <summary>
    /// Fallback for a Galaxy Buds model we don't recognise (by device ID or name). It is Experimental and is
    /// deliberately not "buds2", so it never gets the verified badge or the Buds 2-only controls and commands.
    /// Reuses the Buds 2 artwork, like the shared case image, as a neutral Galaxy Buds look.
    /// </summary>
    public static SamsungBudsSpec GenericSamsungBuds { get; } =
        new(GenericSamsungBudsModelId, "Galaxy Buds", new HashSet<int>(), "buds2_hero", "buds2_left", "buds2_right");

    public static SamsungBudsSpec FindSamsungModel(string? modelId) =>
        SamsungBudsModels.FirstOrDefault(m => string.Equals(m.ModelId, modelId, StringComparison.OrdinalIgnoreCase))
        ?? GenericSamsungBuds;

    public static SoundcoreModelProfile FindSoundcoreModel(string? modelId) =>
        SoundcoreModels.FindByModelId(modelId);

    public static LogitechMouseSpec FindLogitechModel(string? modelId) =>
        LogitechModels.FindByModelId(modelId);

    /// <summary>
    /// Classifies any paired Windows Bluetooth device into Samsung Buds, Nothing / CMF audio,
    /// Soundcore headphones/earbuds, or Generic Bluetooth using SDP service UUIDs and names.
    /// </summary>
    public static BluetoothClassification ClassifyBluetooth(string name, IReadOnlyList<Guid> services)
    {
        var cleanName = string.IsNullOrWhiteSpace(name) ? "Bluetooth Device" : name.Trim();

        // 1. Samsung Galaxy Buds family (SppNew RFCOMM service UUID).
        if (services.Contains(BudsConstants.SppNewUuid))
        {
            var samsungIds = services
                .Select(BudsProtocol.TryExtractDeviceId)
                .Where(id => id.HasValue)
                .Select(id => id!.Value)
                .ToList();

            var byId = SamsungBudsModels.FirstOrDefault(m => samsungIds.Any(m.DeviceIds.Contains));
            if (byId is not null)
            {
                return new(DeviceKind.SamsungBuds, byId.ModelId, cleanName, byId.BuiltInArtKey);
            }

            var byName = MatchSamsungByName(cleanName);
            return new(DeviceKind.SamsungBuds, byName.ModelId, cleanName, byName.BuiltInArtKey);
        }

        // 2. Nothing / CMF audio family (NT Link RFCOMM service UUID).
        if (services.Contains(NothingConstants.ControlServiceUuid))
        {
            var spec = MatchNothingByName(cleanName);
            return new(DeviceKind.NothingAudio, spec.ModelId, cleanName, spec.BuiltInArtKey);
        }

        // 3. Anker Soundcore headphones & earbuds (vendor RFCOMM UUID or Soundcore model name).
        if (SoundcoreModels.MatchByUuidOrName(cleanName, services) is { } soundcore)
        {
            return new(DeviceKind.SoundcoreAudio, soundcore.ModelId, cleanName, soundcore.ArtKey);
        }

        // 4. Fallback: Generic Bluetooth device (Windows battery % + status + quick disconnect).
        return new(DeviceKind.GenericBluetooth, GenericBluetoothModelId, cleanName, null);
    }

    /// <summary>Builds a stable unique device ID for settings persistence.</summary>
    public static string MakeRazerId(ushort productId) => $"razer:{productId:X4}";

    /// <summary>Builds a stable unique device ID for a Logitech HID++ 2.0 mouse (USB PID + receiver slot).</summary>
    public static string MakeLogitechId(ushort productId, byte deviceIndex) => $"logi:{productId:X4}:{deviceIndex:X2}";

    /// <summary>Builds a stable unique device ID for a Bluetooth MAC address.</summary>
    public static string MakeBluetoothId(ulong address) => $"bt:{address:X12}";

    private static NothingAudioSpec MatchNothingByName(string name)
    {
        if (name.Contains("CMF", StringComparison.OrdinalIgnoreCase) && name.Contains("Headphone", StringComparison.OrdinalIgnoreCase))
            return FindNothingModel("cmf-headphone-pro");
        if (name.Contains("Headphone Pro", StringComparison.OrdinalIgnoreCase))
            return FindNothingModel("cmf-headphone-pro");
        if (name.Contains("Headphone", StringComparison.OrdinalIgnoreCase))
            return FindNothingModel("nothing-headphone-1");
        if (name.Contains("CMF", StringComparison.OrdinalIgnoreCase))
            return FindNothingModel("cmf-buds");
        if (name.Contains("Ear (a)", StringComparison.OrdinalIgnoreCase) || name.Contains("Ear(a)", StringComparison.OrdinalIgnoreCase))
            return FindNothingModel("nothing-ear-a");
        return FindNothingModel("nothing-ear");
    }

    private static SamsungBudsSpec MatchSamsungByName(string name)
    {
        if (name.Contains("Buds3 Pro", StringComparison.OrdinalIgnoreCase) || name.Contains("Buds 3 Pro", StringComparison.OrdinalIgnoreCase))
            return FindSamsungModel("buds3-pro");
        if (name.Contains("Buds3", StringComparison.OrdinalIgnoreCase) || name.Contains("Buds 3", StringComparison.OrdinalIgnoreCase))
            return FindSamsungModel("buds3");
        if (name.Contains("Buds2 Pro", StringComparison.OrdinalIgnoreCase) || name.Contains("Buds 2 Pro", StringComparison.OrdinalIgnoreCase))
            return FindSamsungModel("buds2-pro");
        if (name.Contains("Buds2", StringComparison.OrdinalIgnoreCase) || name.Contains("Buds 2", StringComparison.OrdinalIgnoreCase))
            return FindSamsungModel("buds2");
        if (name.Contains("Buds FE", StringComparison.OrdinalIgnoreCase))
            return FindSamsungModel("buds-fe");
        if (name.Contains("Buds Pro", StringComparison.OrdinalIgnoreCase))
            return FindSamsungModel("buds-pro");
        if (name.Contains("Buds Live", StringComparison.OrdinalIgnoreCase))
            return FindSamsungModel("buds-live");
        if (name.Contains("Buds+", StringComparison.OrdinalIgnoreCase))
            return FindSamsungModel("buds-plus");
        return GenericSamsungBuds;
    }
}
