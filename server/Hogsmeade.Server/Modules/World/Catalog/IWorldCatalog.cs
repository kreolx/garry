namespace Hogsmeade.Server.Modules.World;

public sealed record WorldInstanceCatalogEntry(
    string InstanceId,
    DistrictKey District,
    int Index,
    WorldInstanceStatus Status,
    int PlayerCount,
    string OwnerNodeId,
    string EndpointUrl,
    long HeartbeatUnixMs);

public sealed record PlayerPresenceEntry(
    string PlayerId,
    DistrictKey District,
    string InstanceId,
    float PosX,
    float PosY,
    string? InteriorId,
    ulong FencingSessionId,
    bool IsInTransit,
    long UpdatedAtUnixMs);

public interface IWorldCatalog
{
    Task RegisterOrUpdateInstanceAsync(
        WorldInstanceCatalogEntry instance,
        TimeSpan ttl,
        CancellationToken cancellationToken = default);

    Task RemoveInstanceAsync(string instanceId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<WorldInstanceCatalogEntry>> GetDistrictInstancesAsync(
        DistrictKey district,
        CancellationToken cancellationToken = default);

    Task UpsertPlayerPresenceAsync(PlayerPresenceEntry presence, CancellationToken cancellationToken = default);

    Task RemovePlayerPresenceAsync(string playerId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PlayerPresenceEntry>> GetInstancePresenceAsync(
        string instanceId,
        CancellationToken cancellationToken = default);

    Task<bool> TryAcquireOwnershipAsync(
        string instanceId,
        string ownerNodeId,
        TimeSpan ttl,
        CancellationToken cancellationToken = default);

    Task ReleaseOwnershipAsync(string instanceId, string ownerNodeId, CancellationToken cancellationToken = default);
}
