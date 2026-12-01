using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DeskHub.Services;

/// <summary>
/// Loads embedded high-res transparent device renders as well as user-uploaded custom artwork
/// in %LOCALAPPDATA%\DeskHub\art\, caching alpha-preserving desaturated variants for offline states.
/// </summary>
internal static class DeviceArt
{
    private const int MaxCustomSize = 320;
    private static readonly Dictionary<string, BitmapSource> ColorCache = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, BitmapSource> MutedCache = new(StringComparer.Ordinal);

    public static BitmapSource Get(string key, bool active) => active ? Color(key) : Muted(key);

    /// <summary>
    /// Resolves custom user artwork first, then built-in embedded artwork, or null if neither exists.
    /// </summary>
    public static BitmapSource? TryGet(string? builtInKey, string? customArtFile, bool active)
    {
        if (!string.IsNullOrWhiteSpace(customArtFile))
        {
            var custom = TryLoadCustom(customArtFile, active);
            if (custom is not null)
            {
                return custom;
            }
        }

        if (!string.IsNullOrWhiteSpace(builtInKey))
        {
            try
            {
                return Get(builtInKey, active);
            }
            catch
            {
                return null;
            }
        }

        return null;
    }

    public static BitmapSource Color(string key)
    {
        var cacheKey = "res:" + key;
        if (ColorCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.UriSource = new Uri($"pack://application:,,,/DeskHub;component/Assets/Devices/{key}.png", UriKind.Absolute);
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.EndInit();
        bmp.Freeze();

        ColorCache[cacheKey] = bmp;
        return bmp;
    }

    public static BitmapSource Muted(string key)
    {
        var cacheKey = "res:" + key;
        if (MutedCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        var muted = CreateDesaturated(Color(key));
        MutedCache[cacheKey] = muted;
        return muted;
    }

    /// <summary>
    /// Imports a user-selected image (PNG/JPG/BMP/WebP), scales it to fit 320x320 preserving
    /// aspect ratio and alpha transparency, and saves it into %LOCALAPPDATA%\DeskHub\art\.
    /// </summary>
    public static string ImportCustomArt(string deviceId, string sourceFilePath, string? previousCustomFile)
    {
        Directory.CreateDirectory(AppSettings.ArtFolder);

        BitmapSource loaded;
        using (var stream = File.OpenRead(sourceFilePath))
        {
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            loaded = decoder.Frames[0];
        }

        BitmapSource finalBitmap = loaded;
        var maxDim = Math.Max(loaded.PixelWidth, loaded.PixelHeight);
        if (maxDim > MaxCustomSize)
        {
            var scale = (double)MaxCustomSize / maxDim;
            finalBitmap = new TransformedBitmap(loaded, new ScaleTransform(scale, scale));
        }

        var safeId = new string(deviceId.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
        var fileName = $"{safeId}_{DateTime.UtcNow.Ticks}.png";
        var destPath = Path.Combine(AppSettings.ArtFolder, fileName);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(finalBitmap));
        using (var output = File.Create(destPath))
        {
            encoder.Save(output);
        }

        DeleteCustomArt(previousCustomFile);
        return fileName;
    }

    public static void DeleteCustomArt(string? customArtFile)
    {
        if (string.IsNullOrWhiteSpace(customArtFile))
        {
            return;
        }

        var cacheKey = "file:" + customArtFile;
        ColorCache.Remove(cacheKey);
        MutedCache.Remove(cacheKey);

        try
        {
            var path = Path.Combine(AppSettings.ArtFolder, customArtFile);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public static void InvalidateFileCache(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return;
        }
        var cacheKey = "file:" + fileName;
        ColorCache.Remove(cacheKey);
        MutedCache.Remove(cacheKey);
    }

    private static BitmapSource? TryLoadCustom(string fileName, bool active)
    {
        var cacheKey = "file:" + fileName;
        if (!active && MutedCache.TryGetValue(cacheKey, out var cachedMuted))
        {
            return cachedMuted;
        }
        if (ColorCache.TryGetValue(cacheKey, out var cachedColor))
        {
            if (active)
            {
                return cachedColor;
            }
            var m = CreateDesaturated(cachedColor);
            MutedCache[cacheKey] = m;
            return m;
        }

        var path = Path.Combine(AppSettings.ArtFolder, fileName);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();

            ColorCache[cacheKey] = bmp;
            if (active)
            {
                return bmp;
            }
            var muted = CreateDesaturated(bmp);
            MutedCache[cacheKey] = muted;
            return muted;
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource CreateDesaturated(BitmapSource src)
    {
        var bgra = src.Format == PixelFormats.Bgra32
            ? src
            : new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);

        var width = bgra.PixelWidth;
        var height = bgra.PixelHeight;
        var stride = width * 4;
        var pixels = new byte[height * stride];
        bgra.CopyPixels(pixels, stride, 0);

        // Desaturate to 88% luminance while preserving exact 8-bit alpha.
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var a = pixels[i + 3];
            if (a == 0)
            {
                continue;
            }
            var b = pixels[i];
            var g = pixels[i + 1];
            var r = pixels[i + 2];
            var luma = (int)(0.299 * r + 0.587 * g + 0.114 * b);
            pixels[i] = (byte)((luma * 88 + b * 12) / 100);
            pixels[i + 1] = (byte)((luma * 88 + g * 12) / 100);
            pixels[i + 2] = (byte)((luma * 88 + r * 12) / 100);
        }

        var muted = BitmapSource.Create(width, height, bgra.DpiX, bgra.DpiY, PixelFormats.Bgra32, null, pixels, stride);
        muted.Freeze();
        return muted;
    }
}
