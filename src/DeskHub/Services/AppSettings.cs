using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;
using DeskHub.Core.Razer;

namespace DeskHub.Services;

public enum TrayPinnedDevice
{
    None,
    Viper,
    CmfHeadphonePro,
    GalaxyBuds2,
}

/// <summary>Small per-user settings file in %LOCALAPPDATA%\DeskHub (auto-migrates legacy ViperControl settings).</summary>
internal sealed class AppSettings
{
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskHub");
    private static readonly string FilePath = Path.Combine(Folder, "settings.json");

    private static readonly string LegacyFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ViperControl", "settings.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>The battery type last chosen here, used when the mouse can't report it.</summary>
    public BatteryChemistry? Chemistry { get; set; }

    public bool NotifyOnLowBattery { get; set; } = true;

    /// <summary>Low-battery warning percentage for Bluetooth headphones and earbuds.</summary>
    public int AudioLowBatteryPercent { get; set; } = 20;

    /// <summary>Show the new DPI on screen when the mouse's DPI button is pressed.</summary>
    public bool ShowDpiOsd { get; set; } = true;

    /// <summary>Show a brief OSD toast when ANC mode changes (via hotkey or on-device button/touch).</summary>
    public bool ShowAncOsd { get; set; } = true;

    /// <summary>Show a brief OSD toast when Bluetooth headphones or earbuds connect.</summary>
    public bool ShowConnectOsd { get; set; } = true;

    /// <summary>Enable global keyboard shortcut (Ctrl+Alt+A) to cycle ANC mode on the connected headset.</summary>
    public bool AncHotkeyEnabled { get; set; } = true;

    /// <summary>Check GitHub Releases automatically for newer versions of DeskHub.</summary>
    public bool AutoCheckUpdates { get; set; } = true;

    /// <summary>Optional device whose battery % is drawn directly on the tray icon instead of the DeskHub emblem.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<TrayPinnedDevice>))]
    public TrayPinnedDevice TrayPinnedDevice { get; set; } = TrayPinnedDevice.None;

    /// <summary>Window theme: follow Windows, or always light / dark.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<AppTheme>))]
    public AppTheme Theme { get; set; } = AppTheme.System;

    /// <summary>UI language: follow Windows, or always English / Turkish.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<AppLanguage>))]
    public AppLanguage Language { get; set; } = AppLanguage.System;

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new();
            }

            // One-time seamless migration from ViperControl.
            if (File.Exists(LegacyFilePath))
            {
                var migrated = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(LegacyFilePath), Json) ?? new();
                migrated.Save();
                DeviceLog.Write("Migrated settings from legacy ViperControl installation.");
                return migrated;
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
    private const string ValueName = "DeskHub";
    private const string LegacyValueName = "ViperControl";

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
            key.DeleteValue(LegacyValueName, throwOnMissingValue: false);
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }

    /// <summary>
    /// If the exe was moved, point the existing entry at the new location.
    /// Also migrates a legacy ViperControl startup entry to DeskHub cleanly.
    /// </summary>
    public static void RepairIfMoved()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key is null)
        {
            return;
        }

        if (key.GetValue(LegacyValueName) is string)
        {
            key.DeleteValue(LegacyValueName, throwOnMissingValue: false);
            key.SetValue(ValueName, Command);
            return;
        }

        if (key.GetValue(ValueName) is string value &&
            !value.Contains(Environment.ProcessPath ?? "\0", StringComparison.OrdinalIgnoreCase))
        {
            key.SetValue(ValueName, Command);
        }
    }
}
