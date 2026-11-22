using ViperControl.Core;
using ViperControl.Core.Protocol;

namespace ViperControl.Tests;

public class ReportTests
{
    [Fact]
    public void Battery_request_has_expected_bytes()
    {
        var r = ViperCommands.GetBattery();
        Assert.Equal(91, r.Length);
        Assert.Equal(0x02, r[6]);
        Assert.Equal(0x07, r[7]);
        Assert.Equal(0x80, r[8]);
        Assert.Equal(0x02 ^ 0x07 ^ 0x80, r[89]);
    }

    [Fact]
    public void Dpi_stage_write_declares_real_length()
    {
        var r = ViperCommands.SetDpiStages(new DpiStages(1, [new(800, 800), new(1600, 1600)]));
        Assert.Equal(3 + (7 * 2), r[6]);
        Assert.Equal(new byte[] { 0x01, 0x01, 0x02, 0x00, 0x03, 0x20, 0x03, 0x20, 0, 0, 0x01, 0x06, 0x40, 0x06, 0x40 },
            r.AsSpan(9, 15).ToArray());
    }

    [Theory]
    [InlineData(5, 13)]
    [InlineData(10, 26)]
    [InlineData(100, 255)]
    public void Low_battery_encoding_rounds_up(int percent, byte raw)
    {
        Assert.Equal(raw, ViperCommands.LowBatteryToRaw(percent));
        Assert.Equal(percent, ViperCommands.LowBatteryFromRaw(raw));
    }

    [Theory]
    [InlineData(99, 100)]
    [InlineData(824, 800)]
    [InlineData(825, 850)]
    [InlineData(40000, 30000)]
    public void Dpi_normalizes(int input, int expected) => Assert.Equal(expected, ViperCommands.NormalizeDpi(input));
}

public class MouseTests
{
    [Fact]
    public void Reads_everything()
    {
        var device = new FakeViper();
        using var mouse = FakeViper.CreateMouse(device);
        var s = mouse.ReadAll();

        Assert.Empty(s.Errors);
        Assert.True(s.MouseResponded);
        Assert.Equal(80, s.BatteryPercent);
        Assert.Equal(1000, s.PollingRateHz);
        Assert.Equal(new DpiStage(800, 800), s.CurrentDpi);
        Assert.Equal(2, s.DpiStages!.ActiveStage);
        Assert.Equal(3, s.DpiStages.Stages.Count);
        Assert.Equal(300, s.SleepSeconds);
        Assert.Equal(10, s.LowBatteryPercent);
        Assert.Equal(BatteryChemistry.Alkaline, s.Chemistry);
    }

    [Fact]
    public void Stage_numbering_from_zero_is_accepted()
    {
        var device = new FakeViper { StageNumberBase = 0 };
        using var mouse = FakeViper.CreateMouse(device);
        Assert.Equal(3, mouse.ReadDpiStages().Stages.Count);
    }

    [Fact]
    public void Writes_dpi_stages_and_reads_back()
    {
        var device = new FakeViper();
        using var mouse = FakeViper.CreateMouse(device);
        var wanted = new DpiStages(3, [new(400, 400), new(800, 800), new(1200, 1200), new(3200, 3200)]);

        var result = mouse.SetDpiStages(wanted);

        Assert.True(result.SameAs(wanted));
        Assert.Equal(4, device.Stages.Count);
        Assert.Equal(new DpiStage(1200, 1200), mouse.ReadCurrentDpi());
    }

    [Fact]
    public void Writes_simple_settings()
    {
        var device = new FakeViper();
        using var mouse = FakeViper.CreateMouse(device);

        Assert.Equal(500, mouse.SetPollingRate(500));
        Assert.Equal(0x02, device.PollingCode);
        Assert.Equal(600, mouse.SetSleepSeconds(600));
        Assert.Equal(15, mouse.SetLowBatteryPercent(15));
        Assert.True(mouse.SetBatteryChemistry(BatteryChemistry.RechargeableNiMh));
        Assert.Equal(0x01, device.Chemistry);
    }

    [Fact]
    public void Retries_when_busy()
    {
        var device = new FakeViper { BusyReadsRemaining = 2 };
        using var mouse = FakeViper.CreateMouse(device);
        Assert.Equal(80, mouse.ReadBatteryPercent());
    }

    [Fact]
    public void Ignores_stale_replies()
    {
        var device = new FakeViper { StaleRepliesRemaining = 3 };
        using var mouse = FakeViper.CreateMouse(device);
        Assert.Equal(1000, mouse.ReadPollingRate());
    }

