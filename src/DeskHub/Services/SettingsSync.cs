using System.Text.Json.Nodes;
using DeskHub.Core.Ipc;

namespace DeskHub.Services;

/// <summary>
/// Keeps the settings of the tray process and the window process the same. Each side has one of these
/// for its own <see cref="AppSettings"/>, and they exchange only the properties that changed.
/// </summary>
internal sealed class SettingsSync(AppSettings settings)
{
    private JsonObject _shared = settings.ToJson();

    /// <summary>Everything the other side has to start from.</summary>
    public JsonObject Everything() => (JsonObject)_shared.DeepClone();

    /// <summary>What changed on this side since the last exchange, or null.</summary>
    public JsonObject? TakeChanges()
    {
        var now = settings.ToJson();
        var changes = JsonChanges.Between(_shared, now);
        _shared = now;
        return changes.Count > 0 ? changes : null;
    }

    /// <summary>Takes over what changed on the other side.</summary>
    public void Apply(JsonObject changes)
    {
        settings.Merge(changes);
        JsonChanges.Apply(changes, _shared);
    }
}
