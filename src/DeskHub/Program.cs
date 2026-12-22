using System.Runtime.CompilerServices;
using DeskHub.Services;

namespace DeskHub;

/// <summary>
/// DeskHub runs as two processes. The one the user starts is the tray process (<see cref="TrayHost"/>):
/// it keeps running, owns the devices and never loads WPF. It starts the window process (<see cref="App"/>)
/// when there is something to show. The split exists because WPF keeps Direct3D 9 loaded until its process
/// ends, and NVIDIA Advanced Optimus won't switch GPUs while such a process runs.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var options = LaunchOptions.Parse(args);
        CrashLog.CatchUnhandledExceptions(options.WindowPipe is null ? "tray" : "window");
        return options.WindowPipe is null ? TrayHost.Run(options) : RunWindow();
    }

    // Kept out of Main so that the tray process doesn't even resolve the WPF assemblies.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunWindow()
    {
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
