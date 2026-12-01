using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Animation;
using DeskHub.Services;

namespace DeskHub.Pages;

internal sealed record Choice<T>(T Value, string Label);

/// <summary>
/// Shared WPF visual helpers moved out of <see cref="MainWindow"/> for reuse by per-page UserControls.
/// </summary>
internal static class PageUiHelpers
{
    public static readonly int[] LowBatteryLevels = [5, 10, 15, 20, 25, 30, 35, 40, 45, 50];
    public static readonly Duration PageDuration = TimeSpan.FromMilliseconds(200);
    public static readonly Duration RevealDuration = TimeSpan.FromMilliseconds(170);
    public static readonly Duration BarDuration = TimeSpan.FromMilliseconds(240);

    public static IEasingFunction EaseOut() => new CubicEase { EasingMode = EasingMode.EaseOut };

    public static void SetPanelRevealed(UIElement panel, bool show)
    {
        var wasVisible = panel.Visibility == Visibility.Visible;
        if (show && !wasVisible)
        {
            panel.Visibility = Visibility.Visible;
            panel.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(0, 1, RevealDuration) { EasingFunction = EaseOut() });
            if (panel.RenderTransform is System.Windows.Media.TranslateTransform transform)
            {
                transform.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,
                    new DoubleAnimation(6, 0, RevealDuration) { EasingFunction = EaseOut() });
            }
        }
        else if (!show && wasVisible)
        {
            panel.Visibility = Visibility.Collapsed;
        }
    }

    public static void AnimateBar(ProgressBar bar, double target)
    {
        if (Math.Abs(bar.Value - target) < 0.1)
        {
            return;
        }
        bar.BeginAnimation(RangeBase.ValueProperty,
            new DoubleAnimation(target, BarDuration) { EasingFunction = EaseOut() });
    }

    public static void SetBarBrush(ProgressBar bar, int? pct, int warnAt, bool live)
    {
        var brush = pct is not { } p || !live ? "AccentFillColorDefaultBrush"
            : p <= warnAt ? "SystemFillColorCriticalBrush"
            : p <= warnAt + 10 ? "SystemFillColorCautionBrush"
            : "AccentFillColorDefaultBrush";
        bar.SetResourceReference(RangeBase.ForegroundProperty, brush);
    }

    public static void ApplyHeaderArt(Image image, DeskDevice dev, bool active, FrameworkElement? fallback = null)
    {
        var art = dev.GetArtwork(active);
        if (art is not null)
        {
            if (!ReferenceEquals(image.Source, art)) image.Source = art;
            image.Opacity = active ? 1.0 : 0.48;
            image.Visibility = Visibility.Visible;
            if (fallback is not null) fallback.Visibility = Visibility.Collapsed;
        }
        else
        {
            image.Visibility = Visibility.Collapsed;
            if (fallback is not null)
            {
                fallback.Visibility = Visibility.Visible;
                fallback.Opacity = active ? 1.0 : 0.48;
            }
        }
    }

    public static void ApplyBuiltInArt(Image image, string key, bool active, double offlineOpacity = 0.48)
    {
        var target = DeviceArt.Get(key, active);
        if (!ReferenceEquals(image.Source, target)) image.Source = target;
        image.Opacity = active ? 1.0 : offlineOpacity;
    }

    public static void SelectChoice<T>(ComboBox combo, T value)
    {
        if (combo.ItemsSource is not IEnumerable<Choice<T>> items) return;
        combo.SelectedItem = items.FirstOrDefault(c => EqualityComparer<T>.Default.Equals(c.Value, value));
    }

    public static void SelectEnum<T>(ComboBox combo, T? value) where T : struct, Enum
    {
        if (value is null || combo.ItemsSource is not IEnumerable<Choice<T>> items)
        {
            combo.SelectedItem = null;
            return;
        }
        combo.SelectedItem = items.FirstOrDefault(c => EqualityComparer<T>.Default.Equals(c.Value, value.Value));
    }

    /// <summary>
    /// Shows <c>Tag="divider"</c> borders only between two visible rows in a card's StackPanel,
    /// returning true if at least one non-divider row is visible.
    /// </summary>
    public static bool SyncDynamicCardDividers(StackPanel panel)
    {
        var seenVisibleRow = false;
        Border? pendingDivider = null;

        foreach (UIElement child in panel.Children)
        {
            if (child is Border b && Equals(b.Tag, "divider"))
            {
                b.Visibility = Visibility.Collapsed;
                if (seenVisibleRow)
                {
                    pendingDivider = b;
                }
                continue;
            }

            if (child.Visibility == Visibility.Visible)
            {
                if (pendingDivider is not null)
                {
                    pendingDivider.Visibility = Visibility.Visible;
                    pendingDivider = null;
                }
                seenVisibleRow = true;
            }
        }

        return seenVisibleRow;
    }

    public static void IgnoreMouseWheelWhenClosed(params ComboBox[] combos)
    {
        foreach (var combo in combos)
        {
            combo.PreviewMouseWheel += ClosedComboBox_PreviewMouseWheel;
        }
    }

    private static void ClosedComboBox_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (sender is not ComboBox { IsDropDownOpen: false } combo) return;
        e.Handled = true;
        var forwarded = new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
            Source = sender,
        };
        (combo.Parent as UIElement)?.RaiseEvent(forwarded);
    }
}
