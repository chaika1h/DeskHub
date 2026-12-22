using System.IO;
using System.Windows.Threading;
using DeskHub.Core.Samsung;
using DeskHub.Native;
using DeskHub.Services.Devices;

namespace DeskHub.Services;

/// <summary>
/// Manages the Bluetooth SPP RFCOMM connection to paired Samsung Galaxy Buds 2 (SM-R177).
/// Holds a passive reader thread while connected so battery, wearing state, and touch-and-hold
/// ANC switches stream in live with zero polling.
/// </summary>
internal sealed class GalaxyBudsService : IGalaxyBuds, IDisposable
{
    private static readonly TimeSpan DiscoveryInterval = TimeSpan.FromSeconds(4);

    private readonly AppSettings _settings;
    private readonly ulong _targetAddress;
    private readonly string _defaultName;
    private readonly string _modelId;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _discoveryTimer;
    private readonly BudsFrameDecoder _decoder = new();
    private readonly object _connGate = new();

    private RfcommConnection? _connection;
    private CancellationTokenSource? _sessionCts;
    private ulong _address;
    private string _deviceName;
    private bool _paired;
    private bool _connected;
    private bool _connecting;
    private bool _connectNotified;
    private bool _receivedExtendedStatus;
    private bool _managerInfoSent;
    private bool _versionRequested;
    private bool _lowLeftNotified;
    private bool _lowRightNotified;
    private bool _disposed;
    private DateTime _lastLocalAncWriteUtc = DateTime.MinValue;
    private DateTime _lastQuickSyncUtc = DateTime.MinValue;
    private BudsState _state = new();

