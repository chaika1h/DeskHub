namespace DeskHub.Core.Drawing;

/// <summary>Draws the DeskHub emblem for the tray: a hub with three satellites, plus an optional low-battery dot.</summary>
public static class TrayEmblem
{
    public static PixelCanvas Draw(int size, bool lightTaskbar, bool anyLowBattery)
    {
        var canvas = new PixelCanvas(size, size);
        var fill = lightTaskbar ? new Rgba(0x1A, 0x1A, 0x1A) : new Rgba(0xFF, 0xFF, 0xFF);

        var cx = size * 0.5;
        var cy = size * 0.52;
        var orbit = size * 0.34;
        foreach (var degrees in (ReadOnlySpan<double>)[-90, 150, 30])
        {
            var (sin, cos) = Math.SinCos(degrees * Math.PI / 180);
            double x = cx + (orbit * cos), y = cy + (orbit * sin);
            canvas.DrawLine(cx, cy, x, y, Math.Max(1.2, size * 0.085), fill.WithAlpha(0xCC));
            canvas.FillCircle(x, y, size * 0.125, fill);
        }
        canvas.FillCircle(cx, cy, size * 0.165, fill);

        if (anyLowBattery)
        {
            var alert = lightTaskbar ? new Rgba(0xC4, 0x2B, 0x1C) : new Rgba(0xFF, 0x5A, 0x5A);
            var radius = Math.Max(2.5, size * 0.19);
            canvas.FillCircle(size - radius - 0.5, radius + 0.5, radius, alert);
        }
        return canvas;
    }
}
