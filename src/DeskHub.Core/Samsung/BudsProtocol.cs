using System.Globalization;

namespace DeskHub.Core.Samsung;

/// <summary>Result of applying one incoming Galaxy Buds 2 message to device state.</summary>
public sealed record BudsMessageResult(BudsState State, bool NoiseChangedByDevice);

/// <summary>
/// Pure-C# protocol encoder and decoder for Samsung Galaxy Buds 2 (SM-R177).
/// Message IDs and payload layouts verified against timschneeb/GalaxyBudsClient.
/// </summary>
public static class BudsProtocol
{
    // ---- outgoing commands ---------------------------------------------------

    public static byte[] BuildSetNoiseMode(BudsNoiseMode mode) =>
        BudsFrame.Encode(BudsMsgIds.NoiseControls, [(byte)mode]);

    public static byte[] BuildSetAmbientVolume(int level) =>
        BudsFrame.Encode(BudsMsgIds.AmbientVolume, [(byte)Math.Clamp(level, BudsConstants.MinAmbientVolume, BudsConstants.MaxAmbientVolume)]);

    public static byte[] BuildSetEqualizer(BudsEqPreset preset) =>
        BudsFrame.Encode(BudsMsgIds.Equalizer, [(byte)preset]);

    public static byte[] BuildSetGamingMode(bool enabled) =>
        BudsFrame.Encode(BudsMsgIds.AdjustSoundSync, [enabled ? (byte)1 : (byte)0]);

    /// <summary>
    /// Locks or unlocks the touchpad while preserving the user's per-gesture flags
    /// (tap, double tap, triple tap, touch &amp; hold, and call gestures).
    /// </summary>
    public static byte[] BuildSetTouchpadLock(bool locked, BudsTouchConfig current)
    {
        var tap = current.SingleTap;
        var dbl = current.DoubleTap;
        var triple = current.TripleTap;
        var hold = current.TouchHold;

        // If unlocking when all 4 gestures were disabled, enable them so unlocking is usable.
        if (!locked && !tap && !dbl && !triple && !hold)
        {
            tap = dbl = triple = hold = true;
        }

        return BudsFrame.Encode(BudsMsgIds.LockTouchpad,
        [
            locked ? (byte)0 : (byte)1,
            tap ? (byte)1 : (byte)0,
            dbl ? (byte)1 : (byte)0,
            triple ? (byte)1 : (byte)0,
            hold ? (byte)1 : (byte)0,
            current.DoubleTapCall ? (byte)1 : (byte)0,
            current.TouchHoldCall ? (byte)1 : (byte)0,
        ]);
    }

    /// <summary>
    /// Seamless earbud connection uses inverted polarity on Samsung's SPP protocol:
    /// 0 = enabled, 1 = disabled.
    /// </summary>
    public static byte[] BuildSetSeamlessConnection(bool enabled) =>
        BudsFrame.Encode(BudsMsgIds.SetSeamlessConnection, [enabled ? (byte)0 : (byte)1]);

    public static byte[] BuildFindMyEarbuds(bool start) =>
        BudsFrame.Encode(start ? BudsMsgIds.FindMyEarbudsStart : BudsMsgIds.FindMyEarbudsStop);

    /// <summary>
    /// Samsung Wearable manager handshake (ClientType = 1, Samsung device = 1, Android SDK = 34),
    /// sent after connecting / receiving ExtendedStatusUpdated just like GalaxyBudsClient.
    /// </summary>
    public static byte[] BuildManagerInfo() =>
        BudsFrame.Encode(BudsMsgIds.ManagerInfo, [1, 1, 34]);

    // ---- incoming state updates ----------------------------------------------

