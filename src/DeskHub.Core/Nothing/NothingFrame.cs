using System.Buffers.Binary;

namespace DeskHub.Core.Nothing;

/// <summary>One decoded incoming Nothing NT Link frame.</summary>
public sealed record NothingIncomingFrame(ushort CommandId, byte OpId, byte[] Payload);

/// <summary>
/// Framing and CRC-16/MODBUS for the Nothing NT Link Bluetooth RFCOMM protocol.
/// Wire layout: [0] 0x55, [1] 0x60, [2] 0x01, [3..4] cmdId LE, [5] length, [6] 0x00,
/// [7] opId, [8..8+len-1] payload, optional [8+len..9+len] CRC-16/MODBUS LE.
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
/// Emits each frame as soon as its header + payload arrive (without blocking on a trailing CRC
/// that some firmware pushes omit), then opportunistically strips the 2-byte CRC if it follows.
/// </summary>
public sealed class NothingFrameDecoder
{
    private const int MaxBuffer = 2048;

    private readonly List<byte> _buffer = [];
    private readonly List<byte> _expectedCrc = [];

    public void Reset()
    {
        _buffer.Clear();
        _expectedCrc.Clear();
    }

    public IReadOnlyList<NothingIncomingFrame> Feed(ReadOnlySpan<byte> chunk)
    {
        foreach (var b in chunk)
        {
            _buffer.Add(b);
        }

        var frames = new List<NothingIncomingFrame>();
        while (true)
        {
            StripExpectedCrc();
            if (_buffer.Count == 0)
            {
                break;
            }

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
            var bodyLength = NothingFrame.HeaderLength + payloadLength;
            if (_buffer.Count < bodyLength)
            {
                if (_buffer.Count > MaxBuffer)
                {
                    _buffer.RemoveAt(0);
                    continue;
                }
                break;
            }

            var raw = _buffer.GetRange(0, bodyLength).ToArray();
            _buffer.RemoveRange(0, bodyLength);

            var crc = NothingFrame.ComputeCrc16Modbus(raw);
            _expectedCrc.Clear();
            _expectedCrc.Add((byte)(crc & 0xFF));
            _expectedCrc.Add((byte)(crc >> 8));

            var commandId = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(3, 2));
            var opId = raw[7];
            var payload = new byte[payloadLength];
            Buffer.BlockCopy(raw, NothingFrame.HeaderLength, payload, 0, payloadLength);

            frames.Add(new NothingIncomingFrame(commandId, opId, payload));
        }

        return frames;
    }

    private void StripExpectedCrc()
    {
        if (_expectedCrc.Count == 0 || _buffer.Count == 0)
        {
            return;
        }
        var n = Math.Min(_expectedCrc.Count, _buffer.Count);
        for (var i = 0; i < n; i++)
        {
            if (_buffer[i] != _expectedCrc[i])
            {
                _expectedCrc.Clear();
                return;
            }
        }
        _buffer.RemoveRange(0, n);
        _expectedCrc.RemoveRange(0, n);
    }
}
