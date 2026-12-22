using System.Windows.Threading;
using DeskHub.Core.Devices;
using DeskHub.Core.Logitech;
using DeskHub.Core.Razer;
using DeskHub.Native;
using DeskHub.Services.Devices;

namespace DeskHub.Services;

/// <summary>
/// Live controller for a Logitech HID++ 2.0 mouse (Lightspeed, Unifying, Logi Bolt, or direct USB).
/// Serializes all HID++ transactions off the UI thread, tracks battery + DPI + polling rate,
/// and persists DeskHub DPI quick-stages cleanly.
/// </summary>
internal sealed class LogitechMouseService : ILogitechMouse, IDisposable
{
    private static readonly TimeSpan FastInterval = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan SlowInterval = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);
    private static readonly int[] DefaultStages = [400, 800, 1600, 3200];

    private readonly SavedDevice _config;
    private readonly AppSettings _settings;
    private readonly LogitechMouse _mouse;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _deviceChangeDebounce;
    private bool _fast;
    private bool _lowBatteryNotified;
    private int? _lastDpi;
    private bool _disposed;

    public LogitechMouseService(SavedDevice config, AppSettings settings)
    {
        _config = config;
        _settings = settings;
        ProductId = config.UsbPid;
        DeviceIndex = config.HidppDeviceIndex;

        _mouse = new LogitechMouse(() => LogitechHidDevice.Open(ProductId), DeviceIndex);

        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = SlowInterval };
        _timer.Tick += async (_, _) => await RefreshBatteryAndDpiAsync();

        _deviceChangeDebounce = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _deviceChangeDebounce.Tick += async (_, _) =>
        {
            _deviceChangeDebounce.Stop();
            _mouse.Reconnect();
            await RefreshAllAsync();
        };
    }

    public ushort ProductId { get; }
    public byte DeviceIndex { get; }
    public LogitechSnapshot? Snapshot { get; private set; }
    public int? Battery { get; private set; }
    public bool IsCharging { get; private set; }
    public bool Connected { get; private set; }
    public bool ReceiverPresent => _mouse.ReceiverPresent;
    public string Status { get; private set; } = Loc.T("LookingForMouse");
    public DateTime? LastUpdated { get; private set; }

    public IReadOnlyList<int> DpiStages =>
        _config.CustomDpiStages is { Count: > 0 } saved ? saved : DefaultStages;

    public int ActiveStageIndex
    {
        get
        {
            var cur = Snapshot?.CurrentDpi;
            if (cur is null) return 0;
            var stages = DpiStages;
            for (var i = 0; i < stages.Count; i++)
            {
                if (stages[i] == cur.Value) return i + 1;
            }
            return 0;
        }
    }

    public event EventHandler? Changed;
    public event EventHandler<DpiChange>? DpiChanged;
    public event EventHandler<int>? LowBattery;
    public event EventHandler<LogitechMouseSpec>? ModelDetected;

    public void Start()
    {
        _timer.Start();
        _ = RefreshAllAsync();
    }

    public void SetFastPolling(bool fast)
    {
        _fast = fast;
        _timer.Interval = fast ? FastInterval : (Connected ? SlowInterval : RetryInterval);
    }

    public void OnResumed() => OnDevicesChanged();

    public void OnDevicesChanged()
    {
        _deviceChangeDebounce.Stop();
        _deviceChangeDebounce.Start();
    }

    public async Task<LogitechSnapshot?> RefreshAllAsync()
    {
        if (_disposed) return null;

        await _gate.WaitAsync();
        LogitechSnapshot? snap;
        try
        {
            snap = await Task.Run(() => _mouse.ReadSnapshot());
        }
        finally
        {
            _gate.Release();
        }

        if (snap is null)
        {
            MarkDisconnected();
            Changed?.Invoke(this, EventArgs.Empty);
            return null;
        }

        ApplySnapshot(snap, notifyDpiChange: false);
        Changed?.Invoke(this, EventArgs.Empty);
        return snap;
    }

    public async Task RefreshBatteryAndDpiAsync()
    {
        if (_disposed) return;

        if (Snapshot is null)
        {
            await RefreshAllAsync();
            return;
        }

        await _gate.WaitAsync();
        (LogitechBatteryInfo? bat, int? dpi) read;
        try
        {
            read = await Task.Run(() => (_mouse.ReadBattery(), _mouse.ReadCurrentDpi()));
        }
        finally
        {
            _gate.Release();
        }

        if (read.bat is null && read.dpi is null)
        {
            MarkDisconnected();
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }

        Connected = true;
        Status = Loc.T("Connected");
        LastUpdated = DateTime.Now;
        _timer.Interval = _fast ? FastInterval : SlowInterval;

        if (read.bat is { } b)
        {
            UpdateBattery(b);
            Snapshot = Snapshot with { Battery = b };
        }

        if (read.dpi is { } dpi)
        {
            var prev = _lastDpi ?? Snapshot.CurrentDpi;
            _lastDpi = dpi;
            Snapshot = Snapshot with { CurrentDpi = dpi };
            if (prev is not null && prev.Value != dpi)
            {
                EmitDpiChange(dpi);
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task<bool> SetDpiAsync(int dpi, bool showOsd = false)
    {
        if (_disposed) return false;
        var target = Snapshot?.DpiRange?.Clamp(dpi) ?? Math.Clamp(dpi, 100, 32000);

        await _gate.WaitAsync();
        bool ok;
        try
        {
            ok = await Task.Run(() => _mouse.SetDpi(target));
        }
        finally
        {
            _gate.Release();
        }

        if (!ok) return false;

        _lastDpi = target;
        if (Snapshot is not null)
        {
            Snapshot = Snapshot with { CurrentDpi = target };
        }
        if (showOsd)
        {
            EmitDpiChange(target);
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public Task<bool> SelectStageAsync(int oneBasedStage, bool showOsd = false)
    {
        var stages = DpiStages;
        if (oneBasedStage < 1 || oneBasedStage > stages.Count)
        {
            return Task.FromResult(false);
        }
        return SetDpiAsync(stages[oneBasedStage - 1], showOsd);
    }

    public void SaveDpiStages(IReadOnlyList<int> stages)
    {
        var clean = stages
            .Select(v => Snapshot?.DpiRange?.Clamp(v) ?? Math.Clamp(v, 100, 32000))
            .Take(5)
            .ToList();
        if (clean.Count == 0) return;

        _config.CustomDpiStages = clean;
        _settings.Save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task<bool> SetPollingRateAsync(int hz)
    {
        if (_disposed) return false;

        await _gate.WaitAsync();
        bool ok;
        try
        {
            ok = await Task.Run(() => _mouse.SetPollingRate(hz));
        }
        finally
        {
            _gate.Release();
        }

        if (!ok) return false;

        if (Snapshot is not null)
        {
            Snapshot = Snapshot with { PollingRateHz = hz };
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void ApplySnapshot(LogitechSnapshot snap, bool notifyDpiChange)
    {
        Connected = true;
        Status = Loc.T("Connected");
        LastUpdated = DateTime.Now;
        _timer.Interval = _fast ? FastInterval : SlowInterval;

        var prevDpi = _lastDpi ?? Snapshot?.CurrentDpi;
        Snapshot = snap;
        if (snap.CurrentDpi is { } dpi)
        {
            _lastDpi = dpi;
            if (notifyDpiChange && prevDpi is not null && prevDpi.Value != dpi)
            {
                EmitDpiChange(dpi);
            }
        }

        if (snap.Battery is { } bat)
        {
            UpdateBattery(bat);
        }

        // Auto-refine generic Logitech model once HID++ 0x0005 reports the real device name.
        if (!string.IsNullOrWhiteSpace(snap.DeviceName))
        {
            var matched = LogitechModels.MatchByNameOrPid(snap.DeviceName, ProductId);
            if (!string.Equals(_config.ModelId, matched.ModelId, StringComparison.OrdinalIgnoreCase))
            {
                ModelDetected?.Invoke(this, matched);
            }
        }
    }

    private void UpdateBattery(LogitechBatteryInfo bat)
    {
        Battery = bat.Percent;
        IsCharging = bat.IsCharging;

        var threshold = _settings.LogitechLowBatteryPercent;
        if (bat.IsCharging || bat.Percent > threshold)
        {
            _lowBatteryNotified = false;
        }
        else if (_settings.NotifyOnLowBattery && !_lowBatteryNotified)
        {
            _lowBatteryNotified = true;
            LowBattery?.Invoke(this, bat.Percent);
        }
    }

    private void MarkDisconnected()
    {
        Connected = false;
        Status = ReceiverPresent ? Loc.T("MouseAsleep") : Loc.T("Disconnected");
        _timer.Interval = _fast ? FastInterval : RetryInterval;
    }

    private void EmitDpiChange(int dpi)
    {
        var stages = DpiStages;
        int? stage = null;
        for (var i = 0; i < stages.Count; i++)
        {
            if (stages[i] == dpi)
            {
                stage = i + 1;
                break;
            }
        }
        DpiChanged?.Invoke(this, new DpiChange(new DpiStage(dpi, dpi), stage, stages.Count));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _deviceChangeDebounce.Stop();
        _mouse.Dispose();
        _gate.Dispose();
    }
}
