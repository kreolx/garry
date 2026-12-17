using System.Numerics;
using System.Security.Cryptography;
using Hogsmeade.Contracts.Protocol;

namespace Hogsmeade.Server.Modules.World;

public interface IInstanceRegistry
{
    WorldResult<JoinOutcome> Join(
        string playerId,
        DistrictKey district,
        string? preferredInstanceId,
        Vector2 spawnPoint,
        string nodeId,
        string endpointUrl,
        int playerLimit,
        int maxInstancesPerDistrict);

    WorldResult<LeaveOutcome> Leave(string playerId, ulong fencingSessionId);

    WorldResult<HandoffStartOutcome> BeginHandoff(
        string playerId,
        DistrictKey targetDistrict,
        ulong expectedFencingSessionId,
        Vector2 safePosition,
        string nodeId,
        string endpointUrl,
        int playerLimit,
        int maxInstancesPerDistrict,
        TimeSpan tokenTtl,
        DateTimeOffset utcNow,
        Vector2? targetSpawnPoint = null);

    WorldResult<HandoffCompleteOutcome> CompleteHandoff(
        string transferId,
        string transferToken,
        ulong fencingSessionId,
        DateTimeOffset utcNow,
        Vector2? targetSpawnPoint = null);

    WorldResult<HandoffRollbackOutcome> RollbackHandoff(string transferId, bool restorePriorFencing, string? expectedPlayerId = null);

    bool IsHandoffExpired(string transferId, DateTimeOffset utcNow);

    WorldResult<PlayerWorldState> UpdatePlayerState(
        string playerId,
        ulong fencingSessionId,
        Vector2 position,
        string? interiorId,
        bool updateSafeState);

    WorldResult<T> ExecuteWithFencing<T>(string playerId, ulong fencingSessionId, Func<PlayerWorldState, T> action);

    bool TryValidateFencing(string playerId, ulong fencingSessionId, out WorldError error);

    PlayerWorldState? GetPlayer(string playerId);

    WorldInstanceSnapshot? GetInstance(string instanceId);

    IReadOnlyList<WorldInstanceSnapshot> GetDistrictInstances(DistrictKey district);

    IReadOnlyList<PlayerWorldState> GetInstancePlayers(string instanceId);

    int ActivePlayerCount { get; }
}

public sealed class InstanceRegistry : IInstanceRegistry
{
    private readonly object _gate = new();
    private readonly Dictionary<DistrictKey, DistrictState> _districts = new();
    private readonly Dictionary<string, InstanceState> _instances = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PlayerRecord> _players = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PendingHandoff> _handoffs = new(StringComparer.Ordinal);
    private int _activePlayerCount;

    public int ActivePlayerCount
    {
        get { lock (_gate) return _activePlayerCount; }
    }

    public WorldResult<JoinOutcome> Join(
        string playerId,
        DistrictKey district,
        string? preferredInstanceId,
        Vector2 spawnPoint,
        string nodeId,
        string endpointUrl,
        int playerLimit,
        int maxInstancesPerDistrict)
    {
        if (string.IsNullOrWhiteSpace(playerId))
        {
            return WorldResult<JoinOutcome>.Fail(ErrorCode.Unauthenticated, "Player id is required.");
        }

        var limit = Math.Max(0, playerLimit);
        lock (_gate)
        {
            if (_players.TryGetValue(playerId, out var existing) && (!string.IsNullOrEmpty(existing.InstanceId) || existing.IsInTransit))
            {
                return WorldResult<JoinOutcome>.Fail(ErrorCode.Conflict, "Player is already in the world.");
            }

            if (existing is { FencingSessionId: ulong.MaxValue })
            {
                return WorldResult<JoinOutcome>.Fail(ErrorCode.Conflict, "Fencing session counter exhausted.");
            }

            var districtState = GetOrCreateDistrict(district);
            InstanceState target;
            var created = false;

            if (!string.IsNullOrWhiteSpace(preferredInstanceId))
            {
                if (!_instances.TryGetValue(preferredInstanceId, out target!) || target.District != district)
                {
                    return WorldResult<JoinOutcome>.Fail(ErrorCode.InstanceNotFound, $"Instance '{preferredInstanceId}' was not found.");
                }

                if (target.AvailableSlots(limit) <= 0)
                {
                    return WorldResult<JoinOutcome>.Fail(ErrorCode.InstanceFull, $"Instance '{preferredInstanceId}' is full.");
                }
            }
            else
            {
                target = districtState.Instances.FirstOrDefault(i => i.AvailableSlots(limit) > 0)!;
                if (target is null)
                {
                    if (districtState.Instances.Count >= Math.Max(1, maxInstancesPerDistrict))
                    {
                        return WorldResult<JoinOutcome>.Fail(ErrorCode.InstanceFull, $"District '{district.Id}' has no free capacity.");
                    }

                    target = CreateInstance(districtState, nodeId, endpointUrl);
                    created = true;
                }
            }

            var wokeUp = target.Status == WorldInstanceStatus.Sleeping;
            target.Status = WorldInstanceStatus.Active;
            target.Players.Add(playerId);

            var player = existing ?? new PlayerRecord { PlayerId = playerId };
            if (existing is null)
            {
                _players.Add(playerId, player);
            }

            player.District = district;
            player.InstanceId = target.InstanceId;
            player.Position = spawnPoint;
            player.InteriorId = null;
            player.IsInTransit = false;
            player.PendingHandoff = null;
            player.FencingSessionId = NextFencing(player.FencingSessionId);
            player.SetSafeState(district, target.InstanceId, spawnPoint, null);
            _activePlayerCount++;

            return WorldResult<JoinOutcome>.Ok(new JoinOutcome(
                player.ToState(),
                target.ToSnapshot(limit),
                created,
                wokeUp));
        }
    }

