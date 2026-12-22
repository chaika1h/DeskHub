using System.IO;
using System.Windows.Threading;
using DeskHub.Core.Nothing;
using DeskHub.Native;
using DeskHub.Services.Devices;

namespace DeskHub.Services;

/// <summary>
/// Manages the Bluetooth RFCOMM connection to a paired CMF Headphone Pro (B175).
/// When connected, holds a passive blocking RFCOMM reader thread (zero polling) so live
/// battery updates and earcup ANC button changes arrive instantaneously.
/// </summary>
internal sealed class CmfHeadphoneService : INothingHeadphones, IDisposable
{
    private static readonly TimeSpan DiscoveryInterval = TimeSpan.FromSeconds(4);

    private readonly AppSettings _settings;
    private readonly ulong _targetAddress;
    private readonly string _defaultName;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _discoveryTimer;
    private readonly NothingOpCounter _ops = new();
    private readonly NothingFrameDecoder _decoder = new();
    private readonly object _connGate = new();

    private RfcommConnection? _connection;
    private CancellationTokenSource? _sessionCts;
    private ulong _address;
    private string _deviceName;
    private bool _paired;
    private bool _connected;
    private bool _connecting;
    private bool _connectNotified;
    private bool _lowBatteryNotified;
    private bool _disposed;
    private DateTime _lastLocalAncWriteUtc = DateTime.MinValue;
    private NothingAncMode _preferredAnc = NothingAncMode.Adaptive;
    private NothingState _state = new();

