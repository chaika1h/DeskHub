using System.Buffers.Binary;

namespace DeskHub.Core.Samsung;

/// <summary>One decoded Samsung SPP message (msgId + payload).</summary>
public sealed record BudsMessage(byte MsgId, byte[] Payload);

/// <summary>
/// Framing and CRC16-CCITT/XModem for Samsung Galaxy Buds 2 SPP RFCOMM traffic.
/// Wire layout: [0] 0xFD (SOM), [1..2] header LE16 (bits 0..9 = size = 1 + payload + 2),
/// [3] msgId, [4..3+len] payload, [..+2] CRC16-CCITT LE16 over msgId+payload, [last] 0xDD (EOM).
/// </summary>
public static class BudsFrame
{
    public const byte Som = 0xFD;
    public const byte Eom = 0xDD;
    private const int MinFrameLength = 7; // SOM(1) + header(2) + msgId(1) + crc(2) + EOM(1)

    private static readonly ushort[] CrcTable = BuildCrcTable();

    private static ushort[] BuildCrcTable()
    {
        var table = new ushort[256];
        for (var i = 0; i < 256; i++)
        {
            var value = (ushort)(i << 8);
            for (var bit = 0; bit < 8; bit++)
            {
                value = (value & 0x8000) != 0
                    ? (ushort)((value << 1) ^ 0x1021)
                    : (ushort)(value << 1);
            }
            table[i] = value;
        }
        return table;
    }

    /// <summary>CRC16-CCITT/XModem (poly 0x1021, init 0x0000) over msgId + payload.</summary>
    public static ushort ComputeCrc16Ccitt(ReadOnlySpan<byte> data)
    {
        ushort crc = 0;
        foreach (var b in data)
        {
            crc = (ushort)((crc << 8) ^ CrcTable[((crc >> 8) ^ b) & 0xFF]);
        }
        return crc;
    }

    /// <summary>Encodes one outgoing Request frame for Galaxy Buds 2.</summary>
    public static byte[] Encode(byte msgId, ReadOnlySpan<byte> payload = default)
    {
        var bodyLength = 1 + payload.Length;
        var sizeField = (ushort)(bodyLength + 2); // msgId + payload + crc16
        var frame = new byte[3 + sizeField + 1];

        frame[0] = Som;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(1, 2), sizeField);
        frame[3] = msgId;
        payload.CopyTo(frame.AsSpan(4));

        var crc = ComputeCrc16Ccitt(frame.AsSpan(3, bodyLength));
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(3 + bodyLength, 2), crc);
        frame[^1] = Eom;
        return frame;
    }
}

/// <summary>
/// Incrementally extracts validated Samsung SPP frames from a raw RFCOMM byte stream.
/// Resynchronizes automatically if stray bytes or partial frames appear.
/// </summary>
public sealed class BudsFrameDecoder
{
    private readonly List<byte> _buffer = [];

    public void Reset() => _buffer.Clear();

    public IReadOnlyList<BudsMessage> Feed(ReadOnlySpan<byte> chunk)
    {
        foreach (var b in chunk)
        {
            _buffer.Add(b);
        }

        var messages = new List<BudsMessage>();
        while (_buffer.Count > 0)
        {
            var start = _buffer.IndexOf(BudsFrame.Som);
            if (start < 0)
            {
                _buffer.Clear();
                break;
            }
            if (start > 0)
            {
                _buffer.RemoveRange(0, start);
            }
            if (_buffer.Count < 6)
            {
                break;
            }

            var header = (ushort)(_buffer[1] | (_buffer[2] << 8));
            var size = header & 0x3FF;
            if ((header & 0xCC00) != 0 || size < 3)
            {
                _buffer.RemoveAt(0);
                continue;
            }

            var total = 3 + size + 1;
            if (_buffer.Count < total)
            {
                break;
            }

            if (_buffer[total - 1] != BudsFrame.Eom)
            {
                _buffer.RemoveAt(0);
                continue;
            }

            var bodyLength = size - 2;
            var body = _buffer.GetRange(3, bodyLength).ToArray();
            var expectedCrc = BudsFrame.ComputeCrc16Ccitt(body);
            var actualCrc = (ushort)(_buffer[total - 3] | (_buffer[total - 2] << 8));
            if (actualCrc != expectedCrc)
            {
                _buffer.RemoveAt(0);
                continue;
            }

            var msgId = body[0];
            var payload = new byte[bodyLength - 1];
            Buffer.BlockCopy(body, 1, payload, 0, payload.Length);
            messages.Add(new BudsMessage(msgId, payload));
            _buffer.RemoveRange(0, total);
        }

        return messages;
    }
}
