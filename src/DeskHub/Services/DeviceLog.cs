using System.IO;

namespace DeskHub.Services;

/// <summary>
/// Records device connection events, Bluetooth RFCOMM state, low-level error details, and crashes
/// to %LOCALAPPDATA%\DeskHub\device.log.
/// </summary>
internal static class DeviceLog
{
    // Both DeskHub processes write to the file.
    private static readonly Mutex Gate = new(initiallyOwned: false, @"Local\DeskHub.DeviceLog");

    public static string FilePath => AppDataPaths.DeviceLogPath;

    public static void Write(string message)
    {
        using (Enter())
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

    private static Releaser Enter()
    {
        try
        {
            Gate.WaitOne();
        }
        catch (AbandonedMutexException)
        {
            // The other process ended while writing. The file is still fine.
        }
        return default;
    }

    private readonly struct Releaser : IDisposable
    {
        public void Dispose() => Gate.ReleaseMutex();
    }

    /// <summary>
    /// Builds a sanitized, clipboard-ready diagnostic report containing DeskHub/OS metadata,
    /// configured device summaries (zero MACs or serials), and the redacted tail of <c>device.log</c>.
    /// </summary>
    public static string BuildDiagnosticReport(
        AppSettings settings,
        IEnumerable<DeskDevice> devices,
        bool includeRawProtocolFrames)
    {
        var salt = settings.GetOrCreateLogSalt();
        var deviceList = devices.ToList();
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"DeskHub {UpdateService.CurrentVersionString} ({Environment.OSVersion})");
        sb.AppendLine($"Generated UTC: {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z");
        sb.AppendLine();
        sb.AppendLine("Devices:");
        if (deviceList.Count == 0)
        {
            sb.AppendLine("  (none configured)");
        }
        else
        {
            foreach (var d in deviceList)
            {
                var safeId = DeskHub.Core.Diagnostics.LogRedactor.SanitizeDeviceId(d.Id, salt);
                var fw = d.FirmwareVersion;
                var fwPart = string.IsNullOrWhiteSpace(fw) ? "" : $", fw={fw}";
                var verPart = d.IsVerified ? "verified" : "experimental";
                sb.AppendLine($"  - {d.SafeModelName} [{d.Kind}, model={d.Config.ModelId}, {verPart}, id={safeId}, connected={d.Connected}{fwPart}]");
            }
        }

        sb.AppendLine();
        sb.AppendLine("Recent device.log:");
        string rawTail;
        using (Enter())
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var lines = File.ReadAllLines(FilePath);
                    var start = Math.Max(0, lines.Length - 150);
                    rawTail = string.Join(Environment.NewLine, lines[start..]);
                }
                else
                {
                    rawTail = "(no log entries yet)";
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                rawTail = $"(unable to read log: {ex.Message})";
            }
        }

        var customNames = deviceList
            .Select(d => (d.DisplayName, d.SafeModelName))
            .ToList();
        var redacted = DeskHub.Core.Diagnostics.LogRedactor.RedactLogText(
            rawTail,
            salt,
            customNames,
            includeRawProtocolFrames);
        sb.AppendLine(redacted);
        return sb.ToString();
    }
}