    public GalaxyBudsService(AppSettings settings, ulong targetAddress = 0, string defaultName = "Galaxy Buds 2", string modelId = "buds2")
    {
        _settings = settings;
        _targetAddress = targetAddress;
        _defaultName = string.IsNullOrWhiteSpace(defaultName) ? "Galaxy Buds 2" : defaultName;
        _modelId = string.IsNullOrWhiteSpace(modelId) ? "buds2" : modelId;
        _deviceName = _defaultName;
        _address = targetAddress;
        _discoveryTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = DiscoveryInterval };
        _discoveryTimer.Tick += (_, _) => ProbeAsync();
    }

    public string DeviceName => _deviceName;
    public ulong Address => _address != 0 ? _address : _targetAddress;
    public bool IsBuds2 => string.Equals(_modelId, "buds2", StringComparison.OrdinalIgnoreCase);
    public bool IsPaired => _paired;
    public bool Connected => _connected;
    public bool Connecting => _connecting;
    public BudsState State => _state;

    public string StatusText => _connected
        ? Loc.T("Connected")
        : _connecting
            ? Loc.T("Connecting")
            : _paired
                ? Loc.T("Disconnected")
                : Loc.T("NotPaired");

    public event EventHandler? Changed;
    public event EventHandler<BudsNoiseMode>? NoiseModeChangedByDevice;
    public event EventHandler<BudsState>? BudsConnected;
    public event EventHandler<(string Side, int Percent)>? LowBattery;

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

    /// <summary>
    /// Refreshes Galaxy Buds state. When already connected, cycles only the SPP RFCOMM socket
    /// (leaving Bluetooth audio untouched) so the earbuds push a fresh ExtendedStatusUpdated snapshot.
    /// </summary>
    public Task RefreshAsync()
    {
        if (_connected)
        {
            DeviceLog.Write($"{_defaultName}: manual refresh — cycling RFCOMM session for fresh status snapshot");
            CloseConnection(keepState: true);
        }
        ProbeAsync();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Nudges the earbuds with ManagerInfo if connected without a status snapshot yet.
    /// </summary>
    public void RequestQuickSync()
    {
        if (_disposed || !_connected || _receivedExtendedStatus)
        {
            return;
        }
        var now = DateTime.UtcNow;
        if (now - _lastQuickSyncUtc < TimeSpan.FromSeconds(2))
        {
            return;
        }
        _lastQuickSyncUtc = now;
        SendManagerInfoAsync();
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
                    : FindGalaxyBuds2(paired);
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

    private static PairedBluetoothDevice? FindGalaxyBuds2(List<PairedBluetoothDevice> devices)
    {
        var sppNew = devices
            .Where(d => d.Services.Contains(BudsConstants.SppNewUuid))
            .ToList();

        // 1. Exact hardware model id in vendor UUID (survives custom device renames).
        var byId = sppNew.FirstOrDefault(d =>
            d.Services.Select(BudsProtocol.TryExtractDeviceId)
                      .Any(id => id is { } v && BudsConstants.Buds2DeviceIds.Contains(v)));
        if (byId is not null)
        {
            return byId;
        }

        // 2. Name match (avoiding Buds2 Pro if both are paired).
        return sppNew.FirstOrDefault(d =>
                   (d.Name.Contains("Buds2", StringComparison.OrdinalIgnoreCase) ||
                    d.Name.Contains("Buds 2", StringComparison.OrdinalIgnoreCase)) &&
                   !d.Name.Contains("Pro", StringComparison.OrdinalIgnoreCase))
            ?? sppNew.FirstOrDefault(d => d.Name.Contains("Galaxy Buds", StringComparison.OrdinalIgnoreCase))
            ?? (sppNew.Count == 1 ? sppNew[0] : null);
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
            DeviceLog.Write($"Galaxy Buds 2: connecting RFCOMM to {name} ({tag})");
            conn = BluetoothRfcomm.Connect(address, BudsConstants.SppNewUuid);

            lock (_connGate)
            {
                if (_disposed)
                {
                    conn.Dispose();
                    return;
                }
                _connection = conn;
                _sessionCts = new CancellationTokenSource();
                _decoder.Reset();
                _connected = true;
                _connecting = false;
                _connectNotified = false;
                _receivedExtendedStatus = false;
                _managerInfoSent = false;
                _versionRequested = false;
            }

            DeviceLog.Write("Galaxy Buds 2: RFCOMM connected");
            _dispatcher.BeginInvoke(() => Changed?.Invoke(this, EventArgs.Empty));

            var token = _sessionCts!.Token;
            var reader = new Thread(() => ReadLoop(conn, token))
            {
                IsBackground = true,
                Name = "DeskHub.BudsReader",
            };
            reader.Start();

            // If the buds did not immediately push ExtendedStatusUpdated on connect, send ManagerInfo
            // proactively after a brief settle window.
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(1200, token);
                    if (!token.IsCancellationRequested && !_receivedExtendedStatus && !_managerInfoSent)
                    {
                        SendManagerInfoAsync();
                    }
                }
                catch (OperationCanceledException)
                {
                }
            });
        }
        catch (Exception ex)
        {
            conn?.Dispose();
            DeviceLog.Write($"Galaxy Buds 2: connect failed ({ex.Message})");
            lock (_connGate)
            {
                _connecting = false;
                _connected = false;
                _connection = null;
            }
            _dispatcher.BeginInvoke(() => Changed?.Invoke(this, EventArgs.Empty));
        }
    }

    private void SendManagerInfoAsync()
    {
        _managerInfoSent = true;
        _ = Task.Run(() =>
        {
            try
            {
                SendFrame(BudsProtocol.BuildManagerInfo());
            }
            catch (Exception ex)
            {
                DeviceLog.Write($"Galaxy Buds 2: ManagerInfo send failed ({ex.Message})");
            }
        });
    }

    private void RequestVersionInfoAsync()
    {
        _versionRequested = true;
        _ = Task.Run(() =>
        {
            try
            {
                Thread.Sleep(120);
                SendFrame(BudsProtocol.BuildRequestVersionInfo());
            }
            catch (Exception ex)
            {
                DeviceLog.Write($"Galaxy Buds 2: VersionInfo request failed ({ex.Message})");
            }
        });
    }

    private void ReadLoop(RfcommConnection conn, CancellationToken token)
    {
        var buffer = new byte[1024];
        var rawMismatchLogs = 0;
        try
        {
            while (!token.IsCancellationRequested && conn.IsOpen)
            {
                var n = conn.Receive(buffer);
                if (n <= 0)
                {
                    break;
                }

                var messages = _decoder.Feed(buffer.AsSpan(0, n));
                if (messages.Count == 0 && rawMismatchLogs < 4)
                {
                    rawMismatchLogs++;
                    DeviceLog.Write($"Galaxy Buds 2: rx {n}B (buffering/unmatched): {Convert.ToHexString(buffer, 0, Math.Min(n, 32))}");
                }
                foreach (var msg in messages)
                {
                    HandleIncomingMessage(msg);
                }
            }
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                DeviceLog.Write($"Galaxy Buds 2: read loop ended ({ex.Message})");
            }
        }
        finally
        {
            HandleDisconnected(conn);
        }
    }

    private void HandleIncomingMessage(BudsMessage msg)
    {
        if (msg.MsgId == BudsMsgIds.ExtendedStatusUpdated)
        {
            _receivedExtendedStatus = true;
            if (!_managerInfoSent)
            {
                SendManagerInfoAsync();
            }
            if (!_versionRequested)
            {
                RequestVersionInfoAsync();
            }
        }

        if (msg.MsgId is BudsMsgIds.ExtendedStatusUpdated or BudsMsgIds.NoiseControlsUpdate or BudsMsgIds.Ack or BudsMsgIds.VersionInfo)
        {
            var preview = msg.Payload.Length > 0
                ? Convert.ToHexString(msg.Payload, 0, Math.Min(msg.Payload.Length, 16))
                : string.Empty;
            DeviceLog.Write($"Galaxy Buds 2: msg {msg.MsgId} ({msg.Payload.Length}B) {preview}");
        }

        _dispatcher.BeginInvoke(() =>
        {
            var result = BudsProtocol.ApplyMessage(_state, msg, _modelId);
            _state = result.State;

            if (!_connectNotified && (_state.BatteryLeft is not null || _state.BatteryRight is not null))
            {
                _connectNotified = true;
                BudsConnected?.Invoke(this, _state);
            }

            CheckLowBattery(_state);

            var suppressAncOsd = (DateTime.UtcNow - _lastLocalAncWriteUtc) < TimeSpan.FromMilliseconds(1500);
            if (result.NoiseChangedByDevice && !suppressAncOsd && _state.NoiseMode is { } newMode)
            {
                NoiseModeChangedByDevice?.Invoke(this, newMode);
            }

            Changed?.Invoke(this, EventArgs.Empty);
        });
    }

    private void CheckLowBattery(BudsState s)
    {
        var threshold = _settings.AudioLowBatteryPercent;

        CheckSide(s.BatteryLeft, s.IsLeftCharging, s.PlacementLeft, Loc.T("LeftBud"), threshold, ref _lowLeftNotified);
        CheckSide(s.BatteryRight, s.IsRightCharging, s.PlacementRight, Loc.T("RightBud"), threshold, ref _lowRightNotified);
    }

    private void CheckSide(int? pct, bool charging, BudsPlacement placement, string sideName, int threshold, ref bool notified)
    {
        if (pct is not { } value || placement == BudsPlacement.Disconnected)
        {
            return;
        }
        if (charging || value > threshold + 5)
        {
            notified = false;
            return;
        }
        if (!notified && value <= threshold)
        {
            notified = true;
            if (_settings.NotifyOnLowBattery)
            {
                LowBattery?.Invoke(this, (sideName, value));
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
        DeviceLog.Write("Galaxy Buds 2: disconnected");
        _dispatcher.BeginInvoke(() =>
        {
            _state = new BudsState();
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
            throw new IOException("Galaxy Buds 2 are not connected.");
        }
        conn.Send(frame);
    }

    // ---- control commands ----------------------------------------------------

    public async Task<bool> SetNoiseModeAsync(BudsNoiseMode mode, bool fromUserUi = true)
    {
        if (!_connected)
        {
            return false;
        }
        if (fromUserUi)
        {
            _lastLocalAncWriteUtc = DateTime.UtcNow;
        }
        try
        {
            await Task.Run(() => SendFrame(BudsProtocol.BuildSetNoiseMode(mode)));
            _state = _state with { NoiseMode = mode };
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"Galaxy Buds 2 set noise mode failed: {ex.Message}");
            return false;
        }
    }

    public async Task<BudsNoiseMode?> CycleNoiseModeAsync()
    {
        if (!_connected)
        {
            return null;
        }
        var next = BudsProtocol.NextCycleMode(_state.NoiseMode);
        return await SetNoiseModeAsync(next, fromUserUi: true) ? next : null;
    }

    public async Task<bool> SetAmbientVolumeAsync(int level)
    {
        if (!_connected)
        {
            return false;
        }
        var clamped = Math.Clamp(level, BudsConstants.MinAmbientVolume, BudsConstants.MaxAmbientVolume);
        try
        {
            await Task.Run(() => SendFrame(BudsProtocol.BuildSetAmbientVolume(clamped)));
            _state = _state with { AmbientVolume = clamped };
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"Galaxy Buds 2 set ambient volume failed: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> SetEqPresetAsync(BudsEqPreset preset)
    {
        if (!_connected)
        {
            return false;
        }
        try
        {
            await Task.Run(() => SendFrame(BudsProtocol.BuildSetEqualizer(preset)));
            _state = _state with { EqPreset = preset };
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"Galaxy Buds 2 set EQ failed: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> SetGamingModeAsync(bool enabled)
    {
        if (!_connected)
        {
            return false;
        }
        try
        {
            await Task.Run(() => SendFrame(BudsProtocol.BuildSetGamingMode(enabled)));
            _state = _state with { GamingMode = enabled };
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"Galaxy Buds 2 set gaming mode failed: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> SetTouchpadLockAsync(bool locked)
    {
        if (!_connected)
        {
            return false;
        }
        try
        {
            var current = _state.Touch;
            await Task.Run(() => SendFrame(BudsProtocol.BuildSetTouchpadLock(locked, current)));
            _state = _state with { Touch = current with { Locked = locked } };
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"Galaxy Buds 2 set touchpad lock failed: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> SetSeamlessConnectionAsync(bool enabled)
    {
        if (!_connected)
        {
            return false;
        }
        try
        {
            await Task.Run(() => SendFrame(BudsProtocol.BuildSetSeamlessConnection(enabled)));
            _state = _state with { SeamlessConnection = enabled };
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"Galaxy Buds 2 set seamless failed: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> SetExtraHighAmbientAsync(bool enabled)
    {
        if (!_connected || !IsBuds2)
        {
            return false;
        }
        try
        {
            await Task.Run(() => SendFrame(BudsProtocol.BuildSetExtraHighAmbient(enabled)));
            _state = _state with { ExtraHighAmbient = enabled };
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"Galaxy Buds 2 set extra high ambient failed: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> SetAncWithOneEarbudAsync(bool enabled)
    {
        if (!_connected || !IsBuds2)
        {
            return false;
        }
        try
        {
            await Task.Run(() => SendFrame(BudsProtocol.BuildSetAncWithOneEarbud(enabled)));
            _state = _state with { NoiseControlsWithOneEarbud = enabled };
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"Galaxy Buds 2 set ANC with one earbud failed: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> SetAudioBalanceAsync(int balance)
    {
        if (!_connected || !IsBuds2)
        {
            return false;
        }
        var clamped = Math.Clamp(balance, BudsConstants.MinAudioBalance, BudsConstants.MaxAudioBalance);
        try
        {
            await Task.Run(() => SendFrame(BudsProtocol.BuildSetAudioBalance(clamped)));
            _state = _state with { AudioBalance = clamped };
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"Galaxy Buds 2 set audio balance failed: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> SetTouchHoldOptionsAsync(BudsTouchHoldAction left, BudsTouchHoldAction right)
    {
        if (!_connected || !IsBuds2)
        {
            return false;
        }
        try
        {
            await Task.Run(() => SendFrame(BudsProtocol.BuildSetTouchpadOptions(left, right)));
            _state = _state with { TouchHoldLeft = left, TouchHoldRight = right };
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"Galaxy Buds 2 set touch hold options failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>Sets the touch-and-hold "Switch noise controls" pair for each earbud (Buds 2 only).</summary>
    public async Task<bool> SetTouchHoldNoiseCycleAsync(BudsNoiseCycle left, BudsNoiseCycle right)
    {
        if (!_connected || !IsBuds2)
        {
            return false;
        }
        try
        {
            var dualSide = BudsProtocol.SupportsDualSideNoiseCycle(_state.Revision);
            if (!dualSide)
            {
                // Older firmware has one shared setting: both earbuds follow the right/main value.
                left = right;
            }
            await Task.Run(() => SendFrame(BudsProtocol.BuildSetTouchHoldNoiseCycle(left, right, dualSide)));
            _state = _state with { TouchNoiseCycleLeft = left, TouchNoiseCycleRight = right };
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"Galaxy Buds 2 set touch-and-hold noise cycle failed: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> SetOutsideDoubleTapAsync(bool enabled)
    {
        if (!_connected || !IsBuds2)
        {
            return false;
        }
        try
        {
            await Task.Run(() => SendFrame(BudsProtocol.BuildSetOutsideDoubleTap(enabled)));
            _state = _state with { OutsideDoubleTap = enabled };
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"Galaxy Buds 2 set outside double-tap failed: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> SetFindMyEarbudsAsync(bool start)
    {
        if (!_connected)
        {
            return false;
        }
        try
        {
            await Task.Run(() => SendFrame(BudsProtocol.BuildFindMyEarbuds(start)));
            _state = _state with { FindMyEarbudsActive = start };
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"Galaxy Buds 2 find my earbuds failed: {ex.Message}");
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
        DeviceLog.Write($"Galaxy Buds 2: disconnect ACL result={ok}");
        return ok;
    }

    private void CloseConnection(bool keepState = false)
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
            _receivedExtendedStatus = false;
            _managerInfoSent = false;
            _versionRequested = false;
        }
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        cts?.Dispose();
        conn?.Dispose();
        _dispatcher.BeginInvoke(() =>
        {
            if (!keepState)
            {
                _state = new BudsState();
            }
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
