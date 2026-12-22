using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;
using DeskHub.Core.Ipc;
using DeskHub.Native;
using DeskHub.Services;

namespace DeskHub;

/// <summary>
/// The window process. The tray process (<see cref="TrayHost"/>) starts it to show the main window or
/// the quick panel, and it ends when neither is open any more. Devices and settings belong to the tray
/// process; this one only mirrors them.
/// </summary>
public partial class App : Application, IWindowProcess
{
    /// <summary>
    /// How long to stay after the quick panel closes. Reopening it is instant during that time, but
    /// Direct3D 9 also stays loaded, which blocks switching GPUs on some laptops.
    /// </summary>
    private static readonly TimeSpan LingerAfterQuickPanel = TimeSpan.FromSeconds(5);

    private readonly DispatcherTimer _leaveTimer = new() { Interval = LingerAfterQuickPanel };
    private PeerLink? _link;
    private ITrayProcess? _tray;
    private AppSettings? _settings;
    private SettingsSync? _settingsSync;
    private DeviceManager? _devices;
    private AudioEndpointService? _audio;
    private IAutoProfiles? _profiles;
    private MainWindow? _window;
    private TrayFlyoutWindow? _flyout;
    private DateTime _lastFlyoutClosedUtc = DateTime.MinValue;
    private bool _leaving;

    public App()
    {
        UiResources.FollowServices();
        _leaveTimer.Tick += (_, _) => Leave();
    }

    internal AudioEndpointService Audio => _audio!;
    internal IAutoProfiles Profiles => _profiles!;
    internal UpdateRelease? AvailableUpdate => _tray?.AvailableUpdate;

    internal event EventHandler? AvailableUpdateChanged;

    /// <summary>Prevents the real OnStartup when hosted inside DeskHub.UiTests.</summary>
    internal static bool SuppressStartupForTests { get; set; }

    /// <summary>Test-only setup path so WPF UI smoke tests can construct MainWindow with isolated services.</summary>
    internal void InitializeForUiTests(
        AppSettings settings,
        DeviceManager devices,
        AudioEndpointService audio,
        IAutoProfiles profiles)
    {
        _settings = settings;
        _devices = devices;
        _audio = audio;
        _profiles = profiles;
        Loc.Apply(settings.Language);
        ThemeManager.Apply(settings.Theme);
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (SuppressStartupForTests)
        {
            return;
        }

        var options = LaunchOptions.Parse(e.Args);
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            DeviceLog.Write($"Unhandled exception in the window process: {args.ExceptionObject}");
        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
            if (args.Exception is LinkClosedException)
            {
                // The tray process is gone, and this one is about to follow.
                return;
            }
            DeviceLog.Write($"Unhandled UI exception: {args.Exception}");
            if (options.SmokeTest)
            {
                Environment.Exit(1);
            }
            MessageBox.Show(args.Exception.Message, "DeskHub", MessageBoxButton.OK, MessageBoxImage.Error);
        };

