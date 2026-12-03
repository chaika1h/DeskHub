using System.Text;
using DeskHub.Core.Devices;
using DeskHub.Core.Logitech;
using Xunit;

namespace DeskHub.Tests;

public sealed class LogitechHidppTests
{
    private sealed class FakeHidppChannel : IHidppChannel
    {
        private readonly Queue<byte[]> _incoming = new();
        private readonly Func<byte[], IEnumerable<byte[]>> _responder;

        public FakeHidppChannel(Func<byte[], byte[]?> responder, bool supportsLong = true)
            : this(req => responder(req) is { } single ? [single] : [], supportsLong)
        {
        }

        public FakeHidppChannel(Func<byte[], IEnumerable<byte[]>> responder, bool supportsLong = true)
        {
            _responder = responder;
            SupportsLongReports = supportsLong;
        }

        public bool SupportsLongReports { get; }
        public List<byte[]> Sent { get; } = [];

        public void Write(byte[] report)
        {
            Sent.Add(report.ToArray());
            foreach (var reply in _responder(report))
            {
                _incoming.Enqueue(reply);
            }
        }

        public byte[]? Read(int timeoutMs) => _incoming.Count > 0 ? _incoming.Dequeue() : null;

        public void Dispose() { }
    }

    private static byte[] MakeLongReply(byte devIdx, byte featIdx, byte funcId, params byte[] payload)
    {
        var buf = new byte[HidppReport.LongLength];
        buf[0] = HidppReport.LongReportId;
        buf[1] = devIdx;
        buf[2] = featIdx;
        buf[3] = (byte)((funcId << 4) | HidppReport.SoftwareId);
        payload.CopyTo(buf, 4);
        return buf;
    }

    private static byte[] MakeShortReply(byte devIdx, byte featIdx, byte funcId, params byte[] payload)
    {
        var buf = new byte[HidppReport.ShortLength];
        buf[0] = HidppReport.ShortReportId;
        buf[1] = devIdx;
        buf[2] = featIdx;
        buf[3] = (byte)((funcId << 4) | HidppReport.SoftwareId);
        payload.CopyTo(buf, 4);
        return buf;
    }

    [Fact]
    public void ReportFramingBuildsShortAndLongReportsAndMatchesResponses()
    {
        var shortRep = HidppReport.Build(0x01, 0x02, 0x03, [0xAA, 0xBB], preferLong: false);
        Assert.Equal(HidppReport.ShortLength, shortRep.Length);
        Assert.Equal(HidppReport.ShortReportId, shortRep[0]);
        Assert.Equal(0x01, shortRep[1]);
        Assert.Equal(0x02, shortRep[2]);
        Assert.Equal((byte)((0x03 << 4) | HidppReport.SoftwareId), shortRep[3]);
        Assert.Equal(0xAA, shortRep[4]);
        Assert.Equal(0xBB, shortRep[5]);
        Assert.True(HidppReport.IsHidppReport(shortRep));
        Assert.True(HidppReport.MatchesResponse(shortRep, 0x01, 0x02, 0x03));
        Assert.False(HidppReport.MatchesResponse(shortRep, 0x02, 0x02, 0x03));
        Assert.False(HidppReport.MatchesResponse(shortRep, 0x01, 0x02, 0x04));

        // >3 parameter bytes automatically upgrades to a 20-byte long report even when preferLong=false
        var upgraded = HidppReport.Build(0xFF, 0x05, 0x01, [1, 2, 3, 4], preferLong: false);
        Assert.Equal(HidppReport.LongLength, upgraded.Length);
        Assert.Equal(HidppReport.LongReportId, upgraded[0]);

        // Rejects truncated or non-HID++ frames
        Assert.False(HidppReport.IsHidppReport([0x10, 0x01, 0x02]));
        Assert.False(HidppReport.IsHidppReport([0x01, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06]));
    }

