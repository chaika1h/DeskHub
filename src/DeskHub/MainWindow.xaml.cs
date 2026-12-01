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
using Microsoft.Win32;
using DeskHub.Core.Devices;
using DeskHub.Core.Nothing;
using DeskHub.Core.Razer;
using DeskHub.Core.Samsung;
using DeskHub.Core.Soundcore;
using DeskHub.Native;
using DeskHub.Services;

namespace DeskHub;

public partial class MainWindow : Window
{
    public static readonly DependencyProperty HomeColumnsProperty = DependencyProperty.Register(
        nameof(HomeColumns), typeof(int), typeof(MainWindow), new PropertyMetadata(3));

    public int HomeColumns
    {
        get => (int)GetValue(HomeColumnsProperty);
        set => SetValue(HomeColumnsProperty, value);
    }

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
    private readonly DeviceManager _devices;
    private readonly ObservableCollection<DeviceTileVm> _deviceVms = [];
    private readonly ObservableCollection<StageRow> _stages = [];
    private readonly DispatcherTimer _messageTimer;
    private readonly DispatcherTimer _customEqDebounce;
    private readonly DispatcherTimer _scEqDebounce;
    private readonly DispatcherTimer _scAncLevelDebounce;

    private PageMode _currentMode = PageMode.Home;
    private string? _activeDeviceId;
    private DeskDevice? _quickAudioDevice;
    private DpiStages? _deviceStages;
    private NothingAncMode _lastCmfAncStrength = NothingAncMode.Adaptive;
    private SoundcoreEqPresetSet? _scLoadedPresetSet;
    private int _scAncMaxLevel = 5;
    private int _scAncLevel = 5;
    private bool _scAncDragging;
    private bool _sidebarExpanded = true;
    private bool _updating;
    private bool _busy;
    private MessageKind _lastKind;

    internal MainWindow(AppSettings settings, DeviceManager devices)
    {
        _settings = settings;
        _devices = devices;
        _updating = true;
        try
        {
            InitializeComponent();
        }
        finally
        {
            _updating = false;
        }

        SourceInitialized += (_, _) => ApplyBackdrop();
        StateChanged += (_, _) => UpdateWindowChromeState();
        Activated += (_, _) =>
        {
            TitleCaption.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            _devices.RequestQuickSyncAll();
        };
        Deactivated += (_, _) => TitleCaption.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorDisabledBrush");

        SidebarDevicesList.ItemsSource = _deviceVms;
        HomeDevicesList.ItemsSource = _deviceVms;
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
            if (ActiveNothingService is not { } svc) return;
            var eq = new NothingCustomEq(
                (int)Math.Round(CmfBassSlider.Value),
                (int)Math.Round(CmfMidSlider.Value),
                (int)Math.Round(CmfTrebleSlider.Value));
            await svc.SetCustomEqAsync(eq);
        };

        _scEqDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        _scEqDebounce.Tick += async (_, _) =>
        {
            _scEqDebounce.Stop();
            if (ActiveSoundcoreService is not { } svc) return;
            var bands = ReadSoundcoreBandSliders();
            if (!await svc.SetCustomEqAsync(bands))
                ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
        };

        _scAncLevelDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
        _scAncLevelDebounce.Tick += async (_, _) =>
        {
            _scAncLevelDebounce.Stop();
            if (ActiveSoundcoreService is not { } svc) return;
            if (!await svc.SetAncLevelAsync(_scAncLevel))
                ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
        };

        PopulateChoices();
        UpdateInstallCard();

        foreach (var combo in new[]
        {
            PollingCombo, ChemistryCombo, SleepCombo, LowBatteryCombo,
            CmfEqCombo, BudsEqCombo, ScEqCombo, ScAutoOffCombo, ScVolLimitDbCombo,
            LogiPollingCombo, LogiLowBatteryCombo,
            ThemeCombo, LanguageCombo, TrayPinCombo, AudioLowBatteryCombo,
        })
        {
            combo.PreviewMouseWheel += ClosedComboBox_PreviewMouseWheel;
        }

        LoadSettingsControls();

        var app = (App)Application.Current;
        _devices.RosterChanged += OnRosterChanged;
        _devices.DeviceUpdated += OnDeviceUpdated;
        app.AvailableUpdateChanged += OnAvailableUpdateChanged;
        app.Profiles.ActiveProfileChanged += OnActiveProfileChanged;
        Loc.Changed += OnLanguageChanged;
        Closed += (_, _) =>
        {
            _customEqDebounce.Stop();
            _scEqDebounce.Stop();
            _scAncLevelDebounce.Stop();
            _devices.RosterChanged -= OnRosterChanged;
            _devices.DeviceUpdated -= OnDeviceUpdated;
            app.AvailableUpdateChanged -= OnAvailableUpdateChanged;
            app.Profiles.ActiveProfileChanged -= OnActiveProfileChanged;
            Loc.Changed -= OnLanguageChanged;
        };

