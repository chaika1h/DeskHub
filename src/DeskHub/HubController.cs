using System.Runtime;
using System.Windows.Threading;
using DeskHub.Core.Devices;
using DeskHub.Core.Drawing;
using DeskHub.Native;
using DeskHub.Services;
using DeskHub.Tray;

namespace DeskHub;

/// <summary>What <see cref="HubController"/> needs from the process hosting it.</summary>
internal interface IHubShell
{
    bool IsWindowOpen { get; }
    void OpenWindow(HubPage page, string? deviceId = null);

    /// <summary>Shows or hides the quick controls next to a screen position (physical pixels).</summary>
    void ToggleQuickPanel(int x, int y);
    void Exit();
}

/// <summary>
/// Everything DeskHub does without a window: devices, auto-profiles, tray icon, hotkeys and on-screen
/// toasts. Shared by the tray process and the windowed app, so it must not use any WPF UI types;
/// only the message loop (<see cref="Dispatcher"/>) is allowed.
/// </summary>
internal sealed class HubController : IDisposable
{
    private static readonly Rgba AncOnColor = new(0x2F, 0x80, 0xED);
    private static readonly Rgba AmbientColor = new(0x16, 0xA3, 0x94);
    private static readonly Rgba AncOffColor = new(0x88, 0x88, 0x88);
    private static readonly Rgba ConnectColor = new(0x22, 0xC5, 0x5E);

    /// <summary>
    /// After one DeskHub process takes over from another, every device reconnects. The previous process
    /// already announced them, so repeats are dropped for this long.
    /// </summary>
    private static readonly TimeSpan HandoffQuietTime = TimeSpan.FromSeconds(15);

    private readonly IHubShell? _shell;
    private readonly List<DispatcherTimer> _timers = [];
    private TrayIcon? _tray;
    private OsdToast? _osd;
    private DateTime _quietUntilUtc = DateTime.MinValue;
    private bool _disposed;

    public HubController(IHubShell shell, AppSettings settings)
    {
        _shell = shell;
        Settings = settings;
        Devices = new DeviceManager(settings);
        Audio = new AudioEndpointService();
        Profiles = new AutoProfileService(settings, Devices, Audio);
    }

    /// <summary>For UI tests: wraps existing services without a tray icon, hotkeys or timers.</summary>
    public HubController(AppSettings settings, DeviceManager devices, AudioEndpointService audio, AutoProfileService profiles)
    {
        Settings = settings;
        Devices = devices;
        Audio = audio;
        Profiles = profiles;
    }

    public AppSettings Settings { get; }
    public DeviceManager Devices { get; }
    public AudioEndpointService Audio { get; }
    public AutoProfileService Profiles { get; }

