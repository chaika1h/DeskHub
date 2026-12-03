using System.Windows.Threading;
using DeskHub.Core.Devices;
using DeskHub.Core.Profiles;
using DeskHub.Core.Razer;
using DeskHub.Native;
using DeskHub.Services;
using DeskHub.Services.Devices;

namespace DeskHub.UiTests;

/// <summary>
/// Integration tests exercising connected fake <see cref="IDeviceAdapter"/> devices through
/// <see cref="DeskDevice"/>, <see cref="DeviceManager"/>, <see cref="AutoProfileService"/>,
/// and <see cref="TrayFlyoutWindow"/> (including external hardware ANC OSD events, hotkey
/// list-order priority, profile apply/restore, and connected flyout card controls).
/// </summary>
[Collection("WpfUi")]
public sealed class CapabilityIntegrationTests
{
    private readonly WpfTestFixture _host;

    public CapabilityIntegrationTests(WpfTestFixture host) => _host = host;

    private static void PumpDispatcher() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

    [Fact]
    public void External_anc_event_forwards_through_deskdevice_and_devicemanager()
    {
        _host.RunOnSta((_, _) =>
        {
            var settings = new AppSettings { Devices = [], AutoCheckUpdates = false, ProfilesEnabled = false };
            using var devices = new DeviceManager(settings);

            var headsetAdapter = new FakeHeadsetAdapter("Headset A", connected: true);
            devices.SeedAdapterForTests(
                new SavedDevice { Id = "fake-hs-1", Kind = DeviceKind.NothingAudio, ModelId = "cmf-headphone-pro", DisplayName = "Headset A", BluetoothAddress = 0x112233445566 },
                headsetAdapter);

            (DeskDevice Device, NoiseControlChange Change)? received = null;
            devices.AncModeChanged += (_, args) => received = args;

            var expected = new NoiseControlChange(NoiseControlMode.Ambient, "Transparency", "\uE7F6");
            headsetAdapter.RaiseExternalAncChange(expected);

            Assert.NotNull(received);
            Assert.Equal("fake-hs-1", received!.Value.Device.Id);
            Assert.Equal(expected, received.Value.Change);
        });
    }

    [Fact]
    public void Hotkey_anc_cycle_and_gaming_toggle_pick_first_connected_device_in_list_order()
    {
        _host.RunOnSta((_, _) =>
        {
            var settings = new AppSettings { Devices = [], AutoCheckUpdates = false, ProfilesEnabled = false };
            using var devices = new DeviceManager(settings);

            // Order: disconnected #1, connected #2 (must be picked!), connected #3 (must NOT be touched!)
            var disconnected = new FakeHeadsetAdapter("Offline Buds", connected: false);
            var firstConnected = new FakeHeadsetAdapter("Primary Headset", connected: true);
            var secondConnected = new FakeHeadsetAdapter("Backup Buds", connected: true);

            devices.SeedAdapterForTests(
                new SavedDevice { Id = "hs-off", Kind = DeviceKind.SamsungBuds, ModelId = "buds2", DisplayName = "Offline Buds" },
                disconnected);
            devices.SeedAdapterForTests(
                new SavedDevice { Id = "hs-1", Kind = DeviceKind.NothingAudio, ModelId = "cmf-headphone-pro", DisplayName = "Primary Headset" },
                firstConnected);
            devices.SeedAdapterForTests(
                new SavedDevice { Id = "hs-2", Kind = DeviceKind.SoundcoreAudio, ModelId = "sc-d1203", DisplayName = "Backup Buds" },
                secondConnected);

            var ancResult = devices.CycleActiveAncAsync().GetAwaiter().GetResult();
            Assert.NotNull(ancResult);
            Assert.Equal("hs-1", ancResult!.Value.Device.Id);
            Assert.Equal(1, firstConnected.CycleCount);
            Assert.Equal(0, disconnected.CycleCount);
            Assert.Equal(0, secondConnected.CycleCount);

            var gamingResult = devices.ToggleActiveGamingModeAsync().GetAwaiter().GetResult();
            Assert.NotNull(gamingResult);
            Assert.Equal("hs-1", gamingResult!.Value.Device.Id);
            Assert.True(gamingResult.Value.Enabled);
            Assert.True(firstConnected.IsGamingModeEnabled);
            Assert.False(disconnected.IsGamingModeEnabled == true);
            Assert.False(secondConnected.IsGamingModeEnabled == true);
        });
    }

