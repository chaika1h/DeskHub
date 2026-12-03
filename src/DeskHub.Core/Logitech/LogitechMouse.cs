using System.Text;

namespace DeskHub.Core.Logitech;

/// <summary>Result of probing one HID++ 2.0 device slot on a receiver or wired mouse.</summary>
public sealed record ProbedLogitechDevice(
    byte DeviceIndex,
    string Name,
    byte ProtocolMajor,
    byte ProtocolMinor,
    bool HasDpi,
    bool HasBattery);

/// <summary>
/// High-level Logitech HID++ 2.0 mouse controller with dynamic Root (0x0000) feature discovery.
/// Works identically over Lightspeed, Unifying, Logi Bolt receivers (slots 1..6) and direct USB (0xFF).
/// </summary>
public sealed class LogitechMouse : IDisposable
{
    private readonly Func<IHidppChannel?> _openChannel;
    private readonly byte _deviceIndex;
    private readonly Dictionary<ushort, byte> _featureMap = new();
    private IHidppChannel? _channel;
    private bool _featuresResolved;

    public LogitechMouse(Func<IHidppChannel?> openChannel, byte deviceIndex = HidppReport.DirectDeviceIndex)
    {
        _openChannel = openChannel;
        _deviceIndex = deviceIndex;
    }

    public byte DeviceIndex => _deviceIndex;
    public bool ReceiverPresent { get; private set; }
    public Action<string>? Log { get; set; }

    public void Reconnect()
    {
        _channel?.Dispose();
        _channel = null;
        _featureMap.Clear();
        _featuresResolved = false;
    }

    /// <summary>
    /// Probes either direct USB (0xFF) or receiver slots 1..6 on an open HID++ channel,
    /// returning every responsive HID++ 2.0 mouse (or device exposing DPI/battery).
    /// </summary>
    public static List<ProbedLogitechDevice> ProbeChannel(IHidppChannel channel, bool isReceiver)
    {
        var results = new List<ProbedLogitechDevice>();
        ReadOnlySpan<byte> indices = isReceiver
            ? [1, 2, 3, 4, 5, 6]
            : [HidppReport.DirectDeviceIndex, 1];

        foreach (var idx in indices)
        {
            var ping = SendRaw(channel, idx, featureIndex: 0x00, functionId: 0x01, [0x00, 0x00, 0x5A], timeoutMs: 180);
            if (ping is null || ping.Length < 7 || ping[6] != 0x5A)
            {
                continue;
            }

            var major = ping[4];
            var minor = ping[5];
            if (major < 2)
            {
                continue;
            }

            var nameIdx = ResolveFeatureRaw(channel, idx, HidppFeatures.DeviceName);
            var dpiIdx = ResolveFeatureRaw(channel, idx, HidppFeatures.AdjustableDpi);
            var batIdx = ResolveFeatureRaw(channel, idx, HidppFeatures.UnifiedBattery)
                ?? ResolveFeatureRaw(channel, idx, HidppFeatures.BatteryStatus)
                ?? ResolveFeatureRaw(channel, idx, HidppFeatures.BatteryVoltage);

            // On shared Unifying/Bolt receivers, skip keyboards/touchpads without mouse DPI unless no name suggests otherwise.
            var name = nameIdx is { } ni ? ReadDeviceNameRaw(channel, idx, ni) : string.Empty;
            if (isReceiver && dpiIdx is null && !LooksLikeMouseName(name))
            {
                continue;
            }

            results.Add(new ProbedLogitechDevice(
                idx,
                string.IsNullOrWhiteSpace(name) ? "Logitech Mouse" : name,
                major,
                minor,
                dpiIdx is not null,
                batIdx is not null));

            if (!isReceiver)
            {
                break;
            }
        }

        return results;
    }

