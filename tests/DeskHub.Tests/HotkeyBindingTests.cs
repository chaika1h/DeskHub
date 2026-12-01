using DeskHub.Core.Input;
using Xunit;

namespace DeskHub.Tests;

public sealed class HotkeyBindingTests
{
    [Fact]
    public void DefaultAncCycleFormatsCleanly()
    {
        var def = HotkeyBinding.DefaultAncCycle;
        Assert.False(def.IsEmpty);
        Assert.True(def.IsValid);
        Assert.Equal("Ctrl + Alt + A", def.DisplayText);
        Assert.Equal(HotkeyBinding.ModControl | HotkeyBinding.ModAlt | HotkeyBinding.ModNoRepeat, def.RegisterModifiers);
    }

    [Fact]
    public void EmptyBindingIsInvalid()
    {
        Assert.True(HotkeyBinding.Empty.IsEmpty);
        Assert.False(HotkeyBinding.Empty.IsValid);
        Assert.Equal(string.Empty, HotkeyBinding.Empty.DisplayText);
    }

    [Fact]
    public void ModifierOnlyKeysAreRejected()
    {
        var ctrlOnly = new HotkeyBinding(HotkeyBinding.ModControl, 0x11);
        Assert.False(ctrlOnly.IsValid);
    }

    [Fact]
    public void BareFunctionKeyIsValid()
    {
        var f9 = new HotkeyBinding(0, 0x78); // F9
        Assert.True(f9.IsValid);
        Assert.Equal("F9", f9.DisplayText);
    }

    [Fact]
    public void BareLetterKeyWithoutModifierIsRejected()
    {
        var justG = new HotkeyBinding(0, 0x47);
        Assert.False(justG.IsValid);

        var altShiftG = new HotkeyBinding(HotkeyBinding.ModAlt | HotkeyBinding.ModShift, 0x47);
        Assert.True(altShiftG.IsValid);
        Assert.Equal("Alt + Shift + G", altShiftG.DisplayText);
    }
}
