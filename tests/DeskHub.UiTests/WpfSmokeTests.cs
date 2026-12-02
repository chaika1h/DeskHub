using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using DeskHub.Core.Devices;
using DeskHub.Native;
using DeskHub.Services;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace DeskHub.UiTests;

internal static class TestEnvironmentInit
{
    internal static string DataDir { get; private set; } = string.Empty;

    [ModuleInitializer]
    internal static void Init()
    {
        DataDir = Path.Combine(Path.GetTempPath(), $"DeskHub-UiTests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(DataDir);
        Environment.SetEnvironmentVariable(AppDataPaths.OverrideEnvVar, DataDir);
    }
}

/// <summary>
/// Collects WPF DataBinding trace errors into a list rather than throwing inside WriteLine
/// (where WPF can swallow exceptions), so each test asserts the collected errors at the end.
/// </summary>
internal sealed class BindingErrorCollector : TraceListener
{
    private readonly List<string> _errors = [];
    private readonly object _gate = new();

    public void Clear()
    {
        lock (_gate) _errors.Clear();
    }

    public IReadOnlyList<string> Snapshot()
    {
        lock (_gate) return _errors.ToList();
    }

    public override void Write(string? message)
    {
        if (!string.IsNullOrWhiteSpace(message))
        {
            lock (_gate) _errors.Add(message.Trim());
        }
    }

    public override void WriteLine(string? message) => Write(message);
}

/// <summary>
/// Hosts a single long-lived STA thread and a single WPF <see cref="App"/> instance for the entire
/// test process (WPF allows only one <see cref="Application"/> per process and ties resources to its STA thread).
/// </summary>
public sealed class WpfTestFixture : IDisposable
{
    private readonly Thread _staThread;
    private readonly ManualResetEventSlim _ready = new();
    private readonly BindingErrorCollector _bindingErrors = new();
    private Dispatcher? _dispatcher;
    private Exception? _initException;

    internal App? AppInstance { get; private set; }

    public WpfTestFixture()
    {
        _staThread = new Thread(StaMain)
        {
            IsBackground = true,
            Name = "DeskHub-UiTests-STA",
        };
        _staThread.SetApartmentState(ApartmentState.STA);
        _staThread.Start();
        _ready.Wait();
        if (_initException is not null)
        {
            throw new InvalidOperationException("Failed to initialize WPF UI test host.", _initException);
        }
    }

    private void StaMain()
    {
        try
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
            PresentationTraceSources.Refresh();
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
            PresentationTraceSources.DataBindingSource.Listeners.Add(_bindingErrors);

            App.SuppressStartupForTests = true;
            var app = new App();
            app.InitializeComponent();
            AppInstance = app;
        }
        catch (Exception ex)
        {
            _initException = ex;
        }
        finally
        {
            _ready.Set();
        }

        if (_initException is null)
        {
            Dispatcher.Run();
        }
    }

