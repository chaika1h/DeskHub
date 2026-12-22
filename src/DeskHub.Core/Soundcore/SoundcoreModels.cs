using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeskHub.Core.Soundcore;

public enum SoundcoreBatteryKind
{
    Single,      // 2 bytes: level, charging
    SingleLevel, // 1 byte: level only
    Dual,        // 4 bytes: left, right, leftCharging, rightCharging
}

public readonly record struct SoundcoreBatteryScale(byte Max, byte Offset = 0)
{
    public static readonly SoundcoreBatteryScale Scale5 = new(5, 0);
    public static readonly SoundcoreBatteryScale Scale10 = new(10, 0);
    public static readonly SoundcoreBatteryScale Scale10Plus1 = new(10, 1);
    public static readonly SoundcoreBatteryScale Scale100 = new(100, 0);

    public int ToPercent(byte raw)
    {
        if (Max == 0) return 0;
        var v = Math.Clamp(raw + Offset, 0, Max);
        return (int)Math.Round(v * 100.0 / Max);
    }
}

public enum SoundcoreEqWriteKind
{
    Plain,          // 02 81: id + bands
    Drc,            // 02 83: id + bands + drc
    HearId,         // 03 86 / 03 87 (depending on age != 0xFF)
    HearIdForce,    // always 03 87
    A3035,
    A3040,
    A3062,
    A3947,
    A3953,
    A3954,
    D1402,
    Parametric038A, // 03 8A: parametric filters (Liberty 5 Pro / Pro Max)
}

public sealed record SoundcoreHearIdLayout(
    int Length,
    int BandsOffset,
    int BandsLength,
    int TimeOffset,
    int? KindOffset,
    int? CustomOffset,
    int? GenreOffset,
    int GenreLength)
{
    public static SoundcoreHearIdLayout End(int n) => new(8 + 2 * n, 1, n, 1 + n, 5 + n, 6 + n, 6 + 2 * n, 2);
    public static SoundcoreHearIdLayout A3035(int n) => new(7 + 2 * n, 1, n, 1 + n, 5 + n, 6 + n, 6 + 2 * n, 1);
    public static readonly SoundcoreHearIdLayout A3040 = new(58, 1, 20, 21, 25, 26, 56, 2);
    public static readonly SoundcoreHearIdLayout A3947 = new(48, 1, 20, 21, 25, 26, 46, 1);
}

public sealed record SoundcoreEqSpec(
    int Channels,
    int Bands,
    SoundcoreEqPresetSet PresetSet,
    SoundcoreEqWriteKind WriteKind,
    SoundcoreHearIdLayout? HearId = null);

public enum SoundcoreModeStyle
{
    None,
    V1NoiseOnly,      // 4 bytes: noise (0/1/2)
    V1AncSubModes,    // 4 bytes: noise + byte 1 Transport/Outdoor/Indoor
    V2ManualAdaptive, // 6-7 bytes: byte 0 noise, byte 3 ancMode (0=Manual, 1=Adaptive), byte 1 hi-nibble level
    V2LevelOnly,      // 6 bytes (Space 2): byte 0 noise, byte 1 hi-nibble level 1..5
    V2WindOnly,       // 6 bytes (Liberty 4): byte 0 noise, byte 4 wind byte
    Slider10,         // 4 bytes (Liberty 4 Pro): byte 0 noise, byte 1 slider (6-level for ANC, 6+level for Trans), byte 3 bit0 wind
    TlvA3956,         // 7 bytes (Liberty 5 Pro / Pro Max): [mode, ancKind, transOption, manualLevel(1..5), adaptiveLevel, scene0, scene1]
}

