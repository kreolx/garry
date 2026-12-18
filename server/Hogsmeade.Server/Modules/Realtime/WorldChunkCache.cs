using System.Collections.Concurrent;
using System.Numerics;
using Google.Protobuf;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.World;
using Hogsmeade.Server.Persistence.Entities;
using Hogsmeade.Server.Persistence.Stores;
using Microsoft.Extensions.Options;
using SnowDelta = Hogsmeade.Contracts.Protocol.SnowDelta;

namespace Hogsmeade.Server.Modules.Realtime;

public sealed class WorldChunkCache
{
    private readonly IChunkGenerator _chunkGenerator;
    private readonly IWorldPersistenceStore _persistenceStore;
    private readonly TimeProvider _timeProvider;
    private readonly RealtimeMetrics? _metrics;
    private readonly long _worldSeed;
    private readonly uint _generatorVersion;
    private readonly float _colliderCellSize;
    private readonly int _maxRecentRestoresPerChunk;

    private readonly BoundedLruCache<(int X, int Y), ChunkDescriptor> _baseChunks;
    private readonly BoundedLruCache<(int X, int Y), ChunkColliderIndex> _colliderIndexes;
    private readonly BoundedLruCache<string, IReadOnlyList<CollisionRect>> _interiorColliders;
    private readonly BoundedLruCache<(int X, int Y), IReadOnlyList<CollisionRect>> _colliderCache;
    private readonly BoundedLruCache<(int X, int Y), ByteString> _baseChunkPayloads;
    private readonly ConcurrentDictionary<(int X, int Y), ChunkOverlay> _overlays = new();
    private readonly BoundedLruCache<(int X, int Y), ChunkOverlay> _overlayLru;

    public WorldChunkCache(
        IChunkGenerator chunkGenerator,
        IWorldPersistenceStore persistenceStore,
        IOptions<WorldOptions> worldOptions,
        IOptions<RealtimeOptions> realtimeOptions,
        TimeProvider timeProvider,
        RealtimeMetrics? metrics = null)
    {
        _chunkGenerator = chunkGenerator;
        _persistenceStore = persistenceStore;
        _timeProvider = timeProvider;
        _metrics = metrics;
        _worldSeed = worldOptions.Value.WorldSeed;
        _generatorVersion = worldOptions.Value.GeneratorVersion;
        var opts = realtimeOptions.Value;
        _colliderCellSize = Math.Max(32f, opts.ColliderCellSizePx);
        _maxRecentRestoresPerChunk = Math.Max(4, opts.MaxRecentSnowRestoresPerChunk);

        var chunkCapacity = Math.Max(4, opts.ChunkCacheCapacity);
        _baseChunks = CreateLru<(int X, int Y), ChunkDescriptor>(chunkCapacity, "base");
        _colliderIndexes = CreateLru<(int X, int Y), ChunkColliderIndex>(chunkCapacity, "collider_index");
        _colliderCache = CreateLru<(int X, int Y), IReadOnlyList<CollisionRect>>(chunkCapacity, "colliders");
        _baseChunkPayloads = CreateLru<(int X, int Y), ByteString>(chunkCapacity, "payload");
        _interiorColliders = CreateLru<string, IReadOnlyList<CollisionRect>>(Math.Max(4, opts.InteriorColliderCacheCapacity), "interior");
        _overlayLru = new BoundedLruCache<(int X, int Y), ChunkOverlay>(chunkCapacity, onEvicted: EvictOverlayIfClean);
    }

    public long WorldSeed => _worldSeed;
    public uint GeneratorVersion => _generatorVersion;
    public int BaseChunkCacheCount => _baseChunks.Count;
    public int OverlayCacheCount => _overlays.Count;
    public int OverlayLruCapacity => _overlayLru.Capacity;
    public int OverlayLruCount => _overlayLru.Count;

    private BoundedLruCache<TKey, TValue> CreateLru<TKey, TValue>(int capacity, string tier) where TKey : notnull =>
        new(capacity, onEvicted: (_, _) => _metrics?.ChunkCacheEvictions.Add(1, new KeyValuePair<string, object?>("cache", tier)));

    public ChunkDescriptor GetBaseChunk(int chunkX, int chunkY) =>
        _baseChunks.GetOrAdd((chunkX, chunkY), key => _chunkGenerator.Generate(_worldSeed, _generatorVersion, key.X, key.Y));