    public static BudsMessageResult ApplyMessage(BudsState current, BudsMessage msg)
    {
        var p = msg.Payload;
        switch (msg.MsgId)
        {
            case BudsMsgIds.ExtendedStatusUpdated:
            {
                var next = ParseExtendedStatus(current, p);
                var noiseChanged = current.NoiseMode is not null && next.NoiseMode is not null && current.NoiseMode != next.NoiseMode;
                return new(next, noiseChanged);
            }

            case BudsMsgIds.StatusUpdated:
                return new(ParseStatus(current, p), false);

            case BudsMsgIds.NoiseControlsUpdate:
                if (p.Length >= 1 && Enum.IsDefined(typeof(BudsNoiseMode), p[0]))
                {
                    var mode = (BudsNoiseMode)p[0];
                    var changed = current.NoiseMode != mode;
                    return new(current with { NoiseMode = mode }, changed);
                }
                break;

            case BudsMsgIds.AmbientVolume:
                if (p.Length >= 1)
                {
                    return new(current with { AmbientVolume = Math.Clamp((int)p[0], BudsConstants.MinAmbientVolume, BudsConstants.MaxAmbientVolume) }, false);
                }
                break;

            case BudsMsgIds.TouchUpdated:
                if (p.Length >= 1)
                {
                    return new(current with { Touch = ParseTouchByte(p[0]) }, false);
                }
                break;

            case BudsMsgIds.Ack:
                return ApplyAck(current, p);

            case BudsMsgIds.FindMyEarbudsStop:
                return new(current with { FindMyEarbudsActive = false }, false);
        }

        return new(current, false);
    }

    private static BudsMessageResult ApplyAck(BudsState current, byte[] p)
    {
        if (p.Length < 2)
        {
            return new(current, false);
        }

        var ackedMsgId = p[0];
        var val = p[1];
        switch (ackedMsgId)
        {
            case BudsMsgIds.NoiseControls:
                if (Enum.IsDefined(typeof(BudsNoiseMode), val))
                {
                    var mode = (BudsNoiseMode)val;
                    return new(current with { NoiseMode = mode }, false);
                }
                break;

            case BudsMsgIds.Equalizer:
                if (Enum.IsDefined(typeof(BudsEqPreset), val))
                {
                    return new(current with { EqPreset = (BudsEqPreset)val }, false);
                }
                break;

            case BudsMsgIds.AmbientVolume:
                return new(current with { AmbientVolume = Math.Clamp((int)val, BudsConstants.MinAmbientVolume, BudsConstants.MaxAmbientVolume) }, false);

            case BudsMsgIds.AdjustSoundSync:
                return new(current with { GamingMode = val == 1 }, false);

            case BudsMsgIds.SetSeamlessConnection:
                // Inverted polarity: 0 = enabled, 1 = disabled.
                return new(current with { SeamlessConnection = val == 0 }, false);
        }

        return new(current, false);
    }

    private static BudsState ParseExtendedStatus(BudsState current, byte[] p)
    {
        if (p.Length < 13)
        {
            return current;
        }

        var revision = p[0];
        var batteryL = NormalizeBattery(p[2]);
        var batteryR = NormalizeBattery(p[3]);
        var placementL = DecodePlacement((byte)((p[6] & 0xF0) >> 4));
        var placementR = DecodePlacement((byte)(p[6] & 0x0F));
        var batteryCase = NormalizeCaseBattery(p[7], current.BatteryCase);
        var gamingMode = p[8] == 1;
        var eq = Enum.IsDefined(typeof(BudsEqPreset), p[9]) ? (BudsEqPreset)p[9] : current.EqPreset;
        var touch = ParseTouchByte(p[10]);
        var noise = Enum.IsDefined(typeof(BudsNoiseMode), p[12]) ? (BudsNoiseMode)p[12] : current.NoiseMode;

        var seamless = p.Length > 19 ? p[19] == 0 : current.SeamlessConnection;
        var ambientVol = p.Length > 23
            ? Math.Clamp((int)p[23], BudsConstants.MinAmbientVolume, BudsConstants.MaxAmbientVolume)
            : current.AmbientVolume;

        var isLeftCharging = current.IsLeftCharging;
        var isRightCharging = current.IsRightCharging;
        var isCaseCharging = current.IsCaseCharging;
        if (revision >= 10 && p.Length > 36)
        {
            var charging = p[36];
            isLeftCharging = (charging & 0x10) != 0;
            isRightCharging = (charging & 0x04) != 0;
            isCaseCharging = (charging & 0x01) != 0;
            if (isLeftCharging) placementL = BudsPlacement.Charging;
            if (isRightCharging) placementR = BudsPlacement.Charging;
        }

        return current with
        {
            Revision = revision,
            BatteryLeft = placementL == BudsPlacement.Disconnected ? null : batteryL,
            BatteryRight = placementR == BudsPlacement.Disconnected ? null : batteryR,
            BatteryCase = batteryCase,
            PlacementLeft = placementL,
            PlacementRight = placementR,
            GamingMode = gamingMode,
            EqPreset = eq,
            Touch = touch,
            NoiseMode = noise,
            SeamlessConnection = seamless,
            AmbientVolume = ambientVol,
            IsLeftCharging = isLeftCharging,
            IsRightCharging = isRightCharging,
            IsCaseCharging = isCaseCharging,
        };
    }

