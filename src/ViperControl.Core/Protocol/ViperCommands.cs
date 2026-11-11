namespace ViperControl.Core.Protocol;

/// <summary>
/// Commands for the Razer Viper V3 HyperSpeed (USB 1532:00B8).
/// Command bytes and encodings follow the device manifest documented by the
/// OpenSynapse project (github.com/A1mAssist/OpenSynapse, AGPL-3.0).
/// </summary>
public static class ViperCommands
{
    public const ushort VendorId = 0x1532;
    public const ushort ProductId = 0x00B8;

    public const int MinDpi = 100;
    public const int MaxDpi = 30000;
    public const int DpiStep = 50;
    public const int MaxStages = 5;
    public const int MinSleepSeconds = 60;
    public const int MaxSleepSeconds = 900;
    public const int MinLowBatteryPercent = 5;
    public const int MaxLowBatteryPercent = 100;
    public const int LowBatteryStep = 5;

    private const int StageSize = 7;
    private const int StagesResponseArguments = 3 + (MaxStages * StageSize); // 38
    private const byte VariableStorage = 0x01;

    // ---- requests -------------------------------------------------------

    public static byte[] GetBattery() => RazerReport.Create(0x02, 0x07, 0x80, []);

    public static byte[] GetPollingRate() => RazerReport.Create(0x01, 0x00, 0x85, []);

    public static byte[] SetPollingRate(int hertz) =>
        RazerReport.Create(0x01, 0x00, 0x05, [PollingCode(hertz)]);

    public static byte[] GetDpi() => RazerReport.Create(0x07, 0x04, 0x85, [0x00]);

    public static byte[] GetDpiStages() => RazerReport.Create(0x50, 0x04, 0x86, [VariableStorage]);

    public static byte[] SetDpiStages(DpiStages state)
    {
        ValidateStages(state);
        var count = state.Stages.Count;
        var args = new byte[3 + (StageSize * count)];
        args[0] = VariableStorage;
        args[1] = (byte)state.ActiveStage;
        args[2] = (byte)count;
        for (var i = 0; i < count; i++)
        {
            var stage = state.Stages[i];
            var offset = 3 + (StageSize * i);
            args[offset] = (byte)i;
            args[offset + 1] = High(stage.X);
            args[offset + 2] = Low(stage.X);
            args[offset + 3] = High(stage.Y);
            args[offset + 4] = Low(stage.Y);
            // offset + 5, + 6 reserved (zero)
        }

        // This product declares the real size (7n + 3) on the write, unlike the 0x50 read.
        return RazerReport.Create((byte)args.Length, 0x04, 0x06, args);
    }

    public static byte[] GetSleepTimeout() => RazerReport.Create(0x02, 0x07, 0x83, []);

    public static byte[] SetSleepTimeout(int seconds)
    {
        if (seconds is < MinSleepSeconds or > MaxSleepSeconds)
        {
            throw new ArgumentOutOfRangeException(nameof(seconds), "Sleep timeout must be 60–900 seconds.");
        }
        return RazerReport.Create(0x02, 0x07, 0x03, [High(seconds), Low(seconds)]);
    }

    public static byte[] GetLowBatteryThreshold() => RazerReport.Create(0x01, 0x07, 0x81, []);

    public static byte[] SetLowBatteryThreshold(int percent) =>
        RazerReport.Create(0x01, 0x07, 0x01, [LowBatteryToRaw(percent)]);

    public static byte[] GetBatteryChemistry() => RazerReport.Create(0x01, 0x07, 0x94, []);

    public static byte[] SetBatteryChemistry(BatteryChemistry chemistry)
    {
        if (!Enum.IsDefined(chemistry))
        {
            throw new ArgumentOutOfRangeException(nameof(chemistry));
        }
        return RazerReport.Create(0x01, 0x07, 0x14, [(byte)chemistry]);
    }

    // ---- reply parsers (arguments start at RazerReport.ArgumentsOffset) --

    public static int ParseBattery(ReadOnlySpan<byte> reply) =>
        (int)Math.Floor(Args(reply, 2)[1] * 100d / 255d);

    public static int ParsePollingRate(ReadOnlySpan<byte> reply) => Args(reply, 1)[0] switch
    {
        0x01 => 1000,
        0x02 => 500,
        0x03 => 333,
        0x04 => 250,
        0x05 => 200,
        0x08 => 125,
        0x0A => 100,
        var raw => throw Invalid($"unknown polling-rate code 0x{raw:X2}"),
    };

    public static DpiStage ParseDpi(ReadOnlySpan<byte> reply)
    {
        var a = Args(reply, 5);
        if (a[0] != 0x00)
        {
            throw Invalid("DPI reply named the wrong profile");
        }
        var x = (a[1] << 8) | a[2];
        var y = (a[3] << 8) | a[4];
        if (!IsValidDpi(x) || !IsValidDpi(y))
        {
            throw Invalid($"DPI {x} × {y} is out of range");
        }
        return new DpiStage(x, y);
    }