    [Fact]
    public void ReportErrorParserRecognizesHidpp20AndHidpp10Errors()
    {
        // HID++ 2.0 error: [0x11, devIdx, 0xFF, featIdx, (func<<4)|swId, errCode, ...]
        var err20 = new byte[HidppReport.LongLength];
        err20[0] = HidppReport.LongReportId;
        err20[1] = 0x02;
        err20[2] = HidppReport.ErrorFeatureHidpp20;
        err20[3] = 0x04;
        err20[4] = (byte)((0x03 << 4) | HidppReport.SoftwareId);
        err20[5] = 0x05; // InvalidArgument

        Assert.True(HidppReport.TryParseError(err20, 0x02, 0x04, 0x03, out var code20));
        Assert.Equal(0x05, code20);
        Assert.False(HidppReport.TryParseError(err20, 0x01, 0x04, 0x03, out _));
        Assert.False(HidppReport.TryParseError(err20, 0x02, 0x04, 0x02, out _));

        // HID++ 1.0 error (device offline on receiver): [0x10, devIdx, 0x8F, subId, addr, errCode, 0]
        var err10 = new byte[] { 0x10, 0x03, 0x8F, 0x00, 0x1A, 0x09, 0x00 };
        Assert.True(HidppReport.TryParseError(err10, 0x03, 0x00, 0x01, out var code10));
        Assert.Equal(0x09, code10);
    }

    [Fact]
    public void DynamicFeatureDiscoveryReadsSnapshotAndWritesDpiAndPolling()
    {
        const byte slot = 1;
        const byte featName = 1;
        const byte featBat = 2;
        const byte featDpi = 3;
        const byte featExtRate = 4;
        const byte featOnboard = 5;

        var currentDpi = 800;
        byte currentRateIdx = 3; // 1000 Hz
        var nameBytes = Encoding.UTF8.GetBytes("PRO X SUPERLIGHT 2");

        var channel = new FakeHidppChannel(req =>
        {
            if (req[1] != slot) return null;
            var feat = req[2];
            var func = (byte)(req[3] >> 4);

            if (feat == 0x00 && func == 0x01) // Root.ping
                return MakeLongReply(slot, 0x00, 0x01, 4, 5, req[6]);

            if (feat == 0x00 && func == 0x00) // Root.getFeature
            {
                var id = (ushort)((req[4] << 8) | req[5]);
                byte idx = id switch
                {
                    HidppFeatures.DeviceName => featName,
                    HidppFeatures.UnifiedBattery => featBat,
                    HidppFeatures.AdjustableDpi => featDpi,
                    HidppFeatures.ExtendedReportRate => featExtRate,
                    HidppFeatures.OnboardProfiles => featOnboard,
                    _ => 0,
                };
                return MakeLongReply(slot, 0x00, 0x00, idx, 0, 0);
            }

            if (feat == featName && func == 0x00)
                return MakeLongReply(slot, featName, 0x00, (byte)nameBytes.Length);

            if (feat == featName && func == 0x01)
            {
                var offset = req[4];
                var chunk = nameBytes.Skip(offset).Take(16).ToArray();
                return MakeLongReply(slot, featName, 0x01, chunk);
            }

            if (feat == featBat && func == 0x01) // UnifiedBattery.get_status -> 82%, charging=1
                return MakeLongReply(slot, featBat, 0x01, 82, 0x04, 0x01, 0x01);

            if (feat == featDpi && func == 0x01) // getSensorDpiList -> range 100..32000 step 50
                return MakeLongReply(slot, featDpi, 0x01, 0x00, 0x00, 0x64, 0xE0, 0x32, 0x7D, 0x00);

            if (feat == featDpi && func == 0x02) // getSensorDpi
                return MakeLongReply(slot, featDpi, 0x02, 0x00, (byte)(currentDpi >> 8), (byte)(currentDpi & 0xFF), 0x03, 0x20);

            if (feat == featDpi && func == 0x03) // setSensorDpi
            {
                currentDpi = (req[5] << 8) | req[6];
                return MakeLongReply(slot, featDpi, 0x03, 0x00, req[5], req[6]);
            }

            if (feat == featExtRate && func == 0x01) // capabilities: 125..4000 Hz (bits 0..5 = 0x3F)
                return MakeLongReply(slot, featExtRate, 0x01, 0x3F, 0x3F);

            if (feat == featExtRate && func == 0x02)
                return MakeLongReply(slot, featExtRate, 0x02, currentRateIdx);

            if (feat == featExtRate && func == 0x03)
            {
                currentRateIdx = req[4];
                return MakeLongReply(slot, featExtRate, 0x03, currentRateIdx);
            }

            if (feat == featOnboard && func == 0x02) // host mode = 2
                return MakeLongReply(slot, featOnboard, 0x02, 2);

            return null;
        });

        using var mouse = new LogitechMouse(() => channel, slot);
        var snap = mouse.ReadSnapshot();

        Assert.NotNull(snap);
        Assert.Equal("PRO X SUPERLIGHT 2", snap!.DeviceName);
        Assert.Equal(82, snap.Battery?.Percent);
        Assert.True(snap.Battery?.IsCharging);
        Assert.Equal(800, snap.CurrentDpi);
        Assert.Equal(100, snap.DpiRange?.MinDpi);
        Assert.Equal(32000, snap.DpiRange?.MaxDpi);
        Assert.Equal(50, snap.DpiRange?.StepDpi);
        Assert.Equal(1000, snap.PollingRateHz);
        Assert.Contains(4000, snap.SupportedPollingRatesHz);
        Assert.False(snap.IsOnboardMode);
        Assert.True(snap.HasBatteryFeature);

        Assert.True(mouse.SetDpi(1600));
        Assert.Equal(1600, mouse.ReadCurrentDpi());

        Assert.True(mouse.SetPollingRate(4000));
        Assert.Equal(5, currentRateIdx); // 4000 Hz index = 5
    }

