using System.Runtime;
using System.Windows;
using System.Windows.Threading;
using ViperControl.Native;
using ViperControl.Services;
using ViperControl.Tray;

namespace ViperControl;

public partial class App : Application
{
    private const string InstanceName = @"Local\ViperControl.SingleInstance";
    private const string ShowEventName = @"Local\ViperControl.Show";

    private Mutex? _instance;
    private EventWaitHandle? _showEvent;
    private RegisteredWaitHandle? _showWait;
    private MouseService? _service;
    private TrayIcon? _tray;
    private MainWindow? _window;
    private HidEventListener? _events;
    private DispatcherTimer? _eventsRestart;
    private DpiOsdWindow? _osd;

    internal MouseService Service => _service!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var trayOnly = e.Args.Contains("--tray", StringComparer.OrdinalIgnoreCase);

        _instance = new Mutex(initiallyOwned: true, InstanceName, out var isFirst);
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        if (!isFirst)
        {
            // Already running: bring that window up instead (unless this is the login launch).
            if (!trayOnly)
            {
                _showEvent.Set();
            }
            Shutdown();
            return;
        }

        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent,
            (_, _) => Dispatcher.BeginInvoke(ShowMainWindow), null, Timeout.Infinite, executeOnlyOnce: false);

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "Viper Control", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        var settings = AppSettings.Load();
        Loc.Apply(settings.Language);
        ThemeManager.Apply(settings.Theme);
        _service = new MouseService(settings);
        _tray = new TrayIcon();
        _tray.SettingsChanged += (_, _) => ThemeManager.Refresh();
        // Safety net for theme tools that change the setting without a broadcast.
        var themeCheck = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(1) };
        themeCheck.Tick += (_, _) => ThemeManager.Refresh();
        themeCheck.Start();
        _tray.OpenRequested += (_, _) => ShowMainWindow();
        _tray.RefreshRequested += async (_, _) => await _service.RefreshBatteryAsync();
        _tray.ExitRequested += (_, _) => ExitApp();
        _tray.DevicesChanged += (_, _) =>
        {
            _service.OnDevicesChanged();
            _eventsRestart!.Stop();
            _eventsRestart.Start();
        };
        _service.Changed += (_, _) => UpdateTray();
        // New language: re-read the battery so status text and the tray tooltip are rebuilt in it.
        Loc.Changed += async (_, _) => await _service.RefreshBatteryAsync();
        _service.DpiChanged += (_, change) =>
        {
            if (_service.Settings.ShowDpiOsd)
            {
                if (_osd is null)
                {
                    _osd = new DpiOsdWindow { ThemeMode = ThemeManager.Current };
                    _osd.Hidden += (_, _) => ScheduleTrim(TimeSpan.FromSeconds(3), "flyout hidden");
                    _osd.Prepare();
                }
                var color = change.Stage is { } stage
                    ? StageColors.Parse(StageColors.For(_service.Settings, stage))
                    : (System.Windows.Media.Color?)null;
                _osd.ShowChange(change, color);
            }
        };

        // The DPI button is noticed through the receiver's event reports.
        _events = new HidEventListener();
        _events.ReportReceived += _ => _service.OnDeviceEvent();
        _eventsRestart = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _eventsRestart.Tick += (_, _) =>
        {
            _eventsRestart.Stop();
            _events.Restart();
        };
        _events.Restart();

        // Draw the DPI flyout once now (off-screen) so its first appearance never flashes.
        if (_service.Settings.ShowDpiOsd)
        {
            _osd = new DpiOsdWindow { ThemeMode = ThemeManager.Current };
            _osd.Hidden += (_, _) => ScheduleTrim(TimeSpan.FromSeconds(3), "flyout hidden");
            _osd.Prepare();
        }
        _service.LowBattery += (_, percent) => _tray.ShowNotification(
            Loc.T("LowBatteryTitle"), Loc.F("LowBatteryText", percent));
        UpdateTray();

        try
        {
            StartupRegistration.RepairIfMoved();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
        }

        _service.Start();

        if (trayOnly)
        {
            ScheduleTrim(TimeSpan.FromSeconds(10), "start-up (tray)");
        }
        else
        {
            ShowMainWindow();
        }

        // Memory snapshots: once things settle, then hourly while running.
        LogMemoryLater(TimeSpan.FromSeconds(8), "started");
        var hourly = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromHours(1) };
        hourly.Tick += (_, _) => MemoryLog.Write(_window is null ? "hourly (tray only)" : "hourly (window open)");
        hourly.Start();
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

    internal void ShowMainWindow()
    {
        if (_service is null)
        {
            return;
        }

        if (_window is null)
        {
            _window = new MainWindow(_service) { ThemeMode = ThemeManager.Current };
            _window.Closed += (_, _) =>
            {
                _window = null;
                _service.SetFastPolling(false);
                ScheduleTrim(TimeSpan.FromSeconds(2), "window closed");
            };
            _window.Show();
            LogMemoryLater(TimeSpan.FromSeconds(3), "window open");
        }

        if (_window.WindowState == WindowState.Minimized)
        {
            _window.WindowState = WindowState.Normal;
        }
        _window.Activate();
        _service.SetFastPolling(true);
    }

    private void UpdateTray()
    {
        if (_tray is null || _service is null)
        {
            return;
        }

        var threshold = _service.Snapshot?.LowBatteryPercent ?? 10;
        var battery = _service.Connected ? _service.Battery : null;
        var tooltip = battery is { } b
            ? "Viper V3 HyperSpeed\n" + Loc.F("TrayBattery", b)
            : $"Viper V3 HyperSpeed\n{_service.Status}" +
              (_service.Battery is { } last ? Loc.F("TrayLastSeen", last) : string.Empty);
        _tray.Update(battery, battery <= threshold, tooltip);
    }

    /// <summary>
    /// Give memory back once the window is gone: the tray icon alone needs very little.
    /// </summary>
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

    private void ExitApp()
    {
        _window?.Close();
        _osd?.Close();
        _events?.Dispose();
        _tray?.Dispose();
        _tray = null;
        _service?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _showWait?.Unregister(null);
        _events?.Dispose();
        _tray?.Dispose();
        _service?.Dispose();
        _showEvent?.Dispose();
        if (_instance is not null)
        {
            try
            {
                _instance.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Second instance never owned it.
            }
            _instance.Dispose();
        }
        base.OnExit(e);
    }
}
