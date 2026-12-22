using System.IO.Pipes;
using System.Windows;
using System.Windows.Threading;
using DeskHub.Core.Devices;
using DeskHub.Core.Input;
using DeskHub.Core.Ipc;
using DeskHub.Core.Profiles;
using DeskHub.Core.Soundcore;
using DeskHub.Native;
using DeskHub.Services;
using DeskHub.Services.Devices;

namespace DeskHub.UiTests;

/// <summary>
/// Both halves of DeskHub in one process: a tray side that owns the devices and a window side that
/// mirrors them over a real pipe. tests/check-tray-process.ps1 checks the real two processes.
/// </summary>
[Collection("WpfUi")]
public sealed class ProcessSplitTests(WpfTestFixture host)
{
    private static List<SavedDevice> OneOfEachKind() =>
    [
        new() { Id = "razer", Kind = DeviceKind.RazerMouse, ModelId = "viper-v3-hyperspeed", DisplayName = "Viper", UsbPid = 0x00B8 },
        new() { Id = "logi", Kind = DeviceKind.LogitechMouse, ModelId = "g-pro-x-superlight-2", DisplayName = "PRO X", UsbPid = 0xC54D },
        new() { Id = "nothing", Kind = DeviceKind.NothingAudio, ModelId = "cmf-headphone-pro", DisplayName = "CMF", BluetoothAddress = 0x112233445566 },
        new() { Id = "buds", Kind = DeviceKind.SamsungBuds, ModelId = "buds2", DisplayName = "Buds", BluetoothAddress = 0x223344556677 },
        new() { Id = "soundcore", Kind = DeviceKind.SoundcoreAudio, ModelId = "sc-a3004", DisplayName = "Q21i", BluetoothAddress = 0x334455667788 },
        new() { Id = "generic", Kind = DeviceKind.GenericBluetooth, ModelId = "generic-bt", DisplayName = "Speaker", BluetoothAddress = 0x445566778899 },
    ];

    [Fact]
    public void Merging_settings_keeps_the_devices_and_profiles_that_are_in_use()
    {
        var settings = new AppSettings
        {
            Devices = OneOfEachKind(),
            Profiles = [new AutoProfile { Id = "a", Name = "Game" }, new AutoProfile { Id = "b" }],
            AudioLowBatteryPercent = 20,
        };
        var devices = settings.Devices;
        var (razer, buds) = (devices[0], devices[3]);
        var profile = settings.Profiles[0];

        var other = AppSettings.FromJson(settings.ToJson());
        var sync = new SettingsSync(other);
        other.Devices!.RemoveAll(d => d.Id is "logi" or "nothing");
        other.Devices.Reverse();
        other.Devices.Single(d => d.Id == "buds").DisplayName = "Mine";
        other.Profiles.RemoveAt(1);
        other.Profiles[0].MouseDpi = 800;
        other.FlyoutToggleHotkey = new HotkeyBinding(HotkeyBinding.ModControl, 0x51);
        settings.AudioLowBatteryPercent = 30;
        settings.Merge(sync.TakeChanges()!);

        Assert.Same(devices, settings.Devices);
        Assert.Equal(["generic", "soundcore", "buds", "razer"], devices.Select(d => d.Id));
        Assert.Same(razer, devices[3]);
        Assert.Same(buds, devices[2]);
        Assert.Equal("Mine", buds.DisplayName);
        Assert.Same(profile, Assert.Single(settings.Profiles));
        Assert.Equal(800, profile.MouseDpi);
        Assert.Equal(new HotkeyBinding(HotkeyBinding.ModControl, 0x51), settings.FlyoutToggleHotkey);
        // Changed on this side only.
        Assert.Equal(30, settings.AudioLowBatteryPercent);
        Assert.Null(sync.TakeChanges());
    }

    [Fact]
    public void The_window_shows_and_changes_the_devices_of_the_tray_process()
    {
        host.RunOnSta((app, bindingErrors) =>
        {
            var name = $"DeskHubTest.{Guid.NewGuid():N}";
            var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            client.Connect(5000);
            server.WaitForConnection();
            var context = new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher);
            using var trayLink = new PeerLink(server, context);
            using var windowLink = new PeerLink(client, context);

            var traySettings = new AppSettings { Devices = OneOfEachKind(), AutoCheckUpdates = false };
            using var trayDevices = new DeviceManager(traySettings);
            trayDevices.SeedWithoutStarting(traySettings.Devices);
            foreach (var device in trayDevices.Devices)
            {
                trayLink.ExposeDevice(device);
            }

            var windowSettings = AppSettings.FromJson(traySettings.ToJson());
            var sync = new SettingsSync(windowSettings);
            windowSettings.SaveElsewhere = () =>
            {
                if (sync.TakeChanges() is { } changes)
                {
                    traySettings.Merge(changes);
                }
            };
            using var windowDevices = new DeviceManager(windowSettings, windowLink);
            windowDevices.SyncWithSettings();
            Assert.Equal(trayDevices.Devices.Select(d => d.Id), windowDevices.Devices.Select(d => d.Id));

            var updated = new HashSet<string>();
            windowDevices.DeviceUpdated += (_, d) => updated.Add(d.Id);
            trayLink.Start();
            windowLink.Start();
            PumpUntil(() => updated.Count == trayDevices.Devices.Count);

            var buds = windowDevices.FindById("buds")!;
            Assert.NotSame(trayDevices.FindById("buds")!.Buds, buds.Buds);
            Assert.True(buds.Buds!.IsBuds2);
            foreach (var device in windowDevices.Devices)
            {
                var original = trayDevices.FindById(device.Id)!;
                Assert.Equal((original.TraySummaryLine, original.Connected), (device.TraySummaryLine, device.Connected));
            }

            // Choosing a model runs in the tray and comes back.
            var otherModel = SoundcoreModels.All.First(m => m.ModelId != "sc-a3004");
            Assert.True(windowDevices.SetSoundcoreModel("soundcore", otherModel.ModelId));
            PumpUntil(() => windowDevices.FindById("soundcore")!.Soundcore!.Model == otherModel);
            Assert.Same(otherModel, trayDevices.FindById("soundcore")!.Soundcore!.Model);
            Assert.Equal(otherModel.ModelId, traySettings.Devices.Single(d => d.Id == "soundcore").ModelId);

            // Nothing is connected, so a command answers that it failed.
            var command = buds.Buds.SetNoiseModeAsync(DeskHub.Core.Samsung.BudsNoiseMode.Anc);
            PumpUntil(() => command.IsCompleted);
            Assert.False(command.Result);

            using var audio = new AudioEndpointService();
            using var profiles = new AutoProfileService(traySettings, trayDevices, audio);
            app.InitializeForUiTests(windowSettings, windowDevices, audio, profiles);
            var win = new MainWindow(windowSettings, windowDevices)
            {
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
            };
            try
            {
                win.Show();
                foreach (var device in windowDevices.Devices)
                {
                    win.NavigateToDevice(device.Id, triggerIo: false);
                    win.UpdateLayout();
                }

                Assert.True(windowDevices.RemoveDevice("generic"));
                Assert.True(windowDevices.RenameDevice("razer", "Mouse"));
                trayDevices.SyncWithSettings();
                Assert.Null(trayDevices.FindById("generic"));
                Assert.Equal("Mouse", trayDevices.FindById("razer")!.DisplayName);
                win.NavigateToHome();
                win.UpdateLayout();
            }
            finally
            {
                win.Close();
            }
            var errors = bindingErrors.Snapshot();
            Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
        });
    }

    private static void PumpUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the other side.");
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            Thread.Sleep(5);
        }
    }
}
