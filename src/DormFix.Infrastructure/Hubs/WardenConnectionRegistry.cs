using System.Collections.Concurrent;

namespace DormFix.Infrastructure.Hubs;

/// <summary>Tracks Warden dashboard connections on this SignalR host.</summary>
public sealed class WardenConnectionRegistry
{
    private readonly ConcurrentDictionary<string, byte> _connections = new(StringComparer.Ordinal);

    public bool HasConnectedWardens => !_connections.IsEmpty;

    public void Add(string connectionId) => _connections.TryAdd(connectionId, 0);

    public void Remove(string connectionId) => _connections.TryRemove(connectionId, out _);
}
