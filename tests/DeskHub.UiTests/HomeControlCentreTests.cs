using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeskHub.Core.Devices;
using DeskHub.Native;
using DeskHub.Services;

namespace DeskHub.UiTests;

/// <summary>Home control centre: capability-driven quick controls on cards, and the "now" strip.</summary>
[Collection("WpfUi")]
public sealed class HomeControlCentreTests
{
    /// <summary>When set (CI does), Home screenshots are written here and uploaded as a build artifact.</summary>
    private const string ScreenshotDirEnvVar = "DESKHUB_SCREENSHOT_DIR";

    private readonly WpfTestFixture _host;

    public HomeControlCentreTests(WpfTestFixture host) => _host = host;

    private static void PumpDispatcher() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

    private sealed record Seeded(
        DeviceManager Devices,
        CapabilityIntegrationTests.FakeHeadsetAdapter Headphones,
        CapabilityIntegrationTests.FakeHeadsetAdapter Earbuds,
        CapabilityIntegrationTests.FakeMouseAdapter Mouse,
        CapabilityIntegrationTests.FakeHeadsetAdapter OfflineEarbuds);

    private static Seeded SeedDevices(DeviceManager devices)
    {
        var headphones = new CapabilityIntegrationTests.FakeHeadsetAdapter("CMF Headphone Pro", connected: true, NoiseControlMode.Off);
        var earbuds = new CapabilityIntegrationTests.FakeHeadsetAdapter("Galaxy Buds 2", connected: true, NoiseControlMode.Anc, initialGaming: true, hasTouchLock: true);
        var mouse = new CapabilityIntegrationTests.FakeMouseAdapter("Viper V3 HyperSpeed", connected: true, initialDpi: 800, initialHz: 1000);
        var offline = new CapabilityIntegrationTests.FakeHeadsetAdapter("Liberty 5 Pro", connected: false);

        devices.SeedAdapterForTests(
            new SavedDevice { Id = "home-cmf", Kind = DeviceKind.NothingAudio, ModelId = "cmf-headphone-pro", DisplayName = "CMF Headphone Pro" },
            headphones);
        devices.SeedAdapterForTests(
            new SavedDevice { Id = "home-buds", Kind = DeviceKind.SamsungBuds, ModelId = "buds2", DisplayName = "Galaxy Buds 2" },
            earbuds);
        devices.SeedAdapterForTests(
            new SavedDevice { Id = "home-viper", Kind = DeviceKind.RazerMouse, ModelId = "viper-v3-hyperspeed", DisplayName = "Viper V3 HyperSpeed" },
            mouse);
        devices.SeedAdapterForTests(
            new SavedDevice { Id = "home-sc", Kind = DeviceKind.SoundcoreAudio, ModelId = "sc-d1203", DisplayName = "Liberty 5 Pro" },
            offline);
        return new Seeded(devices, headphones, earbuds, mouse, offline);
    }

    private static MainWindow CreateWindow(AppSettings settings, DeviceManager devices, double width = 1180, double height = 1080) =>
        new(settings, devices)
        {
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
            Width = width,
            Height = height,
        };

    private static DeviceTileVm Tile(MainWindow win, string id) =>
        win.HomePage.HomeDevicesList.Items.Cast<DeviceTileVm>().Single(vm => vm.Id == id);