public sealed record SoundcoreModesSpec(
    SoundcoreModeStyle Style,
    int Length,
    int MaxAncLevel = 0,
    bool HasWindNoise = false,
    bool WindIsBit0 = false,
    int WindByteIndex = 4,
    int? MirrorByteIndex = null,
    int? FixedByteIndex = null,
    byte FixedByteValue = 0,
    bool HasTransparencyMode = false)
{
    public static readonly SoundcoreModesSpec None = new(SoundcoreModeStyle.None, 0);
    public static readonly SoundcoreModesSpec V1Noise = new(SoundcoreModeStyle.V1NoiseOnly, 4);
    public static readonly SoundcoreModesSpec V1Anc = new(SoundcoreModeStyle.V1AncSubModes, 4);
    public static readonly SoundcoreModesSpec SpaceOne = new(SoundcoreModeStyle.V2ManualAdaptive, 6, MaxAncLevel: 5, HasWindNoise: true, WindIsBit0: false, WindByteIndex: 4, MirrorByteIndex: 2);
    public static readonly SoundcoreModesSpec SpaceOnePro = new(SoundcoreModeStyle.V2ManualAdaptive, 6, MaxAncLevel: 5, HasWindNoise: true, WindIsBit0: false, WindByteIndex: 4);
    public static readonly SoundcoreModesSpec SpaceQ45 = new(SoundcoreModeStyle.V2ManualAdaptive, 6, MaxAncLevel: 5, HasWindNoise: true, WindIsBit0: false, WindByteIndex: 4);
    public static readonly SoundcoreModesSpec Space2 = new(SoundcoreModeStyle.V2LevelOnly, 6, MaxAncLevel: 5);
    public static readonly SoundcoreModesSpec V2Lvl3WindBit = new(SoundcoreModeStyle.V2ManualAdaptive, 6, MaxAncLevel: 3, HasWindNoise: true, WindIsBit0: true, WindByteIndex: 4);
    public static readonly SoundcoreModesSpec V2Lvl5WindBit7 = new(SoundcoreModeStyle.V2ManualAdaptive, 7, MaxAncLevel: 5, HasWindNoise: true, WindIsBit0: true, WindByteIndex: 4);
    public static readonly SoundcoreModesSpec V2Lvl5WindBit7Mirror = new(SoundcoreModeStyle.V2ManualAdaptive, 7, MaxAncLevel: 5, HasWindNoise: true, WindIsBit0: true, WindByteIndex: 4, MirrorByteIndex: 2);
    public static readonly SoundcoreModesSpec Liberty4 = new(SoundcoreModeStyle.V2WindOnly, 6, HasWindNoise: true, WindIsBit0: false, WindByteIndex: 4);
    public static readonly SoundcoreModesSpec Liberty4Pro = new(SoundcoreModeStyle.Slider10, 4, MaxAncLevel: 5, HasWindNoise: true, WindIsBit0: true, WindByteIndex: 3);
    public static readonly SoundcoreModesSpec SportX20 = new(SoundcoreModeStyle.V2ManualAdaptive, 6, MaxAncLevel: 3, HasWindNoise: true, WindIsBit0: true, WindByteIndex: 4, FixedByteIndex: 5, FixedByteValue: 0xFF);
    public static readonly SoundcoreModesSpec TlvA3956 = new(SoundcoreModeStyle.TlvA3956, 7, MaxAncLevel: 5, HasTransparencyMode: true);
}

/// <summary>One field in a Soundcore <c>01 01</c> state packet (<c>Length == -1</c> marks Liberty 4's dynamic gap).</summary>
public readonly record struct SoundcoreField(string Key, int Length, bool Optional = false);

[JsonConverter(typeof(SoundcoreModelJsonConverter))]
public sealed record SoundcoreModelProfile(
    string ModelId,
    string Code,
    string DefaultName,
    string[] SerialPrefixes,
    string[] MatchNames,
    bool IsEarbuds,
    string ArtKey,
    SoundcoreField[] Fields,
    SoundcoreBatteryKind BatteryKind,
    SoundcoreBatteryScale BatteryScale,
    SoundcoreBatteryScale? CaseScale,
    SoundcoreModesSpec Modes,
    SoundcoreEqSpec? Eq,
    byte[]? GamingWriteCmd = null,
    bool SupportsDualConnection = false,
    bool IsTlv = false,
    bool UsesIndexedSwitches = false,
    bool UsesIndexedDualConnection = false,
    bool SupportsFindDevice = false,
    bool IsVerified = false)
{
    private bool HasField(string key) => Fields.Any(f => string.Equals(f.Key, key, StringComparison.Ordinal));

    public bool SupportsNoiseControl => Modes.Style != SoundcoreModeStyle.None;
    public bool SupportsAncSubModes => Modes.Style == SoundcoreModeStyle.V1AncSubModes;
    public bool SupportsAncModeKind => Modes.Style is SoundcoreModeStyle.V2ManualAdaptive or SoundcoreModeStyle.TlvA3956;
    public bool SupportsAncLevel => Modes.MaxAncLevel > 0;
    public bool SupportsWindNoise => Modes.HasWindNoise;
    public bool SupportsTransparencyMode => Modes.HasTransparencyMode;
    public bool SupportsEq => Eq is not null;
    public bool SupportsGamingMode => GamingWriteCmd is { Length: 2 };
    public bool SupportsWearingDetection => IsTlv || HasField("wearDetection");
    public bool SupportsAutoPowerOff => IsTlv || HasField("autoOff");
    public bool SupportsVolumeLimit => IsTlv || HasField("volumeLimit");
    public bool SupportsTouchTone => IsTlv || HasField("touchTone");
    public bool SupportsLowBatteryPrompt => IsTlv || HasField("lowBattery");
    public bool SupportsInEarTone => IsTlv || HasField("wearingTone");
    public bool SupportsLdac => UsesIndexedSwitches;
    public bool SupportsEasyChat => IsTlv;
    public bool SupportsSoundField => IsTlv;
    public bool SupportsVoicePickup => IsTlv;
}

