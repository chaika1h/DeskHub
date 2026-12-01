using System.Windows;
using System.Windows.Controls;
using DeskHub.Core.Samsung;
using DeskHub.Services;

namespace DeskHub.Pages;

public partial class BudsPageView : UserControl
{
    private AppSettings? _settings;
    private IPageHost? _host;
    private DeskDevice? _device;
    private bool _updating;

    public BudsPageView()
    {
        _updating = true;
        try
        {
            InitializeComponent();
        }
        finally
        {
            _updating = false;
        }

        PageUiHelpers.IgnoreMouseWheelWhenClosed(BudsEqCombo);
    }

    internal void Initialize(AppSettings settings, IPageHost host)
    {
        _settings = settings;
        _host = host;
    }

    internal void PopulateChoices()
    {
        _updating = true;
        try
        {
            BudsEqCombo.ItemsSource = new List<Choice<BudsEqPreset>>
            {
                new(BudsEqPreset.Normal, Loc.T("EqNormal")),
                new(BudsEqPreset.BassBoost, Loc.T("EqBassBoost")),
                new(BudsEqPreset.Soft, Loc.T("EqSoft")),
                new(BudsEqPreset.Dynamic, Loc.T("EqDynamic")),
                new(BudsEqPreset.Clear, Loc.T("EqClear")),
                new(BudsEqPreset.TrebleBoost, Loc.T("EqTrebleBoost")),
            };
        }
        finally
        {
            _updating = false;
        }
    }

    internal void UpdateView(DeskDevice dev)
    {
        _device = dev;
        var svc = dev.Buds;
        if (svc is null) return;

        var connected = svc.Connected;
        var s = svc.State;
        var warnAt = _settings?.AudioLowBatteryPercent ?? 20;

        BudsHeaderName.Text = dev.DisplayName;
        PageUiHelpers.ApplyHeaderArt(BudsHeaderImage, dev, connected);
        BudsStatusText.Text = svc.StatusText;
        BudsDisconnectButton.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        BudsConnectButton.Visibility = !connected && dev.Config.BluetoothAddress != 0 ? Visibility.Visible : Visibility.Collapsed;
        BudsOfflineHint.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        BudsControlsPanel.IsEnabled = connected;

        var leftBat = connected ? s.BatteryLeft : null;
        var rightBat = connected ? s.BatteryRight : null;
        var caseBat = connected ? s.BatteryCase : null;
        var leftActive = connected && s.PlacementLeft != BudsPlacement.Disconnected;
        var rightActive = connected && s.PlacementRight != BudsPlacement.Disconnected;
        var caseActive = connected && caseBat is not null;

        var leftArtKey = dev.SamsungSpec?.LeftArtKey ?? "buds2_left";
        var rightArtKey = dev.SamsungSpec?.RightArtKey ?? "buds2_right";

        PageUiHelpers.ApplyBuiltInArt(BudsLeftImage, leftArtKey, leftActive, offlineOpacity: 0.36);
        BudsLeftBattery.Text = leftBat is { } lb ? Loc.Percent(lb) : "—";
        BudsLeftPlacement.Text = connected ? Loc.BudsPlacementName(s.PlacementLeft) : "—";
        PageUiHelpers.AnimateBar(BudsLeftBar, leftBat ?? 0);
        PageUiHelpers.SetBarBrush(BudsLeftBar, leftBat, warnAt, leftActive);

        PageUiHelpers.ApplyBuiltInArt(BudsRightImage, rightArtKey, rightActive, offlineOpacity: 0.36);
        BudsRightBattery.Text = rightBat is { } rb ? Loc.Percent(rb) : "—";
        BudsRightPlacement.Text = connected ? Loc.BudsPlacementName(s.PlacementRight) : "—";
        PageUiHelpers.AnimateBar(BudsRightBar, rightBat ?? 0);
        PageUiHelpers.SetBarBrush(BudsRightBar, rightBat, warnAt, rightActive);

        PageUiHelpers.ApplyBuiltInArt(BudsCaseImage, "buds2_case", caseActive, offlineOpacity: 0.40);
        BudsCaseBattery.Text = caseBat is { } cb ? Loc.Percent(cb) : "—";
        BudsCaseStatus.Text = connected && s.IsCaseCharging ? Loc.T("Charging") : " ";
        PageUiHelpers.AnimateBar(BudsCaseBar, caseBat ?? 0);
        PageUiHelpers.SetBarBrush(BudsCaseBar, caseBat, warnAt, caseActive);

        _updating = true;
        try
        {
            BudsNoiseAncPill.IsChecked = s.NoiseMode == BudsNoiseMode.Anc;
            BudsNoiseOffPill.IsChecked = s.NoiseMode == BudsNoiseMode.Off;
            BudsNoiseAmbientPill.IsChecked = s.NoiseMode == BudsNoiseMode.Ambient;

            PageUiHelpers.SetPanelRevealed(BudsAmbientVolPanel, connected && s.NoiseMode == BudsNoiseMode.Ambient);
            BudsAmbientVolSlider.Value = s.AmbientVolume;
            UpdateAmbientTicks(s.AmbientVolume);

            PageUiHelpers.SelectEnum(BudsEqCombo, (BudsEqPreset?)s.EqPreset);
            BudsGamingCheck.IsChecked = s.GamingMode;
            BudsTouchLockCheck.IsChecked = s.Touch.Locked;
            BudsSeamlessCheck.IsChecked = s.SeamlessConnection;
            BudsFindButton.Content = Loc.T(s.FindMyEarbudsActive ? "StopBeep" : "StartBeep");
        }
        finally
        {
            _updating = false;
        }
    }