    [Fact]
    public void SkipsUnsolicitedNotificationsAndStopsOnHidpp20Error()
    {
        const byte slot = 1;
        const byte featDpi = 3;

        var channel = new FakeHidppChannel(req =>
        {
            var feat = req[2];
            var func = (byte)(req[3] >> 4);

            if (feat == 0x00 && func == 0x01)
            {
                // Prepend an unrelated battery event notification (swId = 0x00) before the real ping reply.
                var noise = new byte[HidppReport.LongLength];
                noise[0] = HidppReport.LongReportId;
                noise[1] = slot;
                noise[2] = 0x02;
                noise[3] = 0x00;
                return [noise, MakeLongReply(slot, 0x00, 0x01, 4, 5, req[6])];
            }

            if (feat == 0x00 && func == 0x00)
            {
                var id = (ushort)((req[4] << 8) | req[5]);
                return [MakeLongReply(slot, 0x00, 0x00, id == HidppFeatures.AdjustableDpi ? featDpi : (byte)0, 0, 0)];
            }

            if (feat == featDpi && func == 0x03)
            {
                // Device rejects DPI write with HID++ 2.0 error 0x02 (InvalidArgument)
                var err = new byte[HidppReport.LongLength];
                err[0] = HidppReport.LongReportId;
                err[1] = slot;
                err[2] = HidppReport.ErrorFeatureHidpp20;
                err[3] = featDpi;
                err[4] = (byte)((0x03 << 4) | HidppReport.SoftwareId);
                err[5] = 0x02;
                return [err];
            }

            return [];
        });

        using var mouse = new LogitechMouse(() => channel, slot);
        Assert.False(mouse.SetDpi(1200));
    }

    [Fact]
    public void ReadsMultiChunkDeviceNameOverMultiple16ByteFrames()
    {
        const byte slot = HidppReport.DirectDeviceIndex;
        const byte featName = 1;
        const string longName = "PRO X SUPERLIGHT 2 DEX Wireless";
        var nameBytes = Encoding.UTF8.GetBytes(longName);

        var channel = new FakeHidppChannel(req =>
        {
            var feat = req[2];
            var func = (byte)(req[3] >> 4);
            if (feat == 0x00 && func == 0x01)
                return MakeLongReply(slot, 0x00, 0x01, 4, 5, req[6]);
            if (feat == 0x00 && func == 0x00)
            {
                var id = (ushort)((req[4] << 8) | req[5]);
                return MakeLongReply(slot, 0x00, 0x00, id == HidppFeatures.DeviceName ? featName : (byte)0, 0, 0);
            }
            if (feat == featName && func == 0x00)
                return MakeLongReply(slot, featName, 0x00, (byte)nameBytes.Length);
            if (feat == featName && func == 0x01)
                return MakeLongReply(slot, featName, 0x01, nameBytes.Skip(req[4]).Take(16).ToArray());
            return null;
        });

        using var mouse = new LogitechMouse(() => channel, slot);
        var snap = mouse.ReadSnapshot();

        Assert.NotNull(snap);
        Assert.Equal(longName, snap!.DeviceName);
    }

