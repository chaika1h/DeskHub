namespace DeskHub.Core.Razer;

public enum BatteryChemistry : byte
{
    Alkaline = 0x00,
    RechargeableNiMh = 0x01,
    Lithium = 0x02,
}

public sealed record DpiStage(int X, int Y)
{
    public bool IsSymmetric => X == Y;

    public override string ToString() => IsSymmetric ? $"{X}" : $"{X} × {Y}";
}

/// <param name="ActiveStage">1-based index into <paramref name="Stages"/>.</param>
public sealed record DpiStages(int ActiveStage, IReadOnlyList<DpiStage> Stages)
{
    public bool SameAs(DpiStages? other) =>
        other is not null &&
        other.ActiveStage == ActiveStage &&
        other.Stages.SequenceEqual(Stages);

    public override string ToString() =>
        $"active {ActiveStage}/{Stages.Count}: " + string.Join(", ", Stages);
}

public enum ViperErrorKind
{
    /// <summary>The mouse did not answer: usually asleep, switched off or out of range.</summary>
    NotResponding,
    /// <summary>The mouse answered but refused the command.</summary>
    Rejected,
    /// <summary>The firmware does not implement this command.</summary>
    NotSupported,
    /// <summary>A reply arrived but did not match what was asked, or had invalid content.</summary>
    InvalidReply,
    /// <summary>Windows could not talk to the receiver (unplugged, or another app holds it).</summary>
    Io,
    /// <summary>A value was written but the mouse reported something else afterwards.</summary>
    ReadbackMismatch,
}

public sealed class ViperException(ViperErrorKind kind, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public ViperErrorKind Kind { get; } = kind;
}

/// <summary>Everything read from the mouse in one pass. Null means that value could not be read.</summary>
public sealed record MouseSnapshot
{
    public int? BatteryPercent { get; init; }
    public int? PollingRateHz { get; init; }
    public DpiStage? CurrentDpi { get; init; }
    public DpiStages? DpiStages { get; init; }
    public int? SleepSeconds { get; init; }
    public int? LowBatteryPercent { get; init; }
    public BatteryChemistry? Chemistry { get; init; }
    public IReadOnlyList<string> Errors { get; init; } = [];
    public bool MouseResponded { get; init; }
}
