using System.Runtime.InteropServices;
using System.Windows.Interop;
using ViperControl.Native;

namespace ViperControl.Tray;

/// <summary>
/// A notification-area icon that shows the battery percentage as its picture,
/// with a native (Windows 11 styled) right-click menu.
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

    // Display on/off. Laptops with Modern Standby don't send resume messages, but the
    // display coming back on is a reliable sign the PC has woken up.
    private static readonly Guid ConsoleDisplayState = new("6FE69556-704A-47A0-8F24-C28D936FDA47");

    private const int CmdOpen = 1;
    private const int CmdRefresh = 2;
    private const int CmdExit = 3;

    private readonly HwndSource _window;
    private readonly int _taskbarCreated;
    private IntPtr _icon;
    private bool _added;
    private string _tooltip = "Viper Control";
    private int? _percent;
    private bool _low;
    private bool _stale;
    private int? _displayState; // null until Windows reports the initial state
    private readonly IntPtr _powerNotification;

    public TrayIcon()
    {
        _taskbarCreated = NativeMethods.RegisterWindowMessage("TaskbarCreated");
        // A hidden top-level window (not message-only, so it receives TaskbarCreated
        // when Explorer restarts and WM_DEVICECHANGE broadcasts).
        _window = new HwndSource(new HwndSourceParameters("ViperControlTray")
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

    /// <summary>Raised when the PC wakes from sleep or the display turns back on.</summary>
    public event EventHandler? Resumed;

    /// <summary>Raised when Windows broadcasts a settings change (theme switches included).</summary>
    public event EventHandler? SettingsChanged;

    public event EventHandler? OpenRequested;
    public event EventHandler? RefreshRequested;
    public event EventHandler? ExitRequested;
    public event EventHandler? DevicesChanged;

    /// <param name="stale">Show the number dimmed: it's the last reading, not a live one.</param>
    public void Update(int? percent, bool low, bool stale, string tooltip)
    {
        _percent = percent;
        _low = low;
        _stale = stale;
        _tooltip = tooltip.Length > 127 ? tooltip[..127] : tooltip;
        Apply();
    }

    public void ShowNotification(string title, string text)
    {
        var data = NewData();
        data.uFlags = NativeMethods.NIF_INFO;
        data.szInfoTitle = title;
        data.szInfo = text;
        data.dwInfoFlags = NativeMethods.NIIF_WARNING | NativeMethods.NIIF_RESPECT_QUIET_TIME;
        NativeMethods.Shell_NotifyIcon(NativeMethods.NIM_MODIFY, ref data);
    }

    private void Apply()
    {
        var newIcon = IconRenderer.Render(_percent, _low, _stale);
        var data = NewData();
        data.uFlags = NativeMethods.NIF_MESSAGE | NativeMethods.NIF_ICON | NativeMethods.NIF_TIP | NativeMethods.NIF_SHOWTIP;
        data.uCallbackMessage = CallbackMessage;
        data.hIcon = newIcon;
        data.szTip = _tooltip;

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
                    OpenRequested?.Invoke(this, EventArgs.Empty);
                    break;
                case WM_RBUTTONUP:
                    ShowMenu();
                    break;
            }
            handled = true;
        }
        else if (msg == _taskbarCreated && _taskbarCreated != 0)
        {
            _added = false; // Explorer restarted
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
                // POWERBROADCAST_SETTING.Data (offset 20): 0 = off, 1 = on, 2 = dimmed.
                // Only off -> on counts as waking up; the first report is just the current state.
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
            Apply(); // taskbar may have switched between light and dark
        }
        return IntPtr.Zero;
    }

    private void ShowMenu()
    {
        var menu = NativeMethods.CreatePopupMenu();
        try
        {
            NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING | NativeMethods.MF_GRAYED, 0, _tooltip.Replace("\n", " · "));
            NativeMethods.AppendMenu(menu, NativeMethods.MF_SEPARATOR, 0, null);
            NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING, CmdOpen, Services.Loc.T("TrayOpen"));
            NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING, CmdRefresh, Services.Loc.T("TrayCheck"));
            NativeMethods.AppendMenu(menu, NativeMethods.MF_SEPARATOR, 0, null);
            NativeMethods.AppendMenu(menu, NativeMethods.MF_STRING, CmdExit, Services.Loc.T("TrayExit"));
            NativeMethods.SetMenuDefaultItem(menu, CmdOpen, 0);

            NativeMethods.GetCursorPos(out var point);
            NativeMethods.SetForegroundWindow(_window.Handle);
            var command = NativeMethods.TrackPopupMenuEx(
                menu,
                NativeMethods.TPM_RETURNCMD | NativeMethods.TPM_NONOTIFY | NativeMethods.TPM_RIGHTBUTTON | NativeMethods.TPM_BOTTOMALIGN,
                point.X, point.Y, _window.Handle, IntPtr.Zero);
            NativeMethods.PostMessage(_window.Handle, WM_NULL, IntPtr.Zero, IntPtr.Zero);

            switch (command)
            {
                case CmdOpen:
                    OpenRequested?.Invoke(this, EventArgs.Empty);
                    break;
                case CmdRefresh:
                    RefreshRequested?.Invoke(this, EventArgs.Empty);
                    break;
                case CmdExit:
                    ExitRequested?.Invoke(this, EventArgs.Empty);
                    break;
            }
        }
        finally
        {
            NativeMethods.DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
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