    public IReadOnlyList<CollisionRect> GetChunkColliders(int chunkX, int chunkY) =>
        _colliderCache.GetOrAdd((chunkX, chunkY), key => GetBaseChunk(key.X, key.Y).Collisions.ToArray());

    public bool IsCircleFreeOutdoor(Vector2 center, float radius)
    {
        var minChunk = WorldMath.ChunkFromWorld(center.X - radius, center.Y - radius);
        var maxChunk = WorldMath.ChunkFromWorld(center.X + radius, center.Y + radius);
        for (var cx = minChunk.ChunkX; cx <= maxChunk.ChunkX; cx++)
        {
            for (var cy = minChunk.ChunkY; cy <= maxChunk.ChunkY; cy++)
            {
                if (!WorldTopology.IsPlayableChunk(cx, cy))
                {
                    return false;
                }

                var baseChunk = GetBaseChunk(cx, cy);
                var index = _colliderIndexes.GetOrAdd((cx, cy), _ => new ChunkColliderIndex(baseChunk, _colliderCellSize));
                if (!index.IsCircleFree(center.X, center.Y, radius))
                {
                    return false;
                }
            }
        }

        return true;
    }

    public void CollectOutdoorColliders(Vector2 start, Vector2 end, float radius, List<CollisionRect> results)
    {
        results.Clear();
        var minX = MathF.Min(start.X, end.X) - radius;
        var minY = MathF.Min(start.Y, end.Y) - radius;
        var maxX = MathF.Max(start.X, end.X) + radius;
        var maxY = MathF.Max(start.Y, end.Y) + radius;
        var minChunk = WorldMath.ChunkFromWorld(minX, minY);
        var maxChunk = WorldMath.ChunkFromWorld(maxX, maxY);

        for (var cx = minChunk.ChunkX; cx <= maxChunk.ChunkX; cx++)
        {
            for (var cy = minChunk.ChunkY; cy <= maxChunk.ChunkY; cy++)
            {
                if (!WorldTopology.IsPlayableChunk(cx, cy))
                {
                    continue;
                }

                var baseChunk = GetBaseChunk(cx, cy);
                var index = _colliderIndexes.GetOrAdd((cx, cy), _ => new ChunkColliderIndex(baseChunk, _colliderCellSize));
                index.Collect(new Aabb(minX, minY, maxX - minX, maxY - minY), results);
            }
        }
    }

    public Vector2 MoveCircleOutdoor(Vector2 position, Vector2 delta, float radius, List<CollisionRect> scratch)
    {
        if (delta.LengthSquared() <= 1e-8f)
        {
            return position;
        }

        var steps = Math.Max(1, (int)MathF.Ceiling(delta.Length() / 8f));
        var step = delta / steps;
        var current = position;
        for (var i = 0; i < steps; i++)
        {
            var before = current;
            var end = current + step;
            CollectOutdoorColliders(current, end, radius, scratch);
            var moved = WorldCollision.MoveCircle(current, step, radius, scratch, 8f);
            current = WorldTopology.ResolveOutdoorPosition(before, moved, radius);
        }

        return current;
    }

    public async Task<ByteString> GetChunkPayloadAsync(int chunkX, int chunkY, CancellationToken cancellationToken = default)
    {
        var overlay = await GetOrLoadOverlayAsync(chunkX, chunkY, cancellationToken).ConfigureAwait(false);
        var nowMs = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        lock (overlay.Gate)
        {
            PurgeExpiredLocked(overlay, nowMs);
            if (overlay.Deltas.Count == 0)
            {
                var baseChunk = GetBaseChunk(chunkX, chunkY);
                return _baseChunkPayloads.GetOrAdd((chunkX, chunkY), _ => CreateWireChunk(baseChunk).ToByteString());
            }

            if (overlay.CachedPayload is not null && overlay.CachedPayloadVersion == overlay.Version)
            {
                return overlay.CachedPayload;
            }

            var merged = CreateWireChunk(SnowRules.WithSnowDeltas(GetBaseChunk(chunkX, chunkY), overlay.Deltas.Values));
            var payload = merged.ToByteString();
            overlay.CachedPayload = payload;
            overlay.CachedPayloadVersion = overlay.Version;
            return payload;
        }
    }

