using System.Text.Json.Nodes;

namespace DeskHub.Core.Ipc;

/// <summary>Finds what changed between two versions of the same JSON object.</summary>
public static class JsonChanges
{
    /// <summary>Returns the top-level properties of <paramref name="after"/> that differ, with their new values.</summary>
    public static JsonObject Between(JsonObject before, JsonObject after)
    {
        var changes = new JsonObject();
        foreach (var (name, value) in after)
        {
            if (!before.TryGetPropertyValue(name, out var old) || !JsonNode.DeepEquals(old, value))
            {
                changes[name] = value?.DeepClone();
            }
        }
        return changes;
    }

    public static void Apply(JsonObject changes, JsonObject target)
    {
        foreach (var (name, value) in changes)
        {
            target[name] = value?.DeepClone();
        }
    }
}
