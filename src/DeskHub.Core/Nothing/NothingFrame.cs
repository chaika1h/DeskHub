using System.Buffers.Binary;

namespace DeskHub.Core.Nothing;

/// <summary>One decoded incoming Nothing NT Link frame.</summary>
public sealed record NothingIncomingFrame(ushort CommandId, byte OpId, byte[] Payload);

/// <summary>
/// Framing and CRC-16/MODBUS for the Nothing NT Link Bluetooth RFCOMM protocol.
/// Wire layout: [0] 0x55, [1] 0x60, [2] 0x01, [3..4] cmdId LE, [5] length, [6] 0x00,
/// [7] opId, [8..8+len-1] payload, [8+len..9+len] CRC-16/MODBUS LE.
/// </summary>
public static class NothingFrame
{
    public const byte StartByte = 0x55;
    public const byte HeaderByte1 = 0x60;
    public const byte HeaderByte2 = 0x01;
    public const int HeaderLength = 8;
    public const int CrcLength = 2;

    /// <summary>CRC-16/MODBUS (poly 0x8005 reflected = 0xA001, init 0xFFFF, no final XOR).</summary>
    public static ushort ComputeCrc16Modbus(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (var b in data)
        {
            crc ^= b;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0
                    ? (ushort)((crc >> 1) ^ 0xA001)
                    : (ushort)(crc >> 1);
            }
        }
        return crc;
    }

    /// <summary>Builds a complete outgoing frame including trailing little-endian CRC-16/MODBUS.</summary>
    public static byte[] Build(ushort commandId, byte opId, ReadOnlySpan<byte> payload = default)
    {
        if (payload.Length > byte.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(payload), "Payload exceeds 255 bytes.");
        }

        var frame = new byte[HeaderLength + payload.Length + CrcLength];
        frame[0] = StartByte;
        frame[1] = HeaderByte1;
        frame[2] = HeaderByte2;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(3, 2), commandId);
        frame[5] = (byte)payload.Length;
        frame[6] = 0x00;
        frame[7] = opId;
        payload.CopyTo(frame.AsSpan(HeaderLength));

        var crc = ComputeCrc16Modbus(frame.AsSpan(0, HeaderLength + payload.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(HeaderLength + payload.Length, CrcLength), crc);
        return frame;
    }
}

/// <summary>
/// Incrementally extracts Nothing NT Link frames from an arbitrary RFCOMM byte stream.
/// Handles split chunks and back-to-back frames in a single read.
/// </summary>
public sealed class NothingFrameDecoder
{
    private readonly List<byte> _buffer = [];

    public void Reset() => _buffer.Clear();

    public IReadOnlyList<NothingIncomingFrame> Feed(ReadOnlySpan<byte> chunk)
    {
        foreach (var b in chunk)
        {
            _buffer.Add(b);
        }

        var frames = new List<NothingIncomingFrame>();
        while (_buffer.Count > 0)
        {
            var start = _buffer.IndexOf(NothingFrame.StartByte);
            if (start < 0)
            {
                _buffer.Clear();
                break;
            }
            if (start > 0)
            {
                _buffer.RemoveRange(0, start);
            }
            if (_buffer.Count < NothingFrame.HeaderLength)
            {
                break;
            }

            var payloadLength = _buffer[5];
            var totalWithCrc = NothingFrame.HeaderLength + payloadLength + NothingFrame.CrcLength;
            if (_buffer.Count < totalWithCrc)
            {
                // Wait for the remainder of the frame (including trailing 2-byte CRC).
                break;
            }

            var raw = _buffer.GetRange(0, totalWithCrc).ToArray();
            var expectedCrc = NothingFrame.ComputeCrc16Modbus(raw.AsSpan(0, NothingFrame.HeaderLength + payloadLength));
            var actualCrc = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(NothingFrame.HeaderLength + payloadLength, 2));

            // If CRC doesn't match and there's another 0x55 start byte inside, resync to avoid stalling.
            if (actualCrc != expectedCrc)
            {
                var nextStart = _buffer.IndexOf(NothingFrame.StartByte, 1);
                if (nextStart > 0 && nextStart < totalWithCrc)
                {
                    _buffer.RemoveRange(0, nextStart);
                    continue;
                }
            }

            var commandId = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(3, 2));
            var opId = raw[7];
            var payload = new byte[payloadLength];
            Buffer.BlockCopy(raw, NothingFrame.HeaderLength, payload, 0, payloadLength);

            frames.Add(new NothingIncomingFrame(commandId, opId, payload));
            _buffer.RemoveRange(0, totalWithCrc);
        }

        return frames;
    }
}
