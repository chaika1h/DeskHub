using DeskHub.Core.Diagnostics;

namespace DeskHub.Tests;

public class LogRedactorTests
{
    private const string TestSalt = "9f4c2a1b8e7d6053";

    [Fact]
    public void Replaces_macs_and_bt_ids_with_salted_correlatable_hashes_and_never_leaks_salt()
    {
        var raw =
            $"2026-12-01 12:00:00 Galaxy Buds 2: connecting RFCOMM to Ahmet's Buds (AA:BB:CC:DD:EE:FF)\n" +
            $"2026-12-01 12:00:01 Added device: Ahmet's Buds (SamsungBuds, id=bt:AABBCCDDEEFF)\n" +
            $"2026-12-01 12:00:02 Second pair: 11-22-33-44-55-66\n" +
            $"2026-12-01 12:00:03 Accidental salt leak {TestSalt}\n";

        var redacted = LogRedactor.RedactLogText(
            raw,
            TestSalt,
            [("Ahmet's Buds", "Galaxy Buds 2")],
            includeRawProtocolFrames: false);

        var expectedMac1 = LogRedactor.ShortDeviceHash(0xAABBCCDDEEFF, TestSalt, "mac");
        var expectedBt1 = LogRedactor.SanitizeDeviceId("bt:AABBCCDDEEFF", TestSalt);
        var expectedMac2 = LogRedactor.ShortDeviceHash(0x112233445566, TestSalt, "mac");

        Assert.DoesNotContain("AA:BB:CC:DD:EE:FF", redacted, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AABBCCDDEEFF", redacted, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("11-22-33-44-55-66", redacted, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Ahmet's Buds", redacted, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(TestSalt, redacted, StringComparison.OrdinalIgnoreCase);

        Assert.Contains(expectedMac1, redacted);
        Assert.Contains(expectedBt1, redacted);
        Assert.Contains(expectedMac2, redacted);
        Assert.NotEqual(expectedMac1, expectedMac2);
        Assert.Contains("Galaxy Buds 2", redacted);
    }

    [Fact]
    public void Different_install_salts_produce_different_hashes_for_same_mac()
    {
        var h1 = LogRedactor.ShortDeviceHash(0xAABBCCDDEEFF, "salt-install-1");
        var h2 = LogRedactor.ShortDeviceHash(0xAABBCCDDEEFF, "salt-install-2");
        Assert.NotEqual(h1, h2);
        Assert.StartsWith("mac#", h1);
    }

    [Fact]
    public void Redacts_windows_user_profile_paths()
    {
        var raw = @"Failed reading C:\Users\Ahmet\AppData\Local\DeskHub\settings.json and D:/Users/JaneDoe/Games/cs2.exe";
        var redacted = LogRedactor.RedactLogText(raw, TestSalt);

        Assert.DoesNotContain("Ahmet", redacted);
        Assert.DoesNotContain("JaneDoe", redacted);
        Assert.Contains(@"C:\Users\[USER]\AppData\Local\DeskHub\settings.json", redacted);
        Assert.Contains(@"D:/Users/[USER]/Games/cs2.exe", redacted);
    }

    [Fact]
    public void Strips_raw_protocol_hex_frames_by_default_and_preserves_when_opted_in()
    {
        var raw =
            "CMF push 0x4001 payload=0102030405060708AABB\n" +
            "Galaxy Buds 2: rx 16B (buffering/unmatched): FD08006101020304\n" +
            "Galaxy Buds 2: msg ExtendedStatusUpdated (54B) 0A1B2C3D4E5F...\n";

        var stripped = LogRedactor.RedactLogText(raw, TestSalt, includeRawProtocolFrames: false);
        Assert.DoesNotContain("0102030405060708AABB", stripped);
        Assert.DoesNotContain("FD08006101020304", stripped);
        Assert.DoesNotContain("0A1B2C3D4E5F", stripped);
        Assert.Contains("payload=[HEX]", stripped);
        Assert.Contains("(buffering/unmatched): [HEX]", stripped);
        Assert.Contains("msg ExtendedStatusUpdated (54B) [HEX]", stripped);

        var kept = LogRedactor.RedactLogText(raw, TestSalt, includeRawProtocolFrames: true);
        Assert.Contains("0102030405060708AABB", kept);
        Assert.Contains("FD08006101020304", kept);
        Assert.Contains("0A1B2C3D4E5F", kept);
    }
}
