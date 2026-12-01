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
}
