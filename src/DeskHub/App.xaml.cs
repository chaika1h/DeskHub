using System.Runtime;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using DeskHub.Core.Devices;
using DeskHub.Core.Nothing;
using DeskHub.Core.Samsung;
using DeskHub.Core.Soundcore;
using DeskHub.Native;
using DeskHub.Services;
using DeskHub.Tray;

namespace DeskHub;

public partial class App : Application
{
    private const string InstanceName = @"Local\DeskHub.SingleInstance";
    private const string ShowEventName = @"Local\DeskHub.Show";
    private const string ExitEventName = @"Local\DeskHub.Exit";

    private static readonly Color AncOnColor = Color.FromRgb(0x2F, 0x80, 0xED);
    private static readonly Color AmbientColor = Color.FromRgb(0x16, 0xA3, 0x94);
    private static readonly Color AncOffColor = Color.FromRgb(0x88, 0x88, 0x88);
    private static readonly Color ConnectColor = Color.FromRgb(0x22, 0xC5, 0x5E);

    private Mutex? _instance;
    private EventWaitHandle? _showEvent;
    private RegisteredWaitHandle? _showWait;
    private EventWaitHandle? _exitEvent;
    private RegisteredWaitHandle? _exitWait;

    private AppSettings? _settings;
    private DeviceManager? _devices;
    private AudioEndpointService? _audio;
    private AutoProfileService? _profiles;
    private TrayIcon? _tray;
    private MainWindow? _window;
    private TrayFlyoutWindow? _flyout;
    private DateTime _lastFlyoutClosedUtc = DateTime.MinValue;
    private OsdWindow? _osd;
    private UpdateRelease? _availableUpdate;

    internal AppSettings Settings => _settings!;
    internal DeviceManager DeviceManager => _devices!;
    internal AudioEndpointService Audio => _audio!;
    internal AutoProfileService Profiles => _profiles!;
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
        _settings = settings;
        _devices = devices;
        _audio = audio;
        _profiles = profiles;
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
        bool HasArg(string name) => e.Args.Contains(name, StringComparer.OrdinalIgnoreCase);
        var trayOnly = HasArg("--tray");
        var smokeTest = HasArg("--smoke-test");

        if (smokeTest)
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

        if (!smokeTest)
        {
            _instance = new Mutex(initiallyOwned: true, InstanceName, out var isFirst);
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);

            if (HasArg("--uninstall"))
            {
                Loc.Apply(AppSettings.Load().Language);
                RunUninstall(quiet: HasArg("--quiet"), isFirst);
                return;
            }

            if (HasArg("--apply-update"))
            {
                Loc.Apply(AppSettings.Load().Language);
                if (!isFirst && !CloseRunningCopy())
                {
                    return;
                }
                InstallAndRelaunch();
                return;
            }

            if (!isFirst)
            {
                if (HasArg("--replace"))
                {
                    if (!WaitForInstance(TimeSpan.FromSeconds(20)))
                    {
                        Shutdown();
                        return;
                    }
                }
                else if (!Installer.IsRunningInstalled && Installer.IsInstalled && !trayOnly)
                {
                    Loc.Apply(AppSettings.Load().Language);
                    var answer = MessageBox.Show(Loc.T("UpdatePrompt"), "DeskHub",
                        MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (answer == MessageBoxResult.Yes && CloseRunningCopy())
                    {
                        InstallAndRelaunch();
                    }
                    else
                    {
                        _showEvent.Set();
                        Shutdown();
                    }
                    return;
                }
                else
                {
                    if (!trayOnly)
                    {
                        _showEvent.Set();
                    }
                    Shutdown();
                    return;
                }
            }

            _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent,
                (_, _) => Dispatcher.BeginInvoke(() => ShowMainWindow()), null, Timeout.Infinite, executeOnlyOnce: false);
            _exitWait = ThreadPool.RegisterWaitForSingleObject(_exitEvent,
                (_, _) => Dispatcher.BeginInvoke(ExitApp), null, Timeout.Infinite, executeOnlyOnce: true);

