using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeskHub.Core.Drawing;
using DeskHub.Native;
using DeskHub.Services;
using DeskHub.Tray;

namespace DeskHub.UiTests;

/// <summary>The tray icon and on-screen toast are drawn with GDI instead of WPF, so check them on real Windows.</summary>
[Collection("WpfUi")]
public sealed class TrayDrawingTests
{
    private const string ScreenshotDirEnvVar = "DESKHUB_SCREENSHOT_DIR";
    private readonly WpfTestFixture _host;

    public TrayDrawingTests(WpfTestFixture host) => _host = host;

    [Theory]
    [InlineData("8")]
    [InlineData("100")]
    [InlineData("Galaxy Buds 2 · Gürültü engelleme")]
    public void Text_is_rendered_with_visible_ink(string text)
    {
        var mask = Gdi.RenderText(text, ["Segoe UI Variable Display", "Segoe UI"], 14, 600, 4);
        var ink = Assert.NotNull(mask.InkBounds());

        Assert.True(mask.TextWidth > 4, $"text width {mask.TextWidth}");
        Assert.InRange(ink.Height, 7, 20);
        Assert.InRange(ink.Width, mask.TextWidth * 0.5, mask.TextWidth + 2);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(24)]
    [InlineData(32)]
    public void Battery_percentage_fits_the_icon(int size)
    {
        foreach (var percent in new[] { 5, 48, 100 })
        {
            var icon = IconRenderer.DrawPercent(size, percent, low: percent == 5, stale: false, lightTaskbar: false);
            var inkRows = Enumerable.Range(0, size - 2)
                .Count(y => Enumerable.Range(0, size).Any(x => icon.Pixels[(((y * size) + x) * 4) + 3] > 128));
            Assert.True(inkRows >= size * 0.35, $"{percent}% at {size}px drew only {inkRows} rows");
        }
    }

    [Fact]
    public void Icons_are_accepted_by_windows()
    {
        foreach (var icon in new[]
                 {
                     IconRenderer.RenderHub(anyLowBattery: true, lightTaskbar: false),
                     IconRenderer.RenderPercent(73, low: false, stale: false, lightTaskbar: true),
                 })
        {
            Assert.NotEqual(IntPtr.Zero, icon);
            Assert.True(NativeMethods.DestroyIcon(icon));
        }
    }

    [Fact]
    public void Saves_a_sheet_of_tray_icons_when_requested()
    {
        if (OutputDirectory() is not { } folder)
        {
            return;
        }
        int[] sizes = [16, 20, 24, 32];
        const int zoom = 4;
        const int cell = 34;
        foreach (var light in new[] { false, true })
        {
            var sheet = new PixelCanvas(cell * 6, cell * sizes.Length);
            sheet.FillRect(0, 0, sheet.Width, sheet.Height, light ? new Rgba(0xEE, 0xEE, 0xEE) : new Rgba(0x1C, 0x1C, 0x1C));
            for (var row = 0; row < sizes.Length; row++)
            {
                var size = sizes[row];
                PixelCanvas[] icons =
                [
                    TrayEmblem.Draw(size, light, anyLowBattery: false),
                    TrayEmblem.Draw(size, light, anyLowBattery: true),
                    IconRenderer.DrawPercent(size, 73, low: false, stale: false, light),
                    IconRenderer.DrawPercent(size, 100, low: false, stale: false, light),
                    IconRenderer.DrawPercent(size, 8, low: true, stale: false, light),
                    IconRenderer.DrawPercent(size, 48, low: false, stale: true, light),
                ];
                for (var i = 0; i < icons.Length; i++)
                {
                    Composite(sheet, icons[i], (i * cell) + 1, (row * cell) + 1);
                }
            }
            SavePng(sheet.Pixels, sheet.Width, sheet.Height, zoom, Path.Combine(folder, $"tray-icons-{(light ? "light" : "dark")}.png"));
        }
    }

