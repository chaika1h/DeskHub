using System.IO;
using System.Runtime.InteropServices;

namespace DeskHub.Native;

/// <summary>A Bluetooth Classic device paired in Windows Settings.</summary>
internal sealed record PairedBluetoothDevice(
    ulong Address,
    string AddressString,
    string Name,
    bool Connected,
    IReadOnlyList<Guid> Services);

/// <summary>
/// Pure Win32 Bluetooth Classic discovery, SDP-resolved RFCOMM socket transport, and
/// ACL disconnect — no NuGet packages, no WinRT projections, minimal memory footprint.
/// </summary>
internal static class BluetoothRfcomm
{
    private static readonly object WsaGate = new();
    private static bool _wsaInitialized;

    public static string FormatAddress(ulong address)
    {
        return $"{(address >> 40) & 0xFF:X2}:{(address >> 32) & 0xFF:X2}:{(address >> 24) & 0xFF:X2}:" +
               $"{(address >> 16) & 0xFF:X2}:{(address >> 8) & 0xFF:X2}:{address & 0xFF:X2}";
    }

    /// <summary>
    /// Lists paired/remembered Bluetooth Classic devices and their cached SDP service UUIDs.
    /// Does not perform an active radio inquiry, so it returns quickly without draining batteries.
    /// </summary>
    public static List<PairedBluetoothDevice> EnumeratePairedDevices()
    {
        var results = new List<PairedBluetoothDevice>();

        var search = new NativeMethods.BLUETOOTH_DEVICE_SEARCH_PARAMS
        {
            dwSize = (uint)Marshal.SizeOf<NativeMethods.BLUETOOTH_DEVICE_SEARCH_PARAMS>(),
            fReturnAuthenticated = 1,
            fReturnRemembered = 1,
            fReturnConnected = 1,
            fReturnUnknown = 0,
            fIssueInquiry = 0,
            cTimeoutMultiplier = 0,
            hRadio = IntPtr.Zero,
        };

        var info = new NativeMethods.BLUETOOTH_DEVICE_INFO
        {
            dwSize = (uint)Marshal.SizeOf<NativeMethods.BLUETOOTH_DEVICE_INFO>(),
            szName = string.Empty,
        };

        var findHandle = NativeMethods.BluetoothFindFirstDevice(ref search, ref info);
        if (findHandle == IntPtr.Zero)
        {
            return results;
        }

        try
        {
            do
            {
                var services = ReadInstalledServices(ref info);
                results.Add(new PairedBluetoothDevice(
                    Address: info.Address,
                    AddressString: FormatAddress(info.Address),
                    Name: (info.szName ?? string.Empty).Trim(),
                    Connected: info.fConnected != 0,
                    Services: services));
            }
            while (NativeMethods.BluetoothFindNextDevice(findHandle, ref info));
        }
        finally
        {
            NativeMethods.BluetoothFindDeviceClose(findHandle);
        }

        return results;
    }

    private static Guid[] ReadInstalledServices(ref NativeMethods.BLUETOOTH_DEVICE_INFO info)
    {
        uint count = 32;
        var guids = new Guid[count];
        var rc = NativeMethods.BluetoothEnumerateInstalledServices(IntPtr.Zero, ref info, ref count, guids);
        if (rc == 0 && count > 0)
        {
            return count == guids.Length ? guids : guids[..(int)count];
        }
        if (count > guids.Length)
        {
            guids = new Guid[count];
            rc = NativeMethods.BluetoothEnumerateInstalledServices(IntPtr.Zero, ref info, ref count, guids);
            if (rc == 0 && count > 0)
            {
                return guids[..(int)count];
            }
        }
        return [];
    }

    /// <summary>
    /// Opens a Bluetooth RFCOMM connection to <paramref name="serviceUuid"/> on the given device.
    /// Port is left as 0 so Windows resolves the RFCOMM channel automatically over SDP.
    /// </summary>
    public static RfcommConnection Connect(ulong address, Guid serviceUuid, int receiveTimeoutMs = 0)
    {
        EnsureWsaStarted();

        var sock = NativeMethods.socket(NativeMethods.AF_BTH, NativeMethods.SOCK_STREAM, NativeMethods.BTHPROTO_RFCOMM);
        if (sock == NativeMethods.INVALID_SOCKET)
        {
            throw new IOException($"Could not create Bluetooth RFCOMM socket (WSA {NativeMethods.WSAGetLastError()}).");
        }

        try
        {
            if (receiveTimeoutMs > 0)
            {
                var timeout = receiveTimeoutMs;
                NativeMethods.setsockopt(sock, NativeMethods.SOL_SOCKET, NativeMethods.SO_RCVTIMEO, ref timeout, sizeof(int));
            }

            var sendTimeout = 3000;
            NativeMethods.setsockopt(sock, NativeMethods.SOL_SOCKET, NativeMethods.SO_SNDTIMEO, ref sendTimeout, sizeof(int));

            var addr = new NativeMethods.SOCKADDR_BTH
            {
                addressFamily = NativeMethods.AF_BTH,
                btAddr = address,
                serviceClassId = serviceUuid,
                port = 0, // Resolve RFCOMM channel via SDP
            };

            var rc = NativeMethods.connect(sock, ref addr, Marshal.SizeOf<NativeMethods.SOCKADDR_BTH>());
            if (rc != 0)
            {
                var err = NativeMethods.WSAGetLastError();
                throw new IOException($"RFCOMM connect failed for {FormatAddress(address)} (WSA {err}).");
            }

            return new RfcommConnection(sock);
        }
        catch
        {
            NativeMethods.closesocket(sock);
            throw;
        }
    }