/// <summary>Writes a model as its ID only, because every DeskHub process has the same model table.</summary>
public sealed class SoundcoreModelJsonConverter : JsonConverter<SoundcoreModelProfile>
{
    public override SoundcoreModelProfile Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        SoundcoreModels.FindByModelId(reader.GetString());

    public override void Write(Utf8JsonWriter writer, SoundcoreModelProfile value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ModelId);
}

/// <summary>
/// Declarative table of 20 popular Soundcore headphones &amp; earbuds plus a safe generic fallback.
/// Offsets and capabilities match OpenSCQ30 / PairFree real-device captures and Soundcore 5.0.35.
/// </summary>
public static class SoundcoreModels
{
    private static SoundcoreField F(string key, int len) => new(key, len);
    private static SoundcoreField Skip(int len) => new(string.Empty, len);
    private static int EqLen(int channels, int bands) => 2 + channels * bands;

    private static readonly byte[] Gaming01 = [SoundcoreProtocol.GroupGeneral, SoundcoreProtocol.CmdSetGaming01];
    private static readonly byte[] Gaming10 = [SoundcoreProtocol.GroupExtended, SoundcoreProtocol.CmdSetGaming10];

    public static readonly SoundcoreModelProfile GenericFallback = new(
        ModelId: "sc-generic",
        Code: "SOUNDCORE",
        DefaultName: "Soundcore Audio",
        SerialPrefixes: [],
        MatchNames: ["soundcore"],
        IsEarbuds: false,
        ArtKey: "sc_a3004",
        Fields: [F("battery", 2), F("fw", 5), F("serial", 16), F("eq", EqLen(1, 10)), F("modes", 4)],
        BatteryKind: SoundcoreBatteryKind.Single,
        BatteryScale: SoundcoreBatteryScale.Scale5,
        CaseScale: null,
        Modes: SoundcoreModesSpec.V1Noise,
        Eq: new(1, 10, SoundcoreEqPresetSet.A3005, SoundcoreEqWriteKind.Drc));

