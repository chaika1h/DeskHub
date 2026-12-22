using DeskHub.Core.Drawing;

namespace DeskHub.Tests;

public class PixelCanvasTests
{
    private static readonly Rgba White = new(0xFF, 0xFF, 0xFF);

    private static (byte B, byte G, byte R, byte A) At(PixelCanvas c, int x, int y)
    {
        var i = ((y * c.Width) + x) * 4;
        return (c.Pixels[i], c.Pixels[i + 1], c.Pixels[i + 2], c.Pixels[i + 3]);
    }

    [Fact]
    public void Pixels_are_premultiplied_bgra()
    {
        var c = new PixelCanvas(4, 4);
        c.FillRect(0, 0, 4, 4, new Rgba(200, 100, 50, 128));

        var (b, g, r, a) = At(c, 1, 1);
        Assert.Equal((25, 50, 100, 128), (b, g, r, a));
    }

    [Fact]
    public void Colour_never_exceeds_alpha()
    {
        // Windows shows wrong colours when a premultiplied channel is larger than alpha.
        var c = TrayEmblem.Draw(20, lightTaskbar: false, anyLowBattery: true);
        for (var i = 0; i < c.Pixels.Length; i += 4)
        {
            Assert.True(Math.Max(c.Pixels[i], Math.Max(c.Pixels[i + 1], c.Pixels[i + 2])) <= c.Pixels[i + 3] + 1);
        }
    }

    [Fact]
    public void Rect_edges_between_pixels_are_blended_by_covered_area()
    {
        var c = new PixelCanvas(3, 1);
        c.FillRect(0, 0, 1.5, 1, White);

        Assert.Equal(255, At(c, 0, 0).A);
        Assert.Equal(128, At(c, 1, 0).A);
        Assert.Equal(0, At(c, 2, 0).A);
    }

    [Fact]
    public void Shapes_partly_outside_the_canvas_are_clipped()
    {
        var c = new PixelCanvas(8, 8);
        c.FillCircle(-1, -1, 4, White);
        c.DrawLine(-10, 4, 20, 4, 2, White);
        c.FillRect(-5, -5, 100, 6, White);
        c.FillRoundedRect(4, 4, 50, 50, 3, White);
        Assert.Equal(255, At(c, 0, 0).A);
    }

    [Fact]
    public void Rounded_rect_fills_the_middle_and_leaves_the_corners_open()
    {
        var c = new PixelCanvas(40, 20);
        c.FillRoundedRect(0, 0, 40, 20, 8, White);

        Assert.Equal(255, At(c, 20, 10).A);
        Assert.Equal(255, At(c, 0, 10).A);
        Assert.Equal(0, At(c, 0, 0).A);
        Assert.Equal(0, At(c, 39, 19).A);
    }

    [Fact]
    public void Rounded_border_only_touches_the_edge()
    {
        var c = new PixelCanvas(40, 20);
        c.StrokeRoundedRect(0, 0, 40, 20, 8, 1, White);

        Assert.Equal(255, At(c, 20, 0).A);
        Assert.Equal(0, At(c, 20, 10).A);
    }

    [Fact]
    public void Mask_is_averaged_down_and_reports_its_ink()
    {
        // 8x8 mask at 4x: the left 4 columns are ink, so it covers exactly one final pixel column.
        var values = new byte[64];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = (byte)(i % 8 < 4 ? 255 : 0);
        }
        var mask = new CoverageMask(values, 8, 8, Scale: 4, OriginX: 0, AdvanceWidth: 8);

        Assert.Equal((0d, 0d, 1d, 2d), mask.InkBounds());
        Assert.Equal(2, mask.TextWidth);

        var c = new PixelCanvas(4, 4);
        c.DrawMask(mask, 1, 1, White);
        Assert.Equal(0, At(c, 0, 1).A);
        Assert.Equal(255, At(c, 1, 1).A);
        Assert.Equal(0, At(c, 2, 1).A);
        Assert.Equal(0, At(c, 1, 3).A);

        // Half a pixel to the right: both columns get half.
        var shifted = new PixelCanvas(4, 4);
        shifted.DrawMask(mask, 1.5, 1, White);
        Assert.Equal(128, At(shifted, 1, 1).A);
        Assert.Equal(128, At(shifted, 2, 1).A);
    }

    [Fact]
    public void Mask_outside_the_canvas_is_ignored()
    {
        var mask = new CoverageMask(Enumerable.Repeat((byte)255, 16).ToArray(), 4, 4, 2, 0, 4);
        var c = new PixelCanvas(3, 3);
        c.DrawMask(mask, -10, -10, White);
        c.DrawMask(mask, 50, 50, White);
        Assert.All(c.Pixels, p => Assert.Equal(0, p));

        c.DrawMask(mask, -1, -1, White);
        Assert.Equal(255, At(c, 0, 0).A);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(20)]
    [InlineData(24)]
    [InlineData(32)]
    public void Emblem_shows_hub_satellites_and_the_alert_only_when_low(int size)
    {
        var normal = TrayEmblem.Draw(size, lightTaskbar: false, anyLowBattery: false);
        var low = TrayEmblem.Draw(size, lightTaskbar: false, anyLowBattery: true);
        int mid = size / 2;

        Assert.Equal((255, 255, 255, 255), At(normal, mid, mid));
        Assert.Equal((255, 255, 255, 255), At(normal, mid, (int)(size * 0.18)));

        var dot = Math.Max(2.5, size * 0.19);
        var (x, y) = ((int)(size - dot - 0.5), (int)(dot + 0.5));
        Assert.Equal(0, At(normal, size - 2, 2).A);
        Assert.Equal((0x5A, 0x5A, 0xFF, 0xFF), At(low, x, y));
    }

    [Fact]
    public void Emblem_is_dark_on_a_light_taskbar()
    {
        var c = TrayEmblem.Draw(32, lightTaskbar: true, anyLowBattery: false);
        Assert.Equal((0x1A, 0x1A, 0x1A, 0xFF), At(c, 16, 16));
    }
}
