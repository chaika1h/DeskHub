using DeskHub.Core.Samsung;

namespace DeskHub.Tests;

public class BudsProtocolTests
{
    [Fact]
    public void Encode_and_decode_roundtrip_with_leading_noise()
    {
        var frame1 = BudsProtocol.BuildSetNoiseMode(BudsNoiseMode.Anc);
        var frame2 = BudsProtocol.BuildSetEqualizer(BudsEqPreset.Dynamic);
        Assert.Equal(BudsFrame.Som, frame1[0]);
        Assert.Equal(BudsFrame.Eom, frame1[^1]);

        var stream = new byte[] { 0x11, 0xFD, 0x00, 0x99 } // stray garbage + false SOM
            .Concat(frame1)
            .Concat(frame2)
            .ToArray();

        var decoder = new BudsFrameDecoder();
        var messages = decoder.Feed(stream);
        Assert.Equal(2, messages.Count);
        Assert.Equal(BudsMsgIds.NoiseControls, messages[0].MsgId);
        Assert.Equal([(byte)BudsNoiseMode.Anc], messages[0].Payload);
        Assert.Equal(BudsMsgIds.Equalizer, messages[1].MsgId);
        Assert.Equal([(byte)BudsEqPreset.Dynamic], messages[1].Payload);
    }

    [Fact]
    public void Extended_status_decodes_buds2_revision10_fields()
    {
        var payload = new byte[37];
        payload[0] = 10;    // revision
        payload[2] = 92;    // left battery
        payload[3] = 88;    // right battery
        payload[6] = 0x11;  // left wearing (1), right wearing (1)
        payload[7] = 51;    // case battery
        payload[8] = 1;     // gaming mode (adjust sound sync) on
        payload[9] = (byte)BudsEqPreset.Dynamic;
        payload[10] = 0x3F; // bit 7 clear -> locked! all 6 gesture flags set
        payload[12] = (byte)BudsNoiseMode.Anc;
        payload[19] = 0;    // seamless connection enabled (0 = on)
        payload[23] = 2;    // ambient sound volume High
        payload[36] = 0x01; // case charging only

        var result = BudsProtocol.ApplyMessage(new BudsState(), new BudsMessage(BudsMsgIds.ExtendedStatusUpdated, payload));
        var s = result.State;

        Assert.Equal(10, s.Revision);
        Assert.Equal(92, s.BatteryLeft);
        Assert.Equal(88, s.BatteryRight);
        Assert.Equal(51, s.BatteryCase);
        Assert.Equal(BudsPlacement.Wearing, s.PlacementLeft);
        Assert.Equal(BudsPlacement.Wearing, s.PlacementRight);
        Assert.True(s.GamingMode);
        Assert.Equal(BudsEqPreset.Dynamic, s.EqPreset);
        Assert.True(s.Touch.Locked);
        Assert.True(s.Touch.SingleTap);
        Assert.True(s.Touch.TouchHoldCall);
        Assert.Equal(BudsNoiseMode.Anc, s.NoiseMode);
        Assert.True(s.SeamlessConnection);
        Assert.Equal(2, s.AmbientVolume);
        Assert.False(s.IsLeftCharging);
        Assert.False(s.IsRightCharging);
        Assert.True(s.IsCaseCharging);
        Assert.Equal(88, s.LowestBudBattery);
    }

    [Fact]
    public void Noise_controls_push_flags_hardware_change()
    {
        var initial = new BudsState { NoiseMode = BudsNoiseMode.Off };
        var r1 = BudsProtocol.ApplyMessage(initial, new BudsMessage(BudsMsgIds.NoiseControlsUpdate, [(byte)BudsNoiseMode.Ambient]));
        Assert.Equal(BudsNoiseMode.Ambient, r1.State.NoiseMode);
        Assert.True(r1.NoiseChangedByDevice);

        // Repeated identical mode should not re-trigger OSD.
        var r2 = BudsProtocol.ApplyMessage(r1.State, new BudsMessage(BudsMsgIds.NoiseControlsUpdate, [(byte)BudsNoiseMode.Ambient]));
        Assert.False(r2.NoiseChangedByDevice);
    }

