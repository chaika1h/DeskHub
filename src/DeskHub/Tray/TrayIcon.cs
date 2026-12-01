using System.Runtime.InteropServices;
using System.Windows.Interop;
using DeskHub.Core.Devices;
using DeskHub.Core.Input;
using DeskHub.Core.Nothing;
using DeskHub.Core.Samsung;
using DeskHub.Core.Soundcore;
using DeskHub.Native;
using DeskHub.Services;

namespace DeskHub.Tray;

/// <summary>One device's live summary &amp; quick controls rendered in the tray right-click menu.</summary>
internal sealed record TrayDeviceEntry(
    string DeviceId,
    string DisplayName,
    DeviceKind Kind,
    string SummaryLine,
    bool Connected,
    NothingAncMode? NothingAnc = null,
    bool NothingLowLatency = false,
    BudsNoiseMode? BudsNoise = null,
    bool BudsGamingMode = false,
    bool BudsTouchLocked = false,
    bool SoundcoreSupportsNoise = false,
    SoundcoreAmbientMode? SoundcoreAmbient = null,
    bool SoundcoreSupportsGaming = false,
    bool SoundcoreGamingMode = false);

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
    private const int WM_SETTINGCHANGE = 0x001A;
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
    private const int OffNothingAncOff = 2;
    private const int OffNothingAncTransparency = 3;
    private const int OffNothingAncLow = 4;
    private const int OffNothingAncMid = 5;
    private const int OffNothingAncHigh = 6;
    private const int OffNothingAncAdaptive = 7;
    private const int OffNothingLowLatency = 8;
    private const int OffBudsNoiseOff = 10;
    private const int OffBudsNoiseAnc = 11;
    private const int OffBudsNoiseAmbient = 12;
    private const int OffBudsGaming = 13;
    private const int OffBudsTouchLock = 14;
    private const int OffSoundcoreAnc = 15;
    private const int OffSoundcoreTransparency = 16;
    private const int OffSoundcoreNormal = 17;
    private const int OffSoundcoreGaming = 18;

    private readonly HwndSource _window;
    private readonly int _taskbarCreated;
    private readonly IntPtr _powerNotification;
    private IntPtr _icon;
    private bool _added;
    private bool _ancHotkeyRegistered;
    private bool _gamingHotkeyRegistered;
    private bool _flyoutHotkeyRegistered;
    private int? _displayState;
    private TrayMenuState _state = new("DeskHub", false, null, false, false, []);

    public TrayIcon()
    {
        _taskbarCreated = NativeMethods.RegisterWindowMessage("TaskbarCreated");
        _window = new HwndSource(new HwndSourceParameters("DeskHubTray")
        {
            Width = 0,
            Height = 0,
            WindowStyle = unchecked((int)0x80000000),   // WS_POPUP
            ExtendedWindowStyle = 0x00000080,            // WS_EX_TOOLWINDOW
        });
        _window.AddHook(WndProc);
        var guid = ConsoleDisplayState;
        _powerNotification = NativeMethods.RegisterPowerSettingNotification(_window.Handle, ref guid, 0);
    }

    public event EventHandler? Resumed;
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

    public event EventHandler<(string DeviceId, NothingAncMode Mode)>? NothingAncSelected;
    public event EventHandler<(string DeviceId, bool Enabled)>? NothingLowLatencyToggled;
    public event EventHandler<(string DeviceId, BudsNoiseMode Mode)>? BudsNoiseSelected;
    public event EventHandler<(string DeviceId, bool Enabled)>? BudsGamingToggled;
    public event EventHandler<(string DeviceId, bool Locked)>? BudsTouchLockToggled;
    public event EventHandler<(string DeviceId, SoundcoreAmbientMode Mode)>? SoundcoreAmbientSelected;
    public event EventHandler<(string DeviceId, bool Enabled)>? SoundcoreGamingToggled;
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

    private void Apply()
    {
        var newIcon = _state.PinnedPercent is not null
            ? IconRenderer.RenderPercent(_state.PinnedPercent, _state.PinnedLow, _state.PinnedStale)
            : IconRenderer.RenderHub(_state.AnyLowBattery);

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

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == CallbackMessage)
        {
            switch ((int)lParam & 0xFFFF)
            {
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
        else if (msg == WM_DEVICECHANGE)
        {
            DevicesChanged?.Invoke(this, EventArgs.Empty);
        }
        else if (msg == WM_SETTINGCHANGE)
        {
            SettingsChanged?.Invoke(this, EventArgs.Empty);
            Apply();
        }
        return IntPtr.Zero;
    }

    private void ShowMenu()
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

            // 2. Quick-control submenus for connected Bluetooth devices.
            var hasSubmenus = snapshot.Any(d => d.Connected && d.Kind != DeviceKind.RazerMouse);
            if (hasSubmenus)
            {
                NativeMethods.AppendMenu(menu, NativeMethods.MF_SEPARATOR, 0, null);
                for (var i = 0; i < snapshot.Count; i++)
                {
                    var dev = snapshot[i];
                    if (!dev.Connected || dev.Kind == DeviceKind.RazerMouse)
                    {
                        continue;
                    }

                    var baseId = DeviceCmdBase + i * DeviceCmdStride;
                    var sub = NativeMethods.CreatePopupMenu();

                    if (dev.Kind == DeviceKind.NothingAudio)
                    {
                        AddRadio(sub, (nuint)(baseId + OffNothingAncAdaptive), Loc.T("AncAdaptive"), dev.NothingAnc == NothingAncMode.Adaptive);
                        AddRadio(sub, (nuint)(baseId + OffNothingAncHigh), Loc.T("AncHigh"), dev.NothingAnc == NothingAncMode.High);
                        AddRadio(sub, (nuint)(baseId + OffNothingAncMid), Loc.T("AncMid"), dev.NothingAnc == NothingAncMode.Mid);
                        AddRadio(sub, (nuint)(baseId + OffNothingAncLow), Loc.T("AncLow"), dev.NothingAnc == NothingAncMode.Low);
                        AddRadio(sub, (nuint)(baseId + OffNothingAncTransparency), Loc.T("AncTransparency"), dev.NothingAnc == NothingAncMode.Transparency);
                        AddRadio(sub, (nuint)(baseId + OffNothingAncOff), Loc.T("AncOff"), dev.NothingAnc == NothingAncMode.Off);
                        NativeMethods.AppendMenu(sub, NativeMethods.MF_SEPARATOR, 0, null);
                        AddCheck(sub, (nuint)(baseId + OffNothingLowLatency), Loc.T("LowLatency"), dev.NothingLowLatency);
                        NativeMethods.AppendMenu(sub, NativeMethods.MF_SEPARATOR, 0, null);
                        NativeMethods.AppendMenu(sub, NativeMethods.MF_STRING, (nuint)(baseId + OffDisconnect), Loc.T("Disconnect"));
                    }
                    else if (dev.Kind == DeviceKind.SamsungBuds)
                    {
                        AddRadio(sub, (nuint)(baseId + OffBudsNoiseAnc), Loc.T("AncOn"), dev.BudsNoise == BudsNoiseMode.Anc);
                        AddRadio(sub, (nuint)(baseId + OffBudsNoiseAmbient), Loc.T("AncAmbient"), dev.BudsNoise == BudsNoiseMode.Ambient);
                        AddRadio(sub, (nuint)(baseId + OffBudsNoiseOff), Loc.T("AncOff"), dev.BudsNoise == BudsNoiseMode.Off);
                        NativeMethods.AppendMenu(sub, NativeMethods.MF_SEPARATOR, 0, null);
                        AddCheck(sub, (nuint)(baseId + OffBudsGaming), Loc.T("GamingMode"), dev.BudsGamingMode);
                        AddCheck(sub, (nuint)(baseId + OffBudsTouchLock), Loc.T("TouchpadLock"), dev.BudsTouchLocked);
                        NativeMethods.AppendMenu(sub, NativeMethods.MF_SEPARATOR, 0, null);
                        NativeMethods.AppendMenu(sub, NativeMethods.MF_STRING, (nuint)(baseId + OffDisconnect), Loc.T("Disconnect"));
                    }
                    else if (dev.Kind == DeviceKind.SoundcoreAudio)
                    {
                        if (dev.SoundcoreSupportsNoise)
                        {
                            AddRadio(sub, (nuint)(baseId + OffSoundcoreAnc), Loc.T("AncOn"), dev.SoundcoreAmbient == SoundcoreAmbientMode.NoiseCanceling);
                            AddRadio(sub, (nuint)(baseId + OffSoundcoreTransparency), Loc.T("AncTransparency"), dev.SoundcoreAmbient == SoundcoreAmbientMode.Transparency);
                            AddRadio(sub, (nuint)(baseId + OffSoundcoreNormal), Loc.T("AncOff"), dev.SoundcoreAmbient == SoundcoreAmbientMode.Normal);
                            NativeMethods.AppendMenu(sub, NativeMethods.MF_SEPARATOR, 0, null);
                        }
                        if (dev.SoundcoreSupportsGaming)
                        {
                            AddCheck(sub, (nuint)(baseId + OffSoundcoreGaming), Loc.T("GamingMode"), dev.SoundcoreGamingMode);
                            NativeMethods.AppendMenu(sub, NativeMethods.MF_SEPARATOR, 0, null);
                        }
                        NativeMethods.AppendMenu(sub, NativeMethods.MF_STRING, (nuint)(baseId + OffDisconnect), Loc.T("Disconnect"));
                    }
                    else
                    {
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
            case OffNothingAncOff: NothingAncSelected?.Invoke(this, (dev.DeviceId, NothingAncMode.Off)); break;
            case OffNothingAncTransparency: NothingAncSelected?.Invoke(this, (dev.DeviceId, NothingAncMode.Transparency)); break;
            case OffNothingAncLow: NothingAncSelected?.Invoke(this, (dev.DeviceId, NothingAncMode.Low)); break;
            case OffNothingAncMid: NothingAncSelected?.Invoke(this, (dev.DeviceId, NothingAncMode.Mid)); break;
            case OffNothingAncHigh: NothingAncSelected?.Invoke(this, (dev.DeviceId, NothingAncMode.High)); break;
            case OffNothingAncAdaptive: NothingAncSelected?.Invoke(this, (dev.DeviceId, NothingAncMode.Adaptive)); break;
            case OffNothingLowLatency: NothingLowLatencyToggled?.Invoke(this, (dev.DeviceId, !dev.NothingLowLatency)); break;
            case OffBudsNoiseOff: BudsNoiseSelected?.Invoke(this, (dev.DeviceId, BudsNoiseMode.Off)); break;
            case OffBudsNoiseAnc: BudsNoiseSelected?.Invoke(this, (dev.DeviceId, BudsNoiseMode.Anc)); break;
            case OffBudsNoiseAmbient: BudsNoiseSelected?.Invoke(this, (dev.DeviceId, BudsNoiseMode.Ambient)); break;
            case OffBudsGaming: BudsGamingToggled?.Invoke(this, (dev.DeviceId, !dev.BudsGamingMode)); break;
            case OffBudsTouchLock: BudsTouchLockToggled?.Invoke(this, (dev.DeviceId, !dev.BudsTouchLocked)); break;
            case OffSoundcoreAnc: SoundcoreAmbientSelected?.Invoke(this, (dev.DeviceId, SoundcoreAmbientMode.NoiseCanceling)); break;
            case OffSoundcoreTransparency: SoundcoreAmbientSelected?.Invoke(this, (dev.DeviceId, SoundcoreAmbientMode.Transparency)); break;
            case OffSoundcoreNormal: SoundcoreAmbientSelected?.Invoke(this, (dev.DeviceId, SoundcoreAmbientMode.Normal)); break;
            case OffSoundcoreGaming: SoundcoreGamingToggled?.Invoke(this, (dev.DeviceId, !dev.SoundcoreGamingMode)); break;
        }
    }

    private static void AddRadio(IntPtr menu, nuint id, string text, bool selected) =>
        NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING | (selected ? NativeMethods.MF_CHECKED | NativeMethods.MF_RADIOCHECK : 0), id, text);

    private static void AddCheck(IntPtr menu, nuint id, string text, bool isChecked) =>
        NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING | (isChecked ? NativeMethods.MF_CHECKED : 0), id, text);

    public void Dispose()
    {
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