    public static IReadOnlyList<SoundcoreModelProfile> All { get; } =
    [
        // ---- Over-ear / On-ear Headphones (8) ----
        new(
            ModelId: "sc-a3004",
            Code: "A3004",
            DefaultName: "Soundcore Q20i / Q21i NC",
            SerialPrefixes: ["3004"],
            MatchNames: ["Q21i", "Q20i", "A3004"],
            IsEarbuds: false,
            ArtKey: "sc_a3004",
            Fields: [F("battery", 2), F("fw", 5), F("serial", 16), F("eq", EqLen(1, 10)), F("modes", 4)],
            BatteryKind: SoundcoreBatteryKind.Single,
            BatteryScale: SoundcoreBatteryScale.Scale5,
            CaseScale: null,
            Modes: SoundcoreModesSpec.V1Noise,
            Eq: new(1, 10, SoundcoreEqPresetSet.A3005, SoundcoreEqWriteKind.Drc)),

        new(
            ModelId: "sc-a3005",
            Code: "A3005",
            DefaultName: "Soundcore Q11i",
            SerialPrefixes: ["3005"],
            MatchNames: ["Q11i", "A3005"],
            IsEarbuds: false,
            ArtKey: "sc_a3005",
            Fields: [F("battery", 2), F("fw", 5), F("serial", 16), F("eq", EqLen(1, 10)), Skip(6), F("dual", 1)],
            BatteryKind: SoundcoreBatteryKind.Single,
            BatteryScale: SoundcoreBatteryScale.Scale10Plus1,
            CaseScale: null,
            Modes: SoundcoreModesSpec.None,
            Eq: new(1, 10, SoundcoreEqPresetSet.A3005, SoundcoreEqWriteKind.Drc),
            SupportsDualConnection: true),

        new(
            ModelId: "sc-a3028",
            Code: "A3028",
            DefaultName: "Soundcore Life Q30",
            SerialPrefixes: ["3028", "3029"],
            MatchNames: ["Life Q30", "Soundcore Q30", "Life Tune", "A3028", "A3029"],
            IsEarbuds: false,
            ArtKey: "sc_a3028",
            Fields: [F("battery", 2), F("eq", EqLen(1, 8)), F("gender", 1), F("age", 1), F("hearId", 21), F("modes", 4), F("fw", 5), F("serial", 16)],
            BatteryKind: SoundcoreBatteryKind.Single,
            BatteryScale: SoundcoreBatteryScale.Scale5,
            CaseScale: null,
            Modes: SoundcoreModesSpec.V1Anc,
            Eq: new(1, 8, SoundcoreEqPresetSet.Common, SoundcoreEqWriteKind.Plain)),

        new(
            ModelId: "sc-a3027",
            Code: "A3027",
            DefaultName: "Soundcore Life Q35",
            SerialPrefixes: ["3027", "3030"],
            MatchNames: ["Life Q35", "Soundcore Q35", "Life Tune Pro", "A3027", "A3030"],
            IsEarbuds: false,
            ArtKey: "sc_a3027",
            Fields: [F("battery", 2), F("eq", EqLen(1, 8)), F("gender", 1), F("age", 1), F("hearId", 21), F("modes", 4), F("fw", 5), F("serial", 16)],
            BatteryKind: SoundcoreBatteryKind.Single,
            BatteryScale: SoundcoreBatteryScale.Scale5,
            CaseScale: null,
            Modes: SoundcoreModesSpec.V1Anc,
            Eq: new(1, 8, SoundcoreEqPresetSet.Common, SoundcoreEqWriteKind.Plain)),

        new(
            ModelId: "sc-a3035",
            Code: "A3035",
            DefaultName: "Soundcore Space One",
            SerialPrefixes: ["3035"],
            MatchNames: ["Space One", "A3035"],
            IsEarbuds: false,
            ArtKey: "sc_a3035",
            Fields:
            [
                F("battery", 1), Skip(1), F("fw", 5), F("serial", 16), F("eq", EqLen(1, 10)),
                Skip(2), F("hearId", 27), Skip(3), F("buttons", 1), F("cycle", 1), F("modes", 6),
                Skip(1), F("autoPlay", 1), Skip(4), F("ldac", 1), F("dual", 1),
            ],
            BatteryKind: SoundcoreBatteryKind.SingleLevel,
            BatteryScale: SoundcoreBatteryScale.Scale5,
            CaseScale: null,
            Modes: SoundcoreModesSpec.SpaceOne,
            Eq: new(1, 10, SoundcoreEqPresetSet.A3005, SoundcoreEqWriteKind.A3035, SoundcoreHearIdLayout.A3035(10)),
            SupportsDualConnection: true),

        new(
            ModelId: "sc-a3062",
            Code: "A3062",
            DefaultName: "Soundcore Space One Pro",
            SerialPrefixes: ["3062"],
            MatchNames: ["Space One Pro", "A3062"],
            IsEarbuds: false,
            ArtKey: "sc_a3062",
            Fields:
            [
                F("battery", 2), F("fw", 5), F("serial", 16), F("eq", EqLen(1, 10)),
                Skip(2), F("hearId", 28), Skip(2), F("buttons", 1), F("cycle", 1), F("modes", 6),
                Skip(1), F("lowBattery", 1), F("dolby", 1), F("ldac", 1), F("dual", 1),
            ],
            BatteryKind: SoundcoreBatteryKind.Single,
            BatteryScale: SoundcoreBatteryScale.Scale10Plus1,
            CaseScale: null,
            Modes: SoundcoreModesSpec.SpaceOnePro,
            Eq: new(1, 10, SoundcoreEqPresetSet.A3005, SoundcoreEqWriteKind.A3062, SoundcoreHearIdLayout.End(10)),
            SupportsDualConnection: true),

        new(
            ModelId: "sc-a3040",
            Code: "A3040",
            DefaultName: "Soundcore Space Q45",
            SerialPrefixes: ["3040"],
            MatchNames: ["Space Q45", "Q45", "A3040"],
            IsEarbuds: false,
            ArtKey: "sc_a3040",
            Fields:
            [
                F("battery", 1), Skip(1), F("fw", 5), F("serial", 16), F("eq", EqLen(1, 10)),
                Skip(12), F("buttons", 1), F("cycle", 1), F("modes", 6), Skip(6),
                F("ldac", 1), F("dual", 1), Skip(2), F("autoOff", 2), F("volumeLimit", 3),
                F("voicePrompt", 1), F("lowBattery", 1), Skip(5), F("hearId", 58),
            ],
            BatteryKind: SoundcoreBatteryKind.SingleLevel,
            BatteryScale: SoundcoreBatteryScale.Scale5,
            CaseScale: null,
            Modes: SoundcoreModesSpec.SpaceQ45,
            Eq: new(1, 10, SoundcoreEqPresetSet.A3040, SoundcoreEqWriteKind.A3040, SoundcoreHearIdLayout.A3040),
            SupportsDualConnection: true),

        new(
            ModelId: "sc-d1402",
            Code: "D1402",
            DefaultName: "Soundcore Space 2",
            SerialPrefixes: ["1402"],
            MatchNames: ["Space 2", "D1402"],
            IsEarbuds: false,
            ArtKey: "sc_d1402",
            Fields:
            [
                F("battery", 2), F("fw", 5), F("serial", 16), F("eq", EqLen(1, 10)), F("eqByte", 1), F("age", 1),
                F("hearId", 28), Skip(2), F("buttons", 1), Skip(1), F("cycle", 1), F("mfb", 1), F("modes", 6),
                Skip(1), F("surround", 1), Skip(2), F("voicePrompt", 1), F("lowBattery", 1), F("ldac", 1), F("dual", 1),
            ],
            BatteryKind: SoundcoreBatteryKind.Single,
            BatteryScale: SoundcoreBatteryScale.Scale10Plus1,
            CaseScale: null,
            Modes: SoundcoreModesSpec.Space2,
            Eq: new(1, 10, SoundcoreEqPresetSet.A3005, SoundcoreEqWriteKind.D1402, SoundcoreHearIdLayout.End(10)),
            SupportsDualConnection: true),

        // ---- Earbuds (10) ----
        new(
            ModelId: "sc-a3936",
            Code: "A3936",
            DefaultName: "Soundcore Space A40",
            SerialPrefixes: ["3936"],
            MatchNames: ["Space A40", "A3936"],
            IsEarbuds: true,
            ArtKey: "sc_a3936",
            Fields:
            [
                F("tws", 2), F("battery", 4), F("fw", 10), F("serial", 16), F("eq", EqLen(2, 10)),
                F("age", 1), F("hearId", 48), Skip(1), F("buttons", 12), F("cycle", 1), F("modes", 6),
                F("touchTone", 1), F("case", 1), Skip(1), F("ldac", 1), F("dual", 1), F("autoOff", 2), F("gaming", 1),
            ],
            BatteryKind: SoundcoreBatteryKind.Dual,
            BatteryScale: SoundcoreBatteryScale.Scale5,
            CaseScale: SoundcoreBatteryScale.Scale10,
            Modes: SoundcoreModesSpec.V2Lvl3WindBit,
            Eq: new(2, 10, SoundcoreEqPresetSet.Type2, SoundcoreEqWriteKind.HearIdForce, SoundcoreHearIdLayout.End(20)),
            GamingWriteCmd: Gaming01,
            SupportsDualConnection: true),

        new(
            ModelId: "sc-a3952",
            Code: "A3952",
            DefaultName: "Soundcore Liberty 3 Pro",
            SerialPrefixes: ["3952"],
            MatchNames: ["Liberty 3 Pro", "A3952"],
            IsEarbuds: true,
            ArtKey: "sc_a3952",
            Fields:
            [
                F("tws", 2), F("battery", 4), F("fw", 10), F("serial", 16), F("eq", EqLen(2, 10)),
                F("age", 1), F("hearId", 48), Skip(1), F("buttons", 12), Skip(4), F("cycle", 1), F("modes", 6),
                F("touchTone", 1), F("wearDetection", 1), Skip(1), F("case", 1),
            ],
            BatteryKind: SoundcoreBatteryKind.Dual,
            BatteryScale: SoundcoreBatteryScale.Scale5,
            CaseScale: SoundcoreBatteryScale.Scale5,
            Modes: SoundcoreModesSpec.V2Lvl3WindBit,
            Eq: new(2, 10, SoundcoreEqPresetSet.A3952, SoundcoreEqWriteKind.HearId, SoundcoreHearIdLayout.End(20))),

        new(
            ModelId: "sc-a3953",
            Code: "A3953",
            DefaultName: "Soundcore Liberty 4",
            SerialPrefixes: ["3953"],
            MatchNames: ["Liberty 4", "A3953"],
            IsEarbuds: true,
            ArtKey: "sc_a3953",
            Fields:
            [
                F("tws", 2), F("battery", 4), F("fw", 10), F("serial", 16), F("eq", EqLen(2, 10)),
                F("hidStatus", 1), F("hearId", 48), F("gapBase", 1), F("buttons", 8), Skip(4), F("buttons2", 4),
                F("gap", -1), F("cycle", 1), F("modes", 6), Skip(6), F("wearDetection", 1), Skip(2),
                F("case", 1), Skip(1), F("ldac", 1), F("dual", 1),
            ],
            BatteryKind: SoundcoreBatteryKind.Dual,
            BatteryScale: SoundcoreBatteryScale.Scale5,
            CaseScale: SoundcoreBatteryScale.Scale5,
            Modes: SoundcoreModesSpec.Liberty4,
            Eq: new(2, 10, SoundcoreEqPresetSet.Type2, SoundcoreEqWriteKind.A3953, SoundcoreHearIdLayout.End(20)),
            SupportsDualConnection: true),

        new(
            ModelId: "sc-a3947",
            Code: "A3947",
            DefaultName: "Soundcore Liberty 4 NC",
            SerialPrefixes: ["3947"],
            MatchNames: ["Liberty 4 NC", "A3947"],
            IsEarbuds: true,
            ArtKey: "sc_a3947",
            Fields:
            [
                F("tws", 2), F("battery", 4), F("fw", 10), F("serial", 16), Skip(5), F("eq", EqLen(2, 10)),
                Skip(1), F("hearId", 48), Skip(1), F("buttons", 16), F("cycle", 1), F("modes", 7),
                Skip(6), F("case", 1), Skip(1), F("leak", 1), Skip(1), F("gaming", 1), F("touchTone", 1),
                Skip(2), F("dual", 1),
            ],
            BatteryKind: SoundcoreBatteryKind.Dual,
            BatteryScale: SoundcoreBatteryScale.Scale5,
            CaseScale: SoundcoreBatteryScale.Scale5,
            Modes: SoundcoreModesSpec.V2Lvl5WindBit7,
            Eq: new(2, 10, SoundcoreEqPresetSet.Type2, SoundcoreEqWriteKind.A3947, SoundcoreHearIdLayout.A3947),
            GamingWriteCmd: Gaming10,
            SupportsDualConnection: true),

        new(
            ModelId: "sc-a3954",
            Code: "A3954",
            DefaultName: "Soundcore Liberty 4 Pro",
            SerialPrefixes: ["3954"],
            MatchNames: ["Liberty 4 Pro", "A3954"],
            IsEarbuds: true,
            ArtKey: "sc_a3954",
            Fields:
            [
                F("tws", 2), F("battery", 4), F("fw", 10), F("serial", 16), F("caseFw", 5), F("case", 1), F("caseSerial", 6),
                F("eq", EqLen(2, 10)), Skip(1), F("hearId", 48), Skip(1), F("buttons", 8), F("cycle", 1), F("modes", 4),
                Skip(3), F("caseFeatures", 4), F("airPressure", 1), Skip(3), F("lowBattery", 1), F("ldac", 1), F("dual", 1),
            ],
            BatteryKind: SoundcoreBatteryKind.Dual,
            BatteryScale: SoundcoreBatteryScale.Scale100,
            CaseScale: SoundcoreBatteryScale.Scale10Plus1,
            Modes: SoundcoreModesSpec.Liberty4Pro,
            Eq: new(2, 10, SoundcoreEqPresetSet.Type2, SoundcoreEqWriteKind.A3954, SoundcoreHearIdLayout.End(20)),
            SupportsDualConnection: true),

        new(
            ModelId: "sc-a3957",
            Code: "A3957",
            DefaultName: "Soundcore Liberty 5",
            SerialPrefixes: ["3957"],
            MatchNames: ["Liberty 5", "A3957"],
            IsEarbuds: true,
            ArtKey: "sc_a3957",
            Fields:
            [
                F("tws", 2), F("battery", 4), F("fw", 10), F("serial", 16), Skip(5), F("case", 1), F("eq", EqLen(2, 10)),
                F("age", 1), F("hearId", 48), Skip(1), F("buttons", 8), F("cycle", 1), F("modes", 7), Skip(1),
                F("wearingTone", 1), F("lowBattery", 1), F("ldac", 1), F("dual", 1), F("autoOff", 2), F("volumeLimit", 3),
                F("immersive", 1), Skip(6), F("leak", 1), F("wearDetection", 1), F("touchTone", 1), F("gaming", 1),
            ],
            BatteryKind: SoundcoreBatteryKind.Dual,
            BatteryScale: SoundcoreBatteryScale.Scale10Plus1,
            CaseScale: SoundcoreBatteryScale.Scale10Plus1,
            Modes: SoundcoreModesSpec.V2Lvl5WindBit7,
            Eq: new(2, 10, SoundcoreEqPresetSet.Type2, SoundcoreEqWriteKind.A3954, SoundcoreHearIdLayout.End(20)),
            GamingWriteCmd: Gaming10,
            SupportsDualConnection: true),

        new(
            ModelId: "sc-d1203",
            Code: "D1203",
            DefaultName: "Soundcore Liberty 5 Pro",
            SerialPrefixes: ["1203"],
            MatchNames: ["Liberty 5 Pro", "D1203"],
            IsEarbuds: true,
            ArtKey: "sc_d1203",
            Fields: [],
            BatteryKind: SoundcoreBatteryKind.Dual,
            BatteryScale: SoundcoreBatteryScale.Scale100,
            CaseScale: SoundcoreBatteryScale.Scale100,
            Modes: SoundcoreModesSpec.TlvA3956,
            Eq: new(1, 8, SoundcoreEqPresetSet.A3956, SoundcoreEqWriteKind.Parametric038A),
            SupportsDualConnection: true,
            IsTlv: true,
            UsesIndexedSwitches: true,
            UsesIndexedDualConnection: true,
            SupportsFindDevice: true,
            IsVerified: true),

        new(
            ModelId: "sc-d1204",
            Code: "D1204",
            DefaultName: "Soundcore Liberty 5 Pro Max",
            SerialPrefixes: ["1204"],
            MatchNames: ["Liberty 5 Pro Max", "D1204"],
            IsEarbuds: true,
            ArtKey: "sc_d1204",
            Fields: [],
            BatteryKind: SoundcoreBatteryKind.Dual,
            BatteryScale: SoundcoreBatteryScale.Scale100,
            CaseScale: SoundcoreBatteryScale.Scale100,
            Modes: SoundcoreModesSpec.TlvA3956,
            Eq: new(1, 8, SoundcoreEqPresetSet.A3956, SoundcoreEqWriteKind.Parametric038A),
            SupportsDualConnection: true,
            IsTlv: true,
            UsesIndexedSwitches: true,
            UsesIndexedDualConnection: true,
            SupportsFindDevice: true),

        new(
            ModelId: "sc-a3949",
            Code: "A3949",
            DefaultName: "Soundcore P20i / R50i",
            SerialPrefixes: ["3949"],
            MatchNames: ["P20i", "P25i", "R50i", "A3949"],
            IsEarbuds: true,
            ArtKey: "sc_a3949",
            Fields:
            [
                F("tws", 2), F("battery", 4), F("fw", 10), F("serial", 16), F("eq", EqLen(1, 10)),
                Skip(11), F("buttons", 12), Skip(4), F("gaming", 1),
            ],
            BatteryKind: SoundcoreBatteryKind.Dual,
            BatteryScale: SoundcoreBatteryScale.Scale5,
            CaseScale: null,
            Modes: SoundcoreModesSpec.None,
            Eq: new(1, 10, SoundcoreEqPresetSet.Type2, SoundcoreEqWriteKind.Drc),
            GamingWriteCmd: Gaming01),

        new(
            ModelId: "sc-a3959",
            Code: "A3959",
            DefaultName: "Soundcore P30i / R50i NC",
            SerialPrefixes: ["3959"],
            MatchNames: ["P30i", "R50i NC", "A3959"],
            IsEarbuds: true,
            ArtKey: "sc_a3959",
            Fields:
            [
                F("tws", 2), F("battery", 4), F("fw", 10), F("serial", 16), F("eq", EqLen(1, 10)),
                Skip(11), F("buttons", 8), F("cycle", 1), F("modes", 7), Skip(1), F("touchTone", 1),
                F("dual", 1), F("surround", 1), F("autoOff", 2), F("lowBattery", 1), F("gaming", 1),
            ],
            BatteryKind: SoundcoreBatteryKind.Dual,
            BatteryScale: SoundcoreBatteryScale.Scale10,
            CaseScale: null,
            Modes: SoundcoreModesSpec.V2Lvl5WindBit7Mirror,
            Eq: new(1, 10, SoundcoreEqPresetSet.Type2, SoundcoreEqWriteKind.Drc),
            GamingWriteCmd: Gaming01,
            SupportsDualConnection: true),

        new(
            ModelId: "sc-a3955",
            Code: "A3955",
            DefaultName: "Soundcore P40i",
            SerialPrefixes: ["3955"],
            MatchNames: ["P40i", "A3955"],
            IsEarbuds: true,
            ArtKey: "sc_a3955",
            Fields:
            [
                F("tws", 2), F("battery", 4), F("fw", 10), F("serial", 16), Skip(5), F("case", 1), F("eq", EqLen(2, 10)),
                F("hidStatus", 1), F("hearId", 48), Skip(1), F("buttons", 8), F("cycle", 1), F("modes", 7),
                Skip(6), F("personalizedAnc", 1), Skip(1), F("touchTone", 1), F("dual", 1),
            ],
            BatteryKind: SoundcoreBatteryKind.Dual,
            BatteryScale: SoundcoreBatteryScale.Scale5,
            CaseScale: SoundcoreBatteryScale.Scale5,
            Modes: SoundcoreModesSpec.V2Lvl5WindBit7,
            Eq: new(2, 10, SoundcoreEqPresetSet.Type2, SoundcoreEqWriteKind.A3953, SoundcoreHearIdLayout.End(20)),
            SupportsDualConnection: true),

        new(
            ModelId: "sc-a3968",
            Code: "A3968",
            DefaultName: "Soundcore Sport X20",
            SerialPrefixes: ["3968"],
            MatchNames: ["Sport X20", "A3968"],
            IsEarbuds: true,
            ArtKey: "sc_a3968",
            Fields:
            [
                F("tws", 2), F("battery", 4), F("fw", 10), F("serial", 16), Skip(5), F("case", 1), F("eq", EqLen(2, 10)),
                Skip(1), F("hearId", 48), Skip(1), F("buttons", 6), F("cycle", 1), F("modes", 6),
                Skip(1), F("surround", 1), Skip(1), F("dual", 1),
            ],
            BatteryKind: SoundcoreBatteryKind.Dual,
            BatteryScale: SoundcoreBatteryScale.Scale5,
            CaseScale: SoundcoreBatteryScale.Scale5,
            Modes: SoundcoreModesSpec.SportX20,
            Eq: new(2, 10, SoundcoreEqPresetSet.Type2, SoundcoreEqWriteKind.HearId, SoundcoreHearIdLayout.End(20)),
            SupportsDualConnection: true),
    ];