    public bool HasAnyDeltas(int chunkX, int chunkY) =>
        _overlays.TryGetValue((chunkX, chunkY), out var overlay) && overlay.Deltas.Count > 0;

    public async Task<ChunkDescriptor> GetChunkWithSnowAsync(int chunkX, int chunkY, CancellationToken cancellationToken = default)
    {
        var overlay = await GetOrLoadOverlayAsync(chunkX, chunkY, cancellationToken).ConfigureAwait(false);
        var nowMs = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        List<SnowDelta> active;
        lock (overlay.Gate)
        {
            PurgeExpiredLocked(overlay, nowMs);
            active = overlay.Deltas.Values.Select(d => d.Clone()).ToList();
        }

        return CreateWireChunk(SnowRules.WithSnowDeltas(GetBaseChunk(chunkX, chunkY), active));
    }

    public static ChunkDescriptor CreateWireChunk(ChunkDescriptor source)
    {
        var clone = source.Clone();
        foreach (var decor in clone.Decor)
        {
            decor.Collision = null;
        }

        foreach (var interior in clone.Interiors)
        {
            foreach (var decor in interior.Decor)
            {
                decor.Collision = null;
            }
        }

        return clone;
    }

    public SnowTileState ResolveSnowState(int chunkX, int chunkY, int localX, int localY, long nowUnixMs)
    {
        var baseChunk = GetBaseChunk(chunkX, chunkY);
        if (!_overlays.TryGetValue((chunkX, chunkY), out var overlay))
        {
            return SnowRules.GetBaseSnowState(baseChunk, localX, localY);
        }

        lock (overlay.Gate)
        {
            if (overlay.Deltas.TryGetValue((localX, localY), out var delta) && !IsExpired(delta, nowUnixMs))
            {
                return delta.State;
            }
        }

        return SnowRules.GetBaseSnowState(baseChunk, localX, localY);
    }

    public long GetNextSnowCycle(int chunkX, int chunkY, int localX, int localY)
    {
        while (true)
        {
            var overlay = GetOrCreateOverlay(chunkX, chunkY);
            lock (overlay.Gate)
            {
                if (Volatile.Read(ref overlay.Evicted) != 0)
                {
                    continue;
                }

                var key = (localX, localY);
                overlay.Cycles[key] = overlay.Cycles.GetValueOrDefault(key) + 1;
                return overlay.Cycles[key];
            }
        }
    }

    public void ApplySnowDelta(int chunkX, int chunkY, SnowDelta delta)
    {
        var stamped = delta.Clone();
        stamped.ChunkX = chunkX;
        stamped.ChunkY = chunkY;
        while (true)
        {
            var overlay = GetOrCreateOverlay(chunkX, chunkY);
            lock (overlay.Gate)
            {
                if (Volatile.Read(ref overlay.Evicted) != 0)
                {
                    continue;
                }

                overlay.Deltas[(stamped.Tile.X, stamped.Tile.Y)] = stamped;
                overlay.RecentRestores.RemoveAll(r => r.Delta.Tile.X == stamped.Tile.X && r.Delta.Tile.Y == stamped.Tile.Y);
                overlay.DirtyTiles.Add((stamped.Tile.X, stamped.Tile.Y));
                overlay.Version++;
                return;
            }
        }
    }

    public void GetSnowDeltasInRadius(Vector2 center, float radius, SnowVersionTracker? tracker, List<SnowDelta> results)
    {
        results.Clear();
        var (minCx, minCy) = WorldMath.ChunkFromWorld(center.X - radius, center.Y - radius);
        var (maxCx, maxCy) = WorldMath.ChunkFromWorld(center.X + radius, center.Y + radius);
        var nowMs = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();

        for (var cx = minCx; cx <= maxCx; cx++)
        {
            for (var cy = minCy; cy <= maxCy; cy++)
            {
                if (!_overlays.TryGetValue((cx, cy), out var overlay))
                {
                    continue;
                }

                lock (overlay.Gate)
                {
                    PurgeExpiredLocked(overlay, nowMs);
                    var since = tracker?.GetBaseline(cx, cy) ?? 0UL;
                    var versionRegressed = tracker is not null && overlay.Version < since;
                    if (tracker is not null && overlay.Version <= since && !versionRegressed)
                    {
                        continue;
                    }

                    foreach (var delta in overlay.Deltas.Values)
                    {
                        if (!IsExpired(delta, nowMs))
                        {
                            results.Add(delta.Clone());
                        }
                    }

                    if (tracker is not null && !versionRegressed)
                    {
                        foreach (var restore in overlay.RecentRestores)
                        {
                            if (restore.Version > since)
                            {
                                results.Add(restore.Delta.Clone());
                            }
                        }
                    }

                    tracker?.SetAndUpdate(cx, cy, overlay.Version);
                }
            }
        }
    }