    private static BudsState ParseStatus(BudsState current, byte[] p)
    {
        if (p.Length < 6)
        {
            return current;
        }

        var batteryL = NormalizeBattery(p[1]);
        var batteryR = NormalizeBattery(p[2]);
        var placementL = DecodePlacement((byte)((p[5] & 0xF0) >> 4));
        var placementR = DecodePlacement((byte)(p[5] & 0x0F));
        var batteryCase = p.Length > 6 ? NormalizeCaseBattery(p[6], current.BatteryCase) : current.BatteryCase;

        var isLeftCharging = current.IsLeftCharging;
        var isRightCharging = current.IsRightCharging;
        var isCaseCharging = current.IsCaseCharging;
        if (p.Length > 7)
        {
            var charging = p[7];
            isLeftCharging = (charging & 0x10) != 0;
            isRightCharging = (charging & 0x04) != 0;
            isCaseCharging = (charging & 0x01) != 0;
            if (isLeftCharging) placementL = BudsPlacement.Charging;
            if (isRightCharging) placementR = BudsPlacement.Charging;
        }

        return current with
        {
            BatteryLeft = placementL == BudsPlacement.Disconnected ? null : batteryL,
            BatteryRight = placementR == BudsPlacement.Disconnected ? null : batteryR,
            BatteryCase = batteryCase,
            PlacementLeft = placementL,
            PlacementRight = placementR,
            IsLeftCharging = isLeftCharging,
            IsRightCharging = isRightCharging,
            IsCaseCharging = isCaseCharging,
        };
    }

    private static BudsTouchConfig ParseTouchByte(byte b) => new(
        Locked: (b & 0x80) == 0,
        SingleTap: (b & 0x08) != 0,
        DoubleTap: (b & 0x04) != 0,
        TripleTap: (b & 0x02) != 0,
        TouchHold: (b & 0x01) != 0,
        DoubleTapCall: (b & 0x10) != 0,
        TouchHoldCall: (b & 0x20) != 0);

    private static int? NormalizeBattery(byte raw) => raw <= 100 ? raw : null;

    // Samsung reports 101 or 255 when the charging case is closed and unreachable; preserve last known value.
    private static int? NormalizeCaseBattery(byte raw, int? previous) => raw <= 100 ? raw : previous;

    private static BudsPlacement DecodePlacement(byte nibble) => nibble switch
    {
        1 => BudsPlacement.Wearing,
        2 => BudsPlacement.Idle,
        3 => BudsPlacement.InOpenCase,
        4 => BudsPlacement.InClosedCase,
        _ => BudsPlacement.Disconnected,
    };

    /// <summary>Cycles noise control between Off -> Ambient -> ANC -> Off.</summary>
    public static BudsNoiseMode NextCycleMode(BudsNoiseMode? current) => current switch
    {
        BudsNoiseMode.Off or null => BudsNoiseMode.Ambient,
        BudsNoiseMode.Ambient => BudsNoiseMode.Anc,
        _ => BudsNoiseMode.Off,
    };

    /// <summary>Extracts Samsung's numeric device ID from a vendor service UUID, if present.</summary>
    public static int? TryExtractDeviceId(Guid serviceUuid)
    {
        var text = serviceUuid.ToString("D");
        if (!text.StartsWith(BudsConstants.DeviceIdUuidPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        return int.TryParse(text[BudsConstants.DeviceIdUuidPrefix.Length..], NumberStyles.HexNumber,
            CultureInfo.InvariantCulture, out var id)
            ? id
            : null;
    }
}
