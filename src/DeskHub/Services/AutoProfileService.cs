using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using DeskHub.Core.Devices;
using DeskHub.Core.Nothing;
using DeskHub.Core.Profiles;
using DeskHub.Core.Razer;
using DeskHub.Core.Samsung;
using DeskHub.Core.Soundcore;
using DeskHub.Native;

namespace DeskHub.Services;

/// <summary>An active desktop app window entry shown in the "Pick running app" dropdown.</summary>
internal sealed record RunningAppChoice(string ProcessName, string WindowTitle)
{
    public string Label => string.IsNullOrWhiteSpace(WindowTitle)
        ? $"{ProcessName}.exe"
        : $"{WindowTitle} ({ProcessName}.exe)";
}

/// <summary>
/// Watches foreground window changes (zero-CPU Win32 SetWinEventHook) and running processes
/// (lightweight 2.5s timer when needed), applying the active Game / App Auto-Profile and
/// cleanly restoring pre-profile peripheral &amp; audio state when the profile ends.
/// </summary>
internal sealed class AutoProfileService : IDisposable
{
    private readonly AppSettings _settings;
    private readonly DeviceManager _devices;
    private readonly AudioEndpointService _audio;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _processTimer;
    private readonly NativeMethods.WinEventDelegate _winEventDelegate;
    private readonly SemaphoreSlim _applyGate = new(1, 1);

    private IntPtr _winEventHook;
    private string? _focusedProcess;
    private string? _suppressedProfileId;
    private ProfileSnapshot? _snapshot;
    private bool _disposed;

