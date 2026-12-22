using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using DeskHub.Core.Razer;
using DeskHub.Services;

namespace DeskHub.Pages;

public partial class ViperPageView : UserControl
{
    private static readonly int[] SleepMinutes = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];

    private readonly ObservableCollection<StageRow> _stages = [];
    private IPageHost? _host;
    private DeskDevice? _device;
    private DpiStages? _deviceStages;
    private bool _updating;
    private bool _busy;

    public ViperPageView()
    {
        InitializeComponent();
        StagesList.ItemsSource = _stages;
        _stages.CollectionChanged += (_, _) => OnStagesEdited();
        PageUiHelpers.IgnoreMouseWheelWhenClosed(PollingCombo, ChemistryCombo, SleepCombo, LowBatteryCombo);
    }

    internal void Initialize(IPageHost host)
    {
        _host = host;
    }

    internal void ResetLoadedDevice()
    {
        _deviceStages = null;
    }

    internal void PopulateChoices()
    {
        _updating = true;
        try
        {
            PollingCombo.ItemsSource = ViperCommands.SupportedPollingRates.Select(hz => new Choice<int>(hz, $"{hz} Hz")).ToList();
            SleepCombo.ItemsSource = SleepMinutes.Select(m => new Choice<int>(m * 60, Loc.Minutes(m))).ToList();
            LowBatteryCombo.ItemsSource = PageUiHelpers.LowBatteryLevels.Select(p => new Choice<int>(p, Loc.Percent(p))).ToList();
            ChemistryCombo.ItemsSource = new List<Choice<BatteryChemistry>>
            {
                new(BatteryChemistry.Alkaline, Loc.T("Alkaline")),
                new(BatteryChemistry.RechargeableNiMh, Loc.T("Rechargeable")),
                new(BatteryChemistry.Lithium, Loc.T("Lithium")),
            };
        }
        finally
        {
            _updating = false;
        }
    }

    internal async Task RefreshAsync(DeskDevice dev)
    {
        _device = dev;
        var mouse = dev.Mouse;
        if (_busy || mouse is null) return;

        SetBusy(true);
        StatusText.Text = Loc.T("Reading");
        var snapshot = await mouse.RefreshAllAsync();
        SetBusy(false);

        if (!string.Equals(_host?.ActiveDeviceId, dev.Id, StringComparison.Ordinal)) return;

        if (snapshot is null)
        {
            _host?.ShowBannerMessage(mouse.StatusDetail ?? mouse.Status, PageMessageKind.Warning, autoHide: false);
        }
        else
        {
            if (snapshot.Errors.Count > 0)
                _host?.ShowBannerMessage(Loc.T("SomeUnreadable"), PageMessageKind.Warning, autoHide: false);
            else
                _host?.ClearWarningBanner();
            ShowMouseSnapshot(snapshot, replaceStages: !StagesDirty());
        }
        UpdateHeaderAndBattery(dev);
        _host?.RefreshDeviceTiles();
    }

    internal void UpdateView(DeskDevice dev, bool replaceStages)
    {
        _device = dev;
        if (!_busy && dev.Mouse?.Snapshot is not null)
        {
            ShowMouseSnapshot(dev.Mouse.Snapshot, replaceStages);
        }
        UpdateHeaderAndBattery(dev);
    }

    internal void UpdateFromLiveEvent(DeskDevice dev)
    {
        UpdateView(dev, replaceStages: !_busy && !StagesDirty());
    }

    internal void Renumber()
    {
        for (var i = 0; i < _stages.Count; i++)
        {
            _stages[i].Number = i + 1;
            _stages[i].Label = Loc.F("Stage", i + 1);
            _stages[i].CanRemove = _stages.Count > 1;
            _stages[i].Brush = UiResources.Brush(StageColors.For(i + 1));
        }
        AddStageButton.IsEnabled = _stages.Count < ViperCommands.MaxStages;
    }

    private void UpdateHeaderAndBattery(DeskDevice dev)
    {
        var mouse = dev.Mouse;
        if (mouse is null) return;

        ViperHeaderName.Text = dev.DisplayName;
        StatusText.Text = mouse.Connected ? Loc.T("Connected") : mouse.Status;
        PageUiHelpers.ApplyHeaderArt(ViperHeaderImage, dev, mouse.Connected, ViperHeaderFallback);
        ViperSettingsPanel.IsEnabled = mouse.Connected && mouse.Snapshot is not null && !_busy;

        var showChem = dev.RazerSpec?.SupportsChemistry ?? true;
        ChemistryDivider.Visibility = showChem ? Visibility.Visible : Visibility.Collapsed;
        ChemistryRow.Visibility = showChem ? Visibility.Visible : Visibility.Collapsed;

        var battery = mouse.Battery;
        var live = mouse.Connected && battery is not null;
        BatteryText.Text = battery?.ToString() ?? "—";
        BatteryUnit.Visibility = battery is null || Loc.IsTurkish ? Visibility.Collapsed : Visibility.Visible;
        BatteryPrefix.Visibility = battery is not null && Loc.IsTurkish ? Visibility.Visible : Visibility.Collapsed;
        PageUiHelpers.AnimateBar(BatteryBar, battery ?? 0);
        BatteryText.Opacity = live ? 1.0 : 0.5;
        PageUiHelpers.SetBarBrush(BatteryBar, battery, mouse.Snapshot?.LowBatteryPercent ?? 10, live);
    }

    private void ShowMouseSnapshot(MouseSnapshot? snapshot, bool replaceStages)
    {
        _updating = true;
        try
        {
            if (snapshot is null) return;

            SelectInt(PollingCombo, snapshot.PollingRateHz, hz => $"{hz} Hz");
            SelectInt(SleepCombo, snapshot.SleepSeconds, s => Loc.Minutes(s / 60));
            SelectInt(LowBatteryCombo, snapshot.LowBatteryPercent, Loc.Percent);
            if (snapshot.Chemistry is { } chemistry)
            {
                ChemistryCombo.SelectedItem = ((IEnumerable<Choice<BatteryChemistry>>)ChemistryCombo.ItemsSource)
                    .First(c => c.Value == chemistry);
            }
            else
            {
                ChemistryCombo.SelectedItem = null;
            }

            CurrentDpiText.Text = snapshot.CurrentDpi is { } dpi ? $"{StageRow.Format(dpi)} DPI" : "—";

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
        OnStagesEdited();
    }

    private static void SelectInt(ComboBox combo, int? value, Func<int, string> label)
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
            match = new Choice<int>(value.Value, label(value.Value));
            items.Add(match);
            items.Sort((a, b) => a.Value.CompareTo(b.Value));
            combo.ItemsSource = null;
            combo.ItemsSource = items;
        }
        combo.SelectedItem = match;
    }

    private void LoadStages(DpiStages stages)
    {
        foreach (var row in _stages) row.PropertyChanged -= Row_PropertyChanged;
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
        if (e.PropertyName is nameof(StageRow.Text) or nameof(StageRow.IsActive)) OnStagesEdited();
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
            if (_stages[i].IsActive) active = i + 1;
        }
        if (list.Count == 0)
        {
            problem = Loc.T("KeepOneStage");
            return null;
        }
        return new DpiStages(active == 0 ? 1 : active, list);
    }

    private bool StagesDirty()
    {
        if (_deviceStages is null) return false;
        var built = BuildStages(out var problem);
        return problem is not null || !built!.SameAs(_deviceStages);
    }

    private void OnStagesEdited()
    {
        if (_updating) return;
        var dirty = StagesDirty();
        ApplyStagesButton.IsEnabled = dirty;
        RevertStagesButton.IsEnabled = dirty;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        RefreshButton.IsEnabled = !busy;
        var mouse = _device?.Mouse;
        ViperSettingsPanel.IsEnabled = !busy && mouse is { Connected: true, Snapshot: not null };
    }

    private void AddStage_Click(object sender, RoutedEventArgs e)
    {
        if (_stages.Count >= ViperCommands.MaxStages) return;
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
            if (wasActive) _stages[0].IsActive = true;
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
        if (_device is not { Mouse: { } mouse } dev) return;
        var stages = BuildStages(out var problem);
        if (stages is null)
        {
            _host?.ShowBannerMessage(problem!, PageMessageKind.Error);
            return;
        }

        SetBusy(true);
        var error = await mouse.SetDpiStagesAsync(stages);
        SetBusy(false);

        if (error is null)
        {
            ShowMouseSnapshot(mouse.Snapshot, replaceStages: true);
            _host?.ShowBannerMessage(Loc.T("StagesSaved"), PageMessageKind.Success);
        }
        else
        {
            _host?.ShowBannerMessage(error, PageMessageKind.Error, autoHide: false);
        }
        UpdateHeaderAndBattery(dev);
        _host?.RefreshDeviceTiles();
    }

    private async void PollingCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && _device?.Mouse is { } mouse && PollingCombo.SelectedItem is Choice<int> choice && choice.Value != mouse.Snapshot?.PollingRateHz)
            await ApplyMouseAsync(() => mouse.SetPollingRateAsync(choice.Value), Loc.F("PollingSet", choice.Label));
    }

    private async void SleepCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && _device?.Mouse is { } mouse && SleepCombo.SelectedItem is Choice<int> choice && choice.Value != mouse.Snapshot?.SleepSeconds)
            await ApplyMouseAsync(() => mouse.SetSleepSecondsAsync(choice.Value), Loc.F("SleepSet", choice.Label));
    }

    private async void LowBatteryCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && _device?.Mouse is { } mouse && LowBatteryCombo.SelectedItem is Choice<int> choice && choice.Value != mouse.Snapshot?.LowBatteryPercent)
            await ApplyMouseAsync(() => mouse.SetLowBatteryPercentAsync(choice.Value), Loc.F("LowBatterySet", choice.Label));
    }

    private async void ChemistryCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && _device?.Mouse is { } mouse && ChemistryCombo.SelectedItem is Choice<BatteryChemistry> choice && choice.Value != mouse.Snapshot?.Chemistry)
            await ApplyMouseAsync(() => mouse.SetChemistryAsync(choice.Value), Loc.F("BatteryTypeSet", choice.Label));
    }

    private async Task ApplyMouseAsync(Func<Task<string?>> write, string success)
    {
        if (_device is not { Mouse: { } mouse } dev) return;

        SetBusy(true);
        var error = await write();
        SetBusy(false);
        if (error is null) _host?.ShowBannerMessage(success, PageMessageKind.Success);
        else _host?.ShowBannerMessage(error, PageMessageKind.Error, autoHide: false);
        ShowMouseSnapshot(mouse.Snapshot, replaceStages: false);
        UpdateHeaderAndBattery(dev);
        _host?.RefreshDeviceTiles();
    }

    private async void RefreshViper_Click(object sender, RoutedEventArgs e)
    {
        if (_device is not null)
        {
            await RefreshAsync(_device);
        }
    }

    private void CustomizeDevice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button anchor)
        {
            _host?.OpenCustomizeDeviceMenu(anchor);
        }
    }
}
