namespace DeskHub.Core.Drawing;

/// <summary>A straight-alpha colour that doesn't depend on any UI framework.</summary>
public readonly record struct Rgba(byte R, byte G, byte B, byte A = 0xFF)
{
    public Rgba WithAlpha(byte alpha) => this with { A = alpha };
}

/// <summary>
/// Per-pixel text coverage, drawn <see cref="Scale"/> times larger than its final size so it can be
/// placed at fractional positions and averaged down smoothly.
/// </summary>
/// <param name="OriginX">Where the text's own left edge sits inside the mask, in mask pixels.</param>
/// <param name="AdvanceWidth">Width of the text, in mask pixels.</param>
public sealed record CoverageMask(byte[] Values, int Width, int Height, int Scale, int OriginX, int AdvanceWidth)
{
    /// <summary>Tight bounds of the drawn pixels in final-size units, or null when the mask is empty.</summary>
    public (double Left, double Top, double Width, double Height)? InkBounds()
    {
        int left = Width, top = Height, right = -1, bottom = -1;
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                if (Values[(y * Width) + x] < 64)
                {
                    continue;
                }
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y);
            }
        }
        double s = Scale;
        return right < 0
            ? null
            : ((left - OriginX) / s, top / s, (right - left + 1) / s, (bottom - top + 1) / s);
    }

    public double TextWidth => (double)AdvanceWidth / Scale;

    public double LineHeight => (double)Height / Scale;
}

/// <summary>
/// A tiny anti-aliased software canvas over premultiplied BGRA pixels (the layout Windows icons and
/// DWM-composed windows use). It exists so the tray icon and on-screen toasts can be drawn without
/// WPF, whose renderer keeps Direct3D 9 loaded for as long as the process lives.
/// </summary>
public sealed class PixelCanvas
{
    public PixelCanvas(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        Width = width;
        Height = height;
        Pixels = new byte[width * height * 4];
    }

    public int Width { get; }
    public int Height { get; }

    /// <summary>Premultiplied BGRA, top row first.</summary>
    public byte[] Pixels { get; }

    public void Clear() => Array.Clear(Pixels);

    public void FillCircle(double cx, double cy, double radius, Rgba color) =>
        Shade(cx - radius, cy - radius, cx + radius, cy + radius, color,
            (x, y) => radius - Math.Sqrt(((x - cx) * (x - cx)) + ((y - cy) * (y - cy))));

    /// <summary>Draws a line with round ends.</summary>
    public void DrawLine(double x1, double y1, double x2, double y2, double thickness, Rgba color)
    {
        var half = thickness / 2;
        double dx = x2 - x1, dy = y2 - y1;
        var lengthSquared = (dx * dx) + (dy * dy);
        Shade(Math.Min(x1, x2) - half, Math.Min(y1, y2) - half, Math.Max(x1, x2) + half, Math.Max(y1, y2) + half, color,
            (x, y) =>
            {
                var t = lengthSquared > 0 ? Math.Clamp((((x - x1) * dx) + ((y - y1) * dy)) / lengthSquared, 0, 1) : 0;
                double ox = x - (x1 + (t * dx)), oy = y - (y1 + (t * dy));
                return half - Math.Sqrt((ox * ox) + (oy * oy));
            });
    }

