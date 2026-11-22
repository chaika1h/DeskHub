using ViperControl.Core.Protocol;
using ViperControl.Core.Transport;

namespace ViperControl.Core;

/// <summary>
/// High-level, thread-safe access to a Viper V3 HyperSpeed.
/// Every write is read back; if the mouse ends up with a different value the
/// previous value is restored and a <see cref="ViperException"/> is thrown.
/// Methods block; call them off the UI thread.
/// </summary>
public sealed class ViperMouse(Func<IFeatureChannel?> openChannel, Action<int>? sleep = null) : IDisposable
{
    private readonly object _gate = new();
    private IFeatureChannel? _channel;
    private RazerTransport? _transport;
    private bool _disposed;

    public Action<string>? Log { get; set; }

    /// <summary>True when a receiver was found the last time we looked.</summary>
    public bool ReceiverPresent { get; private set; }

    // ---- reads ------------------------------------------------------------

    public int ReadBatteryPercent() => Read(ViperCommands.GetBattery, r => ViperCommands.ParseBattery(r));

    public int ReadPollingRate() => Read(ViperCommands.GetPollingRate, r => ViperCommands.ParsePollingRate(r));

    public DpiStage ReadCurrentDpi() => Read(ViperCommands.GetDpi, r => ViperCommands.ParseDpi(r));

    public DpiStages ReadDpiStages() =>
        Read(ViperCommands.GetDpiStages, r => ViperCommands.ParseDpiStages(r), allowLongerReply: true);

    public int ReadSleepSeconds() => Read(ViperCommands.GetSleepTimeout, r => ViperCommands.ParseSleepTimeout(r));

    public int ReadLowBatteryPercent() =>
        Read(ViperCommands.GetLowBatteryThreshold, r => ViperCommands.ParseLowBatteryThreshold(r));

    public BatteryChemistry ReadBatteryChemistry() =>
        Read(ViperCommands.GetBatteryChemistry, r => ViperCommands.ParseBatteryChemistry(r));

    /// <summary>Reads every setting, collecting failures instead of stopping at the first one.</summary>
    public MouseSnapshot ReadAll(bool includeChemistry = true)
    {
        lock (_gate)
        {
            var errors = new List<string>();
            var responded = false;

            T? Try<T>(string what, Func<T> read) where T : struct
            {
                try
                {
                    var value = read();
                    responded = true;
                    return value;
                }
                catch (ViperException ex)
                {
                    errors.Add($"{what}: {ex.Message}");
                    return null;
                }
            }

            T? TryRef<T>(string what, Func<T> read) where T : class
            {
                try
                {
                    var value = read();
                    responded = true;
                    return value;
                }
                catch (ViperException ex)
                {
                    errors.Add($"{what}: {ex.Message}");
                    return null;
                }
            }

            var battery = Try("Battery", ReadBatteryPercent);
            // If the very first read says the mouse is asleep, don't spend ~2 s per setting finding out again.
            if (battery is null && !responded && errors.Count == 1 && IsAsleepError())
            {
                return new MouseSnapshot { Errors = errors, MouseResponded = false };
            }

            var snapshot = new MouseSnapshot
            {
                BatteryPercent = battery,
                PollingRateHz = Try("Polling rate", ReadPollingRate),
                CurrentDpi = TryRef("DPI", ReadCurrentDpi),
                DpiStages = TryRef("DPI stages", ReadDpiStages),
                SleepSeconds = Try("Sleep timeout", ReadSleepSeconds),
                LowBatteryPercent = Try("Low-battery warning", ReadLowBatteryPercent),
            };

            BatteryChemistry? chemistry = null;
            if (includeChemistry)
            {
                // Reading the battery type back is not confirmed on every firmware, so a
                // failure here is quiet: the app falls back to the type you last chose.
                try
                {
                    chemistry = ReadBatteryChemistry();
                }
                catch (ViperException ex)
                {
                    Log?.Invoke($"battery type read failed: {ex.Message}");
                }
            }

            return snapshot with { Chemistry = chemistry, Errors = errors, MouseResponded = responded };

            bool IsAsleepError() => _lastError?.Kind is ViperErrorKind.NotResponding or ViperErrorKind.Io;
        }
    }

    // ---- writes (verified) -----------------------------------------------

    public int SetPollingRate(int hertz)
    {
        _ = ViperCommands.PollingCode(hertz);
        return Verified(
            "polling rate",
            ReadPollingRate,
            () => Write(ViperCommands.SetPollingRate(hertz)),
            restore: original => Write(ViperCommands.SetPollingRate(original)),
            expected: hertz);
    }

