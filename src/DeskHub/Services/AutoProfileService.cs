using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using DeskHub.Core.Devices;
using DeskHub.Core.Profiles;
using DeskHub.Native;

namespace DeskHub.Services;

/// <summary>An active desktop app window entry shown in the "Pick running app" dropdown.</summary>
internal sealed record RunningAppChoice(string ProcessName, string WindowTitle)
{
    public string Label => string.IsNullOrWhiteSpace(WindowTitle)
        ? $"{ProcessName}.exe"
        : $"{WindowTitle} ({ProcessName}.exe)";
}

/// <summary>What the window needs to know about auto-profiles, which run in the tray process.</summary>
internal interface IAutoProfiles
{
    AutoProfile? ActiveProfile { get; }

    /// <summary>Raised when another profile, or none, became active.</summary>
    event EventHandler? Changed;

    /// <summary>Reverts the active profile and leaves it off until its app restarts or gets the focus again.</summary>
    Task ForceRevertAsync();
}

/// <summary>
/// Watches foreground window changes (zero-CPU Win32 SetWinEventHook) and running processes
/// (lightweight 2.5s timer when needed), applying the active Game / App Auto-Profile and
/// cleanly restoring pre-profile peripheral &amp; audio state when the profile ends.
/// </summary>
internal sealed class AutoProfileService : IAutoProfiles, IDisposable
{
    /// <summary>The name of both DeskHub processes.</summary>
    private static readonly string OwnProcessName = ReadOwnProcessName();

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

    public event EventHandler? Changed;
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
                NativeMethods.WINEVENT_OUTOFCONTEXT);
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
        // The active profile itself may have been edited.
        Changed?.Invoke(this, EventArgs.Empty);
    }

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
        if (proc == OwnProcessName)
        {
            // Opening the quick panel over a game must not switch off the game's profile.
            return;
        }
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

        if (_disposed) return;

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

    internal Task ActivateProfileForTestsAsync(AutoProfile profile) => ActivateProfileAsync(profile);
    internal Task DeactivateProfileForTestsAsync() => DeactivateCurrentAsync(showToast: false);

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
            Changed?.Invoke(this, EventArgs.Empty);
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
                Changed?.Invoke(this, EventArgs.Empty);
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
        var mouse = _devices.Devices.FirstOrDefault(d => d.Connected && d.Dpi is not null);
        var headset = _devices.Devices.FirstOrDefault(d => d.Connected && (d.Anc is not null || d.GamingMode is not null));

        return new ProfileSnapshot(
            MouseDeviceId: mouse?.Id,
            DpiSnapshot: mouse?.Dpi?.CaptureDpiSnapshot(),
            HeadsetDeviceId: headset?.Id,
            AncSnapshot: headset?.Anc?.CaptureAncSnapshot(),
            GamingModeSnapshot: headset?.GamingMode?.IsGamingModeEnabled,
            AudioOutputId: _audio.GetDefaultPlaybackId());
    }

    private async Task ApplyProfileCoreAsync(AutoProfile profile)
    {
        var mouse = _devices.Devices.FirstOrDefault(d => d.Connected && d.Dpi is not null);
        if (mouse?.Dpi is { } dpiControl)
        {
            if (profile.MouseDpi is { } dpi and > 0)
            {
                await dpiControl.SetDpiDirectAsync(dpi);
            }
            if (profile.MousePollingHz is { } hz and > 0)
            {
                await dpiControl.SetPollingRateAsync(hz);
            }
        }

        var headset = _devices.Devices.FirstOrDefault(d => d.Connected && (d.Anc is not null || d.GamingMode is not null));
        if (headset is not null)
        {
            if (profile.GamingLowLatency != ProfileTriState.Unchanged && headset.GamingMode is { } gaming)
            {
                await gaming.SetGamingModeAsync(profile.GamingLowLatency == ProfileTriState.On);
            }

            if (profile.NoiseControl != ProfileNoiseAction.Unchanged && headset.Anc is { } anc)
            {
                var mode = profile.NoiseControl switch
                {
                    ProfileNoiseAction.Anc => NoiseControlMode.Anc,
                    ProfileNoiseAction.Transparency => NoiseControlMode.Ambient,
                    _ => NoiseControlMode.Off,
                };
                await anc.SetModeAsync(mode, fromUserUi: true);
            }
        }

        if (!string.IsNullOrWhiteSpace(profile.AudioOutputEndpointId))
        {
            _audio.SetDefaultPlaybackDevice(profile.AudioOutputEndpointId);
        }
    }

    private async Task RestoreSnapshotCoreAsync(ProfileSnapshot snap)
    {
        if (snap.MouseDeviceId is not null &&
            _devices.FindById(snap.MouseDeviceId) is { Connected: true, Dpi: { } dpiControl })
        {
            await dpiControl.RestoreDpiSnapshotAsync(snap.DpiSnapshot);
        }

        if (snap.HeadsetDeviceId is not null &&
            _devices.FindById(snap.HeadsetDeviceId) is { Connected: true } headset)
        {
            if (snap.GamingModeSnapshot is { } gamingEnabled && headset.GamingMode is { } gaming)
            {
                await gaming.SetGamingModeAsync(gamingEnabled);
            }
            if (snap.AncSnapshot is not null && headset.Anc is { } anc)
            {
                await anc.RestoreAncSnapshotAsync(snap.AncSnapshot);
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

    private static string ReadOwnProcessName()
    {
        using var process = Process.GetCurrentProcess();
        return process.ProcessName;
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
        object? DpiSnapshot,
        string? HeadsetDeviceId,
        object? AncSnapshot,
        bool? GamingModeSnapshot,
        string? AudioOutputId);
}