    [Fact]
    public void Seamless_connection_uses_inverted_wire_polarity()
    {
        var decoder = new BudsFrameDecoder();
        var onMsg = decoder.Feed(BudsProtocol.BuildSetSeamlessConnection(true)).Single();
        Assert.Equal(BudsMsgIds.SetSeamlessConnection, onMsg.MsgId);
        Assert.Equal([(byte)0], onMsg.Payload);

        var offMsg = decoder.Feed(BudsProtocol.BuildSetSeamlessConnection(false)).Single();
        Assert.Equal([(byte)1], offMsg.Payload);
    }

    [Fact]
    public void Lock_touchpad_preserves_existing_gesture_flags()
    {
        var current = new BudsTouchConfig(Locked: false, SingleTap: true, DoubleTap: false, TripleTap: true, TouchHold: true, DoubleTapCall: true, TouchHoldCall: false);
        var decoder = new BudsFrameDecoder();
        var msg = decoder.Feed(BudsProtocol.BuildSetTouchpadLock(true, current)).Single();

        Assert.Equal(BudsMsgIds.LockTouchpad, msg.MsgId);
        Assert.Equal([0, 1, 0, 1, 1, 1, 0], msg.Payload);
    }

    [Fact]
    public void Device_id_uuid_extraction_identifies_buds2()
    {
        var buds2Guid = new Guid("d908aab5-7a90-4cbe-8641-86a553db0139"); // 0x0139 = 313 (Buds 2)
        var id = BudsProtocol.TryExtractDeviceId(buds2Guid);
        Assert.Equal(313, id);
        Assert.Contains(id!.Value, BudsConstants.Buds2DeviceIds);
    }

    [Fact]
    public void Decoder_handles_real_buds2_capture_and_nonzero_upper_header_bits()
    {
        // Real Samsung Buds2 rev10 ExtendedStatusUpdated capture (header 0x1028).
        var realBuds2 = Convert.FromHexString(
            "fd2810610a0364640101113300033f2201003c013c0102000366000100100000000011020101000000bea3dd");

        // Synthetic frame with Samsung upper header bits set (0x0C00, seen in real firmware like 0x0C29).
        var frameWithUpperBits = BudsProtocol.BuildSetEqualizer(BudsEqPreset.BassBoost);
        frameWithUpperBits[2] |= 0x0C; // header = 0x0C04, CRC covers body only so frame remains valid.

        var decoder = new BudsFrameDecoder();
        // Feed in small fragmented chunks to verify incremental framing.
        var msgs = new List<BudsMessage>();
        var combined = realBuds2.Concat(frameWithUpperBits).ToArray();
        for (var i = 0; i < combined.Length; i += 7)
        {
            var count = Math.Min(7, combined.Length - i);
            msgs.AddRange(decoder.Feed(combined.AsSpan(i, count)));
        }

        Assert.Equal(2, msgs.Count);
        Assert.Equal(BudsMsgIds.ExtendedStatusUpdated, msgs[0].MsgId);
        var state = BudsProtocol.ApplyMessage(new BudsState(), msgs[0]).State;
        Assert.Equal(100, state.BatteryLeft);
        Assert.Equal(100, state.BatteryRight);
        Assert.Equal(51, state.BatteryCase);
        Assert.Equal(BudsEqPreset.Dynamic, state.EqPreset);
        Assert.Equal(BudsNoiseMode.Anc, state.NoiseMode);
        Assert.True(state.SeamlessConnection);
        Assert.Equal(BudsTouchHoldAction.NoiseControl, state.TouchHoldLeft);
        Assert.Equal(BudsTouchHoldAction.NoiseControl, state.TouchHoldRight);
        Assert.Equal(16, state.AudioBalance);
        Assert.False(state.ExtraHighAmbient);
        Assert.False(state.NoiseControlsWithOneEarbud);
        Assert.True(state.OutsideDoubleTap);

        Assert.Equal(BudsMsgIds.Equalizer, msgs[1].MsgId);
        Assert.Equal([(byte)BudsEqPreset.BassBoost], msgs[1].Payload);
    }