    public LogitechSnapshot? ReadSnapshot()
    {
        if (!EnsureConnected())
        {
            return null;
        }

        var name = ReadDeviceName() ?? "Logitech Mouse";
        var battery = ReadBattery();
        var (curDpi, defDpi) = ReadCurrentDpiPair() ?? (0, 0);
        var dpiRange = ReadDpiRange();
        var (rateHz, supportedRates) = ReadPollingRateInfo();
        var onboardSupport = GetFeatureIndex(HidppFeatures.OnboardProfiles) is not null;
        var isOnboard = onboardSupport ? ReadIsOnboardMode() : null;

        return new LogitechSnapshot(
            DeviceName: name,
            DeviceIndex: _deviceIndex,
            Battery: battery,
            CurrentDpi: curDpi > 0 ? curDpi : null,
            DefaultDpi: defDpi > 0 ? defDpi : null,
            DpiRange: dpiRange,
            PollingRateHz: rateHz,
            SupportedPollingRatesHz: supportedRates,
            SupportsOnboardProfiles: onboardSupport,
            IsOnboardMode: isOnboard,
            HasBatteryFeature: HasBatteryFeature());
    }

    /// <summary>True when the mouse exposes any HID++ battery feature (wired-only mice such as the G102 don't).</summary>
    public bool HasBatteryFeature() =>
        GetFeatureIndex(HidppFeatures.UnifiedBattery) is not null ||
        GetFeatureIndex(HidppFeatures.BatteryStatus) is not null ||
        GetFeatureIndex(HidppFeatures.BatteryVoltage) is not null;

    public LogitechBatteryInfo? ReadBattery()
    {
        if (!EnsureConnected())
        {
            return null;
        }

        // Prefer 0x1004 UnifiedBattery (modern G Pro / Superlight / G502 X / MX Master 3S)
        if (GetFeatureIndex(HidppFeatures.UnifiedBattery) is { } unifiedIdx)
        {
            var resp = Request(unifiedIdx, functionId: 0x01, []);
            if (resp is not null && HidppFeatures.ParseUnifiedBattery1004(resp.AsSpan(4)) is { } info)
            {
                return info;
            }
        }

        // Next 0x1000 BatteryStatus
        if (GetFeatureIndex(HidppFeatures.BatteryStatus) is { } statusIdx)
        {
            var resp = Request(statusIdx, functionId: 0x00, []);
            if (resp is not null && HidppFeatures.ParseBatteryStatus1000(resp.AsSpan(4)) is { } info)
            {
                return info;
            }
        }

        // Finally 0x1001 BatteryVoltage (e.g. G305)
        if (GetFeatureIndex(HidppFeatures.BatteryVoltage) is { } voltIdx)
        {
            var resp = Request(voltIdx, functionId: 0x00, []);
            if (resp is not null && HidppFeatures.ParseBatteryVoltage1001(resp.AsSpan(4)) is { } info)
            {
                return info;
            }
        }

        return null;
    }

    public int? ReadCurrentDpi()
    {
        if (!EnsureConnected())
        {
            return null;
        }
        return ReadCurrentDpiPair()?.CurrentDpi;
    }

    public bool SetDpi(int dpi)
    {
        if (!EnsureConnected())
        {
            return false;
        }
        if (GetFeatureIndex(HidppFeatures.AdjustableDpi) is not { } dpiIdx)
        {
            return false;
        }

        var clamped = Math.Clamp(dpi, 50, 44000);
        var resp = Request(dpiIdx, functionId: 0x03, [0x00, (byte)(clamped >> 8), (byte)(clamped & 0xFF)]);
        return resp is not null;
    }

    public bool SetPollingRate(int hz)
    {
        if (!EnsureConnected())
        {
            return false;
        }

        if (GetFeatureIndex(HidppFeatures.ExtendedReportRate) is { } extIdx &&
            HidppFeatures.ExtendedRateHzToIndex8061(hz) is { } extRateIdx)
        {
            var resp = Request(extIdx, functionId: 0x03, [extRateIdx]);
            if (resp is not null)
            {
                return true;
            }
        }

        if (GetFeatureIndex(HidppFeatures.ReportRate) is { } rateIdx &&
            HidppFeatures.ReportRateHzToMs8060(hz) is { } ms)
        {
            var resp = Request(rateIdx, functionId: 0x02, [ms]);
            return resp is not null;
        }

        return false;
    }

