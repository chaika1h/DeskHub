using System.Collections.ObjectModel;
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
using DeskHub.Core.Profiles;
using DeskHub.Core.Soundcore;
using DeskHub.Native;
using DeskHub.Pages;
using DeskHub.Services;

namespace DeskHub;

public partial class MainWindow : Window, IPageHost
{
    private static readonly Duration PageDuration = TimeSpan.FromMilliseconds(200);
    private static readonly Duration RevealDuration = TimeSpan.FromMilliseconds(170);

    private readonly AppSettings _settings;
    private readonly DeviceManager _devices;
    private readonly ObservableCollection<DeviceTileVm> _deviceVms = [];
    private readonly DispatcherTimer _messageTimer;

    private PageMode _currentMode = PageMode.Home;
    private string? _activeDeviceId;
    private bool _sidebarExpanded = true;
    private MessageKind _lastKind;

    internal MainWindow(AppSettings settings, DeviceManager devices)
    {
        _settings = settings;
        _devices = devices;
        InitializeComponent();

        SourceInitialized += (_, _) => ApplyBackdrop();
        StateChanged += (_, _) => UpdateWindowChromeState();
        Activated += (_, _) =>
        {
            TitleCaption.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            _devices.RequestQuickSyncAll();
        };
        Deactivated += (_, _) => TitleCaption.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorDisabledBrush");

        var app = (App)Application.Current;
        SidebarDevicesList.ItemsSource = _deviceVms;
        HomePage.Initialize(_devices, this, _deviceVms, app.Audio);
        GenericBtPage.Initialize(_settings, this);
        AddDevicePage.Initialize(_devices, this);
        LogitechPage.Initialize(_settings, this);
        ProfilesPage.Initialize(_settings, this);
        SettingsPage.Initialize(_settings, _devices, this);
        ViperPage.Initialize(this);
        CmfPage.Initialize(_settings, this);
        BudsPage.Initialize(_settings, this);
        SoundcorePage.Initialize(_settings, this);

        _messageTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _messageTimer.Tick += (_, _) =>
        {
            _messageTimer.Stop();
            MessageBar.Visibility = Visibility.Collapsed;
        };

        PopulateChoices();
        SettingsPage.UpdateInstallCard();
        SettingsPage.LoadSettingsControls();

        _devices.RosterChanged += OnRosterChanged;
        _devices.DeviceUpdated += OnDeviceUpdated;
        app.AvailableUpdateChanged += OnAvailableUpdateChanged;
        app.Profiles.Changed += OnActiveProfileChanged;
        app.Audio.AudioDevicesChanged += OnAudioDevicesChanged;
        Loc.Changed += OnLanguageChanged;
        Closed += (_, _) =>
        {
            _messageTimer.Stop();
            CmfPage.StopTimers();
            BudsPage.StopTimers();
            SoundcorePage.StopTimers();
            _devices.RosterChanged -= OnRosterChanged;
            _devices.DeviceUpdated -= OnDeviceUpdated;
            app.AvailableUpdateChanged -= OnAvailableUpdateChanged;
            app.Profiles.Changed -= OnActiveProfileChanged;
            app.Audio.AudioDevicesChanged -= OnAudioDevicesChanged;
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

        var dark = ThemeManager.IsDark ? 1 : 0;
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
            _ = AddDevicePage.ScanAsync();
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
        ViperPage.ResetLoadedDevice();
        SwitchPage(PageMode.Device, dev.Id);
        UpdateActiveDevicePage(replaceStages: true);
        if (!triggerIo)
        {
            return;
        }
        if (dev.Kind == DeviceKind.RazerMouse)
        {
            _ = ViperPage.RefreshAsync(dev);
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

    // ---- IPageHost -----------------------------------------------------------

    string? IPageHost.ActiveDeviceId => _activeDeviceId;
    void IPageHost.NavigateToHome() => NavigateToHome();
    void IPageHost.NavigateToDevice(string deviceId) => NavigateToDevice(deviceId);
    void IPageHost.NavigateToAddDevice() => NavigateToAddDevice();
    void IPageHost.NavigateToProfiles() => NavigateToProfiles();
    void IPageHost.NavigateToSettings() => NavigateToSettings();

    void IPageHost.ShowBannerMessage(string text, PageMessageKind kind, bool autoHide) =>
        ShowMessage(text, kind switch
        {
            PageMessageKind.Success => MessageKind.Success,
            PageMessageKind.Warning => MessageKind.Warning,
            PageMessageKind.Error => MessageKind.Error,
            _ => MessageKind.Info,
        }, autoHide);

    void IPageHost.ClearWarningBanner()
    {
        if (MessageBar.Visibility == Visibility.Visible && _lastKind == MessageKind.Warning)
        {
            MessageBar.Visibility = Visibility.Collapsed;
        }
    }

    void IPageHost.OpenCustomizeDeviceMenu(Button anchor) => OpenCustomizeDeviceMenuCore(anchor);
    void IPageHost.RefreshAllViews() => UpdateAllViews();
    void IPageHost.RefreshDeviceTiles() => RefreshDeviceVms();
    Task IPageHost.ConnectActiveDeviceAsync(Button button) => ConnectActiveDeviceCoreAsync(button);
    Task IPageHost.RefreshAllAsync() => RefreshAllCoreAsync();
    Task IPageHost.DownloadAndApplyUpdateAsync() => RunUpdateActionAsync();

    internal void NavigateToProfiles()
    {
        SwitchPage(PageMode.Profiles, null);
        UpdateProfilesPage();
    }

    private void NavProfiles_Click(object sender, RoutedEventArgs e) => NavigateToProfiles();

    private void OnActiveProfileChanged(object? sender, EventArgs e)
    {
        var active = ((App)Application.Current).Profiles.ActiveProfile;
        Dispatcher.BeginInvoke(() =>
        {
            NavProfilesDot.Visibility = active is not null ? Visibility.Visible : Visibility.Collapsed;
            HomePage.UpdateNowStrip();
            if (_currentMode == PageMode.Profiles)
            {
                ProfilesPage.UpdateView();
            }
        });
    }

    private void OnAudioDevicesChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() => HomePage.RefreshAudioEndpoints());
    }

    private void UpdateProfilesPage()
    {
        var active = ((App)Application.Current).Profiles.ActiveProfile;
        NavProfilesDot.Visibility = active is not null ? Visibility.Visible : Visibility.Collapsed;
        ProfilesPage.UpdateView();
    }

    private async Task ConnectActiveDeviceCoreAsync(Button btn)
    {
        if (ActiveDevice is not { } dev) return;
        btn.IsEnabled = false;
        btn.Content = Loc.T("Connecting");
        try
        {
            var ok = await dev.ConnectAsync();
            if (!ok)
            {
                ShowMessage(Loc.T("CommandFailed"), MessageKind.Warning);
            }
        }
        finally
        {
            btn.Content = Loc.T("Connect");
            btn.IsEnabled = true;
        }
    }

    // ---- roster & live updates -----------------------------------------------

    private void OnRosterChanged(object? sender, EventArgs e)
    {
        RebuildDeviceVms();
        SettingsPage.PopulateTrayPinChoices();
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
        HomePage.UpdateNowStrip();

        if (_currentMode == PageMode.Device && _activeDeviceId == device.Id)
        {
            if (device.Kind == DeviceKind.RazerMouse)
            {
                ExperimentalBanner.Visibility = !device.IsVerified ? Visibility.Visible : Visibility.Collapsed;
                ViperPage.UpdateFromLiveEvent(device);
            }
            else
            {
                UpdateActiveDevicePage(replaceStages: false);
            }
        }
    }

    private void RebuildDeviceVms()
    {
        _deviceVms.Clear();
        var count = _devices.Devices.Count;
        for (var i = 0; i < count; i++)
        {
            var dev = _devices.Devices[i];
            var vm = new DeviceTileVm(dev);
            vm.Refresh(_currentMode == PageMode.Device && _activeDeviceId == dev.Id, _sidebarExpanded);
            vm.SetListPosition(i, count);
            _deviceVms.Add(vm);
        }

        HomePage.UpdateLayoutForCount(_deviceVms.Count);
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
        HomePage.RefreshAudioEndpoints();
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
                ViperPage.UpdateView(dev, replaceStages);
                break;
            case DeviceKind.LogitechMouse:
                LogitechPage.UpdateView(dev);
                break;
            case DeviceKind.NothingAudio:
                CmfPage.UpdateView(dev);
                break;
            case DeviceKind.SamsungBuds:
                BudsPage.UpdateView(dev);
                break;
            case DeviceKind.SoundcoreAudio:
                SoundcorePage.UpdateView(dev);
                break;
            default:
                GenericBtPage.UpdateView(dev);
                break;
        }
    }

