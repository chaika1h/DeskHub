namespace ViperControl.Core.Transport;

/// <summary>A HID collection that accepts 91-byte feature reports.</summary>
public interface IFeatureChannel : IDisposable
{
    /// <summary>Sends a feature report. Throws <see cref="IOException"/> when Windows refuses.</summary>
    void SetFeature(byte[] report);

    /// <summary>Reads a feature report into <paramref name="report"/> (byte 0 = report id on entry).</summary>
    void GetFeature(byte[] report);
}
