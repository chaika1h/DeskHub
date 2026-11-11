using System.Windows.Media;

namespace ViperControl.Services;

/// <summary>Colours that identify DPI stages, like Synapse's stage colours.</summary>
internal static class StageColors
{
    /// <summary>Synapse-style defaults: red, green, blue, cyan, yellow.</summary>
    public static readonly string[] Defaults = ["#E8202A", "#44D62C", "#1F7AE0", "#00B7C3", "#FFB900"];

    /// <summary>Choices offered in the colour picker.</summary>
    public static readonly string[] Palette =
    [
        "#E8202A", "#FF8C00", "#FFB900", "#44D62C", "#00B7C3",
        "#1F7AE0", "#8764B8", "#E3008C", "#FFFFFF", "#7A7A7A",
    ];

    public static Color Parse(string hex)
    {
        try
        {
            return (Color)ColorConverter.ConvertFromString(hex);
        }
        catch (FormatException)
        {
            return Colors.Gray;
        }
    }

    public static SolidColorBrush Brush(string hex)
    {
        var brush = new SolidColorBrush(Parse(hex));
        brush.Freeze();
        return brush;
    }

    /// <summary>Colour for a 1-based stage, falling back to the default for that slot.</summary>
    public static string For(AppSettings settings, int stage)
    {
        var index = stage - 1;
        if (index >= 0 && index < settings.StageColors.Count && !string.IsNullOrWhiteSpace(settings.StageColors[index]))
        {
            return settings.StageColors[index];
        }
        return Defaults[Math.Clamp(index, 0, Defaults.Length - 1)];
    }

    public static void Set(AppSettings settings, int stage, string hex)
    {
        while (settings.StageColors.Count < Defaults.Length)
        {
            settings.StageColors.Add(Defaults[settings.StageColors.Count]);
        }
        settings.StageColors[stage - 1] = hex;
        settings.Save();
    }
}
