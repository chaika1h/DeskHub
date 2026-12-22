using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DeskHub.Core.Logitech;
using DeskHub.Services;

namespace DeskHub.Pages;

public partial class LogitechPageView : UserControl
{
    private AppSettings? _settings;
    private IPageHost? _host;
    private DeskDevice? _device;
    private string? _loadedDeviceId;
    private bool _updating;

    public LogitechPageView()
    {
        InitializeComponent();
        PageUiHelpers.IgnoreMouseWheelWhenClosed(LogiPollingCombo, LogiLowBatteryCombo);
    }

    internal void Initialize(AppSettings settings, IPageHost host)
    {
        _settings = settings;
        _host = host;
    }

    internal void UpdateView(DeskDevice dev)
    {
        _device = dev;
        var svc = dev.Logitech;
        if (svc is null || _settings is null) return;

        var connected = svc.Connected;
        var snap = svc.Snapshot;

        LogiHeaderName.Text = dev.DisplayName;
        LogiStatusText.Text = connected ? Loc.T("Connected") : svc.Status;
        LogiConnectionInfoText.Text = dev.Config.HidppDeviceIndex == HidppReport.DirectDeviceIndex
            ? Loc.T("LogitechWired")
            : Loc.F("LogitechSlot", dev.Config.HidppDeviceIndex);
        PageUiHelpers.ApplyHeaderArt(LogiHeaderImage, dev, connected, LogiHeaderFallback);

        // Wired-only mice (e.g. G102 / G203) have no battery: hide the meter and the low-battery alert.
        var batteryVis = dev.Battery is not null ? Visibility.Visible : Visibility.Collapsed;
        LogiBatteryPanel.Visibility = batteryVis;
        LogiLowBatteryDivider.Visibility = batteryVis;
        LogiLowBatteryRow.Visibility = batteryVis;

        var bat = dev.SummaryBatteryPercent;
        LogiBatteryText.Text = bat is { } p ? Loc.Percent(p) : "—";
        LogiBatteryText.Opacity = bat is not null ? (connected ? 1.0 : 0.55) : 0.45;
        LogiChargingText.Visibility = connected && svc.IsCharging ? Visibility.Visible : Visibility.Collapsed;
        PageUiHelpers.AnimateBar(LogiBatteryBar, bat ?? 0);
        PageUiHelpers.SetBarBrush(LogiBatteryBar, bat, _settings.LogitechLowBatteryPercent, connected);

        LogiOfflineHint.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        LogiOnboardNote.Visibility = connected && snap?.IsOnboardMode == true ? Visibility.Visible : Visibility.Collapsed;
        LogiControlsPanel.IsEnabled = connected;

        var curDpi = snap?.CurrentDpi;
        LogiCurrentDpiText.Text = curDpi is { } d ? $"{d} DPI" : "— DPI";

        // Rebuild clickable DPI stage pills
        LogiStagePillsPanel.Children.Clear();
        var stages = svc.DpiStages;
        var activeStage = svc.ActiveStageIndex;
        for (var i = 0; i < stages.Count; i++)
        {
            var stageIdx = i + 1;
            var dpiVal = stages[i];
            var isActive = stageIdx == activeStage;

            var pill = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 0, 6, 6),
                Cursor = Cursors.Hand,
                BorderThickness = new Thickness(1),
            };
            var lbl = new TextBlock
            {
                Text = $"{dpiVal}",
                FontSize = 12.5,
                FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal,
            };
            if (isActive)
            {
                pill.SetResourceReference(Border.BackgroundProperty, "AccentFillColorDefaultBrush");
                pill.SetResourceReference(Border.BorderBrushProperty, "AccentFillColorDefaultBrush");
                lbl.SetResourceReference(TextBlock.ForegroundProperty, "TextOnAccentFillColorPrimaryBrush");
            }
            else
            {
                pill.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
                pill.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
                lbl.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            }
            pill.MouseLeftButtonUp += async (_, e) =>
            {
                e.Handled = true;
                if (!await svc.SelectStageAsync(stageIdx, showOsd: false))
                {
                    _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
                }
            };
            pill.Child = lbl;
            LogiStagePillsPanel.Children.Add(pill);
        }

        if (!string.Equals(_loadedDeviceId, dev.Id, StringComparison.Ordinal) || !LogiStagesEditBox.IsFocused)
        {
            _loadedDeviceId = dev.Id;
            LogiStagesEditBox.Text = string.Join(", ", stages);
        }

        _updating = true;
        try
        {
            var supportedRates = snap?.SupportedPollingRatesHz is { Count: > 0 } rates
                ? rates
                : new[] { 125, 250, 500, 1000 };
            var rateChoices = supportedRates.Select(hz => new Choice<int>(hz, $"{hz} Hz")).ToList();
            LogiPollingCombo.ItemsSource = rateChoices;
            LogiPollingCombo.SelectedItem = rateChoices.FirstOrDefault(c => c.Value == snap?.PollingRateHz);
            LogiPollingRow.Visibility = snap is null || snap.SupportedPollingRatesHz.Count > 0 || snap.PollingRateHz is not null
                ? Visibility.Visible : Visibility.Collapsed;

            var lowChoices = PageUiHelpers.LowBatteryLevels.Select(p => new Choice<int>(p, Loc.Percent(p))).ToList();
            LogiLowBatteryCombo.ItemsSource = lowChoices;
            LogiLowBatteryCombo.SelectedItem = lowChoices.FirstOrDefault(c => c.Value == _settings.LogitechLowBatteryPercent)
                ?? lowChoices[2];
        }
        finally
        {
            _updating = false;
        }
    }

    private async void RefreshLogitech_Click(object sender, RoutedEventArgs e)
    {
        if (_device?.Logitech is { } svc)
        {
            await svc.RefreshAllAsync();
        }
    }

    private void LogiSaveStages_Click(object sender, RoutedEventArgs e)
    {
        if (_device?.Logitech is not { } svc) return;

        var parsed = LogiStagesEditBox.Text
            .Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(s => int.TryParse(s.Trim(), out var v) ? v : 0)
            .Where(v => v >= 50)
            .Take(5)
            .ToList();

        if (parsed.Count == 0)
        {
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Warning);
            return;
        }

        svc.SaveDpiStages(parsed);
        _host?.ShowBannerMessage(Loc.T("ProfileSaved"), PageMessageKind.Success);
    }

    private async void LogiPollingCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || _device?.Logitech is not { } svc ||
            LogiPollingCombo.SelectedItem is not Choice<int> choice)
        {
            return;
        }
        if (!await svc.SetPollingRateAsync(choice.Value))
        {
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
        }
    }

    private void LogiLowBatteryCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || _settings is null || LogiLowBatteryCombo.SelectedItem is not Choice<int> choice) return;
        _settings.LogitechLowBatteryPercent = choice.Value;
        _settings.Save();
        _ = ((App)Application.Current).ApplySettingsAsync();
        _host?.RefreshAllViews();
    }

    private void CustomizeDevice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button anchor)
        {
            _host?.OpenCustomizeDeviceMenu(anchor);
        }
    }
}
