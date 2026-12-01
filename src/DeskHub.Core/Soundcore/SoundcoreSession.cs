using System.Buffers.Binary;
using System.Text;

namespace DeskHub.Core.Soundcore;

/// <summary>Live parsed state of a connected Soundcore headphone or earbud pair.</summary>
public sealed record SoundcoreState
{
    public SoundcoreModelProfile Model { get; init; } = SoundcoreModels.GenericFallback;
    public int? BatterySingle { get; init; }
    public int? BatteryLeft { get; init; }
    public int? BatteryRight { get; init; }
    public int? BatteryCase { get; init; }
    public bool IsChargingSingle { get; init; }
    public bool IsChargingLeft { get; init; }
    public bool IsChargingRight { get; init; }
    public bool IsChargingCase { get; init; }
    public string? FirmwareVersion { get; init; }
    public string? SerialNumber { get; init; }
    public SoundcoreAmbientMode? AmbientMode { get; init; }
    public SoundcoreAncSubMode? AncSubMode { get; init; }
    public SoundcoreAncModeKind? AncModeKind { get; init; }
    public SoundcoreTransparencyMode? TransparencyMode { get; init; }
    public int? AncLevel { get; init; }
    public bool? WindNoiseReduction { get; init; }
    public ushort? EqPresetId { get; init; }
    public short[] EqBands { get; init; } = new short[8];
    public bool? GamingMode { get; init; }
    public bool? DualConnection { get; init; }
    public bool? WearingDetection { get; init; }
    public bool? Ldac { get; init; }
    public bool? EasyChat { get; init; }
    public bool? SoundField { get; init; }
    public bool? VoicePickup { get; init; }
    public bool? TouchTone { get; init; }
    public bool? LowBatteryPrompt { get; init; }
    public bool? InEarTone { get; init; }
    public bool? AutoPowerOffEnabled { get; init; }
    public int? AutoPowerOffDurationIndex { get; init; }
    public bool? VolumeLimitEnabled { get; init; }
    public int? VolumeLimitDb { get; init; }
    public bool FindDeviceActive { get; init; }

    public int? LowestBudBattery => (BatteryLeft, BatteryRight) switch
    {
        ({ } l, { } r) => Math.Min(l, r),
        ({ } l, null) => l,
        (null, { } r) => r,
        _ => null,
    };

    public int? SummaryBatteryPercent => Model.IsEarbuds ? LowestBudBattery : BatterySingle;
}

/// <summary>Result of ingesting an inbound Soundcore packet.</summary>
public readonly record struct SoundcorePacketResult(
    bool StateChanged,
    bool ModelAutoDetected,
    SoundcoreAmbientMode? ExternalAmbientChanged,
    bool NeedsResync = false);

/// <summary>
/// Pure protocol state machine for one Soundcore device: parses fixed-offset &amp; TLV <c>01 01</c>
/// state packets and live pushes, preserves untouched firmware bytes across partial writes
/// (<c>06 81</c>, <c>03 87</c>, <c>03 8A</c>), and builds exact outbound wire frames.
/// </summary>
public sealed class SoundcoreSession
{
    private SoundcoreModelProfile _model;
    private byte[] _rawState = [];
    private Dictionary<string, (int Offset, int Length)> _offsets = new(StringComparer.Ordinal);
    private Dictionary<byte, byte[]> _tlvRecords = [];
    private byte[] _tlvModes = [];
    private byte _tlvHearIdState;
    private uint _tlvHearIdTime;
    private bool _hasInitialState;

    public SoundcoreSession(SoundcoreModelProfile initialModel)
    {
        _model = initialModel;
        State = new SoundcoreState { Model = initialModel };
    }

    public SoundcoreModelProfile Model => _model;
    public SoundcoreState State { get; private set; }
    public bool HasInitialState => _hasInitialState;

    public void SetModel(SoundcoreModelProfile model)
    {
        _model = model;
        if (_rawState.Length > 0)
        {
            if (_model.IsTlv && TryParseTlvRecords(_rawState, out var records))
            {
                _tlvRecords = records;
                _offsets.Clear();
                State = ParseTlvState(_model, _tlvRecords);
                return;
            }
            if (!_model.IsTlv && TryBuildOffsets(model, _rawState, out var offsets))
            {
                _offsets = offsets;
                _tlvRecords.Clear();
                State = ParseFullState(_model, _rawState, _offsets);
                return;
            }
        }
        _offsets.Clear();
        _tlvRecords.Clear();
        State = State with { Model = model };
    }

    public void Reset()
    {
        _rawState = [];
        _offsets.Clear();
        _tlvRecords.Clear();
        _tlvModes = [];
        _tlvHearIdState = 0;
        _tlvHearIdTime = 0;
        _hasInitialState = false;
        State = new SoundcoreState { Model = _model };
    }

    public static byte[] BuildRequestState() =>
        SoundcoreProtocol.Encode(SoundcoreProtocol.GroupGeneral, SoundcoreProtocol.CmdStateUpdate);

    public SoundcorePacketResult ProcessPacket(SoundcorePacket packet)
    {
        var prevAmbient = State.AmbientMode;
        var hadState = _hasInitialState;

        // 01 01: Full state update response / push
        if (packet.Group == SoundcoreProtocol.GroupGeneral && packet.Command == SoundcoreProtocol.CmdStateUpdate)
        {
            return ApplyFullState(packet.Payload, prevAmbient, hadState);
        }

        // 01 02: TWS connection status change (e.g. one bud taken out of / put into case) -> resync full state
        if (packet.Group == SoundcoreProtocol.GroupGeneral && packet.Command == SoundcoreProtocol.CmdTwsStatus)
        {
            return new SoundcorePacketResult(false, false, null, NeedsResync: true);
        }

        // 01 03: Live battery level push
        if (packet.Group == SoundcoreProtocol.GroupGeneral && packet.Command == SoundcoreProtocol.CmdBatteryLevel)
        {
            return ApplyBatteryPush(packet.Payload);
        }

        // 01 04: Live charging state push
        if (packet.Group == SoundcoreProtocol.GroupGeneral && packet.Command == SoundcoreProtocol.CmdBatteryCharging)
        {
            return ApplyChargingPush(packet.Payload);
        }

        // 01 05: Firmware & serial push
        if (packet.Group == SoundcoreProtocol.GroupGeneral && packet.Command == SoundcoreProtocol.CmdFirmware)
        {
            return ApplyFirmwarePush(packet.Payload);
        }

        // 01 09: Find Device status push (left, right, case: 1=beeping, 0=stopped)
        if (packet.Group == SoundcoreProtocol.GroupGeneral && packet.Command == SoundcoreProtocol.CmdFindDevicePush &&
            packet.Payload.Length >= 2 && _model.SupportsFindDevice)
        {
            var active = packet.Payload[0] == 1 || packet.Payload[1] == 1;
            if (active != State.FindDeviceActive)
            {
                State = State with { FindDeviceActive = active };
                return new SoundcorePacketResult(true, false, null);
            }
            return default;
        }

        // 01 11: Gaming mode push
        if (packet.Group == SoundcoreProtocol.GroupGeneral && packet.Command == SoundcoreProtocol.CmdGamingPush &&
            packet.Payload.Length >= 1 && _model.SupportsGamingMode)
        {
            var gaming = packet.Payload[0] != 0;
            WriteRawByte("gaming", packet.Payload[0]);
            State = State with { GamingMode = gaming };
            return new SoundcorePacketResult(true, false, null);
        }

        // 06 01: Live sound mode push (on-device pinch/touch or phone app)
        if (packet.Group == SoundcoreProtocol.GroupSoundMode && packet.Command == 0x01 &&
            packet.Payload.Length >= 1)
        {
            var modesLen = _model.Modes.Length > 0 ? _model.Modes.Length : 4;
            if (_model.IsTlv)
            {
                if (_tlvModes.Length < modesLen)
                {
                    _tlvModes = new byte[modesLen];
                }
                var copyLen = Math.Min(packet.Payload.Length, _tlvModes.Length);
                Array.Copy(packet.Payload, 0, _tlvModes, 0, copyLen);
                var updated = ApplyModesBytes(State, _model.Modes, _tlvModes);
                var ext = hadState && updated.AmbientMode != prevAmbient ? updated.AmbientMode : null;
                State = updated;
                return new SoundcorePacketResult(true, false, ext);
            }

            if (_offsets.TryGetValue("modes", out var mPos) && packet.Payload.Length >= mPos.Length)
            {
                Array.Copy(packet.Payload, 0, _rawState, mPos.Offset, mPos.Length);
            }

            if (packet.Payload.Length >= Math.Min(modesLen, 4))
            {
                var updated = ApplyModesBytes(State, _model.Modes, packet.Payload);
                var ext = hadState && updated.AmbientMode != prevAmbient ? updated.AmbientMode : null;
                State = updated;
                return new SoundcorePacketResult(true, false, ext);
            }
        }

        // Unsolicited setting pushes from phone app (EQ / Dual / Indexed switches / Hearing) -> trigger full 01 01 resync
        if ((packet.Group == SoundcoreProtocol.GroupEq && packet.Command == 0x01) ||
            (packet.Group == SoundcoreProtocol.GroupHearIdEq && packet.Command is 0x01 or 0x0A) ||
            (packet.Group == SoundcoreProtocol.GroupDual && packet.Command == 0x04) ||
            (packet.Group == SoundcoreProtocol.GroupHearing && packet.Command == 0x02) ||
            (packet.Group == SoundcoreProtocol.GroupIndexed && packet.Command is 0x07 or 0x08))
        {
            return new SoundcorePacketResult(false, false, null, NeedsResync: true);
        }

        return default;
    }

