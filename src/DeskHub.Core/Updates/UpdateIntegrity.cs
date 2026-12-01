using System.Security.Cryptography;

namespace DeskHub.Core.Updates;

/// <summary>
/// Pure SHA-256 manifest parsing and constant-time digest verification for DeskHub release updates.
/// </summary>
public static class UpdateIntegrity
{
    public const string ExpectedExeAssetName = "DeskHub-win-x64.exe";
    public const string ChecksumManifestName = "SHA256SUMS.txt";

    /// <summary>
    /// Parses a GNU/PowerShell <c>SHA256SUMS.txt</c> manifest and extracts the expected 64-character
    /// lowercase hex SHA-256 digest for <paramref name="expectedFileName"/>.
    /// Supports both <c>&lt;hash&gt;  &lt;file&gt;</c> and <c>&lt;hash&gt; *&lt;file&gt;</c> lines as well as UTF-8 BOMs.
    /// </summary>
    public static bool TryParseExpectedSha256(string? manifestContent, string expectedFileName, out string hexHash)
    {
        hexHash = string.Empty;
        if (string.IsNullOrWhiteSpace(manifestContent) || string.IsNullOrWhiteSpace(expectedFileName))
        {
            return false;
        }

        var cleanManifest = manifestContent.TrimStart('\uFEFF');
        var lines = cleanManifest.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (line.Length < 66 || line.StartsWith('#'))
            {
                continue;
            }

            // First whitespace separates the 64-char hex digest from the filename.
            var splitIdx = line.IndexOfAny([' ', '\t']);
            if (splitIdx != 64)
            {
                continue;
            }

            var candidateHash = line[..64];
            if (!IsValidHex64(candidateHash))
            {
                continue;
            }

            var filePart = line[64..].Trim();
            if (filePart.StartsWith('*'))
            {
                filePart = filePart[1..].Trim();
            }
            if (filePart.StartsWith("./", StringComparison.Ordinal) || filePart.StartsWith(".\\", StringComparison.Ordinal))
            {
                filePart = filePart[2..];
            }

            if (string.Equals(filePart, expectedFileName, StringComparison.OrdinalIgnoreCase))
            {
                hexHash = candidateHash.ToLowerInvariant();
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Compares computed SHA-256 bytes against an expected 64-character hex digest in constant time.
    /// </summary>
    public static bool VerifySha256(ReadOnlySpan<byte> actualHashBytes, string expectedHexHash)
    {
        if (actualHashBytes.Length != 32 || !IsValidHex64(expectedHexHash))
        {
            return false;
        }

        Span<byte> expectedBytes = stackalloc byte[32];
        if (Convert.FromHexString(expectedHexHash, expectedBytes, out _, out var written) != System.Buffers.OperationStatus.Done ||
            written != 32)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(actualHashBytes, expectedBytes);
    }

    private static bool IsValidHex64(string text)
    {
        if (text.Length != 64)
        {
            return false;
        }
        for (var i = 0; i < 64; i++)
        {
            var c = text[i];
            var ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!ok) return false;
        }
        return true;
    }
}
