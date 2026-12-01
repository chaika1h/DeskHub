using System.Windows;
using System.Windows.Controls;
using DeskHub.Services;

namespace DeskHub.Pages;

public partial class GenericBtPageView : UserControl
{
    private AppSettings? _settings;
    private IPageHost? _host;
    private DeskDevice? _device;

    public GenericBtPageView()
    {
        InitializeComponent();
    }

    internal void Initialize(AppSettings settings, IPageHost host)
    {
        _settings = settings;
        _host = host;
    }

    internal void UpdateView(DeskDevice dev)
    {
        _device = dev;
        var svc = dev.GenericBt;
        if (svc is null) return;

        var connected = svc.Connected;
        GenericBtHeaderName.Text = dev.DisplayName;
        GenericBtStatusText.Text = svc.StatusText;
        PageUiHelpers.ApplyHeaderArt(GenericBtHeaderImage, dev, connected, GenericBtHeaderFallback);
        GenericBtDisconnectButton.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        GenericBtConnectButton.Visibility = !connected && dev.Config.BluetoothAddress != 0 ? Visibility.Visible : Visibility.Collapsed;
        GenericBtOfflineHint.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        GenericBtAddressText.Text = dev.BluetoothAddressFormatted;

        var bat = connected ? svc.BatteryPercent : null;
        GenericBtBatteryText.Text = bat is { } p ? Loc.Percent(p) : "—";
        GenericBtBatteryText.Opacity = bat is not null ? 1.0 : 0.5;
        PageUiHelpers.AnimateBar(GenericBtBatteryBar, bat ?? 0);
        PageUiHelpers.SetBarBrush(GenericBtBatteryBar, bat, _settings?.AudioLowBatteryPercent ?? 20, connected);
        GenericBtBatteryHint.Visibility = connected && bat is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void RefreshGenericBt_Click(object sender, RoutedEventArgs e)
    {
        if (_device?.GenericBt is { } svc) await svc.RefreshAsync();
    }

    private async void GenericBtDisconnect_Click(object sender, RoutedEventArgs e)
    {
        if (_device?.GenericBt is not { } svc) return;
        var ok = await svc.DisconnectAsync();
        _host?.ShowBannerMessage(Loc.T(ok ? "DisconnectedToast" : "DisconnectFailed"),
            ok ? PageMessageKind.Info : PageMessageKind.Warning);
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