    [Fact]
    public void Transaction_id_rotates()
    {
        var device = new FakeViper();
        using var mouse = FakeViper.CreateMouse(device);
        mouse.ReadBatteryPercent();
        mouse.ReadBatteryPercent();
        Assert.NotEqual(device.Requests[0][2], device.Requests[1][2]);
    }

    [Fact]
    public void Asleep_mouse_reports_not_responding_quickly()
    {
        var device = new FakeViper { Asleep = true };
        using var mouse = FakeViper.CreateMouse(device);

        var ex = Assert.Throws<ViperException>(() => mouse.ReadBatteryPercent());
        Assert.Equal(ViperErrorKind.NotResponding, ex.Kind);

        device.Requests.Clear();
        var s = mouse.ReadAll();
        Assert.False(s.MouseResponded);
        Assert.Single(s.Errors);
        Assert.True(device.Requests.Count <= 5, "ReadAll should stop after the battery read fails");
    }

    [Fact]
    public void Ignored_write_is_reported_and_restored()
    {
        var device = new FakeViper { IgnoreWritesOf = 0x05 };
        using var mouse = FakeViper.CreateMouse(device);

        var ex = Assert.Throws<ViperException>(() => mouse.SetPollingRate(125));
        Assert.Equal(ViperErrorKind.ReadbackMismatch, ex.Kind);
        Assert.Contains("put back", ex.Message);
        Assert.Equal(0x01, device.PollingCode);
    }

    [Fact]
    public void Chemistry_without_readback_is_still_written()
    {
        var device = new FakeViper { ChemistryReadSupported = false };
        using var mouse = FakeViper.CreateMouse(device);

        Assert.False(mouse.SetBatteryChemistry(BatteryChemistry.Lithium));
        Assert.Equal(0x02, device.Chemistry);
        Assert.Null(mouse.ReadAll().Chemistry);
    }

    [Fact]
    public void Stale_handle_is_reopened_on_the_next_call()
    {
        // The first handle has gone stale: writes succeed, reads fail. A restart used to be
        // the only cure; now the failure drops the handle and the next call opens a new one.
        var stale = new FakeViper { ReadsFail = true };
        var fresh = new FakeViper();
        var opened = 0;
        using var mouse = new ViperMouse(() => ++opened == 1 ? stale : fresh, _ => { });

        var ex = Assert.Throws<ViperException>(() => mouse.ReadBatteryPercent());
        Assert.Equal(ViperErrorKind.Io, ex.Kind);

        Assert.Equal(80, mouse.ReadBatteryPercent());
        Assert.Equal(2, opened);
    }

    [Fact]
    public void Asleep_mouse_gets_a_fresh_handle_when_it_wakes()
    {
        var first = new FakeViper { Asleep = true };
        var second = new FakeViper();
        var opened = 0;
        using var mouse = new ViperMouse(() => ++opened == 1 ? first : second, _ => { });

        Assert.Throws<ViperException>(() => mouse.ReadBatteryPercent());
        Assert.Equal(80, mouse.ReadBatteryPercent());
        Assert.Equal(2, opened);
    }

    [Fact]
    public void Clear_refusal_keeps_the_handle()
    {
        var device = new FakeViper { IgnoreWritesOf = 0x05 };
        var opened = 0;
        using var mouse = new ViperMouse(() => { opened++; return device; }, _ => { });

        Assert.Throws<ViperException>(() => mouse.SetPollingRate(125));
        mouse.ReadPollingRate();
        Assert.Equal(1, opened);
    }

    [Fact]
    public void Missing_receiver_is_an_io_error()
    {
        using var mouse = new ViperMouse(() => null, _ => { });
        var ex = Assert.Throws<ViperException>(() => mouse.ReadBatteryPercent());
        Assert.Equal(ViperErrorKind.Io, ex.Kind);
        Assert.False(mouse.ReceiverPresent);
    }

    [Fact]
    public void Invalid_stage_input_is_rejected_before_sending()
    {
        var device = new FakeViper();
        using var mouse = FakeViper.CreateMouse(device);
        Assert.Throws<ArgumentException>(() => mouse.SetDpiStages(new DpiStages(1, [new(825, 825)])));
        Assert.Throws<ArgumentException>(() => mouse.SetDpiStages(new DpiStages(2, [new(800, 800)])));
        Assert.Empty(device.Requests);
    }
}
