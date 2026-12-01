namespace DeskHub.Core.Logitech;

/// <summary>Raw byte transport for a single Logitech HID++ 2.0 USB interface.</summary>
public interface IHidppChannel : IDisposable
{
    /// <summary>True if the opened HID interface accepts 20-byte long HID++ reports (Report ID 0x11).</summary>
    bool SupportsLongReports { get; }

    /// <summary>Sends a 7-byte short (0x10) or 20-byte long (0x11) HID++ report.</summary>
    void Write(byte[] report);

    /// <summary>Reads the next incoming HID++ report, or returns null on timeout.</summary>
    byte[]? Read(int timeoutMs);
}

/// <summary>HID++ 2.0 wire report framing helpers (7-byte short 0x10 and 20-byte long 0x11).</summary>
public static class HidppReport
{
    public const byte ShortReportId = 0x10;
    public const byte LongReportId = 0x11;
    public const int ShortLength = 7;
    public const int LongLength = 20;

    /// <summary>Device index used for directly connected USB wired mice.</summary>
    public const byte DirectDeviceIndex = 0xFF;

    /// <summary>Software ID nibble (0x01..0x0F) stamped on requests so responses can be matched.</summary>
    public const byte SoftwareId = 0x0A;

    /// <summary>HID++ 1.0 error report feature index.</summary>
    public const byte ErrorFeatureHidpp10 = 0x8F;

    /// <summary>HID++ 2.0 error report feature index.</summary>
    public const byte ErrorFeatureHidpp20 = 0xFF;

    public static byte[] Build(
        byte deviceIndex,
        byte featureIndex,
        byte functionId,
        ReadOnlySpan<byte> parameters,
        bool preferLong = true)
    {
        var useLong = preferLong || parameters.Length > 3;
        var report = new byte[useLong ? LongLength : ShortLength];
        report[0] = useLong ? LongReportId : ShortReportId;
        report[1] = deviceIndex;
        report[2] = featureIndex;
        report[3] = (byte)(((functionId & 0x0F) << 4) | (SoftwareId & 0x0F));
        var copy = Math.Min(parameters.Length, report.Length - 4);
        parameters[..copy].CopyTo(report.AsSpan(4));
        return report;
    }

    public static bool IsHidppReport(ReadOnlySpan<byte> report) =>
        (report.Length >= ShortLength && report[0] == ShortReportId) ||
        (report.Length >= LongLength && report[0] == LongReportId);

    /// <summary>Matches a normal HID++ 2.0 response to a request issued with <see cref="SoftwareId"/>.</summary>
    public static bool MatchesResponse(ReadOnlySpan<byte> report, byte deviceIndex, byte featureIndex, byte functionId)
    {
        if (!IsHidppReport(report))
        {
            return false;
        }
        return report[1] == deviceIndex &&
               report[2] == featureIndex &&
               report[3] == (byte)(((functionId & 0x0F) << 4) | (SoftwareId & 0x0F));
    }

    /// <summary>Detects a HID++ 1.0 (0x8F) or HID++ 2.0 (0xFF) error frame targeting our request.</summary>
    public static bool TryParseError(
        ReadOnlySpan<byte> report,
        byte deviceIndex,
        byte featureIndex,
        byte functionId,
        out byte errorCode)
    {
        errorCode = 0;
        if (!IsHidppReport(report) || report[1] != deviceIndex)
        {
            return false;
        }

        // HID++ 2.0 error: [id, devIdx, 0xFF, featIdx, (func<<4)|swId, errCode, ...]
        if (report[2] == ErrorFeatureHidpp20 &&
            report.Length >= 6 &&
            report[3] == featureIndex &&
            report[4] == (byte)(((functionId & 0x0F) << 4) | (SoftwareId & 0x0F)))
        {
            errorCode = report[5];
            return true;
        }

        // HID++ 1.0 error (e.g. device offline / invalid sub-id on receiver): [0x10, devIdx, 0x8F, subId, addr, errCode, 0]
        if (report[2] == ErrorFeatureHidpp10 &&
            report.Length >= 6 &&
            report[3] == featureIndex)
        {
            errorCode = report[5];
            return true;
        }

        return false;
    }
}
