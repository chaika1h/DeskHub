using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using DeskHub.Core.Devices;
using DeskHub.Core.Drawing;
using DeskHub.Native;
using DeskHub.Services;
using Microsoft.Win32;

namespace DeskHub.Tray;

/// <summary>
/// A brief Fluent flyout above the taskbar for DPI stage changes, headset connections,
/// and ANC mode changes (via global hotkey or on-device controls).
/// Real Windows 11 Mica + Acrylic blur, rounded corners, never takes focus. Drawn with GDI rather
/// than WPF so the tray process never loads Direct3D 9.
/// </summary>
internal sealed class OsdToast : IDisposable
{
    // Sizes are for 100% scale.
    private const double Height = 50;
    private const double MinWidth = 160;
    private const double GapAboveTaskbar = 16;
    private const double SlideDistance = 20;
    private const double BarWidth = 60;
    private const double BarStartWidth = 36;
    private const int TextScale = 4;

    private const int WM_PAINT = 0x000F;
    private const int WM_ERASEBKGND = 0x0014;
    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int MA_NOACTIVATE = 3;
    private const int MicaMinimumBuild = 22523;

    private static readonly string[] TextFonts = ["Segoe UI Variable Text", "Segoe UI"];
    private static readonly string[] IconFonts = ["Segoe Fluent Icons", "Segoe MDL2 Assets"];
    private static readonly TimeSpan MoveDuration = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan BarDuration = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan VisibleFor = TimeSpan.FromSeconds(2.2);

    private readonly NativeWindow _window;
    private readonly DispatcherTimer _frameTimer;
    private readonly DispatcherTimer _hideTimer;
    private readonly Stopwatch _moveClock = new();
    private readonly Stopwatch _barClock = new();

    private PixelCanvas? _canvas;
    private CoverageMask? _glyph;
    private CoverageMask? _text;
    private Rgba _barColor;
    private Rgba _barFromColor;
    private double _scale = 1;
    private int _left;
    private double _restTop;
    private double _fromTop;
    private double _toTop;
    private double _fromOpacity;
    private double _toOpacity;
    private double _top;
    private double _opacity;
    private bool _hasBackdrop;
    private bool _shown;
    private bool _hiding;

