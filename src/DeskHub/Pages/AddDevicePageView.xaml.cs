using System.Windows;
using System.Windows.Controls;
using DeskHub.Services;

namespace DeskHub.Pages;

public partial class AddDevicePageView : UserControl
{
    private DeviceManager? _devices;
    private IPageHost? _host;

    public AddDevicePageView()
    {
        InitializeComponent();
    }

    internal void Initialize(DeviceManager devices, IPageHost host)
    {
        _devices = devices;
        _host = host;
    }

    internal async Task ScanAsync()
    {
        if (_devices is null) return;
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

    private async void RescanDevices_Click(object sender, RoutedEventArgs e) => await ScanAsync();

    private void AddDiscoveredDevice_Click(object sender, RoutedEventArgs e)
    {
        if (_devices is null || sender is not FrameworkElement { DataContext: DiscoveredDeviceVm vm }) return;
        var added = _devices.AddDevice(vm.Source);
        _host?.ShowBannerMessage(Loc.F("DeviceAdded", added.DisplayName), PageMessageKind.Success);
        _host?.NavigateToDevice(added.Id);
    }
}
