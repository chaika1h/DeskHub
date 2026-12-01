using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using DeskHub.Core.Devices;
using DeskHub.Native;
using DeskHub.Services;

namespace DeskHub.UiTests;

/// <summary>Editable Home Bento: hiding cards from Home, edit mode and reordering.</summary>
[Collection("WpfUi")]
public sealed class HomeBentoTests
{
    private readonly WpfTestFixture _host;

    public HomeBentoTests(WpfTestFixture host) => _host = host;

    private static void PumpDispatcher() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

    private static List<SavedDevice> CreateDevices() =>
    [
        new() { Id = "home-razer", Kind = DeviceKind.RazerMouse, ModelId = "viper-v3-hyperspeed", DisplayName = "Viper V3 HyperSpeed", UsbPid = 0x00B8 },
        new() { Id = "home-cmf", Kind = DeviceKind.NothingAudio, ModelId = "cmf-headphone-pro", DisplayName = "CMF Headphone Pro", BluetoothAddress = 0x112233445566 },
        new() { Id = "home-buds", Kind = DeviceKind.SamsungBuds, ModelId = "buds2", DisplayName = "Galaxy Buds 2", BluetoothAddress = 0x223344556677 },
    ];

    private static string[] HomeOrder(MainWindow win) =>
        win.HomePage.HomeDevicesList.Items.Cast<DeviceTileVm>().Select(vm => vm.Id).ToArray();

    [Fact]
    public void Home_hides_cards_shows_them_while_editing_and_reorders_without_binding_errors()
    {
        _host.RunOnSta((app, bindingErrors) =>
        {
            // Settings own the same SavedDevice objects the devices use, like in the real app,
            // so hide/move changes are visible in what gets saved.
            var saved = CreateDevices();
            var settings = new AppSettings { Devices = saved, AutoCheckUpdates = false, ProfilesEnabled = false };
            using var devices = new DeviceManager(settings);
            using var audio = new AudioEndpointService();
            using var profiles = new AutoProfileService(settings, devices, audio);
            devices.SeedWithoutStarting(saved);
            app.InitializeForUiTests(settings, devices, audio, profiles);

            var win = new MainWindow(settings, devices)
            {
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
            };

            try
            {
                win.Show();
                win.NavigateToHome();
                win.UpdateLayout();
                PumpDispatcher();
                var home = win.HomePage;

                // Nothing hidden: all cards, no hint, Edit available.
                Assert.Equal(["home-razer", "home-cmf", "home-buds"], HomeOrder(win));
                Assert.Equal(Visibility.Collapsed, home.HomeHiddenHint.Visibility);
                Assert.Equal(Visibility.Visible, home.HomeEditButton.Visibility);

                // Hide one: it leaves Home only, the sidebar still lists it, and the choice is saved.
                Assert.True(devices.SetHiddenOnHome("home-razer", true));
                win.UpdateLayout();
                PumpDispatcher();
                Assert.Equal(["home-cmf", "home-buds"], HomeOrder(win));
                Assert.Equal(2, home.HomeColumns);
                Assert.Equal(Visibility.Visible, home.HomeHiddenHint.Visibility);
                Assert.Equal(3, win.SidebarDevicesList.Items.Count);
                Assert.True(saved[0].HiddenOnHome);

                // Edit mode: the hidden card comes back (dimmed) with its controls; card clicks don't navigate.
                home.SetEditMode(true);
                win.UpdateLayout();
                PumpDispatcher();
                Assert.True(home.IsEditMode);
                Assert.Equal(Visibility.Visible, home.EditModeVisibility);
                Assert.Equal(Visibility.Collapsed, home.HomeHiddenHint.Visibility);
                Assert.Equal(["home-razer", "home-cmf", "home-buds"], HomeOrder(win));

                var vms = home.HomeDevicesList.Items.Cast<DeviceTileVm>().ToList();
                Assert.True(vms[0].IsHiddenOnHome);
                Assert.Equal(0.45, vms[0].HomeCardContentOpacity);
                Assert.False(vms[0].CanMoveEarlier);
                Assert.True(vms[0].CanMoveLater);
                Assert.True(vms[2].CanMoveEarlier);
                Assert.False(vms[2].CanMoveLater);

                // Reorder while editing: order updates on Home, in the sidebar and in saved settings.
                Assert.True(devices.MoveDevice("home-buds", -1));
                win.UpdateLayout();
                PumpDispatcher();
                Assert.True(home.IsEditMode);
                Assert.Equal(["home-razer", "home-buds", "home-cmf"], HomeOrder(win));
                Assert.Equal(["home-razer", "home-buds", "home-cmf"], settings.Devices!.Select(d => d.Id).ToArray());

                // Done: hidden card filtered out again.
                home.SetEditMode(false);
                win.UpdateLayout();
                PumpDispatcher();
                Assert.Equal(["home-buds", "home-cmf"], HomeOrder(win));

                // Hide everything: grid collapses, the hint (not the "no devices" card) offers a way back.
                devices.SetHiddenOnHome("home-buds", true);
                devices.SetHiddenOnHome("home-cmf", true);
                win.UpdateLayout();
                PumpDispatcher();
                Assert.Empty(HomeOrder(win));
                Assert.Equal(Visibility.Collapsed, home.HomeDevicesList.Visibility);
                Assert.Equal(Visibility.Visible, home.HomeHiddenHint.Visibility);
                Assert.Equal(Visibility.Collapsed, home.HomeEmptyCard.Visibility);
                Assert.Equal(3, win.SidebarDevicesList.Items.Count);

                // Render edit mode in both themes and languages for the binding check.
                foreach (var lang in new[] { AppLanguage.English, AppLanguage.Turkish })
                {
                    Loc.Apply(lang);
                    foreach (var theme in new[] { AppTheme.Light, AppTheme.Dark })
                    {
                        ThemeManager.Apply(theme);
                        home.SetEditMode(true);
                        win.UpdateLayout();
                        PumpDispatcher();
                        home.SetEditMode(false);
                        win.UpdateLayout();
                        PumpDispatcher();
                    }
                }
            }
            finally
            {
                Loc.Apply(AppLanguage.English);
                win.Close();
                PumpDispatcher();
            }

            var errors = bindingErrors.Snapshot();
            Assert.True(errors.Count == 0, $"WPF data-binding errors on Home edit mode:{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
        });
    }
}

/// <summary>The new HiddenOnHome flag must not change how existing settings.json files load.</summary>
public sealed class HiddenOnHomeSettingsTests
{
    [Fact]
    public void SavedDevice_from_older_settings_without_HiddenOnHome_loads_as_shown()
    {
        const string olderJson = """
            {"Id":"bt:112233445566","Kind":"NothingAudio","ModelId":"cmf-headphone-pro","DisplayName":"CMF Headphone Pro","BluetoothAddress":18838586676582}
            """;

        var device = JsonSerializer.Deserialize<SavedDevice>(olderJson)!;

        Assert.False(device.HiddenOnHome);
        Assert.Equal(DeviceKind.NothingAudio, device.Kind);
    }

    [Fact]
    public void SavedDevice_HiddenOnHome_survives_a_save_and_load_round_trip()
    {
        var original = new SavedDevice { Id = "razer:00B8", Kind = DeviceKind.RazerMouse, ModelId = "viper-v3-hyperspeed", HiddenOnHome = true };

        var json = JsonSerializer.Serialize(original);
        var loaded = JsonSerializer.Deserialize<SavedDevice>(json)!;

        Assert.True(loaded.HiddenOnHome);
        Assert.Contains("\"HiddenOnHome\":true", json, StringComparison.Ordinal);
    }
}
