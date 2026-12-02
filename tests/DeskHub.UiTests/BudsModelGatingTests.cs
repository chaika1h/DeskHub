using System.Windows;
using System.Windows.Threading;
using DeskHub.Core.Devices;
using DeskHub.Core.Samsung;
using DeskHub.Native;
using DeskHub.Services;

namespace DeskHub.UiTests;

/// <summary>Verifies that Buds 2-specific controls are shown only for buds2 and hidden/blocked for other Samsung Buds models.</summary>
[Collection("WpfUi")]
public sealed class BudsModelGatingTests
{
    private readonly WpfTestFixture _host;

    public BudsModelGatingTests(WpfTestFixture host) => _host = host;

    private static void PumpDispatcher() =>
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);

    [Fact]
    public void Buds2_controls_are_visible_for_buds2_and_hidden_for_other_samsung_models()
    {
        _host.RunOnSta((app, bindingErrors) =>
        {
            var saved = new List<SavedDevice>
            {
                new() { Id = "test-buds2", Kind = DeviceKind.SamsungBuds, ModelId = "buds2", DisplayName = "Galaxy Buds 2", BluetoothAddress = 0x111122223333 },
                new() { Id = "test-buds2-pro", Kind = DeviceKind.SamsungBuds, ModelId = "buds2-pro", DisplayName = "Galaxy Buds 2 Pro", BluetoothAddress = 0x444455556666 },
                new() { Id = "test-buds-fe", Kind = DeviceKind.SamsungBuds, ModelId = "buds-fe", DisplayName = "Galaxy Buds FE", BluetoothAddress = 0x777788889999 },
            };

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
                var budsPage = win.BudsPage;

                // 1. Galaxy Buds 2: Buds 2-only controls and dividers must be visible.
                win.NavigateToDevice("test-buds2", triggerIo: false);
                win.UpdateLayout();
                PumpDispatcher();

                Assert.True(devices.FindById("test-buds2")!.Buds!.IsBuds2);
                Assert.Equal(Visibility.Visible, budsPage.BudsExtraAmbientDivider.Visibility);
                Assert.Equal(Visibility.Visible, budsPage.BudsExtraAmbientRow.Visibility);
                Assert.Equal(Visibility.Visible, budsPage.BudsOneEarbudDivider.Visibility);
                Assert.Equal(Visibility.Visible, budsPage.BudsOneEarbudRow.Visibility);
                Assert.Equal(Visibility.Visible, budsPage.BudsBalanceDivider.Visibility);
                Assert.Equal(Visibility.Visible, budsPage.BudsBalanceSection.Visibility);
                Assert.Equal(Visibility.Visible, budsPage.BudsTouchHoldLeftDivider.Visibility);
                Assert.Equal(Visibility.Visible, budsPage.BudsTouchHoldLeftRow.Visibility);
                Assert.Equal(Visibility.Visible, budsPage.BudsTouchHoldRightDivider.Visibility);
                Assert.Equal(Visibility.Visible, budsPage.BudsTouchHoldRightRow.Visibility);
                Assert.Equal(Visibility.Visible, budsPage.BudsEdgeTapDivider.Visibility);
                Assert.Equal(Visibility.Visible, budsPage.BudsEdgeTapRow.Visibility);
                // Default touch-and-hold action is Noise controls on both sides, so both cycle pickers show.
                Assert.Equal(Visibility.Visible, budsPage.BudsNoiseCycleLeftRow.Visibility);
                Assert.Equal(Visibility.Visible, budsPage.BudsNoiseCycleRightRow.Visibility);
                Assert.Equal(3, budsPage.BudsNoiseCycleLeftCombo.Items.Count);

                // 2. Non-buds2 models (Buds 2 Pro, Buds FE): Buds 2-only controls and dividers must be collapsed.
                foreach (var nonBuds2Id in new[] { "test-buds2-pro", "test-buds-fe" })
                {
                    win.NavigateToDevice(nonBuds2Id, triggerIo: false);
                    win.UpdateLayout();
                    PumpDispatcher();

                    var svc = devices.FindById(nonBuds2Id)!.Buds!;
                    Assert.False(svc.IsBuds2);

                    Assert.Equal(Visibility.Collapsed, budsPage.BudsExtraAmbientDivider.Visibility);
                    Assert.Equal(Visibility.Collapsed, budsPage.BudsExtraAmbientRow.Visibility);
                    Assert.Equal(Visibility.Collapsed, budsPage.BudsOneEarbudDivider.Visibility);
                    Assert.Equal(Visibility.Collapsed, budsPage.BudsOneEarbudRow.Visibility);
                    Assert.Equal(Visibility.Collapsed, budsPage.BudsBalanceDivider.Visibility);
                    Assert.Equal(Visibility.Collapsed, budsPage.BudsBalanceSection.Visibility);
                    Assert.Equal(Visibility.Collapsed, budsPage.BudsBalanceResetBtn.Visibility);
                    Assert.Equal(Visibility.Collapsed, budsPage.BudsTouchHoldLeftDivider.Visibility);
                    Assert.Equal(Visibility.Collapsed, budsPage.BudsTouchHoldLeftRow.Visibility);
                    Assert.Equal(Visibility.Collapsed, budsPage.BudsTouchHoldRightDivider.Visibility);
                    Assert.Equal(Visibility.Collapsed, budsPage.BudsTouchHoldRightRow.Visibility);
                    Assert.Equal(Visibility.Collapsed, budsPage.BudsEdgeTapDivider.Visibility);
                    Assert.Equal(Visibility.Collapsed, budsPage.BudsEdgeTapRow.Visibility);
                    Assert.Equal(Visibility.Collapsed, budsPage.BudsNoiseCycleLeftRow.Visibility);
                    Assert.Equal(Visibility.Collapsed, budsPage.BudsNoiseCycleRightRow.Visibility);

                    Assert.False(svc.SetExtraHighAmbientAsync(true).GetAwaiter().GetResult());
                    Assert.False(svc.SetAncWithOneEarbudAsync(true).GetAwaiter().GetResult());
                    Assert.False(svc.SetAudioBalanceAsync(20).GetAwaiter().GetResult());
                    Assert.False(svc.SetTouchHoldOptionsAsync(BudsTouchHoldAction.Volume, BudsTouchHoldAction.Volume).GetAwaiter().GetResult());
                    Assert.False(svc.SetOutsideDoubleTapAsync(true).GetAwaiter().GetResult());
                    Assert.False(svc.SetTouchHoldNoiseCycleAsync(BudsNoiseCycle.AncOff, BudsNoiseCycle.AncOff).GetAwaiter().GetResult());
                }
            }
            finally
            {
                win.Close();
                PumpDispatcher();
            }

            var errors = bindingErrors.Snapshot();
            Assert.True(errors.Count == 0, $"WPF data-binding errors on Buds page:{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
        });
    }
}