    [Fact]
    public void Ack_messages_sync_actual_device_state_and_reconcile_rejections()
    {
        var state = new BudsState
        {
            NoiseMode = BudsNoiseMode.Anc,
            EqPreset = BudsEqPreset.Normal,
            AmbientVolume = 1,
            GamingMode = false,
            SeamlessConnection = false,
        };

        // Firmware rejects ANC (e.g., only one bud worn) and reports actual mode = Off.
        state = BudsProtocol.ApplyMessage(state, new BudsMessage(BudsMsgIds.Ack, [BudsMsgIds.NoiseControls, (byte)BudsNoiseMode.Off])).State;
        Assert.Equal(BudsNoiseMode.Off, state.NoiseMode);

        state = BudsProtocol.ApplyMessage(state, new BudsMessage(BudsMsgIds.Ack, [BudsMsgIds.Equalizer, (byte)BudsEqPreset.Clear])).State;
        Assert.Equal(BudsEqPreset.Clear, state.EqPreset);

        state = BudsProtocol.ApplyMessage(state, new BudsMessage(BudsMsgIds.Ack, [BudsMsgIds.AmbientVolume, 2])).State;
        Assert.Equal(2, state.AmbientVolume);

        state = BudsProtocol.ApplyMessage(state, new BudsMessage(BudsMsgIds.Ack, [BudsMsgIds.AdjustSoundSync, 1])).State;
        Assert.True(state.GamingMode);

        // Inverted polarity: 0 = enabled.
        state = BudsProtocol.ApplyMessage(state, new BudsMessage(BudsMsgIds.Ack, [BudsMsgIds.SetSeamlessConnection, 0])).State;
        Assert.True(state.SeamlessConnection);

        state = BudsProtocol.ApplyMessage(state, new BudsMessage(BudsMsgIds.Ack, [BudsMsgIds.SetAncWithOneEarbud, 1])).State;
        Assert.True(state.NoiseControlsWithOneEarbud);

        state = BudsProtocol.ApplyMessage(state, new BudsMessage(BudsMsgIds.Ack, [BudsMsgIds.OutsideDoubleTap, 1])).State;
        Assert.True(state.OutsideDoubleTap);

        state = BudsProtocol.ApplyMessage(state, new BudsMessage(BudsMsgIds.Ack, [BudsMsgIds.ExtraHighAmbient, 1])).State;
        Assert.True(state.ExtraHighAmbient);

        state = BudsProtocol.ApplyMessage(state, new BudsMessage(BudsMsgIds.Ack, [BudsMsgIds.SetTouchpadOption, (byte)BudsTouchHoldAction.Volume, (byte)BudsTouchHoldAction.Spotify])).State;
        Assert.Equal(BudsTouchHoldAction.Volume, state.TouchHoldLeft);
        Assert.Equal(BudsTouchHoldAction.Spotify, state.TouchHoldRight);
    }

    [Fact]
    public void Touch_hold_noise_cycle_is_read_per_earbud_from_the_real_buds2_capture()
    {
        // Same real Buds2 rev10 ExtendedStatusUpdated capture as above: byte 21 = 0x66,
        // i.e. ANC + Ambient flags set on both earbuds (Samsung's default "ANC <-> Ambient sound").
        var realBuds2 = Convert.FromHexString(
            "fd2810610a0364640101113300033f2201003c013c0102000366000100100000000011020101000000bea3dd");
        var msg = new BudsFrameDecoder().Feed(realBuds2).Single();

        var state = BudsProtocol.ApplyMessage(new BudsState(), msg, "buds2").State;

        Assert.Equal(BudsNoiseCycle.AncAmbient, state.TouchNoiseCycleLeft);
        Assert.Equal(BudsNoiseCycle.AncAmbient, state.TouchNoiseCycleRight);
    }

    [Theory]
    [InlineData(0x55, BudsNoiseCycle.AncOff, BudsNoiseCycle.AncOff)]          // left 101, right 101: ANC + Off
    [InlineData(0x36, BudsNoiseCycle.AmbientOff, BudsNoiseCycle.AncAmbient)]  // left 011: Ambient + Off; right 110: ANC + Ambient
    [InlineData(0x65, BudsNoiseCycle.AncAmbient, BudsNoiseCycle.AncOff)]
    public void Touch_hold_noise_cycle_decodes_left_high_bits_and_right_low_bits(byte b21, BudsNoiseCycle left, BudsNoiseCycle right)
    {
        var payload = new byte[37];
        payload[0] = 10; // revision with per-earbud cycles
        payload[21] = b21;

        var state = BudsProtocol.ApplyMessage(new BudsState(), new BudsMessage(BudsMsgIds.ExtendedStatusUpdated, payload), "buds2").State;

        Assert.Equal(left, state.TouchNoiseCycleLeft);
        Assert.Equal(right, state.TouchNoiseCycleRight);
    }

