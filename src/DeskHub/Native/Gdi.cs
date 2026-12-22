using System.Runtime.InteropServices;
using DeskHub.Core.Drawing;

namespace DeskHub.Native;

/// <summary>GDI helpers for drawing without WPF: text coverage, pixel blitting and screen metrics.</summary>
internal static class Gdi
{
    private const int TRANSPARENT = 1;
    private const uint ANTIALIASED_QUALITY = 4;
    private const uint DEFAULT_CHARSET = 1;
    private const int SRCCOPY = 0x00CC0020;
    private const uint MONITOR_DEFAULTTOPRIMARY = 1;

    /// <summary>Renders text as smooth coverage, using the first of <paramref name="fonts"/> that is installed.</summary>
    /// <param name="emSize">Font size in final pixels; may be fractional.</param>
    /// <param name="scale">How many times larger the text is drawn before being averaged down.</param>
    public static CoverageMask RenderText(string text, ReadOnlySpan<string> fonts, double emSize, int weight, int scale)
    {
        var dc = CreateCompatibleDC(IntPtr.Zero);
        var font = IntPtr.Zero;
        var bitmap = IntPtr.Zero;
        IntPtr oldFont = IntPtr.Zero, oldBitmap = IntPtr.Zero;
        try
        {
            foreach (var name in fonts)
            {
                var candidate = CreateFont(-(int)Math.Round(emSize * scale), 0, 0, 0, weight, 0, 0, 0,
                    DEFAULT_CHARSET, 0, 0, ANTIALIASED_QUALITY, 0, name);
                var previous = SelectObject(dc, candidate);
                if (font == IntPtr.Zero)
                {
                    oldFont = previous;
                }
                else
                {
                    NativeMethods.DeleteObject(font);
                }
                font = candidate;

                // GDI silently substitutes a missing font, so ask which one was really selected.
                var face = new char[64];
                var length = GetTextFace(dc, face.Length, face);
                if (length > 0 && string.Equals(new string(face, 0, length).TrimEnd('\0'), name, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
            }

            GetTextExtentPoint32(dc, text, text.Length, out var extent);
            var pad = scale * 2;
            var width = Math.Max(1, extent.cx) + (pad * 2);
            var height = Math.Max(1, extent.cy);
            bitmap = CreateBitmap(width, height, out var bits);
            if (bitmap == IntPtr.Zero)
            {
                return new CoverageMask(new byte[1], 1, 1, scale, 0, extent.cx);
            }
            oldBitmap = SelectObject(dc, bitmap);
            SetBkMode(dc, TRANSPARENT);
            SetTextColor(dc, 0x00FFFFFF);
            TextOut(dc, pad, 0, text, text.Length);
            GdiFlush();

            var pixels = new byte[width * height * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            var coverage = new byte[width * height];
            for (var i = 0; i < coverage.Length; i++)
            {
                coverage[i] = pixels[(i * 4) + 1];
            }
            return new CoverageMask(coverage, width, height, scale, pad, extent.cx);
        }
        finally
        {
            if (oldBitmap != IntPtr.Zero) SelectObject(dc, oldBitmap);
            if (oldFont != IntPtr.Zero) SelectObject(dc, oldFont);
            if (bitmap != IntPtr.Zero) NativeMethods.DeleteObject(bitmap);
            if (font != IntPtr.Zero) NativeMethods.DeleteObject(font);
            DeleteDC(dc);
        }
    }

    /// <summary>Copies the canvas into a window, alpha included, so DWM can blend it over the window's backdrop.</summary>
    public static void Present(IntPtr windowDc, PixelCanvas canvas)
    {
        var bitmap = CreateBitmap(canvas.Width, canvas.Height, out var bits);
        if (bitmap == IntPtr.Zero)
        {
            return;
        }
        Marshal.Copy(canvas.Pixels, 0, bits, canvas.Pixels.Length);
        var dc = CreateCompatibleDC(windowDc);
        var old = SelectObject(dc, bitmap);
        BitBlt(windowDc, 0, 0, canvas.Width, canvas.Height, dc, 0, 0, SRCCOPY);
        SelectObject(dc, old);
        DeleteDC(dc);
        NativeMethods.DeleteObject(bitmap);
    }

    /// <summary>Creates a 32-bit top-down bitmap and returns the address of its pixels.</summary>
    public static IntPtr CreateBitmap(int width, int height, out IntPtr bits)
    {
        var header = new NativeMethods.BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
            biWidth = width,
            biHeight = -height,
            biPlanes = 1,
            biBitCount = 32,
        };
        return NativeMethods.CreateDIBSection(IntPtr.Zero, ref header, 0, out bits, IntPtr.Zero, 0);
    }

    /// <summary>The primary monitor's area without the taskbar, in physical pixels, and its scale (1.0 = 100%).</summary>
    public static (NativeMethods.RECT WorkArea, double Scale) PrimaryMonitor()
    {
        var monitor = NativeMethods.MonitorFromPoint(default, MONITOR_DEFAULTTOPRIMARY);
        var info = new NativeMethods.MONITORINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        NativeMethods.GetMonitorInfo(monitor, ref info);
        var scale = GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96.0 : 1.0;
        return (info.rcWork, scale);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int cx;
        public int cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MARGINS
    {
        public int Left;
        public int Right;
        public int Top;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PAINTSTRUCT
    {
        public IntPtr hdc;
        public int fErase;
        public NativeMethods.RECT rcPaint;
        public int fRestore;
        public int fIncUpdate;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] rgbReserved;
    }

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, int operation);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GdiFlush();

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateFontW")]
    private static extern IntPtr CreateFont(
        int height, int width, int escapement, int orientation, int weight, uint italic, uint underline, uint strikeOut,
        uint charSet, uint outPrecision, uint clipPrecision, uint quality, uint pitchAndFamily, string faceName);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetTextFaceW")]
    private static extern int GetTextFace(IntPtr hdc, int length, [Out] char[] faceName);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetTextExtentPoint32W")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTextExtentPoint32(IntPtr hdc, string text, int length, out SIZE size);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "TextOutW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TextOut(IntPtr hdc, int x, int y, string text, int length);

    [DllImport("gdi32.dll")]
    private static extern int SetBkMode(IntPtr hdc, int mode);

    [DllImport("gdi32.dll")]
    private static extern uint SetTextColor(IntPtr hdc, uint color);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    public static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    public static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [DllImport("user32.dll")]
    public static extern IntPtr BeginPaint(IntPtr hwnd, out PAINTSTRUCT paint);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EndPaint(IntPtr hwnd, ref PAINTSTRUCT paint);

    [DllImport("dwmapi.dll")]
    public static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);
}
