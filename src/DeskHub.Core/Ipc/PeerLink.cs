using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace DeskHub.Core.Ipc;

/// <summary>The other process went away before it answered.</summary>
public sealed class LinkClosedException() : IOException("The other DeskHub process has closed the connection.");

/// <summary>The other process ran the call and it failed there.</summary>
public sealed class RemoteCallException(string message) : Exception(message);

/// <summary>
/// Two-way connection between DeskHub's processes. One side exposes an object under a name, and the
/// other side uses it through a mirror: an object with the same interface whose properties return the
/// last state received and whose methods run on the exposed object. The exposing side sends all
/// properties whenever the object raises <c>Changed</c>, and after each call if they are different by then.
/// </summary>
/// <remarks>
/// The wire format is one JSON message per line. Messages are handled one by one on
/// <paramref name="context"/>, so they arrive in the order in which they were sent.
/// Interfaces may contain readable properties, an <c>EventHandler? Changed</c> event, and methods
/// that return nothing, <see cref="Task"/> or <see cref="Task{TResult}"/>.
/// </remarks>
public sealed class PeerLink(Stream stream, SynchronizationContext context) : IDisposable
{
    internal static readonly JsonSerializerOptions Json = new() { IgnoreReadOnlyProperties = true };

    private readonly Channel<byte[]> _outgoing = Channel.CreateUnbounded<byte[]>(new() { SingleReader = true });
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement?>> _calls = new();
    private readonly Dictionary<string, ExposedObject> _exposed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MirrorProxy> _mirrors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsonElement> _states = new(StringComparer.Ordinal);
    private Task _writing = Task.CompletedTask;
    private int _lastCallId;
    private int _closing;
    private volatile bool _closed;
    private volatile bool _disposed;

    /// <summary>Raised once, when the other process goes away or this side closes the link.</summary>
    public event EventHandler? Closed;

    /// <summary>Why the link closed, if it wasn't because one of the processes left.</summary>
    public Exception? Failure { get; private set; }

    /// <summary>Starts exchanging messages. What was exposed before this call is sent first.</summary>
    public void Start()
    {
        _writing = Task.Run(WriteAsync);
        _ = Task.Run(ReadAsync);
    }

    /// <summary>Lets the other process use <paramref name="instance"/> through its <paramref name="contract"/> interface.</summary>
    public void Expose(string target, Type contract, object instance)
    {
        Withdraw(target);
        var exposed = new ExposedObject(RemoteContract.For(contract), instance);
        exposed.Changed = (_, _) => SendState(target, exposed, onlyIfNew: false);
        exposed.Contract.Changed?.AddEventHandler(instance, exposed.Changed);
        _exposed[target] = exposed;
        SendState(target, exposed, onlyIfNew: false);
    }

    public void Expose<T>(string target, T instance) where T : class => Expose(target, typeof(T), instance);

    /// <summary>Stops exposing an object. Its mirrors keep their last state.</summary>
    public void Withdraw(string target)
    {
        if (_exposed.Remove(target, out var exposed))
        {
            exposed.Contract.Changed?.RemoveEventHandler(exposed.Instance, exposed.Changed);
            Send(new Message { Kind = MessageKind.Gone, Target = target });
        }
    }

    /// <summary>
    /// Returns a stand-in for the object that the other process exposes as <paramref name="target"/>.
    /// Until its state arrives, properties are read from <paramref name="initial"/>.
    /// </summary>
    public T Mirror<T>(string target, T? initial = null) where T : class
    {
        var mirror = DispatchProxy.Create<T, MirrorProxy>();
        var proxy = (MirrorProxy)(object)mirror;
        proxy.Attach(this, target, RemoteContract.For(typeof(T)), initial);
        if (_states.TryGetValue(target, out var state))
        {
            proxy.SetState(state);
        }
        _mirrors[target] = proxy;
        return mirror;
    }

    /// <summary>Sends everything that is still queued, then closes the connection.</summary>
    public async Task CloseAsync()
    {
        _outgoing.Writer.TryComplete();
        await Task.WhenAny(_writing, Task.Delay(TimeSpan.FromSeconds(2)));
        Dispose();
    }

    /// <summary>Closes the connection now. What the other process sent just before closing its side is still handled, but not after this.</summary>
    public void Dispose()
    {
        _disposed = true;
        Close();
    }

    internal void Post(string target, string method, JsonElement[] args) =>
        Send(new Message { Kind = MessageKind.Call, Target = target, Name = method, Args = args });

    /// <summary>Returns null when the method returned nothing or null.</summary>
    internal async Task<JsonElement?> CallAsync(string target, string method, JsonElement[] args)
    {
        var id = Interlocked.Increment(ref _lastCallId);
        var reply = _calls[id] = new TaskCompletionSource<JsonElement?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Send(new Message { Kind = MessageKind.Call, Id = id, Target = target, Name = method, Args = args });
        if (_closed)
        {
            FailPendingCalls();
        }
        return await reply.Task.ConfigureAwait(false);
    }

