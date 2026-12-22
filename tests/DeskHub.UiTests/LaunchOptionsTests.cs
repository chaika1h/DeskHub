namespace DeskHub.UiTests;

public sealed class LaunchOptionsTests
{
    [Fact]
    public void Tray_start_runs_without_wpf_unless_another_command_needs_it()
    {
        Assert.True(LaunchOptions.Parse(["--tray"]).IsBackground);
        Assert.True(LaunchOptions.Parse(["--TRAY", "--replace", "--handoff"]).IsBackground);
        Assert.False(LaunchOptions.Parse([]).IsBackground);
        Assert.False(LaunchOptions.Parse(["--tray", "--smoke-test"]).IsBackground);
        Assert.False(LaunchOptions.Parse(["--tray", "--uninstall"]).IsBackground);
        Assert.False(LaunchOptions.Parse(["--tray", "--apply-update"]).IsBackground);
    }

    [Fact]
    public void Page_and_device_are_read_and_default_to_home()
    {
        var options = LaunchOptions.Parse(["--replace", "--handoff", "--page=Device", "--device=bt:AA:BB=1"]);
        Assert.Equal((HubPage.Device, "bt:AA:BB=1"), (options.Page, options.DeviceId));
        Assert.True(options.Handoff && options.Replace);

        Assert.Equal((HubPage.Home, null), (LaunchOptions.Parse([]).Page, LaunchOptions.Parse([]).DeviceId));
        Assert.Equal(HubPage.Home, LaunchOptions.Parse(["--page=nonsense"]).Page);
    }
}