    public CmfHeadphoneService(AppSettings settings, ulong targetAddress = 0, string defaultName = "CMF Headphone Pro")
    {
        _settings = settings;
        _targetAddress = targetAddress;
        _defaultName = string.IsNullOrWhiteSpace(defaultName) ? "CMF Headphone Pro" : defaultName;
        _deviceName = _defaultName;
        _address = targetAddress;
        _discoveryTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = DiscoveryInterval };
        _discoveryTimer.Tick += (_, _) => ProbeAsync();
    }

    public string DeviceName => _deviceName;
    public ulong Address => _address != 0 ? _address : _targetAddress;
    public bool IsPaired => _paired;
    public bool Connected => _connected;
    public bool Connecting => _connecting;
    public NothingState State => _state;
    public NothingAncMode PreferredAnc => _preferredAnc;

    public string StatusText => _connected
        ? Loc.T("Connected")
        : _connecting
            ? Loc.T("Connecting")
            : _paired
                ? Loc.T("Disconnected")
                : Loc.T("NotPaired");

    public event EventHandler? Changed;
    public event EventHandler<NothingAncMode>? AncChangedByDevice;
    public event EventHandler<int?>? HeadsetConnected;
    public event EventHandler<int>? LowBattery;

    public void Start()
    {
        _discoveryTimer.Start();
        ProbeAsync();
    }

    public void OnDevicesChanged() => ProbeAsync();

    public void OnResumed()
    {
        DeviceLog.Write($"{_defaultName}: PC resumed, resetting RFCOMM link");
        CloseConnection();
        ProbeAsync();
    }

    private DateTime _lastQuickSyncUtc = DateTime.MinValue;

    public Task RefreshAsync()
    {
        if (!_connected)
        {
            ProbeAsync();
            return Task.CompletedTask;
        }
        return Task.Run(RunConnectSequence);
    }

    /// <summary>
    /// Fast lightweight sync (ANC + EQ + Spatial + Latency + Battery) called when the window
    /// regains focus, keeping DeskHub in sync with changes made from a phone's Nothing X app.
    /// </summary>
    public void RequestQuickSync()
    {
        if (!_connected || (DateTime.UtcNow - _lastQuickSyncUtc) < TimeSpan.FromSeconds(2))
        {
            return;
        }
        _lastQuickSyncUtc = DateTime.UtcNow;
        _ = Task.Run(() =>
        {
            try
            {
                SendFrame(NothingProtocol.BuildReadAnc(_ops.Next()));
                Thread.Sleep(40);
                SendFrame(NothingProtocol.BuildReadBattery(_ops.Next()));
                Thread.Sleep(40);
                SendFrame(NothingProtocol.BuildReadEqPreset(_ops.Next()));
                Thread.Sleep(40);
                SendFrame(NothingProtocol.BuildReadSpatial(_ops.Next()));
                Thread.Sleep(40);
                SendFrame(NothingProtocol.BuildReadLowLatency(_ops.Next()));
                Thread.Sleep(40);
                SendFrame(NothingProtocol.BuildReadPersonalSound(_ops.Next()));
            }
            catch (Exception ex)
            {
                DeviceLog.Write($"CMF quick sync error: {ex.Message}");
            }
        });
    }

    private void ProbeAsync()
    {
        if (_disposed || _connected || _connecting)
        {
            return;
        }

        Task.Run(() =>
        {
            try
            {
                var paired = BluetoothRfcomm.EnumeratePairedDevices();
                var match = _targetAddress != 0
                    ? paired.FirstOrDefault(d => d.Address == _targetAddress)
                    : FindCmfHeadphonePro(paired);
                if (match is null)
                {
                    UpdateDiscoveryState(paired: false, name: _defaultName, address: _targetAddress);
                    return;
                }

                UpdateDiscoveryState(paired: true, name: string.IsNullOrWhiteSpace(match.Name) ? _defaultName : match.Name, address: match.Address);
                if (match.Connected)
                {
                    ConnectAndListen(match.Address, match.Name);
                }
            }
            catch (Exception ex)
            {
                DeviceLog.Write($"{_defaultName} discovery error: {ex.Message}");
            }
        });
    }

    private static PairedBluetoothDevice? FindCmfHeadphonePro(List<PairedBluetoothDevice> devices)
    {
        var ntDevices = devices
            .Where(d => d.Services.Contains(NothingConstants.ControlServiceUuid))
            .ToList();

        // Prefer explicit CMF Headphone Pro name match; fall back to any connected Nothing NT Link headphone.
        return ntDevices.FirstOrDefault(d => d.Name.Contains("CMF", StringComparison.OrdinalIgnoreCase) &&
                                             d.Name.Contains("Headphone", StringComparison.OrdinalIgnoreCase))
            ?? ntDevices.FirstOrDefault(d => d.Name.Contains("Headphone Pro", StringComparison.OrdinalIgnoreCase))
            ?? ntDevices.FirstOrDefault(d => d.Name.Contains("CMF", StringComparison.OrdinalIgnoreCase))
            ?? (ntDevices.Count == 1 ? ntDevices[0] : null);
    }

    private void UpdateDiscoveryState(bool paired, string name, ulong address)
    {
        if (_paired == paired && _deviceName == name && _address == address)
        {
            return;
        }
        _dispatcher.BeginInvoke(() =>
        {
            _paired = paired;
            _deviceName = name;
            _address = address;
            Changed?.Invoke(this, EventArgs.Empty);
        });
    }

    private void ConnectAndListen(ulong address, string name)
    {
        lock (_connGate)
        {
            if (_disposed || _connected || _connecting)
            {
                return;
            }
            _connecting = true;
        }

        _dispatcher.BeginInvoke(() => Changed?.Invoke(this, EventArgs.Empty));

        RfcommConnection? conn = null;
        try
        {
            var tag = DeskHub.Core.Diagnostics.LogRedactor.ShortDeviceHash(address, _settings.GetOrCreateLogSalt());
            DeviceLog.Write($"CMF Headphone Pro: connecting RFCOMM to {name} ({tag})");
            conn = BluetoothRfcomm.Connect(address, NothingConstants.ControlServiceUuid);

            lock (_connGate)
            {
                if (_disposed)
                {
                    conn.Dispose();
                    return;
                }
                _connection = conn;
                _sessionCts = new CancellationTokenSource();
                _ops.Reset();
                _decoder.Reset();
                _connected = true;
                _connecting = false;
                _connectNotified = false;
            }

            DeviceLog.Write("CMF Headphone Pro: RFCOMM connected");
            _dispatcher.BeginInvoke(() => Changed?.Invoke(this, EventArgs.Empty));

            var token = _sessionCts!.Token;
            var reader = new Thread(() => ReadLoop(conn, token))
            {
                IsBackground = true,
                Name = "DeskHub.CmfReader",
            };
            reader.Start();

            RunConnectSequence();
        }
        catch (Exception ex)
        {
            conn?.Dispose();
            DeviceLog.Write($"CMF Headphone Pro: connect failed ({ex.Message})");
            lock (_connGate)
            {
                _connecting = false;
                _connected = false;
                _connection = null;
            }
            _dispatcher.BeginInvoke(() => Changed?.Invoke(this, EventArgs.Empty));
        }
    }

    private void RunConnectSequence()
    {
        // Matches Nothing X / ear-web B175 initialization sequence with gentle pacing.
        try
        {
            SendFrame(NothingProtocol.BuildReadBattery(_ops.Next()));
            Thread.Sleep(100);
            SendFrame(NothingProtocol.BuildReadEqPreset(_ops.Next()));
            Thread.Sleep(100);
            SendFrame(NothingProtocol.BuildReadFirmware(_ops.Next()));
            Thread.Sleep(100);
            SendFrame(NothingProtocol.BuildWriteUtcTime(_ops.Next(), DateTimeOffset.UtcNow));
            Thread.Sleep(100);
            SendFrame(NothingProtocol.BuildReadLowLatency(_ops.Next()));
            Thread.Sleep(100);
            SendFrame(NothingProtocol.BuildReadAnc(_ops.Next()));
            Thread.Sleep(100);
            SendFrame(NothingProtocol.BuildReadSpatial(_ops.Next()));
            Thread.Sleep(100);
            SendFrame(NothingProtocol.BuildReadPersonalSound(_ops.Next()));
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"CMF Headphone Pro: connect sequence error ({ex.Message})");
        }
    }

    private void ReadLoop(RfcommConnection conn, CancellationToken token)
    {
        var buffer = new byte[1024];
        try
        {
            while (!token.IsCancellationRequested && conn.IsOpen)
            {
                var n = conn.Receive(buffer);
                if (n <= 0)
                {
                    break;
                }

                _ops.OnReceived();
                var frames = _decoder.Feed(buffer.AsSpan(0, n));
                foreach (var frame in frames)
                {
                    HandleIncomingFrame(frame);
                }
            }
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                DeviceLog.Write($"CMF Headphone Pro: read loop ended ({ex.Message})");
            }
        }
        finally
        {
            HandleDisconnected(conn);
        }
    }

    private void HandleIncomingFrame(NothingIncomingFrame frame)
    {
        _dispatcher.BeginInvoke(() =>
        {
            var previousAnc = _state.AncMode;
            var result = NothingProtocol.ApplyFrame(_state, frame);
            _state = result.State;

            // Log push frames (0xE0xx / 0x60xx) so on-device / multipoint sync is traceable in device.log.
            if ((frame.CommandId & 0xF000) is 0xE000 or 0x6000)
            {
                DeviceLog.Write($"CMF push 0x{frame.CommandId:X4} payload={Convert.ToHexString(frame.Payload)}");
            }

            if (result.NeedsCustomEqRead)
            {
                _ = Task.Run(() =>
                {
                    try
                    {
                        SendFrame(NothingProtocol.BuildReadCustomEq(_ops.Next()));
                    }
                    catch (IOException)
                    {
                    }
                });
            }

            if (_state.AncMode is { } mode && NothingProtocol.IsNoiseCancelling(mode))
            {
                _preferredAnc = mode;
            }

            if (!_connectNotified && _state.BatteryPercent is not null)
            {
                _connectNotified = true;
                HeadsetConnected?.Invoke(this, _state.BatteryPercent);
            }

            CheckLowBattery(_state);

            var suppressAncOsd = (DateTime.UtcNow - _lastLocalAncWriteUtc) < TimeSpan.FromMilliseconds(1500);
            if ((result.AncChangedByDevice || (frame.CommandId == NothingCommandIds.ReplyAnc && previousAnc is not null && previousAnc != _state.AncMode))
                && !suppressAncOsd && _state.AncMode is { } newMode)
            {
                AncChangedByDevice?.Invoke(this, newMode);
            }

            Changed?.Invoke(this, EventArgs.Empty);
        });
    }

    private void CheckLowBattery(NothingState state)
    {
        if (state.BatteryPercent is not { } pct)
        {
            return;
        }
        var threshold = _settings.AudioLowBatteryPercent;
        if (state.IsCharging || pct > threshold + 5)
        {
            _lowBatteryNotified = false;
            return;
        }
        if (!_lowBatteryNotified && pct <= threshold)
        {
            _lowBatteryNotified = true;
            if (_settings.NotifyOnLowBattery)
            {
                LowBattery?.Invoke(this, pct);
            }
        }
    }

    private void HandleDisconnected(RfcommConnection ended)
    {
        lock (_connGate)
        {
            if (!ReferenceEquals(_connection, ended))
            {
                return;
            }
            _connection = null;
            _connected = false;
            _connecting = false;
            _connectNotified = false;
        }
        ended.Dispose();
        DeviceLog.Write("CMF Headphone Pro: disconnected");
        _dispatcher.BeginInvoke(() =>
        {
            _state = new NothingState();
            Changed?.Invoke(this, EventArgs.Empty);
        });
    }

    private void SendFrame(byte[] frame)
    {
        RfcommConnection? conn;
        lock (_connGate)
        {
            conn = _connection;
        }
        if (conn is null || !conn.IsOpen)
        {
            throw new IOException("CMF Headphone Pro is not connected.");
        }
        conn.Send(frame);
    }

    // ---- control commands ----------------------------------------------------

    public async Task<bool> SetAncModeAsync(NothingAncMode mode, bool fromUserUi = true)
    {
        if (!_connected)
        {
            return false;
        }
        if (fromUserUi)
        {
            _lastLocalAncWriteUtc = DateTime.UtcNow;
        }
        if (NothingProtocol.IsNoiseCancelling(mode))
        {
            _preferredAnc = mode;
        }
        try
        {
            await Task.Run(() => SendFrame(NothingProtocol.BuildSetAnc(_ops.Next(), mode)));
            _state = _state with { AncMode = mode };
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"CMF set ANC failed: {ex.Message}");
            return false;
        }
    }

    public async Task<NothingAncMode?> CycleAncModeAsync()
    {
        if (!_connected)
        {
            return null;
        }
        var next = NothingProtocol.NextCycleMode(_state.AncMode, _preferredAnc);
        return await SetAncModeAsync(next, fromUserUi: true) ? next : null;
    }

    public async Task<bool> SetEqPresetAsync(NothingEqPreset preset)
    {
        if (!_connected)
        {
            return false;
        }
        try
        {
            await Task.Run(() =>
            {
                SendFrame(NothingProtocol.BuildSetEqPreset(_ops.Next(), preset));
                if (preset == NothingEqPreset.Custom)
                {
                    Thread.Sleep(50);
                    SendFrame(NothingProtocol.BuildReadCustomEq(_ops.Next()));
                }
            });
            _state = _state with { EqPreset = preset };
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"CMF set EQ preset failed: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> SetCustomEqAsync(NothingCustomEq eq)
    {
        if (!_connected)
        {
            return false;
        }
        var clamped = eq.Clamped();
        try
        {
            await Task.Run(() =>
            {
                if (_state.EqPreset != NothingEqPreset.Custom)
                {
                    SendFrame(NothingProtocol.BuildSetEqPreset(_ops.Next(), NothingEqPreset.Custom));
                    Thread.Sleep(40);
                }
                SendFrame(NothingProtocol.BuildSetCustomEq(_ops.Next(), clamped));
            });
            _state = _state with { EqPreset = NothingEqPreset.Custom, CustomEq = clamped };
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"CMF set custom EQ failed: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> SetSpatialModeAsync(NothingSpatialMode mode)
    {
        if (!_connected)
        {
            return false;
        }
        try
        {
            await Task.Run(() => SendFrame(NothingProtocol.BuildSetSpatial(_ops.Next(), mode)));
            _state = _state with { SpatialMode = mode };
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"CMF set spatial failed: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> SetLowLatencyAsync(bool enabled)
    {
        if (!_connected)
        {
            return false;
        }
        try
        {
            await Task.Run(() => SendFrame(NothingProtocol.BuildSetLowLatency(_ops.Next(), enabled)));
            _state = _state with { LowLatency = enabled };
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"CMF set low latency failed: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> SetPersonalSoundAsync(bool enabled)
    {
        if (!_connected)
        {
            return false;
        }
        try
        {
            await Task.Run(() => SendFrame(NothingProtocol.BuildSetPersonalSound(_ops.Next(), enabled)));
            _state = _state with { PersonalSound = enabled };
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"CMF set personal sound failed: {ex.Message}");
            return false;
        }
    }

    public Task<bool> ConnectAsync() => BluetoothAdapterHelpers.ConnectAsync(Address, OnDevicesChanged, RefreshAsync);

    public async Task<bool> DisconnectAsync()
    {
        var addr = _address;
        CloseConnection();
        if (addr == 0)
        {
            return false;
        }
        var ok = await Task.Run(() => BluetoothRfcomm.TryDisconnectDevice(addr));
        DeviceLog.Write($"CMF Headphone Pro: disconnect ACL result={ok}");
        return ok;
    }

    private void CloseConnection()
    {
        RfcommConnection? conn;
        CancellationTokenSource? cts;
        lock (_connGate)
        {
            conn = _connection;
            cts = _sessionCts;
            _connection = null;
            _sessionCts = null;
            _connected = false;
            _connecting = false;
            _connectNotified = false;
        }
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        cts?.Dispose();
        conn?.Dispose();
        _dispatcher.BeginInvoke(() =>
        {
            _state = new NothingState();
            Changed?.Invoke(this, EventArgs.Empty);
        });
    }

    public void Dispose()
    {
        _disposed = true;
        _discoveryTimer.Stop();
        CloseConnection();
    }
}
