using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using ViperControl.Native;

namespace ViperControl.Tray;

/// <summary>Draws the tray icon: the battery percentage as large as it fits.</summary>
internal static class IconRenderer
{
    /// <param name="stale">Dim the number: it's the last reading while the mouse is asleep.</param>
    public static IntPtr Render(int? percent, bool low, bool stale = false)
    {
        var size = Math.Max(16, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSMICON));
        var lightTaskbar = IsTaskbarLight();

        var foreground = low
            ? (lightTaskbar ? Color.FromRgb(0xC4, 0x2B, 0x1C) : Color.FromRgb(0xFF, 0x63, 0x63))
            : (lightTaskbar ? Color.FromRgb(0x1A, 0x1A, 0x1A) : Colors.White);
        if (percent is null || stale)
        {
            foreground = lightTaskbar ? Color.FromRgb(0x70, 0x70, 0x70) : Color.FromRgb(0xA0, 0xA0, 0xA0);
        }

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var brush = new SolidColorBrush(foreground);
            brush.Freeze();

            if (percent is { } value)
            {
                DrawFittedText(dc, value.ToString(CultureInfo.InvariantCulture), brush, size);
                // A thin level bar along the bottom edge.
                var barHeight = Math.Max(1, size / 12.0);
                var track = new SolidColorBrush(Color.FromArgb(0x50, foreground.R, foreground.G, foreground.B));
                track.Freeze();
                dc.DrawRectangle(track, null, new Rect(1, size - barHeight, size - 2, barHeight));
                dc.DrawRectangle(brush, null, new Rect(1, size - barHeight, (size - 2) * Math.Clamp(value, 0, 100) / 100.0, barHeight));
            }
            else
            {
                // Unknown: an outlined mouse shape.
                var pen = new Pen(brush, Math.Max(1, size / 14.0));
                pen.Freeze();
                var w = size * 0.5;
                var h = size * 0.8;
                var rect = new Rect((size - w) / 2, (size - h) / 2, w, h);
                dc.DrawRoundedRectangle(null, pen, rect, w / 2, w / 2);
                dc.DrawLine(pen, new Point(size / 2.0, rect.Top + h * 0.12), new Point(size / 2.0, rect.Top + h * 0.38));
            }
        }

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return ToIcon(bitmap, size);
    }

    private static void DrawFittedText(DrawingContext dc, string text, Brush brush, int size)
    {
        var typeface = new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI"),
            FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var emSize = size * (text.Length >= 3 ? 0.62 : 0.86);
        FormattedText formatted;
        while (true)
        {
            formatted = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                typeface, emSize, brush, 1.0);
            if (formatted.WidthIncludingTrailingWhitespace <= size + 1 || emSize < 6)
            {
                break;
            }
            emSize -= 0.5;
        }

        // Centre on the glyphs' ink, not the line box, and leave room for the bar.
        var ink = formatted.BuildGeometry(new Point(0, 0)).Bounds;
        var available = size - Math.Max(2, size / 8.0);
        var x = ((size - ink.Width) / 2) - ink.X;
        var y = ((available - ink.Height) / 2) - ink.Y;
        dc.DrawText(formatted, new Point(Math.Round(x), Math.Round(y)));
    }

    private static IntPtr ToIcon(BitmapSource bitmap, int size)
    {
        var stride = size * 4;
        var pixels = new byte[stride * size];
        bitmap.CopyPixels(pixels, stride, 0);

        // RenderTargetBitmap is premultiplied; icon colour bitmaps use straight alpha.
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var a = pixels[i + 3];
            if (a is not 0 and not 255)
            {
                pixels[i] = (byte)Math.Min(255, pixels[i] * 255 / a);
                pixels[i + 1] = (byte)Math.Min(255, pixels[i + 1] * 255 / a);
                pixels[i + 2] = (byte)Math.Min(255, pixels[i + 2] * 255 / a);
            }
        }

        var header = new NativeMethods.BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
            biWidth = size,
            biHeight = -size, // top-down
            biPlanes = 1,
            biBitCount = 32,
        };
        var color = NativeMethods.CreateDIBSection(IntPtr.Zero, ref header, 0, out var bits, IntPtr.Zero, 0);
        Marshal.Copy(pixels, 0, bits, pixels.Length);

        var maskStride = ((size + 15) / 16) * 2;
        var mask = NativeMethods.CreateBitmap(size, size, 1, 1, new byte[maskStride * size]);

        var info = new NativeMethods.ICONINFO { fIcon = true, hbmColor = color, hbmMask = mask };
        var icon = NativeMethods.CreateIconIndirect(ref info);
        NativeMethods.DeleteObject(color);
        NativeMethods.DeleteObject(mask);
        return icon;
    }

    private static bool IsTaskbarLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is int value && value == 1;
        }
        catch (System.Security.SecurityException)
        {
            return false;
        }
    }
}