    [Fact]
    public void BatteryStatus1000AndUnifiedBattery1004DecodeExactAndCoarseLevels()
    {
        // 0x1000 BatteryStatus
        var statusDischarging = HidppFeatures.ParseBatteryStatus1000([65, 50, 0]);
        Assert.Equal(65, statusDischarging?.Percent);
        Assert.False(statusDischarging?.IsCharging);

        var statusCharging = HidppFeatures.ParseBatteryStatus1000([90, 80, 1]);
        Assert.Equal(90, statusCharging?.Percent);
        Assert.True(statusCharging?.IsCharging);

        Assert.Null(HidppFeatures.ParseBatteryStatus1000([105, 0, 0])); // out of range
        Assert.Null(HidppFeatures.ParseBatteryStatus1000([50, 0])); // truncated

        // 0x1004 UnifiedBattery exact SoC + coarse level fallback when SoC=0
        var exact = HidppFeatures.ParseUnifiedBattery1004([74, 0x04, 0x00, 0x00]);
        Assert.Equal(74, exact?.Percent);
        Assert.False(exact?.IsCharging);

        Assert.Equal(95, HidppFeatures.ParseUnifiedBattery1004([0, 0x08, 0x02])?.Percent);
        Assert.True(HidppFeatures.ParseUnifiedBattery1004([0, 0x08, 0x02])?.IsCharging);
        Assert.Equal(60, HidppFeatures.ParseUnifiedBattery1004([0, 0x04, 0x00])?.Percent);
        Assert.Equal(20, HidppFeatures.ParseUnifiedBattery1004([0, 0x02, 0x00])?.Percent);
        Assert.Equal(5, HidppFeatures.ParseUnifiedBattery1004([0, 0x01, 0x00])?.Percent);
        Assert.Null(HidppFeatures.ParseUnifiedBattery1004([0, 0x00, 0x00]));
    }

    [Fact]
    public void BatteryVoltageCurveEstimatesLiIonAndAaCells()
    {
        var liFull = HidppFeatures.ParseBatteryVoltage1001([0x10, 0x5A, 0x00]); // 4186 mV
        Assert.Equal(100, liFull?.Percent);
        Assert.False(liFull?.IsCharging);
        Assert.Equal(4186, liFull?.Millivolts);

        var liCharging = HidppFeatures.ParseBatteryVoltage1001([0x0F, 0x52, 0x81]); // 3922 mV, charging flag set
        Assert.Equal(70, liCharging?.Percent);
        Assert.True(liCharging?.IsCharging);

        var aaHalf = HidppFeatures.ParseBatteryVoltage1001([0x05, 0x00, 0x00]); // 1280 mV
        Assert.Equal(50, aaHalf?.Percent);

        // Rejects implausible millivolt readings
        Assert.Null(HidppFeatures.ParseBatteryVoltage1001([0x01, 0x00, 0x00])); // 256 mV
        Assert.Null(HidppFeatures.ParseBatteryVoltage1001([0x20, 0x00, 0x00])); // 8192 mV
    }

