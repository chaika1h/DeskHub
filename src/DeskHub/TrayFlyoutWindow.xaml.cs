using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using DeskHub.Core.Devices;
using DeskHub.Core.Nothing;
using DeskHub.Core.Samsung;
using DeskHub.Core.Soundcore;
using DeskHub.Native;
using DeskHub.Services;

namespace DeskHub;

/// <summary>
/// Modern Windows 11 Acrylic/Mica Quick Flyout anchored cleanly above the taskbar when
/// right-clicking the DeskHub tray icon. Shows live device cards with artwork, battery bars,
/// inline 1-click ANC / Gaming / Disconnect controls, and an always-visible footer.
/// </summary>
public partial class TrayFlyoutWindow : Window
{
    private const double GapFromEdgeDip = 10;
    private const double SlideDistanceDip = 12;
    private static readonly Duration OpenDuration = TimeSpan.FromMilliseconds(165);

    private readonly DeviceManager _devices;
    private bool _closing;

    internal TrayFlyoutWindow(DeviceManager devices)
    {
        _devices = devices;
        InitializeComponent();

        SourceInitialized += (_, _) => SetUpWindow();
        Deactivated += (_, _) => Dismiss();
        _devices.DeviceUpdated += OnDevicesChanged;
        _devices.RosterChanged += OnRosterChanged;
        Closed += (_, _) =>
        {
            _devices.DeviceUpdated -= OnDevicesChanged;
            _devices.RosterChanged -= OnRosterChanged;
        };
    }

    public event EventHandler? OpenHomeRequested;
    public event EventHandler? AddDeviceRequested;
    public event EventHandler<string>? OpenDeviceRequested;
    public event EventHandler? RefreshRequested;
    public event EventHandler? ExitRequested;
    internal event EventHandler<(DeskDevice Device, NothingAncMode Mode)>? NothingAncChanged;
    internal event EventHandler<(DeskDevice Device, BudsNoiseMode Mode)>? BudsNoiseChanged;
    internal event EventHandler<(DeskDevice Device, SoundcoreAmbientMode Mode)>? SoundcoreAmbientChanged;

    internal void ShowAt(int cursorScreenX, int cursorScreenY)
    {
        RebuildCards();

        // Force layout measurement so ActualHeight is exact before positioning above the taskbar.
        Opacity = 0;
        Left = -9999;
        Top = -9999;
        Show();
        UpdateLayout();

        PositionAboveTaskbar(cursorScreenX, cursorScreenY);
        Activate();

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            NativeMethods.SetForegroundWindow(hwnd);
        }

