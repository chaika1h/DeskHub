using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using DeskHub.Services;

namespace DeskHub;

/// <summary>A place in the main window.</summary>
internal enum HubPage
{
    Home,
    Device,
    AddDevice,
    Settings,
}

/// <summary>DeskHub's command line.</summary>
internal sealed record LaunchOptions(
    bool Tray, bool Replace, bool Handoff, bool SmokeTest, bool Uninstall, bool Quiet, bool ApplyUpdate,
    HubPage Page, string? DeviceId)
{
    private const string PagePrefix = "--page=";
    private const string DevicePrefix = "--device=";

    public bool IsBackground => Tray && !SmokeTest && !Uninstall && !ApplyUpdate;

    public static LaunchOptions Parse(IReadOnlyCollection<string> args)
    {
        bool Has(string name) => args.Contains(name, StringComparer.OrdinalIgnoreCase);
        string? Value(string prefix) =>
            args.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))?[prefix.Length..];

        return new LaunchOptions(
            Tray: Has("--tray"),
            Replace: Has("--replace"),
            Handoff: Has("--handoff"),
            SmokeTest: Has("--smoke-test"),
            Uninstall: Has("--uninstall"),
            Quiet: Has("--quiet"),
            ApplyUpdate: Has("--apply-update"),
            Page: Enum.TryParse<HubPage>(Value(PagePrefix), ignoreCase: true, out var page) ? page : HubPage.Home,
            DeviceId: Value(DevicePrefix));
    }

    /// <summary>Starts the windowed process, which waits for this one to exit before taking over.</summary>
    public static bool StartWindowed(HubPage page, string? deviceId)
    {
        List<string> args = ["--replace", "--handoff", PagePrefix + page];
        if (!string.IsNullOrEmpty(deviceId))
        {
            args.Add(DevicePrefix + deviceId);
        }
        return Start(args);
    }

    /// <summary>Starts the tray process, which waits for this one to exit before taking over.</summary>
    public static bool StartBackground() => Start(["--tray", "--replace", "--handoff"]);

    private static bool Start(IEnumerable<string> args)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, args) { UseShellExecute = false });
            if (process is not null)
            {
                AllowSetForegroundWindow(process.Id);
            }
            return process is not null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            DeviceLog.Write($"Couldn't start the other DeskHub process: {ex.Message}");
            return false;
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);
}
