using System.IO;
using System.Runtime.InteropServices;

using DeskHub.Core.Razer;

namespace DeskHub.Native;

/// <summary>
/// Listens on the receiver's private Razer event collections (generic-desktop usage
/// 0x0000/0x0080, or a vendor page). The mouse reports special-button events there,
/// which is how the DPI button can be noticed without polling.
/// Reports arrive on a background thread.
/// </summary>
internal sealed class HidEventListener : IDisposable
{
    private const int LoggedReportLimit = 40;
    private const int FloodLimit = 30;

    private readonly ushort _productId;
    private readonly object _gate = new();
    private readonly List<FileStream> _streams = [];
    private CancellationTokenSource? _cts;
    private int _loggedReports;
    private bool _disposed;

    public HidEventListener(ushort productId = ViperCommands.ProductId) => _productId = productId;

    /// <summary>Raised on a background thread with the raw input report (byte 0 = report id).</summary>
    public event Action<byte[]>? ReportReceived;

    public static string LogPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskHub", "events.log");

    /// <summary>Number of collections currently being read.</summary>
    public int OpenCount
    {
        get
        {
            lock (_gate)
            {
                return _streams.Count;
            }
        }
    }

    /// <summary>Closes any open collections and opens the receiver's event collections again.</summary>
    public void Restart()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            StopLocked();
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            Task.Run(() => OpenAll(token), token);
        }
    }

    private void OpenAll(CancellationToken token)
    {
        var vidPid = $"vid_{ViperCommands.VendorId:x4}&pid_{_productId:x4}";
        var opened = new List<string>();
        try
        {
            foreach (var path in HidDevice.EnumerateHidPaths())
            {
                if (token.IsCancellationRequested)
                {
                    return;
                }
                if (!path.Contains(vidPid, StringComparison.OrdinalIgnoreCase) ||
                    !HidDevice.TryGetCaps(path, out var caps) ||
                    caps.InputReportByteLength == 0 ||
                    !IsEventCollection(caps))
                {
                    continue;
                }

                var handle = NativeMethods.CreateFile(
                    path, NativeMethods.GENERIC_READ, NativeMethods.FILE_SHARE_READ | NativeMethods.FILE_SHARE_WRITE,
                    IntPtr.Zero, NativeMethods.OPEN_EXISTING, NativeMethods.FILE_FLAG_OVERLAPPED, IntPtr.Zero);
                if (handle.IsInvalid)
                {
                    Log($"could not open {Describe(path)} (usage {caps.UsagePage:X4}:{caps.Usage:X4}): error {Marshal.GetLastWin32Error()}");
                    handle.Dispose();
                    continue;
                }

                var stream = new FileStream(handle, FileAccess.Read, caps.InputReportByteLength, isAsync: true);
                lock (_gate)
                {
                    if (token.IsCancellationRequested)
                    {
                        stream.Dispose();
                        return;
                    }
                    _streams.Add(stream);
                }
                opened.Add($"{Describe(path)} usage {caps.UsagePage:X4}:{caps.Usage:X4} input {caps.InputReportByteLength}");
                _ = ReadLoopAsync(stream, caps.InputReportByteLength, token);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException)
        {
            Log("scan failed: " + ex.Message);
        }

        Log(opened.Count == 0
            ? "no event collections found (is the receiver plugged in?)"
            : "listening on " + string.Join("; ", opened));
    }

    private static bool IsEventCollection(NativeMethods.HIDP_CAPS caps) =>
        (caps.UsagePage == 0x0001 && caps.Usage is 0x0000 or 0x0080) || caps.UsagePage >= 0xFF00;

    private async Task ReadLoopAsync(FileStream stream, int length, CancellationToken token)
    {
        var buffer = new byte[length];
        // Button events are rare. A collection that streams reports (e.g. on every
        // movement) would make us query the mouse constantly and drain the battery,
        // so stop forwarding from one that floods.
        var windowStart = DateTime.UtcNow;
        var inWindow = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                var report = buffer.AsSpan(0, read).ToArray();
                if (Interlocked.Increment(ref _loggedReports) <= LoggedReportLimit)
                {
                    Log("report " + Convert.ToHexString(report));
                }

                var now = DateTime.UtcNow;
                if (now - windowStart > TimeSpan.FromSeconds(2))
                {
                    windowStart = now;
                    inWindow = 0;
                }
                if (++inWindow > FloodLimit)
                {
                    Log($"collection sends more than {FloodLimit} reports in 2 s; ignoring it");
                    break;
                }

                ReportReceived?.Invoke(report);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException)
        {
            // Receiver unplugged or listener restarted.
        }
    }

    private static string Describe(string path)
    {
        // Keep only the interface part, e.g. "vid_1532&pid_00b8&mi_02&col02".
        var parts = path.Split('#');
        return parts.Length > 1 ? parts[1] : "device";
    }

    private static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            var info = new FileInfo(LogPath);
            if (info.Exists && info.Length > 256 * 1024)
            {
                info.Delete();
            }
            File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private void StopLocked()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        foreach (var stream in _streams)
        {
            stream.Dispose();
        }
        _streams.Clear();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            StopLocked();
        }
    }
}
