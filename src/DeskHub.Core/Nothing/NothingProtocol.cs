using System.Buffers.Binary;
using System.Text;

namespace DeskHub.Core.Nothing;

/// <summary>Result of applying one incoming Nothing NT Link frame to device state.</summary>
public sealed record NothingFrameResult(
    NothingState State,
    bool AncChangedByDevice,
    bool NeedsCustomEqRead);

/// <summary>
/// Operation-id counter matching the Nothing X / ear-web convention:
/// increments before each send (starting at 1), and resets to 1 after receiving traffic
/// once it reaches 250.
/// </summary>
public sealed class NothingOpCounter
{
    private readonly object _gate = new();
    private int _value;

    public byte Next()
    {
        lock (_gate)
        {
            _value++;
            return unchecked((byte)_value);
        }
    }

    public void OnReceived()
    {
        lock (_gate)
        {
            if (_value >= 250)
            {
                _value = 1;
            }
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _value = 0;
        }
    }
}

/// <summary>
/// Pure-C# protocol encoder and decoder for the CMF Headphone Pro (B175).
/// Protocol facts verified against community B175 golden frames (ear-web / nothingctl).
/// </summary>
public static class NothingProtocol
{
    // B175 3-band custom EQ fixed filter parameters (mid peak, treble high-shelf, bass low-shelf).
    private const float MidFrequencyHz = 980.0f;
    private const float MidQ = 0.7f;
    private const float TrebleFrequencyHz = 3500.0f;
    private const float TrebleQ = 1.0f;
    private const float BassFrequencyHz = 140.0f;
    private const float BassQ = 0.8f;

    // ---- reads ---------------------------------------------------------------

    public static byte[] BuildReadBattery(byte opId) => NothingFrame.Build(NothingCommandIds.ReadBattery, opId);
    public static byte[] BuildReadEqPreset(byte opId) => NothingFrame.Build(NothingCommandIds.ReadEqPreset, opId);
    public static byte[] BuildReadFirmware(byte opId) => NothingFrame.Build(NothingCommandIds.ReadFirmware, opId);
    public static byte[] BuildReadLowLatency(byte opId) => NothingFrame.Build(NothingCommandIds.ReadLowLatency, opId);
    public static byte[] BuildReadAnc(byte opId) => NothingFrame.Build(NothingCommandIds.ReadAnc, opId);
    public static byte[] BuildReadSpatial(byte opId) => NothingFrame.Build(NothingCommandIds.ReadSpatial, opId);
    public static byte[] BuildReadPersonalSound(byte opId) => NothingFrame.Build(NothingCommandIds.ReadPersonalSound, opId);
    public static byte[] BuildReadCustomEq(byte opId) => NothingFrame.Build(NothingCommandIds.ReadCustomEq, opId);

    public static byte[] BuildWriteUtcTime(byte opId, DateTimeOffset utcNow)
    {
        Span<byte> payload = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(payload, (uint)Math.Max(0, utcNow.ToUnixTimeSeconds()));
        return NothingFrame.Build(NothingCommandIds.WriteUtcTime, opId, payload);
    }

    // ---- writes --------------------------------------------------------------

    public static byte[] BuildSetAnc(byte opId, NothingAncMode mode) =>
        NothingFrame.Build(NothingCommandIds.WriteAnc, opId, [0x01, (byte)mode, 0x00]);

    public static byte[] BuildSetEqPreset(byte opId, NothingEqPreset preset) =>
        NothingFrame.Build(NothingCommandIds.WriteEqPreset, opId, [(byte)preset, 0x00]);

    public static byte[] BuildSetLowLatency(byte opId, bool enabled) =>
        NothingFrame.Build(NothingCommandIds.WriteLowLatency, opId, [enabled ? (byte)0x01 : (byte)0x02, 0x00]);

    public static byte[] BuildSetSpatial(byte opId, NothingSpatialMode mode) =>
        NothingFrame.Build(NothingCommandIds.WriteSpatial, opId, [(byte)mode, 0x00]);

    public static byte[] BuildSetPersonalSound(byte opId, bool enabled) =>
        NothingFrame.Build(NothingCommandIds.WritePersonalSound, opId, [enabled ? (byte)0x01 : (byte)0x00]);

    /// <summary>
    /// Builds the 53-byte B175 custom 3-band EQ payload (mid peak, treble high-shelf, bass low-shelf).
    /// </summary>
    public static byte[] BuildSetCustomEq(byte opId, NothingCustomEq eq)
    {
        var clamped = eq.Clamped();
        var payload = new byte[53];
        payload[0] = 0x03; // 3 bands

        // Total gain = minus the largest band gain (or -0.0f when all <= 0, matching IEEE-754 00 00 00 80).
        float maxGain = Math.Max(0, Math.Max(clamped.Bass, Math.Max(clamped.Mid, clamped.Treble)));
        float totalGain = -maxGain;
        BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(1, 4), totalGain);

        WriteBand(payload.AsSpan(5, 13), type: 0x01, gain: clamped.Mid, frequency: MidFrequencyHz, q: MidQ);
        WriteBand(payload.AsSpan(18, 13), type: 0x02, gain: clamped.Treble, frequency: TrebleFrequencyHz, q: TrebleQ);
        WriteBand(payload.AsSpan(31, 13), type: 0x00, gain: clamped.Bass, frequency: BassFrequencyHz, q: BassQ);
        // Trailing 9 bytes remain zero.