    public List<(int ChunkX, int ChunkY, SnowDelta Delta)> CollectExpiredRestores(long nowUnixMs)
    {
        var restored = new List<(int, int, SnowDelta)>();
        foreach (var (key, overlay) in _overlays)
        {
            lock (overlay.Gate)
            {
                List<(int X, int Y)>? expired = null;
                foreach (var (tile, delta) in overlay.Deltas)
                {
                    if (IsExpired(delta, nowUnixMs))
                    {
                        expired ??= new List<(int, int)>();
                        expired.Add(tile);
                    }
                }

                if (expired is null)
                {
                    continue;
                }

                foreach (var tile in expired)
                {
                    overlay.Deltas.Remove(tile);
                    overlay.DirtyTiles.Add(tile);
                    overlay.Version++;
                    var tombstone = new SnowDelta
                    {
                        Tile = new TileCoord { X = tile.X, Y = tile.Y },
                        State = SnowTileState.Deep,
                        ClearedPermyriad = 0,
                        UpdatedServerTick = 0,
                        RestoreAfterUnixMs = 0,
                        ChunkX = key.X,
                        ChunkY = key.Y,
                    };
                    AddRestoreTombstoneLocked(overlay, overlay.Version, tombstone);
                    restored.Add((key.X, key.Y, tombstone));
                }
            }
        }

        return restored;
    }

    public async Task FlushDirtySnowAsync(CancellationToken cancellationToken = default)
    {
        foreach (var (key, overlay) in _overlays)
        {
            List<(int X, int Y)> dirty;
            lock (overlay.Gate)
            {
                if (overlay.DirtyTiles.Count == 0)
                {
                    continue;
                }

                dirty = overlay.DirtyTiles.ToList();
            }

            var records = new List<SnowDeltaRecord>(dirty.Count);
            lock (overlay.Gate)
            {
                foreach (var tile in dirty)
                {
                    if (overlay.Deltas.TryGetValue(tile, out var delta))
                    {
                        records.Add(new SnowDeltaRecord(
                            _worldSeed,
                            (int)_generatorVersion,
                            key.X,
                            key.Y,
                            tile.X,
                            tile.Y,
                            ToEntityState(delta.State),
                            (int)delta.ClearedPermyriad,
                            _timeProvider.GetUtcNow(),
                            delta.RestoreAfterUnixMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(delta.RestoreAfterUnixMs) : null));
                    }
                    else
                    {
                        records.Add(new SnowDeltaRecord(
                            _worldSeed,
                            (int)_generatorVersion,
                            key.X,
                            key.Y,
                            tile.X,
                            tile.Y,
                            SnowCoverState.Deep,
                            0,
                            _timeProvider.GetUtcNow(),
                            null));
                    }
                }
            }

            await _persistenceStore.SaveSnowDeltasAsync(records, cancellationToken).ConfigureAwait(false);
            lock (overlay.Gate)
            {
                foreach (var tile in dirty)
                {
                    overlay.DirtyTiles.Remove(tile);
                }
            }
        }

        TrimOverlaysToCapacity();
    }

    public int TrimOverlaysToCapacity()
    {
        if (_overlays.Count <= _overlayLru.Capacity)
        {
            return 0;
        }

        var evicted = 0;
        var ordered = _overlayLru.GetLRUKeys();
        var inLru = new HashSet<(int X, int Y)>(ordered);
        foreach (var key in _overlays.Keys)
        {
            if (!inLru.Contains(key))
            {
                ordered.Insert(0, key);
            }
        }

        foreach (var key in ordered)
        {
            if (_overlays.Count <= _overlayLru.Capacity)
            {
                break;
            }

            if (_overlays.TryGetValue(key, out var overlay) && TryEvictOverlay(key, overlay))
            {
                evicted++;
            }
        }

        return evicted;
    }

