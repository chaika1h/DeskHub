using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Win32;
using DeskHub.Core.Devices;
using DeskHub.Core.Input;
using DeskHub.Core.Ipc;
using DeskHub.Core.Profiles;
using DeskHub.Core.Razer;

namespace DeskHub.Services;

public enum TrayPinnedDevice
{
    None,
    Viper,
    CmfHeadphonePro,
    GalaxyBuds2,
}

/// <summary>One user-added peripheral persisted in settings.json.</summary>
internal sealed class SavedDevice
{
    public string Id { get; set; } = string.Empty;

    [JsonConverter(typeof(JsonStringEnumConverter<DeviceKind>))]
    public DeviceKind Kind { get; set; }

    public string ModelId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public ulong BluetoothAddress { get; set; }
    public ushort UsbPid { get; set; }
    public byte HidppDeviceIndex { get; set; } = 0xFF;
    public List<int>? CustomDpiStages { get; set; }
    public string? CustomArtFile { get; set; }

    /// <summary>
    /// Hides this device's card from the Home grid only; it stays in the sidebar, tray and hotkeys.
    /// Missing in older settings files, so it defaults to false (shown).
    /// </summary>
    public bool HiddenOnHome { get; set; }
}

/// <summary>Small per-user settings file in %LOCALAPPDATA%\DeskHub (auto-migrates legacy ViperControl settings).</summary>
internal sealed class AppSettings
{
    public const string LowestBatteryPinId = "__lowest__";

    private static string Folder => AppDataPaths.RootFolder;
    private static string FilePath => AppDataPaths.SettingsFilePath;

    public static string ArtFolder => AppDataPaths.ArtFolder;

    private static readonly string LegacyFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ViperControl", "settings.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>The user's ordered list of added devices. Null triggers first-run auto-discovery / migration.</summary>
    public List<SavedDevice>? Devices { get; set; }

    /// <summary>The battery type last chosen here, used when a Razer mouse can't report it.</summary>
    public BatteryChemistry? Chemistry { get; set; }

    public bool NotifyOnLowBattery { get; set; } = true;

    /// <summary>Low-battery warning percentage for Bluetooth headphones and earbuds.</summary>
    public int AudioLowBatteryPercent { get; set; } = 20;

    /// <summary>Low-battery warning percentage for Logitech HID++ 2.0 mice.</summary>
    public int LogitechLowBatteryPercent { get; set; } = 15;

    /// <summary>Show the new DPI on screen when a mouse's DPI button is pressed.</summary>
    public bool ShowDpiOsd { get; set; } = true;

    /// <summary>Show a brief OSD toast when ANC mode changes (via hotkey or on-device button/touch).</summary>
    public bool ShowAncOsd { get; set; } = true;

    /// <summary>Show a brief OSD toast when Bluetooth headphones or earbuds connect.</summary>
    public bool ShowConnectOsd { get; set; } = true;

    /// <summary>When true, single left-click on the tray icon opens the Quick Flyout (double-click opens DeskHub).</summary>
    public bool LeftClickOpensFlyout { get; set; } = true;

    /// <summary>Legacy toggle migrated into <see cref="AncCycleHotkey"/>.</summary>
    public bool AncHotkeyEnabled { get; set; } = true;

    /// <summary>Custom global shortcut to cycle ANC mode on the active headset (null = migrate from AncHotkeyEnabled).</summary>
    public HotkeyBinding? AncCycleHotkey { get; set; }

    /// <summary>Custom global shortcut to toggle Gaming / Low-Latency mode on the active headset.</summary>
    public HotkeyBinding? GamingModeHotkey { get; set; }

    /// <summary>Custom global shortcut to open / toggle the DeskHub Quick Flyout from anywhere.</summary>
    public HotkeyBinding? FlyoutToggleHotkey { get; set; }

    /// <summary>Enable automatic Game / App profiles.</summary>
    public bool ProfilesEnabled { get; set; } = true;

    /// <summary>User-defined Game / App Auto-Profiles.</summary>
    public List<AutoProfile> Profiles { get; set; } = [];

    /// <summary>Check GitHub Releases automatically for newer versions of DeskHub.</summary>
    public bool AutoCheckUpdates { get; set; } = true;

    /// <summary>UTC timestamp of the last successful GitHub Releases check (used for 6-hour startup cooldown).</summary>
    public DateTime? LastUpdateCheckUtc { get; set; }

