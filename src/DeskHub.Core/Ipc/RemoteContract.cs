using System.Collections.Concurrent;
using System.Reflection;

namespace DeskHub.Core.Ipc;

/// <summary>The properties, methods and event of an interface that can be used through a <see cref="PeerLink"/>.</summary>
internal sealed class RemoteContract
{
    private static readonly ConcurrentDictionary<Type, RemoteContract> Known = new();

    private RemoteContract(Type contract)
    {
        Type[] all = [contract, .. contract.GetInterfaces()];
        Properties = all.SelectMany(t => t.GetProperties()).ToDictionary(p => p.Name, StringComparer.Ordinal);
        Methods = all.SelectMany(t => t.GetMethods()).Where(m => !m.IsSpecialName)
            .ToDictionary(m => m.Name, StringComparer.Ordinal);
        Changed = all.SelectMany(t => t.GetEvents()).SingleOrDefault();

        if (Changed is { } changed && (changed.Name != nameof(Changed) || changed.EventHandlerType != typeof(EventHandler)))
        {
            throw new NotSupportedException($"{contract.Name}.{changed.Name}: only 'event EventHandler? Changed' can be mirrored.");
        }
        foreach (var method in Methods.Values)
        {
            if (method.ReturnType != typeof(void) && !typeof(Task).IsAssignableFrom(method.ReturnType))
            {
                throw new NotSupportedException($"{contract.Name}.{method.Name} must return nothing or a task.");
            }
        }
    }

    public IReadOnlyDictionary<string, PropertyInfo> Properties { get; }
    public IReadOnlyDictionary<string, MethodInfo> Methods { get; }
    public EventInfo? Changed { get; }

    public static RemoteContract For(Type contract) => Known.GetOrAdd(contract, t => new RemoteContract(t));
}