    [Fact]
    public void BatteryFallbackChainUses1000And1001WhenUnifiedBatteryMissing()
    {
        const byte slot = 2;
        const byte featVolt = 4;

        var channel = new FakeHidppChannel(req =>
        {
            var feat = req[2];
            var func = (byte)(req[3] >> 4);
            if (feat == 0x00 && func == 0x01)
                return MakeLongReply(slot, 0x00, 0x01, 4, 2, req[6]);
            if (feat == 0x00 && func == 0x00)
            {
                var id = (ushort)((req[4] << 8) | req[5]);
                return MakeLongReply(slot, 0x00, 0x00, id == HidppFeatures.BatteryVoltage ? featVolt : (byte)0, 0, 0);
            }
            if (feat == featVolt && func == 0x00)
                return MakeLongReply(slot, featVolt, 0x00, 0x05, 0x46, 0x00); // 1350 mV -> 70% AA (e.g. G305)
            return null;
        });

        using var mouse = new LogitechMouse(() => channel, slot);
        var bat = mouse.ReadBattery();

        Assert.NotNull(bat);
        Assert.Equal(70, bat!.Percent);
        Assert.Equal(1350, bat.Millivolts);
        Assert.False(bat.IsCharging);
    }

    [Fact]
    public void AdjustableDpiParsesRangeAndDiscreteListsAndClampsWrites()
    {
        // Range encoding: [sensorIdx=0, min=100 (0x0064), step=50 (0xE032), max=25600 (0x6400)]
        var range = HidppFeatures.ParseDpiList2201([0x00, 0x00, 0x64, 0xE0, 0x32, 0x64, 0x00, 0x00, 0x00]);
        Assert.Equal(100, range.MinDpi);
        Assert.Equal(25600, range.MaxDpi);
        Assert.Equal(50, range.StepDpi);
        Assert.Empty(range.DiscreteValues);
        Assert.Equal(850, range.Clamp(837));
        Assert.Equal(100, range.Clamp(10));
        Assert.Equal(25600, range.Clamp(99999));

        // Discrete list encoding: [sensorIdx=0, 400, 800, 1600, 3200]
        var discrete = HidppFeatures.ParseDpiList2201([0x00, 0x01, 0x90, 0x03, 0x20, 0x06, 0x40, 0x0C, 0x80]);
        Assert.Equal([400, 800, 1600, 3200], discrete.DiscreteValues);
        Assert.Equal(1600, discrete.Clamp(1500));

        // Empty list falls back to 100..25600 step 50
        var fallback = HidppFeatures.ParseDpiList2201([0x00, 0x00, 0x00]);
        Assert.Equal(100, fallback.MinDpi);
        Assert.Equal(25600, fallback.MaxDpi);

        // SetDpi clamps wire value to [50, 44000]
        int writtenDpi = 0;
        var channel = new FakeHidppChannel(req =>
        {
            var feat = req[2];
            var func = (byte)(req[3] >> 4);
            if (feat == 0x00 && func == 0x01) return MakeLongReply(1, 0, 1, 4, 5, req[6]);
            if (feat == 0x00 && func == 0x00)
            {
                var id = (ushort)((req[4] << 8) | req[5]);
                return MakeLongReply(1, 0, 0, id == HidppFeatures.AdjustableDpi ? (byte)3 : (byte)0, 0, 0);
            }
            if (feat == 3 && func == 0x03)
            {
                writtenDpi = (req[5] << 8) | req[6];
                return MakeLongReply(1, 3, 3, 0, req[5], req[6]);
            }
            return null;
        });

        using var mouse = new LogitechMouse(() => channel, 1);
        Assert.True(mouse.SetDpi(10));
        Assert.Equal(50, writtenDpi);
        Assert.True(mouse.SetDpi(60000));
        Assert.Equal(44000, writtenDpi);
    }

