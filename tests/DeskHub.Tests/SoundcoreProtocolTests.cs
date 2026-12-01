using DeskHub.Core.Devices;
using DeskHub.Core.Soundcore;

namespace DeskHub.Tests;

public class SoundcoreProtocolTests
{
    [Fact]
    public void Encodes_and_decodes_frames_with_additive_checksum_across_chunks()
    {
        var req = SoundcoreSession.BuildRequestState();
        // 08 EE 00 00 00 | 01 01 | 0A 00 | checksum
        Assert.Equal([0x08, 0xEE, 0x00, 0x00, 0x00, 0x01, 0x01, 0x0A, 0x00, 0x02], req);

        // Build an inbound 06 01 sound-mode push with garbage prefix and split across 2 reads.
        var body = new byte[] { 0x00, 0x02, 0x00, 0x00 };
        var frame = new byte[10 + body.Length];
        SoundcoreProtocol.RxHeader.CopyTo(frame, 0);
        frame[5] = 0x06;
        frame[6] = 0x01;
        frame[7] = (byte)frame.Length;
        frame[8] = 0x00;
        body.CopyTo(frame, 9);
        frame[^1] = SoundcoreProtocol.Checksum(frame.AsSpan(0, frame.Length - 1));

        var decoder = new SoundcoreFrameDecoder();
        var chunk1 = new byte[] { 0xFF, 0x12 }.Concat(frame[..7]).ToArray();
        var chunk2 = frame[7..];

        Assert.Empty(decoder.Push(chunk1));
        var decoded = decoder.Push(chunk2);
        Assert.Single(decoded);
        Assert.Equal(0x06, decoded[0].Group);
        Assert.Equal(0x01, decoded[0].Command);
        Assert.Equal(body, decoded[0].Payload);
    }

    [Fact]
    public void Drc_curve_matches_openscq30_reference_vector()
    {
        // Flat stays flat (with tail 0, -120).
        var flat = SoundcoreProtocol.ApplyDrc([0, 0, 0, 0, 0, 0, 0, 0, 0, -120]);
        Assert.Equal([0, 0, 0, 0, 0, 0, 0, 0, 0, -120], flat);

        // OpenSCQ30 set_equalizer_with_drc reference test vector.
        var drc = SoundcoreProtocol.ApplyDrc([-60, 60, 23, 120, 22, -120, -4, 16]);
        var wire = drc.Select(SoundcoreProtocol.ToEqByte).ToArray();
        Assert.Equal([0x6D, 0x86, 0x70, 0x88, 0x7B, 0x66, 0x7E, 0x79], wire);
    }