    /// <summary>ID of the device whose battery % is drawn directly on the tray icon (null/empty = emblem, "__lowest__" = auto lowest).</summary>
    public string? TrayPinnedDeviceId { get; set; }

    /// <summary>Legacy v0.1–v0.3 tray pin setting, automatically migrated to <see cref="TrayPinnedDeviceId"/>.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<TrayPinnedDevice>))]
    public TrayPinnedDevice TrayPinnedDevice { get; set; } = TrayPinnedDevice.None;

    /// <summary>Window theme: follow Windows, or always light / dark.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<AppTheme>))]
    public AppTheme Theme { get; set; } = AppTheme.System;

    /// <summary>UI language: follow Windows, or always English / Turkish.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter<AppLanguage>))]
    public AppLanguage Language { get; set; } = AppLanguage.System;

    /// <summary>Per-install random salt used to hash Bluetooth MAC addresses in logs (never included in exported reports).</summary>
    public string? LogSalt { get; set; }

    [JsonIgnore]
    public HotkeyBinding EffectiveAncHotkey =>
        AncCycleHotkey ?? (AncHotkeyEnabled ? HotkeyBinding.DefaultAncCycle : HotkeyBinding.Empty);

    [JsonIgnore]
    public HotkeyBinding EffectiveGamingHotkey => GamingModeHotkey ?? HotkeyBinding.Empty;

    [JsonIgnore]
    public HotkeyBinding EffectiveFlyoutHotkey => FlyoutToggleHotkey ?? HotkeyBinding.Empty;

    /// <summary>
    /// Replaces writing the file. Set in the window process, because only the tray process writes settings.json.
    /// </summary>
    [JsonIgnore]
    public Action? SaveElsewhere { get; set; }

    /// <summary>Raised after the settings were saved.</summary>
    public event EventHandler? Saved;

    public string GetOrCreateLogSalt()
    {
        if (string.IsNullOrWhiteSpace(LogSalt))
        {
            LogSalt = System.Security.Cryptography.RandomNumberGenerator.GetHexString(16, lowercase: true);
            Save();
        }
        return LogSalt;
    }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new();
            }

            // One-time seamless migration from ViperControl (skipped in isolated test/smoke-test data directories).
            if (!AppDataPaths.IsOverridden && File.Exists(LegacyFilePath))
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

    public JsonObject ToJson() => JsonSerializer.SerializeToNode(this, Json)!.AsObject();

    public static AppSettings FromJson(JsonObject json) => json.Deserialize<AppSettings>(Json)!;

    /// <summary>
    /// Takes over the given properties. Devices and profiles that are already here keep their object,
    /// because the rest of the app holds on to them.
    /// </summary>
    public void Merge(JsonObject changes)
    {
        var all = ToJson();
        JsonChanges.Apply(changes, all);
        var merged = FromJson(all);
        Devices = MergeList(Devices, merged.Devices, d => d.Id);
        Profiles = MergeList(Profiles, merged.Profiles, p => p.Id) ?? [];
        CopyProperties(merged, this, except: [nameof(Devices), nameof(Profiles)]);
    }

    private static List<T>? MergeList<T>(List<T>? current, List<T>? incoming, Func<T, string> id) where T : class
    {
        if (current is null || incoming is null)
        {
            return incoming;
        }
        var merged = incoming.Select(item =>
        {
            if (current.Find(c => string.Equals(id(c), id(item), StringComparison.Ordinal)) is not { } existing)
            {
                return item;
            }
            CopyProperties(item, existing);
            return existing;
        }).ToList();
        current.Clear();
        current.AddRange(merged);
        return current;
    }

    private static void CopyProperties<T>(T from, T to, params string[] except)
    {
        foreach (var property in typeof(T).GetProperties())
        {
            if (property.CanWrite && !except.Contains(property.Name) &&
                !Attribute.IsDefined(property, typeof(JsonIgnoreAttribute)))
            {
                property.SetValue(to, property.GetValue(from));
            }
        }
    }

    public void Save()
    {
        if (SaveElsewhere is { } save)
        {
            save();
        }
        else
        {
            WriteFile();
        }
        Saved?.Invoke(this, EventArgs.Empty);
    }

    private void WriteFile()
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
