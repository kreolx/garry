using System.Globalization;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Hogsmeade.Server.Modules.World;

public sealed class RedisWorldCatalog : IWorldCatalog
{
    private readonly IConnectionMultiplexer _redis;
    private readonly string _prefix;
    private readonly int _database;

    public RedisWorldCatalog(IConnectionMultiplexer redis, IOptions<WorldOptions> options, int database = -1)
    {
        _redis = redis ?? throw new ArgumentNullException(nameof(redis));
        _prefix = string.IsNullOrWhiteSpace(options.Value.RedisKeyPrefix) ? "hogsmeade:world" : options.Value.RedisKeyPrefix.TrimEnd(':');
        _database = database;
    }

    public async Task RegisterOrUpdateInstanceAsync(WorldInstanceCatalogEntry instance, TimeSpan ttl, CancellationToken cancellationToken = default)
    {
        var db = _redis.GetDatabase(_database);
        RedisKey[] keys =
        [
            InstanceRedisKey(instance.InstanceId),
            DistrictRedisKey(instance.District),
        ];
        RedisValue[] values =
        [
            instance.InstanceId,
            instance.District.ToId(),
            instance.Index,
            (int)instance.Status,
            instance.PlayerCount,
            instance.OwnerNodeId,
            instance.EndpointUrl,
            instance.HeartbeatUnixMs,
            (long)Math.Max(1, ttl.TotalSeconds),
        ];
        await db.ScriptEvaluateAsync(HeartbeatInstanceScript, keys, values).ConfigureAwait(false);
    }

