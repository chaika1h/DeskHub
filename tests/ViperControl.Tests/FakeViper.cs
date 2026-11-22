using ViperControl.Core;
using ViperControl.Core.Protocol;
using ViperControl.Core.Transport;

namespace ViperControl.Tests;

/// <summary>
/// A simulated Viper V3 HyperSpeed receiver that answers feature reports the way the
/// real firmware is documented to, with knobs for the awkward cases.
/// </summary>
internal sealed class FakeViper : IFeatureChannel
{
    public byte BatteryRaw = 204;           // 80%
    public byte PollingCode = 0x01;         // 1000 Hz
    public int IdleSeconds = 300;
    public byte LowBatteryRaw = 26;         // 10%
    public byte Chemistry = 0x00;
    public bool ChemistryReadSupported = true;
    public int Active = 2;
    public List<(int X, int Y)> Stages = [(400, 400), (800, 800), (1600, 1600)];
    public byte StageNumberBase = 0x01;

    /// <summary>Reply with status 0x04 (mouse not answering) to everything.</summary>
    public bool Asleep;
    /// <summary>Stale handle: sending works but every read fails (as after PC sleep).</summary>
    public bool ReadsFail;
    /// <summary>Number of upcoming reads answered with status 0x01 (busy) first.</summary>
    public int BusyReadsRemaining;
    /// <summary>Number of upcoming GetFeature calls that return a stale reply with the wrong transaction.</summary>
    public int StaleRepliesRemaining;
    /// <summary>When set, the mouse silently ignores writes of this command id.</summary>
    public byte? IgnoreWritesOf;

    public readonly List<byte[]> Requests = [];
    private byte[]? _pending;

    public void SetFeature(byte[] report)
    {
        Assert.Equal(RazerReport.Length, report.Length);
        Assert.Equal(0, report[0]);
        Assert.Equal(RazerReport.Checksum(report), report[RazerReport.ChecksumOffset]);
        Requests.Add((byte[])report.Clone());
        _pending = Answer((byte[])report.Clone());
    }

    public void GetFeature(byte[] report)
    {
        if (ReadsFail)
        {
            throw new IOException("The device is not connected.");
        }
        Assert.NotNull(_pending);
        if (StaleRepliesRemaining > 0)
        {
            StaleRepliesRemaining--;
            var stale = (byte[])_pending!.Clone();
            stale[RazerReport.TransactionOffset] ^= 0x10;
            stale[RazerReport.ChecksumOffset] = RazerReport.Checksum(stale);
            stale.CopyTo(report, 0);
            return;
        }
        _pending!.CopyTo(report, 0);
    }

    private byte[] Answer(byte[] request)
    {
        var reply = request;
        var cls = request[RazerReport.CommandClassOffset];
        var id = request[RazerReport.CommandIdOffset];
        var args = reply.AsSpan(RazerReport.ArgumentsOffset, RazerReport.MaxArguments);
        var input = request.AsSpan(RazerReport.ArgumentsOffset, RazerReport.MaxArguments).ToArray();

        byte status = RazerReport.StatusSuccess;
        if (Asleep)
        {
            status = RazerReport.StatusNoResponse;
        }
        else if ((id & 0x80) != 0 && BusyReadsRemaining > 0)
        {
            BusyReadsRemaining--;
            status = RazerReport.StatusBusy;
        }
        else if (IgnoreWritesOf == id)
        {
            // pretend it worked, change nothing
        }
        else
        {
            switch ((cls, id))
            {
                case (0x07, 0x80):
                    args[0] = 0;
                    args[1] = BatteryRaw;
                    break;
                case (0x00, 0x85):
                    args[0] = PollingCode;
                    break;
                case (0x00, 0x05):
                    PollingCode = input[0];
                    break;
                case (0x04, 0x85):
                    var (x, y) = Stages[Active - 1];
                    args[0] = 0;
                    args[1] = (byte)(x >> 8); args[2] = (byte)x;
                    args[3] = (byte)(y >> 8); args[4] = (byte)y;
                    break;
                case (0x04, 0x86):
                    args.Clear();
                    args[0] = 0x01;
                    args[1] = (byte)Active;
                    args[2] = (byte)Stages.Count;
                    for (var i = 0; i < Stages.Count; i++)
                    {
                        var o = 3 + (7 * i);
                        args[o] = (byte)(StageNumberBase + i);
                        args[o + 1] = (byte)(Stages[i].X >> 8); args[o + 2] = (byte)Stages[i].X;
                        args[o + 3] = (byte)(Stages[i].Y >> 8); args[o + 4] = (byte)Stages[i].Y;
                    }
                    reply[RazerReport.DataSizeOffset] = 38; // answers the 0x50 request with 38 bytes
                    break;
                case (0x04, 0x06):
                    Assert.Equal(3 + (7 * input[2]), request[RazerReport.DataSizeOffset]);
                    Assert.Equal(0x01, input[0]);
                    Active = input[1];
                    Stages = [];
                    for (var i = 0; i < input[2]; i++)
                    {
                        var o = 3 + (7 * i);
                        Assert.Equal(i, input[o]);
                        Stages.Add(((input[o + 1] << 8) | input[o + 2], (input[o + 3] << 8) | input[o + 4]));
                    }
                    break;
                case (0x07, 0x83):
                    args[0] = (byte)(IdleSeconds >> 8);
                    args[1] = (byte)IdleSeconds;
                    break;
                case (0x07, 0x03):
                    IdleSeconds = (input[0] << 8) | input[1];
                    break;
                case (0x07, 0x81):
                    args[0] = LowBatteryRaw;
                    break;
                case (0x07, 0x01):
                    LowBatteryRaw = input[0];
                    break;
                case (0x07, 0x94):
                    if (ChemistryReadSupported) args[0] = Chemistry;
                    else status = RazerReport.StatusNotSupported;
                    break;
                case (0x07, 0x14):
                    Chemistry = input[0];
                    break;
                default:
                    status = RazerReport.StatusNotSupported;
                    break;
            }
        }

        reply[RazerReport.StatusOffset] = status;
        reply[RazerReport.ChecksumOffset] = RazerReport.Checksum(reply);
        return reply;
    }

    public void Dispose()
    {
    }

    public static ViperMouse CreateMouse(FakeViper device) => new(() => device, sleep: _ => { });
}
