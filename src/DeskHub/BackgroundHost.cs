using System.Runtime.InteropServices;
using System.Windows.Threading;
using DeskHub.Services;

namespace DeskHub;

/// <summary>
/// DeskHub as it runs in the tray: devices, hotkeys and toasts on a bare message loop, with no WPF
/// renderer. Opening the window hands everything over to a windowed DeskHub process; closing that
/// window hands it back.
/// </summary>
internal sealed class BackgroundHost : IHubShell
{
    private const uint MB_ICONERROR = 0x10;

    private readonly Dispatcher _dispatcher;
    private readonly HubController _hub;
    private bool _leaving;

    private BackgroundHost(Dispatcher dispatcher, AppSettings settings)
    {
        _dispatcher = dispatcher;
        _hub = new HubController(this, settings);
    }

    /// <summary>True in the tray process, where nothing may load WPF.</summary>
    public static bool IsRunning { get; private set; }

    public bool IsWindowOpen => false;

    public static int Run(LaunchOptions options)
    {
        using var instance = new SingleInstance();
        if (!instance.IsFirst && !(options.Replace && instance.WaitForTurn(TimeSpan.FromSeconds(20))))
        {
            return 0;
        }

        IsRunning = true;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            DeviceLog.Write($"Unhandled exception in the tray process: {args.ExceptionObject}");

        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
        dispatcher.UnhandledException += (_, args) =>
        {
            DeviceLog.Write($"Unhandled exception in the tray process: {args.Exception}");
            MessageBox(IntPtr.Zero, args.Exception.Message, "DeskHub", MB_ICONERROR);
            args.Handled = true;
        };

        var settings = AppSettings.Load();
        _ = settings.GetOrCreateLogSalt();
        Loc.Apply(settings.Language);
        ThemeManager.Apply(settings.Theme);

        var host = new BackgroundHost(dispatcher, settings);
        instance.Listen(dispatcher, () => host.OpenWindow(HubPage.Home), host.Exit);
        host._hub.Start(options.Handoff, repairStartupEntry: true);
        host._hub.ScheduleTrim(TimeSpan.FromSeconds(10), "start-up (tray)");
        host._hub.LogMemoryUse();

        Dispatcher.Run();
        host._hub.Dispose();
        return 0;
    }

    public async void OpenWindow(HubPage page, string? deviceId = null)
    {
        if (_leaving)
        {
            return;
        }
        // Started first so that it loads while this process is letting go of the devices.
        _leaving = LaunchOptions.StartWindowed(page, deviceId);
        if (_leaving)
        {
            await _hub.SuspendForHandoffAsync();
            Exit();
        }
    }

    public void ToggleQuickPanel(int x, int y) => _hub.ShowTrayMenu(x, y);

    public void Exit()
    {
        _leaving = true;
        _hub.Dispose();
        _dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "MessageBoxW")]
    private static extern int MessageBox(IntPtr owner, string text, string caption, uint type);
}
