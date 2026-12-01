using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DeskHub.Services;

/// <summary>
/// Loads embedded high-res transparent device renders and caches alpha-preserving
/// desaturated variants for disconnected / offline visual states.
/// </summary>
internal static class DeviceArt
{
    private static readonly Dictionary<string, BitmapSource> ColorCache = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, BitmapSource> MutedCache = new(StringComparer.Ordinal);

    public static BitmapSource Get(string key, bool active) => active ? Color(key) : Muted(key);

    public static BitmapSource Color(string key)
    {
        if (ColorCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.UriSource = new Uri($"pack://application:,,,/Assets/Devices/{key}.png", UriKind.Absolute);
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.EndInit();
        bmp.Freeze();

        ColorCache[key] = bmp;
        return bmp;
    }

    public static BitmapSource Muted(string key)
    {
        if (MutedCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var src = Color(key);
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

        MutedCache[key] = muted;
        return muted;
    }
}