        NavProfilesDot.Visibility = app.Profiles.ActiveProfile is not null ? Visibility.Visible : Visibility.Collapsed;
        RebuildDeviceVms();
        UpdateAllViews();
        UpdateUpdateView();
        UpdateWindowChromeState();
        Loaded += async (_, _) => await RefreshActiveRazerIfSelectedAsync();
    }

    private DeskDevice? ActiveDevice => _devices?.FindById(_activeDeviceId);
    private MouseService? ActiveMouseService => ActiveDevice?.Kind == DeviceKind.RazerMouse ? ActiveDevice.Mouse : null;
    private CmfHeadphoneService? ActiveNothingService => ActiveDevice?.Kind == DeviceKind.NothingAudio ? ActiveDevice.Nothing : null;
    private GalaxyBudsService? ActiveBudsService => ActiveDevice?.Kind == DeviceKind.SamsungBuds ? ActiveDevice.Buds : null;
    private SoundcoreService? ActiveSoundcoreService => ActiveDevice?.Kind == DeviceKind.SoundcoreAudio ? ActiveDevice.Soundcore : null;
    private GenericBluetoothService? ActiveGenericBtService => ActiveDevice?.Kind == DeviceKind.GenericBluetooth ? ActiveDevice.GenericBt : null;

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
        NavAddLabel.Visibility = labelVis;
        NavProfilesLabel.Visibility = labelVis;
        NavSettingsLabel.Visibility = labelVis;
        RefreshDeviceVms();
    }

    // ---- navigation & Fluent motion ------------------------------------------

    internal void NavigateToHome() => SwitchPage(PageMode.Home, null);

    internal void NavigateToAddDevice(bool triggerScan = true)
    {
        SwitchPage(PageMode.AddDevice, null);
        if (triggerScan)
        {
            _ = ScanForAddDeviceAsync();
        }
    }

    internal void NavigateToSettings() => SwitchPage(PageMode.Settings, null);

    internal void NavigateToDevice(string deviceId, bool triggerIo = true)
    {
        var dev = _devices.FindById(deviceId);
        if (dev is null)
        {
            NavigateToHome();
            return;
        }
        _deviceStages = null;
        SwitchPage(PageMode.Device, dev.Id);
        UpdateActiveDevicePage(replaceStages: true);
        if (!triggerIo)
        {
            return;
        }
        if (dev.Kind == DeviceKind.RazerMouse)
        {
            _ = RefreshActiveRazerAsync();
        }
        else if (dev.Kind == DeviceKind.LogitechMouse && dev.Logitech is { } logi)
        {
            _ = logi.RefreshAllAsync();
        }
        else
        {
            dev.RequestQuickSync();
        }
    }

    private void SwitchPage(PageMode mode, string? deviceId)
    {
        var changed = _currentMode != mode || !string.Equals(_activeDeviceId, deviceId, StringComparison.Ordinal);
        _currentMode = mode;
        _activeDeviceId = deviceId;
        RenameBar.Visibility = Visibility.Collapsed;

        var active = ActiveDevice;
        HomePage.Visibility = mode == PageMode.Home ? Visibility.Visible : Visibility.Collapsed;
        AddDevicePage.Visibility = mode == PageMode.AddDevice ? Visibility.Visible : Visibility.Collapsed;
        ProfilesPage.Visibility = mode == PageMode.Profiles ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = mode == PageMode.Settings ? Visibility.Visible : Visibility.Collapsed;
        ViperPage.Visibility = mode == PageMode.Device && active?.Kind == DeviceKind.RazerMouse ? Visibility.Visible : Visibility.Collapsed;
        LogitechPage.Visibility = mode == PageMode.Device && active?.Kind == DeviceKind.LogitechMouse ? Visibility.Visible : Visibility.Collapsed;
        CmfPage.Visibility = mode == PageMode.Device && active?.Kind == DeviceKind.NothingAudio ? Visibility.Visible : Visibility.Collapsed;
        BudsPage.Visibility = mode == PageMode.Device && active?.Kind == DeviceKind.SamsungBuds ? Visibility.Visible : Visibility.Collapsed;
        SoundcorePage.Visibility = mode == PageMode.Device && active?.Kind == DeviceKind.SoundcoreAudio ? Visibility.Visible : Visibility.Collapsed;
        GenericBtPage.Visibility = mode == PageMode.Device && active?.Kind == DeviceKind.GenericBluetooth ? Visibility.Visible : Visibility.Collapsed;
        ExperimentalBanner.Visibility = mode == PageMode.Device && active is { IsVerified: false } ? Visibility.Visible : Visibility.Collapsed;

        TitleBackButton.Visibility = mode == PageMode.Home ? Visibility.Collapsed : Visibility.Visible;

        SetNavActive(NavHomeButton, NavHomeIndicator, mode == PageMode.Home, changed);
        SetNavActive(NavAddButton, NavAddIndicator, mode == PageMode.AddDevice, changed);
        SetNavActive(NavProfilesButton, NavProfilesIndicator, mode == PageMode.Profiles, changed);
        SetNavActive(NavSettingsButton, NavSettingsIndicator, mode == PageMode.Settings, changed);
        RefreshDeviceVms();

        PageScroll.ScrollToTop();
        if (changed)
        {
            UIElement targetPanel = mode switch
            {
                PageMode.AddDevice => AddDevicePage,
                PageMode.Profiles => ProfilesPage,
                PageMode.Settings => SettingsPage,
                PageMode.Device => active?.Kind switch
                {
                    DeviceKind.RazerMouse => ViperPage,
                    DeviceKind.LogitechMouse => LogitechPage,
                    DeviceKind.NothingAudio => CmfPage,
                    DeviceKind.SamsungBuds => BudsPage,
                    DeviceKind.SoundcoreAudio => SoundcorePage,
                    _ => GenericBtPage,
                },
                _ => HomePage,
            };
            AnimatePageEntrance(targetPanel);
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

    private void NavHome_Click(object sender, RoutedEventArgs e) => NavigateToHome();
    private void NavAddDevice_Click(object sender, RoutedEventArgs e) => NavigateToAddDevice();
    private void NavSettings_Click(object sender, RoutedEventArgs e) => NavigateToSettings();

    private void SidebarDevice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DeviceTileVm vm })
        {
            NavigateToDevice(vm.Id);
        }
    }

    private void HomeDevice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DeviceTileVm vm })
        {
            NavigateToDevice(vm.Id);
        }
    }

    // ---- roster & live updates -----------------------------------------------

    private void OnRosterChanged(object? sender, EventArgs e)
    {
        RebuildDeviceVms();
        PopulateTrayPinChoices();
        if (_currentMode == PageMode.Device && ActiveDevice is null)
        {
            NavigateToHome();
        }
        UpdateAllViews();
    }

    private void OnDeviceUpdated(object? sender, DeskDevice device)
    {
        var vm = _deviceVms.FirstOrDefault(v => v.Id == device.Id);
        vm?.Refresh(_currentMode == PageMode.Device && _activeDeviceId == device.Id, _sidebarExpanded);
        UpdateQuickAudioStrip();

        if (_currentMode == PageMode.Device && _activeDeviceId == device.Id)
        {
            UpdateActiveDevicePage(replaceStages: device.Kind == DeviceKind.RazerMouse && !_busy && !StagesDirty());
        }
    }

    private void RebuildDeviceVms()
    {
        _deviceVms.Clear();
        foreach (var dev in _devices.Devices)
        {
            var vm = new DeviceTileVm(dev);
            vm.Refresh(_currentMode == PageMode.Device && _activeDeviceId == dev.Id, _sidebarExpanded);
            _deviceVms.Add(vm);
        }

        var count = _deviceVms.Count;
        HomeColumns = count switch
        {
            <= 1 => 1,
            2 => 2,
            _ => 3,
        };
        HomeEmptyCard.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        HomeDevicesList.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshDeviceVms()
    {
        foreach (var vm in _deviceVms)
        {
            vm.Refresh(_currentMode == PageMode.Device && _activeDeviceId == vm.Id, _sidebarExpanded);
        }
    }

    private void UpdateAllViews()
    {
        RefreshDeviceVms();
        UpdateQuickAudioStrip();
        UpdateActiveDevicePage(replaceStages: false);
    }

    private void UpdateActiveDevicePage(bool replaceStages)
    {
        var dev = ActiveDevice;
        if (dev is null)
        {
            return;
        }

        ExperimentalBanner.Visibility = _currentMode == PageMode.Device && !dev.IsVerified
            ? Visibility.Visible
            : Visibility.Collapsed;

        switch (dev.Kind)
        {
            case DeviceKind.RazerMouse:
                if (!_busy && dev.Mouse?.Snapshot is not null)
                {
                    ShowMouseSnapshot(dev.Mouse.Snapshot, replaceStages);
                }
                UpdateViperView(dev);
                break;
            case DeviceKind.LogitechMouse:
                UpdateLogitechView(dev);
                break;
            case DeviceKind.NothingAudio:
                UpdateCmfView(dev);
                break;
            case DeviceKind.SamsungBuds:
                UpdateBudsView(dev);
                break;
            case DeviceKind.SoundcoreAudio:
                UpdateSoundcoreView(dev);
                break;
            default:
                UpdateGenericBtView(dev);
                break;
        }
    }

    private void UpdateQuickAudioStrip()
    {
        _quickAudioDevice = _devices.Devices.FirstOrDefault(d => d.Connected && d.SupportsAncCycle);

        _updating = true;
        try
        {
            if (_quickAudioDevice is { Kind: DeviceKind.NothingAudio, Nothing: { } cmf } nothingDev)
            {
                var art = nothingDev.GetArtwork(true);
                HomeQuickImage.Source = art;
                HomeQuickImage.Visibility = art is not null ? Visibility.Visible : Visibility.Collapsed;
                HomeQuickIcon.Visibility = art is null ? Visibility.Visible : Visibility.Collapsed;
                HomeQuickTitle.Text = nothingDev.DisplayName;
                HomeQuickSubtitle.Text = cmf.State.AncMode is { } m ? Loc.NothingAncName(m) : Loc.T("NoiseControl");
                HomeQuickAmbient.Content = Loc.T("AncTransparency");
                HomeQuickPills.Visibility = Visibility.Visible;
                var isAnc = cmf.State.AncMode is { } a && NothingProtocol.IsNoiseCancelling(a);
                HomeQuickAnc.IsChecked = isAnc;
                HomeQuickOff.IsChecked = cmf.State.AncMode == NothingAncMode.Off;
                HomeQuickAmbient.IsChecked = cmf.State.AncMode == NothingAncMode.Transparency;
            }
            else if (_quickAudioDevice is { Kind: DeviceKind.SamsungBuds, Buds: { } buds } budsDev)
            {
                var art = budsDev.GetArtwork(true);
                HomeQuickImage.Source = art;
                HomeQuickImage.Visibility = art is not null ? Visibility.Visible : Visibility.Collapsed;
                HomeQuickIcon.Visibility = art is null ? Visibility.Visible : Visibility.Collapsed;
                HomeQuickTitle.Text = budsDev.DisplayName;
                HomeQuickSubtitle.Text = buds.State.NoiseMode is { } m ? Loc.BudsNoiseName(m) : Loc.T("NoiseControl");
                HomeQuickAmbient.Content = Loc.T("AncAmbientShort");
                HomeQuickPills.Visibility = Visibility.Visible;
                HomeQuickAnc.IsChecked = buds.State.NoiseMode == BudsNoiseMode.Anc;
                HomeQuickOff.IsChecked = buds.State.NoiseMode == BudsNoiseMode.Off;
                HomeQuickAmbient.IsChecked = buds.State.NoiseMode == BudsNoiseMode.Ambient;
            }
            else if (_quickAudioDevice is { Kind: DeviceKind.SoundcoreAudio, Soundcore: { } sc } scDev)
            {
                var art = scDev.GetArtwork(true);
                HomeQuickImage.Source = art;
                HomeQuickImage.Visibility = art is not null ? Visibility.Visible : Visibility.Collapsed;
                HomeQuickIcon.Visibility = art is null ? Visibility.Visible : Visibility.Collapsed;
                HomeQuickTitle.Text = scDev.DisplayName;
                HomeQuickSubtitle.Text = sc.State.AmbientMode is { } m ? Loc.SoundcoreAmbientName(m) : Loc.T("NoiseControl");
                HomeQuickAmbient.Content = Loc.T("AncTransparency");
                HomeQuickPills.Visibility = Visibility.Visible;
                HomeQuickAnc.IsChecked = sc.State.AmbientMode == SoundcoreAmbientMode.NoiseCanceling;
                HomeQuickOff.IsChecked = sc.State.AmbientMode == SoundcoreAmbientMode.Normal;
                HomeQuickAmbient.IsChecked = sc.State.AmbientMode == SoundcoreAmbientMode.Transparency;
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

    private async void HomeQuickPill_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || _quickAudioDevice is null) return;
        if (_quickAudioDevice.Kind == DeviceKind.NothingAudio && _quickAudioDevice.Nothing is { } cmf)
        {
            var mode = ReferenceEquals(sender, HomeQuickAnc) ? _lastCmfAncStrength
                : ReferenceEquals(sender, HomeQuickAmbient) ? NothingAncMode.Transparency
                : NothingAncMode.Off;
            if (!await cmf.SetAncModeAsync(mode))
                ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
        }
        else if (_quickAudioDevice.Kind == DeviceKind.SamsungBuds && _quickAudioDevice.Buds is { } buds)
        {
            var mode = ReferenceEquals(sender, HomeQuickAnc) ? BudsNoiseMode.Anc
                : ReferenceEquals(sender, HomeQuickAmbient) ? BudsNoiseMode.Ambient
                : BudsNoiseMode.Off;
            if (!await buds.SetNoiseModeAsync(mode))
                ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
        }
        else if (_quickAudioDevice.Kind == DeviceKind.SoundcoreAudio && _quickAudioDevice.Soundcore is { } sc)
        {
            var mode = ReferenceEquals(sender, HomeQuickAnc) ? SoundcoreAmbientMode.NoiseCanceling
                : ReferenceEquals(sender, HomeQuickAmbient) ? SoundcoreAmbientMode.Transparency
                : SoundcoreAmbientMode.Normal;
            if (!await sc.SetAmbientModeAsync(mode))
                ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
        }
    }

    private async void RefreshAll_Click(object sender, RoutedEventArgs e)
    {
        await ((App)Application.Current).RefreshAllDevicesAsync();
        await RefreshActiveRazerIfSelectedAsync();
    }

    // ---- Add Device scanner page ---------------------------------------------

    private async Task ScanForAddDeviceAsync()
    {
        AddRescanButton.IsEnabled = false;
        AddScanningText.Visibility = Visibility.Visible;
        try
        {
            var found = await _devices.ScanAvailableAsync();
            var supported = found.Where(d => d.IsFullControl).Select(d => new DiscoveredDeviceVm(d)).ToList();
            var otherBt = found.Where(d => !d.IsFullControl).Select(d => new DiscoveredDeviceVm(d)).ToList();

            AddSupportedList.ItemsSource = supported;
            AddSupportedEmpty.Visibility = supported.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            AddOtherBtList.ItemsSource = otherBt;
            AddOtherBtEmpty.Visibility = otherBt.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            AddScanningText.Visibility = Visibility.Collapsed;
            AddRescanButton.IsEnabled = true;
        }
    }

    private async void RescanDevices_Click(object sender, RoutedEventArgs e) => await ScanForAddDeviceAsync();

    private void AddDiscoveredDevice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: DiscoveredDeviceVm vm }) return;
        var added = _devices.AddDevice(vm.Source);
        ShowMessage(Loc.F("DeviceAdded", added.DisplayName), MessageKind.Success);
        NavigateToDevice(added.Id);
    }

    // ---- Device customization menu (Rename, Art, Reorder, Remove) ------------

    private void CustomizeDevice_Click(object sender, RoutedEventArgs e)
    {
        var dev = ActiveDevice;
        if (dev is null || sender is not Button anchor) return;

        var idx = _devices.IndexOf(dev.Id);
        var count = _devices.Devices.Count;

        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };

        var renameItem = new MenuItem { Header = Loc.T("Rename") };
        renameItem.Click += (_, _) => OpenRenameBar(dev);
        menu.Items.Add(renameItem);

        var artItem = new MenuItem { Header = Loc.T("ChangeImage") };
        artItem.Click += (_, _) => PickCustomArt(dev);
        menu.Items.Add(artItem);

        if (!string.IsNullOrWhiteSpace(dev.CustomArtFile))
        {
            var resetArtItem = new MenuItem { Header = Loc.T("ResetImage") };
            resetArtItem.Click += (_, _) =>
            {
                _devices.SetCustomArt(dev.Id, null);
                ShowMessage(Loc.T("ImageUpdated"), MessageKind.Success);
            };
            menu.Items.Add(resetArtItem);
        }

        if (dev.Kind == DeviceKind.SoundcoreAudio)
        {
            var modelSub = new MenuItem { Header = Loc.T("SoundcoreModel") };
            var currentId = dev.SoundcoreSpec?.ModelId ?? SoundcoreModels.GenericFallback.ModelId;
            foreach (var profile in SoundcoreModels.All.Append(SoundcoreModels.GenericFallback))
            {
                var p = profile;
                var label = p.ModelId == SoundcoreModels.GenericFallback.ModelId
                    ? Loc.T("SoundcoreGeneric")
                    : $"{p.DefaultName} ({p.Code})";
                var item = new MenuItem
                {
                    Header = label,
                    IsCheckable = true,
                    IsChecked = string.Equals(currentId, p.ModelId, StringComparison.OrdinalIgnoreCase),
                };
                item.Click += (_, _) =>
                {
                    _devices.SetSoundcoreModel(dev.Id, p.ModelId);
                    ShowMessage(Loc.F("SoundcoreModelUpdated", p.DefaultName), MessageKind.Success);
                };
                modelSub.Items.Add(item);
            }
            menu.Items.Add(modelSub);
        }

        if (count > 1)
        {
            menu.Items.Add(new Separator());

            var moveLeft = new MenuItem { Header = Loc.T("MoveLeft"), IsEnabled = idx > 0 };
            moveLeft.Click += (_, _) => _devices.MoveDevice(dev.Id, -1);
            menu.Items.Add(moveLeft);

            var moveRight = new MenuItem { Header = Loc.T("MoveRight"), IsEnabled = idx >= 0 && idx < count - 1 };
            moveRight.Click += (_, _) => _devices.MoveDevice(dev.Id, +1);
            menu.Items.Add(moveRight);
        }

        menu.Items.Add(new Separator());
        var removeItem = new MenuItem { Header = Loc.T("RemoveDevice") };
        removeItem.Click += (_, _) => ConfirmRemoveDevice(dev);
        menu.Items.Add(removeItem);

        menu.IsOpen = true;
    }

    private void OpenRenameBar(DeskDevice dev)
    {
        RenameBox.Text = dev.DisplayName;
        RenameBar.Visibility = Visibility.Visible;
        RenameBox.Focus();
        RenameBox.SelectAll();
    }

    private void RenameSave_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveDevice is { } dev && _devices.RenameDevice(dev.Id, RenameBox.Text))
        {
            RenameBar.Visibility = Visibility.Collapsed;
        }
    }

    private void RenameCancel_Click(object sender, RoutedEventArgs e) => RenameBar.Visibility = Visibility.Collapsed;

    private void RenameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            RenameSave_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            RenameBar.Visibility = Visibility.Collapsed;
            e.Handled = true;
        }
    }

    private void PickCustomArt(DeskDevice dev)
    {
        var dlg = new OpenFileDialog
        {
            Title = Loc.T("ChangeImage"),
            Filter = "Images (*.png;*.jpg;*.jpeg;*.webp;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.bmp",
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            _devices.SetCustomArt(dev.Id, dlg.FileName);
            ShowMessage(Loc.T("ImageUpdated"), MessageKind.Success);
        }
        catch (Exception ex)
        {
            ShowMessage(Loc.F("ImageFailed", ex.Message), MessageKind.Error, autoHide: false);
        }
    }

    private void ConfirmRemoveDevice(DeskDevice dev)
    {
        var answer = MessageBox.Show(
            this,
            Loc.F("RemoveDeviceConfirm", dev.DisplayName),
            "DeskHub",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;

        var name = dev.DisplayName;
        _devices.RemoveDevice(dev.Id);
        ShowMessage(Loc.F("DeviceRemoved", name), MessageKind.Info);
    }

    // ---- choices & localization ----------------------------------------------

    private void LoadSettingsControls()
    {
        _updating = true;
        NotifyCheck.IsChecked = _settings.NotifyOnLowBattery;
        OsdCheck.IsChecked = _settings.ShowDpiOsd;
        AncOsdCheck.IsChecked = _settings.ShowAncOsd;
        ConnectOsdCheck.IsChecked = _settings.ShowConnectOsd;
        LeftClickFlyoutCheck.IsChecked = _settings.LeftClickOpensFlyout;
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
        UpdateHotkeyButtons();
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

        var audioLow = LowBatteryLevels.Select(p => new Choice<int>(p, Loc.Percent(p))).ToList();
        AudioLowBatteryCombo.ItemsSource = audioLow;
        AudioLowBatteryCombo.SelectedItem = audioLow.FirstOrDefault(c => c.Value == _settings.AudioLowBatteryPercent) ?? audioLow[3];

        _updating = false;
        PopulateTrayPinChoices();
        UpdateAllViews();
    }

    private void PopulateTrayPinChoices()
    {
        var wasUpdating = _updating;
        _updating = true;
        try
        {
            var pins = new List<Choice<string?>>
            {
                new(null, Loc.T("TrayPinNone")),
                new(AppSettings.LowestBatteryPinId, Loc.T("TrayPinLowest")),
            };
            foreach (var d in _devices.Devices)
            {
                pins.Add(new(d.Id, d.DisplayName));
            }
            TrayPinCombo.ItemsSource = pins;
            TrayPinCombo.SelectedItem = pins.FirstOrDefault(p => string.Equals(p.Value, _settings.TrayPinnedDeviceId, StringComparison.Ordinal))
                ?? pins[0];
        }
        finally
        {
            _updating = wasUpdating;
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        _scLoadedPresetSet = null;
        UpdateInstallCard();
        PopulateChoices();
        UpdateHotkeyButtons();
        if (_currentMode == PageMode.Profiles)
        {
            UpdateProfilesPage();
        }
        Renumber();
        UpdateAllViews();
        UpdateUpdateView();
        if (_currentMode == PageMode.AddDevice)
        {
            _ = ScanForAddDeviceAsync();
        }
        MessageBar.Visibility = Visibility.Collapsed;
    }

    private void UpdateInstallCard()
    {
        InstallCard.Visibility = Installer.IsRunningInstalled ? Visibility.Collapsed : Visibility.Visible;
        InstallTitle.Text = Loc.T(Installer.IsInstalled ? "UpdateTitle" : "InstallTitle");
        InstallButton.Content = Loc.T(Installer.IsInstalled ? "UpdateButton" : "InstallButton");
    }

    private static void SetBarBrush(ProgressBar bar, int? pct, int warnAt, bool live)
    {
        var brush = pct is not { } p || !live ? "AccentFillColorDefaultBrush"
            : p <= warnAt ? "SystemFillColorCriticalBrush"
            : p <= warnAt + 10 ? "SystemFillColorCautionBrush"
            : "AccentFillColorDefaultBrush";
        bar.SetResourceReference(RangeBase.ForegroundProperty, brush);
    }

    private static void ApplyHeaderArt(Image image, DeskDevice dev, bool active, FrameworkElement? fallback = null)
    {
        var art = dev.GetArtwork(active);
        if (art is not null)
        {
            if (!ReferenceEquals(image.Source, art)) image.Source = art;
            image.Opacity = active ? 1.0 : 0.48;
            image.Visibility = Visibility.Visible;
            if (fallback is not null) fallback.Visibility = Visibility.Collapsed;
        }
        else
        {
            image.Visibility = Visibility.Collapsed;
            if (fallback is not null)
            {
                fallback.Visibility = Visibility.Visible;
                fallback.Opacity = active ? 1.0 : 0.48;
            }
        }
    }

    private static void ApplyBuiltInArt(Image image, string key, bool active, double offlineOpacity = 0.48)
    {
        var target = DeviceArt.Get(key, active);
        if (!ReferenceEquals(image.Source, target)) image.Source = target;
        image.Opacity = active ? 1.0 : offlineOpacity;
    }

    // ======================== RAZER WIRELESS MOUSE ============================

    private Task RefreshActiveRazerIfSelectedAsync() =>
        ActiveMouseService is not null ? RefreshActiveRazerAsync() : Task.CompletedTask;

    private async Task RefreshActiveRazerAsync()
    {
        var dev = ActiveDevice;
        var mouse = ActiveMouseService;
        if (_busy || dev is null || mouse is null) return;

        SetBusy(true);
        StatusText.Text = Loc.T("Reading");
        var snapshot = await mouse.RefreshAllAsync();
        SetBusy(false);

        if (ActiveDevice?.Id != dev.Id) return;

        if (snapshot is null)
        {
            ShowMessage(mouse.StatusDetail ?? mouse.Status, MessageKind.Warning, autoHide: false);
        }
        else
        {
            if (snapshot.Errors.Count > 0)
                ShowMessage(Loc.T("SomeUnreadable"), MessageKind.Warning, autoHide: false);
            else if (MessageBar.Visibility == Visibility.Visible && _lastKind == MessageKind.Warning)
                MessageBar.Visibility = Visibility.Collapsed;
            ShowMouseSnapshot(snapshot, replaceStages: !StagesDirty());
        }
        UpdateViperView(dev);
        RefreshDeviceVms();
    }

    private void UpdateViperView(DeskDevice dev)
    {
        var mouse = dev.Mouse;
        if (mouse is null) return;

        ViperHeaderName.Text = dev.DisplayName;
        StatusText.Text = mouse.Connected ? Loc.T("Connected") : mouse.Status;
        ApplyHeaderArt(ViperHeaderImage, dev, mouse.Connected);
        ViperSettingsPanel.IsEnabled = mouse.Connected && mouse.Snapshot is not null && !_busy;

        var showChem = dev.RazerSpec?.SupportsChemistry ?? true;
        ChemistryDivider.Visibility = showChem ? Visibility.Visible : Visibility.Collapsed;
        ChemistryRow.Visibility = showChem ? Visibility.Visible : Visibility.Collapsed;

        var battery = mouse.Battery;
        var live = mouse.Connected && battery is not null;
        BatteryText.Text = battery?.ToString() ?? "—";
        BatteryUnit.Visibility = battery is null || Loc.IsTurkish ? Visibility.Collapsed : Visibility.Visible;
        BatteryPrefix.Visibility = battery is not null && Loc.IsTurkish ? Visibility.Visible : Visibility.Collapsed;
        AnimateBar(BatteryBar, battery ?? 0);
        BatteryText.Opacity = live ? 1.0 : 0.5;
        SetBarBrush(BatteryBar, battery, mouse.Snapshot?.LowBatteryPercent ?? 10, live);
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
        if (ActiveDevice is not { } dev || ActiveMouseService is not { } mouse) return;
        var stages = BuildStages(out var problem);
        if (stages is null)
        {
            ShowMessage(problem!, MessageKind.Error);
            return;
        }

        SetBusy(true);
        var error = await mouse.SetDpiStagesAsync(stages);
        SetBusy(false);

        if (error is null)
        {
            ShowMouseSnapshot(mouse.Snapshot, replaceStages: true);
            ShowMessage(Loc.T("StagesSaved"), MessageKind.Success);
        }
        else
        {
            ShowMessage(error, MessageKind.Error, autoHide: false);
        }
        UpdateViperView(dev);
        RefreshDeviceVms();
    }

    private async void PollingCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && ActiveMouseService is { } mouse && PollingCombo.SelectedItem is Choice<int> choice && choice.Value != mouse.Snapshot?.PollingRateHz)
            await ApplyMouseAsync(() => mouse.SetPollingRateAsync(choice.Value), Loc.F("PollingSet", choice.Label));
    }

    private async void SleepCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && ActiveMouseService is { } mouse && SleepCombo.SelectedItem is Choice<int> choice && choice.Value != mouse.Snapshot?.SleepSeconds)
            await ApplyMouseAsync(() => mouse.SetSleepSecondsAsync(choice.Value), Loc.F("SleepSet", choice.Label));
    }

    private async void LowBatteryCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && ActiveMouseService is { } mouse && LowBatteryCombo.SelectedItem is Choice<int> choice && choice.Value != mouse.Snapshot?.LowBatteryPercent)
            await ApplyMouseAsync(() => mouse.SetLowBatteryPercentAsync(choice.Value), Loc.F("LowBatterySet", choice.Label));
    }

    private async void ChemistryCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && ActiveMouseService is { } mouse && ChemistryCombo.SelectedItem is Choice<BatteryChemistry> choice && choice.Value != mouse.Snapshot?.Chemistry)
            await ApplyMouseAsync(() => mouse.SetChemistryAsync(choice.Value), Loc.F("BatteryTypeSet", choice.Label));
    }

    private async Task ApplyMouseAsync(Func<Task<string?>> write, string success)
    {
        var dev = ActiveDevice;
        var mouse = ActiveMouseService;
        if (dev is null || mouse is null) return;

        SetBusy(true);
        var error = await write();
        SetBusy(false);
        if (error is null) ShowMessage(success, MessageKind.Success);
        else ShowMessage(error, MessageKind.Error, autoHide: false);
        ShowMouseSnapshot(mouse.Snapshot, replaceStages: false);
        UpdateViperView(dev);
        RefreshDeviceVms();
    }

    private async void RefreshViper_Click(object sender, RoutedEventArgs e) => await RefreshActiveRazerAsync();

    // ======================== NOTHING / CMF AUDIO =============================

    private void UpdateCmfView(DeskDevice dev)
    {
        var svc = dev.Nothing;
        if (svc is null) return;

        var connected = svc.Connected;
        var s = svc.State;

        CmfHeaderName.Text = dev.DisplayName;
        ApplyHeaderArt(CmfHeaderImage, dev, connected, CmfHeaderFallback);
        var fwSuffix = connected && !string.IsNullOrEmpty(s.FirmwareVersion) ? $" · v{s.FirmwareVersion}" : string.Empty;
        CmfStatusText.Text = svc.StatusText + fwSuffix;
        CmfDisconnectButton.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        CmfConnectButton.Visibility = !connected && dev.Config.BluetoothAddress != 0 ? Visibility.Visible : Visibility.Collapsed;
        CmfOfflineHint.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        CmfControlsPanel.IsEnabled = connected;

        var supportsSpatial = dev.NothingSpec?.SupportsSpatial ?? true;
        var supportsPersonal = dev.NothingSpec?.SupportsPersonalSound ?? true;
        CmfSpatialSection.Visibility = supportsSpatial ? Visibility.Visible : Visibility.Collapsed;
        CmfPersonalRow.Visibility = supportsPersonal ? Visibility.Visible : Visibility.Collapsed;
        CmfPersonalDivider.Visibility = supportsPersonal ? Visibility.Visible : Visibility.Collapsed;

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

    private async void RefreshCmf_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveNothingService is { } svc) await svc.RefreshAsync();
    }

    private async void CmfDisconnect_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveNothingService is not { } svc) return;
        var ok = await svc.DisconnectAsync();
        ShowMessage(Loc.T(ok ? "DisconnectedToast" : "DisconnectFailed"), ok ? MessageKind.Info : MessageKind.Warning);
    }

    private async void CmfAncPill_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || ActiveNothingService is not { } svc) return;
        NothingAncMode mode;
        if (ReferenceEquals(sender, CmfAncOnPill)) mode = _lastCmfAncStrength;
        else if (ReferenceEquals(sender, CmfAncTransparencyPill)) mode = NothingAncMode.Transparency;
        else mode = NothingAncMode.Off;

        if (!await svc.SetAncModeAsync(mode))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void CmfAncStrengthSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        var index = Math.Clamp((int)Math.Round(e.NewValue), 0, CmfStrengthOrder.Length - 1);
        UpdateCmfStrengthTicks(index);
        if (_updating || ActiveNothingService is not { } svc) return;

        var mode = CmfStrengthOrder[index];
        _lastCmfAncStrength = mode;
        if (mode != svc.State.AncMode)
        {
            if (!await svc.SetAncModeAsync(mode))
                ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
        }
    }

    private async void CmfEqCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && ActiveNothingService is { } svc && CmfEqCombo.SelectedItem is Choice<NothingEqPreset> choice && choice.Value != svc.State.EqPreset)
        {
            if (!await svc.SetEqPresetAsync(choice.Value))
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
        if (_updating || ActiveNothingService is not { } svc) return;
        var mode = ReferenceEquals(sender, CmfSpatialConcertPill) ? NothingSpatialMode.Concert
            : ReferenceEquals(sender, CmfSpatialCinemaPill) ? NothingSpatialMode.Cinema
            : NothingSpatialMode.Off;

        if (mode != svc.State.SpatialMode)
        {
            if (!await svc.SetSpatialModeAsync(mode))
                ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
        }
    }

    private async void CmfPersonalSound_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveNothingService is { } svc && !await svc.SetPersonalSoundAsync(CmfPersonalSoundCheck.IsChecked == true))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void CmfLatency_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveNothingService is { } svc && !await svc.SetLowLatencyAsync(CmfLatencyCheck.IsChecked == true))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    // ======================== SAMSUNG GALAXY BUDS =============================

    private void UpdateBudsView(DeskDevice dev)
    {
        var svc = dev.Buds;
        if (svc is null) return;

        var connected = svc.Connected;
        var s = svc.State;

        BudsHeaderName.Text = dev.DisplayName;
        ApplyHeaderArt(BudsHeaderImage, dev, connected);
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

        ApplyBuiltInArt(BudsLeftImage, leftArtKey, leftActive, offlineOpacity: 0.36);
        BudsLeftBattery.Text = leftBat is { } lb ? Loc.Percent(lb) : "—";
        BudsLeftPlacement.Text = connected ? Loc.BudsPlacementName(s.PlacementLeft) : "—";
        AnimateBar(BudsLeftBar, leftBat ?? 0);
        SetBarBrush(BudsLeftBar, leftBat, _settings.AudioLowBatteryPercent, leftActive);

        ApplyBuiltInArt(BudsRightImage, rightArtKey, rightActive, offlineOpacity: 0.36);
        BudsRightBattery.Text = rightBat is { } rb ? Loc.Percent(rb) : "—";
        BudsRightPlacement.Text = connected ? Loc.BudsPlacementName(s.PlacementRight) : "—";
        AnimateBar(BudsRightBar, rightBat ?? 0);
        SetBarBrush(BudsRightBar, rightBat, _settings.AudioLowBatteryPercent, rightActive);

        ApplyBuiltInArt(BudsCaseImage, "buds2_case", caseActive, offlineOpacity: 0.40);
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

    private async void RefreshBuds_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveBudsService is { } svc) await svc.RefreshAsync();
    }

    private async void BudsDisconnect_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveBudsService is not { } svc) return;
        var ok = await svc.DisconnectAsync();
        ShowMessage(Loc.T(ok ? "DisconnectedToast" : "DisconnectFailed"), ok ? MessageKind.Info : MessageKind.Warning);
    }

    private async void BudsNoisePill_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || ActiveBudsService is not { } svc) return;
        var mode = ReferenceEquals(sender, BudsNoiseAncPill) ? BudsNoiseMode.Anc
            : ReferenceEquals(sender, BudsNoiseAmbientPill) ? BudsNoiseMode.Ambient
            : BudsNoiseMode.Off;

        if (!await svc.SetNoiseModeAsync(mode))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void BudsAmbientVolSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        var level = Math.Clamp((int)Math.Round(e.NewValue), 0, 2);
        UpdateBudsAmbientTicks(level);
        if (_updating || ActiveBudsService is not { } svc) return;

        if (level != svc.State.AmbientVolume)
        {
            if (!await svc.SetAmbientVolumeAsync(level))
                ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
        }
    }

    private async void BudsEqCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updating && ActiveBudsService is { } svc && BudsEqCombo.SelectedItem is Choice<BudsEqPreset> choice && choice.Value != svc.State.EqPreset)
        {
            if (!await svc.SetEqPresetAsync(choice.Value))
                ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
        }
    }

    private async void BudsGaming_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveBudsService is { } svc && !await svc.SetGamingModeAsync(BudsGamingCheck.IsChecked == true))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void BudsTouchLock_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveBudsService is { } svc && !await svc.SetTouchpadLockAsync(BudsTouchLockCheck.IsChecked == true))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void BudsSeamless_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveBudsService is { } svc && !await svc.SetSeamlessConnectionAsync(BudsSeamlessCheck.IsChecked == true))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void BudsFind_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveBudsService is not { } svc) return;
        var start = !svc.State.FindMyEarbudsActive;
        if (!await svc.SetFindMyEarbudsAsync(start))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    // ======================== SOUNDCORE HEADPHONES & EARBUDS ==================

    private Slider[] SoundcoreBandSliders => [ScBand0, ScBand1, ScBand2, ScBand3, ScBand4, ScBand5, ScBand6, ScBand7];
    private TextBlock[] SoundcoreBandLabels => [ScBandVal0, ScBandVal1, ScBandVal2, ScBandVal3, ScBandVal4, ScBandVal5, ScBandVal6, ScBandVal7];

    private void PopulateSoundcoreEqChoices(SoundcoreEqPresetSet set)
    {
        if (_scLoadedPresetSet == set && ScEqCombo.Items.Count > 0)
        {
            return;
        }
        _scLoadedPresetSet = set;
        var items = SoundcoreEqPresets.ForSet(set)
            .Select(p => new Choice<ushort>(p.Id, p.Label))
            .Append(new Choice<ushort>(SoundcoreProtocol.CustomEqPresetId, Loc.T("EqCustom")))
            .ToList();
        ScEqCombo.ItemsSource = items;
    }

    private static void SelectChoice<T>(ComboBox combo, T value)
    {
        if (combo.ItemsSource is not IEnumerable<Choice<T>> items) return;
        combo.SelectedItem = items.FirstOrDefault(c => EqualityComparer<T>.Default.Equals(c.Value, value));
    }

    /// <summary>
    /// Shows <c>Tag="divider"</c> borders only between two visible rows in a card's StackPanel,
    /// returning true if at least one non-divider row is visible.
    /// </summary>
    private static bool SyncDynamicCardDividers(StackPanel panel)
    {
        var seenVisibleRow = false;
        Border? pendingDivider = null;

        foreach (UIElement child in panel.Children)
        {
            if (child is Border b && Equals(b.Tag, "divider"))
            {
                b.Visibility = Visibility.Collapsed;
                if (seenVisibleRow)
                {
                    pendingDivider = b;
                }
                continue;
            }

            if (child.Visibility == Visibility.Visible)
            {
                if (pendingDivider is not null)
                {
                    pendingDivider.Visibility = Visibility.Visible;
                    pendingDivider = null;
                }
                seenVisibleRow = true;
            }
        }

        return seenVisibleRow;
    }

    private void UpdateSoundcoreView(DeskDevice dev)
    {
        var svc = dev.Soundcore;
        if (svc is null) return;

        var s = svc.State;
        var model = s.Model;
        var connected = svc.Connected;

        _updating = true;
        try
        {
            ScTitle.Text = dev.DisplayName;
            ScStatusText.Text = svc.StatusText;
            ScStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,
                connected ? "SystemFillColorSuccessBrush" : "TextFillColorDisabledBrush");
            ScHeroGlow.Opacity = connected ? 0.22 : 0.0;
            ApplyHeaderArt(ScHeroArt, dev, connected);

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
                AnimateBar(ScLeftBar, connected ? (s.BatteryLeft ?? 0) : 0);
                SetBarBrush(ScLeftBar, s.BatteryLeft, _settings.AudioLowBatteryPercent, connected);

                ScRightBatteryText.Text = connected && s.BatteryRight is { } r ? Loc.Percent(r) : "—";
                ScRightChargingText.Visibility = connected && s.IsChargingRight ? Visibility.Visible : Visibility.Collapsed;
                AnimateBar(ScRightBar, connected ? (s.BatteryRight ?? 0) : 0);
                SetBarBrush(ScRightBar, s.BatteryRight, _settings.AudioLowBatteryPercent, connected);

                var hasCase = model.CaseScale is not null;
                ScCasePanel.Visibility = hasCase ? Visibility.Visible : Visibility.Collapsed;
                ScCaseColumn.Width = hasCase ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
                if (hasCase)
                {
                    ScCaseBatteryText.Text = connected && s.BatteryCase is { } c ? Loc.Percent(c) : "—";
                    ScCaseChargingText.Visibility = connected && s.IsChargingCase ? Visibility.Visible : Visibility.Collapsed;
                    AnimateBar(ScCaseBar, connected ? (s.BatteryCase ?? 0) : 0);
                    SetBarBrush(ScCaseBar, s.BatteryCase, _settings.AudioLowBatteryPercent, connected);
                }
            }
            else
            {
                ScSingleBatteryPanel.Visibility = Visibility.Visible;
                ScEarbudsBatteryCard.Visibility = Visibility.Collapsed;
                ScBatteryText.Text = connected && s.BatterySingle is { } p ? Loc.Percent(p) : "—";
                ScChargingText.Visibility = connected && s.IsChargingSingle ? Visibility.Visible : Visibility.Collapsed;
                AnimateBar(ScBatteryBar, connected ? (s.BatterySingle ?? 0) : 0);
                SetBarBrush(ScBatteryBar, s.BatterySingle, _settings.AudioLowBatteryPercent, connected);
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
                    _scAncMaxLevel = Math.Max(2, model.Modes.MaxAncLevel);
                    if (!_scAncDragging)
                    {
                        _scAncLevel = Math.Clamp(s.AncLevel ?? _scAncMaxLevel, 1, _scAncMaxLevel);
                    }
                    ScAncLevelText.Text = Loc.F("SoundcoreLevel", _scAncLevel);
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

            ScExtrasSection.Visibility = SyncDynamicCardDividers(ScExtrasStack) ? Visibility.Visible : Visibility.Collapsed;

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
                SelectChoice(ScAutoOffCombo, choiceVal);
            }
            if (showVolLimit)
            {
                var enabled = s.VolumeLimitEnabled == true;
                ScVolLimitCheck.IsChecked = enabled;
                ScVolLimitDbCombo.IsEnabled = enabled;
                SelectChoice(ScVolLimitDbCombo, Math.Clamp(s.VolumeLimitDb ?? 90, 75, 100) / 5 * 5);
            }
            if (showTouchTone) ScTouchToneCheck.IsChecked = s.TouchTone == true;
            if (showLowBat) ScLowBatPromptCheck.IsChecked = s.LowBatteryPrompt == true;
            if (showInEar) ScInEarToneCheck.IsChecked = s.InEarTone == true;
            if (showFind) ScFindDeviceBtn.Content = Loc.T(s.FindDeviceActive ? "Stop" : "Start");

            ScDevicePrefsSection.Visibility = SyncDynamicCardDividers(ScDevicePrefsStack) ? Visibility.Visible : Visibility.Collapsed;

            // Equalizer (firmware-aware presets + 8-band Custom EQ)
            ScEqSection.Visibility = model.SupportsEq ? Visibility.Visible : Visibility.Collapsed;
            if (model.Eq is { } eq)
            {
                var resolvedSet = SoundcoreEqPresets.ResolvePresetSet(eq, s.FirmwareVersion);
                PopulateSoundcoreEqChoices(resolvedSet);
                var activePreset = s.EqPresetId ?? 0;
                SelectChoice(ScEqCombo, activePreset);

                var sliders = SoundcoreBandSliders;
                var labels = SoundcoreBandLabels;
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

        var steps = Math.Max(2, _scAncMaxLevel);
        var current = Math.Clamp(_scAncLevel, 1, steps);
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
        var steps = Math.Max(2, _scAncMaxLevel);
        const double padX = 16.0;
        var span = Math.Max(1.0, ScAncDotCanvas.ActualWidth - 2 * padX);
        var ratio = Math.Clamp((x - padX) / span, 0.0, 1.0);
        return Math.Clamp((int)Math.Round(ratio * (steps - 1)) + 1, 1, steps);
    }

    private void SelectAncDotLevel(int level, bool sendNow)
    {
        if (_updating || ActiveSoundcoreService is not { } svc) return;
        var clamped = Math.Clamp(level, 1, Math.Max(2, _scAncMaxLevel));
        if (clamped == _scAncLevel && !sendNow) return;

        _scAncLevel = clamped;
        ScAncLevelText.Text = Loc.F("SoundcoreLevel", clamped);
        RenderAncDotSlider();

        _scAncLevelDebounce.Stop();
        if (sendNow)
        {
            _ = SendAncDotLevelAsync(svc, clamped);
        }
        else
        {
            _scAncLevelDebounce.Start();
        }
    }

    private async Task SendAncDotLevelAsync(SoundcoreService svc, int level)
    {
        if (!await svc.SetAncLevelAsync(level))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private void ScAncDotCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => RenderAncDotSlider();

    private void ScAncDotCanvas_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_updating || ActiveSoundcoreService is null) return;
        _scAncDragging = true;
        ScAncDotCanvas.CaptureMouse();
        var step = HitTestAncDotStep(e.GetPosition(ScAncDotCanvas).X);
        SelectAncDotLevel(step, sendNow: false);
    }

    private void ScAncDotCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_scAncDragging || e.LeftButton != MouseButtonState.Pressed) return;
        var step = HitTestAncDotStep(e.GetPosition(ScAncDotCanvas).X);
        SelectAncDotLevel(step, sendNow: false);
    }

    private void ScAncDotCanvas_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_scAncDragging) return;
        _scAncDragging = false;
        ScAncDotCanvas.ReleaseMouseCapture();
        var step = HitTestAncDotStep(e.GetPosition(ScAncDotCanvas).X);
        SelectAncDotLevel(step, sendNow: true);
    }

    private short[] ReadSoundcoreBandSliders()
    {
        var sliders = SoundcoreBandSliders;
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
        if (ActiveSoundcoreService is { } svc) await svc.RefreshAsync();
    }

    private async void ScDisconnect_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveSoundcoreService is not { } svc) return;
        var ok = await svc.DisconnectAsync();
        ShowMessage(Loc.T(ok ? "DisconnectedToast" : "DisconnectFailed"), ok ? MessageKind.Info : MessageKind.Warning);
    }

    private async void ScAmbient_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || ActiveSoundcoreService is not { } svc) return;
        var mode = ReferenceEquals(sender, ScAncBtn) ? SoundcoreAmbientMode.NoiseCanceling
            : ReferenceEquals(sender, ScTransBtn) ? SoundcoreAmbientMode.Transparency
            : SoundcoreAmbientMode.Normal;
        if (!await svc.SetAmbientModeAsync(mode))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void ScSubMode_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || ActiveSoundcoreService is not { } svc) return;
        var sub = ReferenceEquals(sender, ScOutdoorBtn) ? SoundcoreAncSubMode.Outdoor
            : ReferenceEquals(sender, ScIndoorBtn) ? SoundcoreAncSubMode.Indoor
            : SoundcoreAncSubMode.Transport;
        if (!await svc.SetAncSubModeAsync(sub))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void ScAncKind_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || ActiveSoundcoreService is not { } svc) return;
        var kind = ReferenceEquals(sender, ScAdaptiveBtn) ? SoundcoreAncModeKind.Adaptive : SoundcoreAncModeKind.Manual;
        if (!await svc.SetAncModeKindAsync(kind))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void ScTransMode_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || ActiveSoundcoreService is not { } svc) return;
        var mode = ReferenceEquals(sender, ScTransVocalBtn)
            ? SoundcoreTransparencyMode.VocalMode
            : SoundcoreTransparencyMode.FullyTransparent;
        if (!await svc.SetTransparencyModeAsync(mode))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void ScWindNoise_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || ActiveSoundcoreService is not { } svc) return;
        if (!await svc.SetWindNoiseAsync(ScWindNoiseCheck.IsChecked == true))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void ScGaming_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || ActiveSoundcoreService is not { } svc) return;
        if (!await svc.SetGamingModeAsync(ScGamingCheck.IsChecked == true))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void ScDual_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || ActiveSoundcoreService is not { } svc) return;
        if (!await svc.SetDualConnectionAsync(ScDualCheck.IsChecked == true))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void ScWearing_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || ActiveSoundcoreService is not { } svc) return;
        if (!await svc.SetWearingDetectionAsync(ScWearingCheck.IsChecked == true))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void ScSoundField_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || ActiveSoundcoreService is not { } svc) return;
        if (!await svc.SetSoundFieldAsync(ScSoundFieldCheck.IsChecked == true))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void ScEasyChat_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || ActiveSoundcoreService is not { } svc) return;
        if (!await svc.SetEasyChatAsync(ScEasyChatCheck.IsChecked == true))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void ScVoicePickup_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || ActiveSoundcoreService is not { } svc) return;
        if (!await svc.SetVoicePickupAsync(ScVoicePickupCheck.IsChecked == true))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void ScLdac_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || ActiveSoundcoreService is not { } svc) return;
        if (!await svc.SetLdacAsync(ScLdacCheck.IsChecked == true))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void ScAutoOffCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || ActiveSoundcoreService is not { } svc || ScAutoOffCombo.SelectedItem is not Choice<int> choice) return;
        var enabled = choice.Value >= 0;
        var idx = enabled ? choice.Value : (svc.State.AutoPowerOffDurationIndex ?? 2);
        if (!await svc.SetAutoPowerOffAsync(enabled, idx))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void ScVolLimit_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || ActiveSoundcoreService is not { } svc) return;
        var enabled = ScVolLimitCheck.IsChecked == true;
        var db = ScVolLimitDbCombo.SelectedItem is Choice<int> c ? c.Value : (svc.State.VolumeLimitDb ?? 90);
        ScVolLimitDbCombo.IsEnabled = enabled;
        if (!await svc.SetVolumeLimitAsync(enabled, db))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void ScVolLimitDbCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || ActiveSoundcoreService is not { } svc || ScVolLimitDbCombo.SelectedItem is not Choice<int> choice) return;
        var enabled = ScVolLimitCheck.IsChecked == true;
        if (!await svc.SetVolumeLimitAsync(enabled, choice.Value))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void ScTouchTone_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || ActiveSoundcoreService is not { } svc) return;
        if (!await svc.SetTouchToneAsync(ScTouchToneCheck.IsChecked == true))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void ScLowBatPrompt_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || ActiveSoundcoreService is not { } svc) return;
        if (!await svc.SetLowBatteryPromptAsync(ScLowBatPromptCheck.IsChecked == true))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void ScInEarTone_Click(object sender, RoutedEventArgs e)
    {
        if (_updating || ActiveSoundcoreService is not { } svc) return;
        if (!await svc.SetInEarToneAsync(ScInEarToneCheck.IsChecked == true))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void ScFindDevice_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveSoundcoreService is not { } svc) return;
        var start = !svc.State.FindDeviceActive;
        if (!await svc.SetFindDeviceAsync(start))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    private async void ScEqCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || ActiveSoundcoreService is not { } svc || ScEqCombo.SelectedItem is not Choice<ushort> choice) return;

        if (choice.Value == SoundcoreProtocol.CustomEqPresetId)
        {
            var bands = ReadSoundcoreBandSliders();
            if (!await svc.SetCustomEqAsync(bands))
                ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
        }
        else if (!await svc.SetEqPresetAsync(choice.Value))
        {
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
        }
    }

    private void ScBandSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updating || ActiveSoundcoreService is null) return;
        var sliders = SoundcoreBandSliders;
        var labels = SoundcoreBandLabels;
        for (var i = 0; i < 8; i++)
        {
            labels[i].Text = FormatDb(sliders[i].Value);
        }
        _updating = true;
        SelectChoice(ScEqCombo, SoundcoreProtocol.CustomEqPresetId);
        _updating = false;

        _scEqDebounce.Stop();
        _scEqDebounce.Start();
    }

    private async void ScEqResetFlat_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveSoundcoreService is not { } svc) return;
        _updating = true;
        var sliders = SoundcoreBandSliders;
        var labels = SoundcoreBandLabels;
        for (var i = 0; i < 8; i++)
        {
            sliders[i].Value = 0;
            labels[i].Text = "0 dB";
        }
        SelectChoice(ScEqCombo, SoundcoreProtocol.CustomEqPresetId);
        _updating = false;

        if (!await svc.SetCustomEqAsync(new short[8]))
            ShowMessage(Loc.T("CommandFailed"), MessageKind.Error);
    }

    // ======================== GENERIC BLUETOOTH ===============================

    private void UpdateGenericBtView(DeskDevice dev)
    {
        var svc = dev.GenericBt;
        if (svc is null) return;

        var connected = svc.Connected;
        GenericBtHeaderName.Text = dev.DisplayName;
        GenericBtStatusText.Text = svc.StatusText;
        ApplyHeaderArt(GenericBtHeaderImage, dev, connected, GenericBtHeaderFallback);
        GenericBtDisconnectButton.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        GenericBtConnectButton.Visibility = !connected && dev.Config.BluetoothAddress != 0 ? Visibility.Visible : Visibility.Collapsed;
        GenericBtOfflineHint.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        GenericBtAddressText.Text = dev.BluetoothAddressFormatted;

        var bat = connected ? svc.BatteryPercent : null;
        GenericBtBatteryText.Text = bat is { } p ? Loc.Percent(p) : "—";
        GenericBtBatteryText.Opacity = bat is not null ? 1.0 : 0.5;
        AnimateBar(GenericBtBatteryBar, bat ?? 0);
        SetBarBrush(GenericBtBatteryBar, bat, _settings.AudioLowBatteryPercent, connected);
        GenericBtBatteryHint.Visibility = connected && bat is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void RefreshGenericBt_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveGenericBtService is { } svc) await svc.RefreshAsync();
    }

    private async void GenericBtDisconnect_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveGenericBtService is not { } svc) return;
        var ok = await svc.DisconnectAsync();
        ShowMessage(Loc.T(ok ? "DisconnectedToast" : "DisconnectFailed"), ok ? MessageKind.Info : MessageKind.Warning);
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
            catch (UpdateIntegrityException)
            {
                ShowMessage(Loc.T("UpdateChecksumFallback"), MessageKind.Warning, autoHide: false);
                UpdateUpdateView();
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

    private void DebugLog_Click(object sender, RoutedEventArgs e) => ShowDebugLogPreviewDialog();

    private void ShowDebugLogPreviewDialog()
    {
        var dialog = new Window
        {
            Title = Loc.T("DebugLog"),
            Owner = this,
            Width = 680,
            Height = 490,
            MinWidth = 520,
            MinHeight = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            ResizeMode = ResizeMode.CanResize,
        };
        dialog.SetResourceReference(BackgroundProperty, "ApplicationPageBackgroundThemeBrush");
        dialog.SetResourceReference(ForegroundProperty, "TextFillColorPrimaryBrush");

        var root = new Grid { Margin = new Thickness(18) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var subtitle = new TextBlock
        {
            Text = Loc.T("DebugLogHint"),
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        };
        subtitle.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        Grid.SetRow(subtitle, 0);
        root.Children.Add(subtitle);

        var previewBox = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New"),
            FontSize = 11.5,
            TextWrapping = TextWrapping.NoWrap,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(10, 8, 10, 8),
        };
        Grid.SetRow(previewBox, 1);
        root.Children.Add(previewBox);

        var rawPanel = new StackPanel { Margin = new Thickness(0, 10, 0, 12) };
        var rawCheck = new CheckBox
        {
            Content = Loc.T("IncludeRawFrames"),
            IsChecked = false,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var rawWarning = new TextBlock
        {
            Text = Loc.T("IncludeRawFramesWarning"),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(24, 3, 0, 0),
        };
        rawWarning.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCautionBrush");
        rawPanel.Children.Add(rawCheck);
        rawPanel.Children.Add(rawWarning);
        Grid.SetRow(rawPanel, 2);
        root.Children.Add(rawPanel);

        void RefreshPreview() =>
            previewBox.Text = DeviceLog.BuildDiagnosticReport(_settings, _devices.Devices, rawCheck.IsChecked == true);

        rawCheck.Checked += (_, _) => RefreshPreview();
        rawCheck.Unchecked += (_, _) => RefreshPreview();
        RefreshPreview();

        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        var copyBtn = new Button
        {
            Content = Loc.T("CopyToClipboard"),
            Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(0, 0, 8, 0),
        };
        copyBtn.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(previewBox.Text);
                ShowMessage(Loc.T("CopiedDebugLog"), MessageKind.Success);
            }
            catch (Exception ex)
            {
                ShowMessage(ex.Message, MessageKind.Warning);
            }
        };
        var closeBtn = new Button
        {
            Content = Loc.T("Close"),
            Padding = new Thickness(14, 6, 14, 6),
            IsCancel = true,
        };
        closeBtn.Click += (_, _) => dialog.Close();

        btnRow.Children.Add(copyBtn);
        btnRow.Children.Add(closeBtn);
        Grid.SetRow(btnRow, 3);
        root.Children.Add(btnRow);

        dialog.Content = root;
        dialog.ShowDialog();
    }

    private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || ThemeCombo.SelectedItem is not Choice<AppTheme> choice) return;
        _settings.Theme = choice.Value;
        _settings.Save();
        ThemeManager.Apply(choice.Value);
        RefreshDeviceVms();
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
        if (_updating || TrayPinCombo.SelectedItem is not Choice<string?> choice) return;
        _settings.TrayPinnedDeviceId = choice.Value;
        _settings.TrayPinnedDevice = TrayPinnedDevice.None;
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

    private void OpenEventLog_Click(object sender, RoutedEventArgs e) =>
        OpenLogFile(HidEventListener.LogPath, "NoEventsYet");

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
        var mouse = ActiveMouseService;
        ViperSettingsPanel.IsEnabled = !busy && mouse is { Connected: true, Snapshot: not null };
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

    private enum PageMode { Home, Device, AddDevice, Profiles, Settings }
    private enum MessageKind { Info, Success, Warning, Error }

    private sealed record Choice<T>(T Value, string Label);
}
