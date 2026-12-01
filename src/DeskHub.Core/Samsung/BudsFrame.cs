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
    private const int MaxFrameLength = 3 + 0x3FF + 1;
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
            if (_buffer.Count < 7)
            {
                break;
            }

            // Samsung firmware sometimes sets upper bits (e.g. 0x0C00) in the 16-bit header;
            // match GalaxyBudsClient's SppMessage.Decode by masking size = header & 0x3FF only.
            var header = (ushort)(_buffer[1] | (_buffer[2] << 8));
            var size = header & 0x3FF;
            if (size < 3)
            {
                _buffer.RemoveAt(0);
                continue;
            }

            var total = 3 + size + 1;
            if (_buffer.Count < total)
            {
                // If a stray 0xFD byte produced a large bogus size, check whether a valid
                // EOM+CRC-verified frame already exists later in the buffer and resync to it.
                var resync = FindValidFrameOffset(1);
                if (resync > 0)
                {
                    _buffer.RemoveRange(0, resync);
                    continue;
                }
                if (_buffer.Count > MaxFrameLength)
                {
                    _buffer.RemoveAt(0);
                    continue;
                }
                break;
            }

            if (TryDecodeAt(0, out var msg, out var consumed))
            {
                messages.Add(msg!);
                _buffer.RemoveRange(0, consumed);
                continue;
            }

            _buffer.RemoveAt(0);
        }

        return messages;
    }

    private int FindValidFrameOffset(int fromIndex)
    {
        for (var i = fromIndex; i <= _buffer.Count - 7; i++)
        {
            if (_buffer[i] == BudsFrame.Som && TryDecodeAt(i, out _, out _))
            {
                return i;
            }
        }
        return -1;
    }

    private bool TryDecodeAt(int offset, out BudsMessage? message, out int totalLength)
    {
        message = null;
        totalLength = 0;

        if (_buffer.Count - offset < 7 || _buffer[offset] != BudsFrame.Som)
        {
            return false;
        }

        var header = (ushort)(_buffer[offset + 1] | (_buffer[offset + 2] << 8));
        var size = header & 0x3FF;
        if (size < 3)
        {
            return false;
        }

        var total = 3 + size + 1;
        if (_buffer.Count - offset < total)
        {
            return false;
        }

        if (_buffer[offset + total - 1] != BudsFrame.Eom)
        {
            return false;
        }

        var bodyLength = size - 2;
        var body = _buffer.GetRange(offset + 3, bodyLength).ToArray();
        var expectedCrc = BudsFrame.ComputeCrc16Ccitt(body);
        var actualCrc = (ushort)(_buffer[offset + total - 3] | (_buffer[offset + total - 2] << 8));
        if (actualCrc != expectedCrc)
        {
            return false;
        }

        var msgId = body[0];
        var payload = new byte[bodyLength - 1];
        Buffer.BlockCopy(body, 1, payload, 0, payload.Length);
        message = new BudsMessage(msgId, payload);
        totalLength = total;
        return true;
    }
}