    [Fact]
    public void AutoProfile_applies_and_restores_connected_mouse_and_headset_via_capabilities()
    {
        _host.RunOnSta((_, _) =>
        {
            var settings = new AppSettings { Devices = [], AutoCheckUpdates = false, ProfilesEnabled = true };
            using var devices = new DeviceManager(settings);
            using var audio = new AudioEndpointService();
            using var profiles = new AutoProfileService(settings, devices, audio);

            var mouseAdapter = new FakeMouseAdapter("Test Mouse", connected: true, initialDpi: 800, initialHz: 1000);
            var headsetAdapter = new FakeHeadsetAdapter("Test Headset", connected: true, initialAnc: NoiseControlMode.Ambient, initialGaming: false);

            devices.SeedAdapterForTests(
                new SavedDevice { Id = "m1", Kind = DeviceKind.RazerMouse, ModelId = "viper-v3-hyperspeed", DisplayName = "Test Mouse" },
                mouseAdapter);
            devices.SeedAdapterForTests(
                new SavedDevice { Id = "h1", Kind = DeviceKind.NothingAudio, ModelId = "cmf-headphone-pro", DisplayName = "Test Headset" },
                headsetAdapter);

            var gameProfile = new AutoProfile
            {
                Id = "p-fps",
                Name = "FPS",
                ProcessName = "cs2",
                MouseDpi = 1600,
                MousePollingHz = 4000,
                NoiseControl = ProfileNoiseAction.Anc,
                GamingLowLatency = ProfileTriState.On,
            };

            profiles.ActivateProfileForTestsAsync(gameProfile).GetAwaiter().GetResult();
            Assert.Equal(1600, mouseAdapter.CurrentDpi);
            Assert.Equal(4000, mouseAdapter.CurrentPollingHz);
            Assert.Equal(NoiseControlMode.Anc, headsetAdapter.CurrentMode);
            Assert.True(headsetAdapter.IsGamingModeEnabled);

            profiles.DeactivateProfileForTestsAsync().GetAwaiter().GetResult();
            Assert.Equal(800, mouseAdapter.CurrentDpi);
            Assert.Equal(1000, mouseAdapter.CurrentPollingHz);
            Assert.Equal(NoiseControlMode.Ambient, headsetAdapter.CurrentMode);
            Assert.False(headsetAdapter.IsGamingModeEnabled);
        });
    }

