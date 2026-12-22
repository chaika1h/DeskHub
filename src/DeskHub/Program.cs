using System.Runtime.CompilerServices;

namespace DeskHub;

/// <summary>
/// Picks the kind of process to run. "--tray" runs <see cref="BackgroundHost"/>, which never loads WPF;
/// anything else runs the WPF <see cref="App"/>. The split exists because WPF keeps Direct3D 9 loaded
/// until its process ends, and NVIDIA Advanced Optimus won't switch GPUs while such a process runs.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var options = LaunchOptions.Parse(args);
        return options.IsBackground ? BackgroundHost.Run(options) : RunWindowed();
    }

    // Kept out of Main so that starting in the tray doesn't even resolve the WPF assemblies.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunWindowed()
    {
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
