using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using DeskHub.Core.Updates;

namespace DeskHub.Services;

internal sealed record UpdateRelease(
    Version Version,
    string TagName,
    string ReleaseUrl,
    string? AssetUrl,
    string? AssetName,
    string? ChecksumUrl);

/// <summary>Thrown when a release lacks SHA256SUMS.txt or the downloaded binary fails SHA-256 verification.</summary>
internal sealed class UpdateIntegrityException : Exception
{
    public UpdateIntegrityException(string message) : base(message) { }
}

/// <summary>
/// Lightweight GitHub Releases update checker and self-updater for chaika1h/deskhub.
/// Uses built-in HttpClient with zero third-party packages, requires the exact
/// <c>DeskHub-win-x64.exe</c> asset name, and verifies its SHA-256 digest against <c>SHA256SUMS.txt</c>.
/// </summary>
internal static class UpdateService
{
    public const string RepoOwner = "chaika1h";
    public const string RepoName = "deskhub";
    private const string LatestReleaseApi = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";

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

        string? assetUrl = null;
        string? assetName = null;
        string? checksumUrl = null;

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
                if (string.Equals(name, UpdateIntegrity.ExpectedExeAssetName, StringComparison.OrdinalIgnoreCase))
                {
                    assetName = name;
                    assetUrl = dl;
                }
                else if (string.Equals(name, UpdateIntegrity.ChecksumManifestName, StringComparison.OrdinalIgnoreCase))
                {
                    checksumUrl = dl;
                }
            }
        }

        return new UpdateRelease(parsed, tag, releaseUrl, assetUrl, assetName, checksumUrl);
    }

    /// <summary>
    /// Downloads <c>SHA256SUMS.txt</c> and <c>DeskHub-win-x64.exe</c>, verifies both the PE header
    /// and the exact SHA-256 digest before staging the downloaded file.
    /// </summary>
    public static async Task<string> DownloadAssetAsync(
        UpdateRelease release,
        IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(release.AssetUrl) || string.IsNullOrEmpty(release.AssetName))
        {
            throw new UpdateIntegrityException("Release does not contain the expected DeskHub-win-x64.exe binary.");
        }
        if (string.IsNullOrEmpty(release.ChecksumUrl))
        {
            throw new UpdateIntegrityException("Release is missing SHA256SUMS.txt; refusing unverified automatic install.");
        }

        // 1. Fetch and parse SHA256SUMS.txt first.
        using var sumResponse = await Http.GetAsync(release.ChecksumUrl, ct);
        sumResponse.EnsureSuccessStatusCode();
        var manifest = await sumResponse.Content.ReadAsStringAsync(ct);
        if (!UpdateIntegrity.TryParseExpectedSha256(manifest, release.AssetName, out var expectedSha256))
        {
            throw new UpdateIntegrityException($"SHA256SUMS.txt does not contain a valid checksum for {release.AssetName}.");
        }

        var tempDir = Path.Combine(Path.GetTempPath(), "DeskHub-Update");
        Directory.CreateDirectory(tempDir);
        var target = Path.Combine(tempDir, $"DeskHub-{release.Version}.exe");
        var partial = target + ".part";

        try
        {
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

            // 2. Verify valid Windows PE header ('MZ') and exact SHA-256 digest.
            await using (var check = File.OpenRead(partial))
            {
                var header = new byte[2];
                if (await check.ReadAsync(header, ct) < 2 || header[0] != (byte)'M' || header[1] != (byte)'Z')
                {
                    throw new UpdateIntegrityException("Downloaded file is not a valid Windows executable.");
                }
                check.Position = 0;
                var actualHash = await SHA256.HashDataAsync(check, ct);
                if (!UpdateIntegrity.VerifySha256(actualHash, expectedSha256))
                {
                    throw new UpdateIntegrityException("SHA-256 checksum mismatch for downloaded update.");
                }
            }

            File.Move(partial, target, overwrite: true);
            progress?.Report(100);
            return target;
        }
        catch
        {
            try { if (File.Exists(partial)) File.Delete(partial); } catch { }
            throw;
        }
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