    public static SoundcoreModelProfile FindByModelId(string? modelId) =>
        All.FirstOrDefault(m => string.Equals(m.ModelId, modelId, StringComparison.OrdinalIgnoreCase))
        ?? GenericFallback;

    public static SoundcoreModelProfile? FindBySerial(string? serial)
    {
        if (string.IsNullOrWhiteSpace(serial)) return null;
        var s = serial.Trim();
        foreach (var m in All)
        {
            foreach (var prefix in m.SerialPrefixes)
            {
                if (s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return m;
                }
            }
        }
        return null;
    }

    public static SoundcoreModelProfile? MatchByUuidOrName(string deviceName, IReadOnlyList<Guid> services)
    {
        var hasVendorUuid = false;
        // 1. Check trailing 5 hex digits of Soundcore vendor UUID (e.g. b3004 -> "3004", d1402 -> "1402").
        foreach (var svc in services)
        {
            if (SoundcoreProtocol.IsVendorServiceUuid(svc, out var tail))
            {
                hasVendorUuid = true;
                if (!string.IsNullOrEmpty(tail))
                {
                    foreach (var m in All)
                    {
                        foreach (var prefix in m.SerialPrefixes)
                        {
                            if (tail.EndsWith(prefix, StringComparison.OrdinalIgnoreCase))
                            {
                                return m;
                            }
                        }
                    }
                }
            }
        }

        // 2. Match most specific model names first (e.g., "Space One Pro" before "Space One", "Liberty 4 Pro"/"Liberty 4 NC" before "Liberty 4", "R50i NC" before "R50i").
        if (!string.IsNullOrWhiteSpace(deviceName))
        {
            SoundcoreModelProfile? best = null;
            var bestLen = 0;
            foreach (var m in All)
            {
                foreach (var token in m.MatchNames)
                {
                    if (token.Length > bestLen && deviceName.Contains(token, StringComparison.OrdinalIgnoreCase))
                    {
                        best = m;
                        bestLen = token.Length;
                    }
                }
            }
            if (best is not null)
            {
                return best;
            }
        }

        // 3. Recognized Soundcore brand via vendor UUID or "soundcore" name -> safe generic Soundcore fallback.
        if (hasVendorUuid || deviceName.Contains("soundcore", StringComparison.OrdinalIgnoreCase))
        {
            return GenericFallback;
        }

        return null;
    }
}
