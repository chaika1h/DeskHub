using DeskHub.Core.Devices;

namespace DeskHub.Services.Devices;

/// <summary>
/// Per-brand device driver adapter owned by <see cref="DeskDevice"/>.
/// Adapters implement only the capability interfaces (<see cref="IBatteryReporter"/>,
/// <see cref="IAncControl"/>, <see cref="IGamingMode"/>, <see cref="IDpiControl"/>,
/// <see cref="IBluetoothConnection"/>, <see cref="ITouchpadLock"/>) supported by their hardware.
/// </summary>
internal interface IDeviceAdapter : IDisposable
{
    bool Connected { get; }
    string DefaultModelName { get; }
    bool IsVerified { get; }
    string? BuiltInArtKey { get; }
    string? CustomCachedArtFile { get; }
    string StatusText { get; }
    string MetaText { get; }
    string? FirmwareVersion { get; }

    /// <summary>What the window process mirrors to control this device; null if it can't.</summary>
    IDeviceService? Service => null;

    void Start();
    void OnDevicesChanged();
    void OnResumed();
    void SetFastPolling(bool fast);
    void RequestQuickSync();
    Task RefreshAsync();

    event EventHandler? Changed;
    event EventHandler<string>? ModelIdDetected;
    event EventHandler<(string Glyph, string Text)>? ConnectedToastRequested;
    event EventHandler<(string Title, string Body)>? LowBatteryNotification;
}

internal static class BluetoothAdapterHelpers
{
    public static async Task<bool> ConnectAsync(ulong address, Action onDevicesChanged, Func<Task> refreshAsync)
    {
        if (address == 0)
        {
            return false;
        }
        var ok = await Task.Run(() => Native.BluetoothRfcomm.TryConnectDevice(address));
        if (ok)
        {
            onDevicesChanged();
            await Task.Delay(900);
            await refreshAsync();
        }
        return ok;
    }
}
