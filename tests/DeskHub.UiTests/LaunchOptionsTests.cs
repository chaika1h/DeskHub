namespace DeskHub.UiTests;

public sealed class LaunchOptionsTests
{
    [Fact]
    public void Switches_are_read_in_any_case()
    {
        Assert.Equal(new LaunchOptions(false, false, false, false, false, false, null, null), LaunchOptions.Parse([]));

        var update = LaunchOptions.Parse(["--TRAY", "--replace", "--apply-update"]);
        Assert.True(update.Tray && update.Replace && update.ApplyUpdate);
        Assert.False(update.Uninstall || update.Quiet || update.SmokeTest);

        var uninstall = LaunchOptions.Parse(["--uninstall", "--Quiet"]);
        Assert.True(uninstall.Uninstall && uninstall.Quiet);
    }

    [Fact]
    public void Only_the_window_process_gets_a_pipe()
    {
        Assert.Null(LaunchOptions.Parse(["--tray", "--window"]).WindowPipe);
        var window = LaunchOptions.Parse(["--window=DeskHub.0123", "--smoke-test"]);
        Assert.Equal(("DeskHub.0123", true), (window.WindowPipe, window.SmokeTest));
    }
}
