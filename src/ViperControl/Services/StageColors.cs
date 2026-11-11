using System.Windows.Media;

namespace ViperControl.Services;

/// <summary>
/// The colours of the mouse's DPI indicator light. They are fixed by the stage's position,
/// as in Synapse: 1 red, 2 green, 3 blue, 4 teal, 5 yellow. They can't be changed.
/// </summary>
internal static class StageColors
{
    private static readonly Color[] Colours =
    [
        Color.FromRgb(0xE8, 0x20, 0x2A), // red
        Color.FromRgb(0x44, 0xD6, 0x2C), // green
        Color.FromRgb(0x1F, 0x7A, 0xE0), // blue
        Color.FromRgb(0x00, 0xC8, 0xD7), // teal
        Color.FromRgb(0xFF, 0xD3, 0x00), // yellow
    ];

    /// <summary>Colour for a 1-based stage position.</summary>
    public static Color For(int stage) => Colours[Math.Clamp(stage - 1, 0, Colours.Length - 1)];

    public static SolidColorBrush Brush(int stage)
    {
        var brush = new SolidColorBrush(For(stage));
        brush.Freeze();
        return brush;
    }
}
