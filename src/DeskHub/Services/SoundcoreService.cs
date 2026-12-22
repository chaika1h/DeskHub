using System.IO;
using System.Windows.Threading;
using DeskHub.Core.Soundcore;
using DeskHub.Native;
using DeskHub.Services.Devices;

namespace DeskHub.Services;

/// <summary>
/// Manages the Bluetooth RFCOMM session for any Anker Soundcore headphone or earbud pair
/// (Q20i/Q21i NC, Q11i, Life Q30/Q35, Space One/Pro/Q45/2, Liberty 3 Pro/4/4 NC/4 Pro/5,
/// Space A40, P20i/P30i/P40i, Sport X20, and unlisted Soundcore fallback).
/// </summary>
internal sealed class SoundcoreService : ISoundcoreAudio, IDisposable
{
    private static readonly TimeSpan DiscoveryInterval = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan PeriodicSyncInterval = TimeSpan.FromSeconds(15);

    private readonly AppSettings _settings;
    private readonly ulong _targetAddress;
    private readonly string _defaultName;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _discoveryTimer;
    private readonly DispatcherTimer _syncTimer;
    private readonly SoundcoreFrameDecoder _decoder = new();
    private readonly SoundcoreSession _session;
    private readonly object _connGate = new();
    private readonly object _sessionGate = new();

    private RfcommConnection? _connection;
    private CancellationTokenSource? _sessionCts;
    private CancellationTokenSource? _confirmSyncCts;
    private ulong _address;
    private string _deviceName;
    private bool _paired;
    private bool _connected;
    private bool _connecting;
    private bool _connectNotified;
    private bool _lowBatteryNotified;
    private bool _disposed;
    private DateTime _lastLocalAmbientWriteUtc = DateTime.MinValue;
    private DateTime _lastQuickSyncUtc = DateTime.MinValue;

