using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;

namespace DeskHub.Services;

internal sealed record UpdateRelease(
    Version Version,
    string TagName,
    string ReleaseUrl,
    string? AssetUrl,
    string? AssetName);

/// <summary>
/// Lightweight GitHub Releases update checker and self-updater for chaika1h/deskhub.
/// Uses built-in HttpClient with zero third-party packages and picks the matching
/// framework-dependent or standalone DeskHub executable automatically.
/// </summary>
internal static class UpdateService
{
    public const string RepoOwner = "chaika1h";
    public const string RepoName = "deskhub";
    private const string LatestReleaseApi = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    private const string SmallAssetName = "DeskHub-win-x64.exe";
    private const string StandaloneAssetName = "DeskHub-standalone-win-x64.exe";

    private static readonly HttpClient Http = CreateClient();

    public static Version CurrentVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v is null ? new Version(0, 1, 0) : new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    public static string CurrentVersionString => $"{CurrentVersion.Major}.{CurrentVersion.Minor}.{CurrentVersion.Build}";

    /// <summary>Heuristic: standalone single-file exe is ~60+ MB; framework-dependent exe is under 2 MB.</summary>
    public static bool IsStandaloneBuild
    {
        get
        {
            try
            {
                var path = Environment.ProcessPath;
                return !string.IsNullOrEmpty(path) && new FileInfo(path).Length > 15 * 1024 * 1024;
            }
            catch (IOException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Queries GitHub Releases for a newer version than <see cref="CurrentVersion"/>.
    /// Returns null if already up to date; throws on network/API errors when called interactively.
    /// </summary>
    public static async Task<UpdateRelease?> CheckForUpdateAsync(CancellationToken ct = default)
    {
        using var response = await Http.GetAsync(LatestReleaseApi, ct);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        var root = doc.RootElement;

        if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean())
        {
            return null;
        }

        var tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? "" : "";
        var parsed = ParseVersion(tag);
        if (parsed is null || parsed <= CurrentVersion)
        {
            return null;
        }

        var releaseUrl = root.TryGetProperty("html_url", out var urlEl)
            ? urlEl.GetString() ?? $"https://github.com/{RepoOwner}/{RepoName}/releases/latest"
            : $"https://github.com/{RepoOwner}/{RepoName}/releases/latest";

        var preferredAsset = IsStandaloneBuild ? StandaloneAssetName : SmallAssetName;
        string? assetUrl = null;
        string? assetName = null;

        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
                var dl = asset.TryGetProperty("browser_download_url", out var dEl) ? dEl.GetString() : null;
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(dl))
                {
                    continue;
                }
                if (string.Equals(name, preferredAsset, StringComparison.OrdinalIgnoreCase))
                {
                    assetName = name;
                    assetUrl = dl;
                    break;
                }
                if (assetUrl is null && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    assetName = name;
                    assetUrl = dl;
                }
            }
        }

        return new UpdateRelease(parsed, tag, releaseUrl, assetUrl, assetName);
    }

    /// <summary>Downloads the release executable to a temporary file and verifies its PE header.</summary>
    public static async Task<string> DownloadAssetAsync(
        UpdateRelease release,
        IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(release.AssetUrl))
        {
            throw new InvalidOperationException("No downloadable Windows executable found in this release.");
        }

        var tempDir = Path.Combine(Path.GetTempPath(), "DeskHub-Update");
        Directory.CreateDirectory(tempDir);
        var target = Path.Combine(tempDir, $"DeskHub-{release.Version}.exe");
        var partial = target + ".part";

        using var response = await Http.GetAsync(release.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength ?? -1L;
        await using (var remote = await response.Content.ReadAsStreamAsync(ct))
        await using (var local = File.Create(partial))
        {
            var buffer = new byte[81920];
            long received = 0;
            int read;
            while ((read = await remote.ReadAsync(buffer, ct)) > 0)
            {
                await local.WriteAsync(buffer.AsMemory(0, read), ct);
                received += read;
                if (totalBytes > 0)
                {
                    progress?.Report((int)Math.Clamp(received * 100 / totalBytes, 0, 100));
                }
            }
        }

        // Verify valid Windows PE header ('MZ').
        var header = new byte[2];
        await using (var check = File.OpenRead(partial))
        {
            if (await check.ReadAsync(header, ct) < 2 || header[0] != (byte)'M' || header[1] != (byte)'Z')
            {
                File.Delete(partial);
                throw new InvalidDataException("Downloaded file is not a valid Windows executable.");
            }
        }

        File.Move(partial, target, overwrite: true);
        progress?.Report(100);
        return target;
    }

    /// <summary>Launches the downloaded updater exe with --apply-update so it replaces this copy cleanly.</summary>
    public static void LaunchDownloadedUpdate(string downloadedExePath)
    {
        Process.Start(new ProcessStartInfo(downloadedExePath, "--apply-update")
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(downloadedExePath) ?? Path.GetTempPath(),
        });
    }

    /// <summary>Parses tags like "v0.2.0", "0.2.0", or "v1.2.3-beta.1" into a 3-part Version.</summary>
    public static Version? ParseVersion(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return null;
        }
        var clean = tag.Trim().TrimStart('v', 'V');
        var dash = clean.IndexOf('-');
        if (dash >= 0)
        {
            clean = clean[..dash];
        }
        if (!Version.TryParse(clean, out var v))
        {
            return null;
        }
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("DeskHub", CurrentVersionString));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }
}
