using ViperControl.Core.Protocol;

namespace ViperControl.Core.Transport;

/// <summary>
/// Sends one Razer command and waits for its matching reply.
/// Not thread-safe: callers serialize access (see <see cref="ViperMouse"/>).
/// </summary>
public sealed class RazerTransport(IFeatureChannel channel, Action<int>? sleep = null)
{
    private const int MaxAttempts = 5;
    private const int MaxReadsPerAttempt = 10;
    private const int DeviceWaitMs = 60;
    private const int ReadRetryMs = 5;
    private const int AttemptRetryMs = 10;

    private readonly Action<int> _sleep = sleep ?? Thread.Sleep;
    private int _sequence = -1;

    /// <summary>Optional sink for low-level diagnostics.</summary>
    public Action<string>? Log { get; set; }

    /// <summary>
    /// Sends <paramref name="request"/> and returns the reply. The request's transaction id
    /// and the reply's status are handled here; content checks belong to the parsers.
    /// </summary>
    /// <param name="allowLongerReply">Accept replies whose remaining-packets field differs (DPI stages).</param>
    public byte[] Query(byte[] request, bool allowLongerReply = false)
    {
        if (request.Length != RazerReport.Length)
        {
            throw new ArgumentException("Request must be a full Razer report.", nameof(request));
        }

        // Rotate the transaction id (0..31) so a late reply to an older command
        // is never mistaken for this one. The checksum does not cover this byte.
        _sequence = (_sequence + 1) & 0x1F;
        request[RazerReport.TransactionOffset] = (byte)_sequence;
        var isRead = RazerReport.IsReadCommand(request);

        var noResponse = 0;
        var busy = 0;
        var rejected = 0;
        var readFailures = 0;
        string? lastProblem = null;

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            try
            {
                channel.SetFeature(request);
            }
            catch (IOException ex)
            {
                lastProblem = ex.Message;
                Log?.Invoke($"attempt {attempt}: set failed: {ex.Message}");
                if (attempt == MaxAttempts)
                {
                    throw new ViperException(ViperErrorKind.Io,
                        "Windows could not send to the mouse receiver. Is it plugged in, and is Razer Synapse closed?", ex);
                }
                _sleep(AttemptRetryMs);
                continue;
            }

            _sleep(DeviceWaitMs);

            byte[]? reply = null;
            var staleBusy = false;
            for (var read = 1; read <= MaxReadsPerAttempt; read++)
            {
                if (read > 1)
                {
                    _sleep(ReadRetryMs);
                }

                var candidate = new byte[RazerReport.Length];
                try
                {
                    channel.GetFeature(candidate);
                }
                catch (IOException ex)
                {
                    readFailures++;
                    lastProblem = ex.Message;
                    Log?.Invoke($"attempt {attempt}: get failed: {ex.Message}");
                    break;
                }

                if (Matches(request, candidate, allowLongerReply))
                {
                    reply = candidate;
                    break;
                }

                if (candidate[RazerReport.StatusOffset] == RazerReport.StatusBusy)
                {
                    // A busy receipt that belongs to some earlier command: send ours again.
                    staleBusy = true;
                    busy++;
                    break;
                }

                lastProblem = "reply did not match the request (" + RazerReport.Describe(candidate) + ")";
            }

            if (reply is null)
            {
                if (!staleBusy)
                {
                    Log?.Invoke($"attempt {attempt}: no matching reply: {lastProblem}");
                }
                _sleep(AttemptRetryMs);
                continue;
            }

            switch (reply[RazerReport.StatusOffset])
            {
                case RazerReport.StatusSuccess:
                    return reply;

                case RazerReport.StatusBusy when !isRead:
                    // Writes acknowledged as busy have been accepted.
                    return reply;

                case RazerReport.StatusBusy:
                    busy++;
                    lastProblem = "the mouse was busy";
                    break;

                case RazerReport.StatusNotSupported:
                    throw new ViperException(ViperErrorKind.NotSupported,
                        "The mouse does not support this setting.");

                case RazerReport.StatusFailure:
                    rejected++;
                    lastProblem = "the mouse rejected the command";
                    break;

                case RazerReport.StatusNoResponse:
                    noResponse++;
                    lastProblem = "the mouse did not answer the receiver";
                    break;

                default:
                    lastProblem = $"unexpected status 0x{reply[RazerReport.StatusOffset]:X2}";
                    break;
            }

            Log?.Invoke($"attempt {attempt}: {lastProblem}");
            _sleep(AttemptRetryMs);
        }

        if (rejected == MaxAttempts)
        {
            throw new ViperException(ViperErrorKind.Rejected, "The mouse rejected this setting.");
        }
        if (readFailures > 0 && noResponse == 0 && busy == 0)
        {
            // Sending worked but Windows couldn't read the reply: the handle has gone stale
            // (PC sleep, USB re-enumeration). Treat it as a connection problem so it is reopened.
            throw new ViperException(ViperErrorKind.Io,
                "Windows could not read from the mouse receiver. Is it plugged in, and is Razer Synapse closed?");
        }
        if (noResponse > 0 || busy > 0)
        {
            throw new ViperException(ViperErrorKind.NotResponding,
                "The mouse isn't answering. It may be asleep (move it to wake it), switched off, or its battery is flat.");
        }
        throw new ViperException(ViperErrorKind.InvalidReply,
            $"The mouse receiver gave an unexpected reply ({lastProblem ?? "unknown"}). Close Razer Synapse and other mouse tools, then try again.");
    }

    internal static bool Matches(ReadOnlySpan<byte> request, ReadOnlySpan<byte> reply, bool allowLongerReply) =>
        reply.Length == RazerReport.Length &&
        reply[0] == 0x00 &&
        reply[RazerReport.TransactionOffset] == request[RazerReport.TransactionOffset] &&
        (allowLongerReply || (reply[3] == request[3] && reply[4] == request[4])) &&
        reply[RazerReport.CommandClassOffset] == request[RazerReport.CommandClassOffset] &&
        reply[RazerReport.CommandIdOffset] == request[RazerReport.CommandIdOffset] &&
        RazerReport.HasValidChecksum(reply);
}
