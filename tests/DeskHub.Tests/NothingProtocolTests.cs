using System.Text;
using DeskHub.Core.Nothing;

namespace DeskHub.Tests;

public class NothingProtocolTests
{
    private static string Hex(byte[] data) => Convert.ToHexString(data).ToLowerInvariant();

    [Fact]
    public void Crc16_modbus_matches_standard_check_value()
    {
        var crc = NothingFrame.ComputeCrc16Modbus("123456789"u8);
        Assert.Equal((ushort)0x4B37, crc);
    }

    [Fact]
    public void Connect_sequence_frames_match_b175_golden_bytes()
    {
        Assert.Equal("55600107c0000001acdf", Hex(NothingProtocol.BuildReadBattery(1)));
        Assert.Equal("55600150c00000029912", Hex(NothingProtocol.BuildReadEqPreset(2)));
        Assert.Equal("55600142c0000003e0d1", Hex(NothingProtocol.BuildReadFirmware(3)));
        Assert.Equal("5560010af00400046abc51002342", Hex(NothingProtocol.BuildWriteUtcTime(4, DateTimeOffset.FromUnixTimeSeconds(1790726400))));
        Assert.Equal("55600141c000000524d3", Hex(NothingProtocol.BuildReadLowLatency(5)));
        Assert.Equal("5560011ec0000007311f", Hex(NothingProtocol.BuildReadAnc(7)));
        Assert.Equal("5560014fc000000c8d14", Hex(NothingProtocol.BuildReadSpatial(0x0C)));
        Assert.Equal("5560015ac000000d4117", Hex(NothingProtocol.BuildReadPersonalSound(0x0D)));
        Assert.Equal("55600144c0000001e910", Hex(NothingProtocol.BuildReadCustomEq(1)));
    }

    [Fact]
    public void Anc_set_frames_match_b175_golden_bytes()
    {
        Assert.Equal("5560010ff0030001010500fb17", Hex(NothingProtocol.BuildSetAnc(1, NothingAncMode.Off)));
        Assert.Equal("5560010ff0030001010700fa77", Hex(NothingProtocol.BuildSetAnc(1, NothingAncMode.Transparency)));
        Assert.Equal("5560010ff0030001010100f9d7", Hex(NothingProtocol.BuildSetAnc(1, NothingAncMode.High)));
        Assert.Equal("5560010ff0030001010200f927", Hex(NothingProtocol.BuildSetAnc(1, NothingAncMode.Mid)));
        Assert.Equal("5560010ff0030001010300f8b7", Hex(NothingProtocol.BuildSetAnc(1, NothingAncMode.Low)));
        Assert.Equal("5560010ff0030001010400fa87", Hex(NothingProtocol.BuildSetAnc(1, NothingAncMode.Adaptive)));
    }

    [Fact]
    public void Eq_preset_and_custom_eq_frames_match_b175_golden_bytes()
    {
        Assert.Equal("5560011df00200010100faf9", Hex(NothingProtocol.BuildSetEqPreset(1, NothingEqPreset.Rock)));
        Assert.Equal("5560011df00200010200fa09", Hex(NothingProtocol.BuildSetEqPreset(1, NothingEqPreset.Electronic)));
        Assert.Equal("5560011df00200010300fb99", Hex(NothingProtocol.BuildSetEqPreset(1, NothingEqPreset.Pop)));
        Assert.Equal("5560011df00200010400f9a9", Hex(NothingProtocol.BuildSetEqPreset(1, NothingEqPreset.Vocals)));
        Assert.Equal("5560011df00200010500f839", Hex(NothingProtocol.BuildSetEqPreset(1, NothingEqPreset.Classical)));
        Assert.Equal("5560011df00200010600f8c9", Hex(NothingProtocol.BuildSetEqPreset(1, NothingEqPreset.Custom)));

        Assert.Equal(
            "55600141f035000103000040c00100000000000075443333333f02000040c000c05a450000803f000000404000000c43cdcc4c3f0000000000000000003252",
            Hex(NothingProtocol.BuildSetCustomEq(1, new NothingCustomEq(Bass: 3, Mid: 0, Treble: -3))));

        Assert.Equal(
            "55600141f035000103000000800100000000000075443333333f020000000000c05a450000803f000000000000000c43cdcc4c3f0000000000000000000615",
            Hex(NothingProtocol.BuildSetCustomEq(1, NothingCustomEq.Flat)));
    }