    [Fact]
    public void Touch_hold_noise_cycle_ignores_invalid_flags_older_firmware_and_other_models()
    {
        var payload = new byte[37];
        payload[0] = 10;
        payload[21] = 0x77; // all three flags set on both sides: not a valid pair
        var invalid = BudsProtocol.ApplyMessage(new BudsState(), new BudsMessage(BudsMsgIds.ExtendedStatusUpdated, payload), "buds2").State;
        Assert.Null(invalid.TouchNoiseCycleLeft);
        Assert.Null(invalid.TouchNoiseCycleRight);

        // Before revision 5 there is one shared setting (low bits) for both earbuds.
        payload[0] = 4;
        payload[21] = 0x35; // high bits ignored, low bits 101 = ANC + Off
        var older = BudsProtocol.ApplyMessage(new BudsState(), new BudsMessage(BudsMsgIds.ExtendedStatusUpdated, payload), "buds2").State;
        Assert.Equal(BudsNoiseCycle.AncOff, older.TouchNoiseCycleLeft);
        Assert.Equal(BudsNoiseCycle.AncOff, older.TouchNoiseCycleRight);

        // Not the Buds 2 layout: byte 21 means something else, so nothing is read.
        payload[0] = 10;
        payload[21] = 0x55;
        var other = BudsProtocol.ApplyMessage(new BudsState(), new BudsMessage(BudsMsgIds.ExtendedStatusUpdated, payload), "buds2-pro").State;
        Assert.Null(other.TouchNoiseCycleLeft);
        Assert.Null(other.TouchNoiseCycleRight);
    }

    [Fact]
    public void Touch_hold_noise_cycle_encoder_sends_left_then_right_anc_ambient_off_flags()
    {
        var decoder = new BudsFrameDecoder();

        // Dual-side (Buds2 rev 5+): left [ANC, Ambient, Off] then right, per GalaxyBudsClient.
        var both = decoder.Feed(BudsProtocol.BuildSetTouchHoldNoiseCycle(BudsNoiseCycle.AncOff, BudsNoiseCycle.AncOff, dualSide: true)).Single();
        Assert.Equal(BudsMsgIds.SetTouchAndHoldNoiseControls, both.MsgId);
        Assert.Equal((byte)121, both.MsgId);
        Assert.Equal([(byte)1, 0, 1, 1, 0, 1], both.Payload);

        var mixed = decoder.Feed(BudsProtocol.BuildSetTouchHoldNoiseCycle(BudsNoiseCycle.AmbientOff, BudsNoiseCycle.AncAmbient, dualSide: true)).Single();
        Assert.Equal([(byte)0, 1, 1, 1, 1, 0], mixed.Payload);

        // Older firmware: one shared triple.
        var shared = decoder.Feed(BudsProtocol.BuildSetTouchHoldNoiseCycle(BudsNoiseCycle.AmbientOff, BudsNoiseCycle.AmbientOff, dualSide: false)).Single();
        Assert.Equal([(byte)0, 1, 1], shared.Payload);
    }

