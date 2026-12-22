using DeskHub.Core.Drawing;

namespace DeskHub.Services;

/// <summary>
/// The colours of the mouse's DPI indicator light. They are fixed by the stage's position,
/// as in Synapse: 1 red, 2 green, 3 blue, 4 teal, 5 yellow. They can't be changed.
/// </summary>
internal static class StageColors
{
    private static readonly Rgba[] Colours =
    [
        new Rgba(0xE8, 0x20, 0x2A), // red
        new Rgba(0x44, 0xD6, 0x2C), // green
        new Rgba(0x1F, 0x7A, 0xE0), // blue
        new Rgba(0x00, 0xC8, 0xD7), // teal
        new Rgba(0xFF, 0xD3, 0x00), // yellow
    ];

    /// <summary>Colour for a 1-based stage position.</summary>
    public static Rgba For(int stage) => Colours[Math.Clamp(stage - 1, 0, Colours.Length - 1)];
}
