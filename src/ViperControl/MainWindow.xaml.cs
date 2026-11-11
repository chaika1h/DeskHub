using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ViperControl.Core;
using ViperControl.Core.Protocol;
using ViperControl.Services;

namespace ViperControl;

public partial class MainWindow : Window
{
    private static readonly int[] SleepMinutes = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];
    private static readonly int[] LowBatteryLevels = [5, 10, 15, 20, 25, 30, 35, 40, 45, 50];

    private readonly MouseService _service;
    private readonly ObservableCollection<StageRow> _stages = [];
    private readonly DispatcherTimer _messageTimer;
    private DpiStages? _deviceStages;
    private bool _updating;
    private bool _busy;

    internal MainWindow(MouseService service)
    {
        InitializeComponent();
        _service = service;
        StagesList.ItemsSource = _stages;
        _stages.CollectionChanged += (_, _) => OnStagesEdited();

        _messageTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _messageTimer.Tick += (_, _) =>
        {
            _messageTimer.Stop();
            MessageBar.Visibility = Visibility.Collapsed;
        };

        PollingCombo.ItemsSource = ViperCommands.SupportedPollingRates.Select(hz => new Choice<int>(hz, $"{hz} Hz")).ToList();
        SleepCombo.ItemsSource = SleepMinutes.Select(m => new Choice<int>(m * 60, m == 1 ? "1 minute" : $"{m} minutes")).ToList();
        LowBatteryCombo.ItemsSource = LowBatteryLevels.Select(p => new Choice<int>(p, $"{p}%")).ToList();
        ChemistryCombo.ItemsSource = new List<Choice<BatteryChemistry>>
        {
            new(BatteryChemistry.Alkaline, "Alkaline"),
            new(BatteryChemistry.RechargeableNiMh, "Rechargeable (NiMH)"),
            new(BatteryChemistry.Lithium, "Lithium"),
        };

        var themes = new List<Choice<AppTheme>>
        {
            new(AppTheme.System, "Use system setting"),
            new(AppTheme.Light, "Light"),
            new(AppTheme.Dark, "Dark"),
        };
        ThemeCombo.ItemsSource = themes;

        _updating = true;
        ThemeCombo.SelectedItem = themes.First(t => t.Value == service.Settings.Theme);
        NotifyCheck.IsChecked = service.Settings.NotifyOnLowBattery;
        OsdCheck.IsChecked = service.Settings.ShowDpiOsd;
        try
        {
            StartupCheck.IsChecked = StartupRegistration.IsEnabled;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            StartupCheck.IsEnabled = false;
        }
        _updating = false;

        _service.Changed += OnServiceChanged;
        Closed += (_, _) => _service.Changed -= OnServiceChanged;

        ShowSnapshot(_service.Snapshot, replaceStages: true);
        UpdateHeader();
        Loaded += async (_, _) => await RefreshAllAsync();
    }

    // ---- loading ------------------------------------------------------------

    private async Task RefreshAllAsync()
    {
        if (_busy)
        {
            return;
        }
        SetBusy(true);
        StatusText.Text = "Reading from the mouse…";
        var snapshot = await _service.RefreshAllAsync();
        SetBusy(false);

        if (snapshot is null)
        {
            ShowMessage(_service.StatusDetail ?? _service.Status, MessageKind.Warning, autoHide: false);
        }
        else
        {
            if (snapshot.Errors.Count > 0)
            {
                ShowMessage("Some settings couldn't be read:\n" + string.Join("\n", snapshot.Errors), MessageKind.Warning, autoHide: false);
            }
            else if (MessageBar.Visibility == Visibility.Visible && _lastKind == MessageKind.Warning)
            {
                MessageBar.Visibility = Visibility.Collapsed;
            }
            ShowSnapshot(snapshot, replaceStages: !StagesDirty());
        }
        UpdateHeader();
    }

    private void OnServiceChanged(object? sender, EventArgs e)
    {
        // Follow changes made on the mouse (DPI button) unless the user is mid-edit.
        if (!_busy && _service.Snapshot is not null)
        {
            ShowSnapshot(_service.Snapshot, replaceStages: !StagesDirty());
        }
        // The mouse is reachable again: an old "not answering" warning no longer applies.
        if (_service.Connected && _lastKind == MessageKind.Warning && MessageBar.Visibility == Visibility.Visible)
        {
            MessageBar.Visibility = Visibility.Collapsed;
        }
        UpdateHeader();
    }

    private void UpdateHeader()
    {
        StatusText.Text = _service.Connected
            ? $"Connected · updated {_service.LastUpdated:t}"
            : _service.Status;
        SettingsPanel.IsEnabled = _service.Connected && _service.Snapshot is not null && !_busy;
        UpdateBattery();
    }

    private void UpdateBattery()
    {
        var battery = _service.Battery;
        var live = _service.Connected && battery is not null;
        BatteryText.Text = battery?.ToString() ?? "—";
        BatteryUnit.Visibility = battery is null ? Visibility.Collapsed : Visibility.Visible;
        BatteryBar.Value = battery ?? 0;
        BatteryText.Opacity = live ? 1.0 : 0.5;

        // Segoe Fluent Icons: Battery0..Battery9 are U+E850..U+E859, but full (Battery10) is U+E83F.
        // (U+E85A onward are the charging glyphs, which this AA mouse never needs.)
        var level = (int)Math.Round(Math.Clamp(battery ?? 0, 0, 100) / 10.0, MidpointRounding.AwayFromZero);
        BatteryGlyph.Text = (level == 10 ? '' : (char)(0xE850 + level)).ToString();

        // Red at or below the warning level, amber just above it.
        var warnAt = _service.Snapshot?.LowBatteryPercent ?? 10;
        var glyphBrush = battery is not { } pct || !live ? "TextFillColorSecondaryBrush"
            : pct <= warnAt ? "SystemFillColorCriticalBrush"
            : pct <= warnAt + 10 ? "SystemFillColorCautionBrush"
            : "TextFillColorSecondaryBrush";
        BatteryGlyph.SetResourceReference(TextBlock.ForegroundProperty, glyphBrush);
        BatteryBar.SetResourceReference(System.Windows.Controls.Primitives.RangeBase.ForegroundProperty,
            glyphBrush == "TextFillColorSecondaryBrush" ? "AccentFillColorDefaultBrush" : glyphBrush);

        var snapshot = _service.Snapshot;
        var parts = new List<string>();
        if (snapshot?.Chemistry is { } chemistry)
        {
            parts.Add(chemistry switch
            {
                BatteryChemistry.Alkaline => "Alkaline",
                BatteryChemistry.RechargeableNiMh => "Rechargeable",
                _ => "Lithium",
            });
        }
        if (snapshot?.LowBatteryPercent is { } low)
        {
            parts.Add($"warns at {low}%");
        }
        if (!live && battery is not null)
        {
            parts.Add("last reading");
        }
        BatteryDetail.Text = string.Join(" · ", parts);
    }

    private void ShowSnapshot(MouseSnapshot? snapshot, bool replaceStages)
    {
        _updating = true;
        try
        {
            if (snapshot is null)
            {
                return;
            }

            Select(PollingCombo, snapshot.PollingRateHz, hz => $"{hz} Hz");
            Select(SleepCombo, snapshot.SleepSeconds, s => $"{s / 60} minutes");
            Select(LowBatteryCombo, snapshot.LowBatteryPercent, p => $"{p}%");
            if (snapshot.Chemistry is { } chemistry)
            {
                ChemistryCombo.SelectedItem = ((IEnumerable<Choice<BatteryChemistry>>)ChemistryCombo.ItemsSource)
                    .First(c => c.Value == chemistry);
            }
            else
            {
                ChemistryCombo.SelectedItem = null;
            }

            CurrentDpiText.Text = snapshot.CurrentDpi is { } dpi ? $"{StageRow.Format(dpi)} DPI" : string.Empty;

            if (replaceStages && snapshot.DpiStages is { } stages && !stages.SameAs(_deviceStages))
            {
                _deviceStages = stages;
                LoadStages(stages);
            }
        }
        finally
        {
            _updating = false;
        }
        UpdateBattery();
        OnStagesEdited();
    }

    private static void Select(ComboBox combo, int? value, Func<int, string> label)
    {
        if (value is null)
        {
            combo.SelectedItem = null;
            return;
        }

        var items = (List<Choice<int>>)combo.ItemsSource;
        var match = items.FirstOrDefault(c => c.Value == value);
        if (match is null)
        {
            // The mouse holds a value this list doesn't offer (set elsewhere): show it anyway.
            match = new Choice<int>(value.Value, label(value.Value));
            items.Add(match);
            items.Sort((a, b) => a.Value.CompareTo(b.Value));
            combo.ItemsSource = null;
            combo.ItemsSource = items;
        }
        combo.SelectedItem = match;
    }

    // ---- DPI stages -----------------------------------------------------------

    private void LoadStages(DpiStages stages)
    {
        foreach (var row in _stages)
        {
            row.PropertyChanged -= Row_PropertyChanged;
        }
        _stages.Clear();
        for (var i = 0; i < stages.Stages.Count; i++)
        {
            var row = new StageRow(stages.Stages[i]) { IsActive = i + 1 == stages.ActiveStage };
            row.PropertyChanged += Row_PropertyChanged;
            _stages.Add(row);
        }
        Renumber();
    }

    private void Row_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(StageRow.Text) or nameof(StageRow.IsActive))
        {
            OnStagesEdited();
        }
    }

    private void Renumber()
    {
        for (var i = 0; i < _stages.Count; i++)
        {
            _stages[i].Number = i + 1;
            _stages[i].Label = $"Stage {i + 1}";
            _stages[i].CanRemove = _stages.Count > 1;
            _stages[i].Brush = StageColors.Brush(StageColors.For(_service.Settings, i + 1));
        }
        AddStageButton.IsEnabled = _stages.Count < ViperCommands.MaxStages;
    }

    private DpiStages? BuildStages(out string? problem)
    {
        problem = null;
        var list = new List<DpiStage>();
        var active = 0;
        for (var i = 0; i < _stages.Count; i++)
        {
            if (!_stages[i].TryParse(out var stage))
            {
                problem = $"Stage {i + 1}: enter a number such as 800, or two such as 800 x 1600.";
                return null;
            }
            list.Add(stage);
            if (_stages[i].IsActive)
            {
                active = i + 1;
            }
        }
        if (list.Count == 0)
        {
            problem = "Keep at least one stage.";
            return null;
        }
        return new DpiStages(active == 0 ? 1 : active, list);
    }

    /// <summary>True when the rows differ from what the mouse holds (never before the first read).</summary>
    private bool StagesDirty()
    {
        if (_deviceStages is null)
        {
            return false;
        }
        var built = BuildStages(out var problem);
        return problem is not null || !built!.SameAs(_deviceStages);
    }

    private void OnStagesEdited()
    {
        if (_updating)
        {
            return;
        }
        var dirty = StagesDirty();
        ApplyStagesButton.IsEnabled = dirty;
        RevertStagesButton.IsEnabled = dirty;
    }

    private void AddStage_Click(object sender, RoutedEventArgs e)
    {
        if (_stages.Count >= ViperCommands.MaxStages)
        {
            return;
        }
        var last = _stages.Count > 0 && _stages[^1].TryParse(out var s) ? s : new DpiStage(800, 800);
        var next = ViperCommands.NormalizeDpi(last.X * 2);
        var row = new StageRow(new DpiStage(next, next));
        row.PropertyChanged += Row_PropertyChanged;
        _stages.Add(row);
        Renumber();
    }

    private void StageColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: StageRow row } target)
        {
            return;
        }

        ColorSwatches.Children.Clear();
        var current = StageColors.For(_service.Settings, row.Number);
        foreach (var hex in StageColors.Palette)
        {
            var swatch = new Button
            {
                Width = 32,
                Height = 32,
                Margin = new Thickness(3),
                Padding = new Thickness(0),
                ToolTip = hex,
                Content = new System.Windows.Shapes.Ellipse
                {
                    Width = 18,
                    Height = 18,
                    Fill = StageColors.Brush(hex),
                    Stroke = string.Equals(hex, current, StringComparison.OrdinalIgnoreCase)
                        ? TryFindResource("TextFillColorPrimaryBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Gray
                        : null,
                    StrokeThickness = 2,
                },
            };
            swatch.Click += (_, _) =>
            {
                StageColors.Set(_service.Settings, row.Number, hex);
                row.Brush = StageColors.Brush(hex);
                ColorPopup.IsOpen = false;
            };
            ColorSwatches.Children.Add(swatch);
        }

        ColorPopup.PlacementTarget = target;
        ColorPopup.IsOpen = true;
    }

    private void RemoveStage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: StageRow row } && _stages.Count > 1)
        {
            var wasActive = row.IsActive;
            row.PropertyChanged -= Row_PropertyChanged;
            _stages.Remove(row);
            if (wasActive)
            {
                _stages[0].IsActive = true;
            }
            Renumber();
        }
    }

    private void RevertStages_Click(object sender, RoutedEventArgs e)
    {
        if (_deviceStages is not null)
        {
            _updating = true;
            LoadStages(_deviceStages);
            _updating = false;
            OnStagesEdited();
        }
    }

    private async void ApplyStages_Click(object sender, RoutedEventArgs e)
    {
        var stages = BuildStages(out var problem);
        if (stages is null)
        {
            ShowMessage(problem!, MessageKind.Error);
            return;
        }

        SetBusy(true);
        var error = await _service.SetDpiStagesAsync(stages);
        SetBusy(false);

        if (error is null)
        {
            ShowSnapshot(_service.Snapshot, replaceStages: true);
            ShowMessage("DPI stages saved to the mouse.", MessageKind.Success);
        }
        else
        {
            ShowMessage(error, MessageKind.Error, autoHide: false);
        }
        UpdateHeader();
    }

    // ---- simple settings ------------------------------------------------------

    private async void PollingCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && PollingCombo.SelectedItem is Choice<int> choice && choice.Value != _service.Snapshot?.PollingRateHz)
        {
            await ApplyAsync(() => _service.SetPollingRateAsync(choice.Value), $"Polling rate set to {choice.Label}.");
        }
    }

    private async void SleepCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && SleepCombo.SelectedItem is Choice<int> choice && choice.Value != _service.Snapshot?.SleepSeconds)
        {
            await ApplyAsync(() => _service.SetSleepSecondsAsync(choice.Value), $"The mouse now sleeps after {choice.Label}.");
        }
    }

    private async void LowBatteryCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && LowBatteryCombo.SelectedItem is Choice<int> choice && choice.Value != _service.Snapshot?.LowBatteryPercent)
        {
            await ApplyAsync(() => _service.SetLowBatteryPercentAsync(choice.Value), $"Low-battery warning set to {choice.Label}.");
        }
    }

    private async void ChemistryCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && ChemistryCombo.SelectedItem is Choice<BatteryChemistry> choice && choice.Value != _service.Snapshot?.Chemistry)
        {
            await ApplyAsync(() => _service.SetChemistryAsync(choice.Value), $"Battery type set to {choice.Label.ToLowerInvariant()}.");
        }
    }

    private async Task ApplyAsync(Func<Task<string?>> write, string success)
    {
        SetBusy(true);
        var error = await write();
        SetBusy(false);
        if (error is null)
        {
            ShowMessage(success, MessageKind.Success);
        }
        else
        {
            ShowMessage(error, MessageKind.Error, autoHide: false);
        }
        // Show what the mouse really has now (reverts the box on failure).
        ShowSnapshot(_service.Snapshot, replaceStages: false);
        UpdateHeader();
    }

    private void NotifyCheck_Click(object sender, RoutedEventArgs e)
    {
        _service.Settings.NotifyOnLowBattery = NotifyCheck.IsChecked == true;
        _service.Settings.Save();
    }

    private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || ThemeCombo.SelectedItem is not Choice<AppTheme> choice)
        {
            return;
        }
        _service.Settings.Theme = choice.Value;
        _service.Settings.Save();
        ThemeManager.Apply(choice.Value);
    }

    private void OsdCheck_Click(object sender, RoutedEventArgs e)
    {
        _service.Settings.ShowDpiOsd = OsdCheck.IsChecked == true;
        _service.Settings.Save();
    }

    private void OpenEventLog_Click(object sender, RoutedEventArgs e)
    {
        var path = Native.HidEventListener.LogPath;
        if (!System.IO.File.Exists(path))
        {
            ShowMessage("No events logged yet. The log is created when the app starts with the receiver plugged in.", MessageKind.Warning);
            return;
        }
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", $"\"{path}\"") { UseShellExecute = false });
    }

    private void StartupCheck_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            StartupRegistration.Set(StartupCheck.IsChecked == true);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            ShowMessage("Couldn't change the startup setting: " + ex.Message, MessageKind.Error);
            StartupCheck.IsChecked = StartupRegistration.IsEnabled;
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAllAsync();

    // ---- helpers ---------------------------------------------------------------

    private void SetBusy(bool busy)
    {
        _busy = busy;
        RefreshButton.IsEnabled = !busy;
        SettingsPanel.IsEnabled = !busy && _service.Connected && _service.Snapshot is not null;
        Cursor = busy ? System.Windows.Input.Cursors.AppStarting : null;
    }

    private enum MessageKind { Success, Warning, Error }

    private MessageKind _lastKind;

    private void ShowMessage(string text, MessageKind kind, bool autoHide = true)
    {
        _lastKind = kind;
        MessageText.Text = text;
        var (glyph, background, foreground) = kind switch
        {
            MessageKind.Success => ("", "SystemFillColorSuccessBackgroundBrush", "SystemFillColorSuccessBrush"),
            MessageKind.Warning => ("", "SystemFillColorCautionBackgroundBrush", "SystemFillColorCautionBrush"),
            _ => ("", "SystemFillColorCriticalBackgroundBrush", "SystemFillColorCriticalBrush"),
        };
        MessageIcon.Text = glyph;
        MessageBar.SetResourceReference(Border.BackgroundProperty, background);
        MessageIcon.SetResourceReference(TextBlock.ForegroundProperty, foreground);
        MessageBar.Visibility = Visibility.Visible;

        _messageTimer.Stop();
        if (autoHide)
        {
            _messageTimer.Start();
        }
    }

    private void DismissMessage_Click(object sender, RoutedEventArgs e)
    {
        _messageTimer.Stop();
        MessageBar.Visibility = Visibility.Collapsed;
    }
}

internal sealed record Choice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}