    public int SetSleepSeconds(int seconds)
    {
        if (seconds % 60 != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(seconds), "Sleep timeout must be whole minutes.");
        }
        _ = ViperCommands.SetSleepTimeout(seconds); // validates
        return Verified(
            "sleep timeout",
            ReadSleepSeconds,
            () => Write(ViperCommands.SetSleepTimeout(seconds)),
            restore: original => Write(ViperCommands.SetSleepTimeout(original)),
            expected: seconds);
    }

    public int SetLowBatteryPercent(int percent)
    {
        _ = ViperCommands.LowBatteryToRaw(percent); // validates
        return Verified(
            "low-battery warning",
            ReadLowBatteryPercent,
            () => Write(ViperCommands.SetLowBatteryThreshold(percent)),
            restore: original => Write(ViperCommands.SetLowBatteryThreshold(original)),
            expected: percent);
    }

    public DpiStages SetDpiStages(DpiStages requested)
    {
        ViperCommands.ValidateStages(requested);
        lock (_gate)
        {
            var original = ReadDpiStages();
            if (original.SameAs(requested))
            {
                return original;
            }

            try
            {
                Write(ViperCommands.SetDpiStages(requested));
                var actual = ReadDpiStages();
                if (!actual.SameAs(requested))
                {
                    throw new ViperException(ViperErrorKind.ReadbackMismatch,
                        $"The mouse kept different DPI stages ({actual}) than requested ({requested}).");
                }
                return actual;
            }
            catch (ViperException ex)
            {
                throw RestoreFailed("DPI stages", ex, () => Write(ViperCommands.SetDpiStages(original)));
            }
        }
    }

    /// <summary>
    /// Tells the mouse which kind of AA cell is fitted so its percentage is accurate.
    /// Returns true when the mouse confirmed the value, false when it can't be read back.
    /// </summary>
    public bool SetBatteryChemistry(BatteryChemistry chemistry)
    {
        lock (_gate)
        {
            Write(ViperCommands.SetBatteryChemistry(chemistry));
            try
            {
                var actual = ReadBatteryChemistry();
                if (actual != chemistry)
                {
                    throw new ViperException(ViperErrorKind.ReadbackMismatch,
                        $"The mouse reports battery type {actual} after setting {chemistry}.");
                }
                return true;
            }
            catch (ViperException ex) when (ex.Kind is not ViperErrorKind.ReadbackMismatch)
            {
                Log?.Invoke($"battery type readback unavailable: {ex.Message}");
                return false;
            }
        }
    }

    // ---- plumbing -----------------------------------------------------------

    private ViperException? _lastError;

    private T Read<T>(Func<byte[]> build, Func<byte[], T> parse, bool allowLongerReply = false)
    {
        lock (_gate)
        {
            var reply = Send(build(), allowLongerReply);
            try
            {
                return parse(reply);
            }
            catch (ViperException ex)
            {
                _lastError = ex;
                throw;
            }
        }
    }

    private void Write(byte[] request)
    {
        lock (_gate)
        {
            Send(request, allowLongerReply: false);
        }
    }

    private byte[] Send(byte[] request, bool allowLongerReply)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var transport = EnsureTransport();
        try
        {
            var reply = transport.Query(request, allowLongerReply);
            _lastError = null;
            return reply;
        }
        catch (ViperException ex)
        {
            _lastError = ex;
            if (ex.Kind is not (ViperErrorKind.NotSupported or ViperErrorKind.Rejected or ViperErrorKind.ReadbackMismatch))
            {
                // Anything but a clear answer from the mouse may mean the handle has gone stale
                // (receiver unplugged, PC slept, USB re-enumerated). Opening a fresh one is cheap,
                // so look for the receiver again next time.
                CloseChannel();
            }
            throw;
        }
    }

    private RazerTransport EnsureTransport()
    {
        if (_transport is not null)
        {
            return _transport;
        }

        IFeatureChannel? channel;
        try
        {
            channel = openChannel();
        }
        catch (IOException ex)
        {
            ReceiverPresent = false;
            throw new ViperException(ViperErrorKind.Io,
                "The mouse receiver was found but couldn't be opened. Close Razer Synapse and other mouse tools, then try again.", ex);
        }

        if (channel is null)
        {
            ReceiverPresent = false;
            throw new ViperException(ViperErrorKind.Io,
                "No Viper V3 HyperSpeed receiver found. Plug in the USB receiver.");
        }

        ReceiverPresent = true;
        _channel = channel;
        _transport = new RazerTransport(channel, sleep) { Log = Log };
        return _transport;
    }

    /// <summary>Drops the open handle so the next call searches for the receiver again.</summary>
    public void Reconnect()
    {
        lock (_gate)
        {
            CloseChannel();
        }
    }

    private void CloseChannel()
    {
        _transport = null;
        _channel?.Dispose();
        _channel = null;
    }

    private int Verified(string what, Func<int> read, Action write, Action<int> restore, int expected)
    {
        lock (_gate)
        {
            var original = read();
            if (original == expected)
            {
                return original;
            }

            try
            {
                write();
                var actual = read();
                if (actual != expected)
                {
                    throw new ViperException(ViperErrorKind.ReadbackMismatch,
                        $"The mouse kept {what} at {actual} instead of {expected}.");
                }
                return actual;
            }
            catch (ViperException ex)
            {
                throw RestoreFailed(what, ex, () => restore(original));
            }
        }
    }

    private ViperException RestoreFailed(string what, ViperException failure, Action restore)
    {
        bool restored;
        try
        {
            restore();
            restored = true;
        }
        catch (ViperException ex)
        {
            Log?.Invoke($"restoring {what} failed: {ex.Message}");
            restored = false;
        }

        var suffix = restored
            ? " The previous setting was put back."
            : $" Putting the previous {what} back also failed, so check it.";
        return new ViperException(failure.Kind, $"Couldn't change {what}: {failure.Message}{suffix}", failure);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            CloseChannel();
        }
    }
}