    public bool SetHostMode(bool hostMode)
    {
        if (!EnsureConnected() || GetFeatureIndex(HidppFeatures.OnboardProfiles) is not { } idx)
        {
            return false;
        }
        // 1 = Onboard memory mode, 2 = Host mode
        var resp = Request(idx, functionId: 0x01, [hostMode ? (byte)2 : (byte)1]);
        return resp is not null;
    }

    private (int CurrentDpi, int DefaultDpi)? ReadCurrentDpiPair()
    {
        if (GetFeatureIndex(HidppFeatures.AdjustableDpi) is not { } dpiIdx)
        {
            return null;
        }
        var resp = Request(dpiIdx, functionId: 0x02, [0x00]);
        return resp is null ? null : HidppFeatures.ParseCurrentDpi2201(resp.AsSpan(4));
    }

    private LogitechDpiRange? ReadDpiRange()
    {
        if (GetFeatureIndex(HidppFeatures.AdjustableDpi) is not { } dpiIdx)
        {
            return null;
        }
        var resp = Request(dpiIdx, functionId: 0x01, [0x00]);
        return resp is null ? null : HidppFeatures.ParseDpiList2201(resp.AsSpan(4));
    }

    private (int? CurrentHz, IReadOnlyList<int> SupportedHz) ReadPollingRateInfo()
    {
        // Prefer 0x8061 ExtendedReportRate (supports up to 8000 Hz)
        if (GetFeatureIndex(HidppFeatures.ExtendedReportRate) is { } extIdx)
        {
            var capResp = Request(extIdx, functionId: 0x01, []);
            var curResp = Request(extIdx, functionId: 0x02, []);
            var supported = capResp is not null && capResp.Length >= 6
                ? HidppFeatures.ParseExtendedRateMask8061((byte)(capResp[4] | capResp[5]))
                : new List<int>();
            var current = curResp is not null && curResp.Length >= 5
                ? HidppFeatures.ExtendedRateIndexToHz8061(curResp[4])
                : null;
            if (current is not null || supported.Count > 0)
            {
                return (current, supported);
            }
        }

        // Standard 0x8060 ReportRate (125..1000 Hz)
        if (GetFeatureIndex(HidppFeatures.ReportRate) is { } rateIdx)
        {
            var listResp = Request(rateIdx, functionId: 0x00, []);
            var curResp = Request(rateIdx, functionId: 0x01, []);
            var supported = listResp is not null && listResp.Length >= 5
                ? HidppFeatures.ParseReportRateMask8060(listResp[4])
                : new List<int>();
            var current = curResp is not null && curResp.Length >= 5
                ? HidppFeatures.ReportRateMsToHz8060(curResp[4])
                : null;
            return (current, supported);
        }

        return (null, []);
    }

    private bool? ReadIsOnboardMode()
    {
        if (GetFeatureIndex(HidppFeatures.OnboardProfiles) is not { } idx)
        {
            return null;
        }
        var resp = Request(idx, functionId: 0x02, []);
        return resp is not null && resp.Length >= 5 ? resp[4] == 1 : null;
    }

