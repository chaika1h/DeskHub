using DeskHub.Core.Devices;
using DeskHub.Core.Logitech;
using DeskHub.Core.Soundcore;

namespace DeskHub.Tests;

/// <summary>
/// Every artwork key a catalog names must ship as a PNG under src/DeskHub/Assets/Devices; a key with
/// no file would fail to load on every render instead of showing the vector icon.
/// </summary>
public class BuiltInArtTests
{
    private static string DevicesAssetDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "DeskHub", "Assets", "Devices");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }
        throw new DirectoryNotFoundException("src/DeskHub/Assets/Devices was not found above the test output folder.");
    }

    private static IEnumerable<string?> CatalogArtKeys()
    {
        foreach (var mouse in DeviceCatalog.RazerMice) yield return mouse.BuiltInArtKey;
        yield return DeviceCatalog.FindRazerByModelIdOrPid(null, 0x1234).BuiltInArtKey;

        foreach (var audio in DeviceCatalog.NothingAudioModels) yield return audio.BuiltInArtKey;

        foreach (var buds in DeviceCatalog.SamsungBudsModels.Append(DeviceCatalog.GenericSamsungBuds))
        {
            yield return buds.BuiltInArtKey;
            yield return buds.LeftArtKey;
            yield return buds.RightArtKey;
        }

        foreach (var mouse in LogitechModels.Models) yield return mouse.BuiltInArtKey;

        foreach (var soundcore in SoundcoreModels.All.Append(SoundcoreModels.GenericFallback)) yield return soundcore.ArtKey;
    }

    [Fact]
    public void Every_catalog_art_key_ships_as_a_png()
    {
        var dir = DevicesAssetDir();
        var missing = CatalogArtKeys()
            .OfType<string>()
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .Distinct(StringComparer.Ordinal)
            .Where(key => !File.Exists(Path.Combine(dir, key + ".png")))
            .ToList();

        Assert.True(missing.Count == 0, $"Catalog art keys with no PNG in {dir}: {string.Join(", ", missing)}");
    }

    [Fact]
    public void Razer_mice_have_no_bundled_art_so_the_vector_icon_shows_until_the_official_render_is_cached()
    {
        Assert.All(DeviceCatalog.RazerMice, mouse => Assert.Null(mouse.BuiltInArtKey));
        Assert.Null(DeviceCatalog.FindRazerByModelIdOrPid(null, 0x1234).BuiltInArtKey);
    }
}
