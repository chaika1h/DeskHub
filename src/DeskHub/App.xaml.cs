using System.Runtime;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using DeskHub.Core.Nothing;
using DeskHub.Core.Samsung;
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
    private MouseService? _mouseService;
    private CmfHeadphoneService? _cmfService;
    private GalaxyBudsService? _budsService;
    private TrayIcon? _tray;
    private MainWindow? _window;
    private HidEventListener? _events;
    private DispatcherTimer? _eventsRestart;
    private OsdWindow? _osd;
    private UpdateRelease? _availableUpdate;

    internal AppSettings Settings => _settings!;
    internal MouseService MouseService => _mouseService!;
    internal CmfHeadphoneService CmfService => _cmfService!;
    internal GalaxyBudsService BudsService => _budsService!;
    internal UpdateRelease? AvailableUpdate => _availableUpdate;

    internal event EventHandler? AvailableUpdateChanged;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool HasArg(string name) => e.Args.Contains(name, StringComparer.OrdinalIgnoreCase);
        var trayOnly = HasArg("--tray");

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
            (_, _) => Dispatcher.BeginInvoke(() => ShowMainWindow(TrayPageTarget.Home)), null, Timeout.Infinite, executeOnlyOnce: false);
        _exitWait = ThreadPool.RegisterWaitForSingleObject(_exitEvent,
            (_, _) => Dispatcher.BeginInvoke(ExitApp), null, Timeout.Infinite, executeOnlyOnce: true);

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "DeskHub", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        _settings = AppSettings.Load();
        Loc.Apply(_settings.Language);
        ThemeManager.Apply(_settings.Theme);

        _mouseService = new MouseService(_settings);
        _cmfService = new CmfHeadphoneService(_settings);
        _budsService = new GalaxyBudsService(_settings);

        _tray = new TrayIcon();
        _tray.SetAncHotkeyEnabled(_settings.AncHotkeyEnabled);
        _tray.SettingsChanged += (_, _) => ThemeManager.Refresh();

        var themeCheck = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(1) };
        themeCheck.Tick += (_, _) => ThemeManager.Refresh();
        themeCheck.Start();

        _tray.OpenPageRequested += (_, page) => ShowMainWindow(page);
        _tray.RefreshRequested += async (_, _) => await RefreshAllDevicesAsync();
        _tray.ExitRequested += (_, _) => ExitApp();
        _tray.AncHotkeyPressed += async (_, _) => await CycleActiveHeadsetAncAsync();

        // Tray quick-control actions
        _tray.CmfAncSelected += async (_, mode) =>
        {
            if (await _cmfService.SetAncModeAsync(mode, fromUserUi: true) && _settings.ShowAncOsd)
            {
                ShowCmfAncOsd(mode);
            }
        };
        _tray.CmfLowLatencyToggled += async (_, enabled) => await _cmfService.SetLowLatencyAsync(enabled);
        _tray.CmfDisconnectRequested += async (_, _) => await _cmfService.DisconnectAsync();

        _tray.BudsNoiseSelected += async (_, mode) =>
        {
            if (await _budsService.SetNoiseModeAsync(mode, fromUserUi: true) && _settings.ShowAncOsd)
            {
                ShowBudsNoiseOsd(mode);
            }
        };
        _tray.BudsGamingToggled += async (_, enabled) => await _budsService.SetGamingModeAsync(enabled);
        _tray.BudsTouchLockToggled += async (_, locked) => await _budsService.SetTouchpadLockAsync(locked);
        _tray.BudsDisconnectRequested += async (_, _) => await _budsService.DisconnectAsync();

        // Sleep / wake & USB/Bluetooth device changes
        _tray.Resumed += (_, _) =>
        {
            _mouseService.OnResumed();
            _cmfService.OnResumed();
            _budsService.OnResumed();
            _eventsRestart!.Stop();
            _eventsRestart.Start();
        };
        _tray.DevicesChanged += (_, _) =>
        {
            _mouseService.OnDevicesChanged();
            _cmfService.OnDevicesChanged();
            _budsService.OnDevicesChanged();
            _eventsRestart!.Stop();
            _eventsRestart.Start();
        };

        _mouseService.Changed += (_, _) => UpdateTray();
        _cmfService.Changed += (_, _) => UpdateTray();
        _budsService.Changed += (_, _) => UpdateTray();

        Loc.Changed += async (_, _) =>
        {
            UpdateTray();
            await _mouseService.RefreshBatteryAsync();
        };

        // OSD triggers: mouse DPI, headset connect, and on-device hardware ANC changes
        _mouseService.DpiChanged += (_, change) =>
        {
            if (_settings.ShowDpiOsd)
            {
                var color = change.Stage is { } stage ? StageColors.For(stage) : (Color?)null;
                EnsureOsd().ShowDpi(change, color);
            }
        };
        _cmfService.AncChangedByDevice += (_, mode) =>
        {
            if (_settings.ShowAncOsd)
            {
                ShowCmfAncOsd(mode);
            }
        };
        _budsService.NoiseModeChangedByDevice += (_, mode) =>
        {
            if (_settings.ShowAncOsd)
            {
                ShowBudsNoiseOsd(mode);
            }
        };
        _cmfService.HeadsetConnected += (_, pct) =>
        {
            if (_settings.ShowConnectOsd)
            {
                var text = pct is { } p ? $"CMF Pro · {Loc.Percent(p)}" : "CMF Headphone Pro";
                EnsureOsd().ShowToast("\uE7F6", text, ConnectColor);
            }
        };
        _budsService.BudsConnected += (_, state) =>
        {
            if (_settings.ShowConnectOsd)
            {
                var parts = new List<string>();
                if (state.BatteryLeft is { } l) parts.Add($"L {Loc.Percent(l)}");
                if (state.BatteryRight is { } r) parts.Add($"R {Loc.Percent(r)}");
                var text = parts.Count > 0 ? $"Buds 2 · {string.Join(" · ", parts)}" : "Galaxy Buds 2";
                EnsureOsd().ShowToast("\uE95B", text, ConnectColor);
            }
        };

        // Low-battery notifications for all 3 devices
        _mouseService.LowBattery += (_, percent) => _tray.ShowNotification(
            Loc.T("LowBatteryTitle"), Loc.F("LowBatteryText", percent));
        _cmfService.LowBattery += (_, percent) => _tray.ShowNotification(
            Loc.T("HeadphoneLowBatteryTitle"), Loc.F("HeadphoneLowBatteryText", percent));
        _budsService.LowBattery += (_, info) => _tray.ShowNotification(
            Loc.T("BudsLowBatteryTitle"), Loc.F("BudsLowBatteryText", info.Side, info.Percent));

        // Receiver HID event listener for mouse DPI button
        _events = new HidEventListener();
        _events.ReportReceived += _ => _mouseService.OnDeviceEvent();
        _eventsRestart = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _eventsRestart.Tick += (_, _) =>
        {
            _eventsRestart.Stop();
            _events.Restart();
        };
        _events.Restart();
        _mouseService.Reconnected += (_, _) => _events.Restart();

        if (_settings.ShowDpiOsd || _settings.ShowAncOsd || _settings.ShowConnectOsd)
        {
            EnsureOsd();
        }

        UpdateTray();

        try
        {
            StartupRegistration.RepairIfMoved();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
        }

        _mouseService.Start();
        _cmfService.Start();
        _budsService.Start();

        if (trayOnly)
        {
            ScheduleTrim(TimeSpan.FromSeconds(10), "start-up (tray)");
        }
        else
        {
            ShowMainWindow(TrayPageTarget.Home);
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

    private async Task CheckForUpdatesSilentAsync()
    {
        try
        {
            var release = await UpdateService.CheckForUpdateAsync();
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
        if (string.IsNullOrEmpty(release.AssetUrl))
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(release.ReleaseUrl) { UseShellExecute = true });
            return;
        }
        var downloaded = await UpdateService.DownloadAssetAsync(release, progress);
        UpdateService.LaunchDownloadedUpdate(downloaded);
    }

    internal void ApplySettingsChanged()
    {
        if (_settings is null || _tray is null)
        {
            return;
        }
        _tray.SetAncHotkeyEnabled(_settings.AncHotkeyEnabled);
        UpdateTray();
    }

    internal async Task RefreshAllDevicesAsync()
    {
        if (_mouseService is null || _cmfService is null || _budsService is null)
        {
            return;
        }
        await Task.WhenAll(
            _mouseService.RefreshBatteryAsync(),
            _cmfService.RefreshAsync(),
            _budsService.RefreshAsync());
        UpdateTray();
    }

    private async Task CycleActiveHeadsetAncAsync()
    {
        if (_cmfService is null || _budsService is null || _settings is null)
        {
            return;
        }
        if (_cmfService.Connected)
        {
            var next = await _cmfService.CycleAncModeAsync();
            if (next is { } mode && _settings.ShowAncOsd)
            {
                ShowCmfAncOsd(mode);
            }
        }
        else if (_budsService.Connected)
        {
            var next = await _budsService.CycleNoiseModeAsync();
            if (next is { } mode && _settings.ShowAncOsd)
            {
                ShowBudsNoiseOsd(mode);
            }
        }
    }

    private void ShowCmfAncOsd(NothingAncMode mode)
    {
        var color = mode switch
        {
            NothingAncMode.Off => AncOffColor,
            NothingAncMode.Transparency => AmbientColor,
            _ => AncOnColor,
        };
        EnsureOsd().ShowToast("\uE7F6", $"CMF Pro · {Loc.NothingAncName(mode)}", color);
    }

    private void ShowBudsNoiseOsd(BudsNoiseMode mode)
    {
        var color = mode switch
        {
            BudsNoiseMode.Off => AncOffColor,
            BudsNoiseMode.Ambient => AmbientColor,
            _ => AncOnColor,
        };
        EnsureOsd().ShowToast("\uE95B", $"Buds 2 · {Loc.BudsNoiseName(mode)}", color);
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

    internal void ShowMainWindow(TrayPageTarget page = TrayPageTarget.Home)
    {
        if (_mouseService is null || _cmfService is null || _budsService is null || _settings is null)
        {
            return;
        }

        if (_window is null)
        {
            _window = new MainWindow(_settings, _mouseService, _cmfService, _budsService)
            {
                ThemeMode = ThemeManager.Current,
            };
            _window.Closed += (_, _) =>
            {
                _window = null;
                _mouseService.SetFastPolling(false);
                ScheduleTrim(TimeSpan.FromSeconds(2), "window closed");
            };
            _window.NavigateTo(page);
            _window.Show();
            LogMemoryLater(TimeSpan.FromSeconds(3), "window open");
        }
        else
        {
            _window.NavigateTo(page);
        }

        if (_window.WindowState == WindowState.Minimized)
        {
            _window.WindowState = WindowState.Normal;
        }
        _window.Activate();
        _mouseService.SetFastPolling(true);
    }

    internal void UpdateTray()
    {
        if (_tray is null || _mouseService is null || _cmfService is null || _budsService is null || _settings is null)
        {
            return;
        }

        // Mouse summary
        var mouseThreshold = _mouseService.Snapshot?.LowBatteryPercent ?? 10;
        var mouseLive = _mouseService.Connected ? _mouseService.Battery : null;
        var mouseShown = mouseLive ?? (_mouseService.ReceiverPresent ? _mouseService.Battery : null);
        var mouseLow = mouseShown is { } mb && mb <= mouseThreshold;
        var viperLine = mouseLive is { } livePct
            ? $"Viper V3 · {Loc.Percent(livePct)}"
            : mouseShown is { } lastPct
                ? $"Viper V3 · {Loc.Percent(lastPct)} ({Loc.T("Disconnected")})"
                : $"Viper V3 · {_mouseService.Status}";

        // CMF Headphone Pro summary
        var audioThreshold = _settings.AudioLowBatteryPercent;
        var cmfBat = _cmfService.Connected ? _cmfService.State.BatteryPercent : null;
        var cmfLow = cmfBat is { } cb && !_cmfService.State.IsCharging && cb <= audioThreshold;
        var cmfLine = _cmfService.Connected
            ? (cmfBat is { } cp ? $"CMF Headphone Pro · {Loc.Percent(cp)}" : $"CMF Headphone Pro · {Loc.T("Connected")}")
            : $"CMF Headphone Pro · {_cmfService.StatusText}";

        // Galaxy Buds 2 summary
        var budsState = _budsService.State;
        var budsMin = _budsService.Connected ? budsState.LowestBudBattery : null;
        var budsLow = _budsService.Connected && (
            (budsState.BatteryLeft is { } bl && !budsState.IsLeftCharging && bl <= audioThreshold) ||
            (budsState.BatteryRight is { } br && !budsState.IsRightCharging && br <= audioThreshold));

        string budsLine;
        if (_budsService.Connected)
        {
            var parts = new List<string>();
            if (budsState.BatteryLeft is { } l) parts.Add($"L {Loc.Percent(l)}");
            if (budsState.BatteryRight is { } r) parts.Add($"R {Loc.Percent(r)}");
            if (budsState.BatteryCase is { } c) parts.Add($"{Loc.T("CaseBattery")} {Loc.Percent(c)}");
            budsLine = parts.Count > 0
                ? $"Galaxy Buds 2 · {string.Join(" · ", parts)}"
                : $"Galaxy Buds 2 · {Loc.T("Connected")}";
        }
        else
        {
            budsLine = $"Galaxy Buds 2 · {_budsService.StatusText}";
        }

        // Compact hover tooltip (Win32 szTip max 127 chars)
        var tipLines = new List<string>();
        if (mouseShown is { } mp) tipLines.Add($"Viper V3: {Loc.Percent(mp)}");
        if (cmfBat is { } hp) tipLines.Add($"CMF Pro: {Loc.Percent(hp)}");
        if (_budsService.Connected && (budsState.BatteryLeft is not null || budsState.BatteryRight is not null))
        {
            var lText = budsState.BatteryLeft is { } l ? $"L {Loc.Percent(l)}" : "";
            var rText = budsState.BatteryRight is { } r ? $"R {Loc.Percent(r)}" : "";
            tipLines.Add($"Buds 2: {string.Join(" ", new[] { lText, rText }.Where(x => x.Length > 0))}");
        }
        var tooltip = tipLines.Count > 0 ? "DeskHub\n" + string.Join("\n", tipLines) : "DeskHub";

        // Optional pinned battery % on the tray icon
        int? pinnedPct = null;
        var pinnedLow = false;
        var pinnedStale = false;
        switch (_settings.TrayPinnedDevice)
        {
            case TrayPinnedDevice.Viper:
                pinnedPct = mouseShown;
                pinnedLow = mouseLow;
                pinnedStale = mouseLive is null && mouseShown is not null;
                break;
            case TrayPinnedDevice.CmfHeadphonePro:
                pinnedPct = cmfBat;
                pinnedLow = cmfLow;
                break;
            case TrayPinnedDevice.GalaxyBuds2:
                pinnedPct = budsMin;
                pinnedLow = budsLow;
                break;
        }

        var menuState = new TrayMenuState(
            Tooltip: tooltip,
            AnyLowBattery: mouseLow || cmfLow || budsLow,
            PinnedPercent: pinnedPct,
            PinnedLow: pinnedLow,
            PinnedStale: pinnedStale,
            ViperLine: viperLine,
            CmfLine: cmfLine,
            CmfConnected: _cmfService.Connected,
            CmfAnc: _cmfService.State.AncMode,
            CmfLowLatency: _cmfService.State.LowLatency == true,
            BudsLine: budsLine,
            BudsConnected: _budsService.Connected,
            BudsNoise: budsState.NoiseMode,
            BudsGamingMode: budsState.GamingMode,
            BudsTouchLocked: budsState.Touch.Locked);

        _tray.Update(menuState);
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
            if (_mouseService is null)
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
        _window?.Close();
        _osd?.Close();
        _events?.Dispose();
        _tray?.Dispose();
        _tray = null;
        _cmfService?.Dispose();
        _budsService?.Dispose();
        _mouseService?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _showWait?.Unregister(null);
        _exitWait?.Unregister(null);
        _exitEvent?.Dispose();
        _events?.Dispose();
        _tray?.Dispose();
        _cmfService?.Dispose();
        _budsService?.Dispose();
        _mouseService?.Dispose();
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
