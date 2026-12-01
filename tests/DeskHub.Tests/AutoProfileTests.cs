using System.Text.Json;
using DeskHub.Core.Profiles;
using Xunit;

namespace DeskHub.Tests;

public sealed class AutoProfileTests
{
    [Fact]
    public void NormalizeProcessNameStripsPathAndExe()
    {
        Assert.Equal("valorant-win64-shipping", AutoProfileResolver.NormalizeProcessName(@"C:\Riot Games\VALORANT\VALORANT-Win64-Shipping.exe"));
        Assert.Equal("cs2", AutoProfileResolver.NormalizeProcessName("CS2.EXE"));
        Assert.Equal("photoshop", AutoProfileResolver.NormalizeProcessName("  Photoshop  "));
        Assert.Equal(string.Empty, AutoProfileResolver.NormalizeProcessName(null));
    }

    [Fact]
    public void FocusedProfileOverridesRunningProfile()
    {
        var running = new AutoProfile
        {
            Id = "p-val",
            Name = "Valorant",
            ProcessName = "VALORANT.exe",
            TriggerMode = ProfileTriggerMode.WhileRunning,
            MouseDpi = 800,
        };
        var focused = new AutoProfile
        {
            Id = "p-ps",
            Name = "Photoshop",
            ProcessName = "Photoshop.exe",
            TriggerMode = ProfileTriggerMode.WhileFocused,
            MouseDpi = 400,
        };

        var runningSet = new HashSet<string>(StringComparer.Ordinal) { "valorant", "photoshop" };

        // When Photoshop is focused, it wins over background Valorant.
        var picked = AutoProfileResolver.Resolve([running, focused], "Photoshop.exe", runningSet);
        Assert.Equal("p-ps", picked?.Id);

        // When Alt-Tabbed to Discord, WhileFocused Photoshop deactivates, and WhileRunning Valorant stays active.
        var altTab = AutoProfileResolver.Resolve([running, focused], "Discord.exe", runningSet);
        Assert.Equal("p-val", altTab?.Id);
    }

    [Fact]
    public void DisabledProfilesAreIgnored()
    {
        var disabled = new AutoProfile
        {
            Id = "p-1",
            Name = "CS2",
            Enabled = false,
            ProcessName = "cs2.exe",
            TriggerMode = ProfileTriggerMode.WhileRunning,
            MouseDpi = 800,
        };

        var runningSet = new HashSet<string>(StringComparer.Ordinal) { "cs2" };
        Assert.Null(AutoProfileResolver.Resolve([disabled], "cs2.exe", runningSet));
    }

    [Fact]
    public void SerializationRoundTripPreservesFields()
    {
        var original = new AutoProfile
        {
            Id = "abc123",
            Name = "Valorant Competitive",
            Enabled = true,
            ProcessName = "VALORANT-Win64-Shipping.exe",
            TriggerMode = ProfileTriggerMode.WhileRunning,
            MouseDpi = 800,
            MousePollingHz = 1000,
            GamingLowLatency = ProfileTriState.On,
            NoiseControl = ProfileNoiseAction.Anc,
            AudioOutputEndpointId = "{0.0.0.00000000}.{11111111-2222-3333-4444-555555555555}",
            AudioOutputName = "CMF Headphone Pro",
        };

        var json = JsonSerializer.Serialize(original);
        var restored = JsonSerializer.Deserialize<AutoProfile>(json);

        Assert.NotNull(restored);
        Assert.Equal(original.Id, restored!.Id);
        Assert.Equal(original.Name, restored.Name);
        Assert.Equal(original.ProcessName, restored.ProcessName);
        Assert.Equal(ProfileTriggerMode.WhileRunning, restored.TriggerMode);
        Assert.Equal(800, restored.MouseDpi);
        Assert.Equal(1000, restored.MousePollingHz);
        Assert.Equal(ProfileTriState.On, restored.GamingLowLatency);
        Assert.Equal(ProfileNoiseAction.Anc, restored.NoiseControl);
        Assert.Equal(original.AudioOutputEndpointId, restored.AudioOutputEndpointId);
        Assert.True(restored.HasAnyAction);
    }
}
