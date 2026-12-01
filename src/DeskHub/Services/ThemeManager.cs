using System.Windows;
using Microsoft.Win32;
using DeskHub.Native;

namespace DeskHub.Services;

public enum AppTheme
{
    System,
    Light,
    Dark,
}

/// <summary>
/// Applies the chosen theme. "System" is resolved here from the Windows app-theme
/// setting and re-checked on every settings broadcast, so tools that flip the theme
/// on a schedule (such as PowerToys Light Switch) are followed immediately.
/// </summary>
internal static class ThemeManager
{
    private static AppTheme _choice = AppTheme.System;
    private static bool? _appliedDark;

    public static event EventHandler? ThemeChanged;

    public static void Apply(AppTheme choice)
    {
        _choice = choice;
        _appliedDark = null;
        Refresh();
    }

    /// <summary>Call on WM_SETTINGCHANGE; cheap when nothing changed.</summary>
    public static void Refresh()
    {
        var dark = _choice switch
        {
            AppTheme.Light => false,
            AppTheme.Dark => true,
            _ => !SystemUsesLightApps(),
        };
        if (dark == _appliedDark)
        {
            return;
        }
        _appliedDark = dark;

        var mode = dark ? ThemeMode.Dark : ThemeMode.Light;
        if (Application.Current is { } app)
        {
            app.ThemeMode = mode;
            foreach (Window window in app.Windows)
            {
                window.ThemeMode = mode;
                (window as OsdWindow)?.ApplyBackdrop();
                (window as MainWindow)?.ApplyBackdrop();
                (window as TrayFlyoutWindow)?.ApplyBackdrop();
            }
        }

        try
        {
            // Native (tray) menus: 1 = follow system, 2 = force dark, 3 = force light.
            NativeMethods.SetPreferredAppMode(_choice switch
            {
                AppTheme.Dark => 2,
                AppTheme.Light => 3,
                _ => 1,
            });
            NativeMethods.FlushMenuThemes();
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
        }

        ThemeChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>The theme a new window should start with.</summary>
    public static ThemeMode Current => _appliedDark == true ? ThemeMode.Dark : ThemeMode.Light;

    private static bool SystemUsesLightApps()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            // Missing value means light (the Windows default).
            return key?.GetValue("AppsUseLightTheme") is not int value || value != 0;
        }
        catch (System.Security.SecurityException)
        {
            return true;
        }
    }
}
