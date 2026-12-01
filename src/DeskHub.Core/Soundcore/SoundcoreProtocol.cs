namespace DeskHub.Core.Soundcore;

/// <summary>Top-level ambient sound mode shared across Soundcore headphones and earbuds.</summary>
public enum SoundcoreAmbientMode : byte
{
    NoiseCanceling = 0,
    Transparency = 1,
    Normal = 2,
}

/// <summary>V1 ANC environment sub-mode (Life Q30, Life Q35).</summary>
public enum SoundcoreAncSubMode : byte
{
    Transport = 0,
    Outdoor = 1,
    Indoor = 2,
}

/// <summary>V2 ANC mode kind (Space One, Space Q45, Space One Pro, Liberty 3 Pro/4 NC/5/5 Pro, Space A40, P30i/P40i, Sport X20).</summary>
public enum SoundcoreAncModeKind : byte
{
    Manual = 0,
    Adaptive = 1,
}

/// <summary>Transparency sub-mode for Soundcore earbuds that support Vocal Mode (e.g. Liberty 5 Pro).</summary>
public enum SoundcoreTransparencyMode : byte
{
    FullyTransparent = 0,
    VocalMode = 1,
}

/// <summary>One decoded inbound or outbound Soundcore RFCOMM packet.</summary>
public sealed record SoundcorePacket(byte Group, byte Command, byte[] Payload);

/// <summary>
/// Pure framing, checksum, DRC math, and UUID classification for the Soundcore RFCOMM protocol.
/// </summary>
public static class SoundcoreProtocol
{
    /// <summary>Standard Bluetooth SPP fallback UUID when a Soundcore headset lacks a vendor UUID.</summary>
    public static readonly Guid SppUuid = new("00001101-0000-1000-8000-00805f9b34fb");

    /// <summary>Common prefix of Soundcore vendor RFCOMM service UUIDs (last 5 hex chars identify the model).</summary>
    public const string VendorUuidPrefix = "0cf12d31-fac3-4553-bd80-d6832e7";

    /// <summary>Second known Soundcore vendor UUID prefix used by some older Life/Liberty models.</summary>
    public const string AltVendorUuidPrefix = "011cf5da-0000-1000-8000-00805f9b34fb";

    public static readonly byte[] TxHeader = [0x08, 0xEE, 0x00, 0x00, 0x00];
    public static readonly byte[] RxHeader = [0x09, 0xFF, 0x00, 0x00, 0x01];

    public const ushort CustomEqPresetId = 0xFEFE;
    public const short EqMinTenthsDb = -120;
    public const short EqMaxTenthsDb = 134;

    public const byte GroupGeneral = 0x01;
    public const byte GroupEq = 0x02;
    public const byte GroupHearIdEq = 0x03;
    public const byte GroupSoundMode = 0x06;
    public const byte GroupDual = 0x0B;
    public const byte GroupExtended = 0x10;
    public const byte GroupHearing = 0x20;
    public const byte GroupIndexed = 0x41;

    public const byte CmdStateUpdate = 0x01;
    public const byte CmdTwsStatus = 0x02;
    public const byte CmdBatteryLevel = 0x03;
    public const byte CmdBatteryCharging = 0x04;
    public const byte CmdFirmware = 0x05;
    public const byte CmdFindDevicePush = 0x09;
    public const byte CmdGamingPush = 0x11;
    public const byte CmdSetWearingDetection = 0x81;
    public const byte CmdSetTouchTone = 0x83;
    public const byte CmdSetAutoPowerOff = 0x86;
    public const byte CmdSetGaming01 = 0x87;
    public const byte CmdSetInEarTone = 0x8C;

    public const byte CmdSetSoundModes = 0x81;
    public const byte CmdSetEqPlain = 0x81;
    public const byte CmdSetEqDrc = 0x83;
    public const byte CmdSetEqHearIdBasic = 0x86;
    public const byte CmdSetEqHearId = 0x87;
    public const byte CmdSetEqParametric = 0x8A;
    public const byte CmdSetDual = 0x84;

    public const byte CmdSetLowBatteryPrompt = 0x82;
    public const byte CmdSetGaming10 = 0x85;
    public const byte CmdFindDevice = 0x89;

    public const byte CmdSetVolumeLimit = 0x82;

    public const byte CmdSetPromptSwitch = 0x87;
    public const byte CmdSetFunctionSwitch = 0x88;

