using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using DeskHub.Core.Soundcore;
using DeskHub.Services;
using DeskHub.Services.Devices;

namespace DeskHub.Pages;

public partial class SoundcorePageView : UserControl
{
    private readonly DispatcherTimer _eqDebounce;
    private readonly DispatcherTimer _ancLevelDebounce;
    private AppSettings? _settings;
    private IPageHost? _host;
    private DeskDevice? _device;
    private SoundcoreEqPresetSet? _loadedPresetSet;
    private int _ancMaxLevel = 5;
    private int _ancLevel = 5;
    private bool _ancDragging;
    private bool _updating;

    public SoundcorePageView()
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

        PageUiHelpers.IgnoreMouseWheelWhenClosed(ScEqCombo, ScAutoOffCombo, ScVolLimitDbCombo);

        _eqDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        _eqDebounce.Tick += async (_, _) =>
        {
            _eqDebounce.Stop();
            if (_device?.Soundcore is not { } svc) return;
            var bands = ReadBandSliders();
            if (!await svc.SetCustomEqAsync(bands))
                _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
        };

        _ancLevelDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
        _ancLevelDebounce.Tick += async (_, _) =>
        {
            _ancLevelDebounce.Stop();
            if (_device?.Soundcore is not { } svc) return;
            if (!await svc.SetAncLevelAsync(_ancLevel))
                _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
        };
    }

    private Slider[] BandSliders => [ScBand0, ScBand1, ScBand2, ScBand3, ScBand4, ScBand5, ScBand6, ScBand7];
    private TextBlock[] BandLabels => [ScBandVal0, ScBandVal1, ScBandVal2, ScBandVal3, ScBandVal4, ScBandVal5, ScBandVal6, ScBandVal7];

    internal void Initialize(AppSettings settings, IPageHost host)
    {
        _settings = settings;
        _host = host;
    }

    internal void StopTimers()
    {
        _eqDebounce.Stop();
        _ancLevelDebounce.Stop();
    }

    internal void ResetPresetCache()
    {
        _loadedPresetSet = null;
    }

    internal void PopulateChoices()
    {
        _updating = true;
        try
        {
            ScAutoOffCombo.ItemsSource = new List<Choice<int>>
            {
                new(-1, Loc.T("AutoOffNever")),
                new(0, Loc.F("MinutesShort", 10)),
                new(1, Loc.F("MinutesShort", 20)),
                new(2, Loc.F("MinutesShort", 30)),
                new(3, Loc.F("MinutesShort", 60)),
            };

            ScVolLimitDbCombo.ItemsSource = new[] { 75, 80, 85, 90, 95, 100 }
                .Select(db => new Choice<int>(db, $"{db} dB"))
                .ToList();
        }
        finally
        {
            _updating = false;
        }
    }

    private void PopulateEqChoices(SoundcoreEqPresetSet set)
    {
        if (_loadedPresetSet == set && ScEqCombo.Items.Count > 0)
        {
            return;
        }
        _loadedPresetSet = set;
        var items = SoundcoreEqPresets.ForSet(set)
            .Select(p => new Choice<ushort>(p.Id, p.Label))
            .Append(new Choice<ushort>(SoundcoreProtocol.CustomEqPresetId, Loc.T("EqCustom")))
            .ToList();
        ScEqCombo.ItemsSource = items;
    }

    internal void UpdateView(DeskDevice dev)
    {
        _device = dev;
        var svc = dev.Soundcore;
        if (svc is null) return;

        var s = svc.State;
        var model = s.Model;
        var connected = svc.Connected;
        var warnAt = _settings?.AudioLowBatteryPercent ?? 20;

        _updating = true;
        try
        {
            ScTitle.Text = dev.DisplayName;
            ScStatusText.Text = svc.StatusText;
            ScStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,
                connected ? "SystemFillColorSuccessBrush" : "TextFillColorDisabledBrush");
            ScHeroGlow.Opacity = connected ? 0.22 : 0.0;
            PageUiHelpers.ApplyHeaderArt(ScHeroArt, dev, connected);

            var subParts = new List<string> { model.ModelId == SoundcoreModels.GenericFallback.ModelId ? Loc.T("SoundcoreGeneric") : $"{model.DefaultName} ({model.Code})" };
            if (!string.IsNullOrWhiteSpace(s.FirmwareVersion))
            {
                subParts.Add($"{Loc.T("Firmware")} v{s.FirmwareVersion}");
            }
            ScModelSubtitle.Text = string.Join(" · ", subParts);

            ScDisconnectButton.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
            ScConnectButton.Visibility = !connected && dev.Config.BluetoothAddress != 0 ? Visibility.Visible : Visibility.Collapsed;
            ScDisconnectedHint.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
            ScControlsPanel.IsEnabled = connected;
            ScControlsPanel.Opacity = connected ? 1.0 : 0.52;

            // Single battery (headphones) vs L/R/Case strip (earbuds)
            if (model.IsEarbuds)
            {
                ScSingleBatteryPanel.Visibility = Visibility.Collapsed;
                ScEarbudsBatteryCard.Visibility = Visibility.Visible;

                ScLeftBatteryText.Text = connected && s.BatteryLeft is { } l ? Loc.Percent(l) : "—";
                ScLeftChargingText.Visibility = connected && s.IsChargingLeft ? Visibility.Visible : Visibility.Collapsed;
                PageUiHelpers.AnimateBar(ScLeftBar, connected ? (s.BatteryLeft ?? 0) : 0);
                PageUiHelpers.SetBarBrush(ScLeftBar, s.BatteryLeft, warnAt, connected);

                ScRightBatteryText.Text = connected && s.BatteryRight is { } r ? Loc.Percent(r) : "—";
                ScRightChargingText.Visibility = connected && s.IsChargingRight ? Visibility.Visible : Visibility.Collapsed;
                PageUiHelpers.AnimateBar(ScRightBar, connected ? (s.BatteryRight ?? 0) : 0);
                PageUiHelpers.SetBarBrush(ScRightBar, s.BatteryRight, warnAt, connected);

                var hasCase = model.CaseScale is not null;
                ScCasePanel.Visibility = hasCase ? Visibility.Visible : Visibility.Collapsed;
                ScCaseColumn.Width = hasCase ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
                if (hasCase)
                {
                    ScCaseBatteryText.Text = connected && s.BatteryCase is { } c ? Loc.Percent(c) : "—";
                    ScCaseChargingText.Visibility = connected && s.IsChargingCase ? Visibility.Visible : Visibility.Collapsed;
                    PageUiHelpers.AnimateBar(ScCaseBar, connected ? (s.BatteryCase ?? 0) : 0);
                    PageUiHelpers.SetBarBrush(ScCaseBar, s.BatteryCase, warnAt, connected);
                }
            }
            else
            {
                ScSingleBatteryPanel.Visibility = Visibility.Visible;
                ScEarbudsBatteryCard.Visibility = Visibility.Collapsed;
                ScBatteryText.Text = connected && s.BatterySingle is { } p ? Loc.Percent(p) : "—";
                ScChargingText.Visibility = connected && s.IsChargingSingle ? Visibility.Visible : Visibility.Collapsed;
                PageUiHelpers.AnimateBar(ScBatteryBar, connected ? (s.BatterySingle ?? 0) : 0);
                PageUiHelpers.SetBarBrush(ScBatteryBar, s.BatterySingle, warnAt, connected);
            }

            // Noise Control (capability-gated per model)
            ScNoiseSection.Visibility = model.SupportsNoiseControl ? Visibility.Visible : Visibility.Collapsed;
            if (model.SupportsNoiseControl)
            {
                ScAncBtn.IsChecked = s.AmbientMode == SoundcoreAmbientMode.NoiseCanceling;
                ScTransBtn.IsChecked = s.AmbientMode == SoundcoreAmbientMode.Transparency;
                ScNormalBtn.IsChecked = s.AmbientMode == SoundcoreAmbientMode.Normal;

                var inAnc = s.AmbientMode == SoundcoreAmbientMode.NoiseCanceling;
                var inTrans = s.AmbientMode == SoundcoreAmbientMode.Transparency;

                ScSubModeRow.Visibility = model.SupportsAncSubModes && inAnc ? Visibility.Visible : Visibility.Collapsed;
                if (model.SupportsAncSubModes)
                {
                    ScTransportBtn.IsChecked = s.AncSubMode == SoundcoreAncSubMode.Transport;
                    ScOutdoorBtn.IsChecked = s.AncSubMode == SoundcoreAncSubMode.Outdoor;
                    ScIndoorBtn.IsChecked = s.AncSubMode == SoundcoreAncSubMode.Indoor;
                }

                ScAncKindRow.Visibility = model.SupportsAncModeKind && inAnc ? Visibility.Visible : Visibility.Collapsed;
                if (model.SupportsAncModeKind)
                {
                    ScManualBtn.IsChecked = s.AncModeKind != SoundcoreAncModeKind.Adaptive;
                    ScAdaptiveBtn.IsChecked = s.AncModeKind == SoundcoreAncModeKind.Adaptive;
                }

                ScTransparencyModeRow.Visibility = model.SupportsTransparencyMode && inTrans ? Visibility.Visible : Visibility.Collapsed;
                if (model.SupportsTransparencyMode)
                {
                    ScTransFullBtn.IsChecked = s.TransparencyMode != SoundcoreTransparencyMode.VocalMode;
                    ScTransVocalBtn.IsChecked = s.TransparencyMode == SoundcoreTransparencyMode.VocalMode;
                }

                var showSlider = model.SupportsAncLevel && inAnc &&
                    (!model.SupportsAncModeKind || s.AncModeKind != SoundcoreAncModeKind.Adaptive);
                ScAncLevelRow.Visibility = showSlider ? Visibility.Visible : Visibility.Collapsed;
                if (model.SupportsAncLevel)
                {
                    _ancMaxLevel = Math.Max(2, model.Modes.MaxAncLevel);
                    if (!_ancDragging)
                    {
                        _ancLevel = Math.Clamp(s.AncLevel ?? _ancMaxLevel, 1, _ancMaxLevel);
                    }
                    ScAncLevelText.Text = Loc.F("SoundcoreLevel", _ancLevel);
                    RenderAncDotSlider();
                }

                ScWindNoiseRow.Visibility = model.SupportsWindNoise ? Visibility.Visible : Visibility.Collapsed;
                if (model.SupportsWindNoise)
                {
                    ScWindNoiseCheck.IsChecked = s.WindNoiseReduction == true;
                }
            }

            // Features Card (show each row only when supported by model AND reported by firmware when connected)
            var showGaming = model.SupportsGamingMode;
            var showDual = model.SupportsDualConnection;
            var showWearing = model.SupportsWearingDetection && (!connected || s.WearingDetection is not null);
            var showSoundField = model.SupportsSoundField && (!connected || s.SoundField is not null);
            var showEasyChat = model.SupportsEasyChat && (!connected || s.EasyChat is not null);
            var showVoicePickup = model.SupportsVoicePickup && (!connected || s.VoicePickup is not null);
            var showLdac = model.SupportsLdac && (!connected || s.Ldac is not null);

            ScGamingRow.Visibility = showGaming ? Visibility.Visible : Visibility.Collapsed;
            ScDualRow.Visibility = showDual ? Visibility.Visible : Visibility.Collapsed;
            ScWearingRow.Visibility = showWearing ? Visibility.Visible : Visibility.Collapsed;
            ScSoundFieldRow.Visibility = showSoundField ? Visibility.Visible : Visibility.Collapsed;
            ScEasyChatRow.Visibility = showEasyChat ? Visibility.Visible : Visibility.Collapsed;
            ScVoicePickupRow.Visibility = showVoicePickup ? Visibility.Visible : Visibility.Collapsed;
            ScLdacRow.Visibility = showLdac ? Visibility.Visible : Visibility.Collapsed;

            if (showGaming) ScGamingCheck.IsChecked = s.GamingMode == true;
            if (showDual) ScDualCheck.IsChecked = s.DualConnection == true;
            if (showWearing) ScWearingCheck.IsChecked = s.WearingDetection == true;
            if (showSoundField) ScSoundFieldCheck.IsChecked = s.SoundField == true;
            if (showEasyChat) ScEasyChatCheck.IsChecked = s.EasyChat == true;
            if (showVoicePickup) ScVoicePickupCheck.IsChecked = s.VoicePickup == true;
            if (showLdac) ScLdacCheck.IsChecked = s.Ldac == true;

            ScExtrasSection.Visibility = PageUiHelpers.SyncDynamicCardDividers(ScExtrasStack) ? Visibility.Visible : Visibility.Collapsed;

            // Device Settings & Alerts Card
            var showAutoOff = model.SupportsAutoPowerOff && (!connected || s.AutoPowerOffEnabled is not null);
            var showVolLimit = model.SupportsVolumeLimit && (!connected || s.VolumeLimitEnabled is not null);
            var showTouchTone = model.SupportsTouchTone && (!connected || s.TouchTone is not null);
            var showLowBat = model.SupportsLowBatteryPrompt && (!connected || s.LowBatteryPrompt is not null);
            var showInEar = model.SupportsInEarTone && (!connected || s.InEarTone is not null);
            var showFind = model.SupportsFindDevice;

            ScAutoOffRow.Visibility = showAutoOff ? Visibility.Visible : Visibility.Collapsed;
            ScVolLimitRow.Visibility = showVolLimit ? Visibility.Visible : Visibility.Collapsed;
            ScTouchToneRow.Visibility = showTouchTone ? Visibility.Visible : Visibility.Collapsed;
            ScLowBatPromptRow.Visibility = showLowBat ? Visibility.Visible : Visibility.Collapsed;
            ScInEarToneRow.Visibility = showInEar ? Visibility.Visible : Visibility.Collapsed;
            ScFindDeviceRow.Visibility = showFind ? Visibility.Visible : Visibility.Collapsed;

            if (showAutoOff)
            {
                var choiceVal = s.AutoPowerOffEnabled == true ? Math.Clamp(s.AutoPowerOffDurationIndex ?? 2, 0, 3) : -1;
                PageUiHelpers.SelectChoice(ScAutoOffCombo, choiceVal);
            }
            if (showVolLimit)
            {
                var enabled = s.VolumeLimitEnabled == true;
                ScVolLimitCheck.IsChecked = enabled;
                ScVolLimitDbCombo.IsEnabled = enabled;
                PageUiHelpers.SelectChoice(ScVolLimitDbCombo, Math.Clamp(s.VolumeLimitDb ?? 90, 75, 100) / 5 * 5);
            }
            if (showTouchTone) ScTouchToneCheck.IsChecked = s.TouchTone == true;
            if (showLowBat) ScLowBatPromptCheck.IsChecked = s.LowBatteryPrompt == true;
            if (showInEar) ScInEarToneCheck.IsChecked = s.InEarTone == true;
            if (showFind) ScFindDeviceBtn.Content = Loc.T(s.FindDeviceActive ? "Stop" : "Start");

            ScDevicePrefsSection.Visibility = PageUiHelpers.SyncDynamicCardDividers(ScDevicePrefsStack) ? Visibility.Visible : Visibility.Collapsed;

            // Equalizer (firmware-aware presets + 8-band Custom EQ)
            ScEqSection.Visibility = model.SupportsEq ? Visibility.Visible : Visibility.Collapsed;
            if (model.Eq is { } eq)
            {
                var resolvedSet = SoundcoreEqPresets.ResolvePresetSet(eq, s.FirmwareVersion);
                PopulateEqChoices(resolvedSet);
                var activePreset = s.EqPresetId ?? 0;
                PageUiHelpers.SelectChoice(ScEqCombo, activePreset);

                var sliders = BandSliders;
                var labels = BandLabels;
                for (var i = 0; i < 8; i++)
                {
                    var db = Math.Clamp(s.EqBands[i] / 10.0, -6.0, 6.0);
                    sliders[i].Value = db;
                    labels[i].Text = FormatDb(db);
                }
            }
        }
        finally
        {
            _updating = false;
        }
    }

    // ---- Stepped Dotted ANC Strength Track ---------------------------------

    private void RenderAncDotSlider()
    {
        var canvas = ScAncDotCanvas;
        canvas.Children.Clear();

        var width = canvas.ActualWidth;
        if (width < 40) return;

        var steps = Math.Max(2, _ancMaxLevel);
        var current = Math.Clamp(_ancLevel, 1, steps);
        const double padX = 16.0;
        const double trackY = 16.0;
        var span = Math.Max(1.0, width - 2 * padX);
        var stepW = span / (steps - 1);

        // Background track rail
        var bgRail = new Border
        {
            Width = span,
            Height = 4,
            CornerRadius = new CornerRadius(2),
            IsHitTestVisible = false,
        };
        bgRail.SetResourceReference(Border.BackgroundProperty, "ControlStrongStrokeColorDefaultBrush");
        bgRail.Opacity = 0.35;
        Canvas.SetLeft(bgRail, padX);
        Canvas.SetTop(bgRail, trackY - 2);
        canvas.Children.Add(bgRail);

        // Active accent fill segment from Step 1 to Current Step
        var fillW = Math.Max(0, (current - 1) * stepW);
        if (fillW > 0.5)
        {
            var activeRail = new Border
            {
                Width = fillW,
                Height = 4,
                CornerRadius = new CornerRadius(2),
                IsHitTestVisible = false,
            };
            activeRail.SetResourceReference(Border.BackgroundProperty, "AccentFillColorDefaultBrush");
            Canvas.SetLeft(activeRail, padX);
            Canvas.SetTop(activeRail, trackY - 2);
            canvas.Children.Add(activeRail);
        }

        // Step dots + number labels
        for (var step = 1; step <= steps; step++)
        {
            var cx = padX + (step - 1) * stepW;
            var isSelected = step == current;
            var isPassed = step < current;

            if (isSelected)
            {
                var halo = new System.Windows.Shapes.Ellipse
                {
                    Width = 24,
                    Height = 24,
                    Opacity = 0.24,
                    IsHitTestVisible = false,
                };
                halo.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentFillColorDefaultBrush");
                Canvas.SetLeft(halo, cx - 12);
                Canvas.SetTop(halo, trackY - 12);
                canvas.Children.Add(halo);

                var outer = new System.Windows.Shapes.Ellipse
                {
                    Width = 16,
                    Height = 16,
                    IsHitTestVisible = false,
                };
                outer.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentFillColorDefaultBrush");
                Canvas.SetLeft(outer, cx - 8);
                Canvas.SetTop(outer, trackY - 8);
                canvas.Children.Add(outer);

                var core = new System.Windows.Shapes.Ellipse
                {
                    Width = 6,
                    Height = 6,
                    IsHitTestVisible = false,
                };
                core.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "TextOnAccentFillColorPrimaryBrush");
                Canvas.SetLeft(core, cx - 3);
                Canvas.SetTop(core, trackY - 3);
                canvas.Children.Add(core);
            }
            else if (isPassed)
            {
                var dot = new System.Windows.Shapes.Ellipse
                {
                    Width = 10,
                    Height = 10,
                    IsHitTestVisible = false,
                };
                dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentFillColorDefaultBrush");
                Canvas.SetLeft(dot, cx - 5);
                Canvas.SetTop(dot, trackY - 5);
                canvas.Children.Add(dot);
            }
            else
            {
                var dot = new System.Windows.Shapes.Ellipse
                {
                    Width = 10,
                    Height = 10,
                    StrokeThickness = 2,
                    IsHitTestVisible = false,
                };
                dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "CardBackgroundFillColorDefaultBrush");
                dot.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "ControlStrongStrokeColorDefaultBrush");
                Canvas.SetLeft(dot, cx - 5);
                Canvas.SetTop(dot, trackY - 5);
                canvas.Children.Add(dot);
            }

            var lbl = new TextBlock
            {
                Text = step.ToString(),
                FontSize = 11,
                FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal,
                Width = 24,
                TextAlignment = TextAlignment.Center,
                IsHitTestVisible = false,
            };
            lbl.SetResourceReference(TextBlock.ForegroundProperty,
                isSelected ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
            Canvas.SetLeft(lbl, cx - 12);
            Canvas.SetTop(lbl, trackY + 13);
            canvas.Children.Add(lbl);
        }
    }

    private int HitTestAncDotStep(double x)
    {
        var steps = Math.Max(2, _ancMaxLevel);
        const double padX = 16.0;
        var span = Math.Max(1.0, ScAncDotCanvas.ActualWidth - 2 * padX);
        var ratio = Math.Clamp((x - padX) / span, 0.0, 1.0);
        return Math.Clamp((int)Math.Round(ratio * (steps - 1)) + 1, 1, steps);
    }

    private void SelectAncDotLevel(int level, bool sendNow)
    {
        if (_updating || _device?.Soundcore is not { } svc) return;
        var clamped = Math.Clamp(level, 1, Math.Max(2, _ancMaxLevel));
        if (clamped == _ancLevel && !sendNow) return;

        _ancLevel = clamped;
        ScAncLevelText.Text = Loc.F("SoundcoreLevel", clamped);
        RenderAncDotSlider();

        _ancLevelDebounce.Stop();
        if (sendNow)
        {
            _ = SendAncDotLevelAsync(svc, clamped);
        }
        else
        {
            _ancLevelDebounce.Start();
        }
    }

    private async Task SendAncDotLevelAsync(ISoundcoreAudio svc, int level)
    {
        if (!await svc.SetAncLevelAsync(level))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private void ScAncDotCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => RenderAncDotSlider();

    private void ScAncDotCanvas_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_updating || _device?.Soundcore is null) return;
        _ancDragging = true;
        ScAncDotCanvas.CaptureMouse();
        var step = HitTestAncDotStep(e.GetPosition(ScAncDotCanvas).X);
        SelectAncDotLevel(step, sendNow: false);
    }

    private void ScAncDotCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_ancDragging || e.LeftButton != MouseButtonState.Pressed) return;
        var step = HitTestAncDotStep(e.GetPosition(ScAncDotCanvas).X);
        SelectAncDotLevel(step, sendNow: false);
    }

    private void ScAncDotCanvas_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_ancDragging) return;
        _ancDragging = false;
        ScAncDotCanvas.ReleaseMouseCapture();
        var step = HitTestAncDotStep(e.GetPosition(ScAncDotCanvas).X);
        SelectAncDotLevel(step, sendNow: true);
    }

    private short[] ReadBandSliders()
    {
        var sliders = BandSliders;
        var bands = new short[8];
        for (var i = 0; i < 8; i++)
        {
            bands[i] = (short)Math.Round(sliders[i].Value * 10.0);
        }
        return bands;
    }

    private static string FormatDb(double db)
    {
        if (Math.Abs(db) < 0.05) return "0 dB";
        return db > 0 ? $"+{db:0.#} dB" : $"{db:0.#} dB";
    }

    private async void ScRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (_device?.Soundcore is { } svc) await svc.RefreshAsync();
    }

    private async void ScDisconnect_Click(object sender, RoutedEventArgs e)
    {
        if (_device?.Soundcore is not { } svc) return;
        var ok = await svc.DisconnectAsync();
        _host?.ShowBannerMessage(Loc.T(ok ? "DisconnectedToast" : "DisconnectFailed"),
            ok ? PageMessageKind.Info : PageMessageKind.Warning);
    }

    private async void ScAmbient_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || _device?.Soundcore is not { } svc) return;
        var mode = ReferenceEquals(sender, ScAncBtn) ? SoundcoreAmbientMode.NoiseCanceling
            : ReferenceEquals(sender, ScTransBtn) ? SoundcoreAmbientMode.Transparency
            : SoundcoreAmbientMode.Normal;
        if (!await svc.SetAmbientModeAsync(mode))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void ScSubMode_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || _device?.Soundcore is not { } svc) return;
        var sub = ReferenceEquals(sender, ScOutdoorBtn) ? SoundcoreAncSubMode.Outdoor
            : ReferenceEquals(sender, ScIndoorBtn) ? SoundcoreAncSubMode.Indoor
            : SoundcoreAncSubMode.Transport;
        if (!await svc.SetAncSubModeAsync(sub))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void ScAncKind_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || _device?.Soundcore is not { } svc) return;
        var kind = ReferenceEquals(sender, ScAdaptiveBtn) ? SoundcoreAncModeKind.Adaptive : SoundcoreAncModeKind.Manual;
        if (!await svc.SetAncModeKindAsync(kind))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void ScTransMode_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || _device?.Soundcore is not { } svc) return;
        var mode = ReferenceEquals(sender, ScTransVocalBtn)
            ? SoundcoreTransparencyMode.VocalMode
            : SoundcoreTransparencyMode.FullyTransparent;
        if (!await svc.SetTransparencyModeAsync(mode))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void ScWindNoise_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || _device?.Soundcore is not { } svc) return;
        if (!await svc.SetWindNoiseAsync(ScWindNoiseCheck.IsChecked == true))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void ScGaming_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || _device?.Soundcore is not { } svc) return;
        if (!await svc.SetGamingModeAsync(ScGamingCheck.IsChecked == true))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void ScDual_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || _device?.Soundcore is not { } svc) return;
        if (!await svc.SetDualConnectionAsync(ScDualCheck.IsChecked == true))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void ScWearing_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || _device?.Soundcore is not { } svc) return;
        if (!await svc.SetWearingDetectionAsync(ScWearingCheck.IsChecked == true))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void ScSoundField_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || _device?.Soundcore is not { } svc) return;
        if (!await svc.SetSoundFieldAsync(ScSoundFieldCheck.IsChecked == true))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void ScEasyChat_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || _device?.Soundcore is not { } svc) return;
        if (!await svc.SetEasyChatAsync(ScEasyChatCheck.IsChecked == true))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void ScVoicePickup_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || _device?.Soundcore is not { } svc) return;
        if (!await svc.SetVoicePickupAsync(ScVoicePickupCheck.IsChecked == true))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void ScLdac_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || _device?.Soundcore is not { } svc) return;
        if (!await svc.SetLdacAsync(ScLdacCheck.IsChecked == true))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void ScAutoOffCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || _device?.Soundcore is not { } svc || ScAutoOffCombo.SelectedItem is not Choice<int> choice) return;
        var enabled = choice.Value >= 0;
        var idx = enabled ? choice.Value : (svc.State.AutoPowerOffDurationIndex ?? 2);
        if (!await svc.SetAutoPowerOffAsync(enabled, idx))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void ScVolLimit_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || _device?.Soundcore is not { } svc) return;
        var enabled = ScVolLimitCheck.IsChecked == true;
        var db = ScVolLimitDbCombo.SelectedItem is Choice<int> c ? c.Value : (svc.State.VolumeLimitDb ?? 90);
        ScVolLimitDbCombo.IsEnabled = enabled;
        if (!await svc.SetVolumeLimitAsync(enabled, db))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void ScVolLimitDbCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || _device?.Soundcore is not { } svc || ScVolLimitDbCombo.SelectedItem is not Choice<int> choice) return;
        var enabled = ScVolLimitCheck.IsChecked == true;
        if (!await svc.SetVolumeLimitAsync(enabled, choice.Value))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void ScTouchTone_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || _device?.Soundcore is not { } svc) return;
        if (!await svc.SetTouchToneAsync(ScTouchToneCheck.IsChecked == true))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void ScLowBatPrompt_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || _device?.Soundcore is not { } svc) return;
        if (!await svc.SetLowBatteryPromptAsync(ScLowBatPromptCheck.IsChecked == true))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void ScInEarTone_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || _device?.Soundcore is not { } svc) return;
        if (!await svc.SetInEarToneAsync(ScInEarToneCheck.IsChecked == true))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void ScFindDevice_Click(object sender, RoutedEventArgs e)
    {
        if (_device?.Soundcore is not { } svc) return;
        var start = !svc.State.FindDeviceActive;
        if (!await svc.SetFindDeviceAsync(start))
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
    }

    private async void ScEqCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || _device?.Soundcore is not { } svc || ScEqCombo.SelectedItem is not Choice<ushort> choice) return;

        if (choice.Value == SoundcoreProtocol.CustomEqPresetId)
        {
            var bands = ReadBandSliders();
            if (!await svc.SetCustomEqAsync(bands))
                _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
        }
        else if (!await svc.SetEqPresetAsync(choice.Value))
        {
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
        }
    }

    private void ScBandSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating || _device?.Soundcore is null) return;
        var sliders = BandSliders;
        var labels = BandLabels;
        for (var i = 0; i < 8; i++)
        {
            labels[i].Text = FormatDb(sliders[i].Value);
        }
        _updating = true;
        PageUiHelpers.SelectChoice(ScEqCombo, SoundcoreProtocol.CustomEqPresetId);
        _updating = false;

        _eqDebounce.Stop();
        _eqDebounce.Start();
    }

    private async void ScEqResetFlat_Click(object sender, RoutedEventArgs e)
    {
        if (_device?.Soundcore is not { } svc) return;
        _updating = true;
        var sliders = BandSliders;
        var labels = BandLabels;
        for (var i = 0; i < 8; i++)
        {
            sliders[i].Value = 0;
            labels[i].Text = "0 dB";
        }
        PageUiHelpers.SelectChoice(ScEqCombo, SoundcoreProtocol.CustomEqPresetId);
        _updating = false;

        if (!await svc.SetCustomEqAsync(new short[8]))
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
