using System.Numerics;
using Hogsmeade.Contracts.Protocol;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.World;

public interface IWorldDirector
{
    long WorldSeed { get; }
    uint GeneratorVersion { get; }
    string NodeId { get; }
    int ActivePlayerCount { get; }

    WorldResult<WorldAssignment> JoinWorld(string playerId, string? districtId = null, string? preferredInstanceId = null, Vector2? spawnPoint = null);

    Task<WorldResult<WorldAssignment>> JoinWorldAsync(
        string playerId,
        string? districtId = null,
        string? preferredInstanceId = null,
        Vector2? spawnPoint = null,
        CancellationToken cancellationToken = default);

    WorldResult<LeaveOutcome> LeaveWorld(string playerId, ulong fencingSessionId);

    Task<WorldResult<LeaveOutcome>> LeaveWorldAsync(string playerId, ulong fencingSessionId, CancellationToken cancellationToken = default);

    WorldResult<HandoffTicket> BeginHandoff(string playerId, string targetDistrictId, ulong fencingSessionId, Vector2 safePosition);

    Task<WorldResult<HandoffTicket>> BeginHandoffAsync(
        string playerId,
        string targetDistrictId,
        ulong fencingSessionId,
        Vector2 safePosition,
        CancellationToken cancellationToken = default);

    WorldResult<WorldAssignment> CompleteHandoff(string transferId, string transferToken, ulong fencingSessionId);

    Task<WorldResult<WorldAssignment>> CompleteHandoffAsync(
        string transferId,
        string transferToken,
        ulong fencingSessionId,
        CancellationToken cancellationToken = default);

    WorldResult<HandoffRollbackOutcome> AbortHandoff(string playerId, string transferId);

    Task<WorldResult<HandoffRollbackOutcome>> AbortHandoffAsync(
        string playerId,
        string transferId,
        CancellationToken cancellationToken = default);

    bool TryValidateFencing(string playerId, ulong fencingSessionId, out WorldError error);

    WorldResult<PlayerWorldState> UpdatePlayerState(
        string playerId,
        ulong fencingSessionId,
        Vector2 position,
        string? interiorId,
        bool updateSafeState = true);

    WorldResult<T> ExecuteWithFencing<T>(string playerId, ulong fencingSessionId, Func<PlayerWorldState, T> action);

    WorldResult<WorldAssignment> BuildReconnectAssignment(string playerId, ulong fencingSessionId);

    PlayerWorldState? GetPlayer(string playerId);

    WorldInstanceSnapshot? GetInstance(string instanceId);

    IReadOnlyList<WorldInstanceSnapshot> GetDistrictInstances(string? districtId = null);

    IReadOnlyList<PlayerWorldState> GetInstancePlayers(string instanceId);
}

public sealed class WorldDirector : IWorldDirector
{
    private readonly WorldOptions _options;
    private readonly IInstanceRegistry _registry;
    private readonly IWorldCatalog? _catalog;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<WorldDirector> _logger;

    public WorldDirector(
        IOptions<WorldOptions> options,
        IInstanceRegistry registry,
        IWorldCatalog? catalog = null,
        TimeProvider? timeProvider = null,
        ILogger<WorldDirector>? logger = null)
    {
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _catalog = catalog;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger ?? NullLogger<WorldDirector>.Instance;
        NodeId = string.IsNullOrWhiteSpace(_options.NodeId)
            ? $"{Environment.MachineName}:{Guid.NewGuid():N}"
            : _options.NodeId;
    }

    public long WorldSeed => _options.WorldSeed;
    public uint GeneratorVersion => _options.GeneratorVersion;
    public string NodeId { get; }
    public int ActivePlayerCount => _registry.ActivePlayerCount;

    public WorldResult<WorldAssignment> JoinWorld(
        string playerId,
        string? districtId = null,
        string? preferredInstanceId = null,
        Vector2? spawnPoint = null) =>
        JoinWorldAsync(playerId, districtId, preferredInstanceId, spawnPoint).ConfigureAwait(false).GetAwaiter().GetResult();

    public async Task<WorldResult<WorldAssignment>> JoinWorldAsync(
        string playerId,
        string? districtId = null,
        string? preferredInstanceId = null,
        Vector2? spawnPoint = null,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseDistrict(districtId, out var district, out var parseError))
        {
            return WorldResult<WorldAssignment>.Fail(parseError);
        }

