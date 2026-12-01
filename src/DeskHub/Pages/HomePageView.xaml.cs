using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using DeskHub.Core.Devices;
using DeskHub.Core.Nothing;
using DeskHub.Core.Samsung;
using DeskHub.Core.Soundcore;
using DeskHub.Services;

namespace DeskHub.Pages;

public partial class HomePageView : UserControl
{
    public static readonly DependencyProperty HomeColumnsProperty = DependencyProperty.Register(
        nameof(HomeColumns), typeof(int), typeof(HomePageView), new PropertyMetadata(3));

    private DeviceManager? _devices;
    private IPageHost? _host;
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

    internal void Initialize(DeviceManager devices, IPageHost host, ObservableCollection<DeviceTileVm> deviceVms)
    {
        _devices = devices;
        _host = host;
        HomeDevicesList.ItemsSource = deviceVms;
    }

    internal void UpdateLayoutForCount(int count)
    {
        HomeColumns = count switch
        {
            <= 1 => 1,
            2 => 2,
            _ => 3,
        };
        HomeEmptyCard.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        HomeDevicesList.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void UpdateQuickAudioStrip()
    {
        if (_devices is null)
        {
            return;
        }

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
