using System.Reflection;
using System.Text.Json;

namespace DeskHub.Core.Ipc;

/// <summary>Stands in for an object that lives in the other process. Created by <see cref="PeerLink.Mirror"/>.</summary>
internal class MirrorProxy : DispatchProxy
{
    private static readonly MethodInfo CallOpen =
        typeof(MirrorProxy).GetMethod(nameof(CallAsync), BindingFlags.Instance | BindingFlags.NonPublic)!;

    private readonly Dictionary<string, object?> _values = new(StringComparer.Ordinal);
    private PeerLink _link = null!;
    private RemoteContract _contract = null!;
    private string _target = null!;
    private object? _initial;
    private EventHandler? _changed;

    public void Attach(PeerLink link, string target, RemoteContract contract, object? initial)
    {
        _link = link;
        _target = target;
        _contract = contract;
        _initial = initial;
    }

    public void SetState(JsonElement state)
    {
        foreach (var (name, property) in _contract.Properties)
        {
            if (state.TryGetProperty(name, out var value))
            {
                _values[name] = value.Deserialize(property.PropertyType, PeerLink.Json);
            }
        }
    }

    public void RaiseChanged() => _changed?.Invoke(this, EventArgs.Empty);

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method!.IsSpecialName)
        {
            return method.Name.Split('_', 2) switch
            {
                ["get", var name] => Get(name),
                ["add", _] => _changed += (EventHandler?)args![0],
                ["remove", _] => _changed -= (EventHandler?)args![0],
                _ => throw new NotSupportedException(method.Name),
            };
        }

        var json = method.GetParameters()
            .Select((p, i) => JsonSerializer.SerializeToElement(args![i], p.ParameterType, PeerLink.Json))
            .ToArray();
        if (method.ReturnType == typeof(void))
        {
            _link.Post(_target, method.Name, json);
            return null;
        }
        return method.ReturnType.IsGenericType
            ? CallOpen.MakeGenericMethod(method.ReturnType.GetGenericArguments()).Invoke(this, [method.Name, json])
            : _link.CallAsync(_target, method.Name, json);
    }

    private object? Get(string name)
    {
        if (_values.TryGetValue(name, out var value))
        {
            return value;
        }
        var property = _contract.Properties[name];
        if (_initial is not null)
        {
            return property.GetValue(_initial);
        }
        return property.PropertyType.IsValueType ? Activator.CreateInstance(property.PropertyType) : null;
    }

    private async Task<T?> CallAsync<T>(string method, JsonElement[] args) =>
        await _link.CallAsync(_target, method, args).ConfigureAwait(false) is { } result
            ? result.Deserialize<T>(PeerLink.Json)
            : default;
}