    public WorldResult<LeaveOutcome> Leave(string playerId, ulong fencingSessionId)
    {
        lock (_gate)
        {
            var fencingError = ValidateFencingLocked(playerId, fencingSessionId, out var player);
            if (fencingError is not null)
            {
                return WorldResult<LeaveOutcome>.Fail(fencingError!.Value);
            }

            var instance = _instances[player!.InstanceId];
            instance.Players.Remove(playerId);
            var wentToSleep = UpdateSleepState(instance);

            player.InstanceId = string.Empty;
            player.IsInTransit = false;
            player.PendingHandoff = null;
            _activePlayerCount--;

            return WorldResult<LeaveOutcome>.Ok(new LeaveOutcome(player.ToState(), instance.ToSnapshot(instance.PlayerLimit), wentToSleep));
        }
    }

    public WorldResult<HandoffStartOutcome> BeginHandoff(
        string playerId,
        DistrictKey targetDistrict,
        ulong expectedFencingSessionId,
        Vector2 safePosition,
        string nodeId,
        string endpointUrl,
        int playerLimit,
        int maxInstancesPerDistrict,
        TimeSpan tokenTtl,
        DateTimeOffset utcNow,
        Vector2? targetSpawnPoint = null)
    {
        var limit = Math.Max(0, playerLimit);
        lock (_gate)
        {
            var fencingError = ValidateFencingLocked(playerId, expectedFencingSessionId, out var player);
            if (fencingError is not null)
            {
                return WorldResult<HandoffStartOutcome>.Fail(fencingError!.Value);
            }

            if (player!.District == targetDistrict)
            {
                return WorldResult<HandoffStartOutcome>.Fail(ErrorCode.Conflict, "Player is already in the target district.");
            }

            if (player.FencingSessionId == ulong.MaxValue)
            {
                return WorldResult<HandoffStartOutcome>.Fail(ErrorCode.Conflict, "Fencing session counter exhausted.");
            }

            var sourceInstance = _instances[player.InstanceId];
            var targetDistrictState = GetOrCreateDistrict(targetDistrict);
            var targetInstance = targetDistrictState.Instances.FirstOrDefault(i => i.AvailableSlots(limit) > 0);
            var createdTarget = false;
            if (targetInstance is null)
            {
                if (targetDistrictState.Instances.Count >= Math.Max(1, maxInstancesPerDistrict))
                {
                    return WorldResult<HandoffStartOutcome>.Fail(ErrorCode.InstanceFull, $"District '{targetDistrict.Id}' has no free capacity.");
                }

                targetInstance = CreateInstance(targetDistrictState, nodeId, endpointUrl);
                createdTarget = true;
            }

            var previousFencing = player.FencingSessionId;
            var nextFencing = previousFencing + 1;
            var tokenBytes = RandomNumberGenerator.GetBytes(32);
            var transferId = Guid.NewGuid().ToString("N");
            var expiresAt = utcNow.Add(tokenTtl > TimeSpan.Zero ? tokenTtl : TimeSpan.FromSeconds(30));

            sourceInstance.Players.Remove(playerId);
            var sourceWentToSleep = UpdateSleepState(sourceInstance);

            targetInstance.IncomingPlayers.Add(playerId);
            var targetWokeUp = targetInstance.Status == WorldInstanceStatus.Sleeping;
            targetInstance.Status = WorldInstanceStatus.Active;

            player.LastSafeDistrict = sourceInstance.District;
            player.LastSafeInstanceId = sourceInstance.InstanceId;
            player.LastSafePosition = safePosition;
            player.LastSafeInteriorId = player.InteriorId;
            player.District = targetDistrict;
            player.InstanceId = targetInstance.InstanceId;
            player.IsInTransit = true;
            player.FencingSessionId = nextFencing;
            _activePlayerCount--;

            var handoff = new PendingHandoff
            {
                TransferId = transferId,
                TokenBytes = tokenBytes,
                PlayerId = playerId,
                SourceDistrict = sourceInstance.District,
                SourceInstanceId = sourceInstance.InstanceId,
                TargetDistrict = targetDistrict,
                TargetInstanceId = targetInstance.InstanceId,
                PriorFencingSessionId = previousFencing,
                FencingSessionId = nextFencing,
                ExpiresAtUtc = expiresAt,
                CreatedTargetInstance = createdTarget,
                TargetSpawnPoint = targetSpawnPoint,
            };
            player.PendingHandoff = handoff;
            _handoffs.Add(transferId, handoff);

            var ticket = new HandoffTicket(
                transferId,
                playerId,
                sourceInstance.District,
                sourceInstance.InstanceId,
                targetDistrict,
                targetInstance.InstanceId,
                WorldMath.DistrictOriginChunk(targetDistrict).ChunkX,
                WorldMath.DistrictOriginChunk(targetDistrict).ChunkY,
                targetInstance.EndpointUrl,
                Convert.ToHexString(tokenBytes),
                nextFencing,
                0,
                0,
                targetSpawnPoint ?? Vector2.Zero,
                expiresAt);

            return WorldResult<HandoffStartOutcome>.Ok(new HandoffStartOutcome(
                ticket,
                sourceInstance.ToSnapshot(limit),
                targetInstance.ToSnapshot(limit),
                sourceWentToSleep,
                targetWokeUp));
        }
    }

