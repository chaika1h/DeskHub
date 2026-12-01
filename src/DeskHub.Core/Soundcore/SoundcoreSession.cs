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
    public string? FirmwareVersion { get; init; }
    public string? SerialNumber { get; init; }
    public SoundcoreAmbientMode? AmbientMode { get; init; }
    public SoundcoreAncSubMode? AncSubMode { get; init; }
    public SoundcoreAncModeKind? AncModeKind { get; init; }
    public int? AncLevel { get; init; }
    public bool? WindNoiseReduction { get; init; }
    public ushort? EqPresetId { get; init; }
    public short[] EqBands { get; init; } = new short[8];
    public bool? GamingMode { get; init; }
    public bool? DualConnection { get; init; }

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
    SoundcoreAmbientMode? ExternalAmbientChanged);

/// <summary>
/// Pure protocol state machine for one Soundcore device: parses <c>01 01</c> state packets &amp;
/// live pushes, keeps the raw state buffer so partial writes (<c>06 81</c>, <c>03 87</c>) preserve
/// untouched firmware bytes, and builds exact outbound wire frames.
/// </summary>
public sealed class SoundcoreSession
{
    private SoundcoreModelProfile _model;
    private byte[] _rawState = [];
    private Dictionary<string, (int Offset, int Length)> _offsets = new(StringComparer.Ordinal);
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
        if (_rawState.Length > 0 && TryBuildOffsets(model, _rawState, out var offsets))
        {
            _offsets = offsets;
            State = ParseFullState(_model, _rawState, _offsets);
        }
        else
        {
            _offsets.Clear();
            State = State with { Model = model };
        }
    }

    public void Reset()
    {
        _rawState = [];
        _offsets.Clear();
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

        // 01 11: Gaming mode push
        if (packet.Group == SoundcoreProtocol.GroupGeneral && packet.Command == SoundcoreProtocol.CmdGamingPush &&
            packet.Payload.Length >= 1)
        {
            var gaming = packet.Payload[0] != 0;
            WriteRawByte("gaming", packet.Payload[0]);
            State = State with { GamingMode = gaming };
            return new SoundcorePacketResult(true, false, null);
        }

        // 06 01: Live sound mode push (on-device button or phone app)
        if (packet.Group == SoundcoreProtocol.GroupSoundMode && packet.Command == 0x01 &&
            packet.Payload.Length >= 1)
        {
            var modesLen = _model.Modes.Length > 0 ? _model.Modes.Length : 4;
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

        return default;
    }

    private SoundcorePacketResult ApplyFullState(byte[] payload, SoundcoreAmbientMode? prevAmbient, bool hadState)
    {
        if (payload.Length < 4)
        {
            return default;
        }

        var autoDetected = false;

        // Try auto-detecting the exact model from the serial number inside the packet!
        var matched = TryDetectModelFromStatePacket(payload);
        if (matched is not null && !string.Equals(matched.ModelId, _model.ModelId, StringComparison.Ordinal))
        {
            _model = matched;
            autoDetected = true;
        }

        _rawState = (byte[])payload.Clone();
        if (!TryBuildOffsets(_model, _rawState, out var offsets))
        {
            // Packet shorter than full model table — still extract whatever prefix fields fit.
            offsets = BuildBestEffortOffsets(_model, _rawState);
        }

        _offsets = offsets;
        var parsed = ParseFullState(_model, _rawState, _offsets);
        _hasInitialState = true;

        var ext = hadState && parsed.AmbientMode is not null && parsed.AmbientMode != prevAmbient
            ? parsed.AmbientMode
            : null;
        State = parsed;
        return new SoundcorePacketResult(true, autoDetected, ext);
    }

    private SoundcorePacketResult ApplyBatteryPush(byte[] payload)
    {
        if (payload.Length == 0 || payload.Length > 4)
        {
            return default;
        }

        if (_model.IsEarbuds && payload.Length >= 2)
        {
            var left = _model.BatteryScale.ToPercent(payload[0]);
            var right = _model.BatteryScale.ToPercent(payload[1]);
            if (_offsets.TryGetValue("battery", out var pos) && pos.Offset + 1 < _rawState.Length)
            {
                _rawState[pos.Offset] = payload[0];
                _rawState[pos.Offset + 1] = payload[1];
            }
            State = State with { BatteryLeft = left, BatteryRight = right };
            return new SoundcorePacketResult(true, false, null);
        }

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
        if (payload.Length == 0 || payload.Length > 2)
        {
            return default;
        }

        if (_model.IsEarbuds && payload.Length == 2)
        {
            State = State with { IsChargingLeft = payload[0] == 1, IsChargingRight = payload[1] == 1 };
            return new SoundcorePacketResult(true, false, null);
        }

        State = State with { IsChargingSingle = payload[0] == 1 };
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
        if (modesBytes.Length > 3)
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

        if (_model.Modes.Style == SoundcoreModeStyle.Slider10)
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

        var preset = SoundcoreEqPresets.Find(eq.PresetSet, presetId);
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

        WriteRawByte("dual", (byte)(enabled ? 1 : 0));
        State = State with { DualConnection = enabled };
        return SoundcoreProtocol.Encode(SoundcoreProtocol.GroupDual, SoundcoreProtocol.CmdSetDual, [(byte)(enabled ? 1 : 0)]);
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
        if (_offsets.TryGetValue("modes", out var pos) && pos.Offset + pos.Length <= _rawState.Length)
        {
            Array.Copy(modesBytes, 0, _rawState, pos.Offset, Math.Min(modesBytes.Length, pos.Length));
        }
        State = ApplyModesBytes(State, _model.Modes, modesBytes);
    }

    private static SoundcoreModelProfile? TryDetectModelFromStatePacket(byte[] payload)
    {
        foreach (var candidate in SoundcoreModels.All)
        {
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
                    batSingle = model.BatteryScale.ToPercent(payload[batPos.Offset]);
                    chgSingle = payload[batPos.Offset + 1] == 1;
                    break;
                case SoundcoreBatteryKind.SingleLevel when batPos.Length >= 1:
                    batSingle = model.BatteryScale.ToPercent(payload[batPos.Offset]);
                    break;
                case SoundcoreBatteryKind.Dual when batPos.Length >= 4:
                    batLeft = model.BatteryScale.ToPercent(payload[batPos.Offset]);
                    batRight = model.BatteryScale.ToPercent(payload[batPos.Offset + 1]);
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

        bool? gaming = offsets.TryGetValue("gaming", out var gPos) && gPos.Length >= 1
            ? payload[gPos.Offset] != 0
            : null;
        bool? dual = offsets.TryGetValue("dual", out var dPos) && dPos.Length >= 1
            ? payload[dPos.Offset] != 0
            : null;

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
            GamingMode = gaming,
            DualConnection = dual,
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
