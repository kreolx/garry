using System.Numerics;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Realtime;
using Hogsmeade.Server.Modules.World;
using Hogsmeade.Server.Persistence.Entities;
using Hogsmeade.Server.Persistence.Stores;
using Microsoft.Extensions.Options;
using SnowDelta = Hogsmeade.Contracts.Protocol.SnowDelta;

namespace Hogsmeade.Tests.Realtime;

public sealed class WorldChunkCacheSnowAndLruTests
{
    private sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now += delta;
    }

    private sealed class CountingPersistenceStore(IWorldPersistenceStore inner) : IWorldPersistenceStore
    {
        public int SnowLoads;
        public int SnowSaves;

        public Task<IReadOnlyList<SnowDeltaRecord>> LoadSnowDeltasAsync(long worldSeed, int chunkX, int chunkY, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref SnowLoads);
            return inner.LoadSnowDeltasAsync(worldSeed, chunkX, chunkY, cancellationToken);
        }

        public Task SaveSnowDeltasAsync(IReadOnlyList<SnowDeltaRecord> deltas, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref SnowSaves);
            return inner.SaveSnowDeltasAsync(deltas, cancellationToken);
        }

        public Task<PlayerCheckpointRecord?> LoadPlayerCheckpointAsync(Guid playerId, CancellationToken cancellationToken = default) =>
            inner.LoadPlayerCheckpointAsync(playerId, cancellationToken);

        public Task SavePlayerCheckpointAsync(PlayerCheckpointRecord checkpoint, CancellationToken cancellationToken = default) =>
            inner.SavePlayerCheckpointAsync(checkpoint, cancellationToken);
    }

    private static WorldChunkCache CreateCache(
        IWorldPersistenceStore? store = null,
        TimeProvider? timeProvider = null,
        int chunkCapacity = 16,
        int trackerCapacity = 4)
    {
        return new WorldChunkCache(
            new ChunkGenerator(),
            store ?? new InMemoryWorldPersistenceStore(),
            Options.Create(new WorldOptions { WorldSeed = 77L, GeneratorVersion = 1 }),
            Options.Create(new RealtimeOptions
            {
                ChunkCacheCapacity = chunkCapacity,
                InteriorColliderCacheCapacity = chunkCapacity * 2,
                PlayerSnowChunkTrackingCapacity = trackerCapacity,
                MaxRecentSnowRestoresPerChunk = 8,
            }),
            timeProvider ?? TimeProvider.System);
    }

    private static (int X, int Y) FindEligibleTile(ChunkDescriptor chunk)
    {
        for (var x = 2; x < WorldMath.ChunkSizeTiles - 2; x++)
        {
            for (var y = 2; y < WorldMath.ChunkSizeTiles - 2; y++)
            {
                if (SnowRules.IsSnowEligibleTile(chunk, x, y))
                {
                    return (x, y);
                }
            }
        }

        throw new InvalidOperationException("No eligible snow tile found.");
    }

    private static SnowDelta MakeClearedDelta(int x, int y, long restoreAfterMs = 0) => new()
    {
        Tile = new TileCoord { X = x, Y = y },
        State = SnowTileState.Cleared,
        ClearedPermyriad = 10000,
        RestoreAfterUnixMs = restoreAfterMs,
    };

    [Fact]
    public void PerChunkVersions_ChunkWithVersion50_DoesNotSuppressChunkWithVersion2_AcrossClients()
    {
        var cache = CreateCache(trackerCapacity: 4);
        var chunk0 = cache.GetBaseChunk(0, 0);
        var chunk1 = cache.GetBaseChunk(1, 0);
        var tile0 = FindEligibleTile(chunk0);
        var tile1 = FindEligibleTile(chunk1);

        for (var i = 0; i < 50; i++)
        {
            cache.ApplySnowDelta(0, 0, MakeClearedDelta(tile0.X, tile0.Y));
        }

        cache.ApplySnowDelta(1, 0, MakeClearedDelta(tile1.X, tile1.Y));
        cache.ApplySnowDelta(1, 0, MakeClearedDelta(tile1.X, tile1.Y));
        cache.ApplySnowDelta(1, 0, MakeClearedDelta(tile1.X, tile1.Y));

        var center0 = new Vector2(1024f, 1024f);
        var center1 = new Vector2(WorldMath.ChunkSizePx + 1024f, 1024f);

        var clientA = new SnowVersionTracker(4);
        var results = new List<SnowDelta>();

        cache.GetSnowDeltasInRadius(center0, 300f, clientA, results);
        Assert.NotEmpty(results);
        Assert.All(results, d => Assert.Equal(0, d.ChunkX));
        Assert.Equal(50UL, clientA.GetBaseline(0, 0));

        results.Clear();
        cache.GetSnowDeltasInRadius(center1, 300f, clientA, results);
        Assert.NotEmpty(results);
        Assert.All(results, d => Assert.Equal(1, d.ChunkX));
        Assert.Equal(3UL, clientA.GetBaseline(1, 0));

        results.Clear();
        cache.GetSnowDeltasInRadius(center1, 300f, clientA, results);
        Assert.Empty(results);

        var clientB = new SnowVersionTracker(4);
        results.Clear();
        cache.GetSnowDeltasInRadius(center1, 300f, clientB, results);
        Assert.NotEmpty(results);
        Assert.Equal(3UL, clientB.GetBaseline(1, 0));

        results.Clear();
        cache.GetSnowDeltasInRadius(center0, 300f, clientB, results);
        Assert.NotEmpty(results);
        Assert.Equal(50UL, clientB.GetBaseline(0, 0));

        for (var cx = 2; cx < 8; cx++)
        {
            var c = cache.GetBaseChunk(cx, 0);
            var t = FindEligibleTile(c);
            cache.ApplySnowDelta(cx, 0, MakeClearedDelta(t.X, t.Y));
            cache.GetSnowDeltasInRadius(new Vector2(cx * WorldMath.ChunkSizePx + 1024f, 1024f), 300f, clientA, results);
        }

        Assert.True(clientA.Count <= 4, $"Tracker must stay bounded, got {clientA.Count}.");

        results.Clear();
        cache.GetSnowDeltasInRadius(center0, 300f, tracker: null, results);
        Assert.NotEmpty(results);
    }

    [Fact]
    public void SnowRegeneration_EmitsDeepTombstoneOncePerChunkVersion_ThenStops()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero));
        var cache = CreateCache(timeProvider: time);
        var chunk = cache.GetBaseChunk(0, 0);
        var tile = FindEligibleTile(chunk);
        var nowMs = time.GetUtcNow().ToUnixTimeMilliseconds();

        cache.ApplySnowDelta(0, 0, MakeClearedDelta(tile.X, tile.Y, nowMs + 1000));
        var tracker = new SnowVersionTracker(16);
        var results = new List<SnowDelta>();

        cache.GetSnowDeltasInRadius(new Vector2(1024f, 1024f), 300f, tracker, results);
        Assert.Contains(results, d => d.State == SnowTileState.Cleared && d.Tile.X == tile.X && d.Tile.Y == tile.Y);
        Assert.Equal(1UL, tracker.GetBaseline(0, 0));

        time.Advance(TimeSpan.FromMilliseconds(1001));
        var restored = cache.CollectExpiredRestores(time.GetUtcNow().ToUnixTimeMilliseconds());
        Assert.Single(restored);
        Assert.Equal(SnowTileState.Deep, restored[0].Delta.State);

        results.Clear();
        cache.GetSnowDeltasInRadius(new Vector2(1024f, 1024f), 300f, tracker, results);
        var tombstone = Assert.Single(results, d => d.Tile.X == tile.X && d.Tile.Y == tile.Y);
        Assert.Equal(SnowTileState.Deep, tombstone.State);
        Assert.Equal(0UL, tombstone.ClearedPermyriad);
        Assert.Equal(2UL, tracker.GetBaseline(0, 0));

        results.Clear();
        cache.GetSnowDeltasInRadius(new Vector2(1024f, 1024f), 300f, tracker, results);
        Assert.Empty(results);
    }

    [Fact]
    public async Task BoundedLru_NeverEvictsDirtyOverlay_AndReloadsPersistedDeltasAfterFlush()
    {
        var store = new CountingPersistenceStore(new InMemoryWorldPersistenceStore());
        var cache = CreateCache(store, chunkCapacity: 4);
        var chunk0 = cache.GetBaseChunk(0, 0);
        var tile = FindEligibleTile(chunk0);

        cache.ApplySnowDelta(0, 0, MakeClearedDelta(tile.X, tile.Y));
        for (var i = 1; i <= 8; i++)
        {
            cache.GetBaseChunk(i, 0);
            cache.GetChunkColliders(i, 0);
            await cache.GetChunkPayloadAsync(i, 0);
        }

        cache.TrimOverlaysToCapacity();
        Assert.True(cache.IsOverlayCached(0, 0), "Dirty overlay with unflushed deltas must not be evicted.");
        Assert.Equal(0, store.SnowSaves);

        await cache.FlushDirtySnowAsync();
        Assert.True(store.SnowSaves > 0);
        Assert.True(cache.BaseChunkCacheCount <= 4, $"Base chunk LRU exceeded capacity: {cache.BaseChunkCacheCount}");

        var persisted = await store.LoadSnowDeltasAsync(77L, 0, 0);
        Assert.Single(persisted);

        await cache.GetChunkPayloadAsync(9, 0);
        await cache.GetChunkPayloadAsync(10, 0);
        cache.TrimOverlaysToCapacity();
        Assert.False(cache.IsOverlayCached(0, 0), "Clean flushed overlay should be evicted when over capacity.");
        var loadsBefore = store.SnowLoads;

        var staleTracker = new SnowVersionTracker(16);
        staleTracker.SetAndUpdate(0, 0, 50);
        var results = new List<SnowDelta>();
        cache.GetSnowDeltasInRadius(new Vector2(1024f, 1024f), 300f, staleTracker, results);
        Assert.Empty(results);

        var reloaded = await cache.GetChunkWithSnowAsync(0, 0);
        Assert.True(store.SnowLoads > loadsBefore, "Evicted overlay must reload from persistence.");
        Assert.Equal(SnowTileState.Cleared, cache.ResolveSnowState(0, 0, tile.X, tile.Y, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        Assert.Contains(reloaded.SnowDeltas, d => d.Tile.X == tile.X && d.Tile.Y == tile.Y && d.State == SnowTileState.Cleared);

        results.Clear();
        cache.GetSnowDeltasInRadius(new Vector2(1024f, 1024f), 300f, staleTracker, results);
        Assert.Contains(results, d => d.Tile.X == tile.X && d.Tile.Y == tile.Y && d.State == SnowTileState.Cleared);
    }

    [Fact]
    public void MoveCircleOutdoor_FromRightBorderChunk_WrapsToLeftWorldEdge()
    {
        var cache = CreateCache();
        var scratch = new List<CollisionRect>();
        const float inset = WorldCollision.DefaultPlayerRadiusPx + 1f;
        var start = new Vector2(WorldTopology.WorldMaxX - 4f, 2048f);

        var landing = cache.MoveCircleOutdoor(start, new Vector2(8f, 0f), 10f, scratch);

        Assert.Equal(WorldTopology.WorldMinX + inset, landing.X, 1f);
        Assert.Equal(2048f, landing.Y, 2f);
        Assert.Equal((-4, 0), WorldMath.ChunkFromWorld(landing.X, landing.Y));
        Assert.Equal(WorldChunkKind.Forest, WorldTopology.GetChunkKind(-4, 0));
        Assert.True(cache.IsCircleFreeOutdoor(landing, 10f));
    }

    [Fact]
    public void MoveCircleOutdoor_FromLeftBorderChunk_WrapsToRightWorldEdge()
    {
        var cache = CreateCache();
        var scratch = new List<CollisionRect>();
        const float inset = WorldCollision.DefaultPlayerRadiusPx + 1f;
        var start = new Vector2(WorldTopology.WorldMinX + 4f, 2048f);

        var landing = cache.MoveCircleOutdoor(start, new Vector2(-8f, 0f), 10f, scratch);

        Assert.Equal(WorldTopology.WorldMaxX - inset, landing.X, 1f);
        Assert.Equal(2048f, landing.Y, 2f);
        Assert.Equal((4, 0), WorldMath.ChunkFromWorld(landing.X, landing.Y));
        Assert.Equal(WorldChunkKind.Forest, WorldTopology.GetChunkKind(4, 0));
        Assert.True(cache.IsCircleFreeOutdoor(landing, 10f));
    }

    [Fact]
    public void MoveCircleOutdoor_FromTopAndBottomBorderChunks_WrapsVertically()
    {
        var cache = CreateCache();
        var scratch = new List<CollisionRect>();
        const float inset = WorldCollision.DefaultPlayerRadiusPx + 1f;

        var fromTop = cache.MoveCircleOutdoor(new Vector2(1680f, WorldTopology.WorldMinY + 4f), new Vector2(0f, -8f), 10f, scratch);
        Assert.Equal(1680f, fromTop.X, 2f);
        Assert.Equal(WorldTopology.WorldMaxY - inset, fromTop.Y, 1f);
        Assert.Equal((0, 4), WorldMath.ChunkFromWorld(fromTop.X, fromTop.Y));
        Assert.True(cache.IsCircleFreeOutdoor(fromTop, 10f));

        var fromBottom = cache.MoveCircleOutdoor(new Vector2(1680f, WorldTopology.WorldMaxY - 4f), new Vector2(0f, 8f), 10f, scratch);
        Assert.Equal(1680f, fromBottom.X, 2f);
        Assert.Equal(WorldTopology.WorldMinY + inset, fromBottom.Y, 1f);
        Assert.Equal((0, -4), WorldMath.ChunkFromWorld(fromBottom.X, fromBottom.Y));
        Assert.True(cache.IsCircleFreeOutdoor(fromBottom, 10f));
    }

    [Fact]
    public void MoveCircleOutdoor_CrossesBetweenAdjacentPlayableChunksAtInteriorBoundary()
    {
        var cache = CreateCache();
        var scratch = new List<CollisionRect>();
        const float roadLaneY = 2032f;
        // Cross from village chunk (0,0) into village chunk (1,0) across the 4096px seam on the road lane.
        var start = new Vector2(WorldMath.ChunkSizePx - 14f, roadLaneY);

        var landing = cache.MoveCircleOutdoor(start, new Vector2(16f, 0f), 10f, scratch);

        Assert.True(landing.X > WorldMath.ChunkSizePx, $"Expected open crossing into chunk (1,0), got {landing}.");
        Assert.Equal(WorldMath.ChunkSizePx + 2f, landing.X, 1f);
        Assert.Equal(roadLaneY, landing.Y, 2f);
        Assert.Equal((1, 0), WorldMath.ChunkFromWorld(landing.X, landing.Y));
        Assert.True(cache.IsCircleFreeOutdoor(landing, 10f));
    }

    [Fact]
    public void InteriorChunkRequest_MapsLocalZeroToOwningBuildingChunk_AndIgnoresDistrict()
    {
        var cache = CreateCache();
        var interior = cache.GetBaseChunk(0, 0).Interiors.First();

        var resolved = cache.TryResolveInteriorChunkRequest(DistrictKey.Default, interior.InteriorId, 0, 0, out var rx, out var ry);
        Assert.True(resolved);
        Assert.Equal(0, rx);
        Assert.Equal(0, ry);
        Assert.True(cache.TryResolveInteriorChunkRequest(DistrictKey.Default, interior.InteriorId, 0, 0, out rx, out ry));
        Assert.Equal(0, rx);
        Assert.False(cache.TryResolveInteriorChunkRequest(DistrictKey.Default, interior.InteriorId, 1, 0, out _, out _));
        Assert.False(cache.TryResolveInteriorChunkRequest(DistrictKey.Default, interior.InteriorId, 5, 5, out _, out _));
        // District is ignored in the single shared instance: wrong district still resolves local/or owner coordinates.
        Assert.True(cache.TryResolveInteriorChunkRequest(new DistrictKey(1, 0), interior.InteriorId, 0, 0, out rx, out ry));
        Assert.Equal(0, rx);
        Assert.Equal(0, ry);

        var otherInterior = cache.GetBaseChunk(1, 0).Interiors.First();
        Assert.True(cache.TryResolveInteriorChunkRequest(new DistrictKey(-2, 3), otherInterior.InteriorId, 1, 0, out rx, out ry));
        Assert.Equal(1, rx);
        Assert.Equal(0, ry);
        Assert.False(cache.TryResolveInteriorChunkRequest(new DistrictKey(-2, 3), otherInterior.InteriorId, 2, 0, out _, out _));
    }
}
