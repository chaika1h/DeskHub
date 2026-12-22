using System.Windows.Threading;
using DeskHub.Native;

namespace DeskHub;

/// <summary>Lets only one DeskHub run at a time, and lets later copies ask it to show itself or exit.</summary>
internal sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\DeskHub.SingleInstance";
    private const string ShowEventName = @"Local\DeskHub.Show";
    private const string ExitEventName = @"Local\DeskHub.Exit";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _showEvent;
    private readonly EventWaitHandle _exitEvent;
    private RegisteredWaitHandle? _showWait;
    private RegisteredWaitHandle? _exitWait;
    private bool _owned;

    public SingleInstance()
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out var isFirst);
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
        IsFirst = _owned = isFirst;
    }

    /// <summary>False when another copy was already running when this one started.</summary>
    public bool IsFirst { get; }

    public void AskRunningCopyToShow()
    {
        // The user started this copy, so this is the one that may hand out the focus.
        NativeMethods.AllowSetForegroundWindow(NativeMethods.ASFW_ANY);
        _showEvent.Set();
    }

    public void AskRunningCopyToExit() => _exitEvent.Set();

    /// <summary>Waits for the running copy to exit and takes its place.</summary>
    public bool WaitForTurn(TimeSpan timeout)
    {
        try
        {
            return _owned = _owned || _mutex.WaitOne(timeout);
        }
        catch (AbandonedMutexException)
        {
            return _owned = true;
        }
    }

    public void Listen(Dispatcher dispatcher, Action onShow, Action onExit)
    {
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent,
            (_, _) => dispatcher.BeginInvoke(onShow), null, Timeout.Infinite, executeOnlyOnce: false);
        _exitWait = ThreadPool.RegisterWaitForSingleObject(_exitEvent,
            (_, _) => dispatcher.BeginInvoke(onExit), null, Timeout.Infinite, executeOnlyOnce: true);
    }

    /// <summary>Must be called on the thread that created this object, which is the one holding the mutex.</summary>
    public void Dispose()
    {
        _showWait?.Unregister(null);
        _exitWait?.Unregister(null);
        _showEvent.Dispose();
        _exitEvent.Dispose();
        if (_owned)
        {
            _owned = false;
            _mutex.ReleaseMutex();
        }
        _mutex.Dispose();
    }
}