    public static DpiStages ParseDpiStages(ReadOnlySpan<byte> reply)
    {
        var a = Args(reply, StagesResponseArguments);
        if (a[0] != VariableStorage)
        {
            throw Invalid($"DPI stages reply named storage 0x{a[0]:X2}");
        }

        int active = a[1];
        int count = a[2];
        if (count is < 1 or > MaxStages)
        {
            throw Invalid($"DPI stage count {count}");
        }
        if (active < 1 || active > count)
        {
            throw Invalid($"active DPI stage {active} of {count}");
        }

        // The stage number field starts at 0 or 1 depending on firmware.
        var numberBase = a[3];
        if (numberBase is not (0x00 or 0x01))
        {
            throw Invalid($"DPI stage numbering starts at {numberBase}");
        }

        var stages = new DpiStage[count];
        for (var i = 0; i < count; i++)
        {
            var offset = 3 + (i * StageSize);
            if (a[offset] != numberBase + i)
            {
                throw Invalid("DPI stage numbers are not contiguous");
            }
            var x = (a[offset + 1] << 8) | a[offset + 2];
            var y = (a[offset + 3] << 8) | a[offset + 4];
            if (!IsValidDpi(x) || !IsValidDpi(y))
            {
                throw Invalid($"DPI stage {i + 1} is {x} × {y}");
            }
            stages[i] = new DpiStage(x, y);
        }
        return new DpiStages(active, stages);
    }

    public static int ParseSleepTimeout(ReadOnlySpan<byte> reply)
    {
        var a = Args(reply, 2);
        var seconds = (a[0] << 8) | a[1];
        if (seconds is < MinSleepSeconds or > MaxSleepSeconds)
        {
            throw Invalid($"sleep timeout {seconds} s");
        }
        return seconds;
    }

    public static int ParseLowBatteryThreshold(ReadOnlySpan<byte> reply) =>
        LowBatteryFromRaw(Args(reply, 1)[0]);

    public static BatteryChemistry ParseBatteryChemistry(ReadOnlySpan<byte> reply)
    {
        var value = (BatteryChemistry)Args(reply, 1)[0];
        return Enum.IsDefined(value) ? value : throw Invalid($"unknown battery type 0x{(byte)value:X2}");
    }

    // ---- encodings --------------------------------------------------------

    public static readonly int[] SupportedPollingRates = [125, 500, 1000];

    public static byte PollingCode(int hertz) => hertz switch
    {
        100 => 0x0A,
        125 => 0x08,
        200 => 0x05,
        250 => 0x04,
        333 => 0x03,
        500 => 0x02,
        1000 => 0x01,
        _ => throw new ArgumentOutOfRangeException(nameof(hertz), "Unsupported polling rate."),
    };

    public static int LowBatteryFromRaw(byte raw) => raw * 100 / 255;

    public static byte LowBatteryToRaw(int percent)
    {
        if (percent is < MinLowBatteryPercent or > MaxLowBatteryPercent || percent % LowBatteryStep != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(percent), "Low-battery warning must be 5–100% in steps of 5.");
        }
        // ceil(percent * 255 / 100), as the official software encodes it.
        return (byte)((percent * 255 + 99) / 100);
    }

    public static bool IsValidDpi(int value) =>
        value is >= MinDpi and <= MaxDpi && value % DpiStep == 0;

    /// <summary>Clamps to the sensor range and rounds to the nearest step of 50.</summary>
    public static int NormalizeDpi(int value)
    {
        var clamped = Math.Clamp(value, MinDpi, MaxDpi);
        return (int)Math.Round(clamped / (double)DpiStep, MidpointRounding.AwayFromZero) * DpiStep;
    }

    public static void ValidateStages(DpiStages state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.Stages is null || state.Stages.Count is < 1 or > MaxStages)
        {
            throw new ArgumentException("Use between 1 and 5 DPI stages.", nameof(state));
        }
        if (state.ActiveStage < 1 || state.ActiveStage > state.Stages.Count)
        {
            throw new ArgumentException("The active stage must be one of the stages.", nameof(state));
        }
        foreach (var stage in state.Stages)
        {
            if (!IsValidDpi(stage.X) || !IsValidDpi(stage.Y))
            {
                throw new ArgumentException(
                    $"DPI must be {MinDpi}–{MaxDpi} in steps of {DpiStep} (got {stage}).", nameof(state));
            }
        }
    }

    private static ReadOnlySpan<byte> Args(ReadOnlySpan<byte> reply, int minimum)
    {
        if (reply.Length != RazerReport.Length)
        {
            throw Invalid("reply has the wrong length");
        }
        if (reply[RazerReport.DataSizeOffset] < minimum)
        {
            throw Invalid($"reply carries {reply[RazerReport.DataSizeOffset]} bytes, expected at least {minimum}");
        }
        return RazerReport.Arguments(reply);
    }

    private static ViperException Invalid(string detail) =>
        new(ViperErrorKind.InvalidReply, $"The mouse sent an unexpected reply ({detail}).");

    private static byte High(int value) => checked((byte)(value >> 8));

    private static byte Low(int value) => (byte)(value & 0xFF);
}