        var targetTop = Top;
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        BeginAnimation(TopProperty, new DoubleAnimation(targetTop + SlideDistanceDip, targetTop, OpenDuration) { EasingFunction = ease });
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, OpenDuration) { EasingFunction = ease });
    }

    internal void Dismiss()
    {
        if (_closing) return;
        _closing = true;
        try
        {
            Close();
        }
        catch (InvalidOperationException)
        {
        }
    }

    internal void ApplyBackdrop()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        if (Environment.OSVersion.Version.Build < 22523)
        {
            FallbackBg.Visibility = Visibility.Visible;
            return;
        }

        var noColor = NativeMethods.DWMWA_COLOR_NONE;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_CAPTION_COLOR, ref noColor, sizeof(int));

        var dark = ThemeManager.Current == ThemeMode.Dark ? 1 : 0;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

        // Match OsdWindow + MainWindow: Win11 Mica frame + dark/light #202020/#F3F3F3 Acrylic blur
        // (raw DWMSBT_TRANSIENTWINDOW washes out to pale gray in Dark mode over bright desktops).
        var mica = NativeMethods.DWMSBT_MAINWINDOW;
        if (NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE, ref mica, sizeof(int)) != 0)
        {
            FallbackBg.Visibility = Visibility.Visible;
            return;
        }

        EnableAcrylicBlur(hwnd, dark == 1);
        FallbackBg.Visibility = Visibility.Collapsed;
    }

    private static void EnableAcrylicBlur(IntPtr hwnd, bool dark)
    {
        const uint opacity = 210;
        uint tint = dark ? 0x202020u : 0xF3F3F3u;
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

    private void SetUpWindow()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_STYLE);
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_STYLE, style & ~(nint)NativeMethods.WS_SYSMENU);

        var exStyle = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE);
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, exStyle | NativeMethods.WS_EX_TOOLWINDOW);

        var corner = NativeMethods.DWMWCP_ROUND;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
        ApplyBackdrop();
    }

    private void PositionAboveTaskbar(int cursorScreenX, int cursorScreenY)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        var scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

        var work = GetMonitorWorkAreaDip(cursorScreenX, cursorScreenY, scaleX, scaleY);
        var cursorX = cursorScreenX / scaleX;
        var cursorY = cursorScreenY / scaleY;

        var width = ActualWidth > 0 ? ActualWidth : Width;
        var height = ActualHeight > 0 ? ActualHeight : 220;

        var left = cursorX - (width / 2.0);
        left = Math.Clamp(left, work.Left + GapFromEdgeDip, Math.Max(work.Left + GapFromEdgeDip, work.Right - width - GapFromEdgeDip));

        // If cursor is in the bottom half (normal taskbar at bottom), anchor cleanly above work.Bottom.
        // If taskbar is at the top, anchor cleanly below work.Top.
        double top;
        if (cursorY >= work.Top + (work.Height / 2.0))
        {
            top = work.Bottom - height - GapFromEdgeDip;
        }
        else
        {
            top = work.Top + GapFromEdgeDip;
        }
        top = Math.Clamp(top, work.Top + GapFromEdgeDip, Math.Max(work.Top + GapFromEdgeDip, work.Bottom - height - GapFromEdgeDip));

        Left = Math.Round(left);
        Top = Math.Round(top);
    }

    private static Rect GetMonitorWorkAreaDip(int pxX, int pxY, double scaleX, double scaleY)
    {
        var pt = new NativeMethods.POINT { X = pxX, Y = pxY };
        var monitor = NativeMethods.MonitorFromPoint(pt, NativeMethods.MONITOR_DEFAULTTONEAREST);
        if (monitor != IntPtr.Zero)
        {
            var info = new NativeMethods.MONITORINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            if (NativeMethods.GetMonitorInfo(monitor, ref info))
            {
                var r = info.rcWork;
                return new Rect(
                    r.Left / scaleX,
                    r.Top / scaleY,
                    (r.Right - r.Left) / scaleX,
                    (r.Bottom - r.Top) / scaleY);
            }
        }
        return SystemParameters.WorkArea;
    }

    private void OnDevicesChanged(object? sender, DeskDevice e) => RebuildCards();
    private void OnRosterChanged(object? sender, EventArgs e) => RebuildCards();

    private void RebuildCards()
    {
        if (_closing) return;
        DevicesPanel.Children.Clear();

        if (_devices.Devices.Count == 0)
        {
            DevicesPanel.Children.Add(BuildEmptyCard());
            return;
        }

        foreach (var dev in _devices.Devices)
        {
            DevicesPanel.Children.Add(BuildDeviceCard(dev));
        }
    }

    private UIElement BuildEmptyCard()
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 14, 14, 14),
            Margin = new Thickness(0, 0, 0, 6),
        };
        border.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");

        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var text = new TextBlock
        {
            Text = Loc.T("NoDevicesTray"),
            FontSize = 12.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        stack.Children.Add(text);

        var addBtn = new Button
        {
            Content = Loc.T("AddDevice"),
            Padding = new Thickness(14, 5, 14, 5),
            HorizontalAlignment = HorizontalAlignment.Center,
            Cursor = Cursors.Hand,
        };
        addBtn.Click += AddDevice_Click;
        stack.Children.Add(addBtn);

        border.Child = stack;
        return border;
    }

    private UIElement BuildDeviceCard(DeskDevice dev)
    {
        var connected = dev.Connected;
        var card = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 9, 10, 9),
            Margin = new Thickness(0, 0, 0, 6),
        };
        card.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");

        var root = new StackPanel();

        // 1. Top clickable device summary row
        var headerBtn = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(4, 3, 4, 3),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
        };
        headerBtn.MouseEnter += (_, _) => headerBtn.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
        headerBtn.MouseLeave += (_, _) => headerBtn.Background = Brushes.Transparent;
        headerBtn.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            Dismiss();
            OpenDeviceRequested?.Invoke(this, dev.Id);
        };

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Device thumbnail + live status dot
        var thumbGrid = new Grid { Width = 36, Height = 36, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        var art = dev.GetArtwork(connected);
        if (art is not null)
        {
            var img = new Image
            {
                Source = art,
                Width = 34,
                Height = 34,
                Opacity = connected ? 1.0 : 0.48,
                Stretch = Stretch.Uniform,
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            thumbGrid.Children.Add(img);
        }
        else
        {
            var glyph = new TextBlock
            {
                Text = "\uE702",
                FontSize = 18,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = connected ? 0.9 : 0.45,
            };
            glyph.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
            thumbGrid.Children.Add(glyph);
        }

        var dot = new Ellipse
        {
            Width = 7,
            Height = 7,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            StrokeThickness = 1,
        };
        dot.SetResourceReference(Shape.FillProperty, connected ? "SystemFillColorSuccessBrush" : "TextFillColorDisabledBrush");
        dot.SetResourceReference(Shape.StrokeProperty, "CardBackgroundFillColorDefaultBrush");
        thumbGrid.Children.Add(dot);
        Grid.SetColumn(thumbGrid, 0);
        row.Children.Add(thumbGrid);

        // Name + subtitle
        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 8, 0) };
        var nameText = new TextBlock
        {
            Text = dev.DisplayName,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        titleStack.Children.Add(nameText);

        var subString = connected
            ? (!string.IsNullOrWhiteSpace(dev.MetaText) ? dev.MetaText : dev.StatusText)
            : dev.StatusText;
        var subText = new TextBlock
        {
            Text = subString,
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 1, 0, 0),
        };
        subText.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        titleStack.Children.Add(subText);
        Grid.SetColumn(titleStack, 1);
        row.Children.Add(titleStack);

        // Right: Battery % + subtle chevron
        var rightStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var batText = new TextBlock
        {
            Text = dev.BatteryDisplayText,
            FontSize = dev.BatteryDisplayText.Length > 6 ? 11.5 : 13.5,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = dev.SummaryBatteryPercent is not null ? (connected ? 1.0 : 0.55) : 0.4,
        };
        rightStack.Children.Add(batText);

        var chevron = new TextBlock
        {
            Text = "\uE76C",
            FontSize = 10,
            Margin = new Thickness(7, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        chevron.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        chevron.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        rightStack.Children.Add(chevron);
        Grid.SetColumn(rightStack, 2);
        row.Children.Add(rightStack);

        headerBtn.Child = row;
        root.Children.Add(headerBtn);

        // 2. Compact 3px battery bar (when battery is known)
        if (dev.SummaryBatteryPercent is { } pct)
        {
            var bar = new ProgressBar
            {
                Height = 3,
                Minimum = 0,
                Maximum = 100,
                Value = Math.Clamp(pct, 0, 100),
                Margin = new Thickness(4, 5, 4, 1),
                Opacity = connected ? 1.0 : 0.45,
            };
            var brushKey = !connected ? "AccentFillColorDefaultBrush"
                : pct <= dev.LowBatteryThreshold ? "SystemFillColorCriticalBrush"
                : pct <= dev.LowBatteryThreshold + 10 ? "SystemFillColorCautionBrush"
                : "AccentFillColorDefaultBrush";
            bar.SetResourceReference(ProgressBar.ForegroundProperty, brushKey);
            root.Children.Add(bar);
        }

        // 3. Inline 1-click quick controls for connected Bluetooth devices
        if (connected && dev.Kind != DeviceKind.RazerMouse)
        {
            var divider = new Border { Height = 1, Margin = new Thickness(2, 7, 2, 7) };
            divider.SetResourceReference(Border.BackgroundProperty, "DividerStrokeColorDefaultBrush");
            root.Children.Add(divider);

            // Noise Control 3-pill strip
            if (dev.Kind == DeviceKind.NothingAudio && dev.Nothing is { } cmf)
            {
                var anc = cmf.State.AncMode;
                var isAnc = anc is { } a && NothingProtocol.IsNoiseCancelling(a);
                root.Children.Add(BuildNoiseStrip(
                    ancActive: isAnc,
                    ambientLabel: Loc.T("AncTransparency"),
                    ambientActive: anc == NothingAncMode.Transparency,
                    offActive: anc == NothingAncMode.Off,
                    onAnc: async () =>
                    {
                        var mode = NothingAncMode.Adaptive;
                        if (await cmf.SetAncModeAsync(mode, fromUserUi: true))
                            NothingAncChanged?.Invoke(this, (dev, mode));
                    },
                    onAmbient: async () =>
                    {
                        if (await cmf.SetAncModeAsync(NothingAncMode.Transparency, fromUserUi: true))
                            NothingAncChanged?.Invoke(this, (dev, NothingAncMode.Transparency));
                    },
                    onOff: async () =>
                    {
                        if (await cmf.SetAncModeAsync(NothingAncMode.Off, fromUserUi: true))
                            NothingAncChanged?.Invoke(this, (dev, NothingAncMode.Off));
                    }));

                var lowLat = cmf.State.LowLatency == true;
                root.Children.Add(BuildQuickActionRow(
                    toggles: [(Loc.T("LowLatency"), lowLat, async () => await cmf.SetLowLatencyAsync(!lowLat))],
                    onDisconnect: async () => await dev.DisconnectAsync()));
            }
            else if (dev.Kind == DeviceKind.SamsungBuds && dev.Buds is { } buds)
            {
                var nm = buds.State.NoiseMode;
                root.Children.Add(BuildNoiseStrip(
                    ancActive: nm == BudsNoiseMode.Anc,
                    ambientLabel: Loc.T("AncAmbientShort"),
                    ambientActive: nm == BudsNoiseMode.Ambient,
                    offActive: nm == BudsNoiseMode.Off,
                    onAnc: async () =>
                    {
                        if (await buds.SetNoiseModeAsync(BudsNoiseMode.Anc, fromUserUi: true))
                            BudsNoiseChanged?.Invoke(this, (dev, BudsNoiseMode.Anc));
                    },
                    onAmbient: async () =>
                    {
                        if (await buds.SetNoiseModeAsync(BudsNoiseMode.Ambient, fromUserUi: true))
                            BudsNoiseChanged?.Invoke(this, (dev, BudsNoiseMode.Ambient));
                    },
                    onOff: async () =>
                    {
                        if (await buds.SetNoiseModeAsync(BudsNoiseMode.Off, fromUserUi: true))
                            BudsNoiseChanged?.Invoke(this, (dev, BudsNoiseMode.Off));
                    }));

                root.Children.Add(BuildQuickActionRow(
                    toggles:
                    [
                        (Loc.T("GamingMode"), buds.State.GamingMode, async () => await buds.SetGamingModeAsync(!buds.State.GamingMode)),
                        (Loc.T("TouchpadLock"), buds.State.Touch.Locked, async () => await buds.SetTouchpadLockAsync(!buds.State.Touch.Locked)),
                    ],
                    onDisconnect: async () => await dev.DisconnectAsync()));
            }
            else if (dev.Kind == DeviceKind.SoundcoreAudio && dev.Soundcore is { } sc)
            {
                if (dev.SoundcoreSpec?.SupportsNoiseControl == true)
                {
                    var am = sc.State.AmbientMode;
                    root.Children.Add(BuildNoiseStrip(
                        ancActive: am == SoundcoreAmbientMode.NoiseCanceling,
                        ambientLabel: Loc.T("AncTransparency"),
                        ambientActive: am == SoundcoreAmbientMode.Transparency,
                        offActive: am == SoundcoreAmbientMode.Normal,
                        onAnc: async () =>
                        {
                            if (await sc.SetAmbientModeAsync(SoundcoreAmbientMode.NoiseCanceling, fromUserUi: true))
                                SoundcoreAmbientChanged?.Invoke(this, (dev, SoundcoreAmbientMode.NoiseCanceling));
                        },
                        onAmbient: async () =>
                        {
                            if (await sc.SetAmbientModeAsync(SoundcoreAmbientMode.Transparency, fromUserUi: true))
                                SoundcoreAmbientChanged?.Invoke(this, (dev, SoundcoreAmbientMode.Transparency));
                        },
                        onOff: async () =>
                        {
                            if (await sc.SetAmbientModeAsync(SoundcoreAmbientMode.Normal, fromUserUi: true))
                                SoundcoreAmbientChanged?.Invoke(this, (dev, SoundcoreAmbientMode.Normal));
                        }));
                }

                var toggles = new List<(string Label, bool Active, Func<Task> Action)>();
                if (dev.SoundcoreSpec?.SupportsGamingMode == true)
                {
                    var gaming = sc.State.GamingMode == true;
                    toggles.Add((Loc.T("GamingMode"), gaming, async () => await sc.SetGamingModeAsync(!gaming)));
                }
                root.Children.Add(BuildQuickActionRow(toggles, async () => await dev.DisconnectAsync()));
            }
            else
            {
                root.Children.Add(BuildQuickActionRow([], async () => await dev.DisconnectAsync()));
            }
        }

        card.Child = root;
        return card;
    }

    private UIElement BuildNoiseStrip(
        bool ancActive,
        string ambientLabel,
        bool ambientActive,
        bool offActive,
        Func<Task> onAnc,
        Func<Task> onAmbient,
        Func<Task> onOff)
    {
        var grid = new UniformGrid { Columns = 3, Margin = new Thickness(2, 0, 2, 6) };
        grid.Children.Add(BuildPill(Loc.T("AncShort"), ancActive, onAnc, new Thickness(0, 0, 3, 0)));
        grid.Children.Add(BuildPill(ambientLabel, ambientActive, onAmbient, new Thickness(2, 0, 2, 0)));
        grid.Children.Add(BuildPill(Loc.T("AncOff"), offActive, onOff, new Thickness(3, 0, 0, 0)));
        return grid;
    }

    private UIElement BuildQuickActionRow(
        IReadOnlyList<(string Label, bool Active, Func<Task> Action)> toggles,
        Func<Task> onDisconnect)
    {
        var grid = new Grid { Margin = new Thickness(2, 0, 2, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftWrap = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var (label, active, action) in toggles)
        {
            leftWrap.Children.Add(BuildChip(label, active, action));
        }
        Grid.SetColumn(leftWrap, 0);
        grid.Children.Add(leftWrap);

        var discBtn = BuildChip(Loc.T("Disconnect"), active: false, onDisconnect, isSubtle: true);
        Grid.SetColumn(discBtn, 1);
        grid.Children.Add(discBtn);

        return grid;
    }

    private UIElement BuildPill(string label, bool active, Func<Task> action, Thickness margin)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 5, 6, 5),
            Margin = margin,
            Cursor = Cursors.Hand,
            BorderThickness = new Thickness(1),
        };

        var text = new TextBlock
        {
            Text = label,
            FontSize = 11.5,
            FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        if (active)
        {
            border.SetResourceReference(Border.BackgroundProperty, "AccentFillColorDefaultBrush");
            border.SetResourceReference(Border.BorderBrushProperty, "AccentFillColorDefaultBrush");
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextOnAccentFillColorPrimaryBrush");
        }
        else
        {
            border.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
            border.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            border.MouseEnter += (_, _) => border.SetResourceReference(Border.BackgroundProperty, "ControlFillColorSecondaryBrush");
            border.MouseLeave += (_, _) => border.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
        }

        border.MouseLeftButtonUp += async (_, e) =>
        {
            e.Handled = true;
            await action();
        };
        border.Child = text;
        return border;
    }

    private UIElement BuildChip(string label, bool active, Func<Task> action, bool isSubtle = false)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(0, 0, 5, 0),
            Cursor = Cursors.Hand,
            BorderThickness = new Thickness(1),
        };

        var text = new TextBlock
        {
            Text = label,
            FontSize = 11,
            FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
        };

        if (active)
        {
            border.SetResourceReference(Border.BackgroundProperty, "AccentFillColorDefaultBrush");
            border.SetResourceReference(Border.BorderBrushProperty, "AccentFillColorDefaultBrush");
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextOnAccentFillColorPrimaryBrush");
        }
        else if (isSubtle)
        {
            border.Background = Brushes.Transparent;
            border.BorderBrush = Brushes.Transparent;
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            border.MouseEnter += (_, _) => border.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
            border.MouseLeave += (_, _) => border.Background = Brushes.Transparent;
        }
        else
        {
            border.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
            border.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            border.MouseEnter += (_, _) => border.SetResourceReference(Border.BackgroundProperty, "ControlFillColorSecondaryBrush");
            border.MouseLeave += (_, _) => border.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
        }

        border.MouseLeftButtonUp += async (_, e) =>
        {
            e.Handled = true;
            await action();
        };
        border.Child = text;
        return border;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Dismiss();
        }
    }

    private void OpenHome_Click(object sender, RoutedEventArgs e)
    {
        Dismiss();
        OpenHomeRequested?.Invoke(this, EventArgs.Empty);
    }

    private void AddDevice_Click(object sender, RoutedEventArgs e)
    {
        Dismiss();
        AddDeviceRequested?.Invoke(this, EventArgs.Empty);
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) =>
        RefreshRequested?.Invoke(this, EventArgs.Empty);

    private void Exit_Click(object sender, RoutedEventArgs e)
    {
        Dismiss();
        ExitRequested?.Invoke(this, EventArgs.Empty);
    }
}
