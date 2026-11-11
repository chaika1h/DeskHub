using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using ViperControl.Core;

namespace ViperControl.Services;

/// <summary>Small per-user settings file in %LOCALAPPDATA%\ViperControl.</summary>
internal sealed class AppSettings
{
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ViperControl");
    private static readonly string FilePath = Path.Combine(Folder, "settings.json");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>The battery type last chosen here, used when the mouse can't report it.</summary>
    public BatteryChemistry? Chemistry { get; set; }

    public bool NotifyOnLowBattery { get; set; } = true;

    /// <summary>Show the new DPI on screen when the DPI button is pressed.</summary>
    public bool ShowDpiOsd { get; set; } = true;

    /// <summary>Colour per DPI stage slot (index 0 = stage 1), as #RRGGBB.</summary>
    public List<string> StageColors { get; set; } = [.. Services.StageColors.Defaults];

    /// <summary>Window theme: follow Windows, or always light / dark.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<AppTheme>))]
    public AppTheme Theme { get; set; } = AppTheme.System;

    /// <summary>UI language: follow Windows, or always English / Turkish.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<AppLanguage>))]
    public AppLanguage Language { get; set; } = AppLanguage.System;

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new();
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A damaged settings file just means defaults.
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not fatal: the setting still applies for this session.
        }
    }
}

/// <summary>Start-with-Windows via the per-user Run key (no admin rights needed).</summary>
internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "ViperControl";

    private static string Command => $"\"{Environment.ProcessPath}\" --tray";

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string value &&
                   value.Contains(Environment.ProcessPath ?? "\0", StringComparison.OrdinalIgnoreCase);
        }
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
        {
            key.SetValue(ValueName, Command);
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }

    /// <summary>If the exe was moved, point the existing entry at the new location.</summary>
    public static void RepairIfMoved()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key?.GetValue(ValueName) is string value &&
            !value.Contains(Environment.ProcessPath ?? "\0", StringComparison.OrdinalIgnoreCase))
        {
            key.SetValue(ValueName, Command);
        }
    }
}
