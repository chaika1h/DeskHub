using System.Windows.Threading;
using DeskHub.Native;
using DeskHub.Services.Devices;

namespace DeskHub.Services;

/// <summary>
/// Lightweight monitor for any generic paired Windows Bluetooth device: tracks live
/// connection status, reads Windows PnP Bluetooth battery % (HFP / BLE GATT), and
/// supports 1-click ACL disconnect.
/// </summary>
internal sealed class GenericBluetoothService : IGenericBluetooth, IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    private readonly AppSettings _settings;
    private readonly ulong _address;
    private readonly string _defaultName;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _timer;

    private string _deviceName;
    private bool _paired;
    private bool _connected;
    private int? _batteryPercent;
    private bool _wasConnected;
    private bool _lowBatteryNotified;
    private int _probing;
    private bool _disposed;

    public GenericBluetoothService(AppSettings settings, ulong address, string defaultName)
    {
        _settings = settings;
        _address = address;
        _defaultName = string.IsNullOrWhiteSpace(defaultName) ? "Bluetooth Device" : defaultName;
        _deviceName = _defaultName;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = PollInterval };
        _timer.Tick += (_, _) => ProbeAsync();
    }

    public ulong Address => _address;
    public string DeviceName => _deviceName;
    public bool IsPaired => _paired;
    public bool Connected => _connected;
    public int? BatteryPercent => _batteryPercent;

    public string StatusText => _connected
        ? Loc.T("Connected")
        : _paired
            ? Loc.T("Disconnected")
            : Loc.T("NotPaired");

    public event EventHandler? Changed;
    public event EventHandler<int?>? DeviceConnected;
    public event EventHandler<int>? LowBattery;

    public void Start()
    {
        _timer.Start();
        ProbeAsync();
    }

    public void OnDevicesChanged() => ProbeAsync();
    public void OnResumed() => ProbeAsync();

    public Task RefreshAsync()
    {
        ProbeAsync();
        return Task.CompletedTask;
    }

    public Task<bool> ConnectAsync() => BluetoothAdapterHelpers.ConnectAsync(Address, OnDevicesChanged, RefreshAsync);

    public async Task<bool> DisconnectAsync()
    {
        if (_address == 0)
        {
            return false;
        }
        var ok = await Task.Run(() => BluetoothRfcomm.TryDisconnectDevice(_address));
        DeviceLog.Write($"{_deviceName}: generic BT disconnect ACL result={ok}");
        ProbeAsync();
        return ok;
    }

    private void ProbeAsync()
    {
        if (_disposed || Interlocked.Exchange(ref _probing, 1) == 1)
        {
            return;
        }

        Task.Run(() =>
        {
            try
            {
                var paired = BluetoothRfcomm.EnumeratePairedDevices();
                var match = paired.FirstOrDefault(d => d.Address == _address);
                var isPaired = match is not null;
                var isConnected = match?.Connected ?? false;
                var name = !string.IsNullOrWhiteSpace(match?.Name) ? match.Name : _defaultName;
                var battery = isConnected ? BluetoothBatteryReader.TryReadBattery(_address) : null;

                _dispatcher.BeginInvoke(() =>
                {
                    if (_disposed)
                    {
                        return;
                    }

                    var changed = _paired != isPaired || _connected != isConnected ||
                                  _batteryPercent != battery || !string.Equals(_deviceName, name, StringComparison.Ordinal);

                    _paired = isPaired;
                    _connected = isConnected;
                    _batteryPercent = battery;
                    _deviceName = name;

                    if (isConnected && !_wasConnected)
                    {
                        _wasConnected = true;
                        DeviceConnected?.Invoke(this, battery);
                    }
                    else if (!isConnected)
                    {
                        _wasConnected = false;
                        _lowBatteryNotified = false;
                    }

                    if (isConnected && battery is { } pct)
                    {
                        var threshold = _settings.AudioLowBatteryPercent;
                        if (pct > threshold + 5)
                        {
                            _lowBatteryNotified = false;
                        }
                        else if (!_lowBatteryNotified && pct <= threshold)
                        {
                            _lowBatteryNotified = true;
                            if (_settings.NotifyOnLowBattery)
                            {
                                LowBattery?.Invoke(this, pct);
                            }
                        }
                    }

                    if (changed)
                    {
                        Changed?.Invoke(this, EventArgs.Empty);
                    }
                });
            }
            catch (Exception ex)
            {
                DeviceLog.Write($"{_defaultName} generic BT probe error: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _probing, 0);
            }
        });
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
    }
}
