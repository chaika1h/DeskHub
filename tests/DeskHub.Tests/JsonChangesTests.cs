using System.Text.Json.Nodes;
using DeskHub.Core.Ipc;

namespace DeskHub.Tests;

public sealed class JsonChangesTests
{
    private static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();

    [Fact]
    public void Only_changed_properties_are_returned()
    {
        var before = Parse("""{"Theme":"Dark","Low":20,"Devices":[{"Id":"a","Stages":[1,2]}],"Pin":"a","Salt":null}""");
        var after = Parse("""{"Theme":"Dark","Low":25,"Devices":[{"Id":"a","Stages":[1,3]}],"Pin":null,"Salt":null,"New":true}""");
        var changes = JsonChanges.Between(before, after);
        Assert.Equal("""{"Low":25,"Devices":[{"Id":"a","Stages":[1,3]}],"Pin":null,"New":true}""", changes.ToJsonString());

        JsonChanges.Apply(changes, before);
        Assert.True(JsonNode.DeepEquals(before, after));
        Assert.Empty(JsonChanges.Between(before, after));
    }

    [Fact]
    public void Changes_made_on_both_sides_to_different_properties_are_all_kept()
    {
        var shared = Parse("""{"Theme":"Dark","Low":20}""");
        var here = Parse("""{"Theme":"Light","Low":20}""");
        var there = Parse("""{"Theme":"Dark","Low":25}""");
        var fromHere = JsonChanges.Between(shared, here);
        var fromThere = JsonChanges.Between(shared, there);
        JsonChanges.Apply(fromThere, here);
        JsonChanges.Apply(fromHere, there);
        Assert.Equal("""{"Theme":"Light","Low":25}""", here.ToJsonString());
        Assert.True(JsonNode.DeepEquals(here, there));
    }
}