    public WorldResult<HandoffCompleteOutcome> CompleteHandoff(
        string transferId,
        string transferToken,
        ulong fencingSessionId,
        DateTimeOffset utcNow,
        Vector2? targetSpawnPoint = null)
    {
        if (string.IsNullOrWhiteSpace(transferId) || string.IsNullOrWhiteSpace(transferToken))
        {
            return WorldResult<HandoffCompleteOutcome>.Fail(ErrorCode.TransferTokenInvalid, "Transfer id and token are required.");
        }

        lock (_gate)
        {
            if (!_handoffs.TryGetValue(transferId, out var handoff) || handoff.Consumed)
            {
                return WorldResult<HandoffCompleteOutcome>.Fail(ErrorCode.TransferTokenInvalid, "Transfer token is invalid or already used.");
            }

            var spawnPoint = targetSpawnPoint ?? handoff.TargetSpawnPoint ?? ChunkGenerator.GetDistrictSpawnPoint(handoff.TargetDistrict);

            if (!_players.TryGetValue(handoff.PlayerId, out var player) || !ReferenceEquals(player.PendingHandoff, handoff))
            {
                _handoffs.Remove(transferId);
                return WorldResult<HandoffCompleteOutcome>.Fail(ErrorCode.TransferTokenInvalid, "Transfer is no longer active.");
            }

            if (utcNow > handoff.ExpiresAtUtc)
            {
                return WorldResult<HandoffCompleteOutcome>.Fail(ErrorCode.TransferTokenInvalid, "Transfer token expired.");
            }

            byte[] providedToken;
            try
            {
                providedToken = Convert.FromHexString(transferToken);
            }
            catch (FormatException)
            {
                return WorldResult<HandoffCompleteOutcome>.Fail(ErrorCode.TransferTokenInvalid, "Transfer token format is invalid.");
            }

            if (providedToken.Length != handoff.TokenBytes.Length ||
                !CryptographicOperations.FixedTimeEquals(providedToken, handoff.TokenBytes))
            {
                return WorldResult<HandoffCompleteOutcome>.Fail(ErrorCode.TransferTokenInvalid, "Transfer token does not match.");
            }

            if (fencingSessionId != handoff.FencingSessionId || player.FencingSessionId != handoff.FencingSessionId)
            {
                return WorldResult<HandoffCompleteOutcome>.Fail(ErrorCode.StaleFencingSession, "Fencing session does not match the transfer.");
            }

            var targetInstance = _instances[handoff.TargetInstanceId];
            targetInstance.IncomingPlayers.Remove(player.PlayerId);
            targetInstance.Players.Add(player.PlayerId);
            targetInstance.Status = WorldInstanceStatus.Active;

            handoff.Consumed = true;
            _handoffs.Remove(transferId);

            player.District = handoff.TargetDistrict;
            player.InstanceId = targetInstance.InstanceId;
            player.Position = spawnPoint;
            player.InteriorId = null;
            player.IsInTransit = false;
            player.PendingHandoff = null;
            player.SetSafeState(handoff.TargetDistrict, targetInstance.InstanceId, spawnPoint, null);
            _activePlayerCount++;

            return WorldResult<HandoffCompleteOutcome>.Ok(new HandoffCompleteOutcome(
                player.ToState(),
                targetInstance.ToSnapshot(targetInstance.PlayerLimit),
                handoff.SourceInstanceId));
        }
    }

