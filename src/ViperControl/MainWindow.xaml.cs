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

        PopulateChoices();
        UpdateInstallCard();

        // A closed drop-down must not change its value when the wheel passes over it.
        foreach (var combo in new[] { PollingCombo, ChemistryCombo, SleepCombo, LowBatteryCombo, ThemeCombo, LanguageCombo })
        {
            combo.PreviewMouseWheel += ClosedComboBox_PreviewMouseWheel;
        }

        _updating = true;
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
        Loc.Changed += OnLanguageChanged;
        Closed += (_, _) =>
        {
            _service.Changed -= OnServiceChanged;
            Loc.Changed -= OnLanguageChanged;
        };

        ShowSnapshot(_service.Snapshot, replaceStages: true);
        UpdateHeader();
        Loaded += async (_, _) => await RefreshAllAsync();
    }

    /// <summary>Fills every drop-down with text in the current language, keeping selections.</summary>
    private void PopulateChoices()
    {
        _updating = true;
        PollingCombo.ItemsSource = ViperCommands.SupportedPollingRates.Select(hz => new Choice<int>(hz, $"{hz} Hz")).ToList();
        SleepCombo.ItemsSource = SleepMinutes.Select(m => new Choice<int>(m * 60, Loc.Minutes(m))).ToList();
        LowBatteryCombo.ItemsSource = LowBatteryLevels.Select(p => new Choice<int>(p, Loc.Percent(p))).ToList();
        ChemistryCombo.ItemsSource = new List<Choice<BatteryChemistry>>
        {
            new(BatteryChemistry.Alkaline, Loc.T("Alkaline")),
            new(BatteryChemistry.RechargeableNiMh, Loc.T("Rechargeable")),
            new(BatteryChemistry.Lithium, Loc.T("Lithium")),
        };

        var themes = new List<Choice<AppTheme>>
        {
            new(AppTheme.System, Loc.T("UseSystemSetting")),
            new(AppTheme.Light, Loc.T("Light")),
            new(AppTheme.Dark, Loc.T("Dark")),
        };
        ThemeCombo.ItemsSource = themes;
        ThemeCombo.SelectedItem = themes.First(t => t.Value == _service.Settings.Theme);

        var languages = new List<Choice<AppLanguage>>
        {
            new(AppLanguage.System, Loc.T("UseSystemSetting")),
            new(AppLanguage.English, "English"),
            new(AppLanguage.Turkish, "Türkçe"),
        };
        LanguageCombo.ItemsSource = languages;
        LanguageCombo.SelectedItem = languages.First(l => l.Value == _service.Settings.Language);
        _updating = false;

        ShowSnapshot(_service.Snapshot, replaceStages: false);
    }

    private void UpdateInstallCard()
    {
        InstallCard.Visibility = Installer.IsRunningInstalled ? Visibility.Collapsed : Visibility.Visible;
        InstallTitle.Text = Loc.T(Installer.IsInstalled ? "UpdateTitle" : "InstallTitle");
        InstallButton.Content = Loc.T(Installer.IsInstalled ? "UpdateButton" : "InstallButton");
    }

    private void Install_Click(object sender, RoutedEventArgs e)
    {
        InstallButton.IsEnabled = false;
        ((App)Application.Current).InstallAndRelaunch();
        InstallButton.IsEnabled = true; // only reached if installing failed
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        UpdateInstallCard();
        PopulateChoices();
        Renumber();
        UpdateHeader();
        MessageBar.Visibility = Visibility.Collapsed; // its text was in the old language
    }

    // ---- loading ------------------------------------------------------------

    private async Task RefreshAllAsync()
    {
        if (_busy)
        {
            return;
        }
        SetBusy(true);
        StatusText.Text = Loc.T("Reading");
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
                ShowMessage(Loc.T("SomeUnreadable"), MessageKind.Warning, autoHide: false);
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
            ? Loc.T("Connected")
            : _service.Status;
        SettingsPanel.IsEnabled = _service.Connected && _service.Snapshot is not null && !_busy;
        UpdateBattery();
    }

    private void UpdateBattery()
    {
        var battery = _service.Battery;
        var live = _service.Connected && battery is not null;
        BatteryText.Text = battery?.ToString() ?? "—";
        // "%" goes after the number in English (100%) and before it in Turkish (%100).
        BatteryUnit.Visibility = battery is null || Loc.IsTurkish ? Visibility.Collapsed : Visibility.Visible;
        BatteryPrefix.Visibility = battery is not null && Loc.IsTurkish ? Visibility.Visible : Visibility.Collapsed;
        BatteryBar.Value = battery ?? 0;
        BatteryText.Opacity = live ? 1.0 : 0.5;

        // Segoe Fluent Icons: Battery0..Battery9 are U+E850..U+E859, but full (Battery10) is U+E83F.
        // (U+E85A onward are the charging glyphs, which this AA mouse never needs.)
        var level = (int)Math.Round(Math.Clamp(battery ?? 0, 0, 100) / 10.0, MidpointRounding.AwayFromZero);
        BatteryGlyph.Text = (level == 10 ? '\uE83F' : (char)(0xE850 + level)).ToString();

        // Red at or below the warning level, amber just above it.
        var warnAt = _service.Snapshot?.LowBatteryPercent ?? 10;
        var glyphBrush = battery is not { } pct || !live ? "TextFillColorSecondaryBrush"
            : pct <= warnAt ? "SystemFillColorCriticalBrush"
            : pct <= warnAt + 10 ? "SystemFillColorCautionBrush"
            : "TextFillColorSecondaryBrush";
        BatteryGlyph.SetResourceReference(TextBlock.ForegroundProperty, glyphBrush);
        BatteryBar.SetResourceReference(System.Windows.Controls.Primitives.RangeBase.ForegroundProperty,
            glyphBrush == "TextFillColorSecondaryBrush" ? "AccentFillColorDefaultBrush" : glyphBrush);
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
            Select(SleepCombo, snapshot.SleepSeconds, s => Loc.Minutes(s / 60));
            Select(LowBatteryCombo, snapshot.LowBatteryPercent, Loc.Percent);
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
            _stages[i].Label = Loc.F("Stage", i + 1);
            _stages[i].CanRemove = _stages.Count > 1;
            _stages[i].Brush = StageColors.Brush(i + 1);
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
                problem = Loc.F("StageInvalid", i + 1);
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
            problem = Loc.T("KeepOneStage");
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
            ShowMessage(Loc.T("StagesSaved"), MessageKind.Success);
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
            await ApplyAsync(() => _service.SetPollingRateAsync(choice.Value), Loc.F("PollingSet", choice.Label));
        }
    }

    private async void SleepCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && SleepCombo.SelectedItem is Choice<int> choice && choice.Value != _service.Snapshot?.SleepSeconds)
        {
            await ApplyAsync(() => _service.SetSleepSecondsAsync(choice.Value), Loc.F("SleepSet", choice.Label));
        }
    }

    private async void LowBatteryCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && LowBatteryCombo.SelectedItem is Choice<int> choice && choice.Value != _service.Snapshot?.LowBatteryPercent)
        {
            await ApplyAsync(() => _service.SetLowBatteryPercentAsync(choice.Value), Loc.F("LowBatterySet", choice.Label));
        }
    }

    private async void ChemistryCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && ChemistryCombo.SelectedItem is Choice<BatteryChemistry> choice && choice.Value != _service.Snapshot?.Chemistry)
        {
            await ApplyAsync(() => _service.SetChemistryAsync(choice.Value), Loc.F("BatteryTypeSet", choice.Label));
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

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || LanguageCombo.SelectedItem is not Choice<AppLanguage> choice || choice.Value == _service.Settings.Language)
        {
            return;
        }
        _service.Settings.Language = choice.Value;
        _service.Settings.Save();
        // Rebuilds this window's drop-downs (and this one) through OnLanguageChanged.
        Dispatcher.BeginInvoke(() => Loc.Apply(choice.Value));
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
            ShowMessage(Loc.T("NoEventsYet"), MessageKind.Warning);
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
            ShowMessage(Loc.F("StartupFailed", ex.Message), MessageKind.Error);
            StartupCheck.IsChecked = StartupRegistration.IsEnabled;
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAllAsync();

    // ---- helpers ---------------------------------------------------------------

    /// <summary>
    /// While a drop-down is closed, the wheel scrolls the page instead of changing the
    /// selection. Once it's open, the wheel scrolls its list as usual.
    /// </summary>
    private static void ClosedComboBox_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (sender is not ComboBox { IsDropDownOpen: false } combo)
        {
            return;
        }

        e.Handled = true;
        DependencyObject? parent = combo;
        while (parent is not null and not ScrollViewer)
        {
            parent = System.Windows.Media.VisualTreeHelper.GetParent(parent);
        }
        (parent as ScrollViewer)?.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = MouseWheelEvent,
            Source = combo,
        });
    }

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