    public SoundcoreService(
        AppSettings settings,
        ulong targetAddress,
        SoundcoreModelProfile initialModel,
        string defaultName)
    {
        _settings = settings;
        _targetAddress = targetAddress;
        _defaultName = string.IsNullOrWhiteSpace(defaultName) ? initialModel.DefaultName : defaultName;
        _deviceName = _defaultName;
        _address = targetAddress;
        _session = new SoundcoreSession(initialModel);
        _discoveryTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = DiscoveryInterval };
        _discoveryTimer.Tick += (_, _) => ProbeAsync();
        _syncTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = PeriodicSyncInterval };
        _syncTimer.Tick += (_, _) =>
        {
            if (_connected && !_disposed)
            {
                _ = Task.Run(SendStateRequest);
            }
        };
    }

    public string DeviceName => _deviceName;
    public ulong Address => _address != 0 ? _address : _targetAddress;
    public bool IsPaired => _paired;
    public bool Connected => _connected;
    public bool Connecting => _connecting;

    public SoundcoreState State
    {
        get
        {
            lock (_sessionGate)
            {
                return _session.State;
            }
        }
    }

    public SoundcoreModelProfile Model
    {
        get
        {
            lock (_sessionGate)
            {
                return _session.Model;
            }
        }
    }

    public string StatusText => _connected
        ? Loc.T("Connected")
        : _connecting
            ? Loc.T("Connecting")
            : _paired
                ? Loc.T("Disconnected")
                : Loc.T("NotPaired");

    public event EventHandler? Changed;
    public event EventHandler<SoundcoreModelProfile>? ModelAutoDetected;
    public event EventHandler<SoundcoreAmbientMode>? AmbientChangedByDevice;
    public event EventHandler<SoundcoreState>? DeviceConnected;
    public event EventHandler<(string? Side, int Percent)>? LowBattery;

    public void Start()
    {
        _discoveryTimer.Start();
        _syncTimer.Start();
        ProbeAsync();
    }

    public void ApplyManualModel(SoundcoreModelProfile model)
    {
        lock (_sessionGate)
        {
            _session.SetModel(model);
        }
        NotifyChanged();
    }

    public void OnDevicesChanged() => ProbeAsync();

    public void OnResumed()
    {
        DeviceLog.Write($"{_defaultName}: PC resumed, resetting Soundcore RFCOMM link");
        CloseConnection();
        ProbeAsync();
    }

    public Task RefreshAsync()
    {
        if (!_connected)
        {
            ProbeAsync();
            return Task.CompletedTask;
        }
        return Task.Run(SendStateRequest);
    }

    public void RequestQuickSync()
    {
        if (!_connected || (DateTime.UtcNow - _lastQuickSyncUtc) < TimeSpan.FromSeconds(1.5))
        {
            return;
        }
        _lastQuickSyncUtc = DateTime.UtcNow;
        _ = Task.Run(SendStateRequest);
    }

    private void ScheduleConfirmSync(int delayMs = 650)
    {
        if (!_connected || _disposed) return;

        CancellationToken token;
        lock (_connGate)
        {
            _confirmSyncCts?.Cancel();
            _confirmSyncCts?.Dispose();
            _confirmSyncCts = new CancellationTokenSource();
            token = _confirmSyncCts.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(delayMs, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested && _connected && !_disposed)
                {
                    SendStateRequest();
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, token);
    }

    // ---- User controls -----------------------------------------------------

    private async Task<bool> SendBuildAsync(Func<SoundcoreSession, byte[]?> builder, bool markAmbient = false, bool confirmSync = true)
    {
        byte[]? frame;
        lock (_sessionGate)
        {
            frame = builder(_session);
        }
        if (frame is null) return false;
        if (markAmbient) _lastLocalAmbientWriteUtc = DateTime.UtcNow;
        var ok = await SendAsync(frame);
        if (ok)
        {
            NotifyChanged();
            if (confirmSync) ScheduleConfirmSync();
        }
        return ok;
    }

    public Task<bool> SetAmbientModeAsync(SoundcoreAmbientMode mode, bool fromUserUi = true) =>
        SendBuildAsync(s => s.BuildSetAmbientMode(mode), markAmbient: fromUserUi);

    public async Task<SoundcoreAmbientMode?> CycleAmbientModeAsync()
    {
        if (!_connected || !Model.SupportsNoiseControl)
        {
            return null;
        }

        var next = State.AmbientMode switch
        {
            SoundcoreAmbientMode.NoiseCanceling => SoundcoreAmbientMode.Transparency,
            SoundcoreAmbientMode.Transparency => SoundcoreAmbientMode.Normal,
            _ => SoundcoreAmbientMode.NoiseCanceling,
        };

        return await SetAmbientModeAsync(next, fromUserUi: true) ? next : null;
    }

    public Task<bool> SetAncSubModeAsync(SoundcoreAncSubMode subMode) =>
        SendBuildAsync(s => s.BuildSetAncSubMode(subMode), markAmbient: true);

    public Task<bool> SetAncModeKindAsync(SoundcoreAncModeKind kind) =>
        SendBuildAsync(s => s.BuildSetAncModeKind(kind), markAmbient: true);

    public Task<bool> SetAncLevelAsync(int level) =>
        SendBuildAsync(s => s.BuildSetAncLevel(level), markAmbient: true);

    public Task<bool> SetTransparencyModeAsync(SoundcoreTransparencyMode mode) =>
        SendBuildAsync(s => s.BuildSetTransparencyMode(mode), markAmbient: true);

    public Task<bool> SetWindNoiseAsync(bool enabled) =>
        SendBuildAsync(s => s.BuildSetWindNoise(enabled));

    public Task<bool> SetEqPresetAsync(ushort presetId) =>
        SendBuildAsync(s => s.BuildSetEqPreset(presetId));

    public Task<bool> SetCustomEqAsync(short[] eightBands) =>
        SendBuildAsync(s => s.BuildSetCustomEq(eightBands));

    public Task<bool> SetGamingModeAsync(bool enabled) =>
        SendBuildAsync(s => s.BuildSetGamingMode(enabled));

    public Task<bool> SetDualConnectionAsync(bool enabled) =>
        SendBuildAsync(s => s.BuildSetDualConnection(enabled));

    public Task<bool> SetWearingDetectionAsync(bool enabled) =>
        SendBuildAsync(s => s.BuildSetWearingDetection(enabled));

    public Task<bool> SetLdacAsync(bool enabled) =>
        SendBuildAsync(s => s.BuildSetLdac(enabled));

    public Task<bool> SetEasyChatAsync(bool enabled) =>
        SendBuildAsync(s => s.BuildSetEasyChat(enabled));

    public Task<bool> SetSoundFieldAsync(bool enabled) =>
        SendBuildAsync(s => s.BuildSetSoundField(enabled));

    public Task<bool> SetVoicePickupAsync(bool enabled) =>
        SendBuildAsync(s => s.BuildSetVoicePickup(enabled));

    public Task<bool> SetTouchToneAsync(bool enabled) =>
        SendBuildAsync(s => s.BuildSetTouchTone(enabled));

    public Task<bool> SetLowBatteryPromptAsync(bool enabled) =>
        SendBuildAsync(s => s.BuildSetLowBatteryPrompt(enabled));

    public Task<bool> SetInEarToneAsync(bool enabled) =>
        SendBuildAsync(s => s.BuildSetInEarTone(enabled));

    public Task<bool> SetAutoPowerOffAsync(bool enabled, int durationIndex) =>
        SendBuildAsync(s => s.BuildSetAutoPowerOff(enabled, durationIndex));

    public Task<bool> SetVolumeLimitAsync(bool enabled, int db) =>
        SendBuildAsync(s => s.BuildSetVolumeLimit(enabled, db));

    public Task<bool> SetFindDeviceAsync(bool active) =>
        SendBuildAsync(s => s.BuildSetFindDevice(active), confirmSync: false);

    public Task<bool> ConnectAsync() => BluetoothAdapterHelpers.ConnectAsync(Address, OnDevicesChanged, RefreshAsync);

    public Task<bool> DisconnectAsync()
    {
        var addr = Address;
        CloseConnection();
        if (addr == 0) return Task.FromResult(false);

        return Task.Run(() =>
        {
            var ok = BluetoothRfcomm.TryDisconnectDevice(addr);
            DeviceLog.Write($"{_defaultName}: ACL disconnect -> {ok}");
            return ok;
        });
    }

    // ---- Discovery & RFCOMM transport --------------------------------------

    private void ProbeAsync()
    {
        if (_disposed || _connected || _connecting)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                var paired = BluetoothRfcomm.EnumeratePairedDevices();
                var target = _targetAddress != 0
                    ? paired.FirstOrDefault(d => d.Address == _targetAddress)
                    : paired.FirstOrDefault(d => SoundcoreModels.MatchByUuidOrName(d.Name, d.Services) is not null);

                if (target is null)
                {
                    if (_paired)
                    {
                        _paired = false;
                        NotifyChanged();
                    }
                    return;
                }

                _address = target.Address;
                if (!string.IsNullOrWhiteSpace(target.Name))
                {
                    _deviceName = target.Name;
                }
                var pairedChanged = !_paired;
                _paired = true;

                if (!target.Connected)
                {
                    if (pairedChanged) NotifyChanged();
                    return;
                }

                if (_connecting || _connected || _disposed)
                {
                    return;
                }

                ConnectSocket(target);
            }
            catch (Exception ex)
            {
                DeviceLog.Write($"{_defaultName}: probe error: {ex.Message}");
            }
        });
    }

    private void ConnectSocket(PairedBluetoothDevice target)
    {
        _connecting = true;
        NotifyChanged();

        RfcommConnection? conn = null;
        try
        {
            // Try vendor UUIDs first (e.g. 0cf12d31-fac3-4553-bd80-d6832e7b3004), then SPP fallback.
            var candidates = new List<Guid>();
            foreach (var svc in target.Services)
            {
                if (SoundcoreProtocol.IsVendorServiceUuid(svc, out _))
                {
                    candidates.Add(svc);
                }
            }
            candidates.Add(SoundcoreProtocol.SppUuid);

            Exception? lastError = null;
            foreach (var uuid in candidates.Distinct())
            {
                try
                {
                    conn = BluetoothRfcomm.Connect(target.Address, uuid);
                    DeviceLog.Write($"{_defaultName}: connected RFCOMM on {uuid}");
                    break;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                }
            }

            if (conn is null)
            {
                DeviceLog.Write($"{_defaultName}: RFCOMM connect failed: {lastError?.Message}");
                _connecting = false;
                NotifyChanged();
                return;
            }

            CancellationToken token;
            lock (_connGate)
            {
                if (_disposed)
                {
                    conn.Dispose();
                    return;
                }
                _connection = conn;
                _sessionCts?.Cancel();
                _sessionCts?.Dispose();
                _sessionCts = new CancellationTokenSource();
                token = _sessionCts.Token;
            }

            _decoder.Reset();
            lock (_sessionGate)
            {
                _session.Reset();
            }

            _connecting = false;
            _connected = true;
            _connectNotified = false;
            _lowBatteryNotified = false;
            NotifyChanged();

            _ = Task.Run(() => ReadLoop(conn, token), token);
            _ = Task.Run(() => InitialHandshakeAsync(token), token);
        }
        catch (Exception ex)
        {
            conn?.Dispose();
            DeviceLog.Write($"{_defaultName}: connect exception: {ex.Message}");
            _connecting = false;
            NotifyChanged();
        }
    }

    private async Task InitialHandshakeAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(180, ct).ConfigureAwait(false);
            SendStateRequest();

            // Retry once after 1.5s if the headset hasn't answered yet (matches OpenSCQ30/QuickBuds).
            await Task.Delay(1500, ct).ConfigureAwait(false);
            bool gotState;
            lock (_sessionGate)
            {
                gotState = _session.HasInitialState;
            }
            if (!gotState && _connected && !ct.IsCancellationRequested)
            {
                SendStateRequest();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void SendStateRequest()
    {
        try
        {
            SendFrame(SoundcoreSession.BuildRequestState());
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"{_defaultName}: state request error: {ex.Message}");
        }
    }

    private void ReadLoop(RfcommConnection conn, CancellationToken ct)
    {
        var buf = new byte[1024];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var read = conn.Receive(buf);
                if (read <= 0)
                {
                    break;
                }

                var packets = _decoder.Push(buf.AsSpan(0, read));
                foreach (var pkt in packets)
                {
                    HandlePacket(pkt);
                }
            }
        }
        catch (IOException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            DeviceLog.Write($"{_defaultName}: read error: {ex.Message}");
        }
        finally
        {
            if (!_disposed)
            {
                CloseConnection();
            }
        }
    }

    private void HandlePacket(SoundcorePacket packet)
    {
        SoundcorePacketResult result;
        SoundcoreState snapshot;
        SoundcoreModelProfile detectedModel;

        lock (_sessionGate)
        {
            result = _session.ProcessPacket(packet);
            snapshot = _session.State;
            detectedModel = _session.Model;
        }

        if (result.NeedsResync)
        {
            ScheduleConfirmSync(350);
        }

        if (!result.StateChanged)
        {
            return;
        }

        if (result.ModelAutoDetected)
        {
            DeviceLog.Write($"{_defaultName}: auto-detected Soundcore model {detectedModel.Code} ({detectedModel.DefaultName})");
            _ = _dispatcher.BeginInvoke(() => ModelAutoDetected?.Invoke(this, detectedModel));
        }

        if (!_connectNotified && snapshot.SummaryBatteryPercent is not null)
        {
            _connectNotified = true;
            _ = _dispatcher.BeginInvoke(() => DeviceConnected?.Invoke(this, snapshot));
        }

        if (result.ExternalAmbientChanged is { } extMode &&
            (DateTime.UtcNow - _lastLocalAmbientWriteUtc) > TimeSpan.FromMilliseconds(1500))
        {
            _ = _dispatcher.BeginInvoke(() => AmbientChangedByDevice?.Invoke(this, extMode));
        }

        CheckLowBattery(snapshot);
        NotifyChanged();
    }

    private void CheckLowBattery(SoundcoreState s)
    {
        if (!_settings.NotifyOnLowBattery) return;
        var threshold = _settings.AudioLowBatteryPercent;

        if (s.Model.IsEarbuds)
        {
            var leftLow = s.BatteryLeft is { } l && !s.IsChargingLeft && l <= threshold;
            var rightLow = s.BatteryRight is { } r && !s.IsChargingRight && r <= threshold;
            if ((leftLow || rightLow) && !_lowBatteryNotified)
            {
                _lowBatteryNotified = true;
                var side = leftLow && rightLow ? "L/R" : leftLow ? "L" : "R";
                var pct = leftLow && rightLow ? Math.Min(s.BatteryLeft!.Value, s.BatteryRight!.Value)
                    : leftLow ? s.BatteryLeft!.Value : s.BatteryRight!.Value;
                _ = _dispatcher.BeginInvoke(() => LowBattery?.Invoke(this, (side, pct)));
            }
            else if (!leftLow && !rightLow && s.LowestBudBattery is { } lo && lo > threshold + 5)
            {
                _lowBatteryNotified = false;
            }
        }
        else if (s.BatterySingle is { } pct)
        {
            if (!s.IsChargingSingle && pct <= threshold && !_lowBatteryNotified)
            {
                _lowBatteryNotified = true;
                _ = _dispatcher.BeginInvoke(() => LowBattery?.Invoke(this, (null, pct)));
            }
            else if (pct > threshold + 5)
            {
                _lowBatteryNotified = false;
            }
        }
    }

    private Task<bool> SendAsync(byte[] frame)
    {
        if (!_connected)
        {
            return Task.FromResult(false);
        }

        return Task.Run(() =>
        {
            try
            {
                SendFrame(frame);
                return true;
            }
            catch (Exception ex)
            {
                DeviceLog.Write($"{_defaultName}: write error: {ex.Message}");
                CloseConnection();
                return false;
            }
        });
    }

    private void SendFrame(byte[] frame)
    {
        RfcommConnection? conn;
        lock (_connGate)
        {
            conn = _connection;
        }
        if (conn is null)
        {
            throw new IOException("Not connected");
        }
        conn.Send(frame);
    }

    private void CloseConnection()
    {
        RfcommConnection? conn;
        CancellationTokenSource? cts;
        CancellationTokenSource? confirmCts;
        lock (_connGate)
        {
            conn = _connection;
            _connection = null;
            cts = _sessionCts;
            _sessionCts = null;
            confirmCts = _confirmSyncCts;
            _confirmSyncCts = null;
        }

        try { confirmCts?.Cancel(); } catch { }
        confirmCts?.Dispose();
        try { cts?.Cancel(); } catch { }
        cts?.Dispose();
        conn?.Dispose();

        var wasLive = _connected || _connecting;
        _connected = false;
        _connecting = false;
        lock (_sessionGate)
        {
            _session.Reset();
        }
        if (wasLive)
        {
            NotifyChanged();
        }
    }

    private void NotifyChanged()
    {
        if (_disposed) return;
        _ = _dispatcher.BeginInvoke(() =>
        {
            if (!_disposed)
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _discoveryTimer.Stop();
        _syncTimer.Stop();
        CloseConnection();
    }
}
