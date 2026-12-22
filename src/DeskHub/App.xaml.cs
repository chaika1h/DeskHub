using System.Windows;
using System.Windows.Threading;
using DeskHub.Native;
using DeskHub.Services;

namespace DeskHub;

/// <summary>
/// The windowed DeskHub process. It runs while the main window is open; closing the window hands
/// over to the tray process (<see cref="BackgroundHost"/>), which doesn't load WPF.
/// </summary>
public partial class App : Application, IHubShell
{
    private SingleInstance? _instance;
    private HubController? _hub;
    private MainWindow? _window;
    private TrayFlyoutWindow? _flyout;
    private DateTime _lastFlyoutClosedUtc = DateTime.MinValue;
    private UpdateRelease? _availableUpdate;
    private bool _leaving;

    public App()
    {
        UiResources.FollowServices();
    }

    internal AppSettings Settings => _hub!.Settings;
    internal DeviceManager DeviceManager => _hub!.Devices;
    internal AudioEndpointService Audio => _hub!.Audio;
    internal AutoProfileService Profiles => _hub!.Profiles;
    internal UpdateRelease? AvailableUpdate => _availableUpdate;

    internal event EventHandler? AvailableUpdateChanged;

    /// <summary>Prevents real OnStartup (tray, WinEventHook, mutex, MessageBox) when hosted inside DeskHub.UiTests.</summary>
    internal static bool SuppressStartupForTests { get; set; }

    /// <summary>Test-only setup path so WPF UI smoke tests can construct MainWindow with isolated services.</summary>
    internal void InitializeForUiTests(
        AppSettings settings,
        DeviceManager devices,
        AudioEndpointService audio,
        AutoProfileService profiles)
    {
        _hub = new HubController(settings, devices, audio, profiles);
        Loc.Apply(settings.Language);
        ThemeManager.Apply(settings.Theme);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (SuppressStartupForTests)
        {
            return;
        }

        var options = LaunchOptions.Parse(e.Args);
        if (options.SmokeTest)
        {
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                DeviceLog.Write($"[SMOKE-TEST FATAL] AppDomain unhandled exception: {args.ExceptionObject}");
                Environment.Exit(1);
            };
            DispatcherUnhandledException += (_, args) =>
            {
                DeviceLog.Write($"[SMOKE-TEST FATAL] UI unhandled exception: {args.Exception}");
                args.Handled = false;
                Environment.Exit(1);
            };
        }
        else
        {
            _instance = new SingleInstance();
            if (!TakeOverOrFinish(options))
            {
                return;
            }
            _instance.Listen(Dispatcher, () => ShowMainWindow(), ExitApp);
            DispatcherUnhandledException += (_, args) =>
            {
                DeviceLog.Write($"Unhandled UI exception: {args.Exception}");
                MessageBox.Show(args.Exception.Message, "DeskHub", MessageBoxButton.OK, MessageBoxImage.Error);
                args.Handled = true;
            };
        }

        var settings = AppSettings.Load();
        _ = settings.GetOrCreateLogSalt();
        Loc.Apply(settings.Language);
        ThemeManager.Apply(settings.Theme);

        _hub = new HubController(this, settings);
        _hub.Start(options.Handoff, repairStartupEntry: !options.SmokeTest);
        OpenWindow(options.Page, options.DeviceId);

        if (options.SmokeTest)
        {
            DeviceLog.Write("[SMOKE-TEST] MainWindow opened cleanly.");
            _hub.After(TimeSpan.FromSeconds(4), () =>
            {
                DeviceLog.Write("[SMOKE-TEST] Completed cleanly; shutting down with exit code 0.");
                ExitApp();
            });
            return;
        }

