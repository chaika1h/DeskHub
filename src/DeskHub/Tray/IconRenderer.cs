using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using DeskHub.Native;

namespace DeskHub.Tray;

/// <summary>
/// Draws the tray icon: either the DeskHub hub emblem (with an optional red low-battery dot)
/// or a pinned device's live battery percentage as large as it fits.
/// </summary>
internal static class IconRenderer
{
    /// <summary>Renders the static DeskHub hub emblem, with a red alert dot when any device is low.</summary>
    public static IntPtr RenderHub(bool anyLowBattery, bool? lightTaskbarOverride = null)
    {
        var size = Math.Max(16, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSMICON));
        var lightTaskbar = lightTaskbarOverride ?? IsTaskbarLight();
        var fg = lightTaskbar ? Color.FromRgb(0x1A, 0x1A, 0x1A) : Colors.White;
        var strokeColor = lightTaskbar ? Color.FromArgb(0xCC, 0x1A, 0x1A, 0x1A) : Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF);
        var alertColor = lightTaskbar ? Color.FromRgb(0xC4, 0x2B, 0x1C) : Color.FromRgb(0xFF, 0x5A, 0x5A);

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var fill = new SolidColorBrush(fg);
            fill.Freeze();
            var spokePen = new Pen(new SolidColorBrush(strokeColor), Math.Max(1.2, size * 0.085))
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
            };
            spokePen.Freeze();

            var cx = size * 0.5;
            var cy = size * 0.52;
            var orbit = size * 0.34;
            var satR = size * 0.125;
            var hubR = size * 0.165;

            var angles = new[] { -90.0, 150.0, 30.0 };
            foreach (var deg in angles)
            {
                var rad = deg * Math.PI / 180.0;
                var nx = cx + (orbit * Math.Cos(rad));
                var ny = cy + (orbit * Math.Sin(rad));
                dc.DrawLine(spokePen, new Point(cx, cy), new Point(nx, ny));
                dc.DrawEllipse(fill, null, new Point(nx, ny), satR, satR);
            }

            dc.DrawEllipse(fill, null, new Point(cx, cy), hubR, hubR);

            if (anyLowBattery)
            {
                var alertBrush = new SolidColorBrush(alertColor);
                alertBrush.Freeze();
                var dotR = Math.Max(2.5, size * 0.19);
                dc.DrawEllipse(alertBrush, null, new Point(size - dotR - 0.5, dotR + 0.5), dotR, dotR);
            }
        }

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return ToIcon(bitmap, size);
    }

    /// <summary>Renders a pinned device's live battery percentage + bottom level bar.</summary>
    public static IntPtr RenderPercent(int? percent, bool low, bool stale = false, bool? lightTaskbarOverride = null)
    {
        if (percent is null)
        {
            return RenderHub(anyLowBattery: low, lightTaskbarOverride);
        }

        var size = Math.Max(16, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSMICON));
        var lightTaskbar = lightTaskbarOverride ?? IsTaskbarLight();

        var foreground = low
            ? (lightTaskbar ? Color.FromRgb(0xC4, 0x2B, 0x1C) : Color.FromRgb(0xFF, 0x63, 0x63))
            : (lightTaskbar ? Color.FromRgb(0x1A, 0x1A, 0x1A) : Colors.White);
        if (stale)
        {
            foreground = lightTaskbar ? Color.FromRgb(0x70, 0x70, 0x70) : Color.FromRgb(0xA0, 0xA0, 0xA0);
        }

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var brush = new SolidColorBrush(foreground);
            brush.Freeze();

            DrawFittedText(dc, percent.Value.ToString(CultureInfo.InvariantCulture), brush, size);
            var barHeight = Math.Max(1, size / 12.0);
            var track = new SolidColorBrush(Color.FromArgb(0x50, foreground.R, foreground.G, foreground.B));
            track.Freeze();
            dc.DrawRectangle(track, null, new Rect(1, size - barHeight, size - 2, barHeight));
            dc.DrawRectangle(brush, null, new Rect(1, size - barHeight, (size - 2) * Math.Clamp(percent.Value, 0, 100) / 100.0, barHeight));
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

        var ink = formatted.BuildGeometry(new Point(0, 0)).Bounds;
        var textAreaHeight = size - Math.Max(2, size / 8.0);
        var x = ((size - ink.Width) / 2.0) - ink.Left;
        var y = ((textAreaHeight - ink.Height) / 2.0) - ink.Top;
        dc.DrawText(formatted, new Point(x, y));
    }

    internal static bool IsTaskbarLight()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is int value && value != 0;
        }
        catch (System.Security.SecurityException)
        {
            return false;
        }
    }

    private static IntPtr ToIcon(BitmapSource source, int size)
    {
        var stride = size * 4;
        var pixels = new byte[stride * size];
        source.CopyPixels(pixels, stride, 0);

        var header = new NativeMethods.BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
            biWidth = size,
            biHeight = -size,
            biPlanes = 1,
            biBitCount = 32,
        };

        var color = NativeMethods.CreateDIBSection(IntPtr.Zero, ref header, 0, out var bits, IntPtr.Zero, 0);
        var mask = NativeMethods.CreateBitmap(size, size, 1, 1, null);
        try
        {
            Marshal.Copy(pixels, 0, bits, pixels.Length);
            var info = new NativeMethods.ICONINFO { fIcon = true, hbmColor = color, hbmMask = mask };
            return NativeMethods.CreateIconIndirect(ref info);
        }
        finally
        {
            if (color != IntPtr.Zero) NativeMethods.DeleteObject(color);
            if (mask != IntPtr.Zero) NativeMethods.DeleteObject(mask);
        }
    }
}