        var spawn = spawnPoint ?? ChunkGenerator.GetDistrictSpawnPoint(district);
        var result = _registry.Join(
            playerId,
            district,
            preferredInstanceId,
            spawn,
            NodeId,
            _options.PublicEndpointUrl,
            _options.InstancePlayerLimit,
            _options.MaxInstancesPerDistrict);

        if (!result.Success)
        {
            return WorldResult<WorldAssignment>.Fail(result.Error);
        }

        var outcome = result.Value!;
        await SafeCatalogCallAsync(() => PublishInstanceAndPresenceAsync(outcome.Instance, outcome.Player, cancellationToken))
            .ConfigureAwait(false);

        return WorldResult<WorldAssignment>.Ok(ToAssignment(outcome.Player, outcome.Instance));
    }

    public WorldResult<LeaveOutcome> LeaveWorld(string playerId, ulong fencingSessionId) =>
        LeaveWorldAsync(playerId, fencingSessionId).ConfigureAwait(false).GetAwaiter().GetResult();

    public async Task<WorldResult<LeaveOutcome>> LeaveWorldAsync(string playerId, ulong fencingSessionId, CancellationToken cancellationToken = default)
    {
        var result = _registry.Leave(playerId, fencingSessionId);
        if (!result.Success)
        {
            return result;
        }

        var outcome = result.Value!;
        await SafeCatalogCallAsync(async () =>
        {
            await _catalog!.RemovePlayerPresenceAsync(playerId, cancellationToken).ConfigureAwait(false);
            if (outcome.WentToSleep)
            {
                await _catalog.ReleaseOwnershipAsync(outcome.Instance.InstanceId, NodeId, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await PublishInstanceAsync(outcome.Instance, cancellationToken).ConfigureAwait(false);
            }
        }).ConfigureAwait(false);

        return result;
    }

    public WorldResult<HandoffTicket> BeginHandoff(string playerId, string targetDistrictId, ulong fencingSessionId, Vector2 safePosition) =>
        BeginHandoffAsync(playerId, targetDistrictId, fencingSessionId, safePosition).ConfigureAwait(false).GetAwaiter().GetResult();

    public async Task<WorldResult<HandoffTicket>> BeginHandoffAsync(
        string playerId,
        string targetDistrictId,
        ulong fencingSessionId,
        Vector2 safePosition,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseDistrict(targetDistrictId, out var targetDistrict, out var parseError))
        {
            return WorldResult<HandoffTicket>.Fail(parseError);
        }

        var resolvedSpawnPoint = WorldSpawnResolver.ResolveHandoffSpawnPoint(
            WorldSeed,
            GeneratorVersion,
            targetDistrict,
            safePosition);

        var ttl = TimeSpan.FromSeconds(Math.Max(1, _options.TransferTokenTtlSeconds));
        var result = _registry.BeginHandoff(
            playerId,
            targetDistrict,
            fencingSessionId,
            safePosition,
            NodeId,
            _options.PublicEndpointUrl,
            _options.InstancePlayerLimit,
            _options.MaxInstancesPerDistrict,
            ttl,
            _timeProvider.GetUtcNow(),
            resolvedSpawnPoint);

        if (!result.Success)
        {
            return WorldResult<HandoffTicket>.Fail(result.Error);
        }

        var outcome = result.Value!;
        var ticket = outcome.Ticket with
        {
            WorldSeed = WorldSeed,
            GeneratorVersion = GeneratorVersion,
            SpawnPoint = resolvedSpawnPoint,
        };

        if (_catalog is not null)
        {
            bool acquired;
            try
            {
                acquired = await _catalog.TryAcquireOwnershipAsync(
                    ticket.TargetInstanceId,
                    NodeId,
                    TimeSpan.FromSeconds(Math.Max(1, _options.InstanceOwnershipTtlSeconds)),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Failed to acquire handoff ownership for {InstanceId}; rolling back.", ticket.TargetInstanceId);
                acquired = false;
            }

            if (!acquired)
            {
                var rollback = _registry.RollbackHandoff(ticket.TransferId, restorePriorFencing: true);
                if (rollback.Success)
                {
                    await SafeCatalogCallAsync(() => PublishRollbackAsync(rollback.Value!, cancellationToken)).ConfigureAwait(false);
                }

                return WorldResult<HandoffTicket>.Fail(
                    ErrorCode.Conflict,
                    $"Target instance '{ticket.TargetInstanceId}' ownership is held by another node; restored last safe state.");
            }
        }

        await SafeCatalogCallAsync(async () =>
        {
            await PublishInstanceAsync(outcome.SourceInstance, cancellationToken).ConfigureAwait(false);
            await PublishInstanceAsync(outcome.TargetInstance, cancellationToken).ConfigureAwait(false);
            var player = _registry.GetPlayer(playerId);
            if (player is not null)
            {
                await PublishPresenceAsync(player, cancellationToken).ConfigureAwait(false);
            }
        }).ConfigureAwait(false);

        return WorldResult<HandoffTicket>.Ok(ticket);
    }

    public WorldResult<WorldAssignment> CompleteHandoff(string transferId, string transferToken, ulong fencingSessionId) =>
        CompleteHandoffAsync(transferId, transferToken, fencingSessionId).ConfigureAwait(false).GetAwaiter().GetResult();

    public async Task<WorldResult<WorldAssignment>> CompleteHandoffAsync(
        string transferId,
        string transferToken,
        ulong fencingSessionId,
        CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();
        var result = _registry.CompleteHandoff(transferId, transferToken, fencingSessionId, now);
        if (!result.Success)
        {
            if (result.Error.Code == ErrorCode.TransferTokenInvalid && _registry.IsHandoffExpired(transferId, now))
            {
                var rollback = _registry.RollbackHandoff(transferId, restorePriorFencing: false);
                if (rollback.Success)
                {
                    await SafeCatalogCallAsync(() => PublishRollbackAsync(rollback.Value!, cancellationToken)).ConfigureAwait(false);
                }
            }

            return WorldResult<WorldAssignment>.Fail(result.Error);
        }

        var outcome = result.Value!;
        var instance = _registry.GetInstance(outcome.Player.InstanceId);
        if (instance is null)
        {
            return WorldResult<WorldAssignment>.Fail(ErrorCode.InstanceNotFound, "Target instance disappeared during handoff.");
        }

        await SafeCatalogCallAsync(() => PublishInstanceAndPresenceAsync(instance, outcome.Player, cancellationToken))
            .ConfigureAwait(false);

        return WorldResult<WorldAssignment>.Ok(ToAssignment(outcome.Player, instance));
    }

    public WorldResult<HandoffRollbackOutcome> AbortHandoff(string playerId, string transferId) =>
        AbortHandoffAsync(playerId, transferId).ConfigureAwait(false).GetAwaiter().GetResult();

    public async Task<WorldResult<HandoffRollbackOutcome>> AbortHandoffAsync(
        string playerId,
        string transferId,
        CancellationToken cancellationToken = default)
    {
        var player = _registry.GetPlayer(playerId);
        if (player is null)
        {
            return WorldResult<HandoffRollbackOutcome>.Fail(ErrorCode.NotFound, "Player is not in the world.");
        }

        var result = _registry.RollbackHandoff(transferId, restorePriorFencing: false, expectedPlayerId: playerId);
        if (!result.Success)
        {
            return result;
        }

        await SafeCatalogCallAsync(() => PublishRollbackAsync(result.Value!, cancellationToken)).ConfigureAwait(false);
        return result;
    }

    public bool TryValidateFencing(string playerId, ulong fencingSessionId, out WorldError error) =>
        _registry.TryValidateFencing(playerId, fencingSessionId, out error);

    public WorldResult<PlayerWorldState> UpdatePlayerState(
        string playerId,
        ulong fencingSessionId,
        Vector2 position,
        string? interiorId,
        bool updateSafeState = true) =>
        _registry.UpdatePlayerState(playerId, fencingSessionId, position, interiorId, updateSafeState);

    public WorldResult<T> ExecuteWithFencing<T>(string playerId, ulong fencingSessionId, Func<PlayerWorldState, T> action) =>
        _registry.ExecuteWithFencing(playerId, fencingSessionId, action);

    public WorldResult<WorldAssignment> BuildReconnectAssignment(string playerId, ulong fencingSessionId)
    {
        var player = _registry.GetPlayer(playerId);
        if (player is null)
        {
            return WorldResult<WorldAssignment>.Fail(ErrorCode.NotFound, "Player is not in the world.");
        }

        if (player.IsInTransit || player.FencingSessionId != fencingSessionId)
        {
            return WorldResult<WorldAssignment>.Fail(ErrorCode.StaleFencingSession, "Fencing session is stale or player is in transit.");
        }

        var instance = _registry.GetInstance(player.InstanceId);
        return instance is null
            ? WorldResult<WorldAssignment>.Fail(ErrorCode.InstanceNotFound, "Player instance was not found.")
            : WorldResult<WorldAssignment>.Ok(ToAssignment(player, instance));
    }

    public PlayerWorldState? GetPlayer(string playerId) => _registry.GetPlayer(playerId);

    public WorldInstanceSnapshot? GetInstance(string instanceId) => _registry.GetInstance(instanceId);

    public IReadOnlyList<WorldInstanceSnapshot> GetDistrictInstances(string? districtId = null) =>
        TryParseDistrict(districtId, out var district, out _)
            ? _registry.GetDistrictInstances(district)
            : Array.Empty<WorldInstanceSnapshot>();

    public IReadOnlyList<PlayerWorldState> GetInstancePlayers(string instanceId) =>
        _registry.GetInstancePlayers(instanceId);

    private WorldAssignment ToAssignment(PlayerWorldState player, WorldInstanceSnapshot instance)
    {
        var (originX, originY) = WorldMath.DistrictOriginChunk(player.District);
        return new WorldAssignment(
            player.PlayerId,
            player.District,
            instance.InstanceId,
            originX,
            originY,
            instance.EndpointUrl,
            player.FencingSessionId,
            WorldSeed,
            GeneratorVersion,
            player.Position);
    }

    private async Task PublishInstanceAndPresenceAsync(WorldInstanceSnapshot instance, PlayerWorldState player, CancellationToken ct)
    {
        if (_catalog is null)
        {
            return;
        }

        await PublishInstanceAsync(instance, ct).ConfigureAwait(false);
        await PublishPresenceAsync(player, ct).ConfigureAwait(false);
    }

    private async Task PublishInstanceAsync(WorldInstanceSnapshot instance, CancellationToken ct)
    {
        if (_catalog is null)
        {
            return;
        }

        var entry = new WorldInstanceCatalogEntry(
            instance.InstanceId,
            instance.District,
            instance.Index,
            instance.Status,
            instance.PlayerCount,
            NodeId,
            instance.EndpointUrl,
            _timeProvider.GetUtcNow().ToUnixTimeMilliseconds());
        await _catalog.RegisterOrUpdateInstanceAsync(
            entry,
            TimeSpan.FromSeconds(Math.Max(1, _options.InstanceOwnershipTtlSeconds)),
            ct).ConfigureAwait(false);
    }

    private async Task PublishPresenceAsync(PlayerWorldState player, CancellationToken ct)
    {
        if (_catalog is null)
        {
            return;
        }

        var entry = new PlayerPresenceEntry(
            player.PlayerId,
            player.District,
            player.InstanceId,
            player.Position.X,
            player.Position.Y,
            player.InteriorId,
            player.FencingSessionId,
            player.IsInTransit,
            _timeProvider.GetUtcNow().ToUnixTimeMilliseconds());
        await _catalog.UpsertPlayerPresenceAsync(entry, ct).ConfigureAwait(false);
    }

    private async Task PublishRollbackAsync(HandoffRollbackOutcome rollback, CancellationToken ct)
    {
        if (_catalog is null)
        {
            return;
        }

        await PublishInstanceAsync(rollback.SourceInstance, ct).ConfigureAwait(false);
        await PublishInstanceAsync(rollback.TargetInstance, ct).ConfigureAwait(false);
        if (rollback.Player is not null)
        {
            await PublishPresenceAsync(rollback.Player, ct).ConfigureAwait(false);
        }
    }

    private async Task SafeCatalogCallAsync(Func<Task> action)
    {
        if (_catalog is null)
        {
            return;
        }

        try
        {
            await action().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "World catalog update failed; in-process simulation state remains authoritative.");
        }
    }

    private static bool TryParseDistrict(string? districtId, out DistrictKey district, out WorldError error)
    {
        try
        {
            district = DistrictKey.Parse(districtId);
            error = WorldError.None;
            return true;
        }
        catch (FormatException ex)
        {
            district = DistrictKey.Default;
            error = new WorldError(ErrorCode.InvalidPayload, ex.Message);
            return false;
        }
        catch (OverflowException)
        {
            district = DistrictKey.Default;
            error = new WorldError(ErrorCode.InvalidPayload, "District coordinates are out of range.");
            return false;
        }
    }
}