    /// <summary>
    /// Cleanly drops the Bluetooth ACL link to a paired device without unpairing it,
    /// freeing the headset so another host (like a phone) can take over.
    /// </summary>
    public static bool TryDisconnectDevice(ulong address)
    {
        var radioParams = new NativeMethods.BLUETOOTH_FIND_RADIO_PARAMS
        {
            dwSize = (uint)Marshal.SizeOf<NativeMethods.BLUETOOTH_FIND_RADIO_PARAMS>(),
        };

        var find = NativeMethods.BluetoothFindFirstRadio(ref radioParams, out var radio);
        if (find == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            if (radio == IntPtr.Zero)
            {
                return false;
            }
            var addr = address;
            return NativeMethods.DeviceIoControl(
                radio, NativeMethods.IOCTL_BTH_DISCONNECT_DEVICE,
                ref addr, sizeof(ulong), IntPtr.Zero, 0, out _, IntPtr.Zero);
        }
        finally
        {
            if (radio != IntPtr.Zero)
            {
                NativeMethods.CloseHandle(radio);
            }
            NativeMethods.BluetoothFindRadioClose(find);
        }
    }

    private static readonly Guid AudioSinkServiceUuid = new("0000110B-0000-1000-8000-00805F9B34FB");
    private static readonly Guid HandsfreeServiceUuid = new("0000111E-0000-1000-8000-00805F9B34FB");

    /// <summary>
    /// Prompts Windows to reconnect a paired Bluetooth audio device by cycling/enabling its
    /// A2DP Audio Sink and Handsfree services (safe, non-destructive, zero WinRT overhead).
    /// </summary>
    public static bool TryConnectDevice(ulong address)
    {
        var radioParams = new NativeMethods.BLUETOOTH_FIND_RADIO_PARAMS
        {
            dwSize = (uint)Marshal.SizeOf<NativeMethods.BLUETOOTH_FIND_RADIO_PARAMS>(),
        };

        var find = NativeMethods.BluetoothFindFirstRadio(ref radioParams, out var radio);
        if (find == IntPtr.Zero)
        {
            return false;
        }

        try
        {
            if (radio == IntPtr.Zero)
            {
                return false;
            }

            var info = new NativeMethods.BLUETOOTH_DEVICE_INFO
            {
                dwSize = (uint)Marshal.SizeOf<NativeMethods.BLUETOOTH_DEVICE_INFO>(),
                Address = address,
                szName = string.Empty,
            };

            var anyOk = false;
            foreach (var guid in new[] { AudioSinkServiceUuid, HandsfreeServiceUuid })
            {
                var service = guid;
                // Disable then enable forces the Windows Bluetooth audio driver to initiate a fresh ACL + A2DP link.
                NativeMethods.BluetoothSetServiceState(radio, ref info, ref service, NativeMethods.BLUETOOTH_SERVICE_DISABLE);
                var rc = NativeMethods.BluetoothSetServiceState(radio, ref info, ref service, NativeMethods.BLUETOOTH_SERVICE_ENABLE);
                if (rc == 0)
                {
                    anyOk = true;
                }
            }

            return anyOk;
        }
        finally
        {
            if (radio != IntPtr.Zero)
            {
                NativeMethods.CloseHandle(radio);
            }
            NativeMethods.BluetoothFindRadioClose(find);
        }
    }

    private static void EnsureWsaStarted()
    {
        if (_wsaInitialized)
        {
            return;
        }
        lock (WsaGate)
        {
            if (_wsaInitialized)
            {
                return;
            }
            var rc = NativeMethods.WSAStartup(0x0202, out _);
            if (rc != 0)
            {
                throw new IOException($"WSAStartup failed ({rc}).");
            }
            _wsaInitialized = true;
        }
    }
}

/// <summary>An open Winsock2 Bluetooth RFCOMM stream.</summary>
internal sealed class RfcommConnection : IDisposable
{
    private readonly object _sendGate = new();
    private nint _socket;

    internal RfcommConnection(nint socket) => _socket = socket;

    public bool IsOpen => _socket != NativeMethods.INVALID_SOCKET;

    public void Send(byte[] data)
    {
        lock (_sendGate)
        {
            var sock = _socket;
            if (sock == NativeMethods.INVALID_SOCKET)
            {
                throw new IOException("RFCOMM socket is closed.");
            }

            var sent = 0;
            while (sent < data.Length)
            {
                var chunk = sent == 0 ? data : data[sent..];
                var n = NativeMethods.send(sock, chunk, chunk.Length, 0);
                if (n <= 0)
                {
                    throw new IOException($"RFCOMM send failed (WSA {NativeMethods.WSAGetLastError()}).");
                }
                sent += n;
            }
        }
    }

    /// <summary>Blocks until bytes arrive, returning 0 on clean EOF or negative on socket close/error.</summary>
    public int Receive(byte[] buffer)
    {
        var sock = _socket;
        if (sock == NativeMethods.INVALID_SOCKET)
        {
            return 0;
        }
        return NativeMethods.recv(sock, buffer, buffer.Length, 0);
    }

    public void Dispose()
    {
        var sock = Interlocked.Exchange(ref _socket, NativeMethods.INVALID_SOCKET);
        if (sock != NativeMethods.INVALID_SOCKET)
        {
            NativeMethods.shutdown(sock, NativeMethods.SD_BOTH);
            NativeMethods.closesocket(sock);
        }
    }
}