    [Fact]
    public void Parses_real_q20i_q21i_a3004_state_packet_and_auto_detects_model()
    {
        // Real A3004 (Q20i / Q21i NC) state layout:
        // battery(2) [level=4 (80%), charging=0] + fw(5) "05.08" + serial(16) "3004ABCDEF012345"
        // + eq(12) [preset=0x0000, 10x0x78] + modes(4) [Normal=2, 0, 0, 0]
        var payload = new List<byte>();
        payload.AddRange([0x04, 0x00]);
        payload.AddRange("05.08"u8.ToArray());
        payload.AddRange("3004ABCDEF012345"u8.ToArray());
        payload.AddRange([0x00, 0x00]);
        payload.AddRange(Enumerable.Repeat((byte)0x78, 10));
        payload.AddRange([0x02, 0x00, 0x00, 0x00]);

        // Start from generic fallback (simulates renamed Bluetooth headset!)
        var session = new SoundcoreSession(SoundcoreModels.GenericFallback);
        var res = session.ProcessPacket(new SoundcorePacket(0x01, 0x01, payload.ToArray()));

        Assert.True(res.StateChanged);
        Assert.True(res.ModelAutoDetected);
        Assert.Equal("sc-a3004", session.Model.ModelId);
        Assert.Equal(80, session.State.BatterySingle);
        Assert.False(session.State.IsChargingSingle);
        Assert.Equal("05.08", session.State.FirmwareVersion);
        Assert.Equal("3004ABCDEF012345", session.State.SerialNumber);
        Assert.Equal(SoundcoreAmbientMode.Normal, session.State.AmbientMode);
        Assert.Equal((ushort)0, session.State.EqPresetId);

        // Switching ambient mode to ANC produces valid 06 81 frame and updates local state.
        var ancFrame = session.BuildSetAmbientMode(SoundcoreAmbientMode.NoiseCanceling);
        Assert.NotNull(ancFrame);
        Assert.Equal(0x06, ancFrame![5]);
        Assert.Equal(0x81, ancFrame[6]);
        Assert.Equal(0x00, ancFrame[9]); // ANC = 0
        Assert.Equal(SoundcoreAmbientMode.NoiseCanceling, session.State.AmbientMode);

        // External 06 01 push from earcup button reports ExternalAmbientChanged = Transparency.
        var pushRes = session.ProcessPacket(new SoundcorePacket(0x06, 0x01, [0x01, 0x00, 0x00, 0x00]));
        Assert.Equal(SoundcoreAmbientMode.Transparency, pushRes.ExternalAmbientChanged);
        Assert.Equal(SoundcoreAmbientMode.Transparency, session.State.AmbientMode);

        // Selecting Bass Booster on A3004 uses A3005 preset ID 0x7E7E and 02 83 (with DRC).
        var eqFrame = session.BuildSetEqPreset(0x7E7E);
        Assert.NotNull(eqFrame);
        Assert.Equal(0x02, eqFrame![5]);
        Assert.Equal(0x83, eqFrame[6]);
        Assert.Equal(0x7E, eqFrame[9]);
        Assert.Equal(0x7E, eqFrame[10]);
    }

    [Fact]
    public void Classifies_soundcore_devices_by_vendor_uuid_and_name()
    {
        // Q21i NC with vendor UUID ending in b3004
        var q21 = DeviceCatalog.ClassifyBluetooth("soundcore Q21i NC", [
            new Guid("0cf12d31-fac3-4553-bd80-d6832e7b3004"),
        ]);
        Assert.Equal(DeviceKind.SoundcoreAudio, q21.Kind);
        Assert.Equal("sc-a3004", q21.ModelId);
        Assert.Equal("sc_a3004", q21.BuiltInArtKey);

        // Renamed headset still matches Space Q45 via vendor UUID ending in b3040
        var renamedQ45 = DeviceCatalog.ClassifyBluetooth("Work Headphones", [
            new Guid("0cf12d31-fac3-4553-bd80-d6832e7b3040"),
        ]);
        Assert.Equal(DeviceKind.SoundcoreAudio, renamedQ45.Kind);
        Assert.Equal("sc-a3040", renamedQ45.ModelId);

        // Unlisted Soundcore device falls back to generic Soundcore profile
        var futureModel = DeviceCatalog.ClassifyBluetooth("soundcore Q99 Ultra", [
            SoundcoreProtocol.SppUuid,
        ]);
        Assert.Equal(DeviceKind.SoundcoreAudio, futureModel.Kind);
        Assert.Equal("sc-generic", futureModel.ModelId);
    }

    [Fact]
    public void Builds_exact_q30_plain_eq_frame_matching_openscq30()
    {
        var q30 = SoundcoreModels.FindByModelId("sc-a3028");
        var session = new SoundcoreSession(q30);
        var customFrame = session.BuildSetCustomEq([-60, 60, 23, 40, 22, 60, -4, 16]);
        Assert.NotNull(customFrame);
        Assert.Equal(
            [0x08, 0xEE, 0x00, 0x00, 0x00, 0x02, 0x81, 0x14, 0x00, 0xFE, 0xFE, 0x3C, 0xB4, 0x8F, 0xA0, 0x8E, 0xB4, 0x74, 0x88, 0xE6],
            customFrame);
    }
}
