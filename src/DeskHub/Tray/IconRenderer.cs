using System.Globalization;
using System.Runtime.InteropServices;
using DeskHub.Core.Drawing;
using DeskHub.Native;
using Microsoft.Win32;

namespace DeskHub.Tray;

/// <summary>
/// Draws the tray icon: either the DeskHub hub emblem (with an optional red low-battery dot)
/// or a pinned device's live battery percentage as large as it fits.
/// </summary>
internal static class IconRenderer
{
    private const int TextScale = 8;
    private const int SemiBold = 600;
    private static readonly string[] Fonts = ["Segoe UI Variable Display", "Segoe UI"];

    /// <summary>Renders the static DeskHub hub emblem, with a red alert dot when any device is low.</summary>
    public static IntPtr RenderHub(bool anyLowBattery, bool lightTaskbar) =>
        ToIcon(TrayEmblem.Draw(IconSize(), lightTaskbar, anyLowBattery));

    /// <summary>Renders a pinned device's live battery percentage + bottom level bar.</summary>
    public static IntPtr RenderPercent(int percent, bool low, bool stale, bool lightTaskbar) =>
        ToIcon(DrawPercent(IconSize(), percent, low, stale, lightTaskbar));

    internal static PixelCanvas DrawPercent(int size, int percent, bool low, bool stale, bool lightTaskbar)
    {
        var foreground = (stale, low, lightTaskbar) switch
        {
            (true, _, true) => new Rgba(0x70, 0x70, 0x70),
            (true, _, false) => new Rgba(0xA0, 0xA0, 0xA0),
            (_, true, true) => new Rgba(0xC4, 0x2B, 0x1C),
            (_, true, false) => new Rgba(0xFF, 0x63, 0x63),
            (_, _, true) => new Rgba(0x1A, 0x1A, 0x1A),
            _ => new Rgba(0xFF, 0xFF, 0xFF),
        };

        var canvas = new PixelCanvas(size, size);
        DrawFittedText(canvas, percent.ToString(CultureInfo.InvariantCulture), foreground);

        var barHeight = Math.Max(1, size / 12.0);
        canvas.FillRect(1, size - barHeight, size - 2, barHeight, foreground.WithAlpha(0x50));
        canvas.FillRect(1, size - barHeight, (size - 2) * Math.Clamp(percent, 0, 100) / 100.0, barHeight, foreground);
        return canvas;
    }

    private static void DrawFittedText(PixelCanvas canvas, string text, Rgba color)
    {
        var size = canvas.Width;
        var emSize = size * (text.Length >= 3 ? 0.62 : 0.86);
        var mask = Gdi.RenderText(text, Fonts, emSize, SemiBold, TextScale);
        while (mask.TextWidth > size + 1 && emSize >= 6)
        {
            emSize -= 0.5;
            mask = Gdi.RenderText(text, Fonts, emSize, SemiBold, TextScale);
        }

        if (mask.InkBounds() is not { } ink)
        {
            return;
        }
        var textAreaHeight = size - Math.Max(2, size / 8.0);
        canvas.DrawMask(mask, ((size - ink.Width) / 2) - ink.Left, ((textAreaHeight - ink.Height) / 2) - ink.Top, color);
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

    private static int IconSize() => Math.Max(16, NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSMICON));

    private static IntPtr ToIcon(PixelCanvas canvas)
    {
        var color = Gdi.CreateBitmap(canvas.Width, canvas.Height, out var bits);
        var mask = NativeMethods.CreateBitmap(canvas.Width, canvas.Height, 1, 1, null);
        try
        {
            if (color == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }
            Marshal.Copy(canvas.Pixels, 0, bits, canvas.Pixels.Length);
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
