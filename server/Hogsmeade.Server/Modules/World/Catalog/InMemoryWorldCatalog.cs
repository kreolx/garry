using System.Collections.Concurrent;

namespace Hogsmeade.Server.Modules.World;

public sealed class InMemoryWorldCatalog : IWorldCatalog
{
    private readonly ConcurrentDictionary<string, (WorldInstanceCatalogEntry Entry, DateTimeOffset ExpiresAt)> _instances = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, PlayerPresenceEntry> _presence = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (string Owner, DateTimeOffset ExpiresAt)> _locks = new(StringComparer.Ordinal);
    private readonly TimeProvider _timeProvider;

    public InMemoryWorldCatalog(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public Task RegisterOrUpdateInstanceAsync(WorldInstanceCatalogEntry instance, TimeSpan ttl, CancellationToken cancellationToken = default)
    {
        var expiresAt = _timeProvider.GetUtcNow().Add(ttl > TimeSpan.Zero ? ttl : TimeSpan.FromSeconds(30));
        _instances[instance.InstanceId] = (instance, expiresAt);
        return Task.CompletedTask;
    }

    public Task RemoveInstanceAsync(string instanceId, CancellationToken cancellationToken = default)
    {
        _instances.TryRemove(instanceId, out _);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<WorldInstanceCatalogEntry>> GetDistrictInstancesAsync(DistrictKey district, CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();
        IReadOnlyList<WorldInstanceCatalogEntry> result = _instances.Values
            .Where(v => v.Entry.District == district && v.ExpiresAt > now)
            .Select(v => v.Entry)
            .OrderBy(e => e.Index)
            .ToArray();
        return Task.FromResult(result);
    }

    public Task UpsertPlayerPresenceAsync(PlayerPresenceEntry presence, CancellationToken cancellationToken = default)
    {
        _presence[presence.PlayerId] = presence;
        return Task.CompletedTask;
    }

    public Task RemovePlayerPresenceAsync(string playerId, CancellationToken cancellationToken = default)
    {
        _presence.TryRemove(playerId, out _);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<PlayerPresenceEntry>> GetInstancePresenceAsync(string instanceId, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<PlayerPresenceEntry> result = _presence.Values
            .Where(p => p.InstanceId == instanceId && !p.IsInTransit)
            .OrderBy(p => p.PlayerId, StringComparer.Ordinal)
            .ToArray();
        return Task.FromResult(result);
    }

    public Task<bool> TryAcquireOwnershipAsync(string instanceId, string ownerNodeId, TimeSpan ttl, CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();
        var expiresAt = now.Add(ttl > TimeSpan.Zero ? ttl : TimeSpan.FromSeconds(30));
        var acquired = _locks.AddOrUpdate(
            instanceId,
            _ => (ownerNodeId, expiresAt),
            (_, current) => current.ExpiresAt <= now || current.Owner == ownerNodeId ? (ownerNodeId, expiresAt) : current);
        return Task.FromResult(acquired.Owner == ownerNodeId && acquired.ExpiresAt == expiresAt);
    }

    public Task ReleaseOwnershipAsync(string instanceId, string ownerNodeId, CancellationToken cancellationToken = default)
    {
        ICollection<KeyValuePair<string, (string Owner, DateTimeOffset ExpiresAt)>> locks = _locks;
        while (_locks.TryGetValue(instanceId, out var current))
        {
            if (current.Owner != ownerNodeId || locks.Remove(KeyValuePair.Create(instanceId, current)))
            {
                break;
            }
        }

        return Task.CompletedTask;
    }
}