    public WorldResult<HandoffRollbackOutcome> RollbackHandoff(string transferId, bool restorePriorFencing, string? expectedPlayerId = null)
    {
        lock (_gate)
        {
            if (!_handoffs.TryGetValue(transferId, out var handoff) || handoff.Consumed)
            {
                return WorldResult<HandoffRollbackOutcome>.Fail(ErrorCode.TransferTokenInvalid, "Transfer is not active.");
            }

            if (expectedPlayerId is not null && !string.Equals(handoff.PlayerId, expectedPlayerId, StringComparison.Ordinal))
            {
                return WorldResult<HandoffRollbackOutcome>.Fail(ErrorCode.PermissionDenied, "Transfer does not belong to this player.");
            }

            var outcome = RollbackHandoffLocked(handoff, restorePriorFencing);
            return WorldResult<HandoffRollbackOutcome>.Ok(outcome);
        }
    }

    public bool IsHandoffExpired(string transferId, DateTimeOffset utcNow)
    {
        lock (_gate)
        {
            return _handoffs.TryGetValue(transferId, out var handoff) && !handoff.Consumed && utcNow > handoff.ExpiresAtUtc;
        }
    }

    public WorldResult<PlayerWorldState> UpdatePlayerState(
        string playerId,
        ulong fencingSessionId,
        Vector2 position,
        string? interiorId,
        bool updateSafeState)
    {
        lock (_gate)
        {
            var fencingError = ValidateFencingLocked(playerId, fencingSessionId, out var player);
            if (fencingError is not null)
            {
                return WorldResult<PlayerWorldState>.Fail(fencingError!.Value);
            }

            player!.Position = position;
            player.InteriorId = interiorId;
            if (updateSafeState)
            {
                player.SetSafeState(player.District, player.InstanceId, position, interiorId);
            }

            return WorldResult<PlayerWorldState>.Ok(player.ToState());
        }
    }