        try
        {
            await ConnectAsync(options.WindowPipe!);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            // The tray process reports it, if it is still there.
            DeviceLog.Write($"The window process couldn't connect: {ex.Message}");
            Shutdown();
        }
    }

    private async Task ConnectAsync(string pipeName)
    {
        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        pipe.Connect(TimeSpan.FromSeconds(10));

        _link = new PeerLink(pipe, new DispatcherSynchronizationContext(Dispatcher));
        _link.Closed += (_, _) =>
        {
            if (_link.Failure is { } failure)
            {
                DeviceLog.Write($"The connection to the tray process failed: {failure}");
            }
            _leaving = true;
            Shutdown();
        };
        _link.Expose<IWindowProcess>(LinkTargets.Window, this);
        _profiles = _link.Mirror<IAutoProfiles>(LinkTargets.Profiles);
        _tray = _link.Mirror<ITrayProcess>(LinkTargets.Tray);
        _tray.Changed += (_, _) => AvailableUpdateChanged?.Invoke(this, EventArgs.Empty);
        _link.Start();

        _settings = AppSettings.FromJson(await _tray.GetSettingsAsync());
        _settingsSync = new SettingsSync(_settings);
        _settings.SaveElsewhere = () =>
        {
            if (_settingsSync.TakeChanges() is { } changes)
            {
                _tray.SaveSettings(changes);
            }
        };
        Loc.Apply(_settings.Language);
        ThemeManager.Apply(_settings.Theme);
        _devices = new DeviceManager(_settings, _link);
        _devices.SyncWithSettings();
        _audio = new AudioEndpointService();
        // Stopped as soon as something is open.
        _leaveTimer.Start();
        _tray.WindowReady();
    }

    // ---- What the tray process can ask for ------------------------------------

    Task IWindowProcess.OpenWindowAsync(HubPage page, string? deviceId)
    {
        OpenWindow(page, deviceId);
        return Task.CompletedTask;
    }

    Task IWindowProcess.ToggleQuickPanelAsync(int x, int y)
    {
        ToggleTrayFlyout(x, y);
        return Task.CompletedTask;
    }

    void IWindowProcess.SettingsChanged(JsonObject changes)
    {
        _settingsSync!.Apply(changes);
        if (changes.ContainsKey(nameof(AppSettings.Devices)))
        {
            _devices?.SyncWithSettings();
        }
    }

    void IWindowProcess.RefreshTheme() => ThemeManager.Refresh();

    void IWindowProcess.Exit() => Leave();

    // ---- What the pages can ask for -------------------------------------------

    internal Task<UpdateRelease?> CheckForUpdatesInteractiveAsync() =>
        _tray?.CheckForUpdateAsync() ?? Task.FromResult<UpdateRelease?>(null);

    internal async Task DownloadAndApplyUpdateAsync(IProgress<int>? progress = null)
    {
        if (AvailableUpdate is not { } release)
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
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    /// <summary>Makes the tray process act on the saved settings: hotkeys, auto-profiles and the tray icon.</summary>
    internal Task<HotkeyStatus> ApplySettingsAsync() => _tray?.ApplySettingsAsync() ?? Task.FromResult(HotkeyStatus.AllOk);

    internal Task RefreshAllDevicesAsync() => _tray?.RefreshAllDevicesAsync() ?? Task.CompletedTask;

    internal void InstallAndRelaunch()
    {
        try
        {
            Installer.Install();
            Installer.LaunchInstalled();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or COMException)
        {
            MessageBox.Show(Loc.F("InstallFailed", ex.Message), "DeskHub", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        // The installed copy takes over as soon as this one is gone.
        _tray?.Exit();
    }

    // ---- Windows ---------------------------------------------------------------

    private void ToggleTrayFlyout(int x, int y)
    {
        if (_leaving)
        {
            return;
        }

        if (_flyout is not null)
        {
            _flyout.Dismiss();
            return;
        }

        // The click that closed the quick panel by taking its focus must not open it again.
        if ((DateTime.UtcNow - _lastFlyoutClosedUtc) < TimeSpan.FromMilliseconds(220))
        {
            return;
        }

        var flyout = new TrayFlyoutWindow(_devices!, Audio, Profiles, AvailableUpdate)
        {
            ThemeMode = UiResources.Theme,
        };
        flyout.OpenHomeRequested += (_, _) => OpenWindow(HubPage.Home);
        flyout.OpenSettingsRequested += (_, _) => OpenWindow(HubPage.Settings);
        flyout.AddDeviceRequested += (_, _) => OpenWindow(HubPage.AddDevice);
        flyout.OpenDeviceRequested += (_, id) => OpenWindow(HubPage.Device, id);
        flyout.RefreshRequested += async (_, _) => await RefreshAllDevicesAsync();
        flyout.ExitRequested += (_, _) => _tray?.Exit();
        flyout.AncModeChanged += (_, args) => _tray?.ShowNoiseControlOsd(args.Device.DisplayName, args.Change);
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(_flyout, flyout))
            {
                _flyout = null;
                _lastFlyoutClosedUtc = DateTime.UtcNow;
            }
            if (_window is null)
            {
                _leaveTimer.Start();
            }
        };

        _flyout = flyout;
        flyout.ShowAt(x, y);
        _leaveTimer.Stop();
    }

    private void OpenWindow(HubPage page, string? deviceId = null)
    {
        if (_leaving)
        {
            return;
        }

        if (_window is null)
        {
            _window = new MainWindow(_settings!, _devices!) { ThemeMode = UiResources.Theme };
            _window.Closed += (_, _) =>
            {
                _window = null;
                Leave();
            };
            _window.Show();
        }
        _flyout?.Dismiss();
        _leaveTimer.Stop();

        switch (page)
        {
            case HubPage.Device when !string.IsNullOrEmpty(deviceId):
                _window.NavigateToDevice(deviceId);
                break;
            case HubPage.AddDevice:
                _window.NavigateToAddDevice();
                break;
            case HubPage.Settings:
                _window.NavigateToSettings();
                break;
            default:
                _window.NavigateToHome();
                break;
        }

        if (_window.WindowState == WindowState.Minimized)
        {
            _window.WindowState = WindowState.Normal;
        }
        _window.Activate();
        _devices!.SetFastMousePolling(true);
    }

    /// <summary>Ends this process, which is the only way to unload WPF and Direct3D 9.</summary>
    private async void Leave()
    {
        if (_leaving)
        {
            return;
        }
        _leaving = true;
        _leaveTimer.Stop();
        _flyout?.Dismiss();
        _window?.Close();
        if (_link is not null)
        {
            await _link.CloseAsync();
        }
        Shutdown();
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        _leaving = true;
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _devices?.Dispose();
        _audio?.Dispose();
        base.OnExit(e);
    }
}