    public void Start(bool afterHandoff, bool repairStartupEntry)
    {
        if (afterHandoff)
        {
            _quietUntilUtc = DateTime.UtcNow + HandoffQuietTime;
        }

        Profiles.ToastRequested += (_, toast) =>
        {
            if (Settings.ShowConnectOsd && !IsQuiet)
            {
                Osd.Show(toast.Glyph, toast.Text, AncOnColor);
            }
        };

        StartTray();
        StartDeviceEvents();

        if (repairStartupEntry)
        {
            try
            {
                StartupRegistration.RepairIfMoved();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
            {
            }
        }

        Devices.Initialize();
        Profiles.Start();
        UpdateTray();
    }

    private void StartTray()
    {
        var tray = _tray = new TrayIcon();
        tray.SetHotkeys(Settings.EffectiveAncHotkey, Settings.EffectiveGamingHotkey, Settings.EffectiveFlyoutHotkey);
        tray.SettingsChanged += (_, _) => ThemeManager.Refresh();
        ThemeManager.ThemeChanged += OnThemeChanged;
        Every(TimeSpan.FromMinutes(1), () =>
        {
            ThemeManager.Refresh();
            tray.RefreshThemeIfChanged();
        });

        tray.OpenHomeRequested += (_, _) => _shell!.OpenWindow(HubPage.Home);
        tray.LeftClicked += (_, pt) =>
        {
            if (Settings.LeftClickOpensFlyout)
            {
                _shell!.ToggleQuickPanel(pt.X, pt.Y);
            }
            else
            {
                _shell!.OpenWindow(HubPage.Home);
            }
        };
        tray.DoubleClicked += (_, _) => _shell!.OpenWindow(HubPage.Home);
        tray.ContextMenuRequested += (_, pt) => _shell!.ToggleQuickPanel(pt.X, pt.Y);
        tray.AddDeviceRequested += (_, _) => _shell!.OpenWindow(HubPage.AddDevice);
        tray.OpenDeviceRequested += (_, id) => _shell!.OpenWindow(HubPage.Device, id);
        tray.RefreshRequested += async (_, _) => await RefreshAllDevicesAsync();
        tray.ExitRequested += (_, _) => _shell!.Exit();
        tray.AncHotkeyPressed += async (_, _) => await CycleActiveHeadsetAncAsync();
        tray.GamingHotkeyPressed += async (_, _) => await ToggleActiveGamingModeAsync();
        tray.FlyoutHotkeyPressed += (_, _) =>
        {
            var (area, scale) = Gdi.PrimaryMonitor();
            _shell!.ToggleQuickPanel(area.Right - (int)Math.Round(40 * scale), area.Bottom);
        };

        // Dynamic per-device tray quick-control actions (capability-driven)
        tray.DeviceAncOptionSelected += async (_, args) =>
        {
            if (Devices.FindById(args.DeviceId) is { Anc: { } anc } dev &&
                await anc.SelectMenuOptionAsync(args.OptionId) is { } change)
            {
                ShowNoiseControlOsd(dev.DisplayName, change);
            }
        };
        tray.DeviceGamingToggled += async (_, args) =>
        {
            if (Devices.FindById(args.DeviceId)?.GamingMode is { } gaming)
            {
                await gaming.SetGamingModeAsync(args.Enabled);
            }
        };
        tray.DeviceTouchLockToggled += async (_, args) =>
        {
            if (Devices.FindById(args.DeviceId)?.TouchpadLock is { } touchLock)
            {
                await touchLock.SetTouchpadLockAsync(args.Locked);
            }
        };
        tray.DeviceDisconnectRequested += async (_, id) =>
        {
            if (Devices.FindById(id) is { } dev)
            {
                await dev.DisconnectAsync();
            }
        };

        // Sleep / wake & USB/Bluetooth device changes
        tray.Resumed += (_, _) => Devices.OnResumed();
        tray.DevicesChanged += (_, _) => Devices.OnDevicesChanged();
    }

    private void StartDeviceEvents()
    {
        Devices.RosterChanged += (_, _) => UpdateTray();
        Devices.DeviceUpdated += (_, _) => UpdateTray();
        Loc.Changed += OnLanguageChanged;

        // OSD triggers: mouse DPI, headset connect, and on-device hardware ANC changes
        Devices.DpiChanged += (_, args) =>
        {
            if (Settings.ShowDpiOsd)
            {
                Osd.ShowDpi(args.Change, args.Change.Stage is { } stage ? StageColors.For(stage) : null);
            }
        };
        Devices.AncModeChanged += (_, args) => ShowNoiseControlOsd(args.Device.DisplayName, args.Change);
        Devices.ConnectedToastRequested += (_, toast) =>
        {
            if (Settings.ShowConnectOsd && !IsQuiet)
            {
                Osd.Show(toast.Glyph, toast.Text, ConnectColor);
            }
        };
        Devices.LowBatteryNotification += (_, notif) =>
        {
            if (!IsQuiet)
            {
                _tray?.ShowNotification(notif.Title, notif.Body);
            }
        };
    }

    private bool IsQuiet => DateTime.UtcNow < _quietUntilUtc;

    private OsdToast Osd
    {
        get
        {
            if (_osd is null)
            {
                _osd = new OsdToast();
                _osd.Hidden += (_, _) => ScheduleTrim(TimeSpan.FromSeconds(3), "flyout hidden");
            }
            return _osd;
        }
    }

    private void OnThemeChanged(object? sender, EventArgs e) => _osd?.ApplyBackdrop();

    private async void OnLanguageChanged(object? sender, EventArgs e)
    {
        UpdateTray();
        await Devices.RefreshAllAsync();
    }

    public (bool AncOk, bool GamingOk, bool FlyoutOk) ApplySettingsChanged()
    {
        if (_tray is null)
        {
            return (true, true, true);
        }
        var result = _tray.SetHotkeys(Settings.EffectiveAncHotkey, Settings.EffectiveGamingHotkey, Settings.EffectiveFlyoutHotkey);
        Profiles.OnProfilesChanged();
        UpdateTray();
        return result;
    }

    public async Task RefreshAllDevicesAsync()
    {
        await Devices.RefreshAllAsync();
        UpdateTray();
    }

    /// <summary>Shows the native tray menu, which works without WPF.</summary>
    public void ShowTrayMenu(int x, int y) => _tray?.ShowMenu(x, y);

    private async Task CycleActiveHeadsetAncAsync()
    {
        var preferred = Audio.PickPreferredAudioDevice(Devices.Devices, d => d.SupportsAncCycle);
        if (await Devices.CycleActiveAncAsync(preferred) is { } result)
        {
            ShowNoiseControlOsd(result.Device.DisplayName, result.Change);
        }
    }

    private async Task ToggleActiveGamingModeAsync()
    {
        var preferred = Audio.PickPreferredAudioDevice(Devices.Devices, d => d.SupportsGamingToggle);
        if (await Devices.ToggleActiveGamingModeAsync(preferred) is not { } result || !Settings.ShowAncOsd)
        {
            return;
        }
        var text = Loc.F(result.Enabled ? "GamingModeOnToast" : "GamingModeOffToast", result.Device.DisplayName);
        Osd.Show("\uE7FC", text, result.Enabled ? AncOnColor : AncOffColor);
    }

    public void ShowNoiseControlOsd(string name, NoiseControlChange change)
    {
        if (!Settings.ShowAncOsd || _disposed)
        {
            return;
        }
        var color = change.Mode switch
        {
            NoiseControlMode.Off => AncOffColor,
            NoiseControlMode.Ambient => AmbientColor,
            _ => AncOnColor,
        };
        Osd.Show(change.OsdGlyph, $"{name} · {change.DisplayLabel}", color);
    }

    public void UpdateTray()
    {
        if (_tray is null || _disposed)
        {
            return;
        }

        var entries = new List<TrayDeviceEntry>(Devices.Devices.Count);
        var tipLines = new List<string>();
        var anyLow = false;

        foreach (var d in Devices.Devices)
        {
            if (d.IsLowBattery)
            {
                anyLow = true;
            }
            if (d.TrayTooltipLine is { } tip)
            {
                tipLines.Add(tip);
            }

            var ancOptions = d.Anc?.GetMenuOptions() ?? [];
            var gamingCap = d.GamingMode;
            var touchLock = d.TouchpadLock;

            entries.Add(new TrayDeviceEntry(
                DeviceId: d.Id,
                DisplayName: d.DisplayName,
                SummaryLine: d.TraySummaryLine,
                Connected: d.Connected,
                SupportsDisconnect: d.SupportsDisconnect,
                AncOptions: ancOptions,
                SupportsGamingMode: gamingCap is not null,
                GamingLabel: gamingCap is not null ? Loc.T(gamingCap.ToggleLabelKey) : null,
                IsGamingModeEnabled: gamingCap?.IsGamingModeEnabled == true,
                SupportsTouchpadLock: touchLock is not null,
                IsTouchpadLocked: touchLock?.IsTouchpadLocked == true));
        }

        var pinned = FindPinnedDevice();
        _tray.Update(new TrayMenuState(
            Tooltip: tipLines.Count > 0 ? "DeskHub\n" + string.Join("\n", tipLines) : "DeskHub",
            AnyLowBattery: anyLow,
            PinnedPercent: pinned?.SummaryBatteryPercent,
            PinnedLow: pinned?.IsLowBattery == true,
            PinnedStale: pinned?.IsBatteryStale == true,
            Devices: entries));
    }

    private DeskDevice? FindPinnedDevice()
    {
        if (!string.Equals(Settings.TrayPinnedDeviceId, AppSettings.LowestBatteryPinId, StringComparison.Ordinal))
        {
            return Devices.FindById(Settings.TrayPinnedDeviceId);
        }
        return Devices.Devices
            .Where(d => d.SummaryBatteryPercent is not null)
            .OrderByDescending(d => d.Connected)
            .ThenBy(d => d.SummaryBatteryPercent)
            .FirstOrDefault();
    }

    /// <summary>Gets ready for another DeskHub process to take over the devices.</summary>
    public async Task SuspendForHandoffAsync()
    {
        // Don't let an unresponsive device keep the other process waiting.
        await Task.WhenAny(Profiles.SuspendAsync(), Task.Delay(TimeSpan.FromSeconds(3)));
    }

    public void ScheduleTrim(TimeSpan delay, string reason) => After(delay, () =>
    {
        if (_shell?.IsWindowOpen != false)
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
    });

    public void LogMemoryUse()
    {
        After(TimeSpan.FromSeconds(8), () => MemoryLog.Write("started"));
        Every(TimeSpan.FromHours(1), () => MemoryLog.Write(_shell?.IsWindowOpen == true ? "hourly (window open)" : "hourly (tray only)"));
    }

    public void After(TimeSpan delay, Action action)
    {
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = delay };
        _timers.Add(timer);
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _timers.Remove(timer);
            action();
        };
        timer.Start();
    }

    private void Every(TimeSpan interval, Action action)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = interval };
        _timers.Add(timer);
        timer.Tick += (_, _) => action();
        timer.Start();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        ThemeManager.ThemeChanged -= OnThemeChanged;
        Loc.Changed -= OnLanguageChanged;
        foreach (var timer in _timers)
        {
            timer.Stop();
        }
        _timers.Clear();
        _osd?.Dispose();
        Profiles.Dispose();
        Audio.Dispose();
        _tray?.Dispose();
        Devices.Dispose();
    }
}
