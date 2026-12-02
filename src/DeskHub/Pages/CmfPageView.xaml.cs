using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DeskHub.Core.Nothing;
using DeskHub.Services;

namespace DeskHub.Pages;

public partial class CmfPageView : UserControl
{
    private static readonly NothingAncMode[] StrengthOrder =
    [
        NothingAncMode.Low,
        NothingAncMode.Mid,
        NothingAncMode.High,
        NothingAncMode.Adaptive,
    ];

    private readonly DispatcherTimer _customEqDebounce;
    private AppSettings? _settings;
    private IPageHost? _host;
    private DeskDevice? _device;
    private NothingAncMode _lastAncStrength = NothingAncMode.Adaptive;
    private bool _updating;

    public CmfPageView()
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

        PageUiHelpers.IgnoreMouseWheelWhenClosed(CmfEqCombo);

        _customEqDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
        _customEqDebounce.Tick += async (_, _) =>
        {
            _customEqDebounce.Stop();
            if (_device?.Nothing is not { } svc) return;
            var eq = new NothingCustomEq(
                (int)Math.Round(CmfBassSlider.Value),
                (int)Math.Round(CmfMidSlider.Value),
                (int)Math.Round(CmfTrebleSlider.Value));
            await svc.SetCustomEqAsync(eq);
        };
    }

    internal void Initialize(AppSettings settings, IPageHost host)
    {
        _settings = settings;
        _host = host;
    }

    internal void StopTimers() => _customEqDebounce.Stop();

    internal void PopulateChoices()
    {
        _updating = true;
        try
        {
            CmfEqCombo.ItemsSource = new List<Choice<NothingEqPreset>>
            {
                new(NothingEqPreset.DiracOpteo, Loc.T("EqDirac")),
                new(NothingEqPreset.Pop, Loc.T("EqPop")),
                new(NothingEqPreset.Rock, Loc.T("EqRock")),
                new(NothingEqPreset.Electronic, Loc.T("EqElectronic")),
                new(NothingEqPreset.Vocals, Loc.T("EqVocals")),
                new(NothingEqPreset.Classical, Loc.T("EqClassical")),
                new(NothingEqPreset.Custom, Loc.T("EqCustom")),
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
        var svc = dev.Nothing;
        if (svc is null) return;

        var connected = svc.Connected;
        var s = svc.State;

        CmfHeaderName.Text = dev.DisplayName;
        PageUiHelpers.ApplyHeaderArt(CmfHeaderImage, dev, connected, CmfHeaderFallback);
        var fwSuffix = connected && !string.IsNullOrEmpty(s.FirmwareVersion) ? $" · v{s.FirmwareVersion}" : string.Empty;
        CmfStatusText.Text = svc.StatusText + fwSuffix;
        CmfDisconnectButton.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        CmfConnectButton.Visibility = !connected && dev.Config.BluetoothAddress != 0 ? Visibility.Visible : Visibility.Collapsed;
        CmfOfflineHint.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        CmfControlsPanel.IsEnabled = connected;

        var supportsSpatial = dev.NothingSpec?.SupportsSpatial ?? true;
        var supportsPersonal = dev.NothingSpec?.SupportsPersonalSound ?? true;
        var supportsCustomEq = dev.NothingSpec?.SupportsCustomEq ?? true;
        CmfSpatialSection.Visibility = supportsSpatial ? Visibility.Visible : Visibility.Collapsed;
        CmfPersonalRow.Visibility = supportsPersonal ? Visibility.Visible : Visibility.Collapsed;
        CmfPersonalDivider.Visibility = supportsPersonal ? Visibility.Visible : Visibility.Collapsed;

        var bat = connected ? s.BatteryPercent : null;
        CmfBatteryText.Text = bat is { } p ? Loc.Percent(p) : "—";
        CmfBatteryText.Opacity = bat is not null ? 1.0 : 0.5;
        PageUiHelpers.AnimateBar(CmfBatteryBar, bat ?? 0);
        CmfChargingBadge.Visibility = connected && s.IsCharging ? Visibility.Visible : Visibility.Collapsed;
        PageUiHelpers.SetBarBrush(CmfBatteryBar, bat, _settings?.AudioLowBatteryPercent ?? 20, connected);

        _updating = true;
        try
        {
            var isAnc = s.AncMode is { } am && NothingProtocol.IsNoiseCancelling(am);
            if (isAnc)
            {
                _lastAncStrength = s.AncMode!.Value;
            }

            CmfAncOnPill.IsChecked = isAnc;
            CmfAncOffPill.IsChecked = s.AncMode == NothingAncMode.Off;
            CmfAncTransparencyPill.IsChecked = s.AncMode == NothingAncMode.Transparency;

            PageUiHelpers.SetPanelRevealed(CmfAncStrengthPanel, connected && isAnc);
            var strengthIndex = Array.IndexOf(StrengthOrder, _lastAncStrength);
            if (strengthIndex < 0) strengthIndex = 3;
            CmfAncStrengthSlider.Value = strengthIndex;
            UpdateStrengthTicks(strengthIndex);

            PageUiHelpers.SelectEnum(CmfEqCombo, s.EqPreset);
            PageUiHelpers.SetPanelRevealed(CmfCustomEqPanel, connected && supportsCustomEq && s.EqPreset == NothingEqPreset.Custom);
            CmfBassSlider.Value = s.CustomEq.Bass;
            CmfMidSlider.Value = s.CustomEq.Mid;
            CmfTrebleSlider.Value = s.CustomEq.Treble;
            UpdateCustomEqLabels();

            CmfSpatialOffPill.IsChecked = s.SpatialMode == NothingSpatialMode.Off;
            CmfSpatialConcertPill.IsChecked = s.SpatialMode == NothingSpatialMode.Concert;
            CmfSpatialCinemaPill.IsChecked = s.SpatialMode == NothingSpatialMode.Cinema;

            CmfPersonalSoundCheck.IsChecked = s.PersonalSound == true;
            CmfLatencyCheck.IsChecked = s.LowLatency == true;
        }
        finally
        {
            _updating = false;
        }
    }

    private void UpdateStrengthTicks(int index)
    {
        var labelKey = index switch
        {
            0 => "StrengthLow",
            1 => "StrengthMid",
            2 => "StrengthHigh",
            _ => "StrengthAdaptive",
        };
        CmfAncStrengthBadge.Text = Loc.T(labelKey);

        TextBlock[] ticks = [CmfTickLow, CmfTickMid, CmfTickHigh, CmfTickAdaptive];
        for (var i = 0; i < ticks.Length; i++)
        {
            ticks[i].FontWeight = i == index ? FontWeights.SemiBold : FontWeights.Normal;
            ticks[i].SetResourceReference(TextBlock.ForegroundProperty,
                i == index ? "AccentTextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
        }
    }

    private void UpdateCustomEqLabels()
    {
        CmfBassValue.Text = FormatDb((int)Math.Round(CmfBassSlider.Value));
        CmfMidValue.Text = FormatDb((int)Math.Round(CmfMidSlider.Value));
        CmfTrebleValue.Text = FormatDb((int)Math.Round(CmfTrebleSlider.Value));
    }

    private static string FormatDb(int value) => value > 0 ? $"+{value} dB" : $"{value} dB";

    private async void RefreshCmf_Click(object sender, RoutedEventArgs e)
    {
        if (_device?.Nothing is { } svc) await svc.RefreshAsync();
    }

    private async void CmfDisconnect_Click(object sender, RoutedEventArgs e)
    {
        if (_device?.Nothing is not { } svc) return;
        var ok = await svc.DisconnectAsync();
        _host?.ShowBannerMessage(Loc.T(ok ? "DisconnectedToast" : "DisconnectFailed"),
            ok ? PageMessageKind.Info : PageMessageKind.Warning);
    }

    private async void CmfAncPill_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || _device?.Nothing is not { } svc) return;
        NothingAncMode mode;
        if (ReferenceEquals(sender, CmfAncOnPill)) mode = _lastAncStrength;
        else if (ReferenceEquals(sender, CmfAncTransparencyPill)) mode = NothingAncMode.Transparency;
        else mode = NothingAncMode.Off;

        if (!await svc.SetAncModeAsync(mode))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void CmfAncStrengthSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        var index = Math.Clamp((int)Math.Round(e.NewValue), 0, StrengthOrder.Length - 1);
        UpdateStrengthTicks(index);
        if (_updating || _device?.Nothing is not { } svc) return;

        var mode = StrengthOrder[index];
        _lastAncStrength = mode;
        if (mode != svc.State.AncMode)
        {
            if (!await svc.SetAncModeAsync(mode))
                _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
        }
    }

    private async void CmfEqCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && _device?.Nothing is { } svc && CmfEqCombo.SelectedItem is Choice<NothingEqPreset> choice && choice.Value != svc.State.EqPreset)
        {
            if (!await svc.SetEqPresetAsync(choice.Value))
                _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
        }
    }

    private void CmfCustomEq_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating) return;
        UpdateCustomEqLabels();
        _customEqDebounce.Stop();
        _customEqDebounce.Start();
    }

    private async void CmfCustomEqReset_Click(object sender, RoutedEventArgs e)
    {
        _customEqDebounce.Stop();
        _updating = true;
        try
        {
            CmfBassSlider.Value = 0;
            CmfMidSlider.Value = 0;
            CmfTrebleSlider.Value = 0;
            UpdateCustomEqLabels();
        }
        finally
        {
            _updating = false;
        }

        if (_device?.Nothing is { } svc && !await svc.SetCustomEqAsync(NothingCustomEq.Flat))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void CmfSpatialPill_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || _device?.Nothing is not { } svc) return;
        var mode = ReferenceEquals(sender, CmfSpatialConcertPill) ? NothingSpatialMode.Concert
            : ReferenceEquals(sender, CmfSpatialCinemaPill) ? NothingSpatialMode.Cinema
            : NothingSpatialMode.Off;

        if (mode != svc.State.SpatialMode)
        {
            if (!await svc.SetSpatialModeAsync(mode))
                _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
        }
    }

    private async void CmfPersonalSound_Click(object sender, RoutedEventArgs e)
    {
        if (_device?.Nothing is { } svc && !await svc.SetPersonalSoundAsync(CmfPersonalSoundCheck.IsChecked == true))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void CmfLatency_Click(object sender, RoutedEventArgs e)
    {
        if (_device?.Nothing is { } svc && !await svc.SetLowLatencyAsync(CmfLatencyCheck.IsChecked == true))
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
