using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using ViperControl.Core;
using ViperControl.Core.Protocol;

namespace ViperControl;

/// <summary>One editable DPI stage in the window.</summary>
internal sealed class StageRow : INotifyPropertyChanged
{
    private string _label = string.Empty;
    private string _text = string.Empty;
    private bool _isActive;
    private bool _canRemove = true;
    private System.Windows.Media.Brush? _brush;

    /// <summary>1-based stage number this row currently represents.</summary>
    public int Number { get; set; }

    /// <summary>The stage's colour dot.</summary>
    public System.Windows.Media.Brush? Brush { get => _brush; set => Set(ref _brush, value); }

    public StageRow(DpiStage stage)
    {
        _text = Format(stage);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Label { get => _label; set => Set(ref _label, value); }

    public string Text { get => _text; set => Set(ref _text, value); }

    public bool IsActive { get => _isActive; set => Set(ref _isActive, value); }

    public bool CanRemove { get => _canRemove; set => Set(ref _canRemove, value); }

    public static string Format(DpiStage stage) =>
        stage.IsSymmetric
            ? stage.X.ToString(CultureInfo.CurrentCulture)
            : $"{stage.X.ToString(CultureInfo.CurrentCulture)} × {stage.Y.ToString(CultureInfo.CurrentCulture)}";

    /// <summary>Accepts "800", "1,600" or "800 x 1600" (x, ×, * or / between X and Y). Rounds to steps of 50.</summary>
    public bool TryParse(out DpiStage stage)
    {
        stage = new DpiStage(0, 0);
        var parts = Text.Split(['x', 'X', '×', '*', '/'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length is < 1 or > 2)
        {
            return false;
        }

        var values = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            var digits = parts[i].Replace(" ", string.Empty).Replace(" ", string.Empty)
                .Replace(".", string.Empty).Replace(",", string.Empty)
                .Replace("dpi", string.Empty, StringComparison.OrdinalIgnoreCase);
            if (!int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) || value <= 0)
            {
                return false;
            }
            values[i] = ViperCommands.NormalizeDpi(value);
        }

        stage = new DpiStage(values[0], values.Length == 2 ? values[1] : values[0]);
        return true;
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