    private async Task RefreshAllCoreAsync()
    {
        await ((App)Application.Current).RefreshAllDevicesAsync();
        await RefreshActiveRazerIfSelectedAsync();
    }

    private Task RefreshActiveRazerIfSelectedAsync() =>
        ActiveDevice is { Kind: DeviceKind.RazerMouse } dev ? ViperPage.RefreshAsync(dev) : Task.CompletedTask;

    // ---- Device customization menu (Rename, Art, Reorder, Remove) ------------

    private void OpenCustomizeDeviceMenuCore(Button anchor)
    {
        var dev = ActiveDevice;
        if (dev is null) return;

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

        menu.Items.Add(new Separator());
        var showOnHomeItem = new MenuItem
        {
            Header = Loc.T("ShowOnHome"),
            IsCheckable = true,
            IsChecked = !dev.HiddenOnHome,
        };
        showOnHomeItem.Click += (_, _) => _devices.SetHiddenOnHome(dev.Id, !showOnHomeItem.IsChecked);
        menu.Items.Add(showOnHomeItem);

        if (count > 1)
        {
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

    private void PopulateChoices()
    {
        ViperPage.PopulateChoices();
        CmfPage.PopulateChoices();
        BudsPage.PopulateChoices();
        SoundcorePage.PopulateChoices();
        SettingsPage.PopulateChoices();
        UpdateAllViews();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        SoundcorePage.ResetPresetCache();
        SettingsPage.UpdateInstallCard();
        PopulateChoices();
        SettingsPage.UpdateHotkeyButtons();
        if (_currentMode == PageMode.Profiles)
        {
            UpdateProfilesPage();
        }
        ViperPage.Renumber();
        UpdateAllViews();
        UpdateUpdateView();
        if (_currentMode == PageMode.AddDevice)
        {
            _ = AddDevicePage.ScanAsync();
        }
        MessageBar.Visibility = Visibility.Collapsed;
    }

    // ======================== APP UPDATES =====================================

    private void OnAvailableUpdateChanged(object? sender, EventArgs e) => UpdateUpdateView();

    private void UpdateUpdateView()
    {
        var available = ((App)Application.Current).AvailableUpdate;
        NavSettingsDot.Visibility = available is not null ? Visibility.Visible : Visibility.Collapsed;
        HomePage.SetUpdateBanner(available);
        SettingsPage.SetUpdateState(available);
    }

    private async Task RunUpdateActionAsync()
    {
        var app = (App)Application.Current;
        if (app.AvailableUpdate is not null)
        {
            SettingsPage.SetUpdateDownloading(null);
            HomePage.SetUpdateDownloading(null);
            try
            {
                var progress = new Progress<int>(pct =>
                {
                    var label = Loc.F("DownloadingUpdate", pct);
                    SettingsPage.SetUpdateDownloading(label);
                    HomePage.SetUpdateDownloading(label);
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

        SettingsPage.SetUpdateChecking();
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

    private void DebugLog_Click(object sender, RoutedEventArgs e) => SettingsPage.ShowDebugLogPreviewDialog();

    // ---- helpers -------------------------------------------------------------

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
}