    private void SendState(string target, ExposedObject exposed, bool onlyIfNew)
    {
        if (exposed.Contract.Properties.Count == 0)
        {
            return;
        }
        var state = JsonSerializer.SerializeToElement(
            exposed.Contract.Properties.ToDictionary(
                p => p.Key,
                p => JsonSerializer.SerializeToElement(p.Value.GetValue(exposed.Instance), p.Value.PropertyType, Json)));
        var text = state.GetRawText();
        if (onlyIfNew && text == exposed.LastState)
        {
            return;
        }
        exposed.LastState = text;
        Send(new Message { Kind = MessageKind.State, Target = target, Data = state });
    }

    private void Send(Message message)
    {
        if (!_closed)
        {
            _outgoing.Writer.TryWrite([.. JsonSerializer.SerializeToUtf8Bytes(message, Json), (byte)'\n']);
        }
    }

    private async Task WriteAsync()
    {
        try
        {
            await foreach (var line in _outgoing.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                await stream.WriteAsync(line).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Close(ex);
        }
    }

    private async Task ReadAsync()
    {
        try
        {
            using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
            while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                var message = JsonSerializer.Deserialize<Message>(line, Json)!;
                context.Post(_ => Handle(message), null);
            }
            Close();
        }
        catch (Exception ex)
        {
            Close(ex);
        }
    }

    private void Handle(Message message)
    {
        if (_disposed && message.Kind != MessageKind.Reply)
        {
            return;
        }
        switch (message.Kind)
        {
            case MessageKind.State:
                var state = message.Data!.Value;
                _states[message.Target!] = state;
                if (_mirrors.TryGetValue(message.Target!, out var mirror))
                {
                    mirror.SetState(state);
                    mirror.RaiseChanged();
                }
                break;
            case MessageKind.Gone:
                _states.Remove(message.Target!);
                break;
            case MessageKind.Call:
                RunCall(message);
                break;
            case MessageKind.Reply when _calls.TryRemove(message.Id, out var reply):
                if (message.Error is not null)
                {
                    reply.TrySetException(new RemoteCallException(message.Error));
                }
                else
                {
                    reply.TrySetResult(message.Data);
                }
                break;
        }
    }

    private async void RunCall(Message call)
    {
        var expectsReply = call.Id != 0;
        var reply = new Message { Kind = MessageKind.Reply, Id = call.Id };
        ExposedObject? exposed = null;
        try
        {
            if (!_exposed.TryGetValue(call.Target!, out exposed))
            {
                // Can happen when the object was withdrawn while the call was on its way.
                throw new InvalidOperationException($"{call.Target} is no longer available.");
            }
            var method = exposed.Contract.Methods[call.Name!];
            var args = method.GetParameters()
                .Select((p, i) => call.Args![i].Deserialize(p.ParameterType, Json))
                .ToArray();
            var returned = method.Invoke(exposed.Instance, BindingFlags.DoNotWrapExceptions, null, args, null);
            if (returned is Task task)
            {
                await task;
                if (method.ReturnType.IsGenericType)
                {
                    var type = method.ReturnType.GetGenericArguments()[0];
                    var result = method.ReturnType.GetProperty(nameof(Task<int>.Result))!.GetValue(task);
                    reply = reply with { Data = JsonSerializer.SerializeToElement(result, type, Json) };
                }
            }
        }
        catch (Exception ex) when (expectsReply)
        {
            reply = reply with { Error = ex.Message };
        }
        catch (InvalidOperationException) when (exposed is null)
        {
            return;
        }
        // The caller may look at the state right after its call returns, just as if the object were local.
        if (exposed is not null && _exposed.ContainsValue(exposed))
        {
            SendState(call.Target!, exposed, onlyIfNew: true);
        }
        if (expectsReply)
        {
            Send(reply);
        }
    }

    private void Close(Exception? reason = null)
    {
        if (Interlocked.Exchange(ref _closing, 1) != 0)
        {
            return;
        }
        // A broken or closed pipe is how the other process leaves; anything else is worth reporting.
        Failure = reason is IOException or ObjectDisposedException or OperationCanceledException ? null : reason;
        _closed = true;
        _outgoing.Writer.TryComplete();
        stream.Dispose();
        context.Post(_ =>
        {
            // Posted, so that messages which had already arrived are handled first.
            foreach (var exposed in _exposed.Values)
            {
                exposed.Contract.Changed?.RemoveEventHandler(exposed.Instance, exposed.Changed);
            }
            _exposed.Clear();
            FailPendingCalls();
            Closed?.Invoke(this, EventArgs.Empty);
        }, null);
    }

    private void FailPendingCalls()
    {
        foreach (var id in _calls.Keys)
        {
            if (_calls.TryRemove(id, out var call))
            {
                call.TrySetException(new LinkClosedException());
            }
        }
    }

    private enum MessageKind
    {
        State,
        Gone,
        Call,
        Reply,
    }

    private sealed record Message
    {
        public MessageKind Kind { get; init; }
        public int Id { get; init; }
        public string? Target { get; init; }
        public string? Name { get; init; }
        public JsonElement[]? Args { get; init; }
        public JsonElement? Data { get; init; }
        public string? Error { get; init; }
    }

    private sealed class ExposedObject(RemoteContract contract, object instance)
    {
        public RemoteContract Contract => contract;
        public object Instance => instance;
        public EventHandler? Changed { get; set; }
        public string? LastState { get; set; }
    }
}
