using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DeskHub.Core.Nothing;
using DeskHub.Core.Razer;
using DeskHub.Core.Samsung;
using DeskHub.Native;
using DeskHub.Services;
using DeskHub.Tray;

namespace DeskHub;

public partial class MainWindow : Window
{
    private static readonly int[] SleepMinutes = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15];
    private static readonly int[] LowBatteryLevels = [5, 10, 15, 20, 25, 30, 35, 40, 45, 50];
    private static readonly NothingAncMode[] CmfStrengthOrder =
    [
        NothingAncMode.Low,
        NothingAncMode.Mid,
        NothingAncMode.High,
        NothingAncMode.Adaptive,
    ];

    private static readonly Duration PageDuration = TimeSpan.FromMilliseconds(200);
    private static readonly Duration RevealDuration = TimeSpan.FromMilliseconds(170);
    private static readonly Duration BarDuration = TimeSpan.FromMilliseconds(240);

    private readonly AppSettings _settings;
    private readonly MouseService _mouseService;
    private readonly CmfHeadphoneService _cmfService;
    private readonly GalaxyBudsService _budsService;
    private readonly ObservableCollection<StageRow> _stages = [];
    private readonly DispatcherTimer _messageTimer;
    private readonly DispatcherTimer _customEqDebounce;
    private DpiStages? _deviceStages;
    private NothingAncMode _lastCmfAncStrength = NothingAncMode.Adaptive;
    private TrayPageTarget _currentPage = TrayPageTarget.Home;
    private bool _sidebarExpanded = true;
    private bool _updating;
    private bool _busy;
    private MessageKind _lastKind;

    internal MainWindow(
        AppSettings settings,
        MouseService mouseService,
        CmfHeadphoneService cmfService,
        GalaxyBudsService budsService)
    {
        InitializeComponent();
        _settings = settings;
        _mouseService = mouseService;
        _cmfService = cmfService;
        _budsService = budsService;

        SourceInitialized += (_, _) => ApplyBackdrop();
        StateChanged += (_, _) => UpdateWindowChromeState();
        Activated += (_, _) =>
        {
            TitleCaption.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            // Sync audio headsets when returning to DeskHub.
            _cmfService.RequestQuickSync();
            _budsService.RequestQuickSync();
        };
        Deactivated += (_, _) => TitleCaption.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorDisabledBrush");

        StagesList.ItemsSource = _stages;
        _stages.CollectionChanged += (_, _) => OnStagesEdited();

        _messageTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _messageTimer.Tick += (_, _) =>
        {
            _messageTimer.Stop();
            MessageBar.Visibility = Visibility.Collapsed;
        };

        _customEqDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
        _customEqDebounce.Tick += async (_, _) =>
        {
            _customEqDebounce.Stop();
            var eq = new NothingCustomEq(
                (int)Math.Round(CmfBassSlider.Value),
                (int)Math.Round(CmfMidSlider.Value),
                (int)Math.Round(CmfTrebleSlider.Value));
            await _cmfService.SetCustomEqAsync(eq);
        };

        PopulateChoices();
        UpdateInstallCard();

        foreach (var combo in new[]
        {
            PollingCombo, ChemistryCombo, SleepCombo, LowBatteryCombo,
            CmfEqCombo, BudsEqCombo,
            ThemeCombo, LanguageCombo, TrayPinCombo, AudioLowBatteryCombo,
        })
        {
            combo.PreviewMouseWheel += ClosedComboBox_PreviewMouseWheel;
        }

        LoadSettingsControls();

        var app = (App)Application.Current;
        _mouseService.Changed += OnMouseChanged;
        _cmfService.Changed += OnCmfChanged;
        _budsService.Changed += OnBudsChanged;
        app.AvailableUpdateChanged += OnAvailableUpdateChanged;
        Loc.Changed += OnLanguageChanged;
        Closed += (_, _) =>
        {
            _customEqDebounce.Stop();
            _mouseService.Changed -= OnMouseChanged;
            _cmfService.Changed -= OnCmfChanged;
            _budsService.Changed -= OnBudsChanged;
            app.AvailableUpdateChanged -= OnAvailableUpdateChanged;
            Loc.Changed -= OnLanguageChanged;
        };

        ShowMouseSnapshot(_mouseService.Snapshot, replaceStages: true);
        UpdateAllViews();
        UpdateUpdateView();
        UpdateWindowChromeState();
        Loaded += async (_, _) => await RefreshViperAsync();
    }

    // ---- WinUI 3 backdrop & sidebar collapse ---------------------------------

    internal void ApplyBackdrop()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        var corner = NativeMethods.DWMWCP_ROUND;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

        var dark = ThemeManager.Current == ThemeMode.Dark ? 1 : 0;
        NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

        if (Environment.OSVersion.Version.Build >= 22523)
        {
            var mica = NativeMethods.DWMSBT_MAINWINDOW;
            if (NativeMethods.DwmSetWindowAttribute(hwnd, NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE, ref mica, sizeof(int)) == 0)
            {
                RootGrid.Background = Brushes.Transparent;
                return;
            }
        }

        RootGrid.SetResourceReference(Panel.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
    }

    private void UpdateWindowChromeState()
    {
        var maximized = WindowState == WindowState.Maximized;
        RootGrid.Margin = maximized ? new Thickness(7) : new Thickness(0);
    }

    private void ToggleSidebar_Click(object sender, RoutedEventArgs e)
    {
        _sidebarExpanded = !_sidebarExpanded;
        SidebarColumn.Width = new GridLength(_sidebarExpanded ? 212 : 56);
        var labelVis = _sidebarExpanded ? Visibility.Visible : Visibility.Collapsed;
        NavHomeLabel.Visibility = labelVis;
        NavViperLabel.Visibility = labelVis;
        NavViperBat.Visibility = labelVis;
        NavCmfLabel.Visibility = labelVis;
        NavCmfBat.Visibility = labelVis;
        NavBudsLabel.Visibility = labelVis;
        NavBudsBat.Visibility = labelVis;
        NavSettingsLabel.Visibility = labelVis;
    }

    // ---- navigation & Fluent motion ------------------------------------------

    internal void NavigateTo(TrayPageTarget target)
    {
        var changed = _currentPage != target;
        _currentPage = target;

        var targetPanel = target switch
        {
            TrayPageTarget.Viper => ViperPage,
            TrayPageTarget.CmfHeadphonePro => CmfPage,
            TrayPageTarget.GalaxyBuds2 => BudsPage,
            TrayPageTarget.Settings => SettingsPage,
            _ => HomePage,
        };

        HomePage.Visibility = target == TrayPageTarget.Home ? Visibility.Visible : Visibility.Collapsed;
        ViperPage.Visibility = target == TrayPageTarget.Viper ? Visibility.Visible : Visibility.Collapsed;
        CmfPage.Visibility = target == TrayPageTarget.CmfHeadphonePro ? Visibility.Visible : Visibility.Collapsed;
        BudsPage.Visibility = target == TrayPageTarget.GalaxyBuds2 ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = target == TrayPageTarget.Settings ? Visibility.Visible : Visibility.Collapsed;

        TitleBackButton.Visibility = target == TrayPageTarget.Home ? Visibility.Collapsed : Visibility.Visible;

        SetNavActive(NavHomeButton, NavHomeIndicator, target == TrayPageTarget.Home, changed);
        SetNavActive(NavViperButton, NavViperIndicator, target == TrayPageTarget.Viper, changed);
        SetNavActive(NavCmfButton, NavCmfIndicator, target == TrayPageTarget.CmfHeadphonePro, changed);
        SetNavActive(NavBudsButton, NavBudsIndicator, target == TrayPageTarget.GalaxyBuds2, changed);
        SetNavActive(NavSettingsButton, NavSettingsIndicator, target == TrayPageTarget.Settings, changed);

        PageScroll.ScrollToTop();
        if (changed)
        {
            AnimatePageEntrance(targetPanel);
            if (target == TrayPageTarget.CmfHeadphonePro)
            {
                _cmfService.RequestQuickSync();
            }
            else if (target == TrayPageTarget.GalaxyBuds2)
            {
                _budsService.RequestQuickSync();
            }
        }
    }

    private static void SetNavActive(Button button, Border indicator, bool active, bool animate)
    {
        button.Tag = active ? "Active" : null;
        indicator.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (active && animate && indicator.RenderTransform is ScaleTransform scale)
        {
            scale.BeginAnimation(ScaleTransform.ScaleYProperty,
                new DoubleAnimation(0.35, 1.0, RevealDuration) { EasingFunction = EaseOut() });
        }
    }

    private static void AnimatePageEntrance(UIElement page)
    {
        page.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, PageDuration) { EasingFunction = EaseOut() });
        if (page.RenderTransform is TranslateTransform transform)
        {
            transform.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(12, 0, PageDuration) { EasingFunction = EaseOut() });
        }
    }

    private static void SetPanelRevealed(UIElement panel, bool show)
    {
        var wasVisible = panel.Visibility == Visibility.Visible;
        if (show && !wasVisible)
        {
            panel.Visibility = Visibility.Visible;
            panel.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0, 1, RevealDuration) { EasingFunction = EaseOut() });
            if (panel.RenderTransform is TranslateTransform transform)
            {
                transform.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(6, 0, RevealDuration) { EasingFunction = EaseOut() });
            }
        }
        else if (!show && wasVisible)
        {
            panel.Visibility = Visibility.Collapsed;
        }
    }

    private static void AnimateBar(ProgressBar bar, double target)
    {
        if (Math.Abs(bar.Value - target) < 0.1)
        {
            return;
        }
        bar.BeginAnimation(RangeBase.ValueProperty,
            new DoubleAnimation(target, BarDuration) { EasingFunction = EaseOut() });
    }

    private static IEasingFunction EaseOut() => new CubicEase { EasingMode = EasingMode.EaseOut };

    private void DeviceCard_MouseEnter(object sender, MouseEventArgs e) => NudgeChevron(sender, 3);
    private void DeviceCard_MouseLeave(object sender, MouseEventArgs e) => NudgeChevron(sender, 0);

    private void NudgeChevron(object sender, double offset)
    {
        var chevron = ReferenceEquals(sender, HomeViperCard) ? HomeViperChevron
            : ReferenceEquals(sender, HomeCmfCard) ? HomeCmfChevron
            : ReferenceEquals(sender, HomeBudsCard) ? HomeBudsChevron
            : null;
        if (chevron?.RenderTransform is TranslateTransform tx)
        {
            tx.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(offset, TimeSpan.FromMilliseconds(140)) { EasingFunction = EaseOut() });
        }
    }

    private void NavHome_Click(object sender, RoutedEventArgs e) => NavigateTo(TrayPageTarget.Home);
    private void NavViper_Click(object sender, RoutedEventArgs e) => NavigateTo(TrayPageTarget.Viper);
    private void NavCmf_Click(object sender, RoutedEventArgs e) => NavigateTo(TrayPageTarget.CmfHeadphonePro);
    private void NavBuds_Click(object sender, RoutedEventArgs e) => NavigateTo(TrayPageTarget.GalaxyBuds2);
    private void NavSettings_Click(object sender, RoutedEventArgs e) => NavigateTo(TrayPageTarget.Settings);

    // ---- choices & localization ----------------------------------------------

    private void LoadSettingsControls()
    {
        _updating = true;
        NotifyCheck.IsChecked = _settings.NotifyOnLowBattery;
        OsdCheck.IsChecked = _settings.ShowDpiOsd;
        AncOsdCheck.IsChecked = _settings.ShowAncOsd;
        ConnectOsdCheck.IsChecked = _settings.ShowConnectOsd;
        AncHotkeyCheck.IsChecked = _settings.AncHotkeyEnabled;
        AutoUpdateCheck.IsChecked = _settings.AutoCheckUpdates;
        try
        {
            StartupCheck.IsChecked = StartupRegistration.IsEnabled;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        {
            StartupCheck.IsEnabled = false;
        }
        _updating = false;
    }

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

        CmfEqCombo.ItemsSource = new List<Choice<NothingEqPreset>>
        {
            new(NothingEqPreset.Pop, Loc.T("EqPop")),
            new(NothingEqPreset.Rock, Loc.T("EqRock")),
            new(NothingEqPreset.Electronic, Loc.T("EqElectronic")),
            new(NothingEqPreset.Vocals, Loc.T("EqVocals")),
            new(NothingEqPreset.Classical, Loc.T("EqClassical")),
            new(NothingEqPreset.Custom, Loc.T("EqCustom")),
        };

        BudsEqCombo.ItemsSource = new List<Choice<BudsEqPreset>>
        {
            new(BudsEqPreset.Normal, Loc.T("EqNormal")),
            new(BudsEqPreset.BassBoost, Loc.T("EqBassBoost")),
            new(BudsEqPreset.Soft, Loc.T("EqSoft")),
            new(BudsEqPreset.Dynamic, Loc.T("EqDynamic")),
            new(BudsEqPreset.Clear, Loc.T("EqClear")),
            new(BudsEqPreset.TrebleBoost, Loc.T("EqTrebleBoost")),
        };

        var themes = new List<Choice<AppTheme>>
        {
            new(AppTheme.System, Loc.T("UseSystemSetting")),
            new(AppTheme.Light, Loc.T("Light")),
            new(AppTheme.Dark, Loc.T("Dark")),
        };
        ThemeCombo.ItemsSource = themes;
        ThemeCombo.SelectedItem = themes.First(t => t.Value == _settings.Theme);

        var languages = new List<Choice<AppLanguage>>
        {
            new(AppLanguage.System, Loc.T("UseSystemSetting")),
            new(AppLanguage.English, "English"),
            new(AppLanguage.Turkish, "Türkçe"),
        };
        LanguageCombo.ItemsSource = languages;
        LanguageCombo.SelectedItem = languages.First(l => l.Value == _settings.Language);

        var pins = new List<Choice<TrayPinnedDevice>>
        {
            new(TrayPinnedDevice.None, Loc.T("TrayPinNone")),
            new(TrayPinnedDevice.Viper, "Viper V3 HyperSpeed"),
            new(TrayPinnedDevice.CmfHeadphonePro, "CMF Headphone Pro"),
            new(TrayPinnedDevice.GalaxyBuds2, "Galaxy Buds 2"),
        };
        TrayPinCombo.ItemsSource = pins;
        TrayPinCombo.SelectedItem = pins.First(p => p.Value == _settings.TrayPinnedDevice);

        var audioLow = LowBatteryLevels.Select(p => new Choice<int>(p, Loc.Percent(p))).ToList();
        AudioLowBatteryCombo.ItemsSource = audioLow;
        AudioLowBatteryCombo.SelectedItem = audioLow.FirstOrDefault(c => c.Value == _settings.AudioLowBatteryPercent) ?? audioLow[3];

        _updating = false;

        ShowMouseSnapshot(_mouseService.Snapshot, replaceStages: false);
        UpdateAllViews();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        UpdateInstallCard();
        PopulateChoices();
        Renumber();
        UpdateAllViews();
        UpdateUpdateView();
        MessageBar.Visibility = Visibility.Collapsed;
    }

    private void UpdateInstallCard()
    {
        InstallCard.Visibility = Installer.IsRunningInstalled ? Visibility.Collapsed : Visibility.Visible;
        InstallTitle.Text = Loc.T(Installer.IsInstalled ? "UpdateTitle" : "InstallTitle");
        InstallButton.Content = Loc.T(Installer.IsInstalled ? "UpdateButton" : "InstallButton");
    }

    // ---- live view synchronization ------------------------------------------

    private void UpdateAllViews()
    {
        UpdateViperView();
        UpdateCmfView();
        UpdateBudsView();
        UpdateHomeAndNav();
    }

    private void UpdateHomeAndNav()
    {
        // Sidebar dots & compact battery readouts
        SetStatusDot(NavViperDot, _mouseService.Connected);
        SetStatusDot(NavCmfDot, _cmfService.Connected);
        SetStatusDot(NavBudsDot, _budsService.Connected);

        var mousePct = _mouseService.Battery;
        NavViperBat.Text = mousePct is { } mnb ? Loc.Percent(mnb) : "";
        var cmfPct = _cmfService.Connected ? _cmfService.State.BatteryPercent : null;
        NavCmfBat.Text = cmfPct is { } cnb ? Loc.Percent(cnb) : "";
        var budsMin = _budsService.Connected ? _budsService.State.LowestBudBattery : null;
        NavBudsBat.Text = budsMin is { } bnb ? Loc.Percent(bnb) : "";

        // Home — Viper V3 Bento card
        SetStatusDot(HomeViperDot, _mouseService.Connected);
        ApplyDeviceArt(HomeViperImage, "viper_v3", _mouseService.Connected, HomeViperGlow);
        HomeViperBadge.Text = _mouseService.Connected ? Loc.T("Connected") : _mouseService.Status;
        HomeViperMeta.Text = _mouseService.Connected && _mouseService.Snapshot?.CurrentDpi is { } dpi
            ? $"{StageRow.Format(dpi)} DPI"
            : " ";
        HomeViperBattery.Text = mousePct is { } mp ? Loc.Percent(mp) : "—";
        AnimateBar(HomeViperBar, mousePct ?? 0);
        SetBarBrush(HomeViperBar, mousePct, _mouseService.Snapshot?.LowBatteryPercent ?? 10, _mouseService.Connected);

        // Home — CMF Headphone Pro Bento card
        SetStatusDot(HomeCmfDot, _cmfService.Connected);
        HomeCmfName.Text = _cmfService.DeviceName;
        ApplyDeviceArt(HomeCmfImage, "cmf_pro", _cmfService.Connected, HomeCmfGlow);
        HomeCmfBadge.Text = _cmfService.StatusText;
        HomeCmfMeta.Text = _cmfService.Connected && _cmfService.State.AncMode is { } anc
            ? Loc.NothingAncName(anc)
            : " ";
        HomeCmfBattery.Text = cmfPct is { } cp ? Loc.Percent(cp) : "—";
        AnimateBar(HomeCmfBar, cmfPct ?? 0);
        SetBarBrush(HomeCmfBar, cmfPct, _settings.AudioLowBatteryPercent, _cmfService.Connected);

        // Home — Galaxy Buds 2 Bento card
        SetStatusDot(HomeBudsDot, _budsService.Connected);
        var bs = _budsService.State;
        HomeBudsName.Text = _budsService.DeviceName;
        ApplyDeviceArt(HomeBudsImage, "buds2_hero", _budsService.Connected, HomeBudsGlow);
        HomeBudsBadge.Text = _budsService.StatusText;
        HomeBudsMeta.Text = _budsService.Connected && bs.NoiseMode is { } nm
            ? Loc.BudsNoiseName(nm)
            : " ";
        if (_budsService.Connected && (bs.BatteryLeft is not null || bs.BatteryRight is not null))
        {
            var parts = new List<string>();
            if (bs.BatteryLeft is { } l) parts.Add($"L {Loc.Percent(l)}");
            if (bs.BatteryRight is { } r) parts.Add($"R {Loc.Percent(r)}");
            HomeBudsBattery.Text = string.Join(" · ", parts);
        }
        else
        {
            HomeBudsBattery.Text = "—";
        }
        AnimateBar(HomeBudsBar, budsMin ?? 0);
        SetBarBrush(HomeBudsBar, budsMin, _settings.AudioLowBatteryPercent, _budsService.Connected);

        // Home Quick Audio Control Strip
        _updating = true;
        try
        {
            if (_cmfService.Connected)
            {
                HomeQuickImage.Source = DeviceArt.Color("cmf_pro");
                HomeQuickImage.Visibility = Visibility.Visible;
                HomeQuickIcon.Visibility = Visibility.Collapsed;
                HomeQuickTitle.Text = _cmfService.DeviceName;
                HomeQuickSubtitle.Text = _cmfService.State.AncMode is { } m ? Loc.NothingAncName(m) : Loc.T("NoiseControl");
                HomeQuickAmbient.Content = Loc.T("AncTransparency");
                HomeQuickPills.Visibility = Visibility.Visible;
                var isAnc = _cmfService.State.AncMode is { } a && NothingProtocol.IsNoiseCancelling(a);
                HomeQuickAnc.IsChecked = isAnc;
                HomeQuickOff.IsChecked = _cmfService.State.AncMode == NothingAncMode.Off;
                HomeQuickAmbient.IsChecked = _cmfService.State.AncMode == NothingAncMode.Transparency;
            }
            else if (_budsService.Connected)
            {
                HomeQuickImage.Source = DeviceArt.Color("buds2_hero");
                HomeQuickImage.Visibility = Visibility.Visible;
                HomeQuickIcon.Visibility = Visibility.Collapsed;
                HomeQuickTitle.Text = _budsService.DeviceName;
                HomeQuickSubtitle.Text = bs.NoiseMode is { } m ? Loc.BudsNoiseName(m) : Loc.T("NoiseControl");
                HomeQuickAmbient.Content = Loc.T("AncAmbientShort");
                HomeQuickPills.Visibility = Visibility.Visible;
                HomeQuickAnc.IsChecked = bs.NoiseMode == BudsNoiseMode.Anc;
                HomeQuickOff.IsChecked = bs.NoiseMode == BudsNoiseMode.Off;
                HomeQuickAmbient.IsChecked = bs.NoiseMode == BudsNoiseMode.Ambient;
            }
            else
            {
                HomeQuickImage.Visibility = Visibility.Collapsed;
                HomeQuickIcon.Visibility = Visibility.Visible;
                HomeQuickTitle.Text = Loc.T("QuickControls");
                HomeQuickSubtitle.Text = Loc.T("NoAudioConnected");
                HomeQuickPills.Visibility = Visibility.Collapsed;
            }
        }
        finally
        {
            _updating = false;
        }
    }

    private static void ApplyDeviceArt(Image image, string key, bool active, UIElement? glow = null, double offlineOpacity = 0.48)
    {
        var target = DeviceArt.Get(key, active);
        if (!ReferenceEquals(image.Source, target))
        {
            image.Source = target;
        }
        image.Opacity = active ? 1.0 : offlineOpacity;
        if (glow is not null)
        {
            glow.Opacity = active ? 0.24 : 0.0;
        }
    }

    private async void HomeQuickPill_Click(object sender, RoutedEventArgs e)
    {
        if (_updating) return;
        if (_cmfService.Connected)
        {
            var mode = ReferenceEquals(sender, HomeQuickAnc) ? _lastCmfAncStrength
                : ReferenceEquals(sender, HomeQuickAmbient) ? NothingAncMode.Transparency
                : NothingAncMode.Off;
            if (!await _cmfService.SetAncModeAsync(mode))
                ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
        }
        else if (_budsService.Connected)
        {
            var mode = ReferenceEquals(sender, HomeQuickAnc) ? BudsNoiseMode.Anc
                : ReferenceEquals(sender, HomeQuickAmbient) ? BudsNoiseMode.Ambient
                : BudsNoiseMode.Off;
            if (!await _budsService.SetNoiseModeAsync(mode))
                ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
        }
    }

    private static void SetStatusDot(FrameworkElement dot, bool connected) =>
        dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,
            connected ? "SystemFillColorSuccessBrush" : "TextFillColorDisabledBrush");

    private static void SetBarBrush(ProgressBar bar, int? pct, int warnAt, bool live)
    {
        var brush = pct is not { } p || !live ? "AccentFillColorDefaultBrush"
            : p <= warnAt ? "SystemFillColorCriticalBrush"
            : p <= warnAt + 10 ? "SystemFillColorCautionBrush"
            : "AccentFillColorDefaultBrush";
        bar.SetResourceReference(RangeBase.ForegroundProperty, brush);
    }

    private async void RefreshAll_Click(object sender, RoutedEventArgs e)
    {
        await ((App)Application.Current).RefreshAllDevicesAsync();
        await RefreshViperAsync();
    }

    // ======================== VIPER V3 HYPERSPEED =============================

    private void OnMouseChanged(object? sender, EventArgs e)
    {
        if (!_busy && _mouseService.Snapshot is not null)
        {
            ShowMouseSnapshot(_mouseService.Snapshot, replaceStages: !StagesDirty());
        }
        if (_mouseService.Connected && _lastKind == MessageKind.Warning && MessageBar.Visibility == Visibility.Visible)
        {
            MessageBar.Visibility = Visibility.Collapsed;
        }
        UpdateViperView();
        UpdateHomeAndNav();
    }

    private async Task RefreshViperAsync()
    {
        if (_busy) return;
        SetBusy(true);
        StatusText.Text = Loc.T("Reading");
        var snapshot = await _mouseService.RefreshAllAsync();
        SetBusy(false);

        if (snapshot is null)
        {
            if (_currentPage == TrayPageTarget.Viper)
                ShowMessage(_mouseService.StatusDetail ?? _mouseService.Status, MessageKind.Warning, autoHide: false);
        }
        else
        {
            if (snapshot.Errors.Count > 0 && _currentPage == TrayPageTarget.Viper)
                ShowMessage(Loc.T("SomeUnreadable"), MessageKind.Warning, autoHide: false);
            else if (MessageBar.Visibility == Visibility.Visible && _lastKind == MessageKind.Warning)
                MessageBar.Visibility = Visibility.Collapsed;
            ShowMouseSnapshot(snapshot, replaceStages: !StagesDirty());
        }
        UpdateViperView();
        UpdateHomeAndNav();
    }

    private void UpdateViperView()
    {
        StatusText.Text = _mouseService.Connected ? Loc.T("Connected") : _mouseService.Status;
        ApplyDeviceArt(ViperHeaderImage, "viper_v3", _mouseService.Connected);
        ViperSettingsPanel.IsEnabled = _mouseService.Connected && _mouseService.Snapshot is not null && !_busy;

        var battery = _mouseService.Battery;
        var live = _mouseService.Connected && battery is not null;
        BatteryText.Text = battery?.ToString() ?? "—";
        BatteryUnit.Visibility = battery is null || Loc.IsTurkish ? Visibility.Collapsed : Visibility.Visible;
        BatteryPrefix.Visibility = battery is not null && Loc.IsTurkish ? Visibility.Visible : Visibility.Collapsed;
        AnimateBar(BatteryBar, battery ?? 0);
        BatteryText.Opacity = live ? 1.0 : 0.5;
        SetBarBrush(BatteryBar, battery, _mouseService.Snapshot?.LowBatteryPercent ?? 10, live);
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
        var stages = BuildStages(out var problem);
        if (stages is null)
        {
            ShowMessage(problem!, MessageKind.Error);
            return;
        }

        SetBusy(true);
        var error = await _mouseService.SetDpiStagesAsync(stages);
        SetBusy(false);

        if (error is null)
        {
            ShowMouseSnapshot(_mouseService.Snapshot, replaceStages: true);
            ShowMessage(Loc.T("StagesSaved"), MessageKind.Success);
        }
        else
        {
            ShowMessage(error, MessageKind.Error, autoHide: false);
        }
        UpdateViperView();
        UpdateHomeAndNav();
    }

    private async void PollingCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && PollingCombo.SelectedItem is Choice<int> choice && choice.Value != _mouseService.Snapshot?.PollingRateHz)
            await ApplyMouseAsync(() => _mouseService.SetPollingRateAsync(choice.Value), Loc.F("PollingSet", choice.Label));
    }

    private async void SleepCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && SleepCombo.SelectedItem is Choice<int> choice && choice.Value != _mouseService.Snapshot?.SleepSeconds)
            await ApplyMouseAsync(() => _mouseService.SetSleepSecondsAsync(choice.Value), Loc.F("SleepSet", choice.Label));
    }

    private async void LowBatteryCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && LowBatteryCombo.SelectedItem is Choice<int> choice && choice.Value != _mouseService.Snapshot?.LowBatteryPercent)
            await ApplyMouseAsync(() => _mouseService.SetLowBatteryPercentAsync(choice.Value), Loc.F("LowBatterySet", choice.Label));
    }

    private async void ChemistryCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && ChemistryCombo.SelectedItem is Choice<BatteryChemistry> choice && choice.Value != _mouseService.Snapshot?.Chemistry)
            await ApplyMouseAsync(() => _mouseService.SetChemistryAsync(choice.Value), Loc.F("BatteryTypeSet", choice.Label));
    }

    private async Task ApplyMouseAsync(Func<Task<string?>> write, string success)
    {
        SetBusy(true);
        var error = await write();
        SetBusy(false);
        if (error is null) ShowMessage(success, MessageKind.Success);
        else ShowMessage(error, MessageKind.Error, autoHide: false);
        ShowMouseSnapshot(_mouseService.Snapshot, replaceStages: false);
        UpdateViperView();
        UpdateHomeAndNav();
    }

    private async void RefreshViper_Click(object sender, RoutedEventArgs e) => await RefreshViperAsync();

    // ======================== CMF HEADPHONE PRO ===============================

    private void OnCmfChanged(object? sender, EventArgs e)
    {
        UpdateCmfView();
        UpdateHomeAndNav();
    }

    private void UpdateCmfView()
    {
        var connected = _cmfService.Connected;
        var s = _cmfService.State;

        CmfHeaderName.Text = _cmfService.DeviceName;
        ApplyDeviceArt(CmfHeaderImage, "cmf_pro", connected);
        var fwSuffix = connected && !string.IsNullOrEmpty(s.FirmwareVersion) ? $" · v{s.FirmwareVersion}" : string.Empty;
        CmfStatusText.Text = _cmfService.StatusText + fwSuffix;
        CmfDisconnectButton.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        CmfOfflineHint.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        CmfControlsPanel.IsEnabled = connected;

        var bat = connected ? s.BatteryPercent : null;
        CmfBatteryText.Text = bat is { } p ? Loc.Percent(p) : "—";
        CmfBatteryText.Opacity = bat is not null ? 1.0 : 0.5;
        AnimateBar(CmfBatteryBar, bat ?? 0);
        CmfChargingBadge.Visibility = connected && s.IsCharging ? Visibility.Visible : Visibility.Collapsed;
        SetBarBrush(CmfBatteryBar, bat, _settings.AudioLowBatteryPercent, connected);

        _updating = true;
        try
        {
            var isAnc = s.AncMode is { } am && NothingProtocol.IsNoiseCancelling(am);
            if (isAnc)
            {
                _lastCmfAncStrength = s.AncMode!.Value;
            }

            CmfAncOnPill.IsChecked = isAnc;
            CmfAncOffPill.IsChecked = s.AncMode == NothingAncMode.Off;
            CmfAncTransparencyPill.IsChecked = s.AncMode == NothingAncMode.Transparency;

            SetPanelRevealed(CmfAncStrengthPanel, connected && isAnc);
            var strengthIndex = Array.IndexOf(CmfStrengthOrder, _lastCmfAncStrength);
            if (strengthIndex < 0) strengthIndex = 3;
            CmfAncStrengthSlider.Value = strengthIndex;
            UpdateCmfStrengthTicks(strengthIndex);

            SelectEnum(CmfEqCombo, s.EqPreset);
            SetPanelRevealed(CmfCustomEqPanel, connected && s.EqPreset == NothingEqPreset.Custom);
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

    private void UpdateCmfStrengthTicks(int index)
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

    private async void RefreshCmf_Click(object sender, RoutedEventArgs e) => await _cmfService.RefreshAsync();

    private async void CmfDisconnect_Click(object sender, RoutedEventArgs e)
    {
        var ok = await _cmfService.DisconnectAsync();
        ShowMessage(Loc.T(ok ? "DisconnectedToast" : "DisconnectFailed"), ok ? MessageKind.Info : MessageKind.Warning);
    }

    private async void CmfAncPill_Click(object sender, RoutedEventArgs e)
    {
        if (_updating) return;
        NothingAncMode mode;
        if (ReferenceEquals(sender, CmfAncOnPill)) mode = _lastCmfAncStrength;
        else if (ReferenceEquals(sender, CmfAncTransparencyPill)) mode = NothingAncMode.Transparency;
        else mode = NothingAncMode.Off;

        if (!await _cmfService.SetAncModeAsync(mode))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void CmfAncStrengthSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        var index = Math.Clamp((int)Math.Round(e.NewValue), 0, CmfStrengthOrder.Length - 1);
        UpdateCmfStrengthTicks(index);
        if (_updating) return;

        var mode = CmfStrengthOrder[index];
        _lastCmfAncStrength = mode;
        if (mode != _cmfService.State.AncMode)
        {
            if (!await _cmfService.SetAncModeAsync(mode))
                ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
        }
    }

    private async void CmfEqCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && CmfEqCombo.SelectedItem is Choice<NothingEqPreset> choice && choice.Value != _cmfService.State.EqPreset)
        {
            if (!await _cmfService.SetEqPresetAsync(choice.Value))
                ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
        }
    }

    private void CmfCustomEq_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating) return;
        UpdateCustomEqLabels();
        _customEqDebounce.Stop();
        _customEqDebounce.Start();
    }

    private async void CmfSpatialPill_Click(object sender, RoutedEventArgs e)
    {
        if (_updating) return;
        var mode = ReferenceEquals(sender, CmfSpatialConcertPill) ? NothingSpatialMode.Concert
            : ReferenceEquals(sender, CmfSpatialCinemaPill) ? NothingSpatialMode.Cinema
            : NothingSpatialMode.Off;

        if (mode != _cmfService.State.SpatialMode)
        {
            if (!await _cmfService.SetSpatialModeAsync(mode))
                ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
        }
    }

    private async void CmfPersonalSound_Click(object sender, RoutedEventArgs e)
    {
        if (!await _cmfService.SetPersonalSoundAsync(CmfPersonalSoundCheck.IsChecked == true))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void CmfLatency_Click(object sender, RoutedEventArgs e)
    {
        if (!await _cmfService.SetLowLatencyAsync(CmfLatencyCheck.IsChecked == true))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    // ======================== GALAXY BUDS 2 ===================================

    private void OnBudsChanged(object? sender, EventArgs e)
    {
        UpdateBudsView();
        UpdateHomeAndNav();
    }

    private void UpdateBudsView()
    {
        var connected = _budsService.Connected;
        var s = _budsService.State;

        BudsHeaderName.Text = _budsService.DeviceName;
        ApplyDeviceArt(BudsHeaderImage, "buds2_hero", connected);
        BudsStatusText.Text = _budsService.StatusText;
        BudsDisconnectButton.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        BudsOfflineHint.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        BudsControlsPanel.IsEnabled = connected;

        var leftBat = connected ? s.BatteryLeft : null;
        var rightBat = connected ? s.BatteryRight : null;
        var caseBat = connected ? s.BatteryCase : null;
        var leftActive = connected && s.PlacementLeft != BudsPlacement.Disconnected;
        var rightActive = connected && s.PlacementRight != BudsPlacement.Disconnected;
        var caseActive = connected && caseBat is not null;

        ApplyDeviceArt(BudsLeftImage, "buds2_left", leftActive, offlineOpacity: 0.36);
        BudsLeftBattery.Text = leftBat is { } lb ? Loc.Percent(lb) : "—";
        BudsLeftPlacement.Text = connected ? Loc.BudsPlacementName(s.PlacementLeft) : "—";
        AnimateBar(BudsLeftBar, leftBat ?? 0);
        SetBarBrush(BudsLeftBar, leftBat, _settings.AudioLowBatteryPercent, leftActive);

        ApplyDeviceArt(BudsRightImage, "buds2_right", rightActive, offlineOpacity: 0.36);
        BudsRightBattery.Text = rightBat is { } rb ? Loc.Percent(rb) : "—";
        BudsRightPlacement.Text = connected ? Loc.BudsPlacementName(s.PlacementRight) : "—";
        AnimateBar(BudsRightBar, rightBat ?? 0);
        SetBarBrush(BudsRightBar, rightBat, _settings.AudioLowBatteryPercent, rightActive);

        ApplyDeviceArt(BudsCaseImage, "buds2_case", caseActive, offlineOpacity: 0.40);
        BudsCaseBattery.Text = caseBat is { } cb ? Loc.Percent(cb) : "—";
        BudsCaseStatus.Text = connected && s.IsCaseCharging ? Loc.T("Charging") : " ";
        AnimateBar(BudsCaseBar, caseBat ?? 0);
        SetBarBrush(BudsCaseBar, caseBat, _settings.AudioLowBatteryPercent, caseActive);

        _updating = true;
        try
        {
            BudsNoiseAncPill.IsChecked = s.NoiseMode == BudsNoiseMode.Anc;
            BudsNoiseOffPill.IsChecked = s.NoiseMode == BudsNoiseMode.Off;
            BudsNoiseAmbientPill.IsChecked = s.NoiseMode == BudsNoiseMode.Ambient;

            SetPanelRevealed(BudsAmbientVolPanel, connected && s.NoiseMode == BudsNoiseMode.Ambient);
            BudsAmbientVolSlider.Value = s.AmbientVolume;
            UpdateBudsAmbientTicks(s.AmbientVolume);

            SelectEnum(BudsEqCombo, (BudsEqPreset?)s.EqPreset);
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

    private void UpdateBudsAmbientTicks(int level)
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

    private async void RefreshBuds_Click(object sender, RoutedEventArgs e) => await _budsService.RefreshAsync();

    private async void BudsDisconnect_Click(object sender, RoutedEventArgs e)
    {
        var ok = await _budsService.DisconnectAsync();
        ShowMessage(Loc.T(ok ? "DisconnectedToast" : "DisconnectFailed"), ok ? MessageKind.Info : MessageKind.Warning);
    }

    private async void BudsNoisePill_Click(object sender, RoutedEventArgs e)
    {
        if (_updating) return;
        var mode = ReferenceEquals(sender, BudsNoiseAncPill) ? BudsNoiseMode.Anc
            : ReferenceEquals(sender, BudsNoiseAmbientPill) ? BudsNoiseMode.Ambient
            : BudsNoiseMode.Off;

        if (!await _budsService.SetNoiseModeAsync(mode))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void BudsAmbientVolSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        var level = Math.Clamp((int)Math.Round(e.NewValue), 0, 2);
        UpdateBudsAmbientTicks(level);
        if (_updating) return;

        if (level != _budsService.State.AmbientVolume)
        {
            if (!await _budsService.SetAmbientVolumeAsync(level))
                ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
        }
    }

    private async void BudsEqCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && BudsEqCombo.SelectedItem is Choice<BudsEqPreset> choice && choice.Value != _budsService.State.EqPreset)
        {
            if (!await _budsService.SetEqPresetAsync(choice.Value))
                ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
        }
    }

    private async void BudsGaming_Click(object sender, RoutedEventArgs e)
    {
        if (!await _budsService.SetGamingModeAsync(BudsGamingCheck.IsChecked == true))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void BudsTouchLock_Click(object sender, RoutedEventArgs e)
    {
        if (!await _budsService.SetTouchpadLockAsync(BudsTouchLockCheck.IsChecked == true))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void BudsSeamless_Click(object sender, RoutedEventArgs e)
    {
        if (!await _budsService.SetSeamlessConnectionAsync(BudsSeamlessCheck.IsChecked == true))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void BudsFind_Click(object sender, RoutedEventArgs e)
    {
        var start = !_budsService.State.FindMyEarbudsActive;
        if (!await _budsService.SetFindMyEarbudsAsync(start))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    // ======================== APP SETTINGS & UPDATES ==========================

    private void Install_Click(object sender, RoutedEventArgs e)
    {
        InstallButton.IsEnabled = false;
        ((App)Application.Current).InstallAndRelaunch();
        InstallButton.IsEnabled = true;
    }

    private void OnAvailableUpdateChanged(object? sender, EventArgs e) => UpdateUpdateView();

    private void UpdateUpdateView()
    {
        var available = ((App)Application.Current).AvailableUpdate;
        VersionText.Text = $"DeskHub · {Loc.F("CurrentVersion", UpdateService.CurrentVersionString)}";

        if (available is not null)
        {
            var msg = Loc.F("UpdateAvailable", available.TagName);
            NavSettingsDot.Visibility = Visibility.Visible;
            HomeUpdateBanner.Visibility = Visibility.Visible;
            HomeUpdateText.Text = msg;
            HomeUpdateButton.Content = Loc.T("DownloadUpdate");
            HomeUpdateButton.IsEnabled = true;

            UpdateStatusText.Text = msg;
            UpdateActionButton.Content = Loc.T("DownloadUpdate");
            UpdateActionButton.IsEnabled = true;
        }
        else
        {
            NavSettingsDot.Visibility = Visibility.Collapsed;
            HomeUpdateBanner.Visibility = Visibility.Collapsed;
            UpdateStatusText.Text = Loc.T("UpToDate");
            UpdateActionButton.Content = Loc.T("CheckForUpdates");
            UpdateActionButton.IsEnabled = true;
        }
    }

    private async void UpdateAction_Click(object sender, RoutedEventArgs e)
    {
        var app = (App)Application.Current;
        if (app.AvailableUpdate is not null)
        {
            UpdateActionButton.IsEnabled = false;
            HomeUpdateButton.IsEnabled = false;
            try
            {
                var progress = new Progress<int>(pct =>
                {
                    var label = Loc.F("DownloadingUpdate", pct);
                    UpdateActionButton.Content = label;
                    HomeUpdateButton.Content = label;
                });
                await app.DownloadAndApplyUpdateAsync(progress);
            }
            catch (Exception ex)
            {
                ShowMessage(Loc.F("UpdateDownloadFailed", ex.Message), MessageKind.Error, autoHide: false);
                UpdateUpdateView();
            }
            return;
        }

        UpdateActionButton.IsEnabled = false;
        UpdateStatusText.Text = Loc.T("CheckingUpdates");
        try
        {
            var release = await app.CheckForUpdatesInteractiveAsync();
            UpdateUpdateView();
            if (release is null)
                ShowMessage(Loc.T("UpToDate"), MessageKind.Success);
            else
                ShowMessage(Loc.F("UpdateAvailable", release.TagName), MessageKind.Info);
        }
        catch (Exception ex)
        {
            ShowMessage(Loc.F("UpdateCheckFailed", ex.Message), MessageKind.Warning, autoHide: false);
            UpdateUpdateView();
        }
    }

    private void AutoUpdateCheck_Click(object sender, RoutedEventArgs e)
    {
        _settings.AutoCheckUpdates = AutoUpdateCheck.IsChecked == true;
        _settings.Save();
    }

    private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || ThemeCombo.SelectedItem is not Choice<AppTheme> choice) return;
        _settings.Theme = choice.Value;
        _settings.Save();
        ThemeManager.Apply(choice.Value);
    }

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || LanguageCombo.SelectedItem is not Choice<AppLanguage> choice || choice.Value == _settings.Language) return;
        _settings.Language = choice.Value;
        _settings.Save();
        Dispatcher.BeginInvoke(() => Loc.Apply(choice.Value));
    }

    private void TrayPinCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || TrayPinCombo.SelectedItem is not Choice<TrayPinnedDevice> choice) return;
        _settings.TrayPinnedDevice = choice.Value;
        _settings.Save();
        ((App)Application.Current).ApplySettingsChanged();
    }

    private void NotifyCheck_Click(object sender, RoutedEventArgs e)
    {
        _settings.NotifyOnLowBattery = NotifyCheck.IsChecked == true;
        _settings.Save();
    }

    private void AudioLowBatteryCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || AudioLowBatteryCombo.SelectedItem is not Choice<int> choice) return;
        _settings.AudioLowBatteryPercent = choice.Value;
        _settings.Save();
        ((App)Application.Current).ApplySettingsChanged();
        UpdateAllViews();
    }

    private void OsdCheck_Click(object sender, RoutedEventArgs e)
    {
        _settings.ShowDpiOsd = OsdCheck.IsChecked == true;
        _settings.Save();
    }

    private void AncOsdCheck_Click(object sender, RoutedEventArgs e)
    {
        _settings.ShowAncOsd = AncOsdCheck.IsChecked == true;
        _settings.Save();
    }

    private void ConnectOsdCheck_Click(object sender, RoutedEventArgs e)
    {
        _settings.ShowConnectOsd = ConnectOsdCheck.IsChecked == true;
        _settings.Save();
    }

    private void AncHotkeyCheck_Click(object sender, RoutedEventArgs e)
    {
        _settings.AncHotkeyEnabled = AncHotkeyCheck.IsChecked == true;
        _settings.Save();
        ((App)Application.Current).ApplySettingsChanged();
    }

    private void OpenEventLog_Click(object sender, RoutedEventArgs e) =>
        OpenLogFile(Native.HidEventListener.LogPath, "NoEventsYet");

    private void OpenDeviceLog_Click(object sender, RoutedEventArgs e) =>
        OpenLogFile(DeviceLog.FilePath, "NoDeviceLogYet");

    private void OpenLogFile(string path, string missingKey)
    {
        if (!System.IO.File.Exists(path))
        {
            ShowMessage(Loc.T(missingKey), MessageKind.Warning);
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

    // ---- helpers -------------------------------------------------------------

    private static void SelectEnum<T>(ComboBox combo, T? value) where T : struct, Enum
    {
        if (value is null || combo.ItemsSource is not IEnumerable<Choice<T>> items)
        {
            combo.SelectedItem = null;
            return;
        }
        combo.SelectedItem = items.FirstOrDefault(c => EqualityComparer<T>.Default.Equals(c.Value, value.Value));
    }

    private static void ClosedComboBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ComboBox { IsDropDownOpen: false } combo) return;
        e.Handled = true;
        var forwarded = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
            Source = sender,
        };
        (combo.Parent as UIElement)?.RaiseEvent(forwarded);
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        RefreshButton.IsEnabled = !busy;
        ViperSettingsPanel.IsEnabled = !busy && _mouseService.Connected && _mouseService.Snapshot is not null;
    }

    private void ShowMessage(string text, MessageKind kind, bool autoHide = true)
    {
        _lastKind = kind;
        MessageText.Text = text;
        (MessageIcon.Text, var iconBrush, var bgBrush) = kind switch
        {
            MessageKind.Success => ("\uE73E", "SystemFillColorSuccessBrush", "SystemFillColorSuccessBackgroundBrush"),
            MessageKind.Warning => ("\uE7BA", "SystemFillColorCautionBrush", "SystemFillColorCautionBackgroundBrush"),
            MessageKind.Error => ("\uEA39", "SystemFillColorCriticalBrush", "SystemFillColorCriticalBackgroundBrush"),
            _ => ("\uE946", "AccentFillColorDefaultBrush", "CardBackgroundFillColorDefaultBrush"),
        };
        MessageIcon.SetResourceReference(TextBlock.ForegroundProperty, iconBrush);
        MessageBar.SetResourceReference(Border.BackgroundProperty, bgBrush);
        MessageBar.Visibility = Visibility.Visible;

        _messageTimer.Stop();
        if (autoHide) _messageTimer.Start();
    }

    private void DismissMessage_Click(object sender, RoutedEventArgs e)
    {
        _messageTimer.Stop();
        MessageBar.Visibility = Visibility.Collapsed;
    }

    private enum MessageKind { Info, Success, Warning, Error }

    private sealed record Choice<T>(T Value, string Label);
}
