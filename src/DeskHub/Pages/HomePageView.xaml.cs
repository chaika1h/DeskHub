using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using DeskHub.Core.Devices;
using DeskHub.Native;
using DeskHub.Services;

namespace DeskHub.Pages;

public partial class HomePageView : UserControl
{
    public static readonly DependencyProperty HomeColumnsProperty = DependencyProperty.Register(
        nameof(HomeColumns), typeof(int), typeof(HomePageView), new PropertyMetadata(3));

    public static readonly DependencyProperty EditModeVisibilityProperty = DependencyProperty.Register(
        nameof(EditModeVisibility), typeof(Visibility), typeof(HomePageView), new PropertyMetadata(Visibility.Collapsed));

    public static readonly DependencyProperty NormalModeVisibilityProperty = DependencyProperty.Register(
        nameof(NormalModeVisibility), typeof(Visibility), typeof(HomePageView), new PropertyMetadata(Visibility.Visible));

    private DeviceManager? _devices;
    private AudioEndpointService? _audio;
    private IPageHost? _host;
    private ObservableCollection<DeviceTileVm>? _deviceVms;
    private ListCollectionView? _homeView;
    private int _totalCount;
    private List<AudioPlaybackDevice> _endpoints = [];
    private bool _updating;

    public HomePageView()
    {
        InitializeComponent();
    }

    public int HomeColumns
    {
        get => (int)GetValue(HomeColumnsProperty);
        set => SetValue(HomeColumnsProperty, value);
    }

    /// <summary>Visible on each card only while editing the Home layout (move / show-hide buttons).</summary>
    public Visibility EditModeVisibility
    {
        get => (Visibility)GetValue(EditModeVisibilityProperty);
        private set => SetValue(EditModeVisibilityProperty, value);
    }

    /// <summary>Visible on each card only outside edit mode (the navigation chevron).</summary>
    public Visibility NormalModeVisibility
    {
        get => (Visibility)GetValue(NormalModeVisibilityProperty);
        private set => SetValue(NormalModeVisibilityProperty, value);
    }

    internal bool IsEditMode { get; private set; }

    internal void Initialize(DeviceManager devices, IPageHost host, ObservableCollection<DeviceTileVm> deviceVms, AudioEndpointService? audio = null)
    {
        _devices = devices;
        _audio = audio;
        _host = host;
        _deviceVms = deviceVms;

        // The sidebar shares deviceVms, so Home filters through its own view instead of the default one:
        // cards hidden on Home disappear here only, and reappear (dimmed) while editing.
        _homeView = new ListCollectionView(deviceVms)
        {
            Filter = item => IsEditMode || item is DeviceTileVm { IsHiddenOnHome: false },
        };
        HomeDevicesList.ItemsSource = _homeView;
    }

    internal void UpdateLayoutForCount(int totalCount)
    {
        _totalCount = totalCount;
        if (totalCount == 0 && IsEditMode)
        {
            SetEditMode(false);
            return;
        }
        RefreshHomeLayout();
    }

    /// <summary>Enters or leaves Home edit mode, where every card (hidden ones dimmed) shows move and show/hide buttons.</summary>
    internal void SetEditMode(bool editing)
    {
        IsEditMode = editing && _totalCount > 0;
        EditModeVisibility = IsEditMode ? Visibility.Visible : Visibility.Collapsed;
        NormalModeVisibility = IsEditMode ? Visibility.Collapsed : Visibility.Visible;
        HomeEditIcon.Text = IsEditMode ? "" : "";
        HomeEditLabel.SetResourceReference(TextBlock.TextProperty, IsEditMode ? "S.DoneEditingHome" : "S.EditHome");
        _homeView?.Refresh();
        RefreshHomeLayout();
    }