    [Fact]
    public void ReportRate8060AndExtended8061DecodeMasksAndFallbackWrite()
    {
        // 0x8060 bitmask: 0x8B = 125 (0x80) | 250 (0x08) | 500 (0x02) | 1000 (0x01)
        Assert.Equal([125, 250, 500, 1000], HidppFeatures.ParseReportRateMask8060(0x8B));
        Assert.Equal(1000, HidppFeatures.ReportRateMsToHz8060(1));
        Assert.Equal((byte)2, HidppFeatures.ReportRateHzToMs8060(500));
        Assert.Null(HidppFeatures.ReportRateHzToMs8060(4000));

        // 0x8061 bitmask: 0x7F = bits 0..6 (125..8000 Hz)
        Assert.Equal([125, 250, 500, 1000, 2000, 4000, 8000], HidppFeatures.ParseExtendedRateMask8061(0x7F));
        Assert.Equal((byte)6, HidppFeatures.ExtendedRateHzToIndex8061(8000));

        // Mouse with only legacy 0x8060 ReportRate reads & writes polling rate cleanly
        byte currentMs = 2; // 500 Hz
        var channel = new FakeHidppChannel(req =>
        {
            var feat = req[2];
            var func = (byte)(req[3] >> 4);
            if (feat == 0x00 && func == 0x01) return MakeLongReply(1, 0, 1, 4, 2, req[6]);
            if (feat == 0x00 && func == 0x00)
            {
                var id = (ushort)((req[4] << 8) | req[5]);
                return MakeLongReply(1, 0, 0, id == HidppFeatures.ReportRate ? (byte)5 : (byte)0, 0, 0);
            }
            if (feat == 5 && func == 0x00) return MakeLongReply(1, 5, 0, 0x8B);
            if (feat == 5 && func == 0x01) return MakeLongReply(1, 5, 1, currentMs);
            if (feat == 5 && func == 0x02)
            {
                currentMs = req[4];
                return MakeLongReply(1, 5, 2, currentMs);
            }
            return null;
        });

        using var mouse = new LogitechMouse(() => channel, 1);
        var snap = mouse.ReadSnapshot();
        Assert.Equal(500, snap?.PollingRateHz);
        Assert.Equal([125, 250, 500, 1000], snap?.SupportedPollingRatesHz);

        Assert.True(mouse.SetPollingRate(1000));
        Assert.Equal(1, currentMs);
        Assert.False(mouse.SetPollingRate(8000)); // unsupported by 0x8060
    }

    [Fact]
    public void ProbeChannelEnumeratesReceiverSlotsAndFiltersOutKeyboardsAndHidpp10()
    {
        var kbdName = Encoding.UTF8.GetBytes("MX Keys");
        var mouseName = Encoding.UTF8.GetBytes("G502 X LIGHTSPEED");

        var channel = new FakeHidppChannel(req =>
        {
            var dev = req[1];
            var feat = req[2];
            var func = (byte)(req[3] >> 4);

            // Slot 1: old HID++ 1.0 device (major = 1) -> must be skipped
            if (dev == 1 && feat == 0x00 && func == 0x01)
                return MakeShortReply(1, 0x00, 0x01, 1, 0, req[6]);

            // Slot 2: HID++ 2.0 keyboard (no DPI feature, name "MX Keys") -> must be skipped
            if (dev == 2)
            {
                if (feat == 0x00 && func == 0x01) return MakeLongReply(2, 0, 1, 4, 5, req[6]);
                if (feat == 0x00 && func == 0x00)
                {
                    var id = (ushort)((req[4] << 8) | req[5]);
                    return MakeLongReply(2, 0, 0, id == HidppFeatures.DeviceName ? (byte)1 : (byte)0, 0, 0);
                }
                if (feat == 1 && func == 0x00) return MakeLongReply(2, 1, 0, (byte)kbdName.Length);
                if (feat == 1 && func == 0x01) return MakeLongReply(2, 1, 1, kbdName);
            }

            // Slot 3: HID++ 2.0 mouse (has DPI + UnifiedBattery) -> must be returned
            if (dev == 3)
            {
                if (feat == 0x00 && func == 0x01) return MakeLongReply(3, 0, 1, 4, 5, req[6]);
                if (feat == 0x00 && func == 0x00)
                {
                    var id = (ushort)((req[4] << 8) | req[5]);
                    byte idx = id switch
                    {
                        HidppFeatures.DeviceName => 1,
                        HidppFeatures.AdjustableDpi => 2,
                        HidppFeatures.UnifiedBattery => 3,
                        _ => 0,
                    };
                    return MakeLongReply(3, 0, 0, idx, 0, 0);
                }
                if (feat == 1 && func == 0x00) return MakeLongReply(3, 1, 0, (byte)mouseName.Length);
                if (feat == 1 && func == 0x01)
                    return MakeLongReply(3, 1, 1, mouseName.Skip(req[4]).Take(16).ToArray());
            }

            return null;
        });

        var found = LogitechMouse.ProbeChannel(channel, isReceiver: true);
        var probed = Assert.Single(found);
        Assert.Equal((byte)3, probed.DeviceIndex);
        Assert.Equal("G502 X LIGHTSPEED", probed.Name);
        Assert.True(probed.HasDpi);
        Assert.True(probed.HasBattery);
    }