        _hub.LogMemoryUse();
        if (settings.AutoCheckUpdates)
        {
            // An update found by an earlier windowed process isn't remembered, so look again after a handoff.
            _hub.After(TimeSpan.FromSeconds(12), async () => await CheckForUpdatesSilentAsync(ignoreCooldown: options.Handoff));
        }
    }

    /// <summary>
    /// Deals with a copy that is already running and with the install, update and uninstall commands.
    /// Returns false when this process has nothing more to do.
    /// </summary>
    private bool TakeOverOrFinish(LaunchOptions options)
    {
        if (options.Uninstall)
        {
            Loc.Apply(AppSettings.Load().Language);
            RunUninstall(options.Quiet);
            return false;
        }

        if (options.ApplyUpdate)
        {
            Loc.Apply(AppSettings.Load().Language);
            if (_instance!.IsFirst || CloseRunningCopy())
            {
                InstallAndRelaunch();
            }
            else
            {
                Shutdown();
            }
            return false;
        }

        if (_instance!.IsFirst)
        {
            return true;
        }

        if (options.Replace)
        {
            if (_instance.WaitForTurn(TimeSpan.FromSeconds(20)))
            {
                return true;
            }
            Shutdown();
            return false;
        }

        if (!Installer.IsRunningInstalled && Installer.IsInstalled)
        {
            Loc.Apply(AppSettings.Load().Language);
            var answer = MessageBox.Show(Loc.T("UpdatePrompt"), "DeskHub",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Yes && CloseRunningCopy())
            {
                InstallAndRelaunch();
                return false;
            }
        }

        _instance.AskRunningCopyToShow();
        Shutdown();
        return false;
    }

    private static readonly TimeSpan AutoUpdateCheckCooldown = TimeSpan.FromHours(6);

    private async Task CheckForUpdatesSilentAsync(bool ignoreCooldown)
    {
        if (!ignoreCooldown && Settings.LastUpdateCheckUtc is { } last && (DateTime.UtcNow - last) < AutoUpdateCheckCooldown)
        {
            return;
        }

        try
        {
            var release = await UpdateService.CheckForUpdateAsync();
            // Record cooldown only after a successful check so offline Windows boot doesn't suppress checks for 6 hours.
            Settings.LastUpdateCheckUtc = DateTime.UtcNow;
            Settings.Save();
            if (release is not null)
            {
                _availableUpdate = release;
                DeviceLog.Write($"Update available: {release.TagName}");
                AvailableUpdateChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"Background update check skipped: {ex.Message}");
        }
    }

    internal async Task<UpdateRelease?> CheckForUpdatesInteractiveAsync()
    {
        var release = await UpdateService.CheckForUpdateAsync();
        Settings.LastUpdateCheckUtc = DateTime.UtcNow;
        Settings.Save();
        _availableUpdate = release;
        AvailableUpdateChanged?.Invoke(this, EventArgs.Empty);
        return release;
    }

    internal async Task DownloadAndApplyUpdateAsync(IProgress<int>? progress = null)
    {
        if (_availableUpdate is not { } release)
        {
            return;
        }
        if (string.IsNullOrEmpty(release.AssetUrl) || string.IsNullOrEmpty(release.ChecksumUrl))
        {
            OpenReleasePage(release.ReleaseUrl);
            throw new UpdateIntegrityException("Release cannot be automatically verified; opened the GitHub release page instead.");
        }

        try
        {
            var downloaded = await UpdateService.DownloadAssetAsync(release, progress);
            UpdateService.LaunchDownloadedUpdate(downloaded);
        }
        catch (UpdateIntegrityException)
        {
            OpenReleasePage(release.ReleaseUrl);
            throw;
        }
    }

    private static void OpenReleasePage(string url)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    internal (bool AncOk, bool GamingOk, bool FlyoutOk) ApplySettingsChanged() => _hub?.ApplySettingsChanged() ?? (true, true, true);

    internal Task RefreshAllDevicesAsync() => _hub?.RefreshAllDevicesAsync() ?? Task.CompletedTask;

    // ---- IHubShell -----------------------------------------------------------

    bool IHubShell.IsWindowOpen => _window is not null;

    void IHubShell.OpenWindow(HubPage page, string? deviceId) => OpenWindow(page, deviceId);

    void IHubShell.ToggleQuickPanel(int x, int y) => ToggleTrayFlyout(x, y);

    void IHubShell.Exit() => ExitApp();

    private void ToggleTrayFlyout(int x, int y)
    {
        if (_hub is not { } hub || _leaving)
        {
            return;
        }

        if (_flyout is not null)
        {
            _flyout.Dismiss();
            return;
        }

        if ((DateTime.UtcNow - _lastFlyoutClosedUtc) < TimeSpan.FromMilliseconds(220))
        {
            return;
        }

        var flyout = new TrayFlyoutWindow(hub.Devices, hub.Audio, hub.Profiles, _availableUpdate)
        {
            ThemeMode = UiResources.Theme,
        };
        flyout.OpenHomeRequested += (_, _) => ShowMainWindow();
        flyout.OpenSettingsRequested += (_, _) => OpenWindow(HubPage.Settings);
        flyout.AddDeviceRequested += (_, _) => OpenWindow(HubPage.AddDevice);
        flyout.OpenDeviceRequested += (_, id) => ShowMainWindow(id);
        flyout.RefreshRequested += async (_, _) => await RefreshAllDevicesAsync();
        flyout.ExitRequested += (_, _) => ExitApp();
        flyout.AncModeChanged += (_, args) => hub.ShowNoiseControlOsd(args.Device.DisplayName, args.Change);
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(_flyout, flyout))
            {
                _flyout = null;
                _lastFlyoutClosedUtc = DateTime.UtcNow;
            }
        };

        _flyout = flyout;
        flyout.ShowAt(x, y);
    }

    internal void ShowMainWindow(string? deviceId = null) =>
        OpenWindow(string.IsNullOrEmpty(deviceId) ? HubPage.Home : HubPage.Device, deviceId);

    private void OpenWindow(HubPage page, string? deviceId = null)
    {
        if (_hub is null || _leaving)
        {
            return;
        }

        _flyout?.Dismiss();
        EnsureMainWindow();
        switch (page)
        {
            case HubPage.Device when !string.IsNullOrEmpty(deviceId):
                _window!.NavigateToDevice(deviceId);
                break;
            case HubPage.AddDevice:
                _window!.NavigateToAddDevice();
                break;
            case HubPage.Settings:
                _window!.NavigateToSettings();
                break;
            default:
                _window!.NavigateToHome();
                break;
        }
        ActivateMainWindow();
    }

    private void EnsureMainWindow()
    {
        if (_window is not null)
        {
            return;
        }

        _window = new MainWindow(Settings, DeviceManager)
        {
            ThemeMode = UiResources.Theme,
        };
        _window.Closed += (_, _) =>
        {
            _window = null;
            HandOffToTray();
        };
        _window.Show();
        _hub!.After(TimeSpan.FromSeconds(3), () => MemoryLog.Write("window open"));
    }

    /// <summary>Continues in the tray as a separate process, because this one can't unload WPF and Direct3D 9.</summary>
    private async void HandOffToTray()
    {
        if (_leaving)
        {
            return;
        }
        // If the tray process can't be started, stay here so DeskHub doesn't disappear.
        _leaving = LaunchOptions.StartBackground();
        if (_leaving)
        {
            await _hub!.SuspendForHandoffAsync();
            ExitApp();
        }
        else
        {
            DeviceManager.SetFastMousePolling(false);
            _hub!.ScheduleTrim(TimeSpan.FromSeconds(2), "window closed");
        }
    }

    private void ActivateMainWindow()
    {
        if (_window is null)
        {
            return;
        }
        if (_window.WindowState == WindowState.Minimized)
        {
            _window.WindowState = WindowState.Normal;
        }
        _window.Activate();
        DeviceManager.SetFastMousePolling(true);
    }

    internal void UpdateTray() => _hub?.UpdateTray();

    private bool CloseRunningCopy()
    {
        _instance!.AskRunningCopyToExit();
        if (_instance.WaitForTurn(TimeSpan.FromSeconds(10)))
        {
            return true;
        }
        MessageBox.Show(Loc.T("CloseRunningFailed"), "DeskHub", MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    internal void InstallAndRelaunch()
    {
        try
        {
            Installer.Install();
            Installer.LaunchInstalled();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or
                                       System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
        {
            MessageBox.Show(Loc.F("InstallFailed", ex.Message), "DeskHub", MessageBoxButton.OK, MessageBoxImage.Error);
            if (_hub is null)
            {
                Shutdown();
            }
            return;
        }
        ExitApp();
    }

    private void RunUninstall(bool quiet)
    {
        if ((quiet || MessageBox.Show(Loc.T("UninstallPrompt"), "DeskHub",
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes) &&
            (_instance!.IsFirst || CloseRunningCopy()))
        {
            Installer.Uninstall();
        }
        Shutdown();
    }

    private void ExitApp()
    {
        _leaving = true;
        _flyout?.Dismiss();
        _window?.Close();
        _hub?.Dispose();
        Shutdown();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        // Windows is closing the window, not the user: don't start a tray process during sign-out.
        _leaving = true;
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _hub?.Dispose();
        _instance?.Dispose();
        base.OnExit(e);
    }
}
