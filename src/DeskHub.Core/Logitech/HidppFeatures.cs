namespace DeskHub.Core.Logitech;

/// <summary>Standard Logitech HID++ 2.0 feature IDs and pure payload codecs.</summary>
public static class HidppFeatures
{
    public const ushort Root = 0x0000;
    public const ushort FeatureSet = 0x0001;
    public const ushort DeviceFwVersion = 0x0003;
    public const ushort DeviceName = 0x0005;
    public const ushort BatteryStatus = 0x1000;
    public const ushort BatteryVoltage = 0x1001;
    public const ushort UnifiedBattery = 0x1004;
    public const ushort AdjustableDpi = 0x2201;
    public const ushort ReportRate = 0x8060;
    public const ushort ExtendedReportRate = 0x8061;
    public const ushort OnboardProfiles = 0x8100;

    /// <summary>Decodes 0x1000 BatteryStatus getBatteryLevelStatus() payload (bytes 4..6).</summary>
    public static LogitechBatteryInfo? ParseBatteryStatus1000(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 3)
        {
            return null;
        }
        var level = (int)payload[0];
        var status = payload[2];
        // 0 = discharging, 1 = recharging, 2 = almost full, 3 = full, 4 = slow recharge
        var charging = status is 1 or 2 or 3 or 4;
        if (level > 100)
        {
            return null;
        }
        return new LogitechBatteryInfo(Math.Clamp(level, 0, 100), charging, null);
    }

    /// <summary>Decodes 0x1004 UnifiedBattery get_status() payload (bytes 4..7).</summary>
    public static LogitechBatteryInfo? ParseUnifiedBattery1004(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 3)
        {
            return null;
        }
        var soc = (int)payload[0];
        var levelFlags = payload[1];
        var chargingStatus = payload[2];
        var charging = chargingStatus is 1 or 2 or 3;

        if (soc is > 0 and <= 100)
        {
            return new LogitechBatteryInfo(soc, charging, null);
        }

        // Fallback to coarse level bitmask when SoC byte is 0 (e.g. non-fuel-gauge mice).
        int? approx = (levelFlags & 0x08) != 0 ? 95
            : (levelFlags & 0x04) != 0 ? 60
            : (levelFlags & 0x02) != 0 ? 20
            : (levelFlags & 0x01) != 0 ? 5
            : null;
        return approx is { } pct ? new LogitechBatteryInfo(pct, charging, null) : null;
    }

    /// <summary>
    /// Decodes 0x1001 BatteryVoltage getBatteryVoltage() payload (bytes 4..6) and maps millivolts
    /// to an estimated percentage using standard Logitech Li-ion / single-cell AA curves.
    /// </summary>
    public static LogitechBatteryInfo? ParseBatteryVoltage1001(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 3)
        {
            return null;
        }
        var mv = (payload[0] << 8) | payload[1];
        if (mv < 700 || mv > 5000)
        {
            return null;
        }
        var flags = payload[2];
        var charging = (flags & 0x80) != 0 && (flags & 0x07) is 0 or 1 or 2;
        var pct = EstimatePercentFromMillivolts(mv);
        return new LogitechBatteryInfo(pct, charging, mv);
    }

    public static int EstimatePercentFromMillivolts(int mv)
    {
        // Rechargeable Li-ion cell (~3.5V - 4.18V) vs AA/AAA cell (~0.95V - 1.50V)
        if (mv >= 2500)
        {
            // Standard Logitech Li-ion discharge table (G Pro / G703 / MX Master)
            ReadOnlySpan<(int Mv, int Pct)> liIon =
            [
                (4186, 100), (4067, 90), (3989, 80), (3922, 70), (3859, 60),
                (3811, 50), (3778, 40), (3751, 30), (3717, 20), (3671, 10), (3500, 0),
            ];
            return InterpolateCurve(mv, liIon);
        }

        // Single AA alkaline/lithium cell (e.g. G305 Lightspeed)
        ReadOnlySpan<(int Mv, int Pct)> aa =
        [
            (1500, 100), (1420, 85), (1350, 70), (1280, 50),
            (1200, 30), (1120, 15), (1050, 5), (950, 0),
        ];
        return InterpolateCurve(mv, aa);
    }

    private static int InterpolateCurve(int mv, ReadOnlySpan<(int Mv, int Pct)> curve)
    {
        if (mv >= curve[0].Mv) return 100;
        if (mv <= curve[^1].Mv) return 0;

        for (var i = 0; i < curve.Length - 1; i++)
        {
            var hi = curve[i];
            var lo = curve[i + 1];
            if (mv <= hi.Mv && mv >= lo.Mv)
            {
                var t = (double)(mv - lo.Mv) / Math.Max(1, hi.Mv - lo.Mv);
                return Math.Clamp((int)Math.Round(lo.Pct + t * (hi.Pct - lo.Pct)), 0, 100);
            }
        }
        return 0;
    }

    /// <summary>
    /// Decodes 0x2201 AdjustableDpi getSensorDpiList(sensorIdx) payload (bytes 4..19).
    /// Supports both discrete value lists and Logitech's [min, 0xE000|step, max] range encoding.
    /// </summary>
    public static LogitechDpiRange ParseDpiList2201(ReadOnlySpan<byte> payload)
    {
        var discrete = new List<int>();
        var min = 0;
        var max = 0;
        var step = 50;

        // Byte 0 is sensorIdx; 16-bit big-endian entries start at byte 1.
        for (var i = 1; i + 1 < payload.Length; i += 2)
        {
            var raw = (payload[i] << 8) | payload[i + 1];
            if (raw == 0)
            {
                break;
            }
            if ((raw & 0xE000) == 0xE000)
            {
                step = raw & 0x1FFF;
                if (step <= 0) step = 50;
            }
            else
            {
                discrete.Add(raw);
            }
        }

        if (discrete.Count >= 2 && step > 0 && discrete.Count == 2 && discrete[1] > discrete[0])
        {
            min = discrete[0];
            max = discrete[1];
            return new LogitechDpiRange(min, max, step, []);
        }

        if (discrete.Count > 0)
        {
            min = discrete.Min();
            max = discrete.Max();
            return new LogitechDpiRange(min, max, Math.Max(1, step), discrete);
        }

        return new LogitechDpiRange(100, 25600, 50, []);
    }

    /// <summary>Decodes 0x2201 getSensorDpi(sensorIdx) payload -> (currentDpi, defaultDpi).</summary>
    public static (int CurrentDpi, int DefaultDpi)? ParseCurrentDpi2201(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < 5)
        {
            return null;
        }
        var current = (payload[1] << 8) | payload[2];
        var def = (payload[3] << 8) | payload[4];
        if (current <= 0)
        {
            return null;
        }
        return (current, def > 0 ? def : current);
    }

    /// <summary>Decodes 0x8060 ReportRate bitmask (byte 0) into ascending Hz values (125..1000 Hz).</summary>
    public static List<int> ParseReportRateMask8060(byte mask)
    {
        var rates = new List<int>();
        if ((mask & 0x80) != 0) rates.Add(125); // 8 ms
        if ((mask & 0x08) != 0) rates.Add(250); // 4 ms
        if ((mask & 0x02) != 0) rates.Add(500); // 2 ms
        if ((mask & 0x01) != 0) rates.Add(1000); // 1 ms
        return rates;
    }

    public static int? ReportRateMsToHz8060(byte ms) => ms switch
    {
        1 => 1000,
        2 => 500,
        4 => 250,
        8 => 125,
        _ => null,
    };

    public static byte? ReportRateHzToMs8060(int hz) => hz switch
    {
        1000 => 1,
        500 => 2,
        250 => 4,
        125 => 8,
        _ => null,
    };

    /// <summary>
    /// Decodes 0x8061 ExtendedAdjustableReportRate index (0=125Hz .. 6=8000Hz) and capability bitmask.
    /// </summary>
    public static int? ExtendedRateIndexToHz8061(byte index) => index switch
    {
        0 => 125,
        1 => 250,
        2 => 500,
        3 => 1000,
        4 => 2000,
        5 => 4000,
        6 => 8000,
        _ => null,
    };

    public static byte? ExtendedRateHzToIndex8061(int hz) => hz switch
    {
        125 => 0,
        250 => 1,
        500 => 2,
        1000 => 3,
        2000 => 4,
        4000 => 5,
        8000 => 6,
        _ => null,
    };

    public static List<int> ParseExtendedRateMask8061(byte mask)
    {
        var rates = new List<int>();
        for (byte bit = 0; bit <= 6; bit++)
        {
            if ((mask & (1 << bit)) != 0 && ExtendedRateIndexToHz8061(bit) is { } hz)
            {
                rates.Add(hz);
            }
        }
        return rates;
    }
}
