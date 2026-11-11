using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ViperControl.Native;
using ViperControl.Services;

namespace ViperControl;

/// <summary>
/// A brief flyout above the taskbar showing the new DPI, with a bar in the stage's colour.
/// Window setup follows MicaWPF's MicaWindow and size/motion follow FluentFlyout's
/// lock-keys flyout: real Mica, 160 x 50, 16 px above the taskbar, 20 px slide with a
/// 300 ms fade, 60 x 3 indicator. It never takes focus.
/// </summary>
public partial class DpiOsdWindow : Window
{
    private const double SlideDistance = 20;
    private const double GapAboveTaskbar = 16;
    private const double MinWidthPx = 160;
    private const double BarOnWidth = 60;
    private const double BarOffWidth = 36;
    private static readonly Duration MoveDuration = TimeSpan.FromMilliseconds(300);
    private static readonly Duration BarDuration = TimeSpan.FromMilliseconds(200); // FluentFlyout: duration / 1.5
    private static readonly TimeSpan VisibleFor = TimeSpan.FromSeconds(2);

    private readonly DispatcherTimer _hideTimer;

    /// <summary>Raised after the flyout has faded out.</summary>
    public event EventHandler? Hidden;
    private readonly SolidColorBrush _barBrush = new(Colors.Gray);
    private bool _shown;
    private bool _hiding;

