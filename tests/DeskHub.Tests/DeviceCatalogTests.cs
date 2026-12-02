using DeskHub.Core.Devices;
using DeskHub.Core.Nothing;
using DeskHub.Core.Samsung;

namespace DeskHub.Tests;

public class DeviceCatalogTests
{
    [Fact]
    public void Classifies_samsung_buds_by_vendor_device_id_even_when_renamed()
    {
        // Custom name "Enes' Ears" with SppNew UUID + Buds 2 Pro model id (326 = 0x0146).
        var result = DeviceCatalog.ClassifyBluetooth("Enes' Ears", [
            BudsConstants.SppNewUuid,
            new Guid("d908aab5-7a90-4cbe-8641-86a553db0146"),
        ]);

        Assert.Equal(DeviceKind.SamsungBuds, result.Kind);
        Assert.Equal("buds2-pro", result.ModelId);
        Assert.Equal("Enes' Ears", result.DefaultName);
        Assert.Equal("buds2_pro_hero", result.BuiltInArtKey);
    }

    [Fact]
    public void Unrecognised_galaxy_buds_fall_back_to_unverified_generic_model_not_buds2()
    {
        // A future/unknown Galaxy Buds model: Samsung SPP UUID, an unknown device id (0x0FFF), and an unknown name.
        var result = DeviceCatalog.ClassifyBluetooth("Galaxy Buds Core (A1B2)", [
            BudsConstants.SppNewUuid,
            new Guid("d908aab5-7a90-4cbe-8641-86a553db0fff"),
        ]);

        Assert.Equal(DeviceKind.SamsungBuds, result.Kind);
        Assert.Equal(DeviceCatalog.GenericSamsungBudsModelId, result.ModelId);
        Assert.NotEqual("buds2", result.ModelId);

        var spec = DeviceCatalog.FindSamsungModel(result.ModelId);
        Assert.False(spec.IsVerified);
        Assert.Equal("Galaxy Buds", spec.DefaultName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("buds-4-ultra")]
    public void Unknown_samsung_model_ids_resolve_to_the_unverified_generic_model(string? modelId)
    {
        var spec = DeviceCatalog.FindSamsungModel(modelId);

        Assert.Equal(DeviceCatalog.GenericSamsungBudsModelId, spec.ModelId);
        Assert.False(spec.IsVerified);
        Assert.Empty(spec.DeviceIds);
        Assert.DoesNotContain(DeviceCatalog.SamsungBudsModels, m => m.ModelId == spec.ModelId);
    }

    [Fact]
    public void Known_galaxy_buds_2_is_still_recognised_and_verified()
    {
        var byName = DeviceCatalog.ClassifyBluetooth("Galaxy Buds2 (6F3A)", [BudsConstants.SppNewUuid]);
        Assert.Equal("buds2", byName.ModelId);
        Assert.True(DeviceCatalog.FindSamsungModel("buds2").IsVerified);
    }

    [Fact]
    public void Classifies_nothing_and_cmf_audio_by_nt_link_uuid()
    {
        var cmf = DeviceCatalog.ClassifyBluetooth("CMF Headphone Pro", [NothingConstants.ControlServiceUuid]);
        Assert.Equal(DeviceKind.NothingAudio, cmf.Kind);
        Assert.Equal("cmf-headphone-pro", cmf.ModelId);
        Assert.Equal("cmf_pro", cmf.BuiltInArtKey);

        var ear = DeviceCatalog.ClassifyBluetooth("Nothing Ear (a)", [NothingConstants.ControlServiceUuid]);
        Assert.Equal(DeviceKind.NothingAudio, ear.Kind);
        Assert.Equal("nothing-ear-a", ear.ModelId);
        Assert.Equal("nothing_ear_a", ear.BuiltInArtKey);
    }

    [Fact]
    public void Falls_back_to_generic_bluetooth_for_unknown_headsets()
    {
        var sony = DeviceCatalog.ClassifyBluetooth("WH-1000XM5", [
            new Guid("0000110b-0000-1000-8000-00805f9b34fb"),
        ]);

        Assert.Equal(DeviceKind.GenericBluetooth, sony.Kind);
        Assert.Equal(DeviceCatalog.GenericBluetoothModelId, sony.ModelId);
        Assert.Null(sony.BuiltInArtKey);
    }

    [Fact]
    public void Resolves_razer_wireless_mice_by_usb_pid()
    {
        var viper = DeviceCatalog.FindRazerByPid(0x00B8);
        Assert.NotNull(viper);
        Assert.Equal("viper-v3-hyperspeed", viper!.ModelId);
        Assert.True(viper.SupportsChemistry);

        var da = DeviceCatalog.FindRazerByPid(0x00B7);
        Assert.NotNull(da);
        Assert.Equal("deathadder-v3-pro", da!.ModelId);
        Assert.False(da.SupportsChemistry);
    }

    [Fact]
    public void Maps_razer_wireless_pids_to_canonical_product_pages()
    {
        Assert.Equal((ushort)0x00B8, RazerArtUrls.CanonicalPid(0x00B8)); // Viper V3 HyperSpeed
        Assert.Equal((ushort)0x00C0, RazerArtUrls.CanonicalPid(0x00C1)); // Viper V3 Pro dongle -> wired
        Assert.Equal((ushort)0x00B6, RazerArtUrls.CanonicalPid(0x00B7)); // DeathAdder V3 Pro dongle -> wired
        Assert.Equal((ushort)0x00B9, RazerArtUrls.CanonicalPid(0x0089)); // Basilisk V3 X HyperSpeed
        Assert.Equal((ushort)229, RazerArtUrls.UiPageId(0x00E6));        // Viper V4 Pro page override
    }

    [Fact]
    public void Parses_razer_manifest_prd3x_urls_preferring_png_over_webp_and_skipping_avif()
    {
        const string manifest = """
            {
              "files": {
                "main.js": "./static/js/main.abc.js",
                "static/media/prd-3x.avif": "./static/media/prd-3x.111.avif",
                "static/media/prd-3x-white.webp": "./static/media/prd-3x-white.222.webp",
                "static/media/prd-3x-black.png": "./static/media/prd-3x-black.333.png",
                "static/media/icon.png": "./static/media/icon.444.png"
              }
            }
            """;

        var urls = RazerArtUrls.ParseManifestPrd3xUrls(manifest, 0x00B8);
        Assert.Equal(2, urls.Count);
        Assert.Equal("https://apps.razer.com/synapse/products/184/ui/static/media/prd-3x-black.333.png", urls[0]);
        Assert.Equal("https://apps.razer.com/synapse/products/184/ui/static/media/prd-3x-white.222.webp", urls[1]);
    }

    [Fact]
    public void Builds_razer_dashboard_and_cover_fallback_urls_for_canonical_and_raw_pids()
    {
        var urls = RazerArtUrls.BuildFallbackImageUrls(0x00C1); // Viper V3 Pro dongle (193) -> canonical 192
        Assert.Equal(6, urls.Count);
        Assert.Equal("https://apps.razer.com/synapse/products/192/ui/192_0/PluginImages/192_0_0_dashboard1x.png", urls[0]);
        Assert.Equal("https://apps.razer.com/synapse/products/192/ui/192_0/PluginImages/192_0_1_dashboard1x.png", urls[1]);
        Assert.Equal("https://app-assets.razer.com/files/synapse/devices/192/cover.png", urls[2]);
        Assert.Equal("https://apps.razer.com/synapse/products/193/ui/193_0/PluginImages/193_0_0_dashboard1x.png", urls[3]);

        Assert.Empty(RazerArtUrls.BuildFallbackImageUrls(0));
    }
}
