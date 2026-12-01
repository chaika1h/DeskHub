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
    public void Parses_synthetic_q20i_a3004_state_packet_and_auto_detects_model()
    {
        // Synthetic A3004 (Q20i / Q21i NC) state fixture matching the OpenSCQ30 layout:
        // battery(2) [level=4 (80%), charging=0] + fw(5) "05.08" + synthetic serial(16) "3004ABCDEF012345"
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

    [Fact]
    public void Parses_real_liberty_5_pro_d1203_tlv_capture_and_auto_upgrades_from_a3957()
    {
        // Real Soundcore Liberty 5 Pro (D1203, FW 06.52) 01 01 TLV state payload from OpenSCQ30 #413
        // (serial and Tag 41 bytes anonymized to fake placeholder values).
        byte[] realD1203Body =
        [
            1, 1, 1, 2, 1, 1, 3, 2, 0, 97, 4, 2, 0, 95,
            5, 5, 48, 54, 46, 53, 50, 6, 5, 48, 54, 46, 53, 50,
            7, 17, 49, 50, 48, 51, 48, 48, 48, 48, 48, 48, 48, 48, 48, 52, 49, 51, 0,
            8, 2, 0, 97, 9, 5, 48, 49, 46, 53, 52, 10, 1, 49,
            11, 2, 254, 254,
            12, 32,
                0, 0, 64, 64,       // +3.0 dB
                0, 0, 0, 0,         //  0.0 dB
                102, 102, 230, 191, // -1.8 dB
                0, 0, 0, 0,         //  0.0 dB
                0, 0, 0, 0,         //  0.0 dB
                0, 0, 0, 0,         //  0.0 dB
                102, 102, 38, 192,  // -2.6 dB
                0, 0, 128, 63,      // +1.0 dB
            13, 2, 15, 15, 15, 2, 3, 6, 17, 2, 15, 15, 19, 2, 4, 4, 21, 2, 0, 0, 23, 2, 1, 1,
            14, 2, 15, 15, 16, 2, 6, 6, 18, 2, 15, 15, 20, 2, 4, 4, 22, 2, 0, 0, 24, 2, 1, 1,
            25, 2, 1, 2, 42, 1, 1, 26, 1, 255, 27, 4, 8, 9, 0, 32, 28, 1, 1,
            35, 92,
                0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            36, 3, 1, 0, 0,
            37, 2, 5, 1,
            38, 2, 0, 0,
            39, 3, 0, 90, 0,
            41, 6, 0x02, 0x00, 0x00, 0x00, 0x04, 0x13,
            44, 3, 0, 1, 1,
            46, 1, 99, 48, 1, 2, 49, 1, 0, 50, 2, 0, 3,
            51, 6, 0, 1, 242, 254, 212, 106,
            52, 1, 0,
            53, 1, 255, 54, 2, 0, 1, 68, 1, 0, 58, 1, 2, 92, 2, 0, 0,
        ];

        // Start from sc-a3957 (simulates an existing v0.6.0 config that mis-matched Liberty 5 Pro as Liberty 5).
        var session = new SoundcoreSession(SoundcoreModels.FindByModelId("sc-a3957"));
        var res = session.ProcessPacket(new SoundcorePacket(0x01, 0x01, realD1203Body));

        Assert.True(res.StateChanged);
        Assert.True(res.ModelAutoDetected);
        Assert.Equal("sc-d1203", session.Model.ModelId);

        var st = session.State;
        Assert.Equal(97, st.BatteryLeft);
        Assert.Equal(95, st.BatteryRight);
        Assert.Equal(97, st.BatteryCase);
        Assert.False(st.IsChargingLeft);
        Assert.False(st.IsChargingRight);
        Assert.False(st.IsChargingCase);
        Assert.Equal("06.52", st.FirmwareVersion);
        Assert.Equal("1203000000000413", st.SerialNumber);

        Assert.Equal(SoundcoreAmbientMode.Transparency, st.AmbientMode);
        Assert.Equal(SoundcoreAncModeKind.Manual, st.AncModeKind);
        Assert.Equal(SoundcoreTransparencyMode.FullyTransparent, st.TransparencyMode);
        Assert.Equal(5, st.AncLevel);

        Assert.Equal(SoundcoreProtocol.CustomEqPresetId, st.EqPresetId);
        Assert.Equal([30, 0, -18, 0, 0, 0, -26, 10], st.EqBands);

        Assert.True(st.DualConnection);
        Assert.True(st.WearingDetection);
        Assert.True(st.SoundField);
        Assert.False(st.Ldac);
        Assert.False(st.EasyChat);
        Assert.Null(st.VoicePickup); // Tag 27 is 4 bytes -> bit 57 (byte 7) not present

        Assert.True(st.TouchTone);
        Assert.True(st.LowBatteryPrompt);
        Assert.True(st.InEarTone);
        Assert.True(st.AutoPowerOffEnabled);
        Assert.Equal(2, st.AutoPowerOffDurationIndex);
        Assert.False(st.VolumeLimitEnabled);
        Assert.Equal(90, st.VolumeLimitDb);

        // Verify indexed switch frames (41 88 / 41 87)
        static byte[] CmdAndBody(byte[] frame) => [frame[5], frame[6], .. frame[9..^1]];
        Assert.Equal([0x41, 0x88, 0x03, 0x00], CmdAndBody(session.BuildSetDualConnection(false)!));
        Assert.Equal([0x41, 0x88, 0x08, 0x00], CmdAndBody(session.BuildSetWearingDetection(false)!));
        Assert.Equal([0x41, 0x88, 0x0E, 0x01], CmdAndBody(session.BuildSetEasyChat(true)!));
        Assert.Equal([0x41, 0x88, 0x1D, 0x00], CmdAndBody(session.BuildSetSoundField(false)!));
        Assert.Equal([0x41, 0x88, 0x02, 0x01], CmdAndBody(session.BuildSetLdac(true)!));
        Assert.Equal([0x41, 0x87, 0x00, 0x00], CmdAndBody(session.BuildSetTouchTone(false)!));
        Assert.Equal([0x41, 0x87, 0x01, 0x00], CmdAndBody(session.BuildSetLowBatteryPrompt(false)!));
        Assert.Equal([0x41, 0x87, 0x03, 0x00], CmdAndBody(session.BuildSetInEarTone(false)!));
        Assert.Equal([0x01, 0x86, 0x01, 0x03], CmdAndBody(session.BuildSetAutoPowerOff(true, 3)!));
        Assert.Equal([0x20, 0x82, 0x01, 0x55], CmdAndBody(session.BuildSetVolumeLimit(true, 85)!));
        Assert.Equal([0x10, 0x89, 0x01, 0x01, 0x00], CmdAndBody(session.BuildSetFindDevice(true)!));

        // Verify 7-byte D1203 sound mode writes (06 81)
        Assert.Equal([0x06, 0x81, 0x00, 0x00, 0x00, 0x03, 0x01, 0x00, 0x00], CmdAndBody(session.BuildSetAncLevel(3)!));
        Assert.Equal([0x06, 0x81, 0x01, 0x00, 0x01, 0x03, 0x01, 0x00, 0x00], CmdAndBody(session.BuildSetTransparencyMode(SoundcoreTransparencyMode.VocalMode)!));

        // Verify 03 8A Parametric EQ write carries Tag 51 HearID state/time and 3 filters for Balanced (preset 0 on FW 06.52)
        var eqPresetFrame = session.BuildSetEqPreset(0)!;
        var eqPresetPayload = CmdAndBody(eqPresetFrame);
        Assert.Equal(0x03, eqPresetPayload[0]);
        Assert.Equal(0x8A, eqPresetPayload[1]);
        Assert.Equal([0x00, 0x00, 0x00, 0x01, 242, 254, 212, 106, 3], eqPresetPayload[2..11]);
        Assert.Equal(2 + 9 + 3 * 13, eqPresetPayload.Length);

        // Verify 03 8A Custom EQ write sends 0xFEFE with 8 peaking filters
        var customEqPayload = CmdAndBody(session.BuildSetCustomEq([20, 0, -10, 0, 0, 0, 0, 15])!);
        Assert.Equal([0x03, 0x8A, 0xFE, 0xFE, 0x00, 0x01, 242, 254, 212, 106, 8], customEqPayload[..11]);
        Assert.Equal(2 + 9 + 8 * 13, customEqPayload.Length);
    }

    [Fact]
    public void Classifies_liberty_5_pro_and_pro_max_separately_from_liberty_5()
    {
        var l5 = DeviceCatalog.ClassifyBluetooth("soundcore Liberty 5", [SoundcoreProtocol.SppUuid]);
        var l5Pro = DeviceCatalog.ClassifyBluetooth("soundcore Liberty 5 Pro", [SoundcoreProtocol.SppUuid]);
        var l5ProMax = DeviceCatalog.ClassifyBluetooth("soundcore Liberty 5 Pro Max", [SoundcoreProtocol.SppUuid]);

        Assert.Equal("sc-a3957", l5.ModelId);
        Assert.Equal("sc-d1203", l5Pro.ModelId);
        Assert.Equal("sc_d1203", l5Pro.BuiltInArtKey);
        Assert.Equal("sc-d1204", l5ProMax.ModelId);
        Assert.Equal("sc_d1204", l5ProMax.BuiltInArtKey);
    }

    [Fact]
    public void Parses_real_liberty_5_pro_d1203_fw0533_capture_from_openscq30_342()
    {
        // Real Soundcore Liberty 5 Pro (D1203, FW 05.33) 01 01 TLV state payload from OpenSCQ30 #342
        // (serial and Tag 41 bytes anonymized to fake placeholder values).
        byte[] realD1203Fw0533Body =
        [
            1, 1, 0, 2, 1, 1, 3, 2, 0, 60, 4, 2, 0, 58,
            5, 5, 48, 53, 46, 51, 51, 6, 5, 48, 53, 46, 51, 51,
            7, 17, 49, 50, 48, 51, 48, 48, 48, 48, 48, 48, 48, 48, 48, 51, 52, 50, 0,
            8, 2, 0, 99, 9, 5, 48, 49, 46, 52, 54, 10, 1, 51,
            11, 2, 1, 0,
            12, 32,
                0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            13, 2, 15, 15, 15, 2, 3, 6, 17, 2, 15, 15, 19, 2, 4, 4, 21, 2, 0, 0, 23, 2, 1, 1,
            14, 2, 15, 15, 16, 2, 6, 6, 18, 2, 15, 15, 20, 2, 4, 4, 22, 2, 0, 0, 24, 2, 1, 1,
            25, 2, 1, 2, 42, 1, 1, 26, 1, 255, 27, 3, 8, 1, 0, 28, 1, 1,
            35, 92,
                0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
            36, 3, 0, 0, 0,
            37, 2, 5, 1,
            38, 2, 0, 0,
            39, 3, 0, 90, 0,
            41, 6, 0x02, 0x00, 0x00, 0x00, 0x03, 0x42,
            44, 3, 0, 0, 0,
            46, 1, 99, 48, 1, 2, 49, 1, 0, 50, 2, 0, 0,
            51, 6, 0, 0, 0, 0, 0, 0,
            52, 1, 0, 53, 1, 255, 54, 2, 1, 0, 68, 1, 0,
        ];

        var session = new SoundcoreSession(SoundcoreModels.GenericFallback);
        var res = session.ProcessPacket(new SoundcorePacket(0x01, 0x01, realD1203Fw0533Body));

        Assert.True(res.StateChanged);
        Assert.True(res.ModelAutoDetected);
        Assert.Equal("sc-d1203", session.Model.ModelId);

        var st = session.State;
        Assert.Equal(60, st.BatteryLeft);
        Assert.Equal(58, st.BatteryRight);
        Assert.Equal(99, st.BatteryCase);
        Assert.Equal("05.33", st.FirmwareVersion);
        Assert.Equal("1203000000000342", st.SerialNumber);
        Assert.Equal((ushort)1, st.EqPresetId);
        Assert.Equal(SoundcoreAmbientMode.NoiseCanceling, st.AmbientMode);
        Assert.Equal(SoundcoreAncModeKind.Manual, st.AncModeKind);
        Assert.Equal(5, st.AncLevel);
        Assert.True(st.DualConnection);
        Assert.True(st.WearingDetection);
        Assert.False(st.Ldac);
        Assert.False(st.EasyChat);
        Assert.Null(st.SoundField); // FW 05.33 Tag 27 is 3 bytes -> bit 29 (byte 3) absent
    }

    [Fact]
    public void DeviceCatalog_marks_only_hardware_verified_models_as_verified()
    {
        var verifiedRazer = DeviceCatalog.RazerMice.Where(m => m.IsVerified).Select(m => m.ModelId).ToArray();
        var verifiedLogitech = DeskHub.Core.Logitech.LogitechModels.Models.Where(m => m.IsVerified).Select(m => m.ModelId).ToArray();
        var verifiedNothing = DeviceCatalog.NothingAudioModels.Where(m => m.IsVerified).Select(m => m.ModelId).ToArray();
        var verifiedBuds = DeviceCatalog.SamsungBudsModels.Where(m => m.IsVerified).Select(m => m.ModelId).ToArray();
        var verifiedSoundcore = SoundcoreModels.All.Where(m => m.IsVerified).Select(m => m.ModelId).ToArray();

        Assert.Equal(["viper-v3-hyperspeed"], verifiedRazer);
        Assert.Empty(verifiedLogitech);
        Assert.Equal(["cmf-headphone-pro"], verifiedNothing);
        Assert.Equal(["buds2"], verifiedBuds);
        Assert.Equal(["sc-d1203"], verifiedSoundcore);
    }
}