            DispatcherUnhandledException += (_, args) =>
            {
                DeviceLog.Write($"Unhandled UI exception: {args.Exception}");
                MessageBox.Show(args.Exception.Message, "DeskHub", MessageBoxButton.OK, MessageBoxImage.Error);
                args.Handled = true;
            };
        }

        _settings = AppSettings.Load();
        _ = _settings.GetOrCreateLogSalt();
        Loc.Apply(_settings.Language);
        ThemeManager.Apply(_settings.Theme);

        _devices = new DeviceManager(_settings);
        _audio = new AudioEndpointService();
        _profiles = new AutoProfileService(_settings, _devices, _audio);
        _profiles.ToastRequested += (_, toast) =>
        {
            if (_settings.ShowConnectOsd)
            {
                EnsureOsd().ShowToast(toast.Glyph, toast.Text, AncOnColor);
            }
        };

        _tray = new TrayIcon();
        _tray.SetHotkeys(_settings.EffectiveAncHotkey, _settings.EffectiveGamingHotkey, _settings.EffectiveFlyoutHotkey);
        _tray.SettingsChanged += (_, _) => ThemeManager.Refresh();

        var themeCheck = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(1) };
        themeCheck.Tick += (_, _) => ThemeManager.Refresh();
        themeCheck.Start();

        _tray.OpenHomeRequested += (_, _) => ShowMainWindow();
        _tray.LeftClicked += (_, pt) =>
        {
            if (_settings.LeftClickOpensFlyout)
            {
                ToggleTrayFlyout(pt.X, pt.Y);
            }
            else
            {
                ShowMainWindow();
            }
        };
        _tray.DoubleClicked += (_, _) =>
        {
            _flyout?.Dismiss();
            ShowMainWindow();
        };
        _tray.ContextMenuRequested += (_, pt) => ToggleTrayFlyout(pt.X, pt.Y);
        _tray.AddDeviceRequested += (_, _) => ShowAddDevice();
        _tray.OpenDeviceRequested += (_, id) => ShowMainWindow(id);
        _tray.RefreshRequested += async (_, _) => await RefreshAllDevicesAsync();
        _tray.ExitRequested += (_, _) => ExitApp();
        _tray.AncHotkeyPressed += async (_, _) => await CycleActiveHeadsetAncAsync();
        _tray.GamingHotkeyPressed += async (_, _) => await ToggleActiveGamingModeAsync();
        _tray.FlyoutHotkeyPressed += (_, _) => ToggleTrayFlyoutAtHotkey();

        // Dynamic per-device tray quick-control actions
        _tray.NothingAncSelected += async (_, args) =>
        {
            var dev = _devices.FindById(args.DeviceId);
            if (dev?.Nothing is { } svc && await svc.SetAncModeAsync(args.Mode, fromUserUi: true) && _settings.ShowAncOsd)
            {
                ShowNothingAncOsd(dev.DisplayName, args.Mode);
            }
        };
        _tray.NothingLowLatencyToggled += async (_, args) =>
        {
            if (_devices.FindById(args.DeviceId)?.Nothing is { } svc)
            {
                await svc.SetLowLatencyAsync(args.Enabled);
            }
        };
        _tray.BudsNoiseSelected += async (_, args) =>
        {
            var dev = _devices.FindById(args.DeviceId);
            if (dev?.Buds is { } svc && await svc.SetNoiseModeAsync(args.Mode, fromUserUi: true) && _settings.ShowAncOsd)
            {
                ShowBudsNoiseOsd(dev.DisplayName, args.Mode);
            }
        };
        _tray.BudsGamingToggled += async (_, args) =>
        {
            if (_devices.FindById(args.DeviceId)?.Buds is { } svc)
            {
                await svc.SetGamingModeAsync(args.Enabled);
            }
        };
        _tray.BudsTouchLockToggled += async (_, args) =>
        {
            if (_devices.FindById(args.DeviceId)?.Buds is { } svc)
            {
                await svc.SetTouchpadLockAsync(args.Locked);
            }
        };
        _tray.SoundcoreAmbientSelected += async (_, args) =>
        {
            var dev = _devices.FindById(args.DeviceId);
            if (dev?.Soundcore is { } svc && await svc.SetAmbientModeAsync(args.Mode, fromUserUi: true) && _settings.ShowAncOsd)
            {
                ShowSoundcoreAmbientOsd(dev.DisplayName, dev.SoundcoreSpec?.IsEarbuds == true, args.Mode);
            }
        };
        _tray.SoundcoreGamingToggled += async (_, args) =>
        {
            if (_devices.FindById(args.DeviceId)?.Soundcore is { } svc)
            {
                await svc.SetGamingModeAsync(args.Enabled);
            }
        };
        _tray.DeviceDisconnectRequested += async (_, id) =>
        {
            if (_devices.FindById(id) is { } dev)
            {
                await dev.DisconnectAsync();
            }
        };

        // Sleep / wake & USB/Bluetooth device changes
        _tray.Resumed += (_, _) => _devices.OnResumed();
        _tray.DevicesChanged += (_, _) => _devices.OnDevicesChanged();

        _devices.RosterChanged += (_, _) => UpdateTray();
        _devices.DeviceUpdated += (_, _) => UpdateTray();

        Loc.Changed += async (_, _) =>
        {
            UpdateTray();
            await _devices.RefreshAllAsync();
        };

        // OSD triggers: mouse DPI, headset connect, and on-device hardware ANC changes
        _devices.DpiChanged += (_, args) =>
        {
            if (_settings.ShowDpiOsd)
            {
                var color = args.Change.Stage is { } stage ? StageColors.For(stage) : (Color?)null;
                EnsureOsd().ShowDpi(args.Change, color);
            }
        };
        _devices.NothingAncChanged += (_, args) =>
        {
            if (_settings.ShowAncOsd)
            {
                ShowNothingAncOsd(args.Device.DisplayName, args.Mode);
            }
        };
        _devices.BudsNoiseChanged += (_, args) =>
        {
            if (_settings.ShowAncOsd)
            {
                ShowBudsNoiseOsd(args.Device.DisplayName, args.Mode);
            }
        };
        _devices.SoundcoreAmbientChanged += (_, args) =>
        {
            if (_settings.ShowAncOsd)
            {
                ShowSoundcoreAmbientOsd(args.Device.DisplayName, args.Device.SoundcoreSpec?.IsEarbuds == true, args.Mode);
            }
        };
        _devices.ConnectedToastRequested += (_, toast) =>
        {
            if (_settings.ShowConnectOsd)
            {
                EnsureOsd().ShowToast(toast.Glyph, toast.Text, ConnectColor);
            }
        };
        _devices.LowBatteryNotification += (_, notif) => _tray.ShowNotification(notif.Title, notif.Body);

        if (_settings.ShowDpiOsd || _settings.ShowAncOsd || _settings.ShowConnectOsd)
        {
            EnsureOsd();
        }

        if (!smokeTest)
        {
            try
            {
                StartupRegistration.RepairIfMoved();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
            {
            }
        }

        _devices.Initialize();
        _profiles.Start();
        UpdateTray();

        if (smokeTest)
        {
            ShowMainWindow();
            DeviceLog.Write("[SMOKE-TEST] MainWindow opened cleanly.");
            var smokeTimer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(4) };
            smokeTimer.Tick += (_, _) =>
            {
                smokeTimer.Stop();
                DeviceLog.Write("[SMOKE-TEST] Completed cleanly; shutting down with exit code 0.");
                ExitApp();
            };
            smokeTimer.Start();
            return;
        }

        if (trayOnly)
        {
            ScheduleTrim(TimeSpan.FromSeconds(10), "start-up (tray)");
        }
        else
        {
            ShowMainWindow();
        }

        LogMemoryLater(TimeSpan.FromSeconds(8), "started");
        var hourly = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromHours(1) };
        hourly.Tick += (_, _) => MemoryLog.Write(_window is null ? "hourly (tray only)" : "hourly (window open)");
        hourly.Start();

        if (_settings.AutoCheckUpdates)
        {
            var updateTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(12) };
            updateTimer.Tick += async (_, _) =>
            {
                updateTimer.Stop();
                await CheckForUpdatesSilentAsync();
            };
            updateTimer.Start();
        }
    }

    private static readonly TimeSpan AutoUpdateCheckCooldown = TimeSpan.FromHours(6);

    private async Task CheckForUpdatesSilentAsync()
    {
        if (_settings?.LastUpdateCheckUtc is { } last && (DateTime.UtcNow - last) < AutoUpdateCheckCooldown)
        {
            return;
        }

        try
        {
            var release = await UpdateService.CheckForUpdateAsync();
            // Record cooldown only after a successful check so offline Windows boot doesn't suppress checks for 6 hours.
            if (_settings is not null)
            {
                _settings.LastUpdateCheckUtc = DateTime.UtcNow;
                _settings.Save();
            }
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
        if (_settings is not null)
        {
            _settings.LastUpdateCheckUtc = DateTime.UtcNow;
            _settings.Save();
        }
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

    internal (bool AncOk, bool GamingOk, bool FlyoutOk) ApplySettingsChanged()
    {
        if (_settings is null || _tray is null)
        {
            return (true, true, true);
        }
        var result = _tray.SetHotkeys(
            _settings.EffectiveAncHotkey,
            _settings.EffectiveGamingHotkey,
            _settings.EffectiveFlyoutHotkey);
        _profiles?.OnProfilesChanged();
        UpdateTray();
        return result;
    }

    internal async Task RefreshAllDevicesAsync()
    {
        if (_devices is null)
        {
            return;
        }
        await _devices.RefreshAllAsync();
        UpdateTray();
    }

    private async Task CycleActiveHeadsetAncAsync()
    {
        if (_devices is null || _settings is null)
        {
            return;
        }
        var result = await _devices.CycleActiveAncAsync();
        if (result is null || !_settings.ShowAncOsd)
        {
            return;
        }
        if (result.Value.NothingMode is { } nm)
        {
            ShowNothingAncOsd(result.Value.Device.DisplayName, nm);
        }
        else if (result.Value.BudsMode is { } bm)
        {
            ShowBudsNoiseOsd(result.Value.Device.DisplayName, bm);
        }
        else if (result.Value.SoundcoreMode is { } sm)
        {
            ShowSoundcoreAmbientOsd(result.Value.Device.DisplayName, result.Value.Device.SoundcoreSpec?.IsEarbuds == true, sm);
        }
    }

    private async Task ToggleActiveGamingModeAsync()
    {
        if (_devices is null || _settings is null)
        {
            return;
        }
        var result = await _devices.ToggleActiveGamingModeAsync();
        if (result is null || !_settings.ShowAncOsd)
        {
            return;
        }
        var text = Loc.F(result.Value.Enabled ? "GamingModeOnToast" : "GamingModeOffToast", result.Value.Device.DisplayName);
        EnsureOsd().ShowToast("\uE7FC", text, result.Value.Enabled ? AncOnColor : AncOffColor);
    }

    private void ToggleTrayFlyoutAtHotkey()
    {
        var area = SystemParameters.WorkArea;
        var visual = (Visual?)_window ?? (Visual?)_osd ?? new System.Windows.Controls.Grid();
        var dpi = VisualTreeHelper.GetDpi(visual);
        var x = (int)Math.Round((area.Right - 40) * dpi.DpiScaleX);
        var y = (int)Math.Round(area.Bottom * dpi.DpiScaleY);
        ToggleTrayFlyout(x, y);
    }

    private void ShowNothingAncOsd(string name, NothingAncMode mode)
    {
        var color = mode switch
        {
            NothingAncMode.Off => AncOffColor,
            NothingAncMode.Transparency => AmbientColor,
            _ => AncOnColor,
        };
        EnsureOsd().ShowToast("\uE7F6", $"{name} · {Loc.NothingAncName(mode)}", color);
    }

    private void ShowBudsNoiseOsd(string name, BudsNoiseMode mode)
    {
        var color = mode switch
        {
            BudsNoiseMode.Off => AncOffColor,
            BudsNoiseMode.Ambient => AmbientColor,
            _ => AncOnColor,
        };
        EnsureOsd().ShowToast("\uE95B", $"{name} · {Loc.BudsNoiseName(mode)}", color);
    }

    private void ShowSoundcoreAmbientOsd(string name, bool isEarbuds, SoundcoreAmbientMode mode)
    {
        var color = mode switch
        {
            SoundcoreAmbientMode.Normal => AncOffColor,
            SoundcoreAmbientMode.Transparency => AmbientColor,
            _ => AncOnColor,
        };
        EnsureOsd().ShowToast(isEarbuds ? "\uE95B" : "\uE7F6", $"{name} · {Loc.SoundcoreAmbientName(mode)}", color);
    }

    private OsdWindow EnsureOsd()
    {
        if (_osd is null)
        {
            _osd = new OsdWindow { ThemeMode = ThemeManager.Current };
            _osd.Hidden += (_, _) => ScheduleTrim(TimeSpan.FromSeconds(3), "flyout hidden");
            _osd.Prepare();
        }
        return _osd;
    }

    private static void LogMemoryLater(TimeSpan delay, string moment)
    {
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = delay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            MemoryLog.Write(moment);
        };
        timer.Start();
    }

    private void ToggleTrayFlyout(int x, int y)
    {
        if (_devices is null || _settings is null || _audio is null || _profiles is null)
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

        var flyout = new TrayFlyoutWindow(_devices, _audio, _profiles, _availableUpdate)
        {
            ThemeMode = ThemeManager.Current,
        };
        flyout.OpenHomeRequested += (_, _) => ShowMainWindow();
        flyout.OpenSettingsRequested += (_, _) => ShowSettings();
        flyout.AddDeviceRequested += (_, _) => ShowAddDevice();
        flyout.OpenDeviceRequested += (_, id) => ShowMainWindow(id);
        flyout.RefreshRequested += async (_, _) => await RefreshAllDevicesAsync();
        flyout.ExitRequested += (_, _) => ExitApp();
        flyout.NothingAncChanged += (_, args) =>
        {
            if (_settings.ShowAncOsd)
                ShowNothingAncOsd(args.Device.DisplayName, args.Mode);
        };
        flyout.BudsNoiseChanged += (_, args) =>
        {
            if (_settings.ShowAncOsd)
                ShowBudsNoiseOsd(args.Device.DisplayName, args.Mode);
        };
        flyout.SoundcoreAmbientChanged += (_, args) =>
        {
            if (_settings.ShowAncOsd)
                ShowSoundcoreAmbientOsd(args.Device.DisplayName, args.Device.SoundcoreSpec?.IsEarbuds == true, args.Mode);
        };
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(_flyout, flyout))
            {
                _flyout = null;
                _lastFlyoutClosedUtc = DateTime.UtcNow;
                ScheduleTrim(TimeSpan.FromSeconds(3), "tray flyout closed");
            }
        };

        _flyout = flyout;
        flyout.ShowAt(x, y);
    }

    internal void ShowMainWindow(string? deviceId = null)
    {
        if (_devices is null || _settings is null)
        {
            return;
        }

        EnsureMainWindow();
        if (string.IsNullOrEmpty(deviceId))
        {
            _window!.NavigateToHome();
        }
        else
        {
            _window!.NavigateToDevice(deviceId);
        }
        ActivateMainWindow();
    }

    internal void ShowSettings()
    {
        if (_devices is null || _settings is null)
        {
            return;
        }
        EnsureMainWindow();
        _window!.NavigateToSettings();
        ActivateMainWindow();
    }

    internal void ShowAddDevice()
    {
        if (_devices is null || _settings is null)
        {
            return;
        }

        EnsureMainWindow();
        _window!.NavigateToAddDevice();
        ActivateMainWindow();
    }

    private void EnsureMainWindow()
    {
        if (_window is not null)
        {
            return;
        }

        _window = new MainWindow(_settings!, _devices!)
        {
            ThemeMode = ThemeManager.Current,
        };
        _window.Closed += (_, _) =>
        {
            _window = null;
            _devices!.SetFastMousePolling(false);
            ScheduleTrim(TimeSpan.FromSeconds(2), "window closed");
        };
        _window.Show();
        LogMemoryLater(TimeSpan.FromSeconds(3), "window open");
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
        _devices!.SetFastMousePolling(true);
    }

    internal void UpdateTray()
    {
        if (_tray is null || _devices is null || _settings is null)
        {
            return;
        }

        var entries = new List<TrayDeviceEntry>(_devices.Devices.Count);
        var tipLines = new List<string>();
        var anyLow = false;

        foreach (var d in _devices.Devices)
        {
            if (d.IsLowBattery)
            {
                anyLow = true;
            }
            if (d.TrayTooltipLine is { } tip)
            {
                tipLines.Add(tip);
            }

            entries.Add(new TrayDeviceEntry(
                DeviceId: d.Id,
                DisplayName: d.DisplayName,
                Kind: d.Kind,
                SummaryLine: d.TraySummaryLine,
                Connected: d.Connected,
                NothingAnc: d.Nothing?.State.AncMode,
                NothingLowLatency: d.Nothing?.State.LowLatency == true,
                BudsNoise: d.Buds?.State.NoiseMode,
                BudsGamingMode: d.Buds?.State.GamingMode == true,
                BudsTouchLocked: d.Buds?.State.Touch.Locked == true,
                SoundcoreSupportsNoise: d.SoundcoreSpec?.SupportsNoiseControl == true,
                SoundcoreAmbient: d.Soundcore?.State.AmbientMode,
                SoundcoreSupportsGaming: d.SoundcoreSpec?.SupportsGamingMode == true,
                SoundcoreGamingMode: d.Soundcore?.State.GamingMode == true));
        }

        var tooltip = tipLines.Count > 0 ? "DeskHub\n" + string.Join("\n", tipLines) : "DeskHub";

        int? pinnedPct = null;
        var pinnedLow = false;
        var pinnedStale = false;
        if (string.Equals(_settings.TrayPinnedDeviceId, AppSettings.LowestBatteryPinId, StringComparison.Ordinal))
        {
            var lowest = _devices.Devices
                .Where(d => d.Connected && d.SummaryBatteryPercent is not null)
                .OrderBy(d => d.SummaryBatteryPercent!.Value)
                .FirstOrDefault()
                ?? _devices.Devices
                    .Where(d => d.SummaryBatteryPercent is not null)
                    .OrderBy(d => d.SummaryBatteryPercent!.Value)
                    .FirstOrDefault();
            if (lowest is not null)
            {
                pinnedPct = lowest.SummaryBatteryPercent;
                pinnedLow = lowest.IsLowBattery;
                pinnedStale = lowest.IsBatteryStale;
            }
        }
        else if (_devices.FindById(_settings.TrayPinnedDeviceId) is { } pinned)
        {
            pinnedPct = pinned.SummaryBatteryPercent;
            pinnedLow = pinned.IsLowBattery;
            pinnedStale = pinned.IsBatteryStale;
        }

        _tray.Update(new TrayMenuState(
            Tooltip: tooltip,
            AnyLowBattery: anyLow,
            PinnedPercent: pinnedPct,
            PinnedLow: pinnedLow,
            PinnedStale: pinnedStale,
            Devices: entries));
    }

    private void ScheduleTrim(TimeSpan delay, string reason)
    {
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = delay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_window is not null)
            {
                return;
            }
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect();
            MemoryLog.Write($"{reason}: before release");
            NativeMethods.SetProcessWorkingSetSize(NativeMethods.GetCurrentProcess(), -1, -1);
            MemoryLog.Write($"{reason}: after release");
        };
        timer.Start();
    }

    private bool WaitForInstance(TimeSpan timeout)
    {
        try
        {
            return _instance!.WaitOne(timeout);
        }
        catch (AbandonedMutexException)
        {
            return true;
        }
    }

    private bool CloseRunningCopy()
    {
        _exitEvent!.Set();
        if (WaitForInstance(TimeSpan.FromSeconds(10)))
        {
            return true;
        }
        MessageBox.Show(Loc.T("CloseRunningFailed"), "DeskHub", MessageBoxButton.OK, MessageBoxImage.Warning);
        Shutdown();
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
            if (_devices is null)
            {
                Shutdown();
            }
            return;
        }
        ExitApp();
    }

    private void RunUninstall(bool quiet, bool isFirst)
    {
        if (!quiet && MessageBox.Show(Loc.T("UninstallPrompt"), "DeskHub",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            Shutdown();
            return;
        }
        if (!isFirst && !CloseRunningCopy())
        {
            return;
        }
        Installer.Uninstall();
        Shutdown();
    }

    private void ExitApp()
    {
        _flyout?.Dismiss();
        _window?.Close();
        _osd?.Close();
        _profiles?.Dispose();
        _profiles = null;
        _audio?.Dispose();
        _audio = null;
        _tray?.Dispose();
        _tray = null;
        _devices?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _showWait?.Unregister(null);
        _exitWait?.Unregister(null);
        _exitEvent?.Dispose();
        _profiles?.Dispose();
        _audio?.Dispose();
        _tray?.Dispose();
        _devices?.Dispose();
        _showEvent?.Dispose();
        if (_instance is not null)
        {
            try
            {
                _instance.ReleaseMutex();
            }
            catch (ApplicationException)
            {
            }
            _instance.Dispose();
        }
        base.OnExit(e);
    }
}
