using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text.Json.Nodes;
using DeskHub.Core.Devices;
using DeskHub.Core.Ipc;
using DeskHub.Native;
using DeskHub.Services;
using DeskHub.Services.Devices;

namespace DeskHub;

/// <summary>
/// The tray process's side of the window process: starts it when something has to be shown and gives it
/// access to the devices. The window process ends itself once nothing is open any more.
/// </summary>
internal sealed class WindowProcess(HubController hub, Action exitDeskHub, bool smokeTest)
{
    private Session? _session;
    private int _latestRequest;

    public bool IsRunning => _session is not null;

    /// <summary>Returns false if the window couldn't be opened.</summary>
    public Task<bool> OpenWindowAsync(HubPage page, string? deviceId) =>
        RequestAsync(window => window.OpenWindowAsync(page, deviceId));

    /// <inheritdoc cref="IWindowProcess.ToggleQuickPanelAsync"/>
    /// <returns>False if the quick controls couldn't be shown.</returns>
    public Task<bool> ToggleQuickPanelAsync(int x, int y) =>
        // An impatient second click must not close what the first one is still opening.
        _session is { Ready.IsCompleted: false }
            ? Task.FromResult(true)
            : RequestAsync(window => window.ToggleQuickPanelAsync(x, y));

    private async Task<bool> RequestAsync(Func<IWindowProcess, Task> request)
    {
        var id = ++_latestRequest;
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            Session? session = null;
            try
            {
                var isNew = _session is null;
                session = _session ??= Start();
                // Windows only lets a process take the focus if the one the user clicked on allows it.
                NativeMethods.AllowSetForegroundWindow(session.ProcessId);
                await session.Ready;
                if (id == _latestRequest)
                {
                    await request(session.Window);
                    if (isNew)
                    {
                        DeviceLog.Write($"The window process started and showed its window in {session.Age.TotalMilliseconds:F0} ms.");
                    }
                }
                return true;
            }
            catch (LinkClosedException)
            {
                // It was just closing because its last window was closed. Try again with a new one.
                Forget(session);
            }
            catch (Exception ex) when (ex is Win32Exception or IOException or TimeoutException or RemoteCallException)
            {
                DeviceLog.Write($"The window process failed: {ex.Message}");
                return false;
            }
        }
        return false;
    }

    private Session Start()
    {
        var session = new Session(hub, exitDeskHub, smokeTest);
        session.Ended += (_, _) =>
        {
            Forget(session);
            hub.Devices.SetFastMousePolling(false);
            hub.ScheduleTrim(TimeSpan.FromSeconds(2), "window closed");
        };
        return session;
    }

    private void Forget(Session? session)
    {
        if (_session == session)
        {
            _session = null;
        }
    }

    /// <summary>Closes the windows and waits until their process is gone.</summary>
    public Task CloseAsync() => _session?.CloseAsync() ?? Task.CompletedTask;

    /// <summary>One run of the window process.</summary>
    private sealed class Session : ITrayProcess
    {
        private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(4);

        private readonly HubController _hub;
        private readonly Action _exitDeskHub;
        private readonly Process _process;
        private readonly DateTime _startedUtc = DateTime.UtcNow;
        private readonly Stopwatch _sinceStart = Stopwatch.StartNew();
        private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Dictionary<string, DeskDevice> _exposed = new(StringComparer.Ordinal);
        private PeerLink? _link;
        private IWindowProcess? _window;
        private SettingsSync? _settings;
        private Task? _gone;

        public Session(HubController hub, Action exitDeskHub, bool smokeTest)
        {
            _hub = hub;
            _exitDeskHub = exitDeskHub;
            var pipeName = $"DeskHub.{Guid.NewGuid():N}";
            var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                _process = LaunchOptions.StartWindowProcess(pipeName, smokeTest);
            }
            catch
            {
                pipe.Dispose();
                throw;
            }
            ProcessId = _process.Id;
            _ = ConnectAsync(pipe);
        }

        public int ProcessId { get; }

        public TimeSpan Age => _sinceStart.Elapsed;

        /// <summary>Completes when the window process can show things, and fails if it never gets there.</summary>
        public Task Ready => _ready.Task;

        public IWindowProcess Window => _window!;

        /// <summary>Raised once when the window process has left or failed to start.</summary>
        public event EventHandler? Ended;

        private async Task ConnectAsync(NamedPipeServerStream pipe)
        {
            using var timeout = new CancellationTokenSource(StartTimeout);
            try
            {
                var connected = pipe.WaitForConnectionAsync(timeout.Token);
                if (await Task.WhenAny(connected, _process.WaitForExitAsync(timeout.Token)) != connected)
                {
                    timeout.Cancel();
                    throw new IOException("it exited while starting.");
                }
                await connected;
                OpenLink(pipe);
                await Ready.WaitAsync(timeout.Token);
            }
            catch (LinkClosedException)
            {
                // Handled by OnLinkClosed.
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException)
            {
                _ready.TrySetException(ex is OperationCanceledException
                    ? new TimeoutException($"it wasn't ready after {StartTimeout.TotalSeconds:F0} seconds.")
                    : ex);
                if (_link is not null)
                {
                    _link.Dispose();
                }
                else
                {
                    pipe.Dispose();
                    End();
                }
            }
        }

        private void OpenLink(Stream pipe)
        {
            _link = new PeerLink(pipe, SynchronizationContext.Current!);
            _link.Closed += (_, _) => OnLinkClosed();
            _link.Expose<ITrayProcess>(LinkTargets.Tray, this);
            _link.Expose<IAutoProfiles>(LinkTargets.Profiles, _hub.Profiles);
            _window = _link.Mirror<IWindowProcess>(LinkTargets.Window);
            ExposeDevices();

            _hub.Devices.RosterChanged += OnRosterChanged;
            _hub.AvailableUpdateChanged += OnAvailableUpdateChanged;
            _hub.Settings.Saved += OnSettingsSaved;
            ThemeManager.ThemeChanged += OnThemeChanged;
            _link.Start();
        }

        private void OnLinkClosed()
        {
            _hub.Devices.RosterChanged -= OnRosterChanged;
            _hub.AvailableUpdateChanged -= OnAvailableUpdateChanged;
            _hub.Settings.Saved -= OnSettingsSaved;
            ThemeManager.ThemeChanged -= OnThemeChanged;
            if (_link!.Failure is { } failure)
            {
                DeviceLog.Write($"The connection to the window process failed: {failure}");
            }
            _ready.TrySetException(new LinkClosedException());
            End();
        }

        private void End()
        {
            // Nobody may be waiting for it.
            _ = _ready.Task.Exception;
            Ended?.Invoke(this, EventArgs.Empty);
            _gone ??= WaitForExitOrKillAsync();
        }

        /// <summary>A window process that hangs would keep Direct3D 9 loaded, so it doesn't get to stay.</summary>
        private async Task WaitForExitOrKillAsync()
        {
            try
            {
                await _process.WaitForExitAsync().WaitAsync(ExitTimeout);
                _ = CrashLog.WindowProcessEndedAsync(_process.ExitCode, ProcessId, _startedUtc);
            }
            catch (TimeoutException)
            {
                DeviceLog.Write("The window process didn't exit; ending it.");
                Kill();
                await Task.WhenAny(_process.WaitForExitAsync(), Task.Delay(ExitTimeout));
            }
        }

        private void Kill()
        {
            try
            {
                _process.Kill();
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                // It exited just now.
            }
        }

        public Task CloseAsync()
        {
            if (_window is null)
            {
                // Still starting, so it has nothing to lose.
                Kill();
            }
            else
            {
                _window.Exit();
            }
            return _gone ??= WaitForExitOrKillAsync();
        }

        private void ExposeDevices()
        {
            foreach (var (id, device) in _exposed.ToList())
            {
                if (_hub.Devices.FindById(id) != device)
                {
                    _link!.WithdrawDevice(id);
                    _exposed.Remove(id);
                }
            }
            foreach (var device in _hub.Devices.Devices)
            {
                if (_exposed.TryAdd(device.Id, device))
                {
                    _link!.ExposeDevice(device);
                }
            }
        }

        private void OnRosterChanged(object? sender, EventArgs e) => ExposeDevices();

        private void OnThemeChanged(object? sender, EventArgs e) => Window.RefreshTheme();

        private void OnAvailableUpdateChanged(object? sender, EventArgs e) => Changed?.Invoke(this, EventArgs.Empty);

        private void OnSettingsSaved(object? sender, EventArgs e)
        {
            if (Ready.IsCompleted && _settings?.TakeChanges() is { } changes)
            {
                Window.SettingsChanged(changes);
            }
        }

        // ---- What the window process can ask for ----------------------------------

        public UpdateRelease? AvailableUpdate => _hub.AvailableUpdate;

        public event EventHandler? Changed;

        public Task<JsonObject> GetSettingsAsync()
        {
            _settings = new SettingsSync(_hub.Settings);
            return Task.FromResult(_settings.Everything());
        }

        public void WindowReady()
        {
            _ready.TrySetResult();
            OnSettingsSaved(null, EventArgs.Empty);
        }

        public void SaveSettings(JsonObject changes)
        {
            _settings!.Apply(changes);
            _hub.Settings.Save();
            if (changes.ContainsKey(nameof(AppSettings.Devices)))
            {
                _hub.Devices.SyncWithSettings();
            }
            if (changes.ContainsKey(nameof(AppSettings.Language)))
            {
                Loc.Apply(_hub.Settings.Language);
            }
            if (changes.ContainsKey(nameof(AppSettings.Theme)))
            {
                ThemeManager.Apply(_hub.Settings.Theme);
            }
        }

        public Task<HotkeyStatus> ApplySettingsAsync() => Task.FromResult(_hub.ApplySettingsChanged());

        public Task RefreshAllDevicesAsync() => _hub.RefreshAllDevicesAsync();

        public Task<UpdateRelease?> CheckForUpdateAsync() => _hub.CheckForUpdateAsync();

        public void ShowNoiseControlOsd(string name, NoiseControlChange change) => _hub.ShowNoiseControlOsd(name, change);

        public void Exit() => _exitDeskHub();
    }
}
