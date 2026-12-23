using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace DeskHub.Core.Diagnostics;

/// <summary>
/// Privacy-preserving log redaction for DeskHub diagnostic reports: replaces MAC addresses and
/// Bluetooth device IDs with per-install salted correlatable hashes, masks Windows user profile paths,
/// replaces user-chosen device names with safe model names, and optionally strips raw hex frames.
/// </summary>
public static partial class LogRedactor
{
    /// <summary>Computes a stable 6-hex-character salted hash tag (e.g. <c>mac#a4f21c</c>) for a Bluetooth address.</summary>
    public static string ShortDeviceHash(ulong bluetoothAddress, string salt, string prefix = "mac") =>
        ComputeSaltedTag($"{bluetoothAddress:X12}", salt, prefix);

    /// <summary>Replaces <c>bt:AABBCCDDEEFF</c> device IDs with a salted correlatable tag (<c>bt#a4f21c</c>).</summary>
    public static string SanitizeDeviceId(string? deviceId, string salt)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            return string.Empty;
        }
        var m = CompactBtIdRegex().Match(deviceId);
        if (m.Success)
        {
            return ComputeSaltedTag(m.Groups[1].Value.ToUpperInvariant(), salt, "bt");
        }
        return deviceId;
    }

    /// <summary>Redacts sensitive personal details from raw diagnostic log text.</summary>
    public static string RedactLogText(
        string? rawLog,
        string salt,
        IReadOnlyList<(string CustomName, string SafeModelName)>? customNames = null,
        bool includeRawProtocolFrames = false)
    {
        if (string.IsNullOrEmpty(rawLog))
        {
            return string.Empty;
        }

        var text = rawLog;

        // 1. Ensure the salt itself never leaks into output.
        if (!string.IsNullOrEmpty(salt))
        {
            text = text.Replace(salt, "[SALT]", StringComparison.OrdinalIgnoreCase);
        }

        // 2. Replace colon/dash-separated MAC addresses (AA:BB:CC:DD:EE:FF) with salted correlatable tags.
        text = MacAddressRegex().Replace(text, m =>
        {
            var normalized = m.Value.Replace(":", string.Empty, StringComparison.Ordinal)
                                    .Replace("-", string.Empty, StringComparison.Ordinal)
                                    .ToUpperInvariant();
            return ComputeSaltedTag(normalized, salt, "mac");
        });

        // 3. Replace compact Bluetooth device IDs (bt:AABBCCDDEEFF) with salted correlatable tags.
        text = CompactBtIdRegex().Replace(text, m =>
            ComputeSaltedTag(m.Groups[1].Value.ToUpperInvariant(), salt, "bt"));

        // 4. Redact Windows user profile paths (e.g. C:\Users\Ahmet\... -> C:\Users\[USER]\...).
        text = RedactUserPaths(text);

        // 5. Replace user-chosen display names (longest first, >= 3 chars, different from safe model name).
        if (customNames is { Count: > 0 })
        {
            foreach (var (custom, safeModel) in customNames
                .Where(p => !string.IsNullOrWhiteSpace(p.CustomName) &&
                            p.CustomName.Trim().Length >= 3 &&
                            !string.Equals(p.CustomName.Trim(), p.SafeModelName.Trim(), StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => p.CustomName.Length))
            {
                text = text.Replace(custom.Trim(), safeModel.Trim(), StringComparison.OrdinalIgnoreCase);
            }
        }

        // 6. Strip raw hex protocol frames unless the user explicitly opted in for an Experimental bug report.
        if (!includeRawProtocolFrames)
        {
            text = PayloadHexRegex().Replace(text, "${prefix}[HEX]");
            text = UnmatchedRxHexRegex().Replace(text, "${prefix}[HEX]");
            text = MsgPreviewHexRegex().Replace(text, "${prefix}[HEX]");
        }

        return text;
    }

    /// <summary>Hides the user name in paths below C:\Users.</summary>
    public static string RedactUserPaths(string text) => WindowsUserPathRegex().Replace(text, "${prefix}[USER]");

    private static string ComputeSaltedTag(string normalizedKey, string salt, string prefix)
    {
        var input = Encoding.UTF8.GetBytes($"{salt}:{normalizedKey}");
        var digest = SHA256.HashData(input);
        var hex6 = Convert.ToHexString(digest.AsSpan(0, 3)).ToLowerInvariant();
        return $"{prefix}#{hex6}";
    }

    [GeneratedRegex(@"\b(?:[0-9A-Fa-f]{2}[:\-]){5}[0-9A-Fa-f]{2}\b")]
    private static partial Regex MacAddressRegex();

    [GeneratedRegex(@"\bbt:([0-9A-Fa-f]{12})\b", RegexOptions.IgnoreCase)]
    private static partial Regex CompactBtIdRegex();

    [GeneratedRegex(@"(?<prefix>[A-Za-z]:[\\/][Uu]sers[\\/])[^\\/\r\n""']+", RegexOptions.None)]
    private static partial Regex WindowsUserPathRegex();

    [GeneratedRegex(@"(?<prefix>payload=)[0-9A-Fa-f]{4,}", RegexOptions.IgnoreCase)]
    private static partial Regex PayloadHexRegex();

    [GeneratedRegex(@"(?<prefix>\(buffering/unmatched\):\s*)[0-9A-Fa-f]{4,}", RegexOptions.IgnoreCase)]
    private static partial Regex UnmatchedRxHexRegex();

    [GeneratedRegex(@"(?<prefix>msg\s+\S+\s+\(\d+B\)\s+)[0-9A-Fa-f]{4,}(?:\.{3})?", RegexOptions.IgnoreCase)]
    private static partial Regex MsgPreviewHexRegex();
}
