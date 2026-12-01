using System.IO;

namespace DeskHub.Services;

/// <summary>
/// Resolves DeskHub's per-user data directory dynamically from <c>DESKHUB_DATA_DIR</c> when set
/// (for isolated UI tests and CI smoke runs), falling back to <c>%LOCALAPPDATA%\DeskHub</c>.
/// </summary>
internal static class AppDataPaths
{
    public const string OverrideEnvVar = "DESKHUB_DATA_DIR";

    public static bool IsOverridden => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(OverrideEnvVar));

    public static string RootFolder
    {
        get
        {
            var env = Environment.GetEnvironmentVariable(OverrideEnvVar);
            if (!string.IsNullOrWhiteSpace(env))
            {
                return env.Trim();
            }
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DeskHub");
        }
    }

    public static string SettingsFilePath => Path.Combine(RootFolder, "settings.json");
    public static string ArtFolder => Path.Combine(RootFolder, "art");
    public static string DeviceLogPath => Path.Combine(RootFolder, "device.log");
    public static string MemoryLogPath => Path.Combine(RootFolder, "memory.log");
    public static string EventsLogPath => Path.Combine(RootFolder, "events.log");
}
