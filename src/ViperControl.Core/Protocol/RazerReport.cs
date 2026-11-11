namespace ViperControl.Core.Protocol;

/// <summary>
/// The 91-byte Razer feature report as Windows sees it:
/// byte 0 is the HID report id (always 0 here), followed by the 90-byte Razer packet.
/// </summary>
/// <remarks>
/// Layout: [0] report id, [1] status, [2] transaction id, [3..4] remaining packets,
/// [5] protocol type, [6] data size, [7] command class, [8] command id,
/// [9..88] arguments, [89] checksum, [90] reserved.
/// </remarks>
public static class RazerReport
{
    public const int Length = 91;
    public const int StatusOffset = 1;
    public const int TransactionOffset = 2;
    public const int DataSizeOffset = 6;
    public const int CommandClassOffset = 7;
    public const int CommandIdOffset = 8;
    public const int ArgumentsOffset = 9;
    public const int ChecksumOffset = 89;
    public const int MaxArguments = 80;

    public const byte StatusNew = 0x00;
    public const byte StatusBusy = 0x01;
    public const byte StatusSuccess = 0x02;
    public const byte StatusFailure = 0x03;
    public const byte StatusNoResponse = 0x04;
    public const byte StatusNotSupported = 0x05;

    public static byte[] Create(byte dataSize, byte commandClass, byte commandId, ReadOnlySpan<byte> arguments)
    {
        if (dataSize > MaxArguments)
        {
            throw new ArgumentOutOfRangeException(nameof(dataSize), "A Razer report carries at most 80 argument bytes.");
        }
        if (arguments.Length > dataSize)
        {
            throw new ArgumentException("Arguments are longer than the declared data size.", nameof(arguments));
        }

        var report = new byte[Length];
        report[DataSizeOffset] = dataSize;
        report[CommandClassOffset] = commandClass;
        report[CommandIdOffset] = commandId;
        arguments.CopyTo(report.AsSpan(ArgumentsOffset));
        report[ChecksumOffset] = Checksum(report);
        return report;
    }

    /// <summary>XOR of bytes 3..88. The transaction id is not covered, so it can change freely.</summary>
    public static byte Checksum(ReadOnlySpan<byte> report)
    {
        EnsureLength(report);
        byte crc = 0;
        for (var i = 3; i <= 88; i++)
        {
            crc ^= report[i];
        }
        return crc;
    }

    /// <summary>Some firmware folds the transaction id into the checksum (XOR of bytes 2..88).</summary>
    public static byte ChecksumIncludingTransaction(ReadOnlySpan<byte> report)
    {
        EnsureLength(report);
        return (byte)(Checksum(report) ^ report[TransactionOffset]);
    }

    public static bool HasValidChecksum(ReadOnlySpan<byte> report) =>
        report.Length == Length &&
        (report[ChecksumOffset] == Checksum(report) ||
         report[ChecksumOffset] == ChecksumIncludingTransaction(report));

    public static bool IsReadCommand(ReadOnlySpan<byte> request) =>
        (request[CommandIdOffset] & 0x80) != 0;

    public static ReadOnlySpan<byte> Arguments(ReadOnlySpan<byte> report) =>
        report.Slice(ArgumentsOffset, MaxArguments);

    public static string Describe(ReadOnlySpan<byte> report) =>
        $"class=0x{report[CommandClassOffset]:X2} cmd=0x{report[CommandIdOffset]:X2} " +
        $"status=0x{report[StatusOffset]:X2} txn=0x{report[TransactionOffset]:X2} size={report[DataSizeOffset]}";

    private static void EnsureLength(ReadOnlySpan<byte> report)
    {
        if (report.Length != Length)
        {
            throw new ArgumentException($"Razer feature reports are {Length} bytes.", nameof(report));
        }
    }
}
