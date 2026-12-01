namespace DeskHub.Core.Soundcore;

/// <summary>One built-in Soundcore EQ preset with its wire ID and 8-band curve (in tenths of a dB).</summary>
public sealed record SoundcoreEqPreset(string Key, string Label, ushort Id, short[] Bands);

/// <summary>One parametric filter entry in Soundcore's <c>03 8A</c> EQ packet (13 wire bytes).</summary>
public readonly record struct SoundcoreParametricFilter(byte Type, float GainDb, float FrequencyHz, float Q);

/// <summary>One parametric EQ preset with its command index and biquad filter definitions.</summary>
public sealed record SoundcoreParametricPreset(string Key, string Label, ushort Id, SoundcoreParametricFilter[] Filters);

public enum SoundcoreEqPresetSet
{
    Common,
    Type2,
    A3005,
    A3040,
    A3952,
    A3956,
    A3956Balanced,
}

/// <summary>
/// Built-in Soundcore EQ tables (22-band classic tables plus Soundcore 5.0.35 parametric <c>03 8A</c> tables).
/// </summary>
public static class SoundcoreEqPresets
{
    public static readonly string[] BandLabels = ["100", "200", "400", "800", "1.6k", "3.2k", "6.4k", "12.8k"];
    public static readonly float[] CustomBandFrequenciesHz = [100f, 200f, 400f, 800f, 1600f, 3200f, 6400f, 12800f];
    public const float CustomBandQ = 0.7f;

    public static readonly SoundcoreEqPreset[] Common =
    [
        new("SoundcoreSignature", "Soundcore Signature", 0, [0, 0, 0, 0, 0, 0, 0, 0]),
        new("Acoustic", "Acoustic", 1, [40, 10, 20, 20, 40, 40, 40, 20]),
        new("BassBooster", "Bass Booster", 2, [40, 30, 10, 0, 0, 0, 0, 0]),
        new("BassReducer", "Bass Reducer", 3, [-40, -30, -10, 0, 0, 0, 0, 0]),
        new("Classical", "Classical", 4, [30, 30, -20, -20, 0, 20, 30, 40]),
        new("Podcast", "Podcast", 5, [-30, 20, 40, 40, 30, 20, 0, -20]),
        new("Dance", "Dance", 6, [20, -30, -10, 10, 20, 20, 10, -30]),
        new("Deep", "Deep", 7, [20, 10, 30, 30, 20, -20, -40, -50]),
        new("Electronic", "Electronic", 8, [30, 20, -20, 20, 10, 20, 30, 30]),
        new("Flat", "Flat", 9, [-20, -20, -10, 0, 0, 0, -20, -20]),
        new("HipHop", "Hip-Hop", 10, [20, 30, -10, -10, 20, -10, 20, 30]),
        new("Jazz", "Jazz", 11, [20, 20, -20, -20, 0, 20, 30, 40]),
        new("Latin", "Latin", 12, [0, 0, -20, -20, -20, 0, 30, 50]),
        new("Lounge", "Lounge", 13, [-10, 20, 40, 30, 0, -20, 20, 10]),
        new("Piano", "Piano", 14, [0, 30, 30, 20, 40, 50, 30, 40]),
        new("Pop", "Pop", 15, [-10, 10, 30, 30, 10, -10, -20, -30]),
        new("RnB", "R&B", 16, [60, 20, -20, -20, 20, 30, 30, 40]),
        new("Rock", "Rock", 17, [30, 20, -10, -10, 10, 30, 30, 30]),
        new("SmallSpeakers", "Small Speakers", 18, [40, 30, 10, 0, -20, -30, -40, -40]),
        new("SpokenWord", "Spoken Word", 19, [-30, -20, 10, 20, 20, 10, 0, -30]),
        new("TrebleBooster", "Treble Booster", 20, [-20, -20, -20, -10, 10, 20, 20, 40]),
        new("TrebleReducer", "Treble Reducer", 21, [0, 0, 0, -20, -30, -40, -40, -60]),
    ];

    public static readonly SoundcoreEqPreset[] Type2 = BuildType2();
    public static readonly SoundcoreEqPreset[] A3005 = BuildA3005();
    public static readonly SoundcoreEqPreset[] A3040 = BuildA3040();