    public bool IsOverlayCached(int chunkX, int chunkY) => _overlays.ContainsKey((chunkX, chunkY));

    public async Task<PlayerCheckpointRecord?> LoadCheckpointAsync(Guid playerId, CancellationToken cancellationToken = default) =>
        await _persistenceStore.LoadPlayerCheckpointAsync(playerId, cancellationToken).ConfigureAwait(false);

    public Task SaveCheckpointAsync(PlayerCheckpointRecord checkpoint, CancellationToken cancellationToken = default) =>
        _persistenceStore.SavePlayerCheckpointAsync(checkpoint, cancellationToken);

    public DoorDescriptor? FindOutdoorDoor(DistrictKey district, string doorId)
    {
        _ = district;
        if (!TryParseAnchoredId(doorId, "door_", out var chunkX, out var chunkY) || !WorldTopology.IsPlayableChunk(chunkX, chunkY))
        {
            return null;
        }

        return GetBaseChunk(chunkX, chunkY).Doors.FirstOrDefault(d => d.DoorId == doorId);
    }

    public InteriorDescriptor? FindInterior(DistrictKey district, string interiorId)
    {
        _ = district;
        if (!TryParseAnchoredId(interiorId, "int_", out var chunkX, out var chunkY) || !WorldTopology.IsPlayableChunk(chunkX, chunkY))
        {
            return null;
        }

        return GetBaseChunk(chunkX, chunkY).Interiors.FirstOrDefault(i => i.InteriorId == interiorId);
    }

    public (int ChunkX, int ChunkY)? ResolveInteriorOwnerChunk(DistrictKey district, string interiorId)
    {
        var interior = FindInterior(district, interiorId);
        if (interior is null)
        {
            return null;
        }

        var fromReturn = WorldMath.ChunkFromWorld(interior.ReturnPoint.X, interior.ReturnPoint.Y);
        if (!WorldTopology.IsPlayableChunk(fromReturn.ChunkX, fromReturn.ChunkY))
        {
            return null;
        }

        if (TryParseAnchoredId(interiorId, "int_", out var idChunkX, out var idChunkY)
            && (idChunkX != fromReturn.ChunkX || idChunkY != fromReturn.ChunkY))
        {
            return null;
        }

        var ownerChunk = GetBaseChunk(fromReturn.ChunkX, fromReturn.ChunkY);
        var hasBuilding = ownerChunk.Buildings.Any(b => string.Equals(b.BuildingId, interior.BuildingId, StringComparison.Ordinal));
        var hasInterior = ownerChunk.Interiors.Any(i => string.Equals(i.InteriorId, interiorId, StringComparison.Ordinal));
        return hasBuilding && hasInterior ? fromReturn : null;
    }

    public bool TryResolveInteriorChunkRequest(
        DistrictKey district,
        string interiorId,
        int requestedChunkX,
        int requestedChunkY,
        out int resolvedChunkX,
        out int resolvedChunkY)
    {
        resolvedChunkX = 0;
        resolvedChunkY = 0;
        if (string.IsNullOrEmpty(interiorId) || ResolveInteriorOwnerChunk(district, interiorId) is not { } owner)
        {
            return false;
        }

        var isLocalOrigin = requestedChunkX == 0 && requestedChunkY == 0;
        var isOwner = requestedChunkX == owner.ChunkX && requestedChunkY == owner.ChunkY;
        if (!isLocalOrigin && !isOwner)
        {
            return false;
        }

        resolvedChunkX = owner.ChunkX;
        resolvedChunkY = owner.ChunkY;
        return true;
    }

    public IReadOnlyList<CollisionRect> GetInteriorColliders(string interiorId) =>
        _interiorColliders.GetOrAdd(interiorId, id =>
        {
            if (!TryParseAnchoredId(id, "int_", out var chunkX, out var chunkY) || !WorldTopology.IsPlayableChunk(chunkX, chunkY))
            {
                return Array.Empty<CollisionRect>();
            }

            var interior = GetBaseChunk(chunkX, chunkY).Interiors.FirstOrDefault(i => i.InteriorId == id);
            return (IReadOnlyList<CollisionRect>?)interior?.Collisions.ToArray() ?? Array.Empty<CollisionRect>();
        });

