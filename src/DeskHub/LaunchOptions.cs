using System.Diagnostics;

namespace DeskHub;

/// <summary>DeskHub's command line.</summary>
/// <param name="WindowPipe">
/// Set when this is the window process: the pipe on which the tray process that started it is waiting.
/// </param>
/// <param name="CrashTest">Makes the tray process crash, to check that it gets recorded. See <see cref="Services.CrashLog.Crash"/>.</param>
internal sealed record LaunchOptions(
    bool Tray, bool Replace, bool SmokeTest, bool Uninstall, bool Quiet, bool ApplyUpdate, string? WindowPipe,
    string? CrashTest)
{
    private const string WindowPrefix = "--window=";
    private const string CrashTestPrefix = "--crash-test=";

    public static LaunchOptions Parse(IReadOnlyCollection<string> args)
    {
        bool Has(string name) => args.Contains(name, StringComparer.OrdinalIgnoreCase);
        string? Value(string prefix) =>
            args.FirstOrDefault(a => a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))?[prefix.Length..];
        return new LaunchOptions(
            Tray: Has("--tray"),
            Replace: Has("--replace"),
            SmokeTest: Has("--smoke-test"),
            Uninstall: Has("--uninstall"),
            Quiet: Has("--quiet"),
            ApplyUpdate: Has("--apply-update"),
            WindowPipe: Value(WindowPrefix),
            CrashTest: Value(CrashTestPrefix));
    }

    public static Process StartWindowProcess(string pipe, bool smokeTest)
    {
        List<string> args = [WindowPrefix + pipe];
        if (smokeTest)
        {
            args.Add("--smoke-test");
        }
        return Process.Start(new ProcessStartInfo(Environment.ProcessPath!, args) { UseShellExecute = false })!;
    }
}