    public static readonly SoundcoreEqPreset[] A3952 =
    [
        new("SoundcoreSignature", "Soundcore Signature", 0, [0, 0, 0, 0, 0, 0, 0, 0]),
        new("Acoustic", "Acoustic", 1, [30, -10, 0, 0, 20, 10, 10, -10]),
        new("BassBooster", "Bass Booster", 2, [50, 30, 10, 0, 0, -10, -10, -10]),
        new("BassReducer", "Bass Reducer", 3, [-40, -30, -10, 0, 0, 0, 0, 0]),
        new("Classical", "Classical", 4, [30, 20, -30, -30, -10, 0, 10, 20]),
        new("Podcast", "Podcast", 5, [-40, 10, 30, 0, -40, -40, -30, -60]),
        new("Dance", "Dance", 6, [20, -30, -10, 10, 20, 20, 10, -30]),
        new("Deep", "Deep", 7, [20, 10, 30, 30, 20, -20, -40, -50]),
        new("Electronic", "Electronic", 8, [30, 10, -30, 10, 0, 0, 10, 10]),
        new("Flat", "Flat", 9, [-20, -20, -10, 0, 0, 0, -20, -20]),
        new("HipHop", "Hip-Hop", 10, [20, 30, -10, -10, 20, -10, 20, 30]),
        new("Jazz", "Jazz", 11, [10, 20, -20, -20, 0, 0, 10, 20]),
        new("Latin", "Latin", 12, [-10, 0, -20, -20, -20, -20, 10, 30]),
        new("Lounge", "Lounge", 13, [-20, 20, 40, 30, 0, -30, 10, 0]),
        new("Piano", "Piano", 14, [0, 0, 0, -30, -10, -40, -30, -60]),
        new("Pop", "Pop", 15, [-10, 10, 30, 30, 10, -10, -20, -30]),
        new("RnB", "R&B", 16, [40, 0, -40, -40, 0, 0, 0, 10]),
        new("Rock", "Rock", 17, [20, 0, -30, -30, -10, 0, 10, 20]),
        new("SmallSpeakers", "Small Speakers", 18, [40, 30, 10, 0, -20, -30, -40, -40]),
        new("SpokenWord", "Spoken Word", 19, [-10, -20, 10, 20, -40, -30, -50, -60]),
        new("TrebleBooster", "Treble Booster", 20, [-20, -20, -20, -10, 10, 20, 20, 40]),
        new("TrebleReducer", "Treble Reducer", 21, [0, 0, 0, -20, -30, -60, -40, -60]),
    ];

    // ---- Soundcore 5.0.35 Parametric EQ (03 8A) tables for Liberty 5 Pro / Pro Max (D1203 / D1204) ----

    private static readonly SoundcoreParametricFilter[] A3956SignatureFilters =
    [
        new(1, 3.0f, 30.0f, 0.3f),
        new(1, 1.0f, 50.0f, 1.0f),
        new(2, 1.5f, 7500.0f, 0.7f),
    ];

    private static readonly SoundcoreParametricFilter[] A3956ClearVocalsFilters =
    [
        new(0, -0.9f, 374.0f, 0.7f),
        new(1, 2.4f, 607.0f, 0.3f),
        new(2, 3.0f, 7024.0f, 0.7f),
        new(1, 5.0f, 3200.0f, 0.7f),
    ];

    private static readonly SoundcoreParametricFilter[] A3956PowerfulBassFilters =
    [
        new(1, 6.0f, 80.0f, 0.5f),
        new(1, 2.0f, 200.0f, 2.5f),
        new(1, -1.5f, 522.0f, 1.3f),
        new(1, 1.5f, 3900.0f, 0.5f),
    ];

    private static readonly SoundcoreParametricFilter[] A3956SoothingCalmFilters =
    [
        new(1, 3.0f, 75.0f, 0.7f),
        new(1, 4.0f, 197.0f, 2.5f),
        new(1, -5.0f, 3040.0f, 1.3f),
        new(2, 1.0f, 5600.0f, 0.7f),
    ];

    public static readonly SoundcoreParametricPreset[] A3956Parametric =
    [
        new("SoundcoreSignature", "Soundcore Signature", 0, A3956SignatureFilters),
        new("ClearVocals", "Clear Vocals", 1, A3956ClearVocalsFilters),
        new("PowerfulBass", "Powerful Bass", 2, A3956PowerfulBassFilters),
        new("SoothingCalm", "Soothing Calm", 3, A3956SoothingCalmFilters),
    ];