    public AutoProfileService(AppSettings settings, DeviceManager devices, AudioEndpointService audio)
    {
        _settings = settings;
        _devices = devices;
        _audio = audio;

        _winEventDelegate = OnForegroundChanged;
        _processTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(2500) };
        _processTimer.Tick += (_, _) => _ = EvaluateAsync();
    }

    public AutoProfile? ActiveProfile { get; private set; }

    public event EventHandler<AutoProfile?>? ActiveProfileChanged;
    public event EventHandler<(string Glyph, string Text)>? ToastRequested;

    public void Start()
    {
        if (_winEventHook == IntPtr.Zero)
        {
            _winEventHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_SYSTEM_FOREGROUND,
                NativeMethods.EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero,
                _winEventDelegate,
                0,
                0,
                NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
        }

        _focusedProcess = ReadForegroundProcessName();
        UpdateTimerState();
        _ = EvaluateAsync();
    }

    public void OnProfilesChanged()
    {
        _suppressedProfileId = null;
        UpdateTimerState();
        _ = EvaluateAsync();
    }

    /// <summary>Manually reverts the currently active profile and suppresses it until the app restarts / refocuses.</summary>
    public async Task ForceRevertAsync()
    {
        if (ActiveProfile is { } current)
        {
            _suppressedProfileId = current.Id;
        }
        await DeactivateCurrentAsync(showToast: true);
    }

    private void UpdateTimerState()
    {
        var needRunningPoll = _settings.ProfilesEnabled &&
                              _settings.Profiles.Any(p => p.Enabled && p.TriggerMode == ProfileTriggerMode.WhileRunning);
        if (needRunningPoll && !_processTimer.IsEnabled)
        {
            _processTimer.Start();
        }
        else if (!needRunningPoll && _processTimer.IsEnabled)
        {
            _processTimer.Stop();
        }
    }

    private void OnForegroundChanged(
        IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (_disposed) return;
        var proc = ReadProcessNameForHwnd(hwnd);
        _dispatcher.BeginInvoke(() =>
        {
            _focusedProcess = proc;
            _ = EvaluateAsync();
        });
    }

    private async Task EvaluateAsync()
    {
        if (_disposed) return;

        if (!_settings.ProfilesEnabled || _settings.Profiles.Count == 0)
        {
            if (ActiveProfile is not null)
            {
                await DeactivateCurrentAsync(showToast: false);
            }
            return;
        }

        var hasRunningProfiles = _settings.Profiles.Any(p => p.Enabled && p.TriggerMode == ProfileTriggerMode.WhileRunning);
        var runningSet = hasRunningProfiles
            ? await Task.Run(ReadRunningProcessNames)
            : new HashSet<string>(StringComparer.Ordinal);

        var matched = AutoProfileResolver.Resolve(_settings.Profiles, _focusedProcess, runningSet);

        // Clear suppression once the suppressed profile no longer matches.
        if (_suppressedProfileId is not null &&
            (matched is null || !string.Equals(matched.Id, _suppressedProfileId, StringComparison.Ordinal)))
        {
            _suppressedProfileId = null;
        }

        if (matched is not null && string.Equals(matched.Id, _suppressedProfileId, StringComparison.Ordinal))
        {
            matched = null;
        }

        if (string.Equals(matched?.Id, ActiveProfile?.Id, StringComparison.Ordinal))
        {
            return;
        }

        if (matched is null)
        {
            await DeactivateCurrentAsync(showToast: true);
        }
        else
        {
            await ActivateProfileAsync(matched);
        }
    }

    private async Task ActivateProfileAsync(AutoProfile profile)
    {
        await _applyGate.WaitAsync();
        try
        {
            // Restore previous profile's baseline first if switching directly between two profiles.
            if (ActiveProfile is not null && _snapshot is not null)
            {
                await RestoreSnapshotCoreAsync(_snapshot);
                _snapshot = null;
            }

            var snap = CaptureSnapshot();
            _snapshot = snap;
            ActiveProfile = profile;

            await ApplyProfileCoreAsync(profile);

            DeviceLog.Write($"Auto-profile activated: {profile.Name} ({profile.ProcessName})");
            ActiveProfileChanged?.Invoke(this, ActiveProfile);
            ToastRequested?.Invoke(this, ("\uE7FC", Loc.F("ProfileActivatedToast", profile.Name)));
        }
        finally
        {
            _applyGate.Release();
        }
    }

    private async Task DeactivateCurrentAsync(bool showToast)
    {
        await _applyGate.WaitAsync();
        try
        {
            var prev = ActiveProfile;
            var snap = _snapshot;
            ActiveProfile = null;
            _snapshot = null;

            if (snap is not null)
            {
                await RestoreSnapshotCoreAsync(snap);
            }

            if (prev is not null)
            {
                DeviceLog.Write($"Auto-profile reverted: {prev.Name}");
                ActiveProfileChanged?.Invoke(this, null);
                if (showToast)
                {
                    ToastRequested?.Invoke(this, ("\uE7FC", Loc.F("ProfileEndedToast", prev.Name)));
                }
            }
        }
        finally
        {
            _applyGate.Release();
        }
    }

    private ProfileSnapshot CaptureSnapshot()
    {
        var mouse = _devices.Devices.FirstOrDefault(d => d.IsMouse && d.Connected);
        var headset = _devices.Devices.FirstOrDefault(d => d.Connected && d.Kind is DeviceKind.NothingAudio or DeviceKind.SamsungBuds or DeviceKind.SoundcoreAudio);

        return new ProfileSnapshot(
            MouseDeviceId: mouse?.Id,
            RazerStages: mouse?.Mouse?.Snapshot?.DpiStages,
            RazerPollingHz: mouse?.Mouse?.Snapshot?.PollingRateHz,
            LogitechDpi: mouse?.Logitech?.Snapshot?.CurrentDpi,
            LogitechPollingHz: mouse?.Logitech?.Snapshot?.PollingRateHz,
            HeadsetDeviceId: headset?.Id,
            NothingAnc: headset?.Nothing?.State.AncMode,
            NothingLowLatency: headset?.Nothing?.State.LowLatency,
            BudsNoise: headset?.Buds?.State.NoiseMode,
            BudsGaming: headset?.Buds?.State.GamingMode,
            SoundcoreAmbient: headset?.Soundcore?.State.AmbientMode,
            SoundcoreGaming: headset?.Soundcore?.State.GamingMode,
            AudioOutputId: _audio.GetDefaultPlaybackId());
    }

    private async Task ApplyProfileCoreAsync(AutoProfile profile)
    {
        var mouse = _devices.Devices.FirstOrDefault(d => d.IsMouse && d.Connected);
        if (mouse is not null)
        {
            if (profile.MouseDpi is { } dpi and > 0)
            {
                await mouse.SetDpiDirectAsync(dpi);
            }
            if (profile.MousePollingHz is { } hz and > 0)
            {
                await mouse.SetPollingRateAsync(hz);
            }
        }

        var headset = _devices.Devices.FirstOrDefault(d => d.Connected && d.Kind is DeviceKind.NothingAudio or DeviceKind.SamsungBuds or DeviceKind.SoundcoreAudio);
        if (headset is not null)
        {
            if (profile.GamingLowLatency != ProfileTriState.Unchanged)
            {
                var enable = profile.GamingLowLatency == ProfileTriState.On;
                if (headset.Nothing is { } cmf) await cmf.SetLowLatencyAsync(enable);
                else if (headset.Buds is { } buds) await buds.SetGamingModeAsync(enable);
                else if (headset.Soundcore is { } sc && headset.SoundcoreSpec?.SupportsGamingMode == true) await sc.SetGamingModeAsync(enable);
            }

            if (profile.NoiseControl != ProfileNoiseAction.Unchanged)
            {
                if (headset.Nothing is { } cmf)
                {
                    var mode = profile.NoiseControl switch
                    {
                        ProfileNoiseAction.Anc => NothingAncMode.Adaptive,
                        ProfileNoiseAction.Transparency => NothingAncMode.Transparency,
                        _ => NothingAncMode.Off,
                    };
                    await cmf.SetAncModeAsync(mode, fromUserUi: true);
                }
                else if (headset.Buds is { } buds)
                {
                    var mode = profile.NoiseControl switch
                    {
                        ProfileNoiseAction.Anc => BudsNoiseMode.Anc,
                        ProfileNoiseAction.Transparency => BudsNoiseMode.Ambient,
                        _ => BudsNoiseMode.Off,
                    };
                    await buds.SetNoiseModeAsync(mode, fromUserUi: true);
                }
                else if (headset.Soundcore is { } sc && headset.SoundcoreSpec?.SupportsNoiseControl == true)
                {
                    var mode = profile.NoiseControl switch
                    {
                        ProfileNoiseAction.Anc => SoundcoreAmbientMode.NoiseCanceling,
                        ProfileNoiseAction.Transparency => SoundcoreAmbientMode.Transparency,
                        _ => SoundcoreAmbientMode.Normal,
                    };
                    await sc.SetAmbientModeAsync(mode, fromUserUi: true);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(profile.AudioOutputEndpointId))
        {
            _audio.SetDefaultPlaybackDevice(profile.AudioOutputEndpointId);
        }
    }

    private async Task RestoreSnapshotCoreAsync(ProfileSnapshot snap)
    {
        if (snap.MouseDeviceId is not null && _devices.FindById(snap.MouseDeviceId) is { Connected: true } mouse)
        {
            if (mouse.Mouse is { } razer)
            {
                if (snap.RazerStages is not null) await razer.SetDpiStagesAsync(snap.RazerStages);
                if (snap.RazerPollingHz is { } hz) await razer.SetPollingRateAsync(hz);
            }
            else if (mouse.Logitech is { } logi)
            {
                if (snap.LogitechDpi is { } dpi) await logi.SetDpiAsync(dpi, showOsd: false);
                if (snap.LogitechPollingHz is { } hz) await logi.SetPollingRateAsync(hz);
            }
        }

        if (snap.HeadsetDeviceId is not null && _devices.FindById(snap.HeadsetDeviceId) is { Connected: true } headset)
        {
            if (headset.Nothing is { } cmf)
            {
                if (snap.NothingLowLatency is { } ll) await cmf.SetLowLatencyAsync(ll);
                if (snap.NothingAnc is { } anc) await cmf.SetAncModeAsync(anc, fromUserUi: true);
            }
            else if (headset.Buds is { } buds)
            {
                if (snap.BudsGaming is { } g) await buds.SetGamingModeAsync(g);
                if (snap.BudsNoise is { } nm) await buds.SetNoiseModeAsync(nm, fromUserUi: true);
            }
            else if (headset.Soundcore is { } sc)
            {
                if (snap.SoundcoreGaming is { } g && headset.SoundcoreSpec?.SupportsGamingMode == true) await sc.SetGamingModeAsync(g);
                if (snap.SoundcoreAmbient is { } am && headset.SoundcoreSpec?.SupportsNoiseControl == true) await sc.SetAmbientModeAsync(am, fromUserUi: true);
            }
        }

        if (!string.IsNullOrWhiteSpace(snap.AudioOutputId))
        {
            _audio.SetDefaultPlaybackDevice(snap.AudioOutputId);
        }
    }

    public static List<RunningAppChoice> ListRunningWindowedApps()
    {
        var list = new List<RunningAppChoice>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var selfPid = Environment.ProcessId;

        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (proc.Id == selfPid || proc.MainWindowHandle == IntPtr.Zero) continue;
                var title = proc.MainWindowTitle?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(title)) continue;
                var name = proc.ProcessName;
                if (string.IsNullOrWhiteSpace(name) || !seen.Add(name)) continue;
                list.Add(new RunningAppChoice(name, title));
            }
            catch (Exception)
            {
            }
            finally
            {
                proc.Dispose();
            }
        }

        return list.OrderBy(a => a.WindowTitle, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static string? ReadForegroundProcessName() => ReadProcessNameForHwnd(NativeMethods.GetForegroundWindow());

    private static string? ReadProcessNameForHwnd(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == 0) return null;
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            return proc.ProcessName;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static HashSet<string> ReadRunningProcessNames()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                var name = proc.ProcessName;
                if (!string.IsNullOrWhiteSpace(name))
                {
                    set.Add(name.ToLowerInvariant());
                }
            }
            catch (Exception)
            {
            }
            finally
            {
                proc.Dispose();
            }
        }
        return set;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _processTimer.Stop();
        if (_winEventHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_winEventHook);
            _winEventHook = IntPtr.Zero;
        }
        _applyGate.Dispose();
    }

    private sealed record ProfileSnapshot(
        string? MouseDeviceId,
        DpiStages? RazerStages,
        int? RazerPollingHz,
        int? LogitechDpi,
        int? LogitechPollingHz,
        string? HeadsetDeviceId,
        NothingAncMode? NothingAnc,
        bool? NothingLowLatency,
        BudsNoiseMode? BudsNoise,
        bool? BudsGaming,
        SoundcoreAmbientMode? SoundcoreAmbient,
        bool? SoundcoreGaming,
        string? AudioOutputId);
}
