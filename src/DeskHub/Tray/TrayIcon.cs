using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32;
using DeskHub.Core.Devices;
using DeskHub.Core.Input;
using DeskHub.Native;
using DeskHub.Services;

namespace DeskHub.Tray;

/// <summary>One device's live summary &amp; capability-driven quick controls rendered in the tray menu.</summary>
internal sealed record TrayDeviceEntry(
    string DeviceId,
    string DisplayName,
    string SummaryLine,
    bool Connected,
    bool SupportsDisconnect,
    IReadOnlyList<AncMenuOption> AncOptions,
    bool SupportsGamingMode,
    string? GamingLabel,
    bool IsGamingModeEnabled,
    bool SupportsTouchpadLock,
    bool IsTouchpadLocked);

/// <summary>Live snapshot passed to <see cref="TrayIcon"/> to render its tooltip and right-click menu.</summary>
internal sealed record TrayMenuState(
    string Tooltip,
    bool AnyLowBattery,
    int? PinnedPercent,
    bool PinnedLow,
    bool PinnedStale,
    IReadOnlyList<TrayDeviceEntry> Devices);

/// <summary>
/// A single combined notification-area icon for DeskHub with configurable left/right click
/// flyout triggers and customizable global hotkeys.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private const int CallbackMessage = 0x8000 + 1; // WM_APP + 1
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_DEVICECHANGE = 0x0219;
    private const int WM_ENDSESSION = 0x0016;
    private const int WM_SETTINGCHANGE = 0x001A;
    private const int WM_THEMECHANGED = 0x031A;
    private const int WM_DWMCOLORIZATIONCOLORCHANGED = 0x0320;
    private const int WM_NULL = 0x0000;
    private const int WM_POWERBROADCAST = 0x0218;
    private const int PBT_APMRESUMESUSPEND = 0x0007;
    private const int PBT_APMRESUMEAUTOMATIC = 0x0012;
    private const int PBT_POWERSETTINGCHANGE = 0x8013;

    private const int AncHotkeyId = 0x4448;    // 'DH'
    private const int GamingHotkeyId = 0x4449; // 'DI'
    private const int FlyoutHotkeyId = 0x444A; // 'DJ'

    private static readonly Guid ConsoleDisplayState = new("6FE69556-704A-47A0-8F24-C28D936FDA47");

    // Static menu command IDs
    private const int CmdOpenHome = 1;
    private const int CmdAddDevice = 2;
    private const int CmdRefresh = 3;
    private const int CmdExit = 4;

    // Dynamic per-device command ID blocks: Base + index * Stride + offset
    private const int DeviceCmdBase = 1000;
    private const int DeviceCmdStride = 20;
    private const int OffOpen = 0;
    private const int OffDisconnect = 1;
    private const int OffGaming = 2;
    private const int OffTouchLock = 3;
    private const int OffAncBase = 4;
    private const int MaxAncOptions = 12;

    private readonly NativeWindow _window;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly int _taskbarCreated;
    private readonly IntPtr _powerNotification;
    private readonly DispatcherTimer _themeSettleTimer;
    private RegistryKey? _personalizeKey;
    private AutoResetEvent? _personalizeEvent;
    private RegisteredWaitHandle? _personalizeWait;
    private IntPtr _icon;
    private bool _added;
    private volatile bool _disposed;
    private int _themeRefreshPending;
    private bool? _lastLightTaskbar;
    private bool _doubleClicking;
    private bool _ancHotkeyRegistered;
    private bool _gamingHotkeyRegistered;
    private bool _flyoutHotkeyRegistered;
    private int? _displayState;
    private TrayMenuState _state = new("DeskHub", false, null, false, false, []);

    public TrayIcon()
    {
        _taskbarCreated = NativeMethods.RegisterWindowMessage("TaskbarCreated");
        _window = new NativeWindow("DeskHubTray", NativeWindow.WS_POPUP, NativeMethods.WS_EX_TOOLWINDOW, WndProc);
        var guid = ConsoleDisplayState;
        _powerNotification = NativeMethods.RegisterPowerSettingNotification(_window.Handle, ref guid, 0);

        _themeSettleTimer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(400),
        };
        _themeSettleTimer.Tick += (_, _) =>
        {
            _themeSettleTimer.Stop();
            if (_disposed)
            {
                return;
            }
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            Apply();
        };

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        StartPersonalizeWatcher();
    }

    public event EventHandler? Resumed;
    public event EventHandler? SessionEnding;
    public event EventHandler? SettingsChanged;
    public event EventHandler? DevicesChanged;
    public event EventHandler? AncHotkeyPressed;
    public event EventHandler? GamingHotkeyPressed;
    public event EventHandler? FlyoutHotkeyPressed;

    public event EventHandler<(int X, int Y)>? LeftClicked;
    public event EventHandler? DoubleClicked;
    public event EventHandler? OpenHomeRequested;
    public event EventHandler<(int X, int Y)>? ContextMenuRequested;
    public event EventHandler? AddDeviceRequested;
    public event EventHandler<string>? OpenDeviceRequested;
    public event EventHandler? RefreshRequested;
    public event EventHandler? ExitRequested;

    public event EventHandler<(string DeviceId, string OptionId)>? DeviceAncOptionSelected;
    public event EventHandler<(string DeviceId, bool Enabled)>? DeviceGamingToggled;
    public event EventHandler<(string DeviceId, bool Locked)>? DeviceTouchLockToggled;
    public event EventHandler<string>? DeviceDisconnectRequested;

    public (bool AncOk, bool GamingOk, bool FlyoutOk) SetHotkeys(
        HotkeyBinding anc, HotkeyBinding gaming, HotkeyBinding flyout)
    {
        var ancOk = RegisterSingle(AncHotkeyId, anc, ref _ancHotkeyRegistered);
        var gamingOk = RegisterSingle(GamingHotkeyId, gaming, ref _gamingHotkeyRegistered);
        var flyoutOk = RegisterSingle(FlyoutHotkeyId, flyout, ref _flyoutHotkeyRegistered);
        return (ancOk, gamingOk, flyoutOk);
    }

    private bool RegisterSingle(int id, HotkeyBinding binding, ref bool currentlyRegistered)
    {
        if (currentlyRegistered)
        {
            NativeMethods.UnregisterHotKey(_window.Handle, id);
            currentlyRegistered = false;
        }
        if (!binding.IsValid)
        {
            return true;
        }
        currentlyRegistered = NativeMethods.RegisterHotKey(
            _window.Handle, id, binding.RegisterModifiers, binding.VirtualKey);
        return currentlyRegistered;
    }

    public void Update(TrayMenuState state)
    {
        _state = state;
        Apply();
    }

    public void ShowNotification(string title, string text)
    {
        if (!_added)
        {
            return;
        }
        var data = NewData();
        data.uFlags = NativeMethods.NIF_INFO;
        data.szInfoTitle = title.Length > 63 ? title[..63] : title;
        data.szInfo = text.Length > 255 ? text[..255] : text;
        data.dwInfoFlags = NativeMethods.NIIF_WARNING | NativeMethods.NIIF_RESPECT_QUIET_TIME;
        NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_MODIFY, ref data);
    }

    public void RefreshThemeIfChanged()
    {
        if (_disposed || !_added)
        {
            return;
        }
        if (IconRenderer.IsTaskbarLight() != _lastLightTaskbar)
        {
            Apply();
        }
    }

    private void StartPersonalizeWatcher()
    {
        try
        {
            _personalizeKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (_personalizeKey is null)
            {
                return;
            }
            _personalizeEvent = new AutoResetEvent(false);
            if (!ArmPersonalizeWatcher())
            {
                _personalizeEvent.Dispose();
                _personalizeEvent = null;
                _personalizeKey.Dispose();
                _personalizeKey = null;
                return;
            }
            _personalizeWait = ThreadPool.RegisterWaitForSingleObject(
                _personalizeEvent,
                OnPersonalizeRegistryChanged,
                null,
                Timeout.Infinite,
                executeOnlyOnce: false);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or ObjectDisposedException)
        {
        }
    }

    private bool ArmPersonalizeWatcher()
    {
        if (_disposed || _personalizeKey is null || _personalizeEvent is null)
        {
            return false;
        }
        return NativeMethods.RegNotifyChangeKeyValue(
            _personalizeKey.Handle,
            bWatchSubtree: false,
            NativeMethods.REG_NOTIFY_CHANGE_LAST_SET,
            _personalizeEvent.SafeWaitHandle,
            fAsynchronous: true) == 0;
    }

    private void OnPersonalizeRegistryChanged(object? state, bool timedOut)
    {
        if (_disposed || timedOut)
        {
            return;
        }
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
            {
                return;
            }
            ArmPersonalizeWatcher();
            ScheduleThemeRefresh();
        });
    }

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
        {
            ScheduleThemeRefresh();
        }
    }

    private void ScheduleThemeRefresh()
    {
        if (_disposed || Interlocked.Exchange(ref _themeRefreshPending, 1) != 0)
        {
            return;
        }
        _dispatcher.BeginInvoke(() =>
        {
            Interlocked.Exchange(ref _themeRefreshPending, 0);
            if (_disposed)
            {
                return;
            }
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            Apply();
            // Re-apply once after the taskbar finishes switching themes, in case
            // SystemUsesLightTheme was written after AppsUseLightTheme or Explorer
            // dropped the first update mid-transition.
            _themeSettleTimer.Stop();
            _themeSettleTimer.Start();
        });
    }

    private void Apply()
    {
        if (_disposed)
        {
            return;
        }

        var lightTaskbar = IconRenderer.IsTaskbarLight();
        var newIcon = _state.PinnedPercent is not null
            ? IconRenderer.RenderPercent(_state.PinnedPercent.Value, _state.PinnedLow, _state.PinnedStale, lightTaskbar)
            : IconRenderer.RenderHub(_state.AnyLowBattery, lightTaskbar);

        var tip = _state.Tooltip.Length > 127 ? _state.Tooltip[..127] : _state.Tooltip;
        var data = NewData();
        data.uFlags = NativeMethods.NIF_MESSAGE | NativeMethods.NIF_ICON | NativeMethods.NIF_TIP | NativeMethods.NIF_SHOWTIP;
        data.uCallbackMessage = CallbackMessage;
        data.hIcon = newIcon;
        data.szTip = tip;

        if (!_added)
        {
            _added = NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_ADD, ref data);
        }
        else if (!NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_MODIFY, ref data))
        {
            _added = NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_ADD, ref data);
        }

        if (_icon != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(_icon);
        }
        _icon = newIcon;
        _lastLightTaskbar = lightTaskbar;
    }

    private NativeMethods.NOTIFYICONDATA NewData() => new()
    {
        cbSize = Marshal.SizeOf<NativeMethods.NOTIFYICONDATA>(),
        hWnd = _window.Handle,
        uID = 1,
        szTip = string.Empty,
        szInfo = string.Empty,
        szInfoTitle = string.Empty,
    };

    private IntPtr? WndProc(int msg, IntPtr wParam, IntPtr lParam)
    {
        var handled = false;
        if (msg == CallbackMessage)
        {
            switch ((int)lParam & 0xFFFF)
            {
                case WM_LBUTTONUP when _doubleClicking:
                    // Ends a double-click, which has been handled already.
                    _doubleClicking = false;
                    break;
                case WM_LBUTTONUP:
                    if (LeftClicked is not null)
                    {
                        NativeMethods.GetCursorPos(out var pt);
                        LeftClicked.Invoke(this, (pt.X, pt.Y));
                    }
                    else
                    {
                        OpenHomeRequested?.Invoke(this, EventArgs.Empty);
                    }
                    break;
                case WM_LBUTTONDBLCLK:
                    _doubleClicking = true;
                    if (DoubleClicked is not null)
                    {
                        DoubleClicked.Invoke(this, EventArgs.Empty);
                    }
                    else
                    {
                        OpenHomeRequested?.Invoke(this, EventArgs.Empty);
                    }
                    break;
                case WM_RBUTTONUP:
                    if (ContextMenuRequested is not null)
                    {
                        NativeMethods.GetCursorPos(out var pt);
                        ContextMenuRequested.Invoke(this, (pt.X, pt.Y));
                    }
                    else
                    {
                        ShowMenu();
                    }
                    break;
            }
            handled = true;
        }
        else if (msg == NativeMethods.WM_HOTKEY)
        {
            switch ((int)wParam)
            {
                case AncHotkeyId:
                    AncHotkeyPressed?.Invoke(this, EventArgs.Empty);
                    handled = true;
                    break;
                case GamingHotkeyId:
                    GamingHotkeyPressed?.Invoke(this, EventArgs.Empty);
                    handled = true;
                    break;
                case FlyoutHotkeyId:
                    FlyoutHotkeyPressed?.Invoke(this, EventArgs.Empty);
                    handled = true;
                    break;
            }
        }
        else if (msg == _taskbarCreated && _taskbarCreated != 0)
        {
            _added = false;
            Apply();
        }
        else if (msg == WM_POWERBROADCAST)
        {
            var kind = (int)wParam;
            if (kind is PBT_APMRESUMEAUTOMATIC or PBT_APMRESUMESUSPEND)
            {
                Resumed?.Invoke(this, EventArgs.Empty);
            }
            else if (kind == PBT_POWERSETTINGCHANGE && lParam != IntPtr.Zero &&
                     Marshal.PtrToStructure<Guid>(lParam) == ConsoleDisplayState)
            {
                var state = Marshal.ReadInt32(lParam, 20);
                var wasOff = _displayState == 0;
                _displayState = state;
                if (wasOff && state == 1)
                {
                    Resumed?.Invoke(this, EventArgs.Empty);
                }
            }
        }
        else if (msg == WM_ENDSESSION && wParam != IntPtr.Zero)
        {
            SessionEnding?.Invoke(this, EventArgs.Empty);
        }
        else if (msg == WM_DEVICECHANGE)
        {
            DevicesChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (msg is WM_SETTINGCHANGE or WM_THEMECHANGED or WM_DWMCOLORIZATIONCOLORCHANGED)
        {
            ScheduleThemeRefresh();
        }
        return handled ? IntPtr.Zero : null;
    }

    /// <summary>Shows the native menu at a screen position, or at the mouse pointer.</summary>
    public void ShowMenu(int? x = null, int? y = null)
    {
        var snapshot = _state.Devices.ToList();
        var menu = NativeMethods.CreatePopupMenu();
        try
        {
            // 1. Live summary line for every added device in Home order.
            if (snapshot.Count == 0)
            {
                NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING | NativeMethods.MF_GRAYED, 0, Loc.T("NoDevicesTray"));
            }
            else
            {
                for (var i = 0; i < snapshot.Count; i++)
                {
                    var cmdOpen = (nuint)(DeviceCmdBase + i * DeviceCmdStride + OffOpen);
                    NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING, cmdOpen, snapshot[i].SummaryLine);
                }
            }

            // 2. Quick-control submenus for connected devices exposing tray actions.
            static bool HasQuickControls(TrayDeviceEntry d) =>
                d.Connected && (d.AncOptions.Count > 0 || d.SupportsGamingMode || d.SupportsTouchpadLock || d.SupportsDisconnect);

            if (snapshot.Any(HasQuickControls))
            {
                NativeMethods.AppendMenu(menu, NativeMethods.MF_SEPARATOR, 0, null);
                for (var i = 0; i < snapshot.Count; i++)
                {
                    var dev = snapshot[i];
                    if (!HasQuickControls(dev))
                    {
                        continue;
                    }

                    var baseId = DeviceCmdBase + i * DeviceCmdStride;
                    var sub = NativeMethods.CreatePopupMenu();
                    var needsSep = false;

                    if (dev.AncOptions.Count > 0)
                    {
                        var count = Math.Min(dev.AncOptions.Count, MaxAncOptions);
                        for (var k = 0; k < count; k++)
                        {
                            var opt = dev.AncOptions[k];
                            AddRadio(sub, (nuint)(baseId + OffAncBase + k), opt.Label, opt.IsSelected);
                        }
                        needsSep = true;
                    }

                    if (dev.SupportsGamingMode || dev.SupportsTouchpadLock)
                    {
                        if (needsSep) NativeMethods.AppendMenu(sub, NativeMethods.MF_SEPARATOR, 0, null);
                        if (dev.SupportsGamingMode)
                        {
                            AddCheck(sub, (nuint)(baseId + OffGaming), dev.GamingLabel ?? Loc.T("GamingMode"), dev.IsGamingModeEnabled);
                        }
                        if (dev.SupportsTouchpadLock)
                        {
                            AddCheck(sub, (nuint)(baseId + OffTouchLock), Loc.T("TouchpadLock"), dev.IsTouchpadLocked);
                        }
                        needsSep = true;
                    }

                    if (dev.SupportsDisconnect)
                    {
                        if (needsSep) NativeMethods.AppendMenu(sub, NativeMethods.MF_SEPARATOR, 0, null);
                        NativeMethods.AppendMenu(sub, NativeMethods.MF_STRING, (nuint)(baseId + OffDisconnect), Loc.T("Disconnect"));
                    }

                    NativeMethods.AppendMenu(menu, NativeMethods.MF_POPUP, (nuint)sub, dev.DisplayName);
                }
            }

            NativeMethods.AppendMenu(menu, NativeMethods.MF_SEPARATOR, 0, null);
            NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING, CmdOpenHome, Loc.T("TrayOpen"));
            NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING, CmdAddDevice, Loc.T("AddDevice"));
            NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING, CmdRefresh, Loc.T("TrayCheck"));
            NativeMethods.AppendMenu(menu, NativeMethods.MF_SEPARATOR, 0, null);
            NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING, CmdExit, Loc.T("TrayExit"));
            NativeMethods.SetMenuDefaultItem(menu, CmdOpenHome, 0);

            NativeMethods.GetCursorPos(out var point);
            point.X = x ?? point.X;
            point.Y = y ?? point.Y;
            NativeMethods.SetForegroundWindow(_window.Handle);
            var command = NativeMethods.TrackPopupMenuEx(
                menu,
                NativeMethods.TPM_RETURNCMD | NativeMethods.TPM_NONOTIFY | NativeMethods.TPM_RIGHTBUTTON | NativeMethods.TPM_BOTTOMALIGN,
                point.X, point.Y, _window.Handle, IntPtr.Zero);
            NativeMethods.PostMessage(_window.Handle, WM_NULL, IntPtr.Zero, IntPtr.Zero);

            DispatchCommand(command, snapshot);
        }
        finally
        {
            NativeMethods.DestroyMenu(menu);
        }
    }

    private void DispatchCommand(int command, List<TrayDeviceEntry> snapshot)
    {
        if (command <= 0)
        {
            return;
        }

        switch (command)
        {
            case CmdOpenHome: OpenHomeRequested?.Invoke(this, EventArgs.Empty); return;
            case CmdAddDevice: AddDeviceRequested?.Invoke(this, EventArgs.Empty); return;
            case CmdRefresh: RefreshRequested?.Invoke(this, EventArgs.Empty); return;
            case CmdExit: ExitRequested?.Invoke(this, EventArgs.Empty); return;
        }

        if (command < DeviceCmdBase)
        {
            return;
        }

        var idx = (command - DeviceCmdBase) / DeviceCmdStride;
        var offset = (command - DeviceCmdBase) % DeviceCmdStride;
        if (idx < 0 || idx >= snapshot.Count)
        {
            return;
        }

        var dev = snapshot[idx];
        switch (offset)
        {
            case OffOpen: OpenDeviceRequested?.Invoke(this, dev.DeviceId); break;
            case OffDisconnect: DeviceDisconnectRequested?.Invoke(this, dev.DeviceId); break;
            case OffGaming: DeviceGamingToggled?.Invoke(this, (dev.DeviceId, !dev.IsGamingModeEnabled)); break;
            case OffTouchLock: DeviceTouchLockToggled?.Invoke(this, (dev.DeviceId, !dev.IsTouchpadLocked)); break;
            default:
                var optIdx = offset - OffAncBase;
                if (optIdx >= 0 && optIdx < dev.AncOptions.Count)
                {
                    DeviceAncOptionSelected?.Invoke(this, (dev.DeviceId, dev.AncOptions[optIdx].Id));
                }
                break;
        }
    }

    private static void AddRadio(IntPtr menu, nuint id, string text, bool selected) =>
        NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING | (selected ? NativeMethods.MF_CHECKED | NativeMethods.MF_RADIOCHECK : 0), id, text);

    private static void AddCheck(IntPtr menu, nuint id, string text, bool isChecked) =>
        NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING | (isChecked ? NativeMethods.MF_CHECKED : 0), id, text);

    public void Dispose()
    {
        _disposed = true;
        _themeSettleTimer.Stop();
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _personalizeWait?.Unregister(null);
        _personalizeWait = null;
        _personalizeKey?.Dispose();
        _personalizeKey = null;
        _personalizeEvent?.Dispose();
        _personalizeEvent = null;

        if (_ancHotkeyRegistered)
        {
            NativeMethods.UnregisterHotKey(_window.Handle, AncHotkeyId);
            _ancHotkeyRegistered = false;
        }
        if (_gamingHotkeyRegistered)
        {
            NativeMethods.UnregisterHotKey(_window.Handle, GamingHotkeyId);
            _gamingHotkeyRegistered = false;
        }
        if (_flyoutHotkeyRegistered)
        {
            NativeMethods.UnregisterHotKey(_window.Handle, FlyoutHotkeyId);
            _flyoutHotkeyRegistered = false;
        }
        if (_powerNotification != IntPtr.Zero)
        {
            NativeMethods.UnregisterPowerSettingNotification(_powerNotification);
        }
        if (_added)
        {
            var data = NewData();
            NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_DELETE, ref data);
            _added = false;
        }
        if (_icon != IntPtr.Zero)
        {
            NativeMethods.DestroyIcon(_icon);
            _icon = IntPtr.Zero;
        }
        _window.Dispose();
    }
}
