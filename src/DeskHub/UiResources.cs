using System.Windows;
using System.Windows.Media;
using DeskHub.Core.Drawing;
using DeskHub.Services;

namespace DeskHub;

/// <summary>
/// Feeds the current language and theme into WPF. Kept apart from <see cref="Loc"/> and
/// <see cref="ThemeManager"/> so the tray process can use those without loading WPF.
/// </summary>
internal static class UiResources
{
    private static readonly ResourceDictionary Strings = new();
    private static bool _attached;

    /// <summary>The theme a new window should start with.</summary>
    public static ThemeMode Theme => ThemeManager.IsDark ? ThemeMode.Dark : ThemeMode.Light;

    /// <summary>Call before anything else subscribes, so windows refresh after their resources have changed.</summary>
    public static void FollowServices()
    {
        Loc.Changed += (_, _) => RefreshStrings();
        ThemeManager.ThemeChanged += (_, _) => ApplyTheme();
    }

    public static SolidColorBrush Brush(Rgba color)
    {
        var brush = new SolidColorBrush(Color.FromArgb(color.A, color.R, color.G, color.B));
        brush.Freeze();
        return brush;
    }

    private static void RefreshStrings()
    {
        foreach (var (key, text) in Loc.All)
        {
            Strings["S." + key] = text;
        }
        if (!_attached && Application.Current is { } app)
        {
            app.Resources.MergedDictionaries.Add(Strings);
            _attached = true;
        }
    }

    private static void ApplyTheme()
    {
        if (Application.Current is not { } app)
        {
            return;
        }
        app.ThemeMode = Theme;
        foreach (Window window in app.Windows)
        {
            window.ThemeMode = Theme;
            (window as MainWindow)?.ApplyBackdrop();
            (window as TrayFlyoutWindow)?.ApplyBackdrop();
        }
    }
}