    private SoundcorePacketResult ApplyFullState(byte[] payload, SoundcoreAmbientMode? prevAmbient, bool hadState)
    {
        if (payload.Length < 4)
        {
            return default;
        }

        var autoDetected = false;

        // Try auto-detecting the exact model from the serial number inside the packet (TLV Tag 7 or fixed offset)!
        var matched = TryDetectModelFromStatePacket(payload);
        if (matched is not null && !string.Equals(matched.ModelId, _model.ModelId, StringComparison.Ordinal))
        {
            _model = matched;
            autoDetected = true;
        }

        _rawState = (byte[])payload.Clone();
        SoundcoreState parsed;

        if (_model.IsTlv && TryParseTlvRecords(_rawState, out var tlvRecords))
        {
            _tlvRecords = tlvRecords;
            _offsets.Clear();
            parsed = ParseTlvState(_model, _tlvRecords);
        }
        else
        {
            _tlvRecords.Clear();
            if (!TryBuildOffsets(_model, _rawState, out var offsets))
            {
                // Packet shorter than full model table — still extract whatever prefix fields fit.
                offsets = BuildBestEffortOffsets(_model, _rawState);
            }
            _offsets = offsets;
            parsed = ParseFullState(_model, _rawState, _offsets);
        }

        _hasInitialState = true;

        var ext = hadState && parsed.AmbientMode is not null && parsed.AmbientMode != prevAmbient
            ? parsed.AmbientMode
            : null;
        State = parsed;
        return new SoundcorePacketResult(true, autoDetected, ext);
    }

    private SoundcorePacketResult ApplyBatteryPush(byte[] payload)
    {
        if (payload.Length == 0 || payload.Length > 6)
        {
            return default;
        }

        if (_model.IsEarbuds && payload.Length >= 2)
        {
            var left = payload[0] != 0xFF ? _model.BatteryScale.ToPercent(payload[0]) : State.BatteryLeft;
            var right = payload[1] != 0xFF ? _model.BatteryScale.ToPercent(payload[1]) : State.BatteryRight;
            var caseBat = State.BatteryCase;
            if (payload.Length >= 3 && _model.CaseScale is { } cs && payload[2] != 0xFF &&
                (_model.Code == "A3936" || _model.IsTlv))
            {
                caseBat = cs.ToPercent(payload[2]);
            }

            if (_offsets.TryGetValue("battery", out var pos) && pos.Offset + 1 < _rawState.Length)
            {
                if (payload[0] != 0xFF) _rawState[pos.Offset] = payload[0];
                if (payload[1] != 0xFF) _rawState[pos.Offset + 1] = payload[1];
            }

            State = State with { BatteryLeft = left, BatteryRight = right, BatteryCase = caseBat };
            return new SoundcorePacketResult(true, false, null, NeedsResync: _model.IsTlv);
        }

        if (payload[0] == 0xFF) return default;
        var single = _model.BatteryScale.ToPercent(payload[0]);
        if (_offsets.TryGetValue("battery", out var sPos) && sPos.Offset < _rawState.Length)
        {
            _rawState[sPos.Offset] = payload[0];
        }
        State = State with { BatterySingle = single };
        return new SoundcorePacketResult(true, false, null);
    }

    private SoundcorePacketResult ApplyChargingPush(byte[] payload)
    {
        if (payload.Length == 0 || payload.Length > 3)
        {
            return default;
        }

        if (_model.IsEarbuds && payload.Length >= 2)
        {
            var chgCase = payload.Length >= 3 ? (payload[2] & 0x01) != 0 : State.IsChargingCase;
            State = State with
            {
                IsChargingLeft = (payload[0] & 0x01) != 0,
                IsChargingRight = (payload[1] & 0x01) != 0,
                IsChargingCase = chgCase,
            };
            return new SoundcorePacketResult(true, false, null);
        }

        State = State with { IsChargingSingle = (payload[0] & 0x01) != 0 };
        return new SoundcorePacketResult(true, false, null);
    }

    private SoundcorePacketResult ApplyFirmwarePush(byte[] payload)
    {
        string? fw = null;
        string? serial = null;
        if (payload.Length >= 26)
        {
            fw = ReadAscii(payload, 0, 5);
            serial = ReadAscii(payload, 10, 16);
        }
        else if (payload.Length >= 21)
        {
            fw = ReadAscii(payload, 0, 5);
            serial = ReadAscii(payload, 5, 16);
        }

        if (fw is null && serial is null)
        {
            return default;
        }

        var autoDetected = false;
        var bySerial = SoundcoreModels.FindBySerial(serial);
        if (bySerial is not null && !string.Equals(bySerial.ModelId, _model.ModelId, StringComparison.Ordinal))
        {
            _model = bySerial;
            autoDetected = true;
        }

        State = State with
        {
            Model = _model,
            FirmwareVersion = fw ?? State.FirmwareVersion,
            SerialNumber = serial ?? State.SerialNumber,
        };
        return new SoundcorePacketResult(true, autoDetected, null);
    }

    // ---- Outbound command builders -----------------------------------------