    public OsdToast()
    {
        _window = new NativeWindow("DeskHubOsd", NativeWindow.WS_POPUP,
            NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW, OnMessage);

        var corner = NativeMethods.DWMWCP_ROUND;
        NativeMethods.DwmSetWindowAttribute(_window.Handle, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
        ApplyBackdrop();

        _frameTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(10) };
        _frameTimer.Tick += (_, _) => NextFrame();
        _hideTimer = new DispatcherTimer { Interval = VisibleFor };
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            SlideOut();
        };
    }

    /// <summary>Raised after the flyout has faded out.</summary>
    public event EventHandler? Hidden;

    /// <summary>Window position and size on screen, in physical pixels.</summary>
    internal (int X, int Y, int Width, int Height) Bounds =>
        (_left, (int)Math.Round(_top), _canvas?.Width ?? 0, _canvas?.Height ?? 0);

    /// <summary>Displays a DPI change using the mouse glyph and stage indicator colour.</summary>
    public void ShowDpi(DpiChange change, Rgba? stageColor) =>
        Show("\uE962", $"{Loc.Dpi(change.Dpi)} DPI", stageColor);

    /// <summary>Displays a general Fluent toast with the chosen Segoe Fluent Icons glyph and accent bar colour.</summary>
    public void Show(string glyph, string text, Rgba? barColor = null)
    {
        var (area, scale) = Gdi.PrimaryMonitor();
        _scale = scale;
        _glyph = Gdi.RenderText(glyph, IconFonts, 20 * scale, 400, TextScale);
        _text = Gdi.RenderText(text, TextFonts, 14 * scale, 500, TextScale);

        var width = (int)Math.Round(Math.Max(MinWidth * scale, _text.TextWidth + (68 * scale)));
        var height = (int)Math.Round(Height * scale);
        if (_canvas?.Width != width || _canvas.Height != height)
        {
            _canvas = new PixelCanvas(width, height);
        }

        _left = area.Left + ((area.Right - area.Left - width) / 2);
        _restTop = area.Bottom - height - (GapAboveTaskbar * scale);

        var color = barColor ?? AccentColor();
        _barFromColor = _shown && !_hiding ? CurrentBarColor() : color;
        _barColor = color;
        _barClock.Restart();

        if (!_shown || _hiding)
        {
            var resuming = _shown;
            _fromTop = resuming ? _top : _restTop + (SlideDistance * scale);
            _fromOpacity = resuming ? _opacity : 0;
            _toOpacity = 1;
            _hiding = false;
            _moveClock.Restart();
        }
        _toTop = _restTop;

        var firstShow = !_shown;
        _shown = true;
        NextFrame();
        if (firstShow)
        {
            NativeMethods.SetWindowPos(_window.Handle, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
            Present();
        }

        _frameTimer.Start();
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    private void SlideOut()
    {
        _hiding = true;
        _fromTop = _top;
        _toTop = _top + (SlideDistance * _scale);
        _fromOpacity = _opacity;
        _toOpacity = 0;
        _moveClock.Restart();
        _frameTimer.Start();
    }

    private void NextFrame()
    {
        var progress = Progress(_moveClock, MoveDuration);
        var eased = _hiding ? progress * progress : EaseOut(progress);
        _top = _fromTop + ((_toTop - _fromTop) * eased);
        _opacity = _fromOpacity + ((_toOpacity - _fromOpacity) * eased);

        Draw();
        NativeMethods.SetWindowPos(_window.Handle, IntPtr.Zero, _left, (int)Math.Round(_top), _canvas!.Width, _canvas.Height,
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
        Present();

        if (progress < 1 || Progress(_barClock, BarDuration) < 1)
        {
            return;
        }
        _frameTimer.Stop();
        if (_hiding)
        {
            _hiding = false;
            _shown = false;
            NativeMethods.SetWindowPos(_window.Handle, IntPtr.Zero, 0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER |
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_HIDEWINDOW);
            Hidden?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Draw()
    {
        var canvas = _canvas!;
        var dark = ThemeManager.IsDark;
        double w = canvas.Width, h = canvas.Height;
        canvas.Clear();

        if (!_hasBackdrop)
        {
            // Windows 10 and early Windows 11: no Mica, so paint the Fluent background and border.
            canvas.FillRect(0, 0, w, h, dark ? new Rgba(0x20, 0x20, 0x20) : new Rgba(0xF3, 0xF3, 0xF3));
            canvas.StrokeRoundedRect(0, 0, w, h, 8 * _scale, Math.Max(1, _scale), new Rgba(0x75, 0x75, 0x75, 0x66));
        }

        var ink = dark ? new Rgba(0xFF, 0xFF, 0xFF) : new Rgba(0, 0, 0, 0xE4);
        canvas.DrawMask(_glyph!, 16 * _scale, (24 * _scale) - (_glyph!.LineHeight / 2), ink, _opacity);
        var textCentre = ((40 * _scale) + w - (14 * _scale)) / 2;
        canvas.DrawMask(_text!, textCentre - (_text!.TextWidth / 2), (22 * _scale) - (_text.LineHeight / 2), ink, _opacity);

        var grow = EaseOut(Progress(_barClock, BarDuration));
        var barWidth = (BarStartWidth + ((BarWidth - BarStartWidth) * grow)) * _scale;
        var barAlpha = (0.2 + (0.8 * grow)) * _opacity;
        canvas.FillRoundedRect((w - barWidth) / 2, h - (10 * _scale), barWidth, 3 * _scale, 1.5 * _scale,
            CurrentBarColor().WithAlpha((byte)Math.Round(255 * barAlpha)));
    }

    private void Present()
    {
        var dc = Gdi.GetDC(_window.Handle);
        if (dc != IntPtr.Zero)
        {
            Gdi.Present(dc, _canvas!);
            Gdi.ReleaseDC(_window.Handle, dc);
        }
    }

    private Rgba CurrentBarColor()
    {
        var t = EaseOut(Progress(_barClock, BarDuration));
        byte Mix(byte from, byte to) => (byte)Math.Round(from + ((to - from) * t));
        return new Rgba(Mix(_barFromColor.R, _barColor.R), Mix(_barFromColor.G, _barColor.G), Mix(_barFromColor.B, _barColor.B));
    }

    private static double Progress(Stopwatch clock, TimeSpan duration) => Math.Clamp(clock.Elapsed / duration, 0, 1);

    private static double EaseOut(double t) => 1 - ((1 - t) * (1 - t));

    private IntPtr? OnMessage(int message, IntPtr wParam, IntPtr lParam)
    {
        switch (message)
        {
            case WM_MOUSEACTIVATE:
                return MA_NOACTIVATE;
            case WM_ERASEBKGND:
                return 1;
            case WM_PAINT when _canvas is not null:
                var dc = Gdi.BeginPaint(_window.Handle, out var paint);
                Gdi.Present(dc, _canvas);
                Gdi.EndPaint(_window.Handle, ref paint);
                return IntPtr.Zero;
            default:
                return null;
        }
    }

    /// <summary>Real Mica (Windows 11 22H2+), with the frame following light/dark. Safe to call again.</summary>
    public void ApplyBackdrop()
    {
        var hwnd = _window.Handle;
        if (Environment.OSVersion.Version.Build < MicaMinimumBuild)
        {
            return;
        }

        var glass = new Gdi.MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        Gdi.DwmExtendFrameIntoClientArea(hwnd, ref glass);
        var noColor = NativeMethods.DWMWA_COLOR_NONE;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_CAPTION_COLOR, ref noColor, sizeof(int));
        var dark = ThemeManager.IsDark ? 1 : 0;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        var mica = NativeMethods.DWMSBT_MAINWINDOW;
        _hasBackdrop = NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE, ref mica, sizeof(int)) == 0;
        if (_hasBackdrop)
        {
            EnableAcrylicBlur(hwnd, ThemeManager.IsDark);
        }
    }

    private static void EnableAcrylicBlur(IntPtr hwnd, bool dark)
    {
        const uint opacity = 175;
        var tint = dark ? 0x202020u : 0xF3F3F3u;
        var accent = new NativeMethods.AccentPolicy
        {
            AccentState = NativeMethods.ACCENT_ENABLE_ACRYLICBLURBEHIND,
            GradientColor = (opacity << 24) | tint,
        };

        var size = Marshal.SizeOf(accent);
        var pointer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, pointer, false);
            var data = new NativeMethods.WindowCompositionAttributeData
            {
                Attribute = NativeMethods.WCA_ACCENT_POLICY,
                Data = pointer,
                SizeOfData = size,
            };
            NativeMethods.SetWindowCompositionAttribute(hwnd, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(pointer);
        }
    }

    private static Rgba AccentColor()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            if (key?.GetValue("AccentColor") is int abgr)
            {
                return new Rgba((byte)abgr, (byte)(abgr >> 8), (byte)(abgr >> 16));
            }
        }
        catch (System.Security.SecurityException)
        {
        }
        return new Rgba(0x1E, 0x90, 0xFF);
    }

    public void Dispose()
    {
        _frameTimer.Stop();
        _hideTimer.Stop();
        _window.Dispose();
    }
}
