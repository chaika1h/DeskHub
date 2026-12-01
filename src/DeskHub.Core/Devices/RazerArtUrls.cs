using System.Globalization;
using System.Text.Json;

namespace DeskHub.Core.Devices;

/// <summary>
/// Pure URL &amp; manifest helpers for fetching official transparent Razer Synapse product
/// renders on demand (mirroring OpenSynapse's CDN resolution without bundling external PNGs).
/// </summary>
public static class RazerArtUrls
{
    public const string SynapseUiRoot = "https://apps.razer.com/synapse/products/";
    public const string LegacyCoverRoot = "https://app-assets.razer.com/files/synapse/devices/";

    private static readonly IReadOnlyDictionary<ushort, ushort> WirelessToCanonicalPid =
        new Dictionary<ushort, ushort>
        {
            [0x005A] = 0x0059,
            [0x006F] = 0x0070,
            [0x0072] = 0x0073,
            [0x0077] = 0x0080,
            [0x007B] = 0x007A,
            [0x007D] = 0x007C,
            [0x0088] = 0x0086, // Basilisk Ultimate
            [0x0089] = 0x00B9, // Basilisk V3 X HyperSpeed
            [0x0090] = 0x008F, // Naga Pro dongle
            [0x0092] = 0x008F, // Naga Pro BT
            [0x0095] = 0x0094, // Orochi V2
            [0x009F] = 0x009E,
            [0x00A6] = 0x00A5, // Viper V2 Pro
            [0x00A8] = 0x00A7, // Naga V2 Pro dongle
            [0x00A9] = 0x00A7, // Naga V2 Pro BT
            [0x00AB] = 0x00AA, // Basilisk V3 Pro
            [0x00B0] = 0x00AF, // Cobra Pro
            [0x00B5] = 0x00B4, // Naga V2 HyperSpeed BT
            [0x00B7] = 0x00B6, // DeathAdder V3 Pro
            [0x00BF] = 0x00BE,
            [0x00C1] = 0x00C0, // Viper V3 Pro
            [0x00C3] = 0x00C2,
            [0x00C5] = 0x00C4, // DeathAdder V3 HyperSpeed
            [0x00C8] = 0x00C7,
            [0x00CD] = 0x00CC, // Basilisk V3 Pro 35K
            [0x00D1] = 0x00D0,
            [0x00D4] = 0x00D3,
            [0x00D7] = 0x00D6,
            [0x00DB] = 0x00DA,
            [0x00DF] = 0x00DE, // Viper V3 Pro (alt)
            [0x00E3] = 0x00E2, // Basilisk V4 Pro
            [0x00E4] = 0x00E2,
            [0x00E6] = 0x00E5, // Viper V4 Pro
            [0x00E8] = 0x00E7, // Naga V3 Pro
            [0x00E9] = 0x00E7,
            [0x00EA] = 0x00EB, // Basilisk V4 HyperSpeed
            [0x00EC] = 0x00EB,
        };

    /// <summary>Maps wireless receiver / BT PIDs to the canonical Razer PID owning the product page.</summary>
    public static ushort CanonicalPid(ushort productId) =>
        WirelessToCanonicalPid.TryGetValue(productId, out var canonical) ? canonical : productId;

    /// <summary>Synapse product UI page ID (decimal PID, with known Razer page overrides).</summary>
    public static ushort UiPageId(ushort productId)
    {
        var canonical = CanonicalPid(productId);
        return canonical is 0x00E5 or 0x00E6 ? (ushort)229 : canonical;
    }

    public static string? BuildManifestUrl(ushort productId)
    {
        if (productId == 0)
        {
            return null;
        }
        var pageId = UiPageId(productId);
        return string.Create(CultureInfo.InvariantCulture, $"{SynapseUiRoot}{pageId}/ui/asset-manifest.json");
    }

    /// <summary>
    /// Parses <c>asset-manifest.json</c> and returns full URLs for high-res <c>prd-3x</c> PNG/WebP
    /// product renders (PNG first for universal WPF compatibility, skipping AVIF).
    /// </summary>
    public static IReadOnlyList<string> ParseManifestPrd3xUrls(string manifestJson, ushort productId)
    {
        if (productId == 0 || string.IsNullOrWhiteSpace(manifestJson))
        {
            return [];
        }

        var pageId = UiPageId(productId);
        var uiBase = new Uri(string.Create(CultureInfo.InvariantCulture, $"{SynapseUiRoot}{pageId}/ui/"));
        var pngs = new List<string>();
        var webps = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var doc = JsonDocument.Parse(manifestJson.TrimStart('\uFEFF'));
            if (!doc.RootElement.TryGetProperty("files", out var files) ||
                files.ValueKind != JsonValueKind.Object)
            {
                return [];
            }

            foreach (var prop in files.EnumerateObject())
            {
                var name = prop.Name;
                if (!name.StartsWith("static/media/prd-3x", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var isPng = name.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
                var isWebp = name.EndsWith(".webp", StringComparison.OrdinalIgnoreCase);
                if (!isPng && !isWebp)
                {
                    continue;
                }

                var rawValue = prop.Value.ValueKind switch
                {
                    JsonValueKind.String => prop.Value.GetString(),
                    JsonValueKind.Array => FirstString(prop.Value),
                    _ => null,
                };
                if (string.IsNullOrWhiteSpace(rawValue))
                {
                    continue;
                }

                var trimmed = rawValue.Trim();
                if (trimmed.StartsWith("./", StringComparison.Ordinal))
                {
                    trimmed = trimmed[2..];
                }
                else if (trimmed.StartsWith("/", StringComparison.Ordinal))
                {
                    trimmed = trimmed[1..];
                }

                if (!Uri.TryCreate(uiBase, trimmed, out var resolved))
                {
                    continue;
                }

                var url = resolved.AbsoluteUri;
                if (!seen.Add(url))
                {
                    continue;
                }

                if (isPng)
                {
                    pngs.Add(url);
                }
                else
                {
                    webps.Add(url);
                }
            }
        }
        catch (JsonException)
        {
            return [];
        }

        pngs.AddRange(webps);
        return pngs;
    }

    /// <summary>
    /// Returns Synapse 4 dashboard PNG and legacy cover PNG fallback URLs for a Razer USB PID.
    /// Checks both the canonical PID and raw PID if they differ.
    /// </summary>
    public static IReadOnlyList<string> BuildFallbackImageUrls(ushort productId)
    {
        if (productId == 0)
        {
            return [];
        }

        var ids = new List<ushort> { CanonicalPid(productId) };
        if (ids[0] != productId)
        {
            ids.Add(productId);
        }

        var urls = new List<string>(ids.Count * 3);
        foreach (var id in ids)
        {
            urls.Add(string.Create(CultureInfo.InvariantCulture,
                $"{SynapseUiRoot}{id}/ui/{id}_0/PluginImages/{id}_0_0_dashboard1x.png"));
            urls.Add(string.Create(CultureInfo.InvariantCulture,
                $"{SynapseUiRoot}{id}/ui/{id}_0/PluginImages/{id}_0_1_dashboard1x.png"));
            urls.Add(string.Create(CultureInfo.InvariantCulture,
                $"{LegacyCoverRoot}{id}/cover.png"));
        }

        return urls;
    }

    private static string? FirstString(JsonElement array)
    {
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var s = item.GetString();
                if (!string.IsNullOrWhiteSpace(s))
                {
                    return s;
                }
            }
        }
        return null;
    }
}