    // Indexed prompt switch bits (41 87 [bit] [0/1], TLV tag 26)
    public const byte PromptBitTouchTone = 0;
    public const byte PromptBitLowBattery = 1;
    public const byte PromptBitInEarTone = 3;

    // Indexed function switch bits (41 88 [bit] [0/1], TLV tag 27)
    public const byte FuncBitGameMode = 1;
    public const byte FuncBitLdac = 2;
    public const byte FuncBitDualConnection = 3;
    public const byte FuncBitWearingDetection = 8;
    public const byte FuncBitEasyChat = 14;
    public const byte FuncBitSoundField = 29;
    public const byte FuncBitVoicePickup = 57;

    private static readonly double[,] DrcMatrix =
    {
        { 1.26, -0.71 * 0.85, 0.177, -0.0494, 0.0345, -0.0197, 0.0075, -0.00217 },
        { -0.71 * 0.85, 1.73 * 0.95, 0.0, 0.204, -0.068, 0.045, -0.0235, 0.0075 },
        { 0.177, -0.81 * 0.85, 1.73 * 0.95, -0.81 * 0.85, 0.208, -0.07, 0.045, -0.0197 },
        { -0.0494, 0.204, 0.0, 1.73 * 0.95, -0.82 * 0.85, 0.208, -0.068, 0.0345 },
        { 0.0345, -0.068, 0.208, -0.82 * 0.85, 1.73 * 0.95, 0.0, 0.204, -0.0494 },
        { -0.0197, 0.045, -0.07, 0.208, -0.81 * 0.85, 1.73 * 0.95, -0.81 * 0.85, 0.177 },
        { 0.0075, -0.0235, 0.045, -0.068, 0.204, 0.0, 1.83 * 0.95, -0.71 * 0.85 },
        { -0.00217, 0.0075, -0.0197, 0.0345, -0.0494, 0.177, -0.71 * 0.85, 1.5 },
    };

    /// <summary>
    /// Encodes a Soundcore outbound packet:
    /// <c>08 EE 00 00 00 | group | cmd | totalLenLo | totalLenHi | payload | checksum</c>.
    /// </summary>
    public static byte[] Encode(byte group, byte command, ReadOnlySpan<byte> payload = default)
    {
        var totalLen = 5 + 2 + 2 + payload.Length + 1;
        var frame = new byte[totalLen];
        TxHeader.CopyTo(frame, 0);
        frame[5] = group;
        frame[6] = command;
        frame[7] = (byte)(totalLen & 0xFF);
        frame[8] = (byte)((totalLen >> 8) & 0xFF);
        if (!payload.IsEmpty)
        {
            payload.CopyTo(frame.AsSpan(9));
        }

        frame[totalLen - 1] = Checksum(frame.AsSpan(0, totalLen - 1));
        return frame;
    }

    public static byte Checksum(ReadOnlySpan<byte> data)
    {
        var sum = 0;
        for (var i = 0; i < data.Length; i++)
        {
            sum += data[i];
        }
        return (byte)(sum & 0xFF);
    }

    /// <summary>Encodes tenths-of-a-dB gain (-120..+134) into Soundcore wire byte (value + 120).</summary>
    public static byte ToEqByte(short tenthsDb)
    {
        var clamped = Math.Clamp(tenthsDb, EqMinTenthsDb, EqMaxTenthsDb);
        return (byte)(clamped - EqMinTenthsDb);
    }

    /// <summary>Decodes Soundcore wire EQ byte back into tenths of a dB.</summary>
    public static short FromEqByte(byte value) => (short)(value + EqMinTenthsDb);

    /// <summary>
    /// Computes the Soundcore DRC compensation curve from 8 or 10 bands (in tenths of a dB),
    /// matching OpenSCQ30's <c>apply_drc</c> matrix.
    /// </summary>
    public static short[] ApplyDrc(ReadOnlySpan<short> bands)
    {
        var result = new short[bands.Length];
        if (bands.Length < 8)
        {
            bands.CopyTo(result);
            return result;
        }

        Span<double> a = stackalloc double[8];
        for (var i = 0; i < 8; i++)
        {
            a[i] = bands[i] / 10.0;
        }

        var lows = a[2] * 0.81 * 0.85;
        var highs = a[5] * 0.81 * 0.85;

        for (var band = 0; band < bands.Length; band++)
        {
            if (band >= 8)
            {
                result[band] = band == 9 ? (short)-120 : (short)0;
                continue;
            }

            var sum = 0.0;
            for (var i = 0; i < 8; i++)
            {
                if ((band == 1 || band == 3) && i == 2)
                {
                    sum -= lows;
                }
                else if ((band == 4 || band == 6) && i == 5)
                {
                    sum -= highs;
                }
                else
                {
                    sum += a[i] * DrcMatrix[band, i];
                }
            }
            result[band] = (short)Math.Round(sum, MidpointRounding.AwayFromZero);
        }

        return result;
    }