    public NpcDescriptor? FindOutdoorNpc(Vector2 nearPosition, string npcId)
    {
        var (cx, cy) = WorldMath.ChunkFromWorld(nearPosition.X, nearPosition.Y);
        for (var x = cx - 1; x <= cx + 1; x++)
        {
            for (var y = cy - 1; y <= cy + 1; y++)
            {
                if (!WorldTopology.IsPlayableChunk(x, y))
                {
                    continue;
                }

                var npc = GetBaseChunk(x, y).Npcs.FirstOrDefault(n => n.NpcId == npcId);
                if (npc is not null)
                {
                    return npc;
                }
            }
        }

        return null;
    }

    public DecorInstance? FindOutdoorDecor(Vector2 nearPosition, string decorId)
    {
        var (cx, cy) = WorldMath.ChunkFromWorld(nearPosition.X, nearPosition.Y);
        for (var x = cx - 1; x <= cx + 1; x++)
        {
            for (var y = cy - 1; y <= cy + 1; y++)
            {
                if (!WorldTopology.IsPlayableChunk(x, y))
                {
                    continue;
                }

                var decor = GetBaseChunk(x, y).Decor.FirstOrDefault(d => d.DecorId == decorId);
                if (decor is not null)
                {
                    return decor;
                }
            }
        }

        return null;
    }

    private ChunkOverlay GetOrCreateOverlay(int chunkX, int chunkY)
    {
        var key = (chunkX, chunkY);
        while (true)
        {
            var overlay = _overlays.GetOrAdd(key, _ => new ChunkOverlay());
            if (Volatile.Read(ref overlay.Evicted) != 0)
            {
                _overlays.TryRemove(new KeyValuePair<(int X, int Y), ChunkOverlay>(key, overlay));
                _overlayLru.RemoveIfMatches(key, overlay);
                continue;
            }

            _overlayLru.Set(key, overlay);
            if (Volatile.Read(ref overlay.Evicted) == 0)
            {
                return overlay;
            }

            _overlays.TryRemove(new KeyValuePair<(int X, int Y), ChunkOverlay>(key, overlay));
            _overlayLru.RemoveIfMatches(key, overlay);
        }
    }

    private async Task<ChunkOverlay> GetOrLoadOverlayAsync(int chunkX, int chunkY, CancellationToken cancellationToken)
    {
        while (true)
        {
            var overlay = GetOrCreateOverlay(chunkX, chunkY);
            if (Volatile.Read(ref overlay.Evicted) != 0)
            {
                _overlays.TryRemove(new KeyValuePair<(int X, int Y), ChunkOverlay>((chunkX, chunkY), overlay));
                continue;
            }

            if (Volatile.Read(ref overlay.Loaded) != 0)
            {
                return overlay;
            }

            await overlay.LoadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref overlay.Evicted) != 0)
                {
                    continue;
                }