    public static readonly SoundcoreParametricPreset[] A3956BalancedParametric =
    [
        new("Balanced", "Balanced", 0, A3956SignatureFilters),
        new("ClearVocals", "Clear Vocals", 1, A3956ClearVocalsFilters),
        new("PowerfulBass", "Powerful Bass", 2, A3956PowerfulBassFilters),
        new("SoothingCalm", "Soothing Calm", 3, A3956SoothingCalmFilters),
        new("SoundcoreSignature", "Soundcore Signature", 4, A3956SignatureFilters),
    ];

    public static readonly SoundcoreEqPreset[] A3956 =
    [
        new("SoundcoreSignature", "Soundcore Signature", 0, [0, 0, 0, 0, 0, 0, 0, 0]),
        new("ClearVocals", "Clear Vocals", 1, [-10, -10, 0, 20, 20, 50, 30, 30]),
        new("PowerfulBass", "Powerful Bass", 2, [50, 20, -10, -10, 0, 15, 0, 0]),
        new("SoothingCalm", "Soothing Calm", 3, [30, 40, 0, 0, -20, -50, 10, 10]),
    ];

    public static readonly SoundcoreEqPreset[] A3956Balanced =
    [
        new("Balanced", "Balanced", 0, [0, 0, 0, 0, 0, 0, 0, 0]),
        new("ClearVocals", "Clear Vocals", 1, [-10, -10, 0, 20, 20, 50, 30, 30]),
        new("PowerfulBass", "Powerful Bass", 2, [50, 20, -10, -10, 0, 15, 0, 0]),
        new("SoothingCalm", "Soothing Calm", 3, [30, 40, 0, 0, -20, -50, 10, 10]),
        new("SoundcoreSignature", "Soundcore Signature", 4, [0, 0, 0, 0, 0, 0, 0, 0]),
    ];

    /// <summary>
    /// Resolves the active preset set for a model + firmware (Liberty 5 Pro / Pro Max switch to
    /// <see cref="SoundcoreEqPresetSet.A3956Balanced"/> on firmware ranges 348..398, 448..498, 548..598, 648..698).
    /// </summary>
    public static SoundcoreEqPresetSet ResolvePresetSet(SoundcoreEqSpec eq, string? firmware)
    {
        if (eq.PresetSet == SoundcoreEqPresetSet.A3956 && !string.IsNullOrWhiteSpace(firmware))
        {
            var digits = firmware.Replace(".", string.Empty, StringComparison.Ordinal).Trim();
            if (int.TryParse(digits, out var n) &&
                ((n >= 348 && n <= 398) ||
                 (n >= 448 && n <= 498) ||
                 (n >= 548 && n <= 598) ||
                 (n >= 648 && n <= 698)))
            {
                return SoundcoreEqPresetSet.A3956Balanced;
            }
        }
        return eq.PresetSet;
    }

    public static SoundcoreEqPreset[] ForSet(SoundcoreEqPresetSet set) => set switch
    {
        SoundcoreEqPresetSet.Type2 => Type2,
        SoundcoreEqPresetSet.A3005 => A3005,
        SoundcoreEqPresetSet.A3040 => A3040,
        SoundcoreEqPresetSet.A3952 => A3952,
        SoundcoreEqPresetSet.A3956 => A3956,
        SoundcoreEqPresetSet.A3956Balanced => A3956Balanced,
        _ => Common,
    };

    public static SoundcoreEqPreset? Find(SoundcoreEqPresetSet set, ushort id) =>
        Array.Find(ForSet(set), p => p.Id == id);

    public static SoundcoreParametricPreset? FindParametric(SoundcoreEqPresetSet set, ushort id) => set switch
    {
        SoundcoreEqPresetSet.A3956Balanced => Array.Find(A3956BalancedParametric, p => p.Id == id),
        SoundcoreEqPresetSet.A3956 => Array.Find(A3956Parametric, p => p.Id == id),
        _ => null,
    };

    private static SoundcoreEqPreset[] BuildType2()
    {
        var copy = (SoundcoreEqPreset[])Common.Clone();
        copy[17] = new("Rock", "Rock", 17, [30, 20, -10, -10, 10, 30, 40, 50]);
        return copy;
    }

    private static SoundcoreEqPreset[] BuildA3005()
    {
        var list = new List<SoundcoreEqPreset>(22);
        foreach (var p in Type2)
        {
            if (p.Id == 2)
            {
                list.Add(new("BassBooster", "Bass Booster", 0x7E7E, [40, 30, 10, 0, 0, 0, 0, 0]));
            }
            else
            {
                list.Add(p);
            }
        }
        return [.. list];
    }

    private static SoundcoreEqPreset[] BuildA3040() =>
        Type2.Where(p => p.Id != 2).ToArray();
}