    [Fact]
    public void Latency_spatial_and_personal_sound_frames_match_b175_golden_bytes()
    {
        Assert.Equal("55600140f00200010100763c", Hex(NothingProtocol.BuildSetLowLatency(1, true)));
        Assert.Equal("55600140f0020001020076cc", Hex(NothingProtocol.BuildSetLowLatency(1, false)));

        Assert.Equal("55600152f0020001000045ad", Hex(NothingProtocol.BuildSetSpatial(1, NothingSpatialMode.Off)));
        Assert.Equal("55600152f0020001020044cd", Hex(NothingProtocol.BuildSetSpatial(1, NothingSpatialMode.Concert)));
        Assert.Equal("55600152f00200010300455d", Hex(NothingProtocol.BuildSetSpatial(1, NothingSpatialMode.Cinema)));

        Assert.Equal("5560015cf001000101526e", Hex(NothingProtocol.BuildSetPersonalSound(1, true)));
        Assert.Equal("5560015cf00100010093ae", Hex(NothingProtocol.BuildSetPersonalSound(1, false)));
    }

    [Fact]
    public void Decoder_reassembles_fragmented_and_concatenated_frames()
    {
        var f1 = NothingFrame.Build(NothingCommandIds.ReplyBattery, 1, [0x01, 0x06, 0xD2]); // 82% + charging bit (0x80 | 82)
        var f2 = NothingFrame.Build(NothingCommandIds.PushAnc, 2, [0x01, (byte)NothingAncMode.Adaptive]);
        var combined = f1.Concat(f2).ToArray();

        var decoder = new NothingFrameDecoder();
        var part1 = decoder.Feed(combined.AsSpan(0, 5));
        Assert.Empty(part1);

        var part2 = decoder.Feed(combined.AsSpan(5));
        Assert.Equal(2, part2.Count);

        var state = new NothingState();
        var r1 = NothingProtocol.ApplyFrame(state, part2[0]);
        Assert.Equal(82, r1.State.BatteryPercent);
        Assert.True(r1.State.IsCharging);
        Assert.False(r1.AncChangedByDevice);

        var r2 = NothingProtocol.ApplyFrame(r1.State, part2[1]);
        Assert.Equal(NothingAncMode.Adaptive, r2.State.AncMode);
        Assert.True(r2.AncChangedByDevice);
    }

    [Fact]
    public void Decoder_emits_crc_less_frames_and_handles_6003_anc_push()
    {
        // Build a 0x6003 push frame and strip its trailing 2-byte CRC (as some firmware pushes do).
        var full = NothingFrame.Build(NothingCommandIds.PushAncAlt, 4, [0x01, (byte)NothingAncMode.Transparency]);
        var withoutCrc = full[..^2];

        var decoder = new NothingFrameDecoder();
        var frames = decoder.Feed(withoutCrc);
        var frame = Assert.Single(frames);
        Assert.Equal(NothingCommandIds.PushAncAlt, frame.CommandId);

        var result = NothingProtocol.ApplyFrame(new NothingState { AncMode = NothingAncMode.Off }, frame);
        Assert.Equal(NothingAncMode.Transparency, result.State.AncMode);
        Assert.True(result.AncChangedByDevice);
    }

    [Fact]
    public void Custom_eq_and_firmware_decode_cleanly()
    {
        var setFrame = NothingProtocol.BuildSetCustomEq(1, new NothingCustomEq(Bass: 4, Mid: -2, Treble: 5));
        // Extract the 53-byte payload and feed as a 0x4044 reply
        var eqPayload = setFrame.AsSpan(8, 53).ToArray();
        var state = new NothingState();
        var eqResult = NothingProtocol.ApplyFrame(state, new NothingIncomingFrame(NothingCommandIds.ReplyCustomEq, 1, eqPayload));
        Assert.Equal(new NothingCustomEq(Bass: 4, Mid: -2, Treble: 5), eqResult.State.CustomEq);

        var fwBytes = Encoding.ASCII.GetBytes("1.0.2.5");
        var fwResult = NothingProtocol.ApplyFrame(eqResult.State, new NothingIncomingFrame(NothingCommandIds.ReplyFirmware, 2, fwBytes));
        Assert.Equal("1.0.2.5", fwResult.State.FirmwareVersion);
    }

    [Fact]
    public void Op_counter_resets_after_250_on_receive()
    {
        var counter = new NothingOpCounter();
        for (var i = 1; i <= 250; i++)
        {
            Assert.Equal((byte)i, counter.Next());
        }
        counter.OnReceived();
        Assert.Equal((byte)2, counter.Next());
    }
}