        return NothingFrame.Build(NothingCommandIds.WriteCustomEq, opId, payload);
    }

    private static void WriteBand(Span<byte> dest, byte type, float gain, float frequency, float q)
    {
        dest[0] = type;
        BinaryPrimitives.WriteSingleLittleEndian(dest.Slice(1, 4), gain);
        BinaryPrimitives.WriteSingleLittleEndian(dest.Slice(5, 4), frequency);
        BinaryPrimitives.WriteSingleLittleEndian(dest.Slice(9, 4), q);
    }

    // ---- incoming state updates ----------------------------------------------

    public static NothingFrameResult ApplyFrame(NothingState current, NothingIncomingFrame frame)
    {
        var p = frame.Payload;
        switch (frame.CommandId)
        {
            case NothingCommandIds.ReplyBattery:
            case NothingCommandIds.PushBattery:
                if (p.Length >= 3)
                {
                    var count = p[0];
                    int? percent = null;
                    var charging = current.IsCharging;
                    for (var i = 0; i < count && 1 + (i * 2) + 1 < p.Length; i++)
                    {
                        var deviceId = p[1 + (i * 2)];
                        var rawLevel = p[2 + (i * 2)];
                        var pct = rawLevel & 0x7F;
                        var isChg = (rawLevel & 0x80) != 0;
                        // B175 reports single headphone battery as device id 6.
                        if (deviceId == 0x06 || percent is null)
                        {
                            percent = Math.Clamp(pct, 0, 100);
                            charging = isChg;
                            if (deviceId == 0x06)
                            {
                                break;
                            }
                        }
                    }
                    if (percent is not null)
                    {
                        return new(current with { BatteryPercent = percent, IsCharging = charging }, false, false);
                    }
                }
                break;

            case NothingCommandIds.ReplyAnc:
            case NothingCommandIds.PushAnc:
            case NothingCommandIds.PushAncAlt:
                if (p.Length >= 2 && Enum.IsDefined(typeof(NothingAncMode), p[1]))
                {
                    var mode = (NothingAncMode)p[1];
                    var pushed = (frame.CommandId == NothingCommandIds.PushAnc || frame.CommandId == NothingCommandIds.PushAncAlt)
                                 && current.AncMode != mode;
                    return new(current with { AncMode = mode }, pushed, false);
                }
                break;

            case NothingCommandIds.ReplyEqPreset:
                if (p.Length >= 1 && Enum.IsDefined(typeof(NothingEqPreset), p[0]))
                {
                    var preset = (NothingEqPreset)p[0];
                    return new(current with { EqPreset = preset }, false, preset == NothingEqPreset.Custom);
                }
                break;

            case NothingCommandIds.ReplyCustomEq:
                // Payload offsets correspond to frame bytes 14..17 (mid), 27..30 (treble), 40..43 (bass) -> payload 6, 19, 32.
                if (p.Length >= 36)
                {
                    var mid = DecodeGainFloat(p.AsSpan(6, 4));
                    var treble = DecodeGainFloat(p.AsSpan(19, 4));
                    var bass = DecodeGainFloat(p.AsSpan(32, 4));
                    var eq = new NothingCustomEq(bass, mid, treble).Clamped();
                    return new(current with { CustomEq = eq }, false, false);
                }
                break;

            case NothingCommandIds.ReplyLowLatency:
                if (p.Length >= 1)
                {
                    return new(current with { LowLatency = p[0] == 0x01 }, false, false);
                }
                break;

            case NothingCommandIds.ReplySpatial:
                if (p.Length >= 1 && Enum.IsDefined(typeof(NothingSpatialMode), p[0]))
                {
                    return new(current with { SpatialMode = (NothingSpatialMode)p[0] }, false, false);
                }
                break;

            case NothingCommandIds.ReplyPersonalSound:
            case NothingCommandIds.PushPersonalSound:
                if (p.Length >= 1)
                {
                    return new(current with { PersonalSound = p[0] == 0x01 }, false, false);
                }
                break;

            case NothingCommandIds.ReplyFirmware:
                if (p.Length > 0)
                {
                    var fw = Encoding.ASCII.GetString(p).Trim('\0', ' ', '\r', '\n');
                    if (fw.Length > 0)
                    {
                        return new(current with { FirmwareVersion = fw }, false, false);
                    }
                }
                break;
        }

        return new(current, false, false);
    }

    /// <summary>Cycles ANC cleanly between Off -> Transparency -> preferred ANC level (default Adaptive) -> Off.</summary>
    public static NothingAncMode NextCycleMode(NothingAncMode? current, NothingAncMode preferredAnc = NothingAncMode.Adaptive)
    {
        var anc = IsNoiseCancelling(preferredAnc) ? preferredAnc : NothingAncMode.Adaptive;
        return current switch
        {
            NothingAncMode.Off or null => NothingAncMode.Transparency,
            NothingAncMode.Transparency => anc,
            _ => NothingAncMode.Off,
        };
    }

    public static bool IsNoiseCancelling(NothingAncMode mode) =>
        mode is NothingAncMode.High or NothingAncMode.Mid or NothingAncMode.Low or NothingAncMode.Adaptive;

    /// <summary>Parses a 7-byte Google Fast Pair passive model-id frame (bytes 4..6 -> uppercase hex).</summary>
    public static string? TryParseFastPairModelId(ReadOnlySpan<byte> chunk)
    {
        if (chunk.Length != 7)
        {
            return null;
        }
        return Convert.ToHexString(chunk.Slice(4, 3));
    }

    private static int DecodeGainFloat(ReadOnlySpan<byte> bytes)
    {
        var value = BinaryPrimitives.ReadSingleLittleEndian(bytes);
        if (!float.IsFinite(value))
        {
            return 0;
        }
        return (int)Math.Round(value, MidpointRounding.AwayFromZero);
    }
}
