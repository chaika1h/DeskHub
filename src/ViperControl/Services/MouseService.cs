using System.Windows.Threading;
using ViperControl.Core;
using ViperControl.Native;

namespace ViperControl.Services;

/// <summary>
/// Owns the mouse connection, runs every device call off the UI thread one at a time,
/// and keeps the battery level fresh: every 30 s while the window is open,
/// every 5 minutes otherwise.
/// </summary>
/// <param name="Stage">1-based stage that now matches, when known.</param>
internal sealed record DpiChange(DpiStage Dpi, int? Stage, int? StageCount);

internal sealed class MouseService : IDisposable
{
    private static readonly TimeSpan FastInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SlowInterval = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);

    private readonly ViperMouse _mouse = new(HidDevice.OpenViper);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _deviceChangeDebounce;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private bool _fast;
    private bool _lowBatteryNotified;
    private int _dpiCheckQueued;
    private DpiStage? _lastDpi;

    public MouseService(AppSettings settings)
    {
        Settings = settings;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = SlowInterval };
        _timer.Tick += async (_, _) => await RefreshBatteryAsync();
        _deviceChangeDebounce = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _deviceChangeDebounce.Tick += async (_, _) =>
        {
            _deviceChangeDebounce.Stop();
            _mouse.Reconnect();
            await RefreshBatteryAsync();
        };
    }

    public AppSettings Settings { get; }

    /// <summary>Last full read. Updated on the UI thread.</summary>
    public MouseSnapshot? Snapshot { get; private set; }

    public int? Battery { get; private set; }

    /// <summary>Plain-language state for the tray tooltip and window header.</summary>
    public string Status { get; private set; } = "Looking for the mouse…";

    public bool Connected { get; private set; }

    public DateTime? LastUpdated { get; private set; }

    /// <summary>Raised on the UI thread whenever battery, status or snapshot change.</summary>
    public event EventHandler? Changed;

    /// <summary>Raised once when the battery falls to the warning level.</summary>
    public event EventHandler<int>? LowBattery;

    /// <summary>Raised on the UI thread when the mouse's DPI changes (usually the DPI button).</summary>
    public event EventHandler<DpiChange>? DpiChanged;

    public void Start()
    {
        _timer.Start();
        // A full read up front so DPI changes can be compared and named by stage.
        _ = RefreshAllAsync();
    }

    /// <summary>
    /// Call from any thread when the receiver sends an event report. Reads the current
    /// DPI shortly afterwards; bursts of reports collapse into one read.
    /// </summary>
    public void OnDeviceEvent()
    {
        if (Interlocked.Exchange(ref _dpiCheckQueued, 1) == 1)
        {
            return;
        }

        _dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(40);
            Interlocked.Exchange(ref _dpiCheckQueued, 0);
            await CheckDpiAsync();
        });
    }

    private async Task CheckDpiAsync()
    {
        if (!Connected)
        {
            // An event while we think the mouse is unreachable usually means it just woke up.
            await RefreshBatteryAsync();
            return;
        }

        var result = await RunAsync(() => _mouse.ReadCurrentDpi());
        if (result.Error is not null || result.Value is not { } dpi)
        {
            return;
        }

        var previous = _lastDpi ?? Snapshot?.CurrentDpi;
        _lastDpi = dpi;
        if (previous is null || dpi == previous)
        {
            // Unknown before (e.g. the mouse was asleep at start-up) or unchanged: nothing to show.
            return;
        }

        int? stage = null;
        int? count = null;
        if (Snapshot?.DpiStages is { } stages)
        {
            count = stages.Stages.Count;
            // Two stages can share a value; prefer the one after the previously active stage.
            for (var step = 1; step <= count; step++)
            {
                var index = (stages.ActiveStage - 1 + step) % count.Value;
                if (stages.Stages[index] == dpi)
                {
                    stage = index + 1;
                    break;
                }
            }
            if (stage is { } found)
            {
                Snapshot = Snapshot with { DpiStages = stages with { ActiveStage = found } };
            }
        }
        if (Snapshot is not null)
        {
            Snapshot = Snapshot with { CurrentDpi = dpi };
        }

        DpiChanged?.Invoke(this, new DpiChange(dpi, stage, count));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Use the fast battery interval while the window is visible.</summary>
    public void SetFastPolling(bool fast)
    {
        _fast = fast;
        _timer.Interval = fast ? FastInterval : (Connected ? SlowInterval : RetryInterval);
    }

    /// <summary>Call on WM_DEVICECHANGE; reconnects shortly after USB devices settle.</summary>
    public void OnDevicesChanged()
    {
        _deviceChangeDebounce.Stop();
        _deviceChangeDebounce.Start();
    }

    public async Task RefreshBatteryAsync()
    {
        var wasConnected = Connected;
        var result = await RunAsync(() => _mouse.ReadBatteryPercent());
        if (result.Error is null)
        {
            UpdateBattery(result.Value);
        }
        else
        {
            UpdateFailure(result.Error);
        }
        Changed?.Invoke(this, EventArgs.Empty);

        // The mouse is back (woke up, came into range, receiver replugged) or was never
        // fully read: load everything, exactly as the refresh button does.
        if (result.Error is null && (!wasConnected || Snapshot is null))
        {
            await RefreshAllAsync();
        }
    }

    public async Task<MouseSnapshot?> RefreshAllAsync()
    {
        var result = await RunAsync(() => _mouse.ReadAll());
        if (result.Error is not null)
        {
            UpdateFailure(result.Error);
            Changed?.Invoke(this, EventArgs.Empty);
            return null;
        }

        var snapshot = result.Value!;
        if (!snapshot.MouseResponded)
        {
            UpdateFailure(new ViperException(
                _mouse.ReceiverPresent ? ViperErrorKind.NotResponding : ViperErrorKind.Io,
                snapshot.Errors.FirstOrDefault() ?? "The mouse isn't answering."));
            Changed?.Invoke(this, EventArgs.Empty);
            return null;
        }

        if (snapshot.Chemistry is null && Settings.Chemistry is { } remembered)
        {
            snapshot = snapshot with { Chemistry = remembered };
        }

        Snapshot = snapshot;
        _lastDpi = snapshot.CurrentDpi ?? _lastDpi;
        if (snapshot.BatteryPercent is { } battery)
        {
            UpdateBattery(battery);
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return snapshot;
    }

    // ---- writes: each returns null on success or a message to show ----------

    public Task<string?> SetPollingRateAsync(int hz) =>
        WriteAsync(() => _mouse.SetPollingRate(hz), v => Snapshot = Snapshot! with { PollingRateHz = v });

    public Task<string?> SetSleepSecondsAsync(int seconds) =>
        WriteAsync(() => _mouse.SetSleepSeconds(seconds), v => Snapshot = Snapshot! with { SleepSeconds = v });

    public Task<string?> SetLowBatteryPercentAsync(int percent) =>
        WriteAsync(() => _mouse.SetLowBatteryPercent(percent), v =>
        {
            Snapshot = Snapshot! with { LowBatteryPercent = v };
            _lowBatteryNotified = Battery <= v;
        });

    public Task<string?> SetDpiStagesAsync(DpiStages stages) =>
        WriteAsync(() =>
        {
            var applied = _mouse.SetDpiStages(stages);
            DpiStage? current = null;
            try
            {
                current = _mouse.ReadCurrentDpi();
            }
            catch (ViperException)
            {
                // Display only; the stages themselves were verified.
            }
            return (applied, current);
        }, v =>
        {
            Snapshot = Snapshot! with { DpiStages = v.applied, CurrentDpi = v.current ?? Snapshot!.CurrentDpi };
            // A change made from this window shouldn't pop up the DPI display.
            _lastDpi = Snapshot.CurrentDpi;
        });

    public async Task<string?> SetChemistryAsync(BatteryChemistry chemistry)
    {
        var message = await WriteAsync(() => _mouse.SetBatteryChemistry(chemistry), _ =>
        {
            Snapshot = Snapshot! with { Chemistry = chemistry };
            Settings.Chemistry = chemistry;
            Settings.Save();
        });
        if (message is null)
        {
            // The percentage depends on the battery type, so refresh it.
            await RefreshBatteryAsync();
        }
        return message;
    }

    private async Task<string?> WriteAsync<T>(Func<T> write, Action<T> onSuccess)
    {
        var result = await RunAsync(write);
        if (result.Error is { } error)
        {
            if (error.Kind is ViperErrorKind.NotResponding or ViperErrorKind.Io)
            {
                UpdateFailure(error);
                Changed?.Invoke(this, EventArgs.Empty);
            }
            return error.Message;
        }

        if (Snapshot is not null)
        {
            onSuccess(result.Value!);
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return null;
    }

    private async Task<(T? Value, ViperException? Error)> RunAsync<T>(Func<T> work)
    {
        await _gate.WaitAsync();
        try
        {
            return await Task.Run<(T?, ViperException?)>(() =>
            {
                try
                {
                    return (work(), null);
                }
                catch (ViperException ex)
                {
                    return (default, ex);
                }
                catch (ArgumentException ex)
                {
                    return (default, new ViperException(ViperErrorKind.Rejected, ex.Message, ex));
                }
            });
        }
        finally
        {
            _gate.Release();
        }
    }

    private void UpdateBattery(int percent)
    {
        Battery = percent;
        Connected = true;
        LastUpdated = DateTime.Now;
        Status = $"Battery {percent}%";
        StatusDetail = null;
        if (Snapshot is not null)
        {
            Snapshot = Snapshot with { BatteryPercent = percent };
        }
        SetFastPolling(_fast);

        var threshold = Snapshot?.LowBatteryPercent ?? 10;
        if (percent <= threshold)
        {
            if (!_lowBatteryNotified && Settings.NotifyOnLowBattery)
            {
                _lowBatteryNotified = true;
                LowBattery?.Invoke(this, percent);
            }
        }
        else if (percent > threshold + 5)
        {
            // Battery was swapped; allow the next warning.
            _lowBatteryNotified = false;
        }
    }

    private void UpdateFailure(ViperException error)
    {
        Connected = false;
        Status = error.Kind switch
        {
            ViperErrorKind.NotResponding => "Mouse asleep or out of range",
            ViperErrorKind.Io when !_mouse.ReceiverPresent => "Receiver not plugged in",
            ViperErrorKind.Io => "Receiver busy: close Razer Synapse",
            _ => "Couldn't read the mouse",
        };
        StatusDetail = error.Message;
        SetFastPolling(_fast);
    }

    /// <summary>Longer explanation of the last failure, for the window.</summary>
    public string? StatusDetail { get; private set; }

    public void Dispose()
    {
        _timer.Stop();
        _dpiCheckQueued = 1; // ignore late events
        _deviceChangeDebounce.Stop();
        _mouse.Dispose();
    }
}
