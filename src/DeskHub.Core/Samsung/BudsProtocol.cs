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

    public static byte[] BuildSetExtraHighAmbient(bool enabled) =>
        BudsFrame.Encode(BudsMsgIds.ExtraHighAmbient, [enabled ? (byte)1 : (byte)0]);

    public static byte[] BuildSetAncWithOneEarbud(bool enabled) =>
        BudsFrame.Encode(BudsMsgIds.SetAncWithOneEarbud, [enabled ? (byte)1 : (byte)0]);

    public static byte[] BuildSetEqualizer(BudsEqPreset preset) =>
        BudsFrame.Encode(BudsMsgIds.Equalizer, [(byte)preset]);

    public static byte[] BuildSetAudioBalance(int balance) =>
        BudsFrame.Encode(BudsMsgIds.SetHearingEnhancements, [(byte)Math.Clamp(balance, BudsConstants.MinAudioBalance, BudsConstants.MaxAudioBalance)]);

    public static byte[] BuildSetGamingMode(bool enabled) =>
        BudsFrame.Encode(BudsMsgIds.AdjustSoundSync, [enabled ? (byte)1 : (byte)0]);

    public static byte[] BuildSetTouchpadOptions(BudsTouchHoldAction left, BudsTouchHoldAction right) =>
        BudsFrame.Encode(BudsMsgIds.SetTouchpadOption, [(byte)left, (byte)right]);

    /// <summary>
    /// Sets which two modes touch-and-hold "Noise controls" switches between (MsgId 121).
    /// Each earbud is three flag bytes [ANC, Ambient, Off] with exactly two set; dual-side buds
    /// (Buds 2 revision 5+) take the left earbud's three bytes first, then the right's.
    /// Layout per GalaxyBudsClient's TouchAndHoldNoiseControls encoder and its ack parameter.
    /// </summary>
    public static byte[] BuildSetTouchHoldNoiseCycle(BudsNoiseCycle left, BudsNoiseCycle right, bool dualSide) =>
        BudsFrame.Encode(BudsMsgIds.SetTouchAndHoldNoiseControls,
            dualSide ? [.. NoiseCycleFlags(left), .. NoiseCycleFlags(right)] : NoiseCycleFlags(right));

    private static byte[] NoiseCycleFlags(BudsNoiseCycle cycle) => cycle switch
    {
        BudsNoiseCycle.AncOff => [1, 0, 1],
        BudsNoiseCycle.AmbientOff => [0, 1, 1],
        _ => [1, 1, 0], // AncAmbient
    };

    /// <summary>Buds 2 report the cycle per earbud from revision 5 (GalaxyBudsClient NoiseControlModeDualSide).</summary>
    public static bool SupportsDualSideNoiseCycle(int revision) => revision >= 5;

    public static byte[] BuildSetOutsideDoubleTap(bool enabled) =>
        BudsFrame.Encode(BudsMsgIds.OutsideDoubleTap, [enabled ? (byte)1 : (byte)0]);

    public static byte[] BuildRequestVersionInfo() =>
        BudsFrame.Encode(BudsMsgIds.VersionInfo);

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

    public static BudsMessageResult ApplyMessage(BudsState current, BudsMessage msg, string? modelId = null)
    {
        var p = msg.Payload;
        switch (msg.MsgId)
        {
            case BudsMsgIds.ExtendedStatusUpdated:
            {
                var next = ParseExtendedStatus(current, p, modelId);
                var noiseChanged = current.NoiseMode is not null && next.NoiseMode is not null && current.NoiseMode != next.NoiseMode;
                return new(next, noiseChanged);
            }

            case BudsMsgIds.StatusUpdated:
                return new(ParseStatus(current, p), false);

            case BudsMsgIds.VersionInfo:
            {
                var fw = ParseVersionInfo(p, modelId);
                if (!string.IsNullOrEmpty(fw))
                {
                    return new(current with { FirmwareVersion = fw }, false);
                }
                break;
            }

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

            case BudsMsgIds.ExtraHighAmbient:
                return new(current with { ExtraHighAmbient = val == 1 }, false);

            case BudsMsgIds.SetAncWithOneEarbud:
                return new(current with { NoiseControlsWithOneEarbud = val == 1 }, false);

            case BudsMsgIds.OutsideDoubleTap:
                return new(current with { OutsideDoubleTap = val == 1 }, false);

            case BudsMsgIds.SetTouchpadOption:
                if (p.Length >= 3)
                {
                    var left = Enum.IsDefined(typeof(BudsTouchHoldAction), p[1]) ? (BudsTouchHoldAction)p[1] : current.TouchHoldLeft;
                    var right = Enum.IsDefined(typeof(BudsTouchHoldAction), p[2]) ? (BudsTouchHoldAction)p[2] : current.TouchHoldRight;
                    return new(current with { TouchHoldLeft = left, TouchHoldRight = right }, false);
                }
                break;

            case BudsMsgIds.SetTouchAndHoldNoiseControls:
                // Ack echoes [ANC, Ambient, Off] flags: left earbud then right on dual-side firmware,
                // one shared triple otherwise (GalaxyBudsClient TouchAndHoldNoiseControlsAckParameter).
                if (p.Length >= 7)
                {
                    var left = DecodeNoiseCycle(off: p[3], ambient: p[2], anc: p[1]) ?? current.TouchNoiseCycleLeft;
                    var right = DecodeNoiseCycle(off: p[6], ambient: p[5], anc: p[4]) ?? current.TouchNoiseCycleRight;
                    return new(current with { TouchNoiseCycleLeft = left, TouchNoiseCycleRight = right }, false);
                }
                if (p.Length >= 4 && DecodeNoiseCycle(off: p[3], ambient: p[2], anc: p[1]) is { } shared)
                {
                    return new(current with { TouchNoiseCycleLeft = shared, TouchNoiseCycleRight = shared }, false);
                }
                break;

            case BudsMsgIds.AdjustSoundSync:
                return new(current with { GamingMode = val == 1 }, false);

            case BudsMsgIds.SetSeamlessConnection:
                // Inverted polarity: 0 = enabled, 1 = disabled.
                return new(current with { SeamlessConnection = val == 0 }, false);
        }

        return new(current, false);
    }

    private static BudsState ParseExtendedStatus(BudsState current, byte[] p, string? modelId)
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

        var rawTouchL = (byte)((p[11] & 0xF0) >> 4);
        var rawTouchR = (byte)(p[11] & 0x0F);
        var touchHoldL = Enum.IsDefined(typeof(BudsTouchHoldAction), rawTouchL) ? (BudsTouchHoldAction)rawTouchL : current.TouchHoldLeft;
        var touchHoldR = Enum.IsDefined(typeof(BudsTouchHoldAction), rawTouchR) ? (BudsTouchHoldAction)rawTouchR : current.TouchHoldRight;

        var noise = Enum.IsDefined(typeof(BudsNoiseMode), p[12]) ? (BudsNoiseMode)p[12] : current.NoiseMode;

        var seamless = p.Length > 19 ? p[19] == 0 : current.SeamlessConnection;
        var ambientVol = p.Length > 23
            ? Math.Clamp((int)p[23], BudsConstants.MinAmbientVolume, BudsConstants.MaxAmbientVolume)
            : current.AmbientVolume;

        var isBuds2Layout = string.IsNullOrEmpty(modelId) || string.Equals(modelId, "buds2", StringComparison.OrdinalIgnoreCase);
        var audioBalance = isBuds2Layout && p.Length > 25
            ? Math.Clamp((int)p[25], BudsConstants.MinAudioBalance, BudsConstants.MaxAudioBalance)
            : current.AudioBalance;
        var extraHighAmbient = isBuds2Layout && p.Length > 26
            ? p[26] == 1
            : current.ExtraHighAmbient;
        var ancOneEarbud = isBuds2Layout && revision >= 3 && p.Length > 28
            ? p[28] == 1
            : current.NoiseControlsWithOneEarbud;
        var outsideDoubleTap = isBuds2Layout && revision >= 5 && p.Length > 32
            ? p[32] == 1
            : current.OutsideDoubleTap;

        // Byte 21: touch-and-hold noise cycle. Right earbud Off/Ambient/ANC in bits 0/1/2,
        // left earbud in bits 4/5/6 on dual-side revisions (GalaxyBudsClient ExtendedStatusUpdateDecoder).
        var noiseCycleRight = current.TouchNoiseCycleRight;
        var noiseCycleLeft = current.TouchNoiseCycleLeft;
        if (isBuds2Layout && p.Length > 21)
        {
            var b = p[21];
            noiseCycleRight = DecodeNoiseCycle(off: b & 0x01, ambient: b & 0x02, anc: b & 0x04) ?? noiseCycleRight;
            noiseCycleLeft = SupportsDualSideNoiseCycle(revision)
                ? DecodeNoiseCycle(off: b & 0x10, ambient: b & 0x20, anc: b & 0x40) ?? noiseCycleLeft
                : noiseCycleRight;
        }

        var isLeftCharging = current.IsLeftCharging;
        var isRightCharging = current.IsRightCharging;
        var isCaseCharging = current.IsCaseCharging;
        if (isBuds2Layout && revision >= 10 && p.Length > 36)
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
            AudioBalance = audioBalance,
            Touch = touch,
            TouchHoldLeft = touchHoldL,
            TouchHoldRight = touchHoldR,
            TouchNoiseCycleLeft = noiseCycleLeft,
            TouchNoiseCycleRight = noiseCycleRight,
            OutsideDoubleTap = outsideDoubleTap,
            NoiseMode = noise,
            NoiseControlsWithOneEarbud = ancOneEarbud,
            SeamlessConnection = seamless,
            AmbientVolume = ambientVol,
            ExtraHighAmbient = extraHighAmbient,
            IsLeftCharging = isLeftCharging,
            IsRightCharging = isRightCharging,
            IsCaseCharging = isCaseCharging,
        };
    }

    private static readonly string[] SwYears = ["O", "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y", "Z"];
    private static readonly string[] SwMonths = ["A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L"];
    private static readonly string[] SwRelChars =
    [
        "0", "1", "2", "3", "4", "5", "6", "7", "8", "9",
        "A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L", "M",
        "N", "O", "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y", "Z",
    ];

    /// <summary>Decodes Samsung VERSION_INFO (MsgId 99) into a human-readable firmware build string (e.g. R177XXU0AXB1).</summary>
    public static string? ParseVersionInfo(byte[] p, string? modelId = null)
    {
        if (p.Length < 8)
        {
            return null;
        }

        // Prefer left bud SW bytes [2..4], fall back to right bud SW bytes [5..7] if left is disconnected/zeroed.
        var start = (p[2] != 0 || p[3] != 0 || p[4] != 0) ? 2 : 5;
        if (p[start] == 0 && p[start + 1] == 0 && p[start + 2] == 0)
        {
            return null;
        }

        var variant = p[start] == 0 ? "E" : "U";
        var yearIdx = (p[start + 1] & 0xF0) >> 4;
        var monthIdx = p[start + 1] & 0x0F;
        var relIdx = p[start + 2];
        if (yearIdx >= SwYears.Length || monthIdx >= SwMonths.Length || relIdx >= SwRelChars.Length)
        {
            return null;
        }

        var prefix = modelId?.ToLowerInvariant() switch
        {
            "buds2-pro" => "510",
            "buds-pro" => "190",
            "buds-fe" => "400",
            "buds-live" => "180",
            "buds-plus" => "175",
            "buds3" => "530",
            "buds3-pro" => "630",
            _ => "177",
        };
        return $"R{prefix}XX{variant}0A{SwYears[yearIdx]}{SwMonths[monthIdx]}{SwRelChars[relIdx]}";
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

    /// <summary>Exactly two of the three flags must be set; anything else is unknown (null).</summary>
    private static BudsNoiseCycle? DecodeNoiseCycle(int off, int ambient, int anc) =>
        (anc != 0, ambient != 0, off != 0) switch
        {
            (true, true, false) => BudsNoiseCycle.AncAmbient,
            (true, false, true) => BudsNoiseCycle.AncOff,
            (false, true, true) => BudsNoiseCycle.AmbientOff,
            _ => null,
        };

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
