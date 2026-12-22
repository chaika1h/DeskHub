using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DeskHub.Core.Devices;

namespace DeskHub.Services;

/// <summary>
/// Fetches official transparent Razer Synapse product renders on demand from Razer's public
/// CDN, trims transparent padding, and caches them locally in %LOCALAPPDATA%\DeskHub\art\.
/// </summary>
internal static class RazerArtService
{
    private const int MaxManifestBytes = 1024 * 1024;
    private const int MaxImageBytes = 4 * 1024 * 1024;
    private const int MaxOutputSize = 320;
    private const int MaxManifestCandidates = 4;

    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly ConcurrentDictionary<ushort, byte> Attempted = new();

    /// <summary>Fired on the UI dispatcher when an official Razer render finishes downloading &amp; caching.</summary>
    public static event Action<ushort>? ArtReady;

    public static string FileNameFor(ushort productId) =>
        $"razer_{RazerArtUrls.CanonicalPid(productId):X4}.png";

    /// <summary>
    /// Returns the cached filename (relative to <see cref="AppSettings.ArtFolder"/>) if already on disk, else null.
    /// </summary>
    public static string? GetCachedFileName(ushort productId)
    {
        if (productId == 0)
        {
            return null;
        }

        var fileName = FileNameFor(productId);
        var path = Path.Combine(AppSettings.ArtFolder, fileName);
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length > 0 ? fileName : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Ensures the official Razer render for <paramref name="productId"/> is cached on disk.
    /// Safe to fire-and-forget; never throws and only attempts each canonical PID once per session.
    /// Skipped in the tray process: trimming the image needs WPF, and nothing there shows it.
    /// </summary>
    public static async Task EnsureCachedAsync(ushort productId)
    {
        if (productId == 0 || BackgroundHost.IsRunning)
        {
            return;
        }

        var canonical = RazerArtUrls.CanonicalPid(productId);
        if (GetCachedFileName(canonical) is not null)
        {
            return;
        }

        if (!Attempted.TryAdd(canonical, 0))
        {
            return;
        }

        try
        {
            var pngBytes = await Task.Run(() => DownloadAndPrepareAsync(productId)).ConfigureAwait(false);
            if (pngBytes is null || pngBytes.Length == 0)
            {
                return;
            }

            Directory.CreateDirectory(AppSettings.ArtFolder);
            var fileName = FileNameFor(canonical);
            var destPath = Path.Combine(AppSettings.ArtFolder, fileName);
            var tmpPath = destPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(tmpPath, pngBytes).ConfigureAwait(false);
                File.Move(tmpPath, destPath, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            }

            DeviceLog.Write($"Cached official Razer art for PID 0x{canonical:X4} ({pngBytes.Length} bytes).");

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is not null)
            {
                _ = dispatcher.BeginInvoke(() =>
                {
                    DeviceArt.InvalidateFileCache(fileName);
                    ArtReady?.Invoke(canonical);
                });
            }
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"Razer art fetch skipped for PID 0x{canonical:X4}: {ex.Message}");
        }
    }

    private static async Task<byte[]?> DownloadAndPrepareAsync(ushort productId)
    {
        // 1. Prefer high-res 3x top-down product render from Synapse UI asset-manifest.json.
        var manifestUrl = RazerArtUrls.BuildManifestUrl(productId);
        if (manifestUrl is not null)
        {
            var manifestText = await TryDownloadTextAsync(manifestUrl, MaxManifestBytes).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(manifestText))
            {
                var candidates = RazerArtUrls.ParseManifestPrd3xUrls(manifestText, productId);
                byte[]? bestPng = null;
                var bestSat = double.MaxValue;
                var bestBright = double.MaxValue;

                foreach (var url in candidates.Take(MaxManifestCandidates))
                {
                    var raw = await TryDownloadBytesAsync(url, MaxImageBytes).ConfigureAwait(false);
                    if (raw is null)
                    {
                        continue;
                    }

                    if (!TryDecodeTrimAndScore(raw, out var trimmedPng, out var sat, out var bright))
                    {
                        continue;
                    }

                    // Prefer standard plain/matte colorway (fewest saturated pixels, then darkest).
                    if (bestPng is null ||
                        sat < bestSat - 0.005 ||
                        (Math.Abs(sat - bestSat) <= 0.005 && bright < bestBright))
                    {
                        bestPng = trimmedPng;
                        bestSat = sat;
                        bestBright = bright;
                    }
                }

                if (bestPng is not null)
                {
                    return bestPng;
                }
            }
        }

        // 2. Fallback to Synapse 4 dashboard1x.png (layout 0/1) and legacy cover.png.
        foreach (var url in RazerArtUrls.BuildFallbackImageUrls(productId))
        {
            var raw = await TryDownloadBytesAsync(url, MaxImageBytes).ConfigureAwait(false);
            if (raw is null)
            {
                continue;
            }

            if (TryDecodeTrimAndScore(raw, out var trimmedPng, out _, out _))
            {
                return trimmedPng;
            }
        }

        return null;
    }

    private static bool TryDecodeTrimAndScore(
        byte[] rawBytes,
        out byte[] pngBytes,
        out double saturatedRatio,
        out double meanBrightness)
    {
        pngBytes = [];
        saturatedRatio = 1.0;
        meanBrightness = 255.0;

        try
        {
            BitmapSource decoded;
            using (var ms = new MemoryStream(rawBytes, writable: false))
            {
                var decoder = BitmapDecoder.Create(
                    ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                if (decoder.Frames.Count == 0)
                {
                    return false;
                }
                decoded = decoder.Frames[0];
            }

            var bgra = decoded.Format == PixelFormats.Bgra32
                ? decoded
                : new FormatConvertedBitmap(decoded, PixelFormats.Bgra32, null, 0);

            var width = bgra.PixelWidth;
            var height = bgra.PixelHeight;
            if (width <= 0 || height <= 0)
            {
                return false;
            }

            var stride = width * 4;
            var pixels = new byte[height * stride];
            bgra.CopyPixels(pixels, stride, 0);

            // Find tight non-transparent bounds + compute colorway score simultaneously.
            var minX = width;
            var minY = height;
            var maxX = -1;
            var maxY = -1;
            long opaqueCount = 0;
            long saturatedCount = 0;
            long brightnessSum = 0;

            for (var y = 0; y < height; y++)
            {
                var row = y * stride;
                for (var x = 0; x < width; x++)
                {
                    var idx = row + x * 4;
                    var a = pixels[idx + 3];
                    if (a <= 8)
                    {
                        continue;
                    }

                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;

                    if (a >= 16)
                    {
                        var b = pixels[idx];
                        var g = pixels[idx + 1];
                        var r = pixels[idx + 2];
                        var cMax = Math.Max(r, Math.Max(g, b));
                        var cMin = Math.Min(r, Math.Min(g, b));
                        if (cMax - cMin > 60)
                        {
                            saturatedCount++;
                        }
                        brightnessSum += cMax;
                        opaqueCount++;
                    }
                }
            }

            if (maxX < minX || maxY < minY || opaqueCount == 0)
            {
                return false;
            }

            saturatedRatio = (double)saturatedCount / opaqueCount;
            meanBrightness = (double)brightnessSum / opaqueCount;

            // Keep a small transparent breathing margin around the trimmed product silhouette.
            var pad = Math.Max(2, Math.Max(maxX - minX + 1, maxY - minY + 1) / 30);
            var cropLeft = Math.Max(0, minX - pad);
            var cropTop = Math.Max(0, minY - pad);
            var cropRight = Math.Min(width - 1, maxX + pad);
            var cropBottom = Math.Min(height - 1, maxY + pad);
            var cropW = cropRight - cropLeft + 1;
            var cropH = cropBottom - cropTop + 1;

            BitmapSource result = (cropW < width || cropH < height)
                ? new CroppedBitmap(bgra, new Int32Rect(cropLeft, cropTop, cropW, cropH))
                : bgra;

            var maxDim = Math.Max(result.PixelWidth, result.PixelHeight);
            if (maxDim > MaxOutputSize)
            {
                var scale = (double)MaxOutputSize / maxDim;
                result = new TransformedBitmap(result, new ScaleTransform(scale, scale));
            }

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(result));
            using var output = new MemoryStream();
            encoder.Save(output);
            pngBytes = output.ToArray();
            return pngBytes.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<string?> TryDownloadTextAsync(string url, int maxBytes)
    {
        var bytes = await TryDownloadBytesAsync(url, maxBytes).ConfigureAwait(false);
        return bytes is null ? null : System.Text.Encoding.UTF8.GetString(bytes);
    }

    private static async Task<byte[]?> TryDownloadBytesAsync(string url, int maxBytes)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(7));
            using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            if (response.Content.Headers.ContentLength is { } len && len > maxBytes)
            {
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            using var ms = new MemoryStream();
            var buf = new byte[16384];
            int read;
            while ((read = await stream.ReadAsync(buf, cts.Token).ConfigureAwait(false)) > 0)
            {
                if (ms.Length + read > maxBytes)
                {
                    return null;
                }
                ms.Write(buf, 0, read);
            }

            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "DeskHub/0.4");
        return client;
    }
}
