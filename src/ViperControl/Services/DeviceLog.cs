using System.IO;

namespace ViperControl.Services;

/// <summary>
/// Records when the connection to the mouse is lost and regained, with the low-level
/// details of the failing exchange, to %LOCALAPPDATA%\ViperControl\device.log.
/// Only changes are written, so an asleep mouse doesn't fill the log.
/// </summary>
internal static class DeviceLog
{
    private static readonly object Gate = new();

    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ViperControl", "device.log");

    public static void Write(string message)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > 256 * 1024)
                {
                    info.Delete();
                }
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