    /// <summary>
    /// Returns true if <paramref name="uuid"/> is a Soundcore vendor RFCOMM service UUID,
    /// extracting the trailing 5 hex characters (e.g. <c>b3004</c> or <c>d1402</c>) when present.
    /// </summary>
    public static bool IsVendorServiceUuid(Guid uuid, out string? tailCode)
    {
        var text = uuid.ToString("D");
        if (text.StartsWith(VendorUuidPrefix, StringComparison.OrdinalIgnoreCase))
        {
            tailCode = text[VendorUuidPrefix.Length..].ToUpperInvariant();
            return true;
        }
        if (string.Equals(text, AltVendorUuidPrefix, StringComparison.OrdinalIgnoreCase))
        {
            tailCode = null;
            return true;
        }
        tailCode = null;
        return false;
    }

    /// <summary>Finds the best Soundcore RFCOMM service UUID from a device's advertised SDP list.</summary>
    public static Guid? PickRfcommServiceUuid(IReadOnlyList<Guid> services)
    {
        foreach (var svc in services)
        {
            if (IsVendorServiceUuid(svc, out _))
            {
                return svc;
            }
        }
        if (services.Contains(SppUuid))
        {
            return SppUuid;
        }
        return null;
    }
}

/// <summary>
/// Streaming frame decoder for Soundcore inbound packets (<c>09 FF 00 00 01 ...</c>).
/// Synchronizes across arbitrary RFCOMM read chunk boundaries and validates additive checksums.
/// </summary>
public sealed class SoundcoreFrameDecoder
{
    private const int MinFrameLength = 10;
    private const int MaxFrameLength = 1024;
    private readonly List<byte> _buf = [];

    public List<SoundcorePacket> Push(ReadOnlySpan<byte> chunk)
    {
        for (var i = 0; i < chunk.Length; i++)
        {
            _buf.Add(chunk[i]);
        }

        var packets = new List<SoundcorePacket>();
        while (_buf.Count >= MinFrameLength)
        {
            var headerIdx = FindRxHeader();
            if (headerIdx < 0)
            {
                // Keep at most the last 4 bytes in case an RX header straddles the chunk boundary.
                if (_buf.Count > 4)
                {
                    _buf.RemoveRange(0, _buf.Count - 4);
                }
                break;
            }

            if (headerIdx > 0)
            {
                _buf.RemoveRange(0, headerIdx);
            }

            if (_buf.Count < MinFrameLength)
            {
                break;
            }

            var totalLen = _buf[7] | (_buf[8] << 8);
            if (totalLen < MinFrameLength || totalLen > MaxFrameLength)
            {
                // False header sync — skip past first byte and resync.
                _buf.RemoveAt(0);
                continue;
            }

            if (_buf.Count < totalLen)
            {
                // Wait for the remaining bytes of this packet.
                break;
            }

            var sum = 0;
            for (var i = 0; i < totalLen - 1; i++)
            {
                sum += _buf[i];
            }
            var expectedChecksum = (byte)(sum & 0xFF);
            if (_buf[totalLen - 1] != expectedChecksum)
            {
                // Corrupt frame — advance 1 byte to resync.
                _buf.RemoveAt(0);
                continue;
            }

            var group = _buf[5];
            var command = _buf[6];
            var payloadLen = totalLen - 10;
            var payload = new byte[payloadLen];
            for (var i = 0; i < payloadLen; i++)
            {
                payload[i] = _buf[9 + i];
            }

            _buf.RemoveRange(0, totalLen);
            packets.Add(new SoundcorePacket(group, command, payload));
        }

        return packets;
    }

    public void Reset() => _buf.Clear();

    private int FindRxHeader()
    {
        var limit = _buf.Count - 5;
        for (var i = 0; i <= limit; i++)
        {
            if (_buf[i] == 0x09 &&
                _buf[i + 1] == 0xFF &&
                _buf[i + 2] == 0x00 &&
                _buf[i + 3] == 0x00 &&
                _buf[i + 4] == 0x01)
            {
                return i;
            }
        }
        return -1;
    }
}
