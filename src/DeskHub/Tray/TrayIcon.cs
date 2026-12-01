using System.Runtime.InteropServices;
using System.Windows.Interop;
using DeskHub.Core.Nothing;
using DeskHub.Core.Samsung;
using DeskHub.Native;
using DeskHub.Services;

namespace DeskHub.Tray;

internal enum TrayPageTarget
{
    Home,
    Viper,
    CmfHeadphonePro,
    GalaxyBuds2,
    Settings,
}

/// <summary>Live snapshot passed to <see cref="TrayIcon"/> to render its tooltip and right-click menu.</summary>
internal sealed record TrayMenuState(
    string Tooltip,
    bool AnyLowBattery,
    int? PinnedPercent,
    bool PinnedLow,
    bool PinnedStale,
    string ViperLine,
    string CmfLine,
    bool CmfConnected,
    NothingAncMode? CmfAnc,
    bool CmfLowLatency,
    string BudsLine,
    bool BudsConnected,
    BudsNoiseMode? BudsNoise,
    bool BudsGamingMode,
    bool BudsTouchLocked);

/// <summary>
/// A single combined notification-area icon for DeskHub with a native Windows 11 styled
/// right-click menu (live batteries + quick audio toggles) and global ANC hotkey support.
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

    private const int AncHotkeyId = 0x4448; // 'DH'
    private const uint VkA = 0x41;

    private static readonly Guid ConsoleDisplayState = new("6FE69556-704A-47A0-8F24-C28D936FDA47");

    // Menu command IDs
    private const int CmdOpenHome = 1;
    private const int CmdOpenViper = 2;
    private const int CmdOpenCmf = 3;
    private const int CmdOpenBuds = 4;
    private const int CmdRefresh = 5;
    private const int CmdExit = 6;

    // CMF quick controls
    private const int CmdCmfAncOff = 100;
    private const int CmdCmfAncTransparency = 101;
    private const int CmdCmfAncHigh = 102;
    private const int CmdCmfAncMid = 103;
    private const int CmdCmfAncLow = 104;
    private const int CmdCmfAncAdaptive = 105;
    private const int CmdCmfLowLatency = 110;
    private const int CmdCmfDisconnect = 111;

    // Galaxy Buds 2 quick controls
    private const int CmdBudsNoiseOff = 200;
    private const int CmdBudsNoiseAnc = 201;
    private const int CmdBudsNoiseAmbient = 202;
    private const int CmdBudsGaming = 210;
    private const int CmdBudsTouchLock = 211;
    private const int CmdBudsDisconnect = 212;

    private readonly HwndSource _window;
    private readonly int _taskbarCreated;
    private readonly IntPtr _powerNotification;
    private IntPtr _icon;
    private bool _added;
    private bool _hotkeyRegistered;
    private int? _displayState;
    private TrayMenuState _state = new(
        "DeskHub", false, null, false, false,
        "Viper V3 HyperSpeed", "CMF Headphone Pro", false, null, false,
        "Galaxy Buds 2", false, null, false, false);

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

    public event EventHandler<TrayPageTarget>? OpenPageRequested;
    public event EventHandler? RefreshRequested;
    public event EventHandler? ExitRequested;

    public event EventHandler<NothingAncMode>? CmfAncSelected;
    public event EventHandler<bool>? CmfLowLatencyToggled;
    public event EventHandler? CmfDisconnectRequested;

    public event EventHandler<BudsNoiseMode>? BudsNoiseSelected;
    public event EventHandler<bool>? BudsGamingToggled;
    public event EventHandler<bool>? BudsTouchLockToggled;
    public event EventHandler? BudsDisconnectRequested;

    public void SetAncHotkeyEnabled(bool enabled)
    {
        if (enabled && !_hotkeyRegistered)
        {
            _hotkeyRegistered = NativeMethods.RegisterHotKey(
                _window.Handle, AncHotkeyId,
                NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT,
                VkA);
        }
        else if (!enabled && _hotkeyRegistered)
        {
            NativeMethods.UnregisterHotKey(_window.Handle, AncHotkeyId);
            _hotkeyRegistered = false;
        }
    }

    public void Update(TrayMenuState state)
    {
        _state = state;
        Apply();
    }

    public void ShowNotification(string title, string text)
    {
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
                case WM_LBUTTONDBLCLK:
                    OpenPageRequested?.Invoke(this, TrayPageTarget.Home);
                    break;
                case WM_RBUTTONUP:
                    ShowMenu();
                    break;
            }
            handled = true;
        }
        else if (msg == NativeMethods.WM_HOTKEY && (int)wParam == AncHotkeyId)
        {
            AncHotkeyPressed?.Invoke(this, EventArgs.Empty);
            handled = true;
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
        var menu = NativeMethods.CreatePopupMenu();
        try
        {
            // Live battery summary lines — clicking any device opens DeskHub directly to its page.
            NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING, CmdOpenViper, _state.ViperLine);
            NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING, CmdOpenCmf, _state.CmfLine);
            NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING, CmdOpenBuds, _state.BudsLine);

            if (_state.CmfConnected || _state.BudsConnected)
            {
                NativeMethods.AppendMenu(menu, NativeMethods.MF_SEPARATOR, 0, null);
            }

            if (_state.CmfConnected)
            {
                var cmfSub = NativeMethods.CreatePopupMenu();
                AddRadio(cmfSub, CmdCmfAncAdaptive, Loc.T("AncAdaptive"), _state.CmfAnc == NothingAncMode.Adaptive);
                AddRadio(cmfSub, CmdCmfAncHigh, Loc.T("AncHigh"), _state.CmfAnc == NothingAncMode.High);
                AddRadio(cmfSub, CmdCmfAncMid, Loc.T("AncMid"), _state.CmfAnc == NothingAncMode.Mid);
                AddRadio(cmfSub, CmdCmfAncLow, Loc.T("AncLow"), _state.CmfAnc == NothingAncMode.Low);
                AddRadio(cmfSub, CmdCmfAncTransparency, Loc.T("AncTransparency"), _state.CmfAnc == NothingAncMode.Transparency);
                AddRadio(cmfSub, CmdCmfAncOff, Loc.T("AncOff"), _state.CmfAnc == NothingAncMode.Off);
                NativeMethods.AppendMenu(cmfSub, NativeMethods.MF_SEPARATOR, 0, null);
                AddCheck(cmfSub, CmdCmfLowLatency, Loc.T("LowLatency"), _state.CmfLowLatency);
                NativeMethods.AppendMenu(cmfSub, NativeMethods.MF_SEPARATOR, 0, null);
                NativeMethods.AppendMenu(cmfSub, NativeMethods.MF_STRING, CmdCmfDisconnect, Loc.T("Disconnect"));
                NativeMethods.AppendMenu(menu, NativeMethods.MF_POPUP, (nuint)cmfSub, Loc.T("NavCmf"));
            }

            if (_state.BudsConnected)
            {
                var budsSub = NativeMethods.CreatePopupMenu();
                AddRadio(budsSub, CmdBudsNoiseAnc, Loc.T("AncOn"), _state.BudsNoise == BudsNoiseMode.Anc);
                AddRadio(budsSub, CmdBudsNoiseAmbient, Loc.T("AncAmbient"), _state.BudsNoise == BudsNoiseMode.Ambient);
                AddRadio(budsSub, CmdBudsNoiseOff, Loc.T("AncOff"), _state.BudsNoise == BudsNoiseMode.Off);
                NativeMethods.AppendMenu(budsSub, NativeMethods.MF_SEPARATOR, 0, null);
                AddCheck(budsSub, CmdBudsGaming, Loc.T("GamingMode"), _state.BudsGamingMode);
                AddCheck(budsSub, CmdBudsTouchLock, Loc.T("TouchpadLock"), _state.BudsTouchLocked);
                NativeMethods.AppendMenu(budsSub, NativeMethods.MF_SEPARATOR, 0, null);
                NativeMethods.AppendMenu(budsSub, NativeMethods.MF_STRING, CmdBudsDisconnect, Loc.T("Disconnect"));
                NativeMethods.AppendMenu(menu, NativeMethods.MF_POPUP, (nuint)budsSub, Loc.T("NavBuds"));
            }

            NativeMethods.AppendMenu(menu, NativeMethods.MF_SEPARATOR, 0, null);
            NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING, CmdOpenHome, Loc.T("TrayOpen"));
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

            DispatchCommand(command);
        }
        finally
        {
            NativeMethods.DestroyMenu(menu);
        }
    }

    private void DispatchCommand(int command)
    {
        switch (command)
        {
            case CmdOpenHome: OpenPageRequested?.Invoke(this, TrayPageTarget.Home); break;
            case CmdOpenViper: OpenPageRequested?.Invoke(this, TrayPageTarget.Viper); break;
            case CmdOpenCmf: OpenPageRequested?.Invoke(this, TrayPageTarget.CmfHeadphonePro); break;
            case CmdOpenBuds: OpenPageRequested?.Invoke(this, TrayPageTarget.GalaxyBuds2); break;
            case CmdRefresh: RefreshRequested?.Invoke(this, EventArgs.Empty); break;
            case CmdExit: ExitRequested?.Invoke(this, EventArgs.Empty); break;

            case CmdCmfAncOff: CmfAncSelected?.Invoke(this, NothingAncMode.Off); break;
            case CmdCmfAncTransparency: CmfAncSelected?.Invoke(this, NothingAncMode.Transparency); break;
            case CmdCmfAncHigh: CmfAncSelected?.Invoke(this, NothingAncMode.High); break;
            case CmdCmfAncMid: CmfAncSelected?.Invoke(this, NothingAncMode.Mid); break;
            case CmdCmfAncLow: CmfAncSelected?.Invoke(this, NothingAncMode.Low); break;
            case CmdCmfAncAdaptive: CmfAncSelected?.Invoke(this, NothingAncMode.Adaptive); break;
            case CmdCmfLowLatency: CmfLowLatencyToggled?.Invoke(this, !_state.CmfLowLatency); break;
            case CmdCmfDisconnect: CmfDisconnectRequested?.Invoke(this, EventArgs.Empty); break;

            case CmdBudsNoiseOff: BudsNoiseSelected?.Invoke(this, BudsNoiseMode.Off); break;
            case CmdBudsNoiseAnc: BudsNoiseSelected?.Invoke(this, BudsNoiseMode.Anc); break;
            case CmdBudsNoiseAmbient: BudsNoiseSelected?.Invoke(this, BudsNoiseMode.Ambient); break;
            case CmdBudsGaming: BudsGamingToggled?.Invoke(this, !_state.BudsGamingMode); break;
            case CmdBudsTouchLock: BudsTouchLockToggled?.Invoke(this, !_state.BudsTouchLocked); break;
            case CmdBudsDisconnect: BudsDisconnectRequested?.Invoke(this, EventArgs.Empty); break;
        }
    }

    private static void AddRadio(IntPtr menu, nuint id, string text, bool selected) =>
        NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING | (selected ? NativeMethods.MF_CHECKED | NativeMethods.MF_RADIOCHECK : 0), id, text);

    private static void AddCheck(IntPtr menu, nuint id, string text, bool isChecked) =>
        NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING | (isChecked ? NativeMethods.MF_CHECKED : 0), id, text);

    public void Dispose()
    {
        if (_hotkeyRegistered)
        {
            NativeMethods.UnregisterHotKey(_window.Handle, AncHotkeyId);
            _hotkeyRegistered = false;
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