    public WorldResult<T> ExecuteWithFencing<T>(string playerId, ulong fencingSessionId, Func<PlayerWorldState, T> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_gate)
        {
            var fencingError = ValidateFencingLocked(playerId, fencingSessionId, out var player);
            if (fencingError is not null)
            {
                return WorldResult<T>.Fail(fencingError!.Value);
            }

            return WorldResult<T>.Ok(action(player!.ToState()));
        }
    }

    public bool TryValidateFencing(string playerId, ulong fencingSessionId, out WorldError error)
    {
        lock (_gate)
        {
            var fencingError = ValidateFencingLocked(playerId, fencingSessionId, out _);
            error = fencingError ?? WorldError.None;
            return fencingError is null;
        }
    }

    public PlayerWorldState? GetPlayer(string playerId)
    {
        lock (_gate)
        {
            return _players.TryGetValue(playerId, out var player) ? player.ToState() : null;
        }
    }

    public WorldInstanceSnapshot? GetInstance(string instanceId)
    {
        lock (_gate)
        {
            return _instances.TryGetValue(instanceId, out var instance) ? instance.ToSnapshot(instance.PlayerLimit) : null;
        }
    }

    public IReadOnlyList<WorldInstanceSnapshot> GetDistrictInstances(DistrictKey district)
    {
        lock (_gate)
        {
            return _districts.TryGetValue(district, out var state)
                ? state.Instances.Select(i => i.ToSnapshot(i.PlayerLimit)).ToArray()
                : Array.Empty<WorldInstanceSnapshot>();
        }
    }

    public IReadOnlyList<PlayerWorldState> GetInstancePlayers(string instanceId)
    {
        lock (_gate)
        {
            if (!_instances.TryGetValue(instanceId, out var instance))
            {
                return Array.Empty<PlayerWorldState>();
            }

            return instance.Players
                .Select(id => _players[id].ToState())
                .OrderBy(p => p.PlayerId, StringComparer.Ordinal)
                .ToArray();
        }
    }

    private static ulong NextFencing(ulong current) => current + 1UL;

    private DistrictState GetOrCreateDistrict(DistrictKey district)
    {
        if (_districts.TryGetValue(district, out var state))
        {
            return state;
        }

        state = new DistrictState(district);
        _districts.Add(district, state);
        return state;
    }

    private InstanceState CreateInstance(DistrictState district, string nodeId, string endpointUrl)
    {
        var index = district.NextInstanceIndex++;
        var instance = new InstanceState
        {
            InstanceId = $"{district.Key.Id}:i{index}",
            District = district.Key,
            Index = index,
            Status = WorldInstanceStatus.Sleeping,
            OwnerNodeId = nodeId,
            EndpointUrl = endpointUrl,
        };
        district.Instances.Add(instance);
        _instances.Add(instance.InstanceId, instance);
        return instance;
    }

    private static bool UpdateSleepState(InstanceState instance)
    {
        if (instance.Players.Count == 0 && instance.IncomingPlayers.Count == 0)
        {
            instance.Status = WorldInstanceStatus.Sleeping;
            return true;
        }

        return false;
    }

    private HandoffRollbackOutcome RollbackHandoffLocked(PendingHandoff handoff, bool restorePriorFencing)
    {
        handoff.Consumed = true;
        _handoffs.Remove(handoff.TransferId);

        var target = _instances[handoff.TargetInstanceId];
        target.IncomingPlayers.Remove(handoff.PlayerId);
        var targetWentToSleep = UpdateSleepState(target);

        var source = _instances[handoff.SourceInstanceId];
        var sourceWokeUp = source.Status == WorldInstanceStatus.Sleeping;

        if (_players.TryGetValue(handoff.PlayerId, out var player) && ReferenceEquals(player.PendingHandoff, handoff))
        {
            source.Players.Add(player.PlayerId);
            source.Status = WorldInstanceStatus.Active;
            player.District = handoff.SourceDistrict;
            player.InstanceId = source.InstanceId;
            player.Position = player.LastSafePosition;
            player.InteriorId = player.LastSafeInteriorId;
            player.IsInTransit = false;
            player.PendingHandoff = null;
            if (restorePriorFencing)
            {
                player.FencingSessionId = handoff.PriorFencingSessionId;
            }

            _activePlayerCount++;
        }

        return new HandoffRollbackOutcome(
            handoff.PlayerId,
            source.ToSnapshot(source.PlayerLimit),
            target.ToSnapshot(target.PlayerLimit),
            sourceWokeUp,
            targetWentToSleep,
            player?.ToState());
    }

    private WorldError? ValidateFencingLocked(string playerId, ulong fencingSessionId, out PlayerRecord? player)
    {
        if (!_players.TryGetValue(playerId, out player) || string.IsNullOrEmpty(player.InstanceId))
        {
            return new WorldError(ErrorCode.NotFound, "Player is not in the world.");
        }

        if (player.IsInTransit || player.FencingSessionId != fencingSessionId)
        {
            return new WorldError(ErrorCode.StaleFencingSession, "Command fencing session is stale or player is in transit.");
        }

        return null;
    }

    private sealed class DistrictState
    {
        public DistrictState(DistrictKey key)
        {
            Key = key;
        }

        public DistrictKey Key { get; }
        public int NextInstanceIndex { get; set; }
        public List<InstanceState> Instances { get; } = new();
    }

    private sealed class InstanceState
    {
        public required string InstanceId { get; init; }
        public required DistrictKey District { get; init; }
        public required int Index { get; init; }
        public WorldInstanceStatus Status { get; set; }
        public string OwnerNodeId { get; set; } = string.Empty;
        public string EndpointUrl { get; set; } = string.Empty;
        public int PlayerLimit { get; set; } = 50;
        public HashSet<string> Players { get; } = new(StringComparer.Ordinal);
        public HashSet<string> IncomingPlayers { get; } = new(StringComparer.Ordinal);

        public int AvailableSlots(int limit)
        {
            PlayerLimit = limit;
            return limit <= 0
                ? int.MaxValue
                : Math.Max(0, limit - Players.Count - IncomingPlayers.Count);
        }

        public WorldInstanceSnapshot ToSnapshot(int limit) => new(
            InstanceId,
            District,
            Index,
            Status,
            Players.Count,
            IncomingPlayers.Count,
            Math.Max(0, limit),
            OwnerNodeId,
            EndpointUrl);
    }

    private sealed class PlayerRecord
    {
        public required string PlayerId { get; init; }
        public DistrictKey District { get; set; }
        public string InstanceId { get; set; } = string.Empty;
        public Vector2 Position { get; set; }
        public string? InteriorId { get; set; }
        public ulong FencingSessionId { get; set; }
        public bool IsInTransit { get; set; }
        public PendingHandoff? PendingHandoff { get; set; }
        public DistrictKey LastSafeDistrict { get; set; }
        public string LastSafeInstanceId { get; set; } = string.Empty;
        public Vector2 LastSafePosition { get; set; }
        public string? LastSafeInteriorId { get; set; }

        public void SetSafeState(DistrictKey district, string instanceId, Vector2 position, string? interiorId)
        {
            LastSafeDistrict = district;
            LastSafeInstanceId = instanceId;
            LastSafePosition = position;
            LastSafeInteriorId = interiorId;
        }

        public PlayerWorldState ToState() => new(
            PlayerId,
            District,
            InstanceId,
            Position,
            InteriorId,
            FencingSessionId,
            IsInTransit,
            LastSafeDistrict,
            LastSafeInstanceId,
            LastSafePosition,
            LastSafeInteriorId);
    }

    private sealed class PendingHandoff
    {
        public required string TransferId { get; init; }
        public required byte[] TokenBytes { get; init; }
        public required string PlayerId { get; init; }
        public required DistrictKey SourceDistrict { get; init; }
        public required string SourceInstanceId { get; init; }
        public required DistrictKey TargetDistrict { get; init; }
        public required string TargetInstanceId { get; init; }
        public required ulong PriorFencingSessionId { get; init; }
        public required ulong FencingSessionId { get; init; }
        public required DateTimeOffset ExpiresAtUtc { get; init; }
        public required bool CreatedTargetInstance { get; init; }
        public Vector2? TargetSpawnPoint { get; init; }
        public bool Consumed { get; set; }
    }
}

public sealed record JoinOutcome(
    PlayerWorldState Player,
    WorldInstanceSnapshot Instance,
    bool InstanceCreated,
    bool WokeUp);

public sealed record LeaveOutcome(
    PlayerWorldState Player,
    WorldInstanceSnapshot Instance,
    bool WentToSleep);

public sealed record HandoffStartOutcome(
    HandoffTicket Ticket,
    WorldInstanceSnapshot SourceInstance,
    WorldInstanceSnapshot TargetInstance,
    bool SourceWentToSleep,
    bool TargetWokeUp);

public sealed record HandoffCompleteOutcome(
    PlayerWorldState Player,
    WorldInstanceSnapshot TargetInstance,
    string SourceInstanceId);

public sealed record HandoffRollbackOutcome(
    string PlayerId,
    WorldInstanceSnapshot SourceInstance,
    WorldInstanceSnapshot TargetInstance,
    bool SourceWokeUp,
    bool TargetWentToSleep,
    PlayerWorldState? Player);