    internal void RunOnSta(Action<App, BindingErrorCollector> action)
    {
        if (_dispatcher is null || AppInstance is null)
        {
            throw new InvalidOperationException("WPF STA host is not initialized.");
        }

        Exception? captured = null;
        _dispatcher.Invoke(() =>
        {
            _bindingErrors.Clear();
            try
            {
                action(AppInstance, _bindingErrors);
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });

        if (captured is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }

    public void Dispose()
    {
        try
        {
            _dispatcher?.Invoke(() =>
            {
                PresentationTraceSources.DataBindingSource.Listeners.Remove(_bindingErrors);
                _dispatcher.InvokeShutdown();
            });
        }
        catch
        {
        }
        _staThread.Join(TimeSpan.FromSeconds(5));
        _ready.Dispose();

        try
        {
            if (Directory.Exists(TestEnvironmentInit.DataDir))
            {
                Directory.Delete(TestEnvironmentInit.DataDir, recursive: true);
            }
        }
        catch
        {
        }
    }
}

[CollectionDefinition("WpfUi")]
public sealed class WpfUiCollection : ICollectionFixture<WpfTestFixture> { }

[Collection("WpfUi")]
public sealed class WpfSmokeTests
{
    private readonly WpfTestFixture _host;

    public WpfSmokeTests(WpfTestFixture host) => _host = host;

    private static SavedDevice[] CreateAllDeviceKinds() =>
    [
        new() { Id = "test-razer", Kind = DeviceKind.RazerMouse, ModelId = "viper-v3-hyperspeed", DisplayName = "Viper V3 HyperSpeed", UsbPid = 0x00B8 },
        new() { Id = "test-logi", Kind = DeviceKind.LogitechMouse, ModelId = "g-pro-x-superlight-2", DisplayName = "PRO X SUPERLIGHT 2", UsbPid = 0xC54D },
        new() { Id = "test-nothing", Kind = DeviceKind.NothingAudio, ModelId = "cmf-headphone-pro", DisplayName = "CMF Headphone Pro", BluetoothAddress = 0x112233445566 },
        new() { Id = "test-buds", Kind = DeviceKind.SamsungBuds, ModelId = "buds2", DisplayName = "Galaxy Buds 2", BluetoothAddress = 0x223344556677 },
        new() { Id = "test-sc-d1203", Kind = DeviceKind.SoundcoreAudio, ModelId = "sc-d1203", DisplayName = "Liberty 5 Pro", BluetoothAddress = 0x334455667788 },
        new() { Id = "test-sc-a3004", Kind = DeviceKind.SoundcoreAudio, ModelId = "sc-a3004", DisplayName = "Soundcore Q21i NC", BluetoothAddress = 0x445566778899 },
        new() { Id = "test-generic", Kind = DeviceKind.GenericBluetooth, ModelId = "generic-bt", DisplayName = "BT Speaker", BluetoothAddress = 0x5566778899AA },
    ];

    private static void PumpDispatcher() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

    [Fact]
    public void MainWindow_renders_all_pages_across_themes_and_languages_without_binding_errors()
    {
        _host.RunOnSta((app, bindingErrors) =>
        {
            var settings = new AppSettings
            {
                Devices = [],
                AutoCheckUpdates = false,
                ProfilesEnabled = false,
            };
            using var devices = new DeviceManager(settings);
            using var audio = new AudioEndpointService();
            using var profiles = new AutoProfileService(settings, devices, audio);
            devices.SeedWithoutStarting(CreateAllDeviceKinds());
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
                win.UpdateLayout();
                PumpDispatcher();

                foreach (var lang in new[] { AppLanguage.English, AppLanguage.Turkish })
                {
                    Loc.Apply(lang);
                    foreach (var theme in new[] { AppTheme.Light, AppTheme.Dark })
                    {
                        ThemeManager.Apply(theme);

                        win.NavigateToHome();
                        win.UpdateLayout();
                        PumpDispatcher();

                        foreach (var dev in devices.Devices)
                        {
                            win.NavigateToDevice(dev.Id, triggerIo: false);
                            win.UpdateLayout();
                            PumpDispatcher();

                            if (dev.Kind == DeviceKind.RazerMouse)
                            {
                                // Exactly one of the official render and the vector mouse is shown.
                                var hasArt = dev.GetArtwork(active: false) is not null;
                                Assert.Equal(hasArt ? Visibility.Visible : Visibility.Collapsed, win.ViperPage.ViperHeaderImage.Visibility);
                                Assert.Equal(hasArt ? Visibility.Collapsed : Visibility.Visible, win.ViperPage.ViperHeaderFallback.Visibility);
                            }
                        }

                        win.NavigateToAddDevice(triggerScan: false);
                        win.UpdateLayout();
                        PumpDispatcher();

                        win.NavigateToProfiles();
                        win.UpdateLayout();
                        PumpDispatcher();

                        win.NavigateToSettings();
                        win.UpdateLayout();
                        PumpDispatcher();
                    }
                }
            }
            finally
            {
                win.Close();
                PumpDispatcher();
            }

            var errors = bindingErrors.Snapshot();
            Assert.True(errors.Count == 0, $"WPF data-binding errors detected:{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
        });
    }

    [Fact]
    public void TrayFlyoutWindow_renders_all_device_kinds_without_errors()
    {
        _host.RunOnSta((app, bindingErrors) =>
        {
            var settings = new AppSettings { Devices = [], AutoCheckUpdates = false, ProfilesEnabled = false };
            using var devices = new DeviceManager(settings);
            using var audio = new AudioEndpointService();
            using var profiles = new AutoProfileService(settings, devices, audio);
            devices.SeedWithoutStarting(CreateAllDeviceKinds());
            app.InitializeForUiTests(settings, devices, audio, profiles);

            foreach (var lang in new[] { AppLanguage.English, AppLanguage.Turkish })
            {
                Loc.Apply(lang);
                foreach (var theme in new[] { AppTheme.Light, AppTheme.Dark })
                {
                    ThemeManager.Apply(theme);
                    var flyout = new TrayFlyoutWindow(devices, audio, profiles, availableUpdate: null)
                    {
                        ShowActivated = false,
                    };
                    try
                    {
                        flyout.ShowAt(100, 100);
                        flyout.UpdateLayout();
                        PumpDispatcher();
                    }
                    finally
                    {
                        flyout.Dismiss();
                        PumpDispatcher();
                    }
                }
            }

            var errors = bindingErrors.Snapshot();
            Assert.True(errors.Count == 0, $"WPF data-binding errors in TrayFlyoutWindow:{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
        });
    }

    [Fact]
    public void OsdWindow_initializes_and_lays_out_cleanly()
    {
        _host.RunOnSta((_, bindingErrors) =>
        {
            Loc.Apply(AppLanguage.English);
            ThemeManager.Apply(AppTheme.Dark);
            var osd = new OsdWindow();
            try
            {
                osd.ShowToast("\uE7F6", "Smoke Test", System.Windows.Media.Color.FromRgb(0x2F, 0x80, 0xED));
                osd.UpdateLayout();
                PumpDispatcher();
            }
            finally
            {
                osd.Close();
                PumpDispatcher();
            }

            var errors = bindingErrors.Snapshot();
            Assert.True(errors.Count == 0, $"WPF data-binding errors in OsdWindow:{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
        });
    }

    [Fact]
    public void Seeded_devices_expose_expected_per_feature_capabilities()
    {
        _host.RunOnSta((_, _) =>
        {
            var settings = new AppSettings { Devices = [], AutoCheckUpdates = false, ProfilesEnabled = false };
            using var devices = new DeviceManager(settings);
            devices.SeedWithoutStarting(CreateAllDeviceKinds());

            var razer = devices.FindById("test-razer")!;
            Assert.NotNull(razer.Battery);
            Assert.NotNull(razer.Dpi);
            Assert.Null(razer.Anc);
            Assert.Null(razer.Bluetooth);
            Assert.True(razer.IsVerified);

            var logi = devices.FindById("test-logi")!;
            Assert.NotNull(logi.Battery);
            Assert.NotNull(logi.Dpi);
            Assert.Null(logi.Anc);
            Assert.False(logi.IsVerified);

            var cmf = devices.FindById("test-nothing")!;
            Assert.NotNull(cmf.Anc);
            Assert.NotNull(cmf.GamingMode);
            Assert.NotNull(cmf.Bluetooth);
            Assert.Null(cmf.TouchpadLock);
            Assert.True(cmf.IsVerified);

            var buds = devices.FindById("test-buds")!;
            Assert.NotNull(buds.Anc);
            Assert.NotNull(buds.GamingMode);
            Assert.NotNull(buds.TouchpadLock);
            Assert.NotNull(buds.Bluetooth);
            Assert.True(buds.IsVerified);

            var l5Pro = devices.FindById("test-sc-d1203")!;
            Assert.NotNull(l5Pro.Anc);
            Assert.Null(l5Pro.GamingMode);
            Assert.NotNull(l5Pro.Bluetooth);
            Assert.True(l5Pro.IsVerified);

            var q21 = devices.FindById("test-sc-a3004")!;
            Assert.NotNull(q21.Anc);
            Assert.False(q21.IsVerified);

            var generic = devices.FindById("test-generic")!;
            Assert.NotNull(generic.Battery);
            Assert.NotNull(generic.Bluetooth);
            Assert.Null(generic.Anc);
            Assert.Null(generic.Dpi);
        });
    }

    [Fact]
    public void MainWindow_is_garbage_collected_after_close_without_event_leaks()
    {
        _host.RunOnSta((app, _) =>
        {
            var settings = new AppSettings { Devices = [], AutoCheckUpdates = false, ProfilesEnabled = false };
            using var devices = new DeviceManager(settings);
            using var audio = new AudioEndpointService();
            using var profiles = new AutoProfileService(settings, devices, audio);
            devices.SeedWithoutStarting(CreateAllDeviceKinds());
            app.InitializeForUiTests(settings, devices, audio, profiles);

            var weakWin = CreateShowNavigateAndCloseWindow(settings, devices);

            for (var i = 0; i < 4 && weakWin.IsAlive; i++)
            {
                PumpDispatcher();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            }

            Assert.False(weakWin.IsAlive, "MainWindow was retained after Close() — check for unsubscribed event handlers (e.g. Loc.Changed, DeviceManager, Profiles, or running DispatcherTimers).");
        });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateShowNavigateAndCloseWindow(AppSettings settings, DeviceManager devices)
    {
        var win = new MainWindow(settings, devices)
        {
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
        };
        win.Show();
        win.UpdateLayout();
        PumpDispatcher();

        foreach (var dev in devices.Devices)
        {
            win.NavigateToDevice(dev.Id, triggerIo: false);
            win.UpdateLayout();
            PumpDispatcher();
        }
        win.NavigateToProfiles();
        win.UpdateLayout();
        PumpDispatcher();
        win.NavigateToSettings();
        win.UpdateLayout();
        PumpDispatcher();
        win.NavigateToHome();
        win.UpdateLayout();
        PumpDispatcher();

        win.Close();
        PumpDispatcher();
        return new WeakReference(win);
    }
}
