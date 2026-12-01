namespace DeskHub.Core.Soundcore;

/// <summary>One built-in Soundcore EQ preset with its wire ID and 8-band curve (in tenths of a dB).</summary>
public sealed record SoundcoreEqPreset(string Key, string Label, ushort Id, short[] Bands);

public enum SoundcoreEqPresetSet
{
    Common,
    Type2,
    A3005,
    A3040,
    A3952,
}

/// <summary>
/// Built-in 22-preset Soundcore EQ tables (matching OpenSCQ30 / official Soundcore app captures).
/// </summary>
public static class SoundcoreEqPresets
{
    public static readonly string[] BandLabels = ["100", "200", "400", "800", "1.6k", "3.2k", "6.4k", "12.8k"];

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

    public static SoundcoreEqPreset[] ForSet(SoundcoreEqPresetSet set) => set switch
    {
        SoundcoreEqPresetSet.Type2 => Type2,
        SoundcoreEqPresetSet.A3005 => A3005,
        SoundcoreEqPresetSet.A3040 => A3040,
        SoundcoreEqPresetSet.A3952 => A3952,
        _ => Common,
    };

    public static SoundcoreEqPreset? Find(SoundcoreEqPresetSet set, ushort id) =>
        Array.Find(ForSet(set), p => p.Id == id);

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