    [Fact]
    public void OnboardProfilesSwitchesBetweenHostAndOnboardMode()
    {
        byte mode = 1; // 1 = onboard, 2 = host
        var channel = new FakeHidppChannel(req =>
        {
            var feat = req[2];
            var func = (byte)(req[3] >> 4);
            if (feat == 0x00 && func == 0x01) return MakeLongReply(1, 0, 1, 4, 5, req[6]);
            if (feat == 0x00 && func == 0x00)
            {
                var id = (ushort)((req[4] << 8) | req[5]);
                return MakeLongReply(1, 0, 0, id == HidppFeatures.OnboardProfiles ? (byte)6 : (byte)0, 0, 0);
            }
            if (feat == 6 && func == 0x01)
            {
                mode = req[4];
                return MakeLongReply(1, 6, 1, mode);
            }
            if (feat == 6 && func == 0x02) return MakeLongReply(1, 6, 2, mode);
            return null;
        });

        using var mouse = new LogitechMouse(() => channel, 1);
        Assert.True(mouse.SetHostMode(true));
        Assert.Equal((byte)2, mode);
        Assert.False(mouse.ReadSnapshot()?.IsOnboardMode);

        Assert.True(mouse.SetHostMode(false));
        Assert.Equal((byte)1, mode);
        Assert.True(mouse.ReadSnapshot()?.IsOnboardMode);
    }

    [Fact]
    public void ModelMatchingReceiverPidsAndExperimentalFlagsWork()
    {
        Assert.Equal(13, LogitechModels.ReceiverPids.Count);
        Assert.True(LogitechModels.IsReceiverPid(0xC52B)); // Unifying
        Assert.True(LogitechModels.IsReceiverPid(0xC547)); // Lightspeed
        Assert.True(LogitechModels.IsReceiverPid(0xC548)); // Logi Bolt
        Assert.True(LogitechModels.IsReceiverPid(0xC54E)); // Lightspeed 8K
        Assert.False(LogitechModels.IsReceiverPid(0xC094)); // Wired Superlight

        var sl2 = LogitechModels.MatchByNameOrPid("PRO X SUPERLIGHT 2", 0xC54D);
        Assert.Equal("g-pro-x-superlight-2", sl2.ModelId);
        Assert.Equal("logi_superlight", sl2.BuiltInArtKey);

        var dex = LogitechModels.MatchByNameOrPid("PRO X SUPERLIGHT 2 DEX", 0xC550);
        Assert.Equal("g-pro-x-superlight-2-dex", dex.ModelId);

        var wiredFallback = LogitechModels.MatchByNameOrPid(null, 0xC094);
        Assert.Equal("g-pro-x-superlight", wiredFallback.ModelId);

        var mx = LogitechModels.MatchByNameOrPid("MX Master 3S", 0xC548);
        Assert.Equal("mx-master-3s", mx.ModelId);
        Assert.Equal("logi_mxmaster", mx.BuiltInArtKey);

        Assert.Equal("logi:C547:01", DeviceCatalog.MakeLogitechId(0xC547, 1));
        Assert.All(LogitechModels.Models, m => Assert.False(m.IsVerified));
    }

    [Theory]
    [InlineData("G102 LIGHTSYNC Gaming Mouse")]
    [InlineData("G102 Prodigy Gaming Mouse")]
    [InlineData("G203 LIGHTSYNC Gaming Mouse")]
    [InlineData("G203 Prodigy Gaming Mouse")]
    [InlineData("G103 Gaming Mouse")]
    public void G102_and_G203_match_by_name_as_one_wired_model(string name)
    {
        var spec = LogitechModels.MatchByNameOrPid(name, 0x0000);

        Assert.Equal("g102-g203", spec.ModelId);
        Assert.True(spec.IsWiredOnly);
        Assert.Equal(1000, spec.MaxPollingHz);
        Assert.False(spec.IsVerified);
    }

