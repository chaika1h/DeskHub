using System.Diagnostics;
using System.IO;

namespace ViperControl.Services;

/// <summary>
/// Records the app's memory use at notable moments to %LOCALAPPDATA%\ViperControl\memory.log,
/// so memory can be tuned from real numbers. Task Manager's "Memory" column is closest to
/// the working set shown here.
/// </summary>
internal static class MemoryLog
{
    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ViperControl", "memory.log");

    public static void Write(string moment)
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            process.Refresh();
            const double mb = 1024 * 1024;
            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {moment,-28} " +
                       $"working set {process.WorkingSet64 / mb,6:F1} MB   private {process.PrivateMemorySize64 / mb,6:F1} MB   " +
                       $"managed heap {GC.GetTotalMemory(false) / mb,5:F1} MB";

            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var info = new FileInfo(FilePath);
            if (info.Exists && info.Length > 128 * 1024)
            {
                info.Delete();
            }
            File.AppendAllText(FilePath, line + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
        }
    }
}
