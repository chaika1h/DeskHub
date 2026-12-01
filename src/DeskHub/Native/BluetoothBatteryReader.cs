using System.Runtime.InteropServices;
using System.Text;

namespace DeskHub.Native;

/// <summary>
/// Reads standard Windows 10/11 Bluetooth battery percentages (HFP + BLE/GATT) directly
/// from PnP device properties via SetupAPI — zero NuGet packages and zero extra radios/scans.
/// </summary>
internal static class BluetoothBatteryReader
{
    // DEVPKEY_Bluetooth_Battery = {104EA319-6EE2-4701-BD47-8DDBF425BBE5}, 2 (BYTE 0..100)
    private static readonly NativeMethods.DEVPROPKEY DevPKeyBluetoothBattery = new()
    {
        fmtid = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"),
        pid = 2,
    };

    // DEVPKEY_Bluetooth_DeviceAddress = {2BD67D8B-8BEB-48D5-87E0-6CDA3428040A}, 1 (STRING, 12 hex digits)
    private static readonly NativeMethods.DEVPROPKEY DevPKeyBluetoothAddress = new()
    {
        fmtid = new Guid("2BD67D8B-8BEB-48D5-87E0-6CDA3428040A"),
        pid = 1,
    };

    // DEVPKEY_Device_InstanceId = {78C34FC8-104A-4ACA-9EA4-524D52996E57}, 256 (STRING fallback)
    private static readonly NativeMethods.DEVPROPKEY DevPKeyInstanceId = new()
    {
        fmtid = new Guid("78C34FC8-104A-4ACA-9EA4-524D52996E57"),
        pid = 256,
    };

    private const uint DevPropTypeByte = 0x00000003;

    /// <summary>
    /// Returns the OS-reported battery percentage (0–100) for the Bluetooth device with
    /// <paramref name="bluetoothAddress"/>, or null if Windows does not report one.
    /// </summary>
    public static int? TryReadBattery(ulong bluetoothAddress)
    {
        if (bluetoothAddress == 0)
        {
            return null;
        }

        var macHex = bluetoothAddress.ToString("X12");
        var set = NativeMethods.SetupDiGetClassDevsAll(
            IntPtr.Zero, null, IntPtr.Zero,
            NativeMethods.DIGCF_PRESENT | NativeMethods.DIGCF_ALLCLASSES);
        if (set == NativeMethods.InvalidHandleValue)
        {
            return null;
        }

        try
        {
            var buf = new byte[512];
            var devInfo = new NativeMethods.SP_DEVINFO_DATA
            {
                cbSize = (uint)Marshal.SizeOf<NativeMethods.SP_DEVINFO_DATA>(),
            };

            for (uint i = 0; NativeMethods.SetupDiEnumDeviceInfo(set, i, ref devInfo); i++)
            {
                // Fast-path filter: only inspect devices that actually expose DEVPKEY_Bluetooth_Battery.
                var batKey = DevPKeyBluetoothBattery;
                if (!NativeMethods.SetupDiGetDeviceProperty(
                        set, ref devInfo, ref batKey, out var batType, buf, 4, out var batSize, 0) ||
                    batType != DevPropTypeByte || batSize < 1)
                {
                    continue;
                }

                var percent = (int)buf[0];
                if (percent > 100)
                {
                    continue;
                }

                // Match against DEVPKEY_Bluetooth_DeviceAddress or Device Instance ID.
                if (PropertyMatchesMac(set, ref devInfo, DevPKeyBluetoothAddress, macHex, buf) ||
                    PropertyMatchesMac(set, ref devInfo, DevPKeyInstanceId, macHex, buf))
                {
                    return percent;
                }
            }
        }
        finally
        {
            NativeMethods.SetupDiDestroyDeviceInfoList(set);
        }

        return null;
    }

    private static bool PropertyMatchesMac(
        IntPtr set,
        ref NativeMethods.SP_DEVINFO_DATA devInfo,
        NativeMethods.DEVPROPKEY key,
        string macHex,
        byte[] buf)
    {
        if (!NativeMethods.SetupDiGetDeviceProperty(
                set, ref devInfo, ref key, out _, buf, (uint)buf.Length, out var size, 0) ||
            size < 2)
        {
            return false;
        }

        var text = Encoding.Unicode.GetString(buf, 0, (int)Math.Min(size, (uint)buf.Length)).TrimEnd('\0');
        return text.Contains(macHex, StringComparison.OrdinalIgnoreCase);
    }
}
