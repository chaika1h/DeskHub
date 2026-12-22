using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text.Json;
using DeskHub.Core.Devices;
using DeskHub.Core.Ipc;
using DeskHub.Core.Logitech;
using DeskHub.Core.Nothing;
using DeskHub.Core.Razer;
using DeskHub.Core.Samsung;
using DeskHub.Core.Soundcore;

namespace DeskHub.Tests;

public sealed class PeerLinkTests : IAsyncLifetime
{
    private readonly MessageLoop _trayLoop = new("tray");
    private readonly MessageLoop _windowLoop = new("window");
    private PeerLink _tray = null!;
    private PeerLink _window = null!;

    public async Task InitializeAsync()
    {
        var name = $"DeskHubTest.{Guid.NewGuid():N}";
        var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await Task.WhenAll(server.WaitForConnectionAsync(), client.ConnectAsync(5000));
        _tray = new PeerLink(server, _trayLoop);
        _window = new PeerLink(client, _windowLoop);
    }

    public Task DisposeAsync()
    {
        _tray.Dispose();
        _window.Dispose();
        _trayLoop.Dispose();
        _windowLoop.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Mirror_shows_the_state_of_the_exposed_object_and_follows_changes()
    {
        var headphones = new FakeHeadphones { State = new NothingState { BatteryPercent = 80 } };
        await _trayLoop.Run(() => _tray.Expose<IHeadphones>("device:1", headphones));

        var initial = new FakeHeadphones { State = new NothingState { BatteryPercent = 1 } };
        var mirror = _window.Mirror<IHeadphones>("device:1", initial);
        Assert.Equal(1, mirror.State.BatteryPercent);

        var changes = new Signal();
        mirror.Changed += changes.OnRaised;
        _tray.Start();
        _window.Start();
        await changes.Next();
        Assert.Equal(80, mirror.State.BatteryPercent);

        await _trayLoop.Run(() => headphones.Update(new NothingState { BatteryPercent = 79, AncMode = NothingAncMode.High }));
        await changes.Next();
        Assert.Equal(new NothingState { BatteryPercent = 79, AncMode = NothingAncMode.High }, mirror.State);

        // A mirror made later starts with the last known state.
        Assert.Equal(79, (await _windowLoop.Run(() => _window.Mirror<IHeadphones>("device:1"))).State.BatteryPercent);
    }

    [Fact]
    public async Task Calls_run_on_the_exposed_object_and_the_new_state_is_there_when_they_return()
    {
        var headphones = new FakeHeadphones();
        await StartWith(headphones);
        var mirror = _window.Mirror<IHeadphones>("device:1");

        await _windowLoop.Run(async () =>
        {
            for (var i = 0; i < 50; i++)
            {
                var mode = i % 2 == 0 ? NothingAncMode.Low : NothingAncMode.Transparency;
                Assert.True(await mirror.SetAncModeAsync(mode));
                Assert.Equal(mode, mirror.State.AncMode);
                Assert.Same(_windowLoop, SynchronizationContext.Current);
            }
        });
        Assert.True(headphones.RanOnlyOn(_trayLoop));
        Assert.Null(await mirror.DescribeAsync(null));
        Assert.Equal("eq", await mirror.DescribeAsync("eq"));
        await mirror.RefreshAsync();
        Assert.Equal(1, headphones.Refreshes);
    }

    [Fact]
    public async Task One_way_calls_keep_their_order()
    {
        var headphones = new FakeHeadphones();
        await StartWith(headphones);
        var mirror = _window.Mirror<IHeadphones>("device:1");
        for (var i = 1; i <= 100; i++)
        {
            mirror.Note(i);
        }
        await mirror.RefreshAsync();
        Assert.Equal(Enumerable.Range(1, 100), headphones.Notes);
    }

    [Fact]
    public async Task A_failing_call_throws_the_same_message_here_and_the_link_stays_usable()
    {
        await StartWith(new FakeHeadphones());
        var mirror = _window.Mirror<IHeadphones>("device:1");
        var error = await Assert.ThrowsAsync<RemoteCallException>(() => mirror.FailAsync("no signal"));
        Assert.Equal("no signal", error.Message);
        Assert.True(await mirror.SetAncModeAsync(NothingAncMode.Off));

        await _trayLoop.Run(() => _tray.Withdraw("device:1"));
        await Assert.ThrowsAsync<RemoteCallException>(() => mirror.SetAncModeAsync(NothingAncMode.High));
        Assert.Equal(NothingAncMode.Off, mirror.State.AncMode);
        mirror.Note(1);
        await Assert.ThrowsAsync<RemoteCallException>(() => mirror.RefreshAsync());
    }

    [Fact]
    public async Task Both_sides_can_expose_objects()
    {
        var there = new FakeHeadphones();
        var here = new FakeHeadphones();
        await _windowLoop.Run(() => _window.Expose<IHeadphones>("window", here));
        await StartWith(there);
        Assert.True(await _tray.Mirror<IHeadphones>("window").SetAncModeAsync(NothingAncMode.Mid));
        Assert.True(await _window.Mirror<IHeadphones>("device:1").SetAncModeAsync(NothingAncMode.Low));
        Assert.Equal((NothingAncMode.Mid, NothingAncMode.Low), (here.State.AncMode, there.State.AncMode));
    }

    [Fact]
    public async Task Unanswered_calls_fail_when_the_other_process_goes_away()
    {
        await StartWith(new FakeHeadphones());
        var closed = new Signal();
        _window.Closed += closed.OnRaised;
        var mirror = _window.Mirror<IHeadphones>("device:1");
        var pending = mirror.NeverAsync();
        await mirror.RefreshAsync();

        _tray.Dispose();
        await Assert.ThrowsAsync<LinkClosedException>(() => pending).WaitAsync(TimeSpan.FromSeconds(5));
        await closed.Next();
        await Assert.ThrowsAsync<LinkClosedException>(() => mirror.RefreshAsync()).WaitAsync(TimeSpan.FromSeconds(5));
        mirror.Note(1);
    }

    [Fact]
    public async Task Closing_sends_what_is_still_queued()
    {
        var headphones = new FakeHeadphones();
        await StartWith(headphones);
        var closed = new Signal();
        _tray.Closed += closed.OnRaised;
        var mirror = _window.Mirror<IHeadphones>("device:1");
        for (var i = 1; i <= 500; i++)
        {
            mirror.Note(i);
        }
        await _window.CloseAsync();
        await closed.Next();
        Assert.Equal(500, headphones.Notes.Count);
    }

    [Fact]
    public async Task A_message_that_cannot_be_read_closes_the_link_and_says_why()
    {
        var name = $"DeskHubTest.{Guid.NewGuid():N}";
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(server.WaitForConnectionAsync(), client.ConnectAsync(5000));
        using var link = new PeerLink(client, _windowLoop);
        var closed = new Signal();
        link.Closed += closed.OnRaised;
        link.Start();
        await server.WriteAsync("this isn't JSON\n"u8.ToArray());
        await closed.Next();
        Assert.IsType<JsonException>(link.Failure);
    }

    [Fact]
    public async Task Changes_are_no_longer_followed_after_closing()
    {
        var headphones = new FakeHeadphones();
        await StartWith(headphones);
        var closed = new Signal();
        _tray.Closed += closed.OnRaised;
        Assert.True(headphones.HasListeners);
        _window.Dispose();
        await closed.Next();
        Assert.False(headphones.HasListeners);
    }

    public static TheoryData<object> DeviceStates => new()
    {
        new NothingState
        {
            BatteryPercent = 61, IsCharging = true, AncMode = NothingAncMode.Adaptive, EqPreset = NothingEqPreset.Custom,
            CustomEq = new NothingCustomEq(3, -2, 6), SpatialMode = NothingSpatialMode.Off, LowLatency = true,
            PersonalSound = false, FirmwareVersion = "1.0.2",
        },
        new BudsState
        {
            BatteryLeft = 70, BatteryRight = 65, BatteryCase = 40, IsLeftCharging = true, PlacementLeft = BudsPlacement.Wearing,
            NoiseMode = BudsNoiseMode.Ambient, AmbientVolume = 3, EqPreset = BudsEqPreset.Clear, AudioBalance = 20,
            Touch = new BudsTouchConfig(Locked: true, DoubleTap: false), TouchHoldLeft = BudsTouchHoldAction.VoiceAssistant,
            TouchNoiseCycleLeft = BudsNoiseCycle.AncOff, FirmwareVersion = "R177", Revision = 11,
        },
        new BatteryReading(50, IsDualBud: true, LeftPercent: 50, IsChargingRight: true),
        new NoiseControlChange(NoiseControlMode.Ambient, "Şeffaflık", "\uE7F6"),
    };

    [Theory]
    [MemberData(nameof(DeviceStates))]
    public void Device_states_survive_the_trip(object state) => Assert.Equal(state, RoundTrip(state));

    [Fact]
    public void States_with_lists_survive_the_trip()
    {
        var mouse = new MouseSnapshot
        {
            BatteryPercent = 88, PollingRateHz = 1000, CurrentDpi = new DpiStage(800, 900), SleepSeconds = 300,
            LowBatteryPercent = 10, Chemistry = BatteryChemistry.Lithium, MouseResponded = true,
            DpiStages = new DpiStages(2, [new DpiStage(400, 400), new DpiStage(1600, 1500)]), Errors = ["sleep: no answer"],
        };
        var mouseCopy = RoundTrip(mouse);
        Assert.True(mouse.DpiStages.SameAs(mouseCopy.DpiStages));
        Assert.Equal(mouse.Errors, mouseCopy.Errors);
        Assert.Equal(mouse with { DpiStages = null, Errors = [] }, mouseCopy with { DpiStages = null, Errors = [] });

        var logitech = new LogitechSnapshot("G102", 0xFF, new LogitechBatteryInfo(90, true, 4100), 800, 1000,
            new LogitechDpiRange(200, 8000, 50, []), 500, [125, 250, 500, 1000], true, false, HasBatteryFeature: false);
        var copy = RoundTrip(logitech);
        Assert.Equal(logitech with { DpiRange = null, SupportedPollingRatesHz = copy.SupportedPollingRatesHz }, copy with { DpiRange = null });
        Assert.Equal(logitech.SupportedPollingRatesHz, copy.SupportedPollingRatesHz);
        Assert.Equal(850, copy.DpiRange!.Clamp(840));
        Assert.Empty(copy.DpiRange.DiscreteValues);
    }

    [Fact]
    public void Soundcore_state_keeps_its_model_from_the_shared_table()
    {
        foreach (var model in SoundcoreModels.All.Append(SoundcoreModels.GenericFallback))
        {
            var state = new SoundcoreState
            {
                Model = model, BatteryLeft = 40, BatteryRight = 30, BatterySingle = 20, EqPresetId = 0xFEFE,
                EqBands = [-10, 0, 10, 20, 30, 40, 50, 60], AmbientMode = SoundcoreAmbientMode.Transparency, AncLevel = 3,
            };
            var copy = RoundTrip(state);
            Assert.Same(model, copy.Model);
            Assert.Equal(state.EqBands, copy.EqBands);
            Assert.Equal(state with { EqBands = copy.EqBands }, copy);
        }
    }

    private static T RoundTrip<T>(T value) =>
        (T)JsonSerializer.Deserialize(JsonSerializer.Serialize(value, value!.GetType(), PeerLink.Json), value.GetType(), PeerLink.Json)!;

    private async Task StartWith(FakeHeadphones headphones)
    {
        await _trayLoop.Run(() => _tray.Expose<IHeadphones>("device:1", headphones));
        _tray.Start();
        _window.Start();
    }

    internal interface IConnectable
    {
        bool Connected { get; }
        event EventHandler? Changed;
        Task RefreshAsync();
    }

    internal interface IHeadphones : IConnectable
    {
        NothingState State { get; }
        Task<bool> SetAncModeAsync(NothingAncMode mode, bool fromUserUi = true);
        Task<string?> DescribeAsync(string? what);
        Task<bool> FailAsync(string reason);
        Task NeverAsync();
        void Note(int number);
    }

    internal sealed class FakeHeadphones : IHeadphones
    {
        private readonly ConcurrentBag<SynchronizationContext?> _contexts = [];

        public bool Connected => true;
        public NothingState State { get; set; } = new();
        public int Refreshes { get; private set; }
        public List<int> Notes { get; } = [];
        public bool HasListeners => Changed is not null;
        public event EventHandler? Changed;

        public bool RanOnlyOn(SynchronizationContext context) => _contexts.All(c => c == context);

        public void Update(NothingState state)
        {
            State = state;
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public async Task<bool> SetAncModeAsync(NothingAncMode mode, bool fromUserUi = true)
        {
            _contexts.Add(SynchronizationContext.Current);
            await Task.Yield();
            _contexts.Add(SynchronizationContext.Current);
            // Some services raise Changed and some don't; the caller must see the new state either way.
            if (mode == NothingAncMode.Low)
            {
                Update(State with { AncMode = mode });
            }
            else
            {
                State = State with { AncMode = mode };
            }
            return fromUserUi;
        }

        public Task RefreshAsync()
        {
            Refreshes++;
            return Task.CompletedTask;
        }

        public Task<string?> DescribeAsync(string? what) => Task.FromResult(what);
        public Task<bool> FailAsync(string reason) => throw new InvalidOperationException(reason);
        public Task NeverAsync() => new TaskCompletionSource().Task;
        public void Note(int number) => Notes.Add(number);
    }

    private sealed class Signal
    {
        private readonly SemaphoreSlim _raised = new(0);

        public void OnRaised(object? sender, EventArgs e) => _raised.Release();

        public async Task Next() => Assert.True(await _raised.WaitAsync(TimeSpan.FromSeconds(5)), "Timed out waiting for an event.");
    }

    /// <summary>A thread that runs posted work one by one, like a process's message loop.</summary>
    private sealed class MessageLoop : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<Action> _work = [];

        public MessageLoop(string name) => new Thread(() =>
        {
            SetSynchronizationContext(this);
            foreach (var action in _work.GetConsumingEnumerable())
            {
                action();
            }
        }) { IsBackground = true, Name = name }.Start();

        public override void Post(SendOrPostCallback d, object? state)
        {
            try
            {
                _work.Add(() => d(state));
            }
            catch (InvalidOperationException)
            {
                // The test is over.
            }
        }

        public Task Run(Action action) => Run(() =>
        {
            action();
            return true;
        });

        public Task<T> Run<T>(Func<T> action) => Run(() => Task.FromResult(action()));

        public Task Run(Func<Task> action) => Run(async () =>
        {
            await action();
            return true;
        });

        private Task<T> Run<T>(Func<Task<T>> action)
        {
            var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(async _ =>
            {
                try
                {
                    done.SetResult(await action());
                }
                catch (Exception ex)
                {
                    done.SetException(ex);
                }
            }, null);
            return done.Task;
        }

        public void Dispose() => _work.CompleteAdding();
    }
}