    private void UpdateAmbientTicks(int level)
    {
        var key = level switch
        {
            0 => "LevelLow",
            2 => "LevelHigh",
            _ => "LevelMedium",
        };
        BudsAmbientVolBadge.Text = Loc.T(key);

        TextBlock[] ticks = [BudsTickLow, BudsTickMed, BudsTickHigh];
        for (var i = 0; i < ticks.Length; i++)
        {
            ticks[i].FontWeight = i == level ? FontWeights.SemiBold : FontWeights.Normal;
            ticks[i].SetResourceReference(TextBlock.ForegroundProperty,
                i == level ? "AccentTextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
        }
    }

    private async void RefreshBuds_Click(object sender, RoutedEventArgs e)
    {
        if (_device?.Buds is { } svc) await svc.RefreshAsync();
    }

    private async void BudsDisconnect_Click(object sender, RoutedEventArgs e)
    {
        if (_device?.Buds is not { } svc) return;
        var ok = await svc.DisconnectAsync();
        _host?.ShowBannerMessage(Loc.T(ok ? "DisconnectedToast" : "DisconnectFailed"),
            ok ? PageMessageKind.Info : PageMessageKind.Warning);
    }

    private async void BudsNoisePill_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || _device?.Buds is not { } svc) return;
        var mode = ReferenceEquals(sender, BudsNoiseAncPill) ? BudsNoiseMode.Anc
            : ReferenceEquals(sender, BudsNoiseAmbientPill) ? BudsNoiseMode.Ambient
            : BudsNoiseMode.Off;

        if (!await svc.SetNoiseModeAsync(mode))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void BudsAmbientVolSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        var level = Math.Clamp((int)Math.Round(e.NewValue), 0, 2);
        UpdateAmbientTicks(level);
        if (_updating || _device?.Buds is not { } svc) return;

        if (level != svc.State.AmbientVolume)
        {
            if (!await svc.SetAmbientVolumeAsync(level))
                _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
        }
    }

    private async void BudsEqCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && _device?.Buds is { } svc && BudsEqCombo.SelectedItem is Choice<BudsEqPreset> choice && choice.Value != svc.State.EqPreset)
        {
            if (!await svc.SetEqPresetAsync(choice.Value))
                _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
        }
    }

    private async void BudsGaming_Click(object sender, RoutedEventArgs e)
    {
        if (_device?.Buds is { } svc && !await svc.SetGamingModeAsync(BudsGamingCheck.IsChecked == true))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void BudsTouchLock_Click(object sender, RoutedEventArgs e)
    {
        if (_device?.Buds is { } svc && !await svc.SetTouchpadLockAsync(BudsTouchLockCheck.IsChecked == true))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void BudsSeamless_Click(object sender, RoutedEventArgs e)
    {
        if (_device?.Buds is { } svc && !await svc.SetSeamlessConnectionAsync(BudsSeamlessCheck.IsChecked == true))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void BudsFind_Click(object sender, RoutedEventArgs e)
    {
        if (_device?.Buds is not { } svc) return;
        var start = !svc.State.FindMyEarbudsActive;
        if (!await svc.SetFindMyEarbudsAsync(start))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void ConnectActiveDevice_Click(object sender, RoutedEventArgs e)
    {
        if (_host is not null && sender is Button btn)
        {
            await _host.ConnectActiveDeviceAsync(btn);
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
