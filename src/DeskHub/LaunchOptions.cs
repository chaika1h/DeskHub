using System.Diagnostics;

namespace DeskHub;

/// <summary>DeskHub's command line.</summary>
/// <param name="WindowPipe">
/// Set when this is the window process: the pipe on which the tray process that started it is waiting.
/// </param>
internal sealed record LaunchOptions(
    bool Tray, bool Replace, bool SmokeTest, bool Uninstall, bool Quiet, bool ApplyUpdate, string? WindowPipe)
{
    private const string WindowPrefix = "--window=";

    public static LaunchOptions Parse(IReadOnlyCollection<string> args)
    {
        bool Has(string name) => args.Contains(name, StringComparer.OrdinalIgnoreCase);
        return new LaunchOptions(
            Tray: Has("--tray"),
            Replace: Has("--replace"),
            SmokeTest: Has("--smoke-test"),
            Uninstall: Has("--uninstall"),
            Quiet: Has("--quiet"),
            ApplyUpdate: Has("--apply-update"),
            WindowPipe: args.FirstOrDefault(a => a.StartsWith(WindowPrefix, StringComparison.OrdinalIgnoreCase))?[WindowPrefix.Length..]);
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
