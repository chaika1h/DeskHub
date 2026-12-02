using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using DeskHub.Core.Devices;
using DeskHub.Core.Nothing;
using DeskHub.Core.Samsung;
using DeskHub.Core.Soundcore;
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
    private DeskDevice? _quickAudioDevice;
    private NothingAncMode _lastCmfAncStrength = NothingAncMode.Adaptive;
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

    internal void UpdateQuickAudioStrip()
    {
        if (_devices is null)
        {
            return;
        }

        _quickAudioDevice = _audio?.PickPreferredAudioDevice(_devices.Devices, d => d.SupportsAncCycle)
            ?? _devices.Devices.FirstOrDefault(d => d.Connected && d.SupportsAncCycle);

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
                if (isAnc)
                {
                    _lastCmfAncStrength = cmf.State.AncMode!.Value;
                }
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
        if (sender is FrameworkElement { DataContext: DeviceTileVm vm })
        {
            _host?.NavigateToDevice(vm.Id);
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
                _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
        }
        else if (_quickAudioDevice.Kind == DeviceKind.SamsungBuds && _quickAudioDevice.Buds is { } buds)
        {
            var mode = ReferenceEquals(sender, HomeQuickAnc) ? BudsNoiseMode.Anc
                : ReferenceEquals(sender, HomeQuickAmbient) ? BudsNoiseMode.Ambient
                : BudsNoiseMode.Off;
            if (!await buds.SetNoiseModeAsync(mode))
                _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
        }
        else if (_quickAudioDevice.Kind == DeviceKind.SoundcoreAudio && _quickAudioDevice.Soundcore is { } sc)
        {
            var mode = ReferenceEquals(sender, HomeQuickAnc) ? SoundcoreAmbientMode.NoiseCanceling
                : ReferenceEquals(sender, HomeQuickAmbient) ? SoundcoreAmbientMode.Transparency
                : SoundcoreAmbientMode.Normal;
            if (!await sc.SetAmbientModeAsync(mode))
                _host?.ShowBannerMessage(Loc.T("CommandFailed"), PageMessageKind.Error);
        }
    }
}