    public DpiOsdWindow()
    {
        InitializeComponent();
        Bar.Fill = _barBrush;
        _hideTimer = new DispatcherTimer { Interval = VisibleFor };
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            AnimateOut();
        };
        SourceInitialized += (_, _) => SetUpWindow();
    }

    /// <summary>
    /// Creates and draws the window once, off-screen, then hides it. Showing it later
    /// never flashes an empty frame because the content is already rendered.
    /// </summary>
    public void Prepare()
    {
        Left = 0;
        Top = -9999;
        Opacity = 0;
        Show();
        SetVisible(false);
    }

    /// <param name="stageColor">The stage's colour, or null to use the accent colour.</param>
    internal void ShowChange(DpiChange change, Color? stageColor)
    {
        ValueText.Text = $"{StageRow.Format(change.Dpi)} DPI";
        // Grow for long values such as "16000 × 32000 DPI" (FluentFlyout: text + 56 px).
        ValueText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Width = Math.Max(MinWidthPx, Math.Ceiling(ValueText.DesiredSize.Width + 56 + 18));

        var color = stageColor ?? (TryFindResource("SystemAccentColor") as Color? ?? Colors.DodgerBlue);
        if (!_shown || _hiding)
        {
            _barBrush.BeginAnimation(SolidColorBrush.ColorProperty, null);
            _barBrush.Color = color;
            AnimateIn();
        }
        else
        {
            _barBrush.BeginAnimation(SolidColorBrush.ColorProperty,
                new ColorAnimation(color, BarDuration) { EasingFunction = Ease(EasingMode.EaseOut) });
        }

        // Indicator grows from FluentFlyout's "off" state (36 px, 20 %) to "on" (60 px, 100 %).
        Bar.BeginAnimation(WidthProperty,
            new DoubleAnimation(BarOffWidth, BarOnWidth, BarDuration) { EasingFunction = Ease(EasingMode.EaseOut) });
        Bar.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0.2, 1, BarDuration) { EasingFunction = Ease(EasingMode.EaseOut) });

        _hideTimer.Stop();
        _hideTimer.Start();
    }

    private void AnimateIn()
    {
        var resuming = _hiding && _shown;
        _hiding = false;
        _shown = true;

        var area = SystemParameters.WorkArea;
        Left = area.Left + ((area.Width - Width) / 2);
        var target = area.Bottom - Height - GapAboveTaskbar;
        var fromTop = resuming ? Top : target + SlideDistance;
        var fromOpacity = resuming ? Opacity : 0;

        BeginAnimation(TopProperty,
            new DoubleAnimation(fromTop, target, MoveDuration) { EasingFunction = Ease(EasingMode.EaseOut) });
        BeginAnimation(OpacityProperty,
            new DoubleAnimation(fromOpacity, 1, MoveDuration) { EasingFunction = Ease(EasingMode.EaseOut) });

        if (!resuming)
        {
            SetVisible(true);
        }
    }

    private void AnimateOut()
    {
        _hiding = true;
        BeginAnimation(TopProperty,
            new DoubleAnimation(Top + SlideDistance, MoveDuration) { EasingFunction = Ease(EasingMode.EaseIn) });
        var fade = new DoubleAnimation(0, MoveDuration) { EasingFunction = Ease(EasingMode.EaseIn) };
        fade.Completed += (_, _) =>
        {
            if (!_hiding)
            {
                return; // a new DPI change arrived mid-way
            }
            _hiding = false;
            _shown = false;
            SetVisible(false);
            Hidden?.Invoke(this, EventArgs.Empty);
        };
        BeginAnimation(OpacityProperty, fade);
    }

    private static IEasingFunction Ease(EasingMode mode) => new QuadraticEase { EasingMode = mode };

    /// <summary>Shows or hides without activating and without WPF re-laying-out the window.</summary>
    private void SetVisible(bool visible)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }
        NativeMethods.SetWindowPos(hwnd, visible ? NativeMethods.HWND_TOPMOST : IntPtr.Zero, 0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE |
            (visible ? NativeMethods.SWP_SHOWWINDOW : NativeMethods.SWP_HIDEWINDOW | NativeMethods.SWP_NOZORDER));
    }

    private void SetUpWindow()
    {
        var hwnd = new WindowInteropHelper(this).Handle;

        // No system menu: without this Windows draws a close button on the glass frame.
        var style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_STYLE);
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_STYLE, style & ~(nint)NativeMethods.WS_SYSMENU);

        // Never activates and stays out of Alt+Tab.
        var exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE,
            exStyle | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW);

        var corner = NativeMethods.DWMWCP_ROUND;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
        ApplyBackdrop();
    }

    /// <summary>Real Mica (Windows 11 22H2+), with the frame following light/dark. Safe to call again.</summary>
    internal void ApplyBackdrop()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        if (Environment.OSVersion.Version.Build < 22523)
        {
            Fallback.Visibility = Visibility.Visible;
            return;
        }

        var noColor = NativeMethods.DWMWA_COLOR_NONE;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_CAPTION_COLOR, ref noColor, sizeof(int));
        var dark = ThemeManager.Current == ThemeMode.Dark ? 1 : 0;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        var mica = NativeMethods.DWMSBT_MAINWINDOW;
        if (NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE, ref mica, sizeof(int)) != 0)
        {
            Fallback.Visibility = Visibility.Visible;
            return;
        }
        EnableAcrylicBlur(hwnd, dark == 1);
    }

    /// <summary>
    /// The see-through blur FluentFlyout enables by default on top of Mica: the theme's
    /// base colour (#F3F3F3 light, #202020 dark) at 175/255 opacity over a blurred backdrop.
    /// </summary>
    private static void EnableAcrylicBlur(IntPtr hwnd, bool dark)
    {
        const uint opacity = 175;
        uint tint = dark ? 0x202020u : 0xF3F3F3u;
        var accent = new NativeMethods.AccentPolicy
        {
            AccentState = NativeMethods.ACCENT_ENABLE_ACRYLICBLURBEHIND,
            GradientColor = (opacity << 24) | tint,
        };

        var size = System.Runtime.InteropServices.Marshal.SizeOf(accent);
        var pointer = System.Runtime.InteropServices.Marshal.AllocHGlobal(size);
        try
        {
            System.Runtime.InteropServices.Marshal.StructureToPtr(accent, pointer, false);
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
            System.Runtime.InteropServices.Marshal.FreeHGlobal(pointer);
        }
    }
}