    [Fact]
    public void TrayFlyoutWindow_renders_connected_mouse_and_headset_quick_controls_without_binding_errors()
    {
        _host.RunOnSta((app, bindingErrors) =>
        {
            var settings = new AppSettings { Devices = [], AutoCheckUpdates = false, ProfilesEnabled = false };
            using var devices = new DeviceManager(settings);
            using var audio = new AudioEndpointService();
            using var profiles = new AutoProfileService(settings, devices, audio);

            devices.SeedAdapterForTests(
                new SavedDevice { Id = "conn-mouse", Kind = DeviceKind.LogitechMouse, ModelId = "g-pro-x-superlight-2", DisplayName = "Connected Mouse" },
                new FakeMouseAdapter("Connected Mouse", connected: true, initialDpi: 800, initialHz: 4000));
            devices.SeedAdapterForTests(
                new SavedDevice { Id = "conn-buds", Kind = DeviceKind.SamsungBuds, ModelId = "buds2", DisplayName = "Connected Buds", BluetoothAddress = 0x112233445566 },
                new FakeHeadsetAdapter("Connected Buds", connected: true, initialAnc: NoiseControlMode.Anc, initialGaming: true, hasTouchLock: true));
            devices.SeedAdapterForTests(
                new SavedDevice { Id = "disc-hs", Kind = DeviceKind.NothingAudio, ModelId = "cmf-headphone-pro", DisplayName = "Offline Headset", BluetoothAddress = 0x223344556677 },
                new FakeHeadsetAdapter("Offline Headset", connected: false));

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
            Assert.True(errors.Count == 0, $"WPF data-binding errors with connected flyout controls:{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
        });
    }

    internal sealed class FakeMouseAdapter : IDeviceAdapter, IBatteryReporter, IDpiControl
    {
        public FakeMouseAdapter(string name, bool connected, int initialDpi, int initialHz, bool hasBattery = true)
        {
            DefaultModelName = name;
            Connected = connected;
            CurrentDpi = initialDpi;
            CurrentPollingHz = initialHz;
            HasBattery = hasBattery;
        }

        /// <summary>False simulates a wired-only mouse such as a G102.</summary>
        public bool HasBattery { get; }

        public int CurrentDpi { get; private set; }
        public int CurrentPollingHz { get; private set; }

        public bool Connected { get; }
        public string DefaultModelName { get; }
        public bool IsVerified => true;
        public string? BuiltInArtKey => null;
        public string? CustomCachedArtFile => null;
        public string StatusText => Connected ? Loc.T("Connected") : Loc.T("Disconnected");
        public string MetaText => $"{CurrentDpi} DPI";
        public string? FirmwareVersion => null;

        public int LowBatteryThreshold => 15;
        public BatteryReading ReadBattery() => new(PrimaryPercent: Connected ? 75 : null);

        public (IReadOnlyList<int> Stages, int ActiveStage, int? PollingHz) GetQuickDpiInfo() =>
            ([400, 800, 1600, 3200], 2, CurrentPollingHz);

        public Task<bool> SelectStageAsync(int oneBasedStage, bool showOsd = true) => Task.FromResult(true);

        public Task<bool> SetDpiDirectAsync(int dpi)
        {
            CurrentDpi = dpi;
            return Task.FromResult(true);
        }

        public Task<bool> SetPollingRateAsync(int hz)
        {
            CurrentPollingHz = hz;
            return Task.FromResult(true);
        }

        public object? CaptureDpiSnapshot() => (CurrentDpi, CurrentPollingHz);

        public Task RestoreDpiSnapshotAsync(object? snapshot)
        {
            if (snapshot is (int dpi, int hz))
            {
                CurrentDpi = dpi;
                CurrentPollingHz = hz;
            }
            return Task.CompletedTask;
        }

        public event EventHandler? Changed { add { } remove { } }
        public event EventHandler<DpiChange>? DpiChanged { add { } remove { } }
        public event EventHandler<string>? ModelIdDetected { add { } remove { } }
        public event EventHandler<(string Glyph, string Text)>? ConnectedToastRequested { add { } remove { } }
        public event EventHandler<(string Title, string Body)>? LowBatteryNotification { add { } remove { } }

        public void Start() { }
        public void OnDevicesChanged() { }
        public void OnResumed() { }
        public void SetFastPolling(bool fast) { }
        public void RequestQuickSync() { }
        public Task RefreshAsync() => Task.CompletedTask;
        public void Dispose() { }
    }

    internal sealed class FakeHeadsetAdapter
        : IDeviceAdapter, IBatteryReporter, IAncControl, IGamingMode, IBluetoothConnection, ITouchpadLock
    {
        private readonly bool _hasTouchLock;

        public FakeHeadsetAdapter(
            string name,
            bool connected,
            NoiseControlMode initialAnc = NoiseControlMode.Off,
            bool initialGaming = false,
            bool hasTouchLock = false)
        {
            DefaultModelName = name;
            Connected = connected;
            CurrentMode = initialAnc;
            IsGamingModeEnabled = initialGaming;
            _hasTouchLock = hasTouchLock;
        }

        public int CycleCount { get; private set; }
        public bool Connected { get; }
        public string DefaultModelName { get; }
        public bool IsVerified => true;
        public string? BuiltInArtKey => "cmf_pro";
        public string? CustomCachedArtFile => null;
        public string StatusText => Connected ? Loc.T("Connected") : Loc.T("Disconnected");
        public string MetaText => CurrentMode?.ToString() ?? " ";
        public string? FirmwareVersion => "1.0.0";

        public int LowBatteryThreshold => 20;
        public BatteryReading ReadBattery() => _hasTouchLock
            ? new BatteryReading(PrimaryPercent: Connected ? 80 : null, IsDualBud: true, LeftPercent: 80, RightPercent: 85, CasePercent: 90)
            : new BatteryReading(PrimaryPercent: Connected ? 80 : null);

        public bool SupportsNoiseControl => true;
        public NoiseControlMode? CurrentMode { get; private set; }
        public string AmbientLabelKey => "AncTransparency";
        public string OsdGlyph => "\uE7F6";

        public IReadOnlyList<AncMenuOption> GetMenuOptions() =>
        [
            new("anc", Loc.T("AncOn"), CurrentMode == NoiseControlMode.Anc),
            new("ambient", Loc.T("AncTransparency"), CurrentMode == NoiseControlMode.Ambient),
            new("off", Loc.T("AncOff"), CurrentMode == NoiseControlMode.Off),
        ];

        public Task<NoiseControlChange?> CycleModeAsync()
        {
            CycleCount++;
            var next = CurrentMode switch
            {
                NoiseControlMode.Off => NoiseControlMode.Anc,
                NoiseControlMode.Anc => NoiseControlMode.Ambient,
                _ => NoiseControlMode.Off,
            };
            return SetModeAsync(next);
        }

        public Task<NoiseControlChange?> SetModeAsync(NoiseControlMode mode, bool fromUserUi = true)
        {
            CurrentMode = mode;
            return Task.FromResult<NoiseControlChange?>(new(mode, mode.ToString(), OsdGlyph));
        }

        public Task<NoiseControlChange?> SelectMenuOptionAsync(string optionId) => SetModeAsync(NoiseControlMode.Anc);
        public object? CaptureAncSnapshot() => CurrentMode;

        public Task RestoreAncSnapshotAsync(object? snapshot)
        {
            if (snapshot is NoiseControlMode m) CurrentMode = m;
            return Task.CompletedTask;
        }

        public void RaiseExternalAncChange(NoiseControlChange change) =>
            ExternalModeChanged?.Invoke(this, change);

        public bool SupportsGamingMode => true;
        public bool? IsGamingModeEnabled { get; private set; }
        public string ToggleLabelKey => "GamingMode";

        public Task<bool> SetGamingModeAsync(bool enabled)
        {
            IsGamingModeEnabled = enabled;
            return Task.FromResult(true);
        }

        public bool IsTouchpadLocked { get; private set; }

        public Task<bool> SetTouchpadLockAsync(bool locked)
        {
            IsTouchpadLocked = locked;
            return Task.FromResult(true);
        }

        public bool SupportsDisconnect => true;
        public Task<bool> ConnectAsync() => Task.FromResult(true);
        public Task<bool> DisconnectAsync() => Task.FromResult(true);

        public event EventHandler? Changed { add { } remove { } }
        public event EventHandler<NoiseControlChange>? ExternalModeChanged;
        public event EventHandler<string>? ModelIdDetected { add { } remove { } }
        public event EventHandler<(string Glyph, string Text)>? ConnectedToastRequested { add { } remove { } }
        public event EventHandler<(string Title, string Body)>? LowBatteryNotification { add { } remove { } }

        public void Start() { }
        public void OnDevicesChanged() { }
        public void OnResumed() { }
        public void SetFastPolling(bool fast) { }
        public void RequestQuickSync() { }
        public Task RefreshAsync() => Task.CompletedTask;
        public void Dispose() { }
    }
}