    /// <summary>Fills a rectangle; edges that fall between pixels are blended by the area they cover.</summary>
    public void FillRect(double x, double y, double width, double height, Rgba color)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }
        for (var py = Math.Max(0, (int)Math.Floor(y)); py < Math.Min(Height, Math.Ceiling(y + height)); py++)
        {
            var coverY = Math.Min(py + 1, y + height) - Math.Max(py, y);
            for (var px = Math.Max(0, (int)Math.Floor(x)); px < Math.Min(Width, Math.Ceiling(x + width)); px++)
            {
                Blend(px, py, color, coverY * (Math.Min(px + 1, x + width) - Math.Max(px, x)));
            }
        }
    }

    public void FillRoundedRect(double x, double y, double width, double height, double radius, Rgba color)
    {
        if (width <= 0 || height <= 0)
        {
            return;
        }
        Shade(x, y, x + width, y + height, color, RoundedRectDistance(x, y, width, height, radius));
    }

    /// <summary>Draws a border of the given thickness just inside the rounded rectangle.</summary>
    public void StrokeRoundedRect(double x, double y, double width, double height, double radius, double thickness, Rgba color)
    {
        var inside = RoundedRectDistance(x, y, width, height, radius);
        Shade(x, y, x + width, y + height, color, (px, py) =>
        {
            var d = inside(px, py);
            return Math.Min(d, thickness - d);
        });
    }

    /// <summary>Draws text coverage with the text's left edge and top of its line at (x, y).</summary>
    public void DrawMask(CoverageMask mask, double x, double y, Rgba color, double opacity = 1)
    {
        var s = mask.Scale;
        var offsetX = (int)Math.Round(x * s) - mask.OriginX;
        var offsetY = (int)Math.Round(y * s);
        var firstX = Math.Max(0, FloorDiv(offsetX, s));
        var lastX = Math.Min(Width - 1, FloorDiv(offsetX + mask.Width - 1, s));
        var firstY = Math.Max(0, FloorDiv(offsetY, s));
        var lastY = Math.Min(Height - 1, FloorDiv(offsetY + mask.Height - 1, s));

        for (var py = firstY; py <= lastY; py++)
        {
            for (var px = firstX; px <= lastX; px++)
            {
                var sum = 0;
                for (var my = Math.Max(0, (py * s) - offsetY); my < Math.Min(mask.Height, ((py + 1) * s) - offsetY); my++)
                {
                    for (var mx = Math.Max(0, (px * s) - offsetX); mx < Math.Min(mask.Width, ((px + 1) * s) - offsetX); mx++)
                    {
                        sum += mask.Values[(my * mask.Width) + mx];
                    }
                }
                Blend(px, py, color, opacity * sum / (255.0 * s * s));
            }
        }
    }

    private static int FloorDiv(int value, int divisor) => (int)Math.Floor((double)value / divisor);

    private static Func<double, double, double> RoundedRectDistance(double x, double y, double width, double height, double radius)
    {
        var r = Math.Min(radius, Math.Min(width, height) / 2);
        double cx = x + (width / 2), cy = y + (height / 2);
        double hx = (width / 2) - r, hy = (height / 2) - r;
        return (px, py) =>
        {
            double qx = Math.Abs(px - cx) - hx, qy = Math.Abs(py - cy) - hy;
            var outside = Math.Sqrt((Math.Max(qx, 0) * Math.Max(qx, 0)) + (Math.Max(qy, 0) * Math.Max(qy, 0)));
            return r - outside - Math.Min(Math.Max(qx, qy), 0);
        };
    }

    /// <summary>Fills where <paramref name="inside"/> (distance to the edge, positive inside) says so, with a 1px soft edge.</summary>
    private void Shade(double left, double top, double right, double bottom, Rgba color, Func<double, double, double> inside)
    {
        for (var py = Math.Max(0, (int)Math.Floor(top - 1)); py < Math.Min(Height, Math.Ceiling(bottom + 1)); py++)
        {
            for (var px = Math.Max(0, (int)Math.Floor(left - 1)); px < Math.Min(Width, Math.Ceiling(right + 1)); px++)
            {
                Blend(px, py, color, inside(px + 0.5, py + 0.5) + 0.5);
            }
        }
    }

    private void Blend(int x, int y, Rgba color, double coverage)
    {
        var alpha = Math.Clamp(coverage, 0, 1) * color.A / 255.0;
        if (alpha <= 0)
        {
            return;
        }
        var i = ((y * Width) + x) * 4;
        Pixels[i] = Over(color.B, Pixels[i], alpha);
        Pixels[i + 1] = Over(color.G, Pixels[i + 1], alpha);
        Pixels[i + 2] = Over(color.R, Pixels[i + 2], alpha);
        Pixels[i + 3] = Over(255, Pixels[i + 3], alpha);
    }

    private static byte Over(byte source, byte destination, double alpha) =>
        (byte)Math.Round((source * alpha) + (destination * (1 - alpha)));
}
