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
}
