using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using DeskHub.Native;
using DeskHub.Services;

namespace DeskHub;

/// <summary>
/// The tray process: devices, hotkeys and toasts on a bare message loop, with no WPF renderer. It runs
/// from start to exit and shows windows through <see cref="WindowProcess"/>.
/// </summary>
internal sealed class TrayHost : IHubShell
{
    private readonly Dispatcher _dispatcher;
    private readonly HubController _hub;
    private readonly WindowProcess _window;
    private bool _leaving;
    private int _exitCode;

    private TrayHost(Dispatcher dispatcher, AppSettings settings, bool smokeTest)
    {
        _dispatcher = dispatcher;
        _hub = new HubController(this, settings);
        _window = new WindowProcess(_hub, Exit, smokeTest);
    }

    public static int Run(LaunchOptions options)
    {
        using var instance = options.SmokeTest ? null : new SingleInstance();
        if (instance is not null && !TakeOverOrFinish(options, instance))
        {
            return 0;
        }

        if (instance is not null)
        {
            CrashLog.TrayStarted();
        }

        var dispatcher = Dispatcher.CurrentDispatcher;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));

        var settings = AppSettings.Load();
        _ = settings.GetOrCreateLogSalt();
        Loc.Apply(settings.Language);
        ThemeManager.Apply(settings.Theme);

        var host = new TrayHost(dispatcher, settings, options.SmokeTest);
        dispatcher.UnhandledException += (_, args) =>
        {
            DeviceLog.Write($"Unhandled exception in the tray process: {args.Exception}");
            args.Handled = true;
            if (options.SmokeTest)
            {
                host.Exit(1);
            }
            else
            {
                NativeMessageBox.ShowError(args.Exception.Message);
            }
        };

        instance?.Listen(dispatcher, () => host.OpenWindow(HubPage.Home), host.Exit);
        // The window process starts up while this one looks for devices.
        if (options.SmokeTest)
        {
            host.RunSmokeTest();
        }
        else if (!options.Tray)
        {
            host.OpenWindow(HubPage.Home);
        }
        host._hub.Start(repairStartupEntry: !options.SmokeTest);
        if (!options.SmokeTest)
        {
            host._hub.StartBackgroundWork();
        }

        if (options.CrashTest is { } kind)
        {
            CrashLog.Crash(kind);
        }

        Dispatcher.Run();
        if (instance is not null)
        {
            CrashLog.TrayExited();
        }
        return host._exitCode;
    }

    /// <summary>
    /// Deals with a copy that is already running and with the install, update and uninstall commands.
    /// Returns false when this process has nothing more to do.
    /// </summary>
    private static bool TakeOverOrFinish(LaunchOptions options, SingleInstance instance)
    {
        if (options.Uninstall)
        {
            Loc.Apply(AppSettings.Load().Language);
            if ((options.Quiet || NativeMessageBox.Ask(Loc.T("UninstallPrompt"))) && CloseRunningCopy(instance))
            {
                Installer.Uninstall();
            }
            return false;
        }

        if (options.ApplyUpdate)
        {
            Loc.Apply(AppSettings.Load().Language);
            if (CloseRunningCopy(instance))
            {
                InstallAndLaunch();
            }
            return false;
        }

        if (instance.IsFirst)
        {
            return true;
        }
        if (options.Replace)
        {
            return instance.WaitForTurn(TimeSpan.FromSeconds(20));
        }
        if (options.Tray)
        {
            return false;
        }

        if (!Installer.IsRunningInstalled && Installer.IsInstalled)
        {
            Loc.Apply(AppSettings.Load().Language);
            if (NativeMessageBox.Ask(Loc.T("UpdatePrompt")) && CloseRunningCopy(instance))
            {
                InstallAndLaunch();
                return false;
            }
        }
        instance.AskRunningCopyToShow();
        return false;
    }

    private static bool CloseRunningCopy(SingleInstance instance)
    {
        if (instance.IsFirst)
        {
            return true;
        }
        instance.AskRunningCopyToExit();
        if (instance.WaitForTurn(TimeSpan.FromSeconds(10)))
        {
            return true;
        }
        NativeMessageBox.ShowWarning(Loc.T("CloseRunningFailed"));
        return false;
    }

    private static void InstallAndLaunch()
    {
        try
        {
            Installer.Install();
            Installer.LaunchInstalled();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                       System.ComponentModel.Win32Exception or COMException)
        {
            NativeMessageBox.ShowError(Loc.F("InstallFailed", ex.Message));
        }
    }

    public async void OpenWindow(HubPage page, string? deviceId = null)
    {
        if (!_leaving && !await _window.OpenWindowAsync(page, deviceId) && !_leaving)
        {
            NativeMessageBox.ShowError(Loc.T("WindowFailed"));
        }
    }

    public async void ToggleQuickPanel(int x, int y)
    {
        // The native menu has the same controls and works without the other process.
        if (!_leaving && !await _window.ToggleQuickPanelAsync(x, y) && !_leaving)
        {
            _hub.ShowTrayMenu(x, y);
        }
    }

    public void Exit() => Exit(0);

    private async void Exit(int exitCode)
    {
        if (_leaving)
        {
            return;
        }
        _leaving = true;
        _exitCode = exitCode;
        // Both processes run from the same file, so an installer that is waiting for this one needs both gone.
        await _window.CloseAsync();
        _hub.Dispose();
        _dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
    }

    /// <summary>Opens the window and the quick panel for real, then exits with 0 if nothing went wrong.</summary>
    private async void RunSmokeTest()
    {
        var opened = await _window.OpenWindowAsync(HubPage.Home, null);
        await Task.Delay(TimeSpan.FromSeconds(3));
        opened = opened && await _window.ToggleQuickPanelAsync(200, 200);
        await Task.Delay(TimeSpan.FromSeconds(2));
        // The window process ends itself when something fails there.
        var ok = opened && _window.IsRunning;
        DeviceLog.Write(ok ? "[SMOKE-TEST] Completed cleanly." : "[SMOKE-TEST] The window process failed.");
        Exit(ok ? 0 : 1);
    }
}
