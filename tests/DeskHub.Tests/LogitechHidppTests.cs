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
        private readonly Func<byte[], byte[]?> _responder;

        public FakeHidppChannel(Func<byte[], byte[]?> responder, bool supportsLong = true)
        {
            _responder = responder;
            SupportsLongReports = supportsLong;
        }

        public bool SupportsLongReports { get; }
        public List<byte[]> Sent { get; } = [];

        public void Write(byte[] report)
        {
            Sent.Add(report.ToArray());
            var reply = _responder(report);
            if (reply is not null)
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

        Assert.True(mouse.SetDpi(1600));
        Assert.Equal(1600, mouse.ReadCurrentDpi());

        Assert.True(mouse.SetPollingRate(4000));
        Assert.Equal(5, currentRateIdx); // 4000 Hz index = 5
    }

    [Fact]
    public void BatteryVoltageCurveEstimatesLiIonAndAaCells()
    {
        var liFull = HidppFeatures.ParseBatteryVoltage1001([0x10, 0x5A, 0x00]); // 4186 mV
        Assert.Equal(100, liFull?.Percent);
        Assert.False(liFull?.IsCharging);

        var aaHalf = HidppFeatures.ParseBatteryVoltage1001([0x05, 0x00, 0x00]); // 1280 mV
        Assert.Equal(50, aaHalf?.Percent);
    }

    [Fact]
    public void ModelMatchingAndCatalogIdsWork()
    {
        Assert.True(LogitechModels.IsReceiverPid(0xC547));
        Assert.True(LogitechModels.IsReceiverPid(0xC548));
        Assert.False(LogitechModels.IsReceiverPid(0xC094));

        var sl2 = LogitechModels.MatchByNameOrPid("PRO X SUPERLIGHT 2", 0xC54D);
        Assert.Equal("g-pro-x-superlight-2", sl2.ModelId);
        Assert.Equal("logi_superlight", sl2.BuiltInArtKey);

        var mx = LogitechModels.MatchByNameOrPid("MX Master 3S", 0xC548);
        Assert.Equal("mx-master-3s", mx.ModelId);
        Assert.Equal("logi_mxmaster", mx.BuiltInArtKey);

        Assert.Equal("logi:C547:01", DeviceCatalog.MakeLogitechId(0xC547, 1));
    }
}
