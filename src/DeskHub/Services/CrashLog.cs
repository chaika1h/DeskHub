using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using DeskHub.Core.Diagnostics;

namespace DeskHub.Services;

/// <summary>
/// Records in device.log when DeskHub starts, exits and crashes. A crash in native code, such as a
/// driver's, ends the process before it can write anything. So the tray process leaves a file behind while
/// it runs, and if the next start still finds it, it looks up what Windows recorded about the crash.
/// </summary>
internal static class CrashLog
{
    private const int ManagedExceptionExitCode = unchecked((int)0xE0434352);
    private const int MaxDetailsLength = 6000;

    // Windows writes its record a moment after the process has ended, when DeskHub may be running again already.
    private const int LookupAttempts = 15;
    private static readonly TimeSpan LookupInterval = TimeSpan.FromSeconds(2);

    // Only the tray process that wrote the file may delete it, not a second copy that is about to leave.
    private static bool _ownsRunFile;
    private static bool _sessionEnding;

    /// <summary>The run of the tray process that the file belongs to.</summary>
    private sealed record Run(string Version, DateTime StartedUtc, int ProcessId, string Exe);

    private static string RunFile => Path.Combine(AppDataPaths.RootFolder, "running.json");

    /// <summary>Call first in every DeskHub process.</summary>
    public static void CatchUnhandledExceptions(string processName) =>
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var thread = Thread.CurrentThread.Name ?? $"#{Environment.CurrentManagedThreadId}";
            DeviceLog.Write($"DeskHub crashed: unhandled exception in the {processName} process, thread {thread}: " +
                            Clean($"{args.ExceptionObject}"));
            // The cause is known, so the next start has nothing to look up.
            DeleteRunFile();
        };

    public static void TrayStarted()
    {
        if (ReadRunFile() is { } previous)
        {
            DeviceLog.Write($"The previous run (version {previous.Version}, started {previous.StartedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}) " +
                            "ended without exiting.");
            _ = Task.Run(() => LogWindowsRecordAsync(previous.Exe, previous.ProcessId, previous.StartedUtc));
        }

        DeviceLog.Write($"DeskHub {UpdateService.CurrentVersionString} started ({Environment.OSVersion.VersionString}).");
        try
        {
            var run = new Run(UpdateService.CurrentVersionString, DateTime.UtcNow, Environment.ProcessId,
                Path.GetFileName(Environment.ProcessPath) ?? "DeskHub.exe");
            _ownsRunFile = true;
            File.WriteAllText(RunFile, JsonSerializer.Serialize(run));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static void TrayExited()
    {
        DeviceLog.Write("DeskHub exited.");
        DeleteRunFile();
    }

    /// <summary>Windows ends the process right after this, without letting it exit by itself.</summary>
    public static void SessionEnding()
    {
        _sessionEnding = true;
        DeviceLog.Write("DeskHub is closing because Windows is signing out or shutting down.");
        DeleteRunFile();
    }

    /// <summary>Called in the tray process when the window process is gone.</summary>
    public static async Task WindowProcessEndedAsync(int exitCode, int processId, DateTime startedUtc)
    {
        if (exitCode == 0 || _sessionEnding)
        {
            return;
        }
        DeviceLog.Write($"The window process ended unexpectedly (exit code 0x{exitCode:X8}).");
        if (exitCode == ManagedExceptionExitCode)
        {
            // It has logged the exception itself.
            return;
        }
        await Task.Run(() => LogWindowsRecordAsync(Path.GetFileName(Environment.ProcessPath)!, processId, startedUtc));
    }

    /// <summary>For tests/check-tray-process.ps1: crashes like a bug in DeskHub ("exception") or in a driver ("native").</summary>
    public static void Crash(string kind)
    {
        if (kind == "native")
        {
            RaiseFailFastException(IntPtr.Zero, IntPtr.Zero, 0);
        }
        new Thread(() => throw new InvalidOperationException("Crash test")) { Name = "Crash test" }.Start();
    }

    private static async Task LogWindowsRecordAsync(string exe, int processId, DateTime sinceUtc)
    {
        for (var attempt = 1; !TryLogWindowsRecord(exe, processId, sinceUtc, isLastAttempt: attempt == LookupAttempts); attempt++)
        {
            await Task.Delay(LookupInterval);
        }
    }

    /// <summary>Returns false when Windows has no record of the crash yet.</summary>
    private static bool TryLogWindowsRecord(string exe, int processId, DateTime sinceUtc, bool isLastAttempt)
    {
        try
        {
            var since = sinceUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
            using var reader = new EventLogReader(new EventLogQuery("Application", PathType.LogName,
                "*[System[(Provider[@Name='Application Error'] or Provider[@Name='.NET Runtime']) " +
                $"and TimeCreated[@SystemTime >= '{since}']]]"));

            (DateTime Time, string Text)? crash = null, runtime = null;
            while (reader.ReadEvent() is { } record)
            {
                using (record)
                {
                    // As XML, because Windows versions differ in whether the numbers are stored as text.
                    var values = XElement.Parse(record.ToXml()).Descendants()
                        .Where(e => e.Name.LocalName == "Data").Select(e => e.Value).ToList();
                    var time = record.TimeCreated ?? DateTime.MinValue;
                    if (record.ProviderName == "Application Error")
                    {
                        if (values.Count > 8 && IsProcess(values[0], values[8], exe, processId))
                        {
                            crash = (time, $"exception {Hex(values[6])} in {values[3]} {values[4]} at offset {Hex(values[7])}");
                        }
                    }
                    else if (values.Count > 0 && values[0].Contains($"Application: {exe}", StringComparison.OrdinalIgnoreCase))
                    {
                        runtime = (time, values[0]);
                    }
                }
            }

            if (crash is null && !isLastAttempt)
            {
                return false;
            }
            if (crash is { } c)
            {
                DeviceLog.Write($"Windows recorded a crash at {c.Time:HH:mm:ss}: {c.Text}");
            }
            // .NET's record doesn't say which of DeskHub's processes it is about, so go by the time.
            if (runtime is { } r && (crash is null || (r.Time - crash.Value.Time).Duration() < TimeSpan.FromMinutes(1)))
            {
                DeviceLog.Write($".NET recorded a crash at {r.Time:HH:mm:ss}: {Clean(r.Text)}");
            }
            else if (crash is null)
            {
                DeviceLog.Write("Windows recorded no crash, so the PC may have lost power or something ended DeskHub.");
            }
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or InvalidOperationException or XmlException)
        {
            DeviceLog.Write($"Couldn't read Windows' crash records: {ex.Message}");
        }
        return true;
    }

    private static bool IsProcess(string recordedExe, string recordedId, string exe, int processId) =>
        string.Equals(recordedExe, exe, StringComparison.OrdinalIgnoreCase) &&
        int.TryParse(Hex(recordedId)[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id) &&
        id == processId;

    private static string Hex(string number) =>
        number.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? number : "0x" + number;

    private static string Clean(string details)
    {
        details = LogRedactor.RedactUserPaths(details.Trim());
        return details.Length > MaxDetailsLength ? details[..MaxDetailsLength] + "…" : details;
    }

    private static Run? ReadRunFile()
    {
        try
        {
            return File.Exists(RunFile) ? JsonSerializer.Deserialize<Run>(File.ReadAllText(RunFile)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static void DeleteRunFile()
    {
        if (!_ownsRunFile)
        {
            return;
        }
        try
        {
            File.Delete(RunFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [DllImport("kernel32.dll")]
    private static extern void RaiseFailFastException(IntPtr exceptionRecord, IntPtr contextRecord, uint flags);
}
