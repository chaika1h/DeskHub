using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DeskHub.Core.Samsung;
using DeskHub.Services;

namespace DeskHub.Pages;

public partial class BudsPageView : UserControl
{
    private readonly DispatcherTimer _balanceDebounce;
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

        PageUiHelpers.IgnoreMouseWheelWhenClosed(
            BudsEqCombo, BudsTouchHoldLeftCombo, BudsTouchHoldRightCombo, BudsNoiseCycleLeftCombo, BudsNoiseCycleRightCombo);

        _balanceDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
        _balanceDebounce.Tick += async (_, _) =>
        {
            _balanceDebounce.Stop();
            if (_device?.Buds is not { } svc) return;
            var val = Math.Clamp((int)Math.Round(BudsBalanceSlider.Value), BudsConstants.MinAudioBalance, BudsConstants.MaxAudioBalance);
            if (!await svc.SetAudioBalanceAsync(val))
                _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
        };
    }

    internal void Initialize(AppSettings settings, IPageHost host)
    {
        _settings = settings;
        _host = host;
    }

    internal void StopTimers() => _balanceDebounce.Stop();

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

            BudsTouchHoldLeftCombo.ItemsSource = new List<Choice<BudsTouchHoldAction>>
            {
                new(BudsTouchHoldAction.NoiseControl, Loc.T("TouchHoldNoise")),
                new(BudsTouchHoldAction.Volume, Loc.T("TouchHoldVolumeDown")),
                new(BudsTouchHoldAction.VoiceAssistant, Loc.T("TouchHoldVoice")),
                new(BudsTouchHoldAction.Spotify, Loc.T("TouchHoldSpotify")),
            };

            BudsTouchHoldRightCombo.ItemsSource = new List<Choice<BudsTouchHoldAction>>
            {
                new(BudsTouchHoldAction.NoiseControl, Loc.T("TouchHoldNoise")),
                new(BudsTouchHoldAction.Volume, Loc.T("TouchHoldVolumeUp")),
                new(BudsTouchHoldAction.VoiceAssistant, Loc.T("TouchHoldVoice")),
                new(BudsTouchHoldAction.Spotify, Loc.T("TouchHoldSpotify")),
            };

            List<Choice<BudsNoiseCycle>> NoiseCycleChoices() =>
            [
                new(BudsNoiseCycle.AncAmbient, $"{Loc.T("AncShort")} ↔ {Loc.T("AncAmbient")}"),
                new(BudsNoiseCycle.AncOff, $"{Loc.T("AncShort")} ↔ {Loc.T("AncOff")}"),
                new(BudsNoiseCycle.AmbientOff, $"{Loc.T("AncAmbient")} ↔ {Loc.T("AncOff")}"),
            ];
            BudsNoiseCycleLeftCombo.ItemsSource = NoiseCycleChoices();
            BudsNoiseCycleRightCombo.ItemsSource = NoiseCycleChoices();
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
        var fwSuffix = connected && !string.IsNullOrEmpty(s.FirmwareVersion) ? $" · v{s.FirmwareVersion}" : string.Empty;
        BudsStatusText.Text = svc.StatusText + fwSuffix;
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

        BudsCaseBattery.Text = caseBat is { } cb ? Loc.Percent(cb) : "—";
        BudsCaseStatus.Text = connected && s.IsCaseCharging ? Loc.T("Charging") : " ";
        PageUiHelpers.AnimateBar(BudsCaseBar, caseBat ?? 0);
        PageUiHelpers.SetBarBrush(BudsCaseBar, caseBat, warnAt, caseActive);

        var isBuds2 = svc.IsBuds2;
        var buds2Vis = isBuds2 ? Visibility.Visible : Visibility.Collapsed;
        if (!isBuds2)
        {
            _balanceDebounce.Stop();
        }
        BudsExtraAmbientDivider.Visibility = buds2Vis;
        BudsExtraAmbientRow.Visibility = buds2Vis;
        BudsOneEarbudDivider.Visibility = buds2Vis;
        BudsOneEarbudRow.Visibility = buds2Vis;
        BudsBalanceDivider.Visibility = buds2Vis;
        BudsBalanceSection.Visibility = buds2Vis;
        BudsTouchHoldLeftDivider.Visibility = buds2Vis;
        BudsTouchHoldLeftRow.Visibility = buds2Vis;
        BudsTouchHoldRightDivider.Visibility = buds2Vis;
        BudsTouchHoldRightRow.Visibility = buds2Vis;
        BudsEdgeTapDivider.Visibility = buds2Vis;
        BudsEdgeTapRow.Visibility = buds2Vis;

        _updating = true;
        try
        {
            BudsNoiseAncPill.IsChecked = s.NoiseMode == BudsNoiseMode.Anc;
            BudsNoiseOffPill.IsChecked = s.NoiseMode == BudsNoiseMode.Off;
            BudsNoiseAmbientPill.IsChecked = s.NoiseMode == BudsNoiseMode.Ambient;

            PageUiHelpers.SetPanelRevealed(BudsAmbientVolPanel, connected && s.NoiseMode == BudsNoiseMode.Ambient);
            BudsAmbientVolSlider.Value = s.AmbientVolume;
            UpdateAmbientTicks(s.AmbientVolume);
            BudsExtraAmbientCheck.IsChecked = s.ExtraHighAmbient;
            BudsOneEarbudCheck.IsChecked = s.NoiseControlsWithOneEarbud;

            PageUiHelpers.SelectEnum(BudsEqCombo, (BudsEqPreset?)s.EqPreset);
            BudsBalanceSlider.Value = s.AudioBalance;
            UpdateBalanceBadge(s.AudioBalance);
            if (!isBuds2)
            {
                BudsBalanceResetBtn.Visibility = Visibility.Collapsed;
            }
            BudsGamingCheck.IsChecked = s.GamingMode;

            BudsTouchLockCheck.IsChecked = s.Touch.Locked;
            PageUiHelpers.SelectEnum(BudsTouchHoldLeftCombo, (BudsTouchHoldAction?)s.TouchHoldLeft);
            PageUiHelpers.SelectEnum(BudsTouchHoldRightCombo, (BudsTouchHoldAction?)s.TouchHoldRight);
            BudsTouchHoldLeftCombo.IsEnabled = !s.Touch.Locked;
            BudsTouchHoldRightCombo.IsEnabled = !s.Touch.Locked;

            // "Switch noise controls" only matters on a side whose touch-and-hold action is Noise controls.
            BudsNoiseCycleLeftRow.Visibility = isBuds2 && s.TouchHoldLeft == BudsTouchHoldAction.NoiseControl
                ? Visibility.Visible : Visibility.Collapsed;
            BudsNoiseCycleRightRow.Visibility = isBuds2 && s.TouchHoldRight == BudsTouchHoldAction.NoiseControl
                ? Visibility.Visible : Visibility.Collapsed;
            PageUiHelpers.SelectEnum(BudsNoiseCycleLeftCombo, s.TouchNoiseCycleLeft);
            PageUiHelpers.SelectEnum(BudsNoiseCycleRightCombo, s.TouchNoiseCycleRight);
            BudsNoiseCycleLeftCombo.IsEnabled = !s.Touch.Locked;
            BudsNoiseCycleRightCombo.IsEnabled = !s.Touch.Locked;
            BudsEdgeTapCheck.IsChecked = s.OutsideDoubleTap;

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

    private void UpdateBalanceBadge(int balance)
    {
        if (BudsBalanceBadge is null || BudsBalanceResetBtn is null) return;
        var offset = balance - BudsConstants.CenterAudioBalance;
        BudsBalanceBadge.Text = offset == 0
            ? Loc.T("BalanceCenter")
            : offset < 0
                ? $"L {-offset}"
                : $"R {offset}";
        BudsBalanceResetBtn.Visibility = offset != 0 ? Visibility.Visible : Visibility.Collapsed;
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

    private async void BudsExtraAmbient_Click(object sender, RoutedEventArgs e)
    {
        if (_device?.Buds is { } svc && !await svc.SetExtraHighAmbientAsync(BudsExtraAmbientCheck.IsChecked == true))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void BudsOneEarbud_Click(object sender, RoutedEventArgs e)
    {
        if (_device?.Buds is { } svc && !await svc.SetAncWithOneEarbudAsync(BudsOneEarbudCheck.IsChecked == true))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void BudsEqCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && _device?.Buds is { } svc && BudsEqCombo.SelectedItem is Choice<BudsEqPreset> choice && choice.Value != svc.State.EqPreset)
        {
            if (!await svc.SetEqPresetAsync(choice.Value))
                _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
        }
    }

    private void BudsBalanceSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        var val = Math.Clamp((int)Math.Round(e.NewValue), BudsConstants.MinAudioBalance, BudsConstants.MaxAudioBalance);
        UpdateBalanceBadge(val);
        if (_updating) return;
        _balanceDebounce.Stop();
        _balanceDebounce.Start();
    }

    private async void BudsBalanceReset_Click(object sender, RoutedEventArgs e)
    {
        _balanceDebounce.Stop();
        _updating = true;
        try
        {
            BudsBalanceSlider.Value = BudsConstants.CenterAudioBalance;
            UpdateBalanceBadge(BudsConstants.CenterAudioBalance);
        }
        finally
        {
            _updating = false;
        }

        if (_device?.Buds is { } svc && !await svc.SetAudioBalanceAsync(BudsConstants.CenterAudioBalance))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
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

    private async void BudsTouchHoldCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || _device?.Buds is not { } svc) return;
        if (BudsTouchHoldLeftCombo.SelectedItem is not Choice<BudsTouchHoldAction> left ||
            BudsTouchHoldRightCombo.SelectedItem is not Choice<BudsTouchHoldAction> right)
        {
            return;
        }

        if (left.Value == svc.State.TouchHoldLeft && right.Value == svc.State.TouchHoldRight)
        {
            return;
        }

        if (!await svc.SetTouchHoldOptionsAsync(left.Value, right.Value))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void BudsNoiseCycleCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || _device?.Buds is not { } svc) return;
        var changed = ReferenceEquals(sender, BudsNoiseCycleLeftCombo) ? BudsNoiseCycleLeftCombo : BudsNoiseCycleRightCombo;
        if (changed.SelectedItem is not Choice<BudsNoiseCycle> picked) return;

        var s = svc.State;
        var left = (BudsNoiseCycleLeftCombo.SelectedItem as Choice<BudsNoiseCycle>)?.Value ?? s.TouchNoiseCycleLeft ?? picked.Value;
        var right = (BudsNoiseCycleRightCombo.SelectedItem as Choice<BudsNoiseCycle>)?.Value ?? s.TouchNoiseCycleRight ?? picked.Value;
        if (!BudsProtocol.SupportsDualSideNoiseCycle(s.Revision))
        {
            // Older firmware keeps one shared setting, so the edited side applies to both.
            left = right = picked.Value;
        }
        if (left == s.TouchNoiseCycleLeft && right == s.TouchNoiseCycleRight) return;

        if (!await svc.SetTouchHoldNoiseCycleAsync(left, right))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void BudsEdgeTap_Click(object sender, RoutedEventArgs e)
    {
        if (_device?.Buds is { } svc && !await svc.SetOutsideDoubleTapAsync(BudsEdgeTapCheck.IsChecked == true))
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