    private void RefreshHomeLayout()
    {
        var visibleCount = _homeView?.Count ?? _totalCount;
        var hiddenCount = _deviceVms?.Count(vm => vm.IsHiddenOnHome) ?? 0;

        HomeColumns = visibleCount switch
        {
            <= 1 => 1,
            2 => 2,
            _ => 3,
        };
        HomeEmptyCard.Visibility = _totalCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        HomeDevicesList.Visibility = visibleCount == 0 ? Visibility.Collapsed : Visibility.Visible;
        HomeEditButton.Visibility = _totalCount > 0 ? Visibility.Visible : Visibility.Collapsed;

        HomeHiddenCountRun.Text = hiddenCount.ToString(System.Globalization.CultureInfo.CurrentCulture);
        HomeHiddenHint.Visibility = !IsEditMode && hiddenCount > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void HomeEdit_Click(object sender, RoutedEventArgs e) => SetEditMode(!IsEditMode);

    private void HomeCardMoveEarlier_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DeviceTileVm vm })
        {
            _devices?.MoveDevice(vm.Id, -1);
        }
    }

    private void HomeCardMoveLater_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DeviceTileVm vm })
        {
            _devices?.MoveDevice(vm.Id, +1);
        }
    }

    private void HomeCardToggleHidden_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DeviceTileVm vm })
        {
            _devices?.SetHiddenOnHome(vm.Id, !vm.IsHiddenOnHome);
        }
    }


    internal void SetUpdateBanner(UpdateRelease? release)
    {
        if (release is not null)
        {
            HomeUpdateBanner.Visibility = Visibility.Visible;
            HomeUpdateText.Text = Loc.F("UpdateAvailable", release.TagName);
            HomeUpdateButton.Content = Loc.T("DownloadUpdate");
            HomeUpdateButton.IsEnabled = true;
        }
        else
        {
            HomeUpdateBanner.Visibility = Visibility.Collapsed;
        }
    }

    internal void SetUpdateDownloading(string? label)
    {
        HomeUpdateButton.IsEnabled = false;
        if (label is not null)
        {
            HomeUpdateButton.Content = label;
        }
    }

    private void AddDevice_Click(object sender, RoutedEventArgs e) => _host?.NavigateToAddDevice();

    private async void RefreshAll_Click(object sender, RoutedEventArgs e)
    {
        if (_host is not null)
        {
            await _host.RefreshAllAsync();
        }
    }

    private async void UpdateAction_Click(object sender, RoutedEventArgs e)
    {
        if (_host is not null)
        {
            await _host.DownloadAndApplyUpdateAsync();
        }
    }

    private void HomeDevice_Click(object sender, RoutedEventArgs e)
    {
        if (IsEditMode)
        {
            // While editing, a card click would navigate away mid-edit; the card's own buttons do the work.
            return;
        }
        if (!ReferenceEquals(e.Source, sender))
        {
            // A quick control inside the card raised this Click as it bubbled up; it isn't a card click.
            return;
        }
        if (sender is FrameworkElement { DataContext: DeviceTileVm vm })
        {
            _host?.NavigateToDevice(vm.Id);
        }
    }

    // ---- "Now" strip: audio output, connected devices, active Auto-Profile ----

    /// <summary>Re-reads the Windows playback devices, then refreshes the now strip and card output badges.</summary>
    internal void RefreshAudioEndpoints()
    {
        _endpoints = _audio?.GetPlaybackDevices() ?? [];
        UpdateNowStrip();
    }

    internal void UpdateNowStrip()
    {
        if (_devices is null)
        {
            return;
        }

        var all = _devices.Devices;
        var connected = all.Count(d => d.Connected);
        if (all.Count > 0)
        {
            HomeSubtitleText.Text = Loc.F("HomeConnectedCount", connected, all.Count);
        }
        else
        {
            HomeSubtitleText.SetResourceReference(TextBlock.TextProperty, "S.HomeSubtitle");
        }

        _updating = true;
        try
        {
            HomeOutputCombo.ItemsSource = _endpoints;
            HomeOutputCombo.SelectedItem = _endpoints.FirstOrDefault(e => e.IsDefault);
            HomeOutputCombo.IsEnabled = _endpoints.Count > 1;
            HomeOutputCombo.Visibility = _endpoints.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _updating = false;
        }

        if (_deviceVms is not null && _audio is not null)
        {
            foreach (var vm in _deviceVms)
            {
                var isOutput = vm.Device.Connected && vm.Device.IsBluetoothAudio &&
                               _audio.FindMatchingEndpoint(vm.Device, _endpoints) is { IsDefault: true };
                vm.SetActiveOutput(isOutput);
            }
        }

        var active = (Application.Current as App)?.Profiles?.ActiveProfile;
        HomeProfileRow.Visibility = active is not null ? Visibility.Visible : Visibility.Collapsed;
        HomeProfileText.Text = active is not null ? Loc.F("HomeProfileActive", active.Name) : string.Empty;
    }

    private void HomeOutputCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || _audio is null || HomeOutputCombo.SelectedItem is not AudioPlaybackDevice chosen || chosen.IsDefault)
        {
            return;
        }
        if (!_audio.SetDefaultPlaybackDevice(chosen.Id))
        {
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
        }
        RefreshAudioEndpoints();
    }

    private async void HomeProfileRevert_Click(object sender, RoutedEventArgs e)
    {
        if ((Application.Current as App)?.Profiles is { } profiles)
        {
            await profiles.ForceRevertAsync();
        }
        UpdateNowStrip();
    }

    // ---- Card quick controls (every handler marks the Click handled so the card doesn't also navigate) ----

    private async void HomeCardNoise_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { DataContext: DeviceTileVm vm, Tag: string tag } || vm.Device.Anc is not { } anc)
        {
            return;
        }
        var mode = tag switch
        {
            "Anc" => NoiseControlMode.Anc,
            "Ambient" => NoiseControlMode.Ambient,
            _ => NoiseControlMode.Off,
        };
        if (anc.CurrentMode == mode)
        {
            return;
        }
        if (await anc.SetModeAsync(mode, fromUserUi: true) is null)
        {
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
        }
        _host?.RefreshDeviceTiles();
    }

    private async void HomeCardGaming_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { DataContext: DeviceTileVm vm } || vm.Device.GamingMode is not { } gaming)
        {
            return;
        }
        if (!await gaming.SetGamingModeAsync(gaming.IsGamingModeEnabled != true))
        {
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
        }
        _host?.RefreshDeviceTiles();
    }

    private async void HomeCardDpi_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { DataContext: DpiStageVm stage })
        {
            return;
        }
        var vm = _deviceVms?.FirstOrDefault(v => v.DpiStages.Contains(stage));
        if (vm?.Device.Dpi is null)
        {
            return;
        }
        if (!await vm.Device.SelectDpiStageAsync(stage.Stage, showOsd: false))
        {
            _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
        }
        _host?.RefreshDeviceTiles();
    }

    private async void HomeCardConnect_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { DataContext: DeviceTileVm vm } button)
        {
            return;
        }
        button.IsEnabled = false;
        try
        {
            if (!await vm.Device.ConnectAsync())
            {
                _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Warning);
            }
        }
        finally
        {
            button.IsEnabled = true;
        }
        _host?.RefreshDeviceTiles();
    }
}