    [Fact]
    public void Toast_shows_updates_and_hides_without_taking_focus()
    {
        _host.RunOnSta((_, _) =>
        {
            var foreground = NativeMethods.GetForegroundWindow();
            foreach (var (theme, tag) in new[] { (AppTheme.Dark, "dark"), (AppTheme.Light, "light") })
            {
                ThemeManager.Apply(theme);
                using var osd = new OsdToast();
                var hidden = false;
                osd.Hidden += (_, _) => hidden = true;

                osd.Show("\uE7F6", "CMF Headphone Pro · Gürültü engelleme", new Rgba(0x2F, 0x80, 0xED));
                Pump(TimeSpan.FromMilliseconds(600));
                var first = osd.Bounds;
                Capture(osd, $"osd-anc-{tag}.png");

                osd.Show("\uE962", "800 DPI", StageColors.For(1));
                Pump(TimeSpan.FromMilliseconds(600));
                Capture(osd, $"osd-dpi-{tag}.png");

                var (area, scale) = Gdi.PrimaryMonitor();
                Assert.True(first.Width > osd.Bounds.Width, "the toast should shrink to fit shorter text");
                Assert.InRange(osd.Bounds.Y + osd.Bounds.Height, area.Bottom - (int)(20 * scale), area.Bottom - (int)(12 * scale));
                Assert.InRange(osd.Bounds.X + (osd.Bounds.Width / 2.0), ((area.Left + area.Right) / 2.0) - 2, ((area.Left + area.Right) / 2.0) + 2);
                Assert.False(hidden);

                Pump(TimeSpan.FromMilliseconds(2900));
                Assert.True(hidden, "the toast should hide by itself");
            }
            Assert.Equal(foreground, NativeMethods.GetForegroundWindow());
        });
    }

    private static string? OutputDirectory()
    {
        var folder = Environment.GetEnvironmentVariable(ScreenshotDirEnvVar);
        if (string.IsNullOrWhiteSpace(folder))
        {
            return null;
        }
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>Captures the real screen around the toast, so Mica, rounding and transparency are included.</summary>
    private static void Capture(OsdToast osd, string fileName)
    {
        if (OutputDirectory() is not { } folder)
        {
            return;
        }
        const int margin = 24;
        var (x, y, width, height) = osd.Bounds;
        width += margin * 2;
        height += margin * 2;

        var screen = Gdi.GetDC(IntPtr.Zero);
        var memory = CreateCompatibleDC(screen);
        var bitmap = Gdi.CreateBitmap(width, height, out var bits);
        var old = SelectObject(memory, bitmap);
        BitBlt(memory, 0, 0, width, height, screen, x - margin, y - margin, 0x00CC0020 | 0x40000000);
        var pixels = new byte[width * height * 4];
        Marshal.Copy(bits, pixels, 0, pixels.Length);
        for (var i = 3; i < pixels.Length; i += 4)
        {
            pixels[i] = 255;
        }
        SelectObject(memory, old);
        NativeMethods.DeleteObject(bitmap);
        DeleteDC(memory);
        Gdi.ReleaseDC(IntPtr.Zero, screen);
        SavePng(pixels, width, height, 2, Path.Combine(folder, fileName));
    }

    private static void Composite(PixelCanvas target, PixelCanvas icon, int left, int top)
    {
        for (var y = 0; y < icon.Height; y++)
        {
            for (var x = 0; x < icon.Width; x++)
            {
                var from = ((y * icon.Width) + x) * 4;
                var to = (((top + y) * target.Width) + left + x) * 4;
                var keep = 255 - icon.Pixels[from + 3];
                for (var c = 0; c < 4; c++)
                {
                    target.Pixels[to + c] = (byte)Math.Min(255, icon.Pixels[from + c] + (target.Pixels[to + c] * keep / 255));
                }
            }
        }
    }

    private static void SavePng(byte[] pixels, int width, int height, int zoom, string path)
    {
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);
        var large = new byte[width * zoom * height * zoom * 4];
        for (var y = 0; y < height * zoom; y++)
        {
            for (var x = 0; x < width * zoom; x++)
            {
                Array.Copy(pixels, (((y / zoom) * width) + (x / zoom)) * 4, large, ((y * width * zoom) + x) * 4, 4);
            }
        }
        source = BitmapSource.Create(width * zoom, height * zoom, 96, 96, PixelFormats.Pbgra32, null, large, width * zoom * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var output = File.Create(path);
        encoder.Save(output);
    }

    private static void Pump(TimeSpan duration)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = duration };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            frame.Continue = false;
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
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
}