    public byte[]? BuildSetAmbientMode(SoundcoreAmbientMode mode)
    {
        if (!_model.SupportsNoiseControl)
        {
            return null;
        }

        var modesBytes = GetMutableModesBytes();
        modesBytes[0] = (byte)mode;
        ApplyModeInvariants(modesBytes);
        CommitModesBytes(modesBytes);
        return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupSoundMode, SoundcoreProtocol.CmdSetSoundModes, modesBytes);
    }

    public byte[]? BuildSetAncSubMode(SoundcoreAncSubMode subMode)
    {
        if (!_model.SupportsAncSubModes)
        {
            return null;
        }

        var modesBytes = GetMutableModesBytes();
        modesBytes[0] = (byte)SoundcoreAmbientMode.NoiseCanceling;
        modesBytes[1] = (byte)subMode;
        ApplyModeInvariants(modesBytes);
        CommitModesBytes(modesBytes);
        return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupSoundMode, SoundcoreProtocol.CmdSetSoundModes, modesBytes);
    }

    public byte[]? BuildSetAncModeKind(SoundcoreAncModeKind kind)
    {
        if (!_model.SupportsAncModeKind)
        {
            return null;
        }

        var modesBytes = GetMutableModesBytes();
        modesBytes[0] = (byte)SoundcoreAmbientMode.NoiseCanceling;
        if (_model.Modes.Style == SoundcoreModeStyle.TlvA3956 && modesBytes.Length > 1)
        {
            modesBytes[1] = (byte)kind;
        }
        else if (modesBytes.Length > 3)
        {
            modesBytes[3] = (byte)kind;
        }
        ApplyModeInvariants(modesBytes);
        CommitModesBytes(modesBytes);
        return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupSoundMode, SoundcoreProtocol.CmdSetSoundModes, modesBytes);
    }

    public byte[]? BuildSetAncLevel(int level)
    {
        if (!_model.SupportsAncLevel)
        {
            return null;
        }

        var clamped = Math.Clamp(level, 1, _model.Modes.MaxAncLevel);
        var modesBytes = GetMutableModesBytes();
        modesBytes[0] = (byte)SoundcoreAmbientMode.NoiseCanceling;

        if (_model.Modes.Style == SoundcoreModeStyle.TlvA3956 && modesBytes.Length >= 4)
        {
            modesBytes[1] = (byte)SoundcoreAncModeKind.Manual;
            modesBytes[3] = (byte)clamped;
        }
        else if (_model.Modes.Style == SoundcoreModeStyle.Slider10)
        {
            modesBytes[1] = (byte)(6 - clamped);
        }
        else
        {
            if (_model.Modes.Style == SoundcoreModeStyle.V2ManualAdaptive && modesBytes.Length > 3)
            {
                modesBytes[3] = (byte)SoundcoreAncModeKind.Manual;
            }
            modesBytes[1] = (byte)((clamped << 4) | (modesBytes[1] & 0x0F));
        }

        ApplyModeInvariants(modesBytes);
        CommitModesBytes(modesBytes);
        return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupSoundMode, SoundcoreProtocol.CmdSetSoundModes, modesBytes);
    }

    public byte[]? BuildSetTransparencyMode(SoundcoreTransparencyMode mode)
    {
        if (!_model.SupportsTransparencyMode)
        {
            return null;
        }

        var modesBytes = GetMutableModesBytes();
        modesBytes[0] = (byte)SoundcoreAmbientMode.Transparency;
        if (_model.Modes.Style == SoundcoreModeStyle.TlvA3956 && modesBytes.Length > 2)
        {
            modesBytes[2] = (byte)mode;
        }
        ApplyModeInvariants(modesBytes);
        CommitModesBytes(modesBytes);
        return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupSoundMode, SoundcoreProtocol.CmdSetSoundModes, modesBytes);
    }

    public byte[]? BuildSetWindNoise(bool enabled)
    {
        if (!_model.SupportsWindNoise)
        {
            return null;
        }

        var modesBytes = GetMutableModesBytes();
        var idx = _model.Modes.WindByteIndex;
        if (idx >= modesBytes.Length)
        {
            return null;
        }

        modesBytes[idx] = _model.Modes.WindIsBit0
            ? (byte)((modesBytes[idx] & ~1) | (enabled ? 1 : 0))
            : (byte)(enabled ? 1 : 0);

        ApplyModeInvariants(modesBytes);
        CommitModesBytes(modesBytes);
        return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupSoundMode, SoundcoreProtocol.CmdSetSoundModes, modesBytes);
    }

    public byte[]? BuildSetEqPreset(ushort presetId)
    {
        if (_model.Eq is not { } eq)
        {
            return null;
        }

        var resolvedSet = SoundcoreEqPresets.ResolvePresetSet(eq, State.FirmwareVersion);
        if (eq.WriteKind == SoundcoreEqWriteKind.Parametric038A)
        {
            var pPreset = SoundcoreEqPresets.FindParametric(resolvedSet, presetId);
            if (pPreset is null)
            {
                return null;
            }
            var visual = SoundcoreEqPresets.Find(resolvedSet, presetId)?.Bands ?? new short[8];
            State = State with { EqPresetId = pPreset.Id, EqBands = (short[])visual.Clone() };
            return BuildParametricEqFrame(pPreset.Id, pPreset.Filters);
        }

        var preset = SoundcoreEqPresets.Find(resolvedSet, presetId);
        if (preset is null)
        {
            return null;
        }

        return BuildSetEqCore(eq, preset.Id, preset.Bands, isCustom: false);
    }

    public byte[]? BuildSetCustomEq(ReadOnlySpan<short> eightBands)
    {
        if (_model.Eq is not { } eq || eightBands.Length < 8)
        {
            return null;
        }

        if (eq.WriteKind == SoundcoreEqWriteKind.Parametric038A)
        {
            var clamped6 = new short[8];
            var filters = new SoundcoreParametricFilter[8];
            for (var i = 0; i < 8; i++)
            {
                clamped6[i] = Math.Clamp(eightBands[i], (short)-60, (short)60);
                filters[i] = new SoundcoreParametricFilter(
                    Type: 1,
                    GainDb: clamped6[i] / 10f,
                    FrequencyHz: SoundcoreEqPresets.CustomBandFrequenciesHz[i],
                    Q: SoundcoreEqPresets.CustomBandQ);
            }
            State = State with { EqPresetId = SoundcoreProtocol.CustomEqPresetId, EqBands = clamped6 };
            return BuildParametricEqFrame(SoundcoreProtocol.CustomEqPresetId, filters);
        }

        var clamped = new short[8];
        for (var i = 0; i < 8; i++)
        {
            clamped[i] = Math.Clamp(eightBands[i], SoundcoreProtocol.EqMinTenthsDb, SoundcoreProtocol.EqMaxTenthsDb);
        }

        return BuildSetEqCore(eq, SoundcoreProtocol.CustomEqPresetId, clamped, isCustom: true);
    }

    public byte[]? BuildSetGamingMode(bool enabled)
    {
        if (_model.GamingWriteCmd is not { Length: 2 } cmd)
        {
            return null;
        }

        WriteRawByte("gaming", (byte)(enabled ? 1 : 0));
        State = State with { GamingMode = enabled };
        return SoundcoreProtocol.Encode(cmd[0], cmd[1], [(byte)(enabled ? 1 : 0)]);
    }

    public byte[]? BuildSetDualConnection(bool enabled)
    {
        if (!_model.SupportsDualConnection)
        {
            return null;
        }

        var val = (byte)(enabled ? 1 : 0);
        State = State with { DualConnection = enabled };
        if (_model.UsesIndexedDualConnection)
        {
            return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupIndexed, SoundcoreProtocol.CmdSetFunctionSwitch,
                [SoundcoreProtocol.FuncBitDualConnection, val]);
        }

        WriteRawByte("dual", val);
        return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupDual, SoundcoreProtocol.CmdSetDual, [val]);
    }

    public byte[]? BuildSetWearingDetection(bool enabled)
    {
        if (!_model.SupportsWearingDetection) return null;
        var val = (byte)(enabled ? 1 : 0);
        State = State with { WearingDetection = enabled };
        if (_model.UsesIndexedSwitches)
        {
            return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupIndexed, SoundcoreProtocol.CmdSetFunctionSwitch,
                [SoundcoreProtocol.FuncBitWearingDetection, val]);
        }
        WriteRawByte("wearDetection", val);
        return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupGeneral, SoundcoreProtocol.CmdSetWearingDetection, [val]);
    }

    public byte[]? BuildSetLdac(bool enabled)
    {
        if (!_model.SupportsLdac) return null;
        var val = (byte)(enabled ? 1 : 0);
        State = State with { Ldac = enabled };
        return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupIndexed, SoundcoreProtocol.CmdSetFunctionSwitch,
            [SoundcoreProtocol.FuncBitLdac, val]);
    }

    public byte[]? BuildSetEasyChat(bool enabled)
    {
        if (!_model.SupportsEasyChat) return null;
        var val = (byte)(enabled ? 1 : 0);
        State = State with { EasyChat = enabled };
        return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupIndexed, SoundcoreProtocol.CmdSetFunctionSwitch,
            [SoundcoreProtocol.FuncBitEasyChat, val]);
    }

    public byte[]? BuildSetSoundField(bool enabled)
    {
        if (!_model.SupportsSoundField) return null;
        var val = (byte)(enabled ? 1 : 0);
        State = State with { SoundField = enabled };
        return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupIndexed, SoundcoreProtocol.CmdSetFunctionSwitch,
            [SoundcoreProtocol.FuncBitSoundField, val]);
    }

    public byte[]? BuildSetVoicePickup(bool enabled)
    {
        if (!_model.SupportsVoicePickup) return null;
        var val = (byte)(enabled ? 1 : 0);
        State = State with { VoicePickup = enabled };
        return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupIndexed, SoundcoreProtocol.CmdSetFunctionSwitch,
            [SoundcoreProtocol.FuncBitVoicePickup, val]);
    }

    public byte[]? BuildSetTouchTone(bool enabled)
    {
        if (!_model.SupportsTouchTone) return null;
        var val = (byte)(enabled ? 1 : 0);
        State = State with { TouchTone = enabled };
        if (_model.UsesIndexedSwitches)
        {
            return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupIndexed, SoundcoreProtocol.CmdSetPromptSwitch,
                [SoundcoreProtocol.PromptBitTouchTone, val]);
        }
        WriteRawByte("touchTone", val);
        return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupGeneral, SoundcoreProtocol.CmdSetTouchTone, [val]);
    }

    public byte[]? BuildSetLowBatteryPrompt(bool enabled)
    {
        if (!_model.SupportsLowBatteryPrompt) return null;
        var val = (byte)(enabled ? 1 : 0);
        State = State with { LowBatteryPrompt = enabled };
        if (_model.UsesIndexedSwitches)
        {
            return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupIndexed, SoundcoreProtocol.CmdSetPromptSwitch,
                [SoundcoreProtocol.PromptBitLowBattery, val]);
        }
        WriteRawByte("lowBattery", val);
        return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupExtended, SoundcoreProtocol.CmdSetLowBatteryPrompt, [val]);
    }

    public byte[]? BuildSetInEarTone(bool enabled)
    {
        if (!_model.SupportsInEarTone) return null;
        var val = (byte)(enabled ? 1 : 0);
        State = State with { InEarTone = enabled };
        if (_model.UsesIndexedSwitches)
        {
            return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupIndexed, SoundcoreProtocol.CmdSetPromptSwitch,
                [SoundcoreProtocol.PromptBitInEarTone, val]);
        }
        WriteRawByte("wearingTone", val);
        return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupGeneral, SoundcoreProtocol.CmdSetInEarTone, [val]);
    }

    /// <summary>
    /// Sets Auto Power Off (<c>01 86</c>): <paramref name="durationIndex"/> 0=10m, 1=20m, 2=30m, 3=60m.
    /// </summary>
    public byte[]? BuildSetAutoPowerOff(bool enabled, int durationIndex)
    {
        if (!_model.SupportsAutoPowerOff) return null;
        var idx = (byte)Math.Clamp(durationIndex, 0, 3);
        var on = (byte)(enabled ? 1 : 0);
        if (_offsets.TryGetValue("autoOff", out var pos) && pos.Offset + 1 < _rawState.Length)
        {
            _rawState[pos.Offset] = on;
            _rawState[pos.Offset + 1] = idx;
        }
        State = State with { AutoPowerOffEnabled = enabled, AutoPowerOffDurationIndex = idx };
        return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupGeneral, SoundcoreProtocol.CmdSetAutoPowerOff, [on, idx]);
    }

    /// <summary>Sets High Volume Limit (<c>20 82</c>): switch + limit in dB (75..100 in 5 dB steps).</summary>
    public byte[]? BuildSetVolumeLimit(bool enabled, int db)
    {
        if (!_model.SupportsVolumeLimit) return null;
        var clampedDb = (byte)(Math.Clamp(db, 75, 100) / 5 * 5);
        var on = (byte)(enabled ? 1 : 0);
        if (_offsets.TryGetValue("volumeLimit", out var pos) && pos.Offset + 1 < _rawState.Length)
        {
            _rawState[pos.Offset] = on;
            _rawState[pos.Offset + 1] = clampedDb;
        }
        State = State with { VolumeLimitEnabled = enabled, VolumeLimitDb = clampedDb };
        return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupHearing, SoundcoreProtocol.CmdSetVolumeLimit, [on, clampedDb]);
    }

    /// <summary>Starts or stops Find Earbuds beeping (<c>10 89</c>: left, right, case).</summary>
    public byte[]? BuildSetFindDevice(bool active)
    {
        if (!_model.SupportsFindDevice) return null;
        var val = (byte)(active ? 1 : 0);
        State = State with { FindDeviceActive = active };
        return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupExtended, SoundcoreProtocol.CmdFindDevice, [val, val, 0]);
    }

    private byte[] BuildParametricEqFrame(ushort presetId, SoundcoreParametricFilter[] filters)
    {
        var body = new byte[9 + 13 * filters.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(0, 2), presetId);
        body[2] = 0; // HearID off so chosen EQ applies cleanly
        body[3] = _tlvHearIdState;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4, 4), _tlvHearIdTime);
        body[8] = (byte)filters.Length;
        for (var i = 0; i < filters.Length; i++)
        {
            var at = 9 + 13 * i;
            var f = filters[i];
            body[at] = f.Type;
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(at + 1, 4), f.GainDb);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(at + 5, 4), f.FrequencyHz);
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(at + 9, 4), f.Q);
        }
        return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupHearIdEq, SoundcoreProtocol.CmdSetEqParametric, body);
    }

    // ---- Internal state & EQ packet builders -------------------------------

    private byte[] BuildSetEqCore(SoundcoreEqSpec eq, ushort presetId, short[] shown8, bool isCustom)
    {
        var all = new short[eq.Bands];
        for (var i = 0; i < eq.Bands; i++)
        {
            all[i] = i < 8 ? shown8[i] : i == 8 ? (short)0 : (isCustom ? (short)0 : (short)-120);
        }

        var eqBytes = new byte[eq.Bands];
        var drcValues = SoundcoreProtocol.ApplyDrc(all);
        var drcBytes = new byte[eq.Bands];
        for (var i = 0; i < eq.Bands; i++)
        {
            eqBytes[i] = SoundcoreProtocol.ToEqByte(all[i]);
            drcBytes[i] = SoundcoreProtocol.ToEqByte(drcValues[i]);
        }

        // Update local raw state copy.
        if (_offsets.TryGetValue("eq", out var eqPos) && eqPos.Offset + 2 + eq.Bands <= _rawState.Length)
        {
            _rawState[eqPos.Offset] = (byte)(presetId & 0xFF);
            _rawState[eqPos.Offset + 1] = (byte)((presetId >> 8) & 0xFF);
            var chCount = (eqPos.Length - 2) / eq.Bands;
            for (var ch = 0; ch < chCount; ch++)
            {
                Array.Copy(eqBytes, 0, _rawState, eqPos.Offset + 2 + ch * eq.Bands, eq.Bands);
            }
        }

        State = State with { EqPresetId = presetId, EqBands = (short[])shown8.Clone() };

        var eqAll = Repeat(eqBytes, eq.Channels);
        var drcAll = Repeat(drcBytes, eq.Channels);

        if (eq.WriteKind == SoundcoreEqWriteKind.Plain)
        {
            var body = new List<byte>(2 + eqAll.Length) { (byte)(presetId & 0xFF), (byte)(presetId >> 8) };
            body.AddRange(eqAll);
            return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupEq, SoundcoreProtocol.CmdSetEqPlain, body.ToArray());
        }

        if (eq.WriteKind == SoundcoreEqWriteKind.Drc || eq.HearId is null)
        {
            var body = new List<byte>(2 + eqAll.Length + drcAll.Length) { (byte)(presetId & 0xFF), (byte)(presetId >> 8) };
            body.AddRange(eqAll);
            body.AddRange(drcAll);
            return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupEq, SoundcoreProtocol.CmdSetEqDrc, body.ToArray());
        }

        return BuildHearIdEqFrame(eq, eq.HearId, presetId, eqBytes, eqAll, drcBytes, drcAll);
    }

    private byte[] BuildHearIdEqFrame(
        SoundcoreEqSpec eq,
        SoundcoreHearIdLayout h,
        ushort presetId,
        byte[] eqBytes,
        byte[] eqAll,
        byte[] drcBytes,
        byte[] drcAll)
    {
        var hasHid = _offsets.TryGetValue("hearId", out var ho) && ho.Offset + h.Length <= _rawState.Length;
        if (hasHid)
        {
            _rawState[ho.Offset] = 0; // Turn HearID off so the chosen EQ applies cleanly.
        }

        byte[] SliceHid(int rel, int len, byte fill = 0)
        {
            var buf = new byte[len];
            if (hasHid && ho.Offset + rel + len <= _rawState.Length)
            {
                Array.Copy(_rawState, ho.Offset + rel, buf, 0, len);
            }
            else if (fill != 0)
            {
                Array.Fill(buf, fill);
            }
            return buf;
        }

        byte[] HidBands(int rel, bool zeroLast)
        {
            var raw = SliceHid(rel, h.BandsLength, fill: 0xFF);
            var outBuf = new byte[raw.Length];
            for (var start = 0; start < raw.Length; start += eq.Bands)
            {
                var chunkLen = Math.Min(eq.Bands, raw.Length - start);
                if (raw[start] == 0xFF)
                {
                    Array.Fill(outBuf, (byte)0xFF, start, chunkLen);
                    if (zeroLast && chunkLen > 0)
                    {
                        outBuf[start + chunkLen - 1] = 0;
                    }
                }
                else
                {
                    Array.Copy(raw, start, outBuf, start, chunkLen);
                }
            }
            return outBuf;
        }

        var genre = h.GenreOffset is { } gOff
            ? (h.GenreLength == 1 ? [SliceHid(gOff, 1)[0], (byte)0] : SliceHid(gOff, 2))
            : new byte[] { 0, 0 };
        var time = SliceHid(h.TimeOffset, 4);
        var kind = h.KindOffset is { } kOff ? SliceHid(kOff, 1)[0] : (byte)0;
        var age = ReadRawByte("age");
        var gender = ReadRawByte("gender");

        var body = new List<byte>(128) { (byte)(presetId & 0xFF), (byte)(presetId >> 8) };
        byte cmd;

        switch (eq.WriteKind)
        {
            case SoundcoreEqWriteKind.HearId:
            case SoundcoreEqWriteKind.HearIdForce:
            {
                var on = (age is { } a && a != 0xFF) || eq.WriteKind == SoundcoreEqWriteKind.HearIdForce;
                var ffWave = new byte[eqAll.Length];
                Array.Fill(ffWave, (byte)0xFF);
                if (on) body.AddRange(genre);
                body.AddRange(eqAll);
                body.Add(on ? (gender ?? 0) : (byte)0xFF);
                body.Add(on ? (age ?? 0) : (byte)0xFF);
                body.Add(0);
                body.AddRange(on ? HidBands(h.BandsOffset, false) : ffWave);
                body.AddRange(on ? time : new byte[4]);
                body.Add(kind);
                body.AddRange(on ? (h.CustomOffset is { } cOff ? HidBands(cOff, false) : ffWave) : ffWave);
                body.AddRange(drcAll);
                cmd = on ? SoundcoreProtocol.CmdSetEqHearId : SoundcoreProtocol.CmdSetEqHearIdBasic;
                break;
            }
            case SoundcoreEqWriteKind.A3035:
            {
                body.AddRange(genre);
                body.AddRange(eqAll);
                body.AddRange([0xFF, 0xFF, 0]);
                body.AddRange(HidBands(h.BandsOffset, true));
                body.AddRange(time);
                body.Add(kind);
                body.AddRange(h.CustomOffset is { } cOff ? HidBands(cOff, true) : new byte[h.BandsLength]);
                body.AddRange(drcAll);
                body.Add(0);
                cmd = SoundcoreProtocol.CmdSetEqHearId;
                break;
            }
            case SoundcoreEqWriteKind.A3040:
            {
                var left = (h.CustomOffset is { } cOff ? HidBands(cOff, false) : new byte[eq.Bands])[..eq.Bands];
                body.AddRange(genre);
                body.AddRange(eqBytes);
                body.AddRange(eqBytes);
                body.AddRange([0, 1, 0]);
                body.AddRange(HidBands(h.BandsOffset, false));
                body.AddRange(time);
                body.Add(kind);
                body.AddRange(left);
                body.AddRange(left);
                body.AddRange(drcBytes);
                body.AddRange(drcBytes);
                body.Add(0);
                cmd = SoundcoreProtocol.CmdSetEqHearId;
                break;
            }
            case SoundcoreEqWriteKind.A3062:
            {
                body.AddRange(genre);
                body.AddRange(eqAll);
                body.AddRange([0, 0, 0]);
                body.AddRange(HidBands(h.BandsOffset, false));
                body.AddRange(time);
                body.Add(kind);
                body.AddRange(h.CustomOffset is { } cOff ? HidBands(cOff, false) : new byte[h.BandsLength]);
                body.AddRange(eqAll);
                body.Add(0);
                cmd = SoundcoreProtocol.CmdSetEqHearId;
                break;
            }
            case SoundcoreEqWriteKind.A3947:
            {
                body.AddRange(genre);
                body.AddRange(eqAll);
                body.AddRange([0, 0, 0]);
                body.AddRange(HidBands(h.BandsOffset, false));
                body.AddRange(time);
                body.Add(kind);
                body.AddRange(h.CustomOffset is { } cOff ? HidBands(cOff, false) : new byte[h.BandsLength]);
                for (var start = 0; start < drcAll.Length; start += eq.Bands)
                {
                    var chunk = drcAll[start..Math.Min(drcAll.Length, start + eq.Bands)];
                    if (chunk.Length > 9) chunk[9] = 0;
                    body.AddRange(chunk);
                }
                body.Add(0);
                cmd = SoundcoreProtocol.CmdSetEqHearId;
                break;
            }
            case SoundcoreEqWriteKind.A3953:
            {
                var hidStatus = ReadRawByte("hidStatus");
                var init = hidStatus is { } st && st != 0xFF && st != 0xFE;
                body.AddRange(genre);
                body.AddRange(eqAll);
                body.AddRange(init ? new byte[] { 0, 0 } : new byte[] { 0xFF, 0xFF });
                body.Add(0);
                body.AddRange(HidBands(h.BandsOffset, true));
                body.AddRange(time);
                body.Add(kind);
                body.AddRange(h.CustomOffset is { } cOff ? HidBands(cOff, true) : new byte[h.BandsLength]);
                body.AddRange(drcAll);
                body.Add(0);
                cmd = SoundcoreProtocol.CmdSetEqHearId;
                break;
            }
            case SoundcoreEqWriteKind.A3954:
            {
                body.AddRange(genre);
                body.AddRange(eqAll);
                body.AddRange([0, 0, 0]);
                body.AddRange(HidBands(h.BandsOffset, false));
                body.AddRange(time);
                body.Add(kind);
                body.AddRange(h.CustomOffset is { } cOff ? HidBands(cOff, false) : new byte[h.BandsLength]);
                foreach (var b in eqAll)
                {
                    body.Add(b);
                    body.Add(0);
                }
                body.AddRange([0, 0]);
                cmd = SoundcoreProtocol.CmdSetEqHearId;
                break;
            }
            case SoundcoreEqWriteKind.D1402:
            {
                body.AddRange(genre);
                body.AddRange(eqAll);
                body.Add(ReadRawByte("eqByte") ?? 0);
                body.Add(age ?? 0);
                body.Add(0);
                body.AddRange(HidBands(h.BandsOffset, true));
                body.AddRange(time);
                body.Add(kind);
                body.AddRange(h.CustomOffset is { } cOff ? HidBands(cOff, true) : new byte[h.BandsLength]);
                body.AddRange(drcAll);
                body.Add(0);
                cmd = SoundcoreProtocol.CmdSetEqHearId;
                break;
            }
            default:
            {
                body.AddRange(eqAll);
                body.AddRange(drcAll);
                return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupEq, SoundcoreProtocol.CmdSetEqDrc, body.ToArray());
            }
        }

        return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupHearIdEq, cmd, body.ToArray());
    }

    private byte[] GetMutableModesBytes()
    {
        var len = Math.Max(4, _model.Modes.Length);
        var buf = new byte[len];
        if (_model.IsTlv && _tlvModes.Length > 0)
        {
            Array.Copy(_tlvModes, 0, buf, 0, Math.Min(len, _tlvModes.Length));
            return buf;
        }
        if (_offsets.TryGetValue("modes", out var pos) && pos.Offset + pos.Length <= _rawState.Length)
        {
            Array.Copy(_rawState, pos.Offset, buf, 0, Math.Min(len, pos.Length));
        }
        return buf;
    }

    private void ApplyModeInvariants(byte[] modesBytes)
    {
        if (_model.Modes.MirrorByteIndex is { } mi && mi < modesBytes.Length)
        {
            modesBytes[mi] = modesBytes[0];
        }
        if (_model.Modes.FixedByteIndex is { } fi && fi < modesBytes.Length)
        {
            modesBytes[fi] = _model.Modes.FixedByteValue;
        }
    }

    private void CommitModesBytes(byte[] modesBytes)
    {
        if (_model.IsTlv)
        {
            _tlvModes = (byte[])modesBytes.Clone();
        }
        else if (_offsets.TryGetValue("modes", out var pos) && pos.Offset + pos.Length <= _rawState.Length)
        {
            Array.Copy(modesBytes, 0, _rawState, pos.Offset, Math.Min(modesBytes.Length, pos.Length));
        }
        State = ApplyModesBytes(State, _model.Modes, modesBytes);
    }

    private static bool TryParseTlvRecords(byte[] payload, out Dictionary<byte, byte[]> records)
    {
        records = [];
        if (payload.Length < 4)
        {
            return false;
        }

        var i = 0;
        while (i + 1 < payload.Length)
        {
            var tag = payload[i];
            var len = payload[i + 1];
            var end = i + 2 + len;
            if (end > payload.Length)
            {
                break;
            }
            var val = new byte[len];
            Array.Copy(payload, i + 2, val, 0, len);
            records[tag] = val;
            i = end;
        }

        // Valid TLV state packets consume the entire body (or end cleanly with multiple known records).
        return records.Count >= 3 && i == payload.Length;
    }

    private SoundcoreState ParseTlvState(SoundcoreModelProfile model, Dictionary<byte, byte[]> records)
    {
        int? batLeft = null, batRight = null, batCase = null;
        bool chgLeft = false, chgRight = false, chgCase = false;

        if (records.TryGetValue(3, out var t3) && t3.Length >= 2)
        {
            chgLeft = (t3[0] & 0x01) != 0;
            if (t3[1] <= 100) batLeft = t3[1];
        }
        if (records.TryGetValue(4, out var t4) && t4.Length >= 2)
        {
            chgRight = (t4[0] & 0x01) != 0;
            if (t4[1] <= 100) batRight = t4[1];
        }
        if (records.TryGetValue(8, out var t8) && t8.Length >= 2)
        {
            chgCase = (t8[0] & 0x01) != 0;
            if (t8[1] <= 100) batCase = t8[1];
        }

        string? fw = null;
        if (records.TryGetValue(5, out var t5) && t5.Length >= 4)
        {
            fw = ReadAscii(t5, 0, t5.Length);
        }
        if (fw is null && records.TryGetValue(6, out var t6) && t6.Length >= 4)
        {
            fw = ReadAscii(t6, 0, t6.Length);
        }

        string? serial = null;
        if (records.TryGetValue(7, out var t7) && t7.Length >= 4)
        {
            serial = ReadAscii(t7, 0, t7.Length);
        }

        ushort? eqPresetId = null;
        if (records.TryGetValue(11, out var t11) && t11.Length >= 2)
        {
            eqPresetId = BinaryPrimitives.ReadUInt16LittleEndian(t11);
        }

        var eqBands = new short[8];
        var parsedFloatBands = false;
        if (records.TryGetValue(12, out var t12) && t12.Length >= 32)
        {
            var anyNonZero = false;
            for (var i = 0; i < 8; i++)
            {
                var f = BinaryPrimitives.ReadSingleLittleEndian(t12.AsSpan(i * 4, 4));
                if (float.IsFinite(f))
                {
                    var tenths = (short)Math.Round(Math.Clamp(f, -6f, 6f) * 10f);
                    eqBands[i] = tenths;
                    if (tenths != 0) anyNonZero = true;
                }
            }
            parsedFloatBands = anyNonZero || eqPresetId == SoundcoreProtocol.CustomEqPresetId;
        }

        if (!parsedFloatBands && eqPresetId is { } pid && pid != SoundcoreProtocol.CustomEqPresetId && model.Eq is { } eqSpec)
        {
            var resolved = SoundcoreEqPresets.ResolvePresetSet(eqSpec, fw);
            if (SoundcoreEqPresets.Find(resolved, pid) is { } visualPreset)
            {
                Array.Copy(visualPreset.Bands, eqBands, 8);
            }
        }

        bool? autoOffEnabled = null;
        int? autoOffIdx = null;
        if (records.TryGetValue(25, out var t25) && t25.Length >= 2)
        {
            autoOffEnabled = t25[0] != 0;
            autoOffIdx = Math.Clamp((int)t25[1], 0, 3);
        }

        bool? touchTone = null, lowBattery = null, inEarTone = null;
        if (records.TryGetValue(26, out var t26) && t26.Length >= 1)
        {
            touchTone = (t26[0] & (1 << SoundcoreProtocol.PromptBitTouchTone)) != 0;
            lowBattery = (t26[0] & (1 << SoundcoreProtocol.PromptBitLowBattery)) != 0;
            inEarTone = (t26[0] & (1 << SoundcoreProtocol.PromptBitInEarTone)) != 0;
        }

        bool? ldac = null, dual = null, wearing = null, easyChat = null, soundField = null, voicePickup = null;
        if (records.TryGetValue(27, out var t27) && t27.Length >= 1)
        {
            static bool? ReadBit(byte[] arr, int bitIndex)
            {
                var byteIdx = bitIndex / 8;
                var bit = bitIndex % 8;
                return byteIdx < arr.Length ? ((arr[byteIdx] >> bit) & 1) != 0 : null;
            }

            ldac = ReadBit(t27, SoundcoreProtocol.FuncBitLdac);
            dual = ReadBit(t27, SoundcoreProtocol.FuncBitDualConnection);
            wearing = ReadBit(t27, SoundcoreProtocol.FuncBitWearingDetection);
            easyChat = ReadBit(t27, SoundcoreProtocol.FuncBitEasyChat);
            soundField = ReadBit(t27, SoundcoreProtocol.FuncBitSoundField);
            voicePickup = ReadBit(t27, SoundcoreProtocol.FuncBitVoicePickup);
        }

        bool? volLimitEnabled = null;
        int? volLimitDb = null;
        if (records.TryGetValue(39, out var t39) && t39.Length >= 2 && t39[0] <= 1)
        {
            volLimitEnabled = t39[0] == 1;
            volLimitDb = Math.Clamp((int)t39[1], 75, 100) / 5 * 5;
        }

        if (records.TryGetValue(51, out var t51) && t51.Length >= 6)
        {
            _tlvHearIdState = t51[1];
            _tlvHearIdTime = BinaryPrimitives.ReadUInt32LittleEndian(t51.AsSpan(2, 4));
        }

        // Reassemble the 7-byte sound modes block from Tags 36 (3B), 37 (2B), and 38 (2B).
        var modes = new byte[7];
        if (records.TryGetValue(36, out var t36))
        {
            if (t36.Length > 0) modes[0] = t36[0];
            if (t36.Length > 1) modes[1] = t36[1];
            if (t36.Length > 2) modes[2] = t36[2];
        }
        if (records.TryGetValue(37, out var t37))
        {
            if (t37.Length > 0) modes[3] = t37[0];
            if (t37.Length > 1) modes[4] = t37[1];
        }
        if (records.TryGetValue(38, out var t38))
        {
            if (t38.Length > 0) modes[5] = t38[0];
            if (t38.Length > 1) modes[6] = t38[1];
        }
        _tlvModes = modes;

        var state = new SoundcoreState
        {
            Model = model,
            BatteryLeft = batLeft,
            BatteryRight = batRight,
            BatteryCase = batCase,
            IsChargingLeft = chgLeft,
            IsChargingRight = chgRight,
            IsChargingCase = chgCase,
            FirmwareVersion = fw,
            SerialNumber = serial,
            EqPresetId = eqPresetId,
            EqBands = eqBands,
            DualConnection = dual,
            WearingDetection = wearing,
            Ldac = ldac,
            EasyChat = easyChat,
            SoundField = soundField,
            VoicePickup = voicePickup,
            TouchTone = touchTone,
            LowBatteryPrompt = lowBattery,
            InEarTone = inEarTone,
            AutoPowerOffEnabled = autoOffEnabled,
            AutoPowerOffDurationIndex = autoOffIdx,
            VolumeLimitEnabled = volLimitEnabled,
            VolumeLimitDb = volLimitDb,
            FindDeviceActive = State.FindDeviceActive,
        };

        if (model.SupportsNoiseControl)
        {
            state = ApplyModesBytes(state, model.Modes, modes);
        }

        return state;
    }

    private static SoundcoreModelProfile? TryDetectModelFromStatePacket(byte[] payload)
    {
        // 1. Check TLV Tag 7 serial number first (Soundcore 5.0.35 TLV devices such as Liberty 5 Pro D1203 / D1204).
        if (TryParseTlvRecords(payload, out var records) && records.TryGetValue(7, out var t7) && t7.Length >= 4)
        {
            var tlvSerial = ReadAscii(t7, 0, t7.Length);
            if (tlvSerial is not null)
            {
                var tlvMatch = SoundcoreModels.FindBySerial(tlvSerial);
                if (tlvMatch is not null)
                {
                    return tlvMatch;
                }
            }
        }

        // 2. Fall back to classic fixed-offset serial matching.
        foreach (var candidate in SoundcoreModels.All)
        {
            if (candidate.IsTlv)
            {
                continue;
            }
            if (!TryBuildOffsets(candidate, payload, out var offsets))
            {
                continue;
            }
            if (!offsets.TryGetValue("serial", out var serPos) || serPos.Offset + serPos.Length > payload.Length)
            {
                continue;
            }
            var serial = ReadAscii(payload, serPos.Offset, serPos.Length);
            if (serial is null)
            {
                continue;
            }
            foreach (var prefix in candidate.SerialPrefixes)
            {
                if (serial.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }
        }
        return null;
    }

    private static bool TryBuildOffsets(
        SoundcoreModelProfile model,
        byte[] payload,
        out Dictionary<string, (int Offset, int Length)> offsets)
    {
        offsets = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        var cursor = 0;
        var gapBase = 18;
        foreach (var field in model.Fields)
        {
            var len = field.Length;
            if (len < 0)
            {
                len = Math.Max(0, gapBase - 18);
            }
            if (cursor + len > payload.Length)
            {
                if (field.Optional)
                {
                    break;
                }
                return false;
            }
            if (field.Key == "gapBase" && len >= 1)
            {
                gapBase = payload[cursor];
            }
            if (!string.IsNullOrEmpty(field.Key))
            {
                offsets[field.Key] = (cursor, len);
            }
            cursor += len;
        }
        return true;
    }

    private static Dictionary<string, (int Offset, int Length)> BuildBestEffortOffsets(
        SoundcoreModelProfile model,
        byte[] payload)
    {
        var offsets = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        var cursor = 0;
        var gapBase = 18;
        foreach (var field in model.Fields)
        {
            var len = field.Length < 0 ? Math.Max(0, gapBase - 18) : field.Length;
            if (cursor + len > payload.Length)
            {
                break;
            }
            if (field.Key == "gapBase" && len >= 1)
            {
                gapBase = payload[cursor];
            }
            if (!string.IsNullOrEmpty(field.Key))
            {
                offsets[field.Key] = (cursor, len);
            }
            cursor += len;
        }
        return offsets;
    }

    private static SoundcoreState ParseFullState(
        SoundcoreModelProfile model,
        byte[] payload,
        Dictionary<string, (int Offset, int Length)> offsets)
    {
        int? batSingle = null, batLeft = null, batRight = null, batCase = null;
        bool chgSingle = false, chgLeft = false, chgRight = false;

        if (offsets.TryGetValue("battery", out var batPos))
        {
            switch (model.BatteryKind)
            {
                case SoundcoreBatteryKind.Single when batPos.Length >= 2:
                    if (payload[batPos.Offset] != 0xFF) batSingle = model.BatteryScale.ToPercent(payload[batPos.Offset]);
                    chgSingle = payload[batPos.Offset + 1] == 1;
                    break;
                case SoundcoreBatteryKind.SingleLevel when batPos.Length >= 1:
                    if (payload[batPos.Offset] != 0xFF) batSingle = model.BatteryScale.ToPercent(payload[batPos.Offset]);
                    break;
                case SoundcoreBatteryKind.Dual when batPos.Length >= 4:
                    if (payload[batPos.Offset] != 0xFF) batLeft = model.BatteryScale.ToPercent(payload[batPos.Offset]);
                    if (payload[batPos.Offset + 1] != 0xFF) batRight = model.BatteryScale.ToPercent(payload[batPos.Offset + 1]);
                    chgLeft = payload[batPos.Offset + 2] == 1;
                    chgRight = payload[batPos.Offset + 3] == 1;
                    break;
            }
        }

        if (model.CaseScale is { } caseScale && offsets.TryGetValue("case", out var casePos) && casePos.Length >= 1)
        {
            var rawCase = payload[casePos.Offset];
            if (rawCase != 0xFF)
            {
                batCase = caseScale.ToPercent(rawCase);
            }
        }

        string? fw = null;
        if (offsets.TryGetValue("fw", out var fwPos) && fwPos.Length >= 5)
        {
            fw = ReadAscii(payload, fwPos.Offset, 5);
        }

        string? serial = null;
        if (offsets.TryGetValue("serial", out var serPos) && serPos.Length >= 16)
        {
            serial = ReadAscii(payload, serPos.Offset, 16);
        }

        ushort? eqPresetId = null;
        var eqBands = new short[8];
        if (offsets.TryGetValue("eq", out var eqPos) && eqPos.Length >= 10)
        {
            eqPresetId = (ushort)(payload[eqPos.Offset] | (payload[eqPos.Offset + 1] << 8));
            for (var i = 0; i < 8; i++)
            {
                eqBands[i] = SoundcoreProtocol.FromEqByte(payload[eqPos.Offset + 2 + i]);
            }
        }

        bool? ReadFlag(string key) => offsets.TryGetValue(key, out var p) && p.Length >= 1 && payload[p.Offset] != 0xFF
            ? payload[p.Offset] != 0
            : null;

        bool? autoOffEnabled = null;
        int? autoOffIdx = null;
        if (offsets.TryGetValue("autoOff", out var aoPos) && aoPos.Length >= 2 && payload[aoPos.Offset] <= 1)
        {
            autoOffEnabled = payload[aoPos.Offset] != 0;
            autoOffIdx = Math.Clamp((int)payload[aoPos.Offset + 1], 0, 3);
        }

        bool? volLimitEnabled = null;
        int? volLimitDb = null;
        if (offsets.TryGetValue("volumeLimit", out var vlPos) && vlPos.Length >= 2 && payload[vlPos.Offset] <= 1)
        {
            volLimitEnabled = payload[vlPos.Offset] == 1;
            volLimitDb = Math.Clamp((int)payload[vlPos.Offset + 1], 75, 100) / 5 * 5;
        }

        var state = new SoundcoreState
        {
            Model = model,
            BatterySingle = batSingle,
            BatteryLeft = batLeft,
            BatteryRight = batRight,
            BatteryCase = batCase,
            IsChargingSingle = chgSingle,
            IsChargingLeft = chgLeft,
            IsChargingRight = chgRight,
            FirmwareVersion = fw,
            SerialNumber = serial,
            EqPresetId = eqPresetId,
            EqBands = eqBands,
            GamingMode = ReadFlag("gaming"),
            DualConnection = ReadFlag("dual"),
            WearingDetection = ReadFlag("wearDetection"),
            TouchTone = ReadFlag("touchTone"),
            LowBatteryPrompt = ReadFlag("lowBattery"),
            InEarTone = ReadFlag("wearingTone"),
            AutoPowerOffEnabled = autoOffEnabled,
            AutoPowerOffDurationIndex = autoOffIdx,
            VolumeLimitEnabled = volLimitEnabled,
            VolumeLimitDb = volLimitDb,
        };

        if (model.SupportsNoiseControl && offsets.TryGetValue("modes", out var mPos))
        {
            var slice = payload[mPos.Offset..(mPos.Offset + mPos.Length)];
            state = ApplyModesBytes(state, model.Modes, slice);
        }

        return state;
    }

    private static SoundcoreState ApplyModesBytes(SoundcoreState state, SoundcoreModesSpec spec, byte[] bytes)
    {
        if (spec.Style == SoundcoreModeStyle.None || bytes.Length == 0)
        {
            return state;
        }

        var ambient = bytes[0] switch
        {
            0 => SoundcoreAmbientMode.NoiseCanceling,
            1 => SoundcoreAmbientMode.Transparency,
            _ => SoundcoreAmbientMode.Normal,
        };

        SoundcoreAncSubMode? sub = null;
        SoundcoreAncModeKind? kind = null;
        SoundcoreTransparencyMode? transMode = null;
        int? level = null;
        bool? wind = null;

        switch (spec.Style)
        {
            case SoundcoreModeStyle.V1AncSubModes when bytes.Length >= 2:
                sub = bytes[1] switch
                {
                    0 => SoundcoreAncSubMode.Transport,
                    1 => SoundcoreAncSubMode.Outdoor,
                    2 => SoundcoreAncSubMode.Indoor,
                    _ => SoundcoreAncSubMode.Transport,
                };
                break;

            case SoundcoreModeStyle.V2ManualAdaptive when bytes.Length >= 4:
                kind = bytes[3] == 1 ? SoundcoreAncModeKind.Adaptive : SoundcoreAncModeKind.Manual;
                var rawHi = (bytes[1] >> 4) & 0x0F;
                level = Math.Clamp(rawHi == 0 ? spec.MaxAncLevel : rawHi, 1, spec.MaxAncLevel);
                break;

            case SoundcoreModeStyle.V2LevelOnly when bytes.Length >= 2:
                var rawLvl = (bytes[1] >> 4) & 0x0F;
                level = Math.Clamp(rawLvl == 0 ? spec.MaxAncLevel : rawLvl, 1, spec.MaxAncLevel);
                break;

            case SoundcoreModeStyle.Slider10 when bytes.Length >= 2:
                level = Math.Clamp(6 - bytes[1], 1, spec.MaxAncLevel);
                break;

            case SoundcoreModeStyle.TlvA3956 when bytes.Length >= 4:
                kind = bytes[1] == 1 ? SoundcoreAncModeKind.Adaptive : SoundcoreAncModeKind.Manual;
                transMode = bytes[2] == 1 ? SoundcoreTransparencyMode.VocalMode : SoundcoreTransparencyMode.FullyTransparent;
                level = Math.Clamp(bytes[3] == 0 ? spec.MaxAncLevel : bytes[3], 1, spec.MaxAncLevel);
                break;
        }

        if (spec.HasWindNoise && spec.WindByteIndex < bytes.Length)
        {
            wind = spec.WindIsBit0
                ? (bytes[spec.WindByteIndex] & 1) != 0
                : bytes[spec.WindByteIndex] != 0;
        }

        return state with
        {
            AmbientMode = ambient,
            AncSubMode = sub,
            AncModeKind = kind,
            TransparencyMode = transMode,
            AncLevel = level,
            WindNoiseReduction = wind,
        };
    }

    private byte? ReadRawByte(string key) =>
        _offsets.TryGetValue(key, out var pos) && pos.Offset < _rawState.Length ? _rawState[pos.Offset] : null;

    private void WriteRawByte(string key, byte value)
    {
        if (_offsets.TryGetValue(key, out var pos) && pos.Offset < _rawState.Length)
        {
            _rawState[pos.Offset] = value;
        }
    }

    private static byte[] Repeat(byte[] src, int count)
    {
        if (count <= 1) return src;
        var res = new byte[src.Length * count];
        for (var i = 0; i < count; i++)
        {
            Array.Copy(src, 0, res, i * src.Length, src.Length);
        }
        return res;
    }

    private static string? ReadAscii(byte[] data, int offset, int length)
    {
        if (offset < 0 || offset + length > data.Length) return null;
        var sb = new StringBuilder(length);
        for (var i = 0; i < length; i++)
        {
            var b = data[offset + i];
            if (b == 0) break;
            if (b < 0x20 || b > 0x7E) return null;
            sb.Append((char)b);
        }
        var text = sb.ToString().Trim();
        return text.Length > 0 ? text : null;
    }
}