                if (Volatile.Read(ref overlay.Loaded) == 0)
                {
                    lock (overlay.Gate)
                    {
                        overlay.Loading = true;
                    }

                    List<SnowDeltaRecord> persisted;
                    try
                    {
                        persisted = (await _persistenceStore.LoadSnowDeltasAsync(_worldSeed, chunkX, chunkY, cancellationToken).ConfigureAwait(false)).ToList();
                    }
                    finally
                    {
                        lock (overlay.Gate)
                        {
                            overlay.Loading = false;
                        }
                    }

                    var nowMs = _timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
                    lock (overlay.Gate)
                    {
                        foreach (var record in persisted)
                        {
                            if (record.RestoreAtUtc.HasValue && record.RestoreAtUtc.Value.ToUnixTimeMilliseconds() <= nowMs)
                            {
                                continue;
                            }

                            var localX = WorldMath.FloorMod(record.TileX, WorldMath.ChunkSizeTiles);
                            var localY = WorldMath.FloorMod(record.TileY, WorldMath.ChunkSizeTiles);
                            if (!SnowRules.IsSnowEligibleTile(GetBaseChunk(chunkX, chunkY), localX, localY)
                                || overlay.Deltas.ContainsKey((localX, localY)))
                            {
                                continue;
                            }

                            overlay.Deltas[(localX, localY)] = new SnowDelta
                            {
                                Tile = new TileCoord { X = localX, Y = localY },
                                State = FromEntityState(record.State),
                                ClearedPermyriad = (uint)Math.Clamp(record.ClearedPermyriad, 0, 10000),
                                RestoreAfterUnixMs = record.RestoreAtUtc?.ToUnixTimeMilliseconds() ?? 0,
                                ChunkX = chunkX,
                                ChunkY = chunkY,
                            };
                        }

                        if (overlay.Deltas.Count > 0 && overlay.Version == 0)
                        {
                            overlay.Version = 1;
                        }

                        Volatile.Write(ref overlay.Loaded, 1);
                    }
                }
            }
            finally
            {
                overlay.LoadGate.Release();
            }

            return overlay;
        }
    }

    private void EvictOverlayIfClean((int X, int Y) key, ChunkOverlay overlay) =>
        TryEvictOverlay(key, overlay);

    private bool TryEvictOverlay((int X, int Y) key, ChunkOverlay overlay)
    {
        lock (overlay.Gate)
        {
            if (overlay.DirtyTiles.Count > 0 || overlay.Loading || overlay.LoadGate.CurrentCount == 0 || Volatile.Read(ref overlay.Evicted) != 0)
            {
                return false;
            }

            Volatile.Write(ref overlay.Evicted, 1);
        }

        var removed = _overlays.TryRemove(new KeyValuePair<(int X, int Y), ChunkOverlay>(key, overlay));
        _overlayLru.RemoveIfMatches(key, overlay);
        if (removed)
        {
            _metrics?.ChunkCacheEvictions.Add(1, new KeyValuePair<string, object?>("cache", "overlay"));
        }

        return removed;
    }

    private void AddRestoreTombstoneLocked(ChunkOverlay overlay, ulong version, SnowDelta tombstone)
    {
        overlay.RecentRestores.RemoveAll(r => r.Delta.Tile.X == tombstone.Tile.X && r.Delta.Tile.Y == tombstone.Tile.Y);
        overlay.RecentRestores.Add(new SnowRestoreTombstone(version, tombstone));
        if (overlay.RecentRestores.Count > _maxRecentRestoresPerChunk)
        {
            overlay.RecentRestores.RemoveRange(0, overlay.RecentRestores.Count - _maxRecentRestoresPerChunk);
        }
    }

    private void PurgeExpiredLocked(ChunkOverlay overlay, long nowMs)
    {
        List<(int X, int Y)>? expired = null;
        foreach (var (tile, delta) in overlay.Deltas)
        {
            if (IsExpired(delta, nowMs))
            {
                expired ??= new List<(int, int)>();
                expired.Add(tile);
            }
        }

        if (expired is null)
        {
            return;
        }

        foreach (var tile in expired)
        {
            var key = (overlay.Deltas[tile].ChunkX, overlay.Deltas[tile].ChunkY);
            overlay.Deltas.Remove(tile);
            overlay.DirtyTiles.Add(tile);
            overlay.Version++;
            AddRestoreTombstoneLocked(overlay, overlay.Version, new SnowDelta
            {
                Tile = new TileCoord { X = tile.X, Y = tile.Y },
                State = SnowTileState.Deep,
                ClearedPermyriad = 0,
                RestoreAfterUnixMs = 0,
                ChunkX = key.Item1,
                ChunkY = key.Item2,
            });
        }
    }

    private static bool IsExpired(SnowDelta delta, long nowUnixMs) =>
        delta.RestoreAfterUnixMs > 0 && nowUnixMs >= delta.RestoreAfterUnixMs;

    private static bool TryParseAnchoredId(string id, string prefix, out int chunkX, out int chunkY)
    {
        chunkX = 0;
        chunkY = 0;
        if (string.IsNullOrEmpty(id) || !id.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var rest = id.AsSpan(prefix.Length);
        var separator = rest.IndexOf('_');
        if (separator <= 0)
        {
            return false;
        }

        if (!int.TryParse(rest[..separator], out var anchorX) || !int.TryParse(rest[(separator + 1)..], out var anchorY))
        {
            return false;
        }

        (chunkX, chunkY) = WorldMath.ChunkFromTile(anchorX, anchorY);
        return true;
    }

    private static SnowCoverState ToEntityState(SnowTileState state) => state switch
    {
        SnowTileState.Cleared => SnowCoverState.Cleared,
        SnowTileState.Trampled => SnowCoverState.Trampled,
        _ => SnowCoverState.Deep,
    };

    private static SnowTileState FromEntityState(SnowCoverState state) => state switch
    {
        SnowCoverState.Cleared => SnowTileState.Cleared,
        SnowCoverState.Trampled => SnowTileState.Trampled,
        _ => SnowTileState.Deep,
    };

    private sealed record SnowRestoreTombstone(ulong Version, SnowDelta Delta);

    private sealed class ChunkOverlay
    {
        public object Gate { get; } = new();
        public SemaphoreSlim LoadGate { get; } = new(1, 1);
        public int Loaded;
        public int Evicted;
        public bool Loading;
        public ulong Version;
        public ByteString? CachedPayload;
        public ulong CachedPayloadVersion;
        public Dictionary<(int X, int Y), SnowDelta> Deltas { get; } = new();
        public Dictionary<(int X, int Y), long> Cycles { get; } = new();
        public HashSet<(int X, int Y)> DirtyTiles { get; } = new();
        public List<SnowRestoreTombstone> RecentRestores { get; } = new();
    }

    private sealed class ChunkColliderIndex
    {
        private readonly Dictionary<(int X, int Y), CollisionRect[]> _cells = new();
        private readonly float _cellSize;

        public ChunkColliderIndex(ChunkDescriptor chunk, float cellSize)
        {
            _cellSize = cellSize;
            var buckets = new Dictionary<(int X, int Y), List<CollisionRect>>();
            foreach (var collision in chunk.Collisions)
            {
                var bounds = collision.Bounds;
                if (bounds.Width <= 0f || bounds.Height <= 0f)
                {
                    continue;
                }

                var minX = (int)MathF.Floor(bounds.X / cellSize);
                var maxX = (int)MathF.Floor((bounds.X + bounds.Width) / cellSize);
                var minY = (int)MathF.Floor(bounds.Y / cellSize);
                var maxY = (int)MathF.Floor((bounds.Y + bounds.Height) / cellSize);
                for (var x = minX; x <= maxX; x++)
                {
                    for (var y = minY; y <= maxY; y++)
                    {
                        if (!buckets.TryGetValue((x, y), out var list))
                        {
                            list = new List<CollisionRect>();
                            buckets[(x, y)] = list;
                        }

                        list.Add(collision);
                    }
                }
            }

            foreach (var (key, list) in buckets)
            {
                _cells[key] = list.ToArray();
            }
        }

        public bool IsCircleFree(float x, float y, float radius)
        {
            var minX = (int)MathF.Floor((x - radius) / _cellSize);
            var maxX = (int)MathF.Floor((x + radius) / _cellSize);
            var minY = (int)MathF.Floor((y - radius) / _cellSize);
            var maxY = (int)MathF.Floor((y + radius) / _cellSize);
            for (var cx = minX; cx <= maxX; cx++)
            {
                for (var cy = minY; cy <= maxY; cy++)
                {
                    if (!_cells.TryGetValue((cx, cy), out var cell))
                    {
                        continue;
                    }

                    foreach (var collider in cell)
                    {
                        if (WorldCollision.CircleIntersectsRect(x, y, radius, collider.Bounds))
                        {
                            return false;
                        }
                    }
                }
            }

            return true;
        }

        public void Collect(Aabb area, List<CollisionRect> results)
        {
            var minX = (int)MathF.Floor(area.Left / _cellSize);
            var maxX = (int)MathF.Floor(area.Right / _cellSize);
            var minY = (int)MathF.Floor(area.Top / _cellSize);
            var maxY = (int)MathF.Floor(area.Bottom / _cellSize);
            for (var cx = minX; cx <= maxX; cx++)
            {
                for (var cy = minY; cy <= maxY; cy++)
                {
                    if (!_cells.TryGetValue((cx, cy), out var cell))
                    {
                        continue;
                    }

                    foreach (var collider in cell)
                    {
                        if (!results.Contains(collider))
                        {
                            results.Add(collider);
                        }
                    }
                }
            }
        }
    }
}
