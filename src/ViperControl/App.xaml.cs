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
    private const string ExitEventName = @"Local\ViperControl.Exit";

    private Mutex? _instance;
    private EventWaitHandle? _showEvent;
    private RegisteredWaitHandle? _showWait;
    private EventWaitHandle? _exitEvent;
    private RegisteredWaitHandle? _exitWait;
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

        if (!isFirst)
        {
            if (HasArg("--replace"))
            {
                // Started by an install or update: wait for the copy that launched us to exit.
                if (!WaitForInstance(TimeSpan.FromSeconds(20)))
                {
                    Shutdown();
                    return;
                }
            }
            else if (!Installer.IsRunningInstalled && Installer.IsInstalled && !trayOnly)
            {
                // A newly downloaded copy while the installed one runs: offer to update it.
                Loc.Apply(AppSettings.Load().Language);
                var answer = MessageBox.Show(Loc.T("UpdatePrompt"), "Viper Control",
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
                // Already running: bring that window up instead (unless this is the login launch).
                if (!trayOnly)
                {
                    _showEvent.Set();
                }
                Shutdown();
                return;
            }
        }

        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent,
            (_, _) => Dispatcher.BeginInvoke(ShowMainWindow), null, Timeout.Infinite, executeOnlyOnce: false);
        // Lets an update or uninstall close this copy cleanly.
        _exitWait = ThreadPool.RegisterWaitForSingleObject(_exitEvent,
            (_, _) => Dispatcher.BeginInvoke(ExitApp), null, Timeout.Infinite, executeOnlyOnce: true);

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
        // After sleep the receiver handles (settings and DPI events) can be stale: reopen both.
        _tray.Resumed += (_, _) =>
        {
            _service.OnResumed();
            _eventsRestart!.Stop();
            _eventsRestart.Start();
        };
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
                    ? StageColors.For(stage)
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
        // When the mouse answers again after a lost connection, the event channel may have
        // died with it, so reopen it too (otherwise the DPI flyout would stop appearing).
        _service.Reconnected += (_, _) => _events.Restart();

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
        // While the mouse is only asleep or briefly unreachable, keep showing the last reading
        // (dimmed) rather than the placeholder: the battery hasn't changed in the meantime.
        // The placeholder is for "no receiver" or "nothing read yet".
        var live = _service.Connected ? _service.Battery : null;
        var shown = live ?? (_service.ReceiverPresent ? _service.Battery : null);
        var tooltip = live is { } b
            ? "Viper V3 HyperSpeed\n" + Loc.F("TrayBattery", b)
            : $"Viper V3 HyperSpeed\n{_service.Status}" +
              (_service.Battery is { } last ? Loc.F("TrayLastSeen", last) : string.Empty);
        _tray.Update(shown, shown <= threshold, stale: live is null && shown is not null, tooltip);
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

    /// <summary>Waits until no other copy holds the single-instance lock; this copy then owns it.</summary>
    private bool WaitForInstance(TimeSpan timeout)
    {
        try
        {
            return _instance!.WaitOne(timeout);
        }
        catch (AbandonedMutexException)
        {
            return true; // the other copy ended without releasing it; we own it now
        }
    }

    /// <summary>Asks the running copy to exit and waits for it.</summary>
    private bool CloseRunningCopy()
    {
        _exitEvent!.Set();
        if (WaitForInstance(TimeSpan.FromSeconds(10)))
        {
            return true;
        }
        MessageBox.Show(Loc.T("CloseRunningFailed"), "Viper Control", MessageBoxButton.OK, MessageBoxImage.Warning);
        Shutdown();
        return false;
    }

    /// <summary>Copies this exe into the install folder, starts the installed copy and exits.</summary>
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
            MessageBox.Show(Loc.F("InstallFailed", ex.Message), "Viper Control", MessageBoxButton.OK, MessageBoxImage.Error);
            if (_service is null)
            {
                Shutdown();
            }
            return;
        }
        ExitApp();
    }

    private void RunUninstall(bool quiet, bool isFirst)
    {
        if (!quiet && MessageBox.Show(Loc.T("UninstallPrompt"), "Viper Control",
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
        _service?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _showWait?.Unregister(null);
        _exitWait?.Unregister(null);
        _exitEvent?.Dispose();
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