    private static T FindInCard<T>(MainWindow win, string id, Func<T, bool> match) where T : DependencyObject
    {
        var container = win.HomePage.HomeDevicesList.ItemContainerGenerator.ContainerFromItem(Tile(win, id))
            ?? throw new InvalidOperationException($"No card container for {id}");
        return Descendants<T>(container).First(match);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed)
            {
                yield return typed;
            }
            foreach (var nested in Descendants<T>(child))
            {
                yield return nested;
            }
        }
    }

    private static void Click(ButtonBase control) =>
        control.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, control));

    [Fact]
    public void Home_cards_show_capability_quick_controls_and_drive_the_device_without_navigating()
    {
        _host.RunOnSta((app, bindingErrors) =>
        {
            var settings = new AppSettings { Devices = [], AutoCheckUpdates = false, ProfilesEnabled = false };
            using var devices = new DeviceManager(settings);
            using var audio = new AudioEndpointService();
            using var profiles = new AutoProfileService(settings, devices, audio);
            var seeded = SeedDevices(devices);
            app.InitializeForUiTests(settings, devices, audio, profiles);

            var win = CreateWindow(settings, devices);
            try
            {
                win.Show();
                win.NavigateToHome();
                win.UpdateLayout();
                PumpDispatcher();

                // Each card shows only the controls its device supports.
                var cmf = Tile(win, "home-cmf");
                Assert.True(cmf.ShowAnc);
                Assert.True(cmf.ShowGaming);
                Assert.False(cmf.ShowDpi);
                Assert.True(cmf.AncOffOn);

                var viper = Tile(win, "home-viper");
                Assert.True(viper.ShowDpi);
                Assert.False(viper.ShowAnc);
                Assert.Equal([400, 800, 1600, 3200], viper.DpiStages.Select(s => s.Dpi).ToArray());
                Assert.True(viper.DpiStages.Single(s => s.Stage == 2).IsActive);

                // No bundled mouse picture: the card shows the vector mouse instead of an empty space.
                Assert.Null(viper.Artwork);
                Assert.Equal(Visibility.Visible, viper.NoArtworkVis);
                Assert.Equal(Visibility.Visible, viper.RazerIconVis);

                var offline = Tile(win, "home-sc");
                Assert.True(offline.ShowConnect);
                Assert.False(offline.ShowAnc);

                // ANC pill: switches the device and does not open the device page.
                Click(FindInCard<RadioButton>(win, "home-cmf", rb => Equals(rb.Tag, "Anc")));
                PumpDispatcher();
                Assert.Equal(NoiseControlMode.Anc, seeded.Headphones.CurrentMode);
                Assert.True(Tile(win, "home-cmf").AncOn);
                Assert.Equal(Visibility.Visible, win.HomePage.Visibility);

                // Gaming toggle.
                Click(FindInCard<CheckBox>(win, "home-cmf", _ => true));
                PumpDispatcher();
                Assert.True(seeded.Headphones.IsGamingModeEnabled);
                Assert.Equal(Visibility.Visible, win.HomePage.Visibility);

                // DPI pill and Connect button also stay on Home.
                Click(FindInCard<RadioButton>(win, "home-viper", rb => rb.DataContext is DpiStageVm { Stage: 3 }));
                Click(FindInCard<Button>(win, "home-sc", b => Equals(b.Tag, "Connect")));
                PumpDispatcher();
                Assert.Equal(Visibility.Visible, win.HomePage.Visibility);

                // Connected count lives in the Home header subtitle.
                Assert.Equal(Loc.F("HomeConnectedCount", 3, 4), win.HomePage.HomeSubtitleText.Text);
                Assert.Equal(Visibility.Collapsed, win.HomePage.HomeProfileRow.Visibility);

                // Edit mode hides the quick controls; leaving it brings them back.
                win.HomePage.SetEditMode(true);
                win.UpdateLayout();
                PumpDispatcher();
                Assert.Equal(Visibility.Collapsed, win.HomePage.NormalModeVisibility);
                win.HomePage.SetEditMode(false);
                win.UpdateLayout();
                PumpDispatcher();
            }
            finally
            {
                win.Close();
                PumpDispatcher();
            }

            var errors = bindingErrors.Snapshot();
            Assert.True(errors.Count == 0, $"WPF data-binding errors on Home:{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
        });
    }

    [Fact]
    public void Wired_mouse_without_a_battery_has_no_battery_row_on_its_Home_card()
    {
        _host.RunOnSta((app, bindingErrors) =>
        {
            var settings = new AppSettings { Devices = [], AutoCheckUpdates = false, ProfilesEnabled = false };
            using var devices = new DeviceManager(settings);
            using var audio = new AudioEndpointService();
            using var profiles = new AutoProfileService(settings, devices, audio);
            devices.SeedAdapterForTests(
                new SavedDevice { Id = "home-g102", Kind = DeviceKind.LogitechMouse, ModelId = "g102-g203", DisplayName = "G102 LIGHTSYNC" },
                new CapabilityIntegrationTests.FakeMouseAdapter("G102 / G203", connected: true, initialDpi: 800, initialHz: 1000, hasBattery: false));
            devices.SeedAdapterForTests(
                new SavedDevice { Id = "home-viper", Kind = DeviceKind.RazerMouse, ModelId = "viper-v3-hyperspeed", DisplayName = "Viper V3 HyperSpeed" },
                new CapabilityIntegrationTests.FakeMouseAdapter("Viper V3 HyperSpeed", connected: true, initialDpi: 800, initialHz: 1000));
            app.InitializeForUiTests(settings, devices, audio, profiles);

            var win = CreateWindow(settings, devices);
            try
            {
                win.Show();
                win.NavigateToHome();
                win.UpdateLayout();
                PumpDispatcher();

                var wired = Tile(win, "home-g102");
                Assert.Null(wired.Device.Battery);
                Assert.Equal(Visibility.Collapsed, wired.BatteryVis);
                Assert.True(wired.ShowDpi);
                Assert.Equal(string.Empty, wired.Device.SidebarBatteryText);

                Assert.NotNull(Tile(win, "home-viper").Device.Battery);
                Assert.Equal(Visibility.Visible, Tile(win, "home-viper").BatteryVis);
            }
            finally
            {
                win.Close();
                PumpDispatcher();
            }

            var errors = bindingErrors.Snapshot();
            Assert.True(errors.Count == 0, $"WPF data-binding errors on Home:{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
        });
    }

    [Fact]
    public void Home_renders_in_light_and_dark_and_saves_screenshots_when_requested()
    {
        _host.RunOnSta((app, bindingErrors) =>
        {
            var settings = new AppSettings { Devices = [], AutoCheckUpdates = false, ProfilesEnabled = false };
            using var devices = new DeviceManager(settings);
            using var audio = new AudioEndpointService();
            using var profiles = new AutoProfileService(settings, devices, audio);
            SeedDevices(devices);
            app.InitializeForUiTests(settings, devices, audio, profiles);

            var outDir = Environment.GetEnvironmentVariable(ScreenshotDirEnvVar);
            var win = CreateWindow(settings, devices);
            try
            {
                win.Show();
                foreach (var (lang, langTag) in new[] { (AppLanguage.English, "en"), (AppLanguage.Turkish, "tr") })
                {
                    Loc.Apply(lang);
                    foreach (var (theme, themeTag) in new[] { (AppTheme.Light, "light"), (AppTheme.Dark, "dark") })
                    {
                        ThemeManager.Apply(theme);
                        win.NavigateToHome();
                        win.UpdateLayout();
                        PumpDispatcher();

                        // No real Windows audio devices on CI: show the output badge as it looks on a real PC.
                        Tile(win, "home-cmf").SetActiveOutput(true);
                        win.UpdateLayout();
                        PumpDispatcher();

                        if (!string.IsNullOrWhiteSpace(outDir))
                        {
                            SaveScreenshot(win, Path.Combine(outDir, $"home-{langTag}-{themeTag}.png"));
                        }
                    }
                }
            }
            finally
            {
                Loc.Apply(AppLanguage.English);
                ThemeManager.Apply(AppTheme.Light);
                win.Close();
                PumpDispatcher();
            }

            var errors = bindingErrors.Snapshot();
            Assert.True(errors.Count == 0, $"WPF data-binding errors on Home:{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
        });
    }

    /// <summary>
    /// Renders the window's content over the theme's solid background (Mica isn't captured by
    /// RenderTargetBitmap) at 1.5x scale.
    /// </summary>
    private static void SaveScreenshot(Window win, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var content = (FrameworkElement)win.Content;
        var width = content.ActualWidth;
        var height = content.ActualHeight;
        const double scale = 1.5;

        var background = win.TryFindResource("SolidBackgroundFillColorBaseBrush") as Brush ?? Brushes.White;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(background, null, new Rect(0, 0, width, height));
            dc.DrawRectangle(new VisualBrush(content), null, new Rect(0, 0, width, height));
        }

        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