    public async Task RemoveInstanceAsync(string instanceId, CancellationToken cancellationToken = default)
    {
        var db = _redis.GetDatabase(_database);
        RedisKey[] keys = [InstanceRedisKey(instanceId), DistrictIndexPrefix];
        RedisValue[] values = [instanceId];
        await db.ScriptEvaluateAsync(RemoveInstanceScript, keys, values).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<WorldInstanceCatalogEntry>> GetDistrictInstancesAsync(DistrictKey district, CancellationToken cancellationToken = default)
    {
        var db = _redis.GetDatabase(_database);
        var members = await db.SetMembersAsync(DistrictRedisKey(district)).ConfigureAwait(false);
        if (members.Length == 0)
        {
            return Array.Empty<WorldInstanceCatalogEntry>();
        }

        var batch = db.CreateBatch();
        var tasks = members
            .Where(m => m.HasValue)
            .Select(m => (Id: m.ToString(), Task: batch.HashGetAllAsync(InstanceRedisKey(m.ToString()))))
            .ToArray();
        batch.Execute();

        var entries = new List<WorldInstanceCatalogEntry>(tasks.Length);
        foreach (var (id, task) in tasks)
        {
            var fields = await task.ConfigureAwait(false);
            if (fields.Length > 0 && TryParseInstance(id, fields, out var entry))
            {
                entries.Add(entry);
            }
        }

        return entries.OrderBy(e => e.Index).ToArray();
    }

    public async Task UpsertPlayerPresenceAsync(PlayerPresenceEntry presence, CancellationToken cancellationToken = default)
    {
        var db = _redis.GetDatabase(_database);
        RedisKey[] keys = [PresenceRedisKey(presence.PlayerId), InstancePlayersPrefix];
        RedisValue[] values =
        [
            presence.PlayerId,
            presence.District.ToId(),
            presence.InstanceId,
            presence.PosX,
            presence.PosY,
            presence.InteriorId ?? string.Empty,
            presence.FencingSessionId.ToString(CultureInfo.InvariantCulture),
            presence.IsInTransit ? 1 : 0,
            presence.UpdatedAtUnixMs,
            PresenceTtlSeconds,
        ];
        await db.ScriptEvaluateAsync(UpsertPresenceScript, keys, values).ConfigureAwait(false);
    }

    public async Task RemovePlayerPresenceAsync(string playerId, CancellationToken cancellationToken = default)
    {
        var db = _redis.GetDatabase(_database);
        RedisKey[] keys = [PresenceRedisKey(playerId), InstancePlayersPrefix];
        RedisValue[] values = [playerId];
        await db.ScriptEvaluateAsync(RemovePresenceScript, keys, values).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PlayerPresenceEntry>> GetInstancePresenceAsync(string instanceId, CancellationToken cancellationToken = default)
    {
        var db = _redis.GetDatabase(_database);
        var members = await db.SetMembersAsync(InstancePlayersRedisKey(instanceId)).ConfigureAwait(false);
        if (members.Length == 0)
        {
            return Array.Empty<PlayerPresenceEntry>();
        }

        var batch = db.CreateBatch();
        var tasks = members
            .Where(m => m.HasValue)
            .Select(m => (Id: m.ToString(), Task: batch.HashGetAllAsync(PresenceRedisKey(m.ToString()))))
            .ToArray();
        batch.Execute();

        var entries = new List<PlayerPresenceEntry>(tasks.Length);
        foreach (var (id, task) in tasks)
        {
            var fields = await task.ConfigureAwait(false);
            if (fields.Length > 0 && TryParsePresence(id, fields, out var entry) && !entry.IsInTransit)
            {
                entries.Add(entry);
            }
        }

        return entries.OrderBy(e => e.PlayerId, StringComparer.Ordinal).ToArray();
    }

    public Task<bool> TryAcquireOwnershipAsync(string instanceId, string ownerNodeId, TimeSpan ttl, CancellationToken cancellationToken = default)
    {
        var db = _redis.GetDatabase(_database);
        return db.LockTakeAsync(LockRedisKey(instanceId), ownerNodeId, ttl > TimeSpan.Zero ? ttl : TimeSpan.FromSeconds(30));
    }

    public Task ReleaseOwnershipAsync(string instanceId, string ownerNodeId, CancellationToken cancellationToken = default)
    {
        var db = _redis.GetDatabase(_database);
        return db.LockReleaseAsync(LockRedisKey(instanceId), ownerNodeId);
    }

    internal RedisKey InstanceRedisKey(string instanceId) => $"{_prefix}:instance:{instanceId}";
    internal RedisKey DistrictRedisKey(DistrictKey district) => $"{_prefix}:district:{district.Id}:instances";
    internal RedisKey PresenceRedisKey(string playerId) => $"{_prefix}:presence:{playerId}";
    internal RedisKey InstancePlayersRedisKey(string instanceId) => $"{_prefix}:instance_players:{instanceId}";
    internal RedisKey LockRedisKey(string instanceId) => $"{_prefix}:lock:{instanceId}";
    internal RedisKey DistrictIndexPrefix => $"{_prefix}:district:";
    internal RedisKey InstancePlayersPrefix => $"{_prefix}:instance_players:";

    private const int PresenceTtlSeconds = 120;

    internal const string HeartbeatInstanceScript =
        """
        redis.call('HSET', KEYS[1],
            'district', ARGV[2],
            'index', ARGV[3],
            'status', ARGV[4],
            'players', ARGV[5],
            'owner', ARGV[6],
            'endpoint', ARGV[7],
            'heartbeat', ARGV[8])
        redis.call('SADD', KEYS[2], ARGV[1])
        local ttl = tonumber(ARGV[9])
        redis.call('EXPIRE', KEYS[1], ttl)
        redis.call('EXPIRE', KEYS[2], ttl)
        return 1
        """;

    internal const string RemoveInstanceScript =
        """
        local district = redis.call('HGET', KEYS[1], 'district')
        if district then
            redis.call('SREM', KEYS[2] .. district .. ':instances', ARGV[1])
        end
        redis.call('DEL', KEYS[1])
        return 1
        """;

    internal const string UpsertPresenceScript =
        """
        local oldInstance = redis.call('HGET', KEYS[1], 'instance')
        if oldInstance and oldInstance ~= ARGV[3] then
            redis.call('SREM', KEYS[2] .. oldInstance, ARGV[1])
        end
        redis.call('HSET', KEYS[1],
            'district', ARGV[2],
            'instance', ARGV[3],
            'x', ARGV[4],
            'y', ARGV[5],
            'interior', ARGV[6],
            'fencing', ARGV[7],
            'transit', ARGV[8],
            'updated', ARGV[9])
        redis.call('SADD', KEYS[2] .. ARGV[3], ARGV[1])
        local ttl = tonumber(ARGV[10])
        redis.call('EXPIRE', KEYS[1], ttl)
        redis.call('EXPIRE', KEYS[2] .. ARGV[3], ttl)
        return 1
        """;

    internal const string RemovePresenceScript =
        """
        local instance = redis.call('HGET', KEYS[1], 'instance')
        if instance then
            redis.call('SREM', KEYS[2] .. instance, ARGV[1])
        end
        redis.call('DEL', KEYS[1])
        return 1
        """;

    private static bool TryParseInstance(string id, HashEntry[] fields, out WorldInstanceCatalogEntry entry)
    {
        var map = fields.ToDictionary(f => f.Name.ToString(), f => f.Value.ToString(), StringComparer.Ordinal);
        if (!map.TryGetValue("district", out var districtRaw) ||
            !map.TryGetValue("index", out var indexRaw) ||
            !int.TryParse(indexRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
        {
            entry = null!;
            return false;
        }

        DistrictKey district;
        try
        {
            district = DistrictKey.Parse(districtRaw);
        }
        catch (FormatException)
        {
            entry = null!;
            return false;
        }

        _ = int.TryParse(map.GetValueOrDefault("status"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var status);
        _ = int.TryParse(map.GetValueOrDefault("players"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var players);
        _ = long.TryParse(map.GetValueOrDefault("heartbeat"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var heartbeat);

        entry = new WorldInstanceCatalogEntry(
            id,
            district,
            index,
            Enum.IsDefined(typeof(WorldInstanceStatus), status) ? (WorldInstanceStatus)status : WorldInstanceStatus.Active,
            players,
            map.GetValueOrDefault("owner", string.Empty),
            map.GetValueOrDefault("endpoint", string.Empty),
            heartbeat);
        return true;
    }

    private static bool TryParsePresence(string id, HashEntry[] fields, out PlayerPresenceEntry entry)
    {
        var map = fields.ToDictionary(f => f.Name.ToString(), f => f.Value.ToString(), StringComparer.Ordinal);
        if (!map.TryGetValue("district", out var districtRaw) ||
            !map.TryGetValue("instance", out var instanceRaw) ||
            !ulong.TryParse(map.GetValueOrDefault("fencing"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var fencing))
        {
            entry = null!;
            return false;
        }

        DistrictKey district;
        try
        {
            district = DistrictKey.Parse(districtRaw);
        }
        catch (FormatException)
        {
            entry = null!;
            return false;
        }

        _ = float.TryParse(map.GetValueOrDefault("x"), NumberStyles.Float, CultureInfo.InvariantCulture, out var x);
        _ = float.TryParse(map.GetValueOrDefault("y"), NumberStyles.Float, CultureInfo.InvariantCulture, out var y);
        _ = int.TryParse(map.GetValueOrDefault("transit"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var transit);
        _ = long.TryParse(map.GetValueOrDefault("updated"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var updated);

        entry = new PlayerPresenceEntry(
            id,
            district,
            instanceRaw,
            x,
            y,
            map.TryGetValue("interior", out var interior) && !string.IsNullOrEmpty(interior) ? interior : null,
            fencing,
            transit == 1,
            updated);
        return true;
    }
}