    [Theory]
    [InlineData((ushort)0xC084)]
    [InlineData((ushort)0xC092)]
    [InlineData((ushort)0xC09D)]
    public void G102_and_G203_usb_ids_match_when_the_name_is_unknown(ushort pid)
    {
        Assert.Equal("g102-g203", LogitechModels.MatchByNameOrPid(null, pid).ModelId);
    }

    [Fact]
    public void Device_name_wins_over_the_usb_id_table()
    {
        // 0xC09D is listed for G102 / G203; a mouse that reports itself as the DEX is still the DEX.
        Assert.Equal("g-pro-x-superlight-2-dex", LogitechModels.MatchByNameOrPid("PRO X SUPERLIGHT 2 DEX", 0xC09D).ModelId);
    }

    [Fact]
    public void Every_wired_usb_id_points_at_a_catalog_model_and_none_at_the_wireless_only_g305()
    {
        foreach (var (pid, modelId) in LogitechModels.WiredMousePids)
        {
            Assert.True(
                LogitechModels.Models.Any(m => m.ModelId == modelId),
                $"Wired PID {pid:X4} maps to unknown model '{modelId}'");
        }

        // The G305 is wireless-only (receiver); it has no USB-cable product ID.
        Assert.DoesNotContain(LogitechModels.WiredMousePids, kv => kv.Key >= 0xC000 && kv.Value == "g305-lightspeed");
    }

    [Fact]
    public void Wired_mouse_without_battery_features_reports_no_battery()
    {
        const byte direct = HidppReport.DirectDeviceIndex;
        const byte featName = 1;
        const byte featDpi = 2;
        var nameBytes = Encoding.UTF8.GetBytes("G102 LIGHTSYNC Gaming Mouse");

        var channel = new FakeHidppChannel(req =>
        {
            if (req[1] != direct) return null;
            var feat = req[2];
            var func = (byte)(req[3] >> 4);

            if (feat == 0x00 && func == 0x01) // Root.ping
                return MakeLongReply(direct, 0x00, 0x01, 4, 2, req[6]);

            if (feat == 0x00 && func == 0x00) // Root.getFeature: name and DPI only, no battery features
            {
                var id = (ushort)((req[4] << 8) | req[5]);
                byte idx = id switch
                {
                    HidppFeatures.DeviceName => featName,
                    HidppFeatures.AdjustableDpi => featDpi,
                    _ => 0,
                };
                return MakeLongReply(direct, 0x00, 0x00, idx, 0, 0);
            }

            if (feat == featName && func == 0x00)
                return MakeLongReply(direct, featName, 0x00, (byte)nameBytes.Length);

            if (feat == featName && func == 0x01)
                return MakeLongReply(direct, featName, 0x01, nameBytes.Skip(req[4]).Take(16).ToArray());

            if (feat == featDpi && func == 0x01) // getSensorDpiList -> range 200..8000 step 50
                return MakeLongReply(direct, featDpi, 0x01, 0x00, 0x00, 0xC8, 0xE0, 0x32, 0x1F, 0x40);

            if (feat == featDpi && func == 0x02) // getSensorDpi -> 800
                return MakeLongReply(direct, featDpi, 0x02, 0x00, 0x03, 0x20, 0x03, 0x20);

            return null;
        });

        using var mouse = new LogitechMouse(() => channel);
        var snap = mouse.ReadSnapshot();

        Assert.NotNull(snap);
        Assert.Equal("G102 LIGHTSYNC Gaming Mouse", snap!.DeviceName);
        Assert.False(snap.HasBatteryFeature);
        Assert.Null(snap.Battery);
        Assert.Equal(800, snap.CurrentDpi);
        Assert.Equal(8000, snap.DpiRange?.MaxDpi);
        Assert.Equal("g102-g203", LogitechModels.MatchByNameOrPid(snap.DeviceName, 0xC092).ModelId);
    }
}