    private string? ReadDeviceName()
    {
        if (_channel is null || GetFeatureIndex(HidppFeatures.DeviceName) is not { } nameIdx)
        {
            return null;
        }
        var name = ReadDeviceNameRaw(_channel, _deviceIndex, nameIdx);
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    private bool EnsureConnected()
    {
        if (_channel is null)
        {
            _channel = _openChannel();
            ReceiverPresent = _channel is not null;
            if (_channel is null)
            {
                return false;
            }
            _featureMap.Clear();
            _featuresResolved = false;
        }

        // Ping Root (0x0000) func 1 to verify the mouse is awake and responsive
        var ping = SendRaw(_channel, _deviceIndex, 0x00, 0x01, [0x00, 0x00, 0xA5], timeoutMs: 300);
        if (ping is null || ping.Length < 7 || ping[6] != 0xA5)
        {
            return false;
        }

        if (!_featuresResolved)
        {
            ResolveCoreFeatures();
            _featuresResolved = true;
        }
        return true;
    }

    private void ResolveCoreFeatures()
    {
        if (_channel is null) return;

        ReadOnlySpan<ushort> features =
        [
            HidppFeatures.DeviceName,
            HidppFeatures.UnifiedBattery,
            HidppFeatures.BatteryStatus,
            HidppFeatures.BatteryVoltage,
            HidppFeatures.AdjustableDpi,
            HidppFeatures.ExtendedReportRate,
            HidppFeatures.ReportRate,
            HidppFeatures.OnboardProfiles,
        ];

        foreach (var feat in features)
        {
            if (ResolveFeatureRaw(_channel, _deviceIndex, feat) is { } idx)
            {
                _featureMap[feat] = idx;
            }
        }
    }

    private byte? GetFeatureIndex(ushort featureId)
    {
        if (_featureMap.TryGetValue(featureId, out var idx))
        {
            return idx;
        }
        if (_channel is not null && ResolveFeatureRaw(_channel, _deviceIndex, featureId) is { } resolved)
        {
            _featureMap[featureId] = resolved;
            return resolved;
        }
        return null;
    }

    private byte[]? Request(byte featureIndex, byte functionId, ReadOnlySpan<byte> parameters, int timeoutMs = 450)
    {
        if (_channel is null)
        {
            return null;
        }
        return SendRaw(_channel, _deviceIndex, featureIndex, functionId, parameters, timeoutMs);
    }

    private static byte? ResolveFeatureRaw(IHidppChannel channel, byte deviceIndex, ushort featureId)
    {
        var resp = SendRaw(channel, deviceIndex, 0x00, 0x00, [(byte)(featureId >> 8), (byte)(featureId & 0xFF)], timeoutMs: 250);
        if (resp is not null && resp.Length >= 5 && resp[4] != 0)
        {
            return resp[4];
        }
        return null;
    }

    private static string ReadDeviceNameRaw(IHidppChannel channel, byte deviceIndex, byte nameFeatureIndex)
    {
        var countResp = SendRaw(channel, deviceIndex, nameFeatureIndex, 0x00, [], timeoutMs: 250);
        if (countResp is null || countResp.Length < 5)
        {
            return string.Empty;
        }
        var length = Math.Clamp((int)countResp[4], 0, 64);
        if (length == 0)
        {
            return string.Empty;
        }

        var bytes = new List<byte>(length);
        while (bytes.Count < length)
        {
            var chunkResp = SendRaw(channel, deviceIndex, nameFeatureIndex, 0x01, [(byte)bytes.Count], timeoutMs: 250);
            if (chunkResp is null || chunkResp.Length <= 4)
            {
                break;
            }
            var payloadLen = Math.Min(chunkResp.Length - 4, length - bytes.Count);
            if (payloadLen <= 0)
            {
                break;
            }
            for (var i = 0; i < payloadLen; i++)
            {
                var b = chunkResp[4 + i];
                if (b == 0) break;
                bytes.Add(b);
            }
        }

        return Encoding.UTF8.GetString(bytes.ToArray()).Trim();
    }

    private static byte[]? SendRaw(
        IHidppChannel channel,
        byte deviceIndex,
        byte featureIndex,
        byte functionId,
        ReadOnlySpan<byte> parameters,
        int timeoutMs)
    {
        var req = HidppReport.Build(deviceIndex, featureIndex, functionId, parameters, preferLong: channel.SupportsLongReports);
        try
        {
            channel.Write(req);
        }
        catch (IOException)
        {
            return null;
        }

        var deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            var remaining = (int)(deadline - Environment.TickCount64);
            if (remaining <= 0)
            {
                return null;
            }

            byte[]? resp;
            try
            {
                resp = channel.Read(remaining);
            }
            catch (IOException)
            {
                return null;
            }

            if (resp is null)
            {
                return null;
            }
            if (HidppReport.MatchesResponse(resp, deviceIndex, featureIndex, functionId))
            {
                return resp;
            }
            if (HidppReport.TryParseError(resp, deviceIndex, featureIndex, functionId, out _))
            {
                return null;
            }
            // Otherwise it's an unrelated HID++ notification (e.g. battery event); keep reading until deadline.
        }
    }

    private static bool LooksLikeMouseName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        return name.Contains("Mouse", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Master", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Anywhere", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Vertical", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("Superlight", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("G Pro", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("G30", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("G50", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("G70", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("G90", StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        _channel?.Dispose();
        _channel = null;
    }
}
