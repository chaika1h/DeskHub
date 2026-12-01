using DeskHub.Core.Devices;
using DeskHub.Core.Razer;

namespace DeskHub.Tests;

public sealed class DeviceCapabilitiesTests
{
    [Fact]
    public void BatteryReading_evaluates_single_cell_low_battery_and_respects_charging()
    {
        var lowDischarging = new BatteryReading(PrimaryPercent: 15, IsChargingPrimary: false);
        Assert.True(lowDischarging.IsLowBattery(threshold: 20, connected: true));
        Assert.False(lowDischarging.IsLowBattery(threshold: 10, connected: true));

        var lowCharging = new BatteryReading(PrimaryPercent: 10, IsChargingPrimary: true);
        Assert.False(lowCharging.IsLowBattery(threshold: 20, connected: true));

        var staleLow = new BatteryReading(PrimaryPercent: 8, IsChargingPrimary: false, IsStale: true);
        Assert.True(staleLow.IsLowBattery(threshold: 10, connected: false));

        Assert.False(BatteryReading.Empty.IsLowBattery(threshold: 20, connected: true));
    }

    [Fact]
    public void BatteryReading_evaluates_dual_bud_low_battery_independently_per_earbud()
    {
        // Left is low & discharging, right is healthy -> low battery triggers
        var leftLow = new BatteryReading(
            PrimaryPercent: 12,
            IsDualBud: true,
            LeftPercent: 12,
            RightPercent: 85,
            CasePercent: 60,
            IsChargingLeft: false,
            IsChargingRight: false);
        Assert.True(leftLow.IsLowBattery(threshold: 15, connected: true));
        Assert.False(leftLow.IsLowBattery(threshold: 15, connected: false)); // disconnected earbuds don't trigger alert

        // Left is low but charging in case, right is healthy -> does NOT trigger alert
        var leftCharging = leftLow with { IsChargingLeft = true };
        Assert.False(leftCharging.IsLowBattery(threshold: 15, connected: true));

        // Right is low & discharging while left is charging -> triggers alert
        var rightLow = new BatteryReading(
            PrimaryPercent: 10,
            IsDualBud: true,
            LeftPercent: 10,
            RightPercent: 14,
            IsChargingLeft: true,
            IsChargingRight: false);
        Assert.True(rightLow.IsLowBattery(threshold: 15, connected: true));
    }

    [Fact]
    public async Task Capability_contracts_support_lossless_snapshot_and_restore_roundtrip()
    {
        var anc = new FakeAncDevice();
        var snap = anc.CaptureAncSnapshot();
        var changed = await anc.SetModeAsync(NoiseControlMode.Anc);
        Assert.Equal(NoiseControlMode.Anc, changed?.Mode);
        Assert.Equal(NoiseControlMode.Anc, anc.CurrentMode);

        await anc.RestoreAncSnapshotAsync(snap);
        Assert.Equal(NoiseControlMode.Ambient, anc.CurrentMode);

        var dpi = new FakeDpiDevice();
        var dpiSnap = dpi.CaptureDpiSnapshot();
        Assert.True(await dpi.SetDpiDirectAsync(3200));
        Assert.True(await dpi.SetPollingRateAsync(4000));
        Assert.Equal(4000, dpi.GetQuickDpiInfo().PollingHz);

        await dpi.RestoreDpiSnapshotAsync(dpiSnap);
        Assert.Equal(800, dpi.CurrentDpi);
        Assert.Equal(1000, dpi.GetQuickDpiInfo().PollingHz);
    }

    private sealed class FakeAncDevice : IAncControl
    {
        public bool SupportsNoiseControl => true;
        public NoiseControlMode? CurrentMode { get; private set; } = NoiseControlMode.Ambient;
        public string AmbientLabelKey => "AncTransparency";
        public string OsdGlyph => "\uE7F6";
        public event EventHandler<NoiseControlChange>? ExternalModeChanged { add { } remove { } }

        public IReadOnlyList<AncMenuOption> GetMenuOptions() =>
            [new("anc", "ANC", CurrentMode == NoiseControlMode.Anc)];

        public Task<NoiseControlChange?> CycleModeAsync() => SetModeAsync(NoiseControlMode.Anc);

        public Task<NoiseControlChange?> SetModeAsync(NoiseControlMode mode, bool fromUserUi = true)
        {
            CurrentMode = mode;
            return Task.FromResult<NoiseControlChange?>(new(mode, mode.ToString(), OsdGlyph));
        }

        public Task<NoiseControlChange?> SelectMenuOptionAsync(string optionId) => SetModeAsync(NoiseControlMode.Anc);
        public object? CaptureAncSnapshot() => CurrentMode;

        public Task RestoreAncSnapshotAsync(object? snapshot)
        {
            if (snapshot is NoiseControlMode m) CurrentMode = m;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeDpiDevice : IDpiControl
    {
        public int CurrentDpi { get; private set; } = 800;
        public int PollingHz { get; private set; } = 1000;
        public event EventHandler<DpiChange>? DpiChanged { add { } remove { } }

        public (IReadOnlyList<int> Stages, int ActiveStage, int? PollingHz) GetQuickDpiInfo() =>
            ([800, 1600, 3200], 1, PollingHz);

        public Task<bool> SelectStageAsync(int oneBasedStage, bool showOsd = true) => Task.FromResult(true);

        public Task<bool> SetDpiDirectAsync(int dpi)
        {
            CurrentDpi = dpi;
            return Task.FromResult(true);
        }

        public Task<bool> SetPollingRateAsync(int hz)
        {
            PollingHz = hz;
            return Task.FromResult(true);
        }

        public object? CaptureDpiSnapshot() => (CurrentDpi, PollingHz);

        public Task RestoreDpiSnapshotAsync(object? snapshot)
        {
            if (snapshot is (int d, int hz))
            {
                CurrentDpi = d;
                PollingHz = hz;
            }
            return Task.CompletedTask;
        }
    }
}