    [Fact]
    public void Touch_hold_noise_cycle_ack_syncs_the_state_the_buds_accepted()
    {
        var state = new BudsState { TouchNoiseCycleLeft = BudsNoiseCycle.AncAmbient, TouchNoiseCycleRight = BudsNoiseCycle.AncAmbient };

        // Dual-side ack: [121, L anc, L amb, L off, R anc, R amb, R off]
        state = BudsProtocol.ApplyMessage(state, new BudsMessage(BudsMsgIds.Ack, [BudsMsgIds.SetTouchAndHoldNoiseControls, 1, 0, 1, 0, 1, 1])).State;
        Assert.Equal(BudsNoiseCycle.AncOff, state.TouchNoiseCycleLeft);
        Assert.Equal(BudsNoiseCycle.AmbientOff, state.TouchNoiseCycleRight);

        // Shared (older firmware) ack applies to both earbuds.
        state = BudsProtocol.ApplyMessage(state, new BudsMessage(BudsMsgIds.Ack, [BudsMsgIds.SetTouchAndHoldNoiseControls, 1, 1, 0])).State;
        Assert.Equal(BudsNoiseCycle.AncAmbient, state.TouchNoiseCycleLeft);
        Assert.Equal(BudsNoiseCycle.AncAmbient, state.TouchNoiseCycleRight);
    }

    [Fact]
    public void Buds2_feature_encoders_roundtrip_expected_msg_ids_and_payloads()
    {
        var decoder = new BudsFrameDecoder();

        var oneEarbud = decoder.Feed(BudsProtocol.BuildSetAncWithOneEarbud(true)).Single();
        Assert.Equal(BudsMsgIds.SetAncWithOneEarbud, oneEarbud.MsgId);
        Assert.Equal([(byte)1], oneEarbud.Payload);

        var extraAmbient = decoder.Feed(BudsProtocol.BuildSetExtraHighAmbient(true)).Single();
        Assert.Equal(BudsMsgIds.ExtraHighAmbient, extraAmbient.MsgId);
        Assert.Equal([(byte)1], extraAmbient.Payload);

        var balance = decoder.Feed(BudsProtocol.BuildSetAudioBalance(24)).Single();
        Assert.Equal(BudsMsgIds.SetHearingEnhancements, balance.MsgId);
        Assert.Equal([(byte)24], balance.Payload);

        var touchOpts = decoder.Feed(BudsProtocol.BuildSetTouchpadOptions(BudsTouchHoldAction.VoiceAssistant, BudsTouchHoldAction.Volume)).Single();
        Assert.Equal(BudsMsgIds.SetTouchpadOption, touchOpts.MsgId);
        Assert.Equal([(byte)BudsTouchHoldAction.VoiceAssistant, (byte)BudsTouchHoldAction.Volume], touchOpts.Payload);

        var edgeTap = decoder.Feed(BudsProtocol.BuildSetOutsideDoubleTap(true)).Single();
        Assert.Equal(BudsMsgIds.OutsideDoubleTap, edgeTap.MsgId);
        Assert.Equal([(byte)1], edgeTap.Payload);

        var verReq = decoder.Feed(BudsProtocol.BuildRequestVersionInfo()).Single();
        Assert.Equal(BudsMsgIds.VersionInfo, verReq.MsgId);
        Assert.Empty(verReq.Payload);
    }

    [Fact]
    public void Version_info_decodes_samsung_firmware_string()
    {
        // Variant=1 ('U'), Year=9 ('X'), Month=1 ('B'), Rel=1 ('1') -> R177XXU0AXB1
        byte[] payload = [0x12, 0x12, 0x01, 0x91, 0x01, 0x01, 0x91, 0x01, 0x04, 0x04];
        var result = BudsProtocol.ApplyMessage(new BudsState(), new BudsMessage(BudsMsgIds.VersionInfo, payload), "buds2");
        Assert.Equal("R177XXU0AXB1", result.State.FirmwareVersion);

        // Falls back to right bud bytes when left bud bytes are zeroed.
        byte[] rightOnly = [0x00, 0x12, 0x00, 0x00, 0x00, 0x01, 0x92, 0x0A, 0x00, 0x04];
        var rightResult = BudsProtocol.ApplyMessage(new BudsState(), new BudsMessage(BudsMsgIds.VersionInfo, rightOnly), "buds2");
        Assert.Equal("R177XXU0AXCA", rightResult.State.FirmwareVersion);
    }

    [Fact]
    public void Manager_info_frame_encodes_samsung_wearable_handshake()
    {
        var msg = new BudsFrameDecoder().Feed(BudsProtocol.BuildManagerInfo()).Single();
        Assert.Equal(BudsMsgIds.ManagerInfo, msg.MsgId);
        Assert.Equal([1, 1, 34], msg.Payload);
    }
}
