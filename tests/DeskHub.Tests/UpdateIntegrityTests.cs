using System.Security.Cryptography;
using DeskHub.Core.Updates;

namespace DeskHub.Tests;

public class UpdateIntegrityTests
{
    private const string SampleHash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public void Parses_standard_two_space_sha256sums_manifest()
    {
        var manifest = $"{SampleHash}  DeskHub-win-x64.exe\n";
        Assert.True(UpdateIntegrity.TryParseExpectedSha256(manifest, "DeskHub-win-x64.exe", out var parsed));
        Assert.Equal(SampleHash, parsed);
    }

    [Fact]
    public void Parses_asterisk_binary_mode_bom_and_multi_file_manifest()
    {
        var manifest = "\uFEFF" +
                       "# DeskHub checksums\r\n" +
                       "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  other.zip\r\n" +
                       $"{SampleHash.ToUpperInvariant()} *./DeskHub-win-x64.exe\r\n";

        Assert.True(UpdateIntegrity.TryParseExpectedSha256(manifest, "DeskHub-win-x64.exe", out var parsed));
        Assert.Equal(SampleHash, parsed);
    }

    [Fact]
    public void Rejects_missing_target_or_malformed_hashes()
    {
        Assert.False(UpdateIntegrity.TryParseExpectedSha256("", "DeskHub-win-x64.exe", out _));
        Assert.False(UpdateIntegrity.TryParseExpectedSha256($"{SampleHash}  OtherApp.exe", "DeskHub-win-x64.exe", out _));
        Assert.False(UpdateIntegrity.TryParseExpectedSha256("1234  DeskHub-win-x64.exe", "DeskHub-win-x64.exe", out _));
        Assert.False(UpdateIntegrity.TryParseExpectedSha256(new string('z', 64) + "  DeskHub-win-x64.exe", "DeskHub-win-x64.exe", out _));
    }

    [Fact]
    public void Verifies_computed_sha256_bytes_in_constant_time()
    {
        var payload = "DeskHub binary payload"u8.ToArray();
        var digest = SHA256.HashData(payload);
        var hex = Convert.ToHexString(digest).ToLowerInvariant();

        Assert.True(UpdateIntegrity.VerifySha256(digest, hex));
        Assert.True(UpdateIntegrity.VerifySha256(digest, hex.ToUpperInvariant()));

        var tampered = (byte[])digest.Clone();
        tampered[0] ^= 0x01;
        Assert.False(UpdateIntegrity.VerifySha256(tampered, hex));
        Assert.False(UpdateIntegrity.VerifySha256(digest[..16], hex));
    }
}
