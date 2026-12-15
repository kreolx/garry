using System.Net.WebSockets;
using System.Numerics;
using Google.Protobuf;
using Hogsmeade.Contracts;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Realtime;
using Hogsmeade.Server.Modules.World;
using Hogsmeade.Server.Persistence.Entities;
using Hogsmeade.Server.Persistence.Stores;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SnowDelta = Hogsmeade.Contracts.Protocol.SnowDelta;

namespace Hogsmeade.Tests.Realtime;

public sealed class ChunkLoadingConsistencyTests
{
    private const long TestWorldSeed = 77L;

    private sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now += delta;
    }

    private sealed class CountingPersistenceStore(IWorldPersistenceStore inner) : IWorldPersistenceStore
    {
        private int _snowLoads;
        private int _snowSaves;

        public int SnowLoads => Volatile.Read(ref _snowLoads);
        public int SnowSaves => Volatile.Read(ref _snowSaves);

        public Task<IReadOnlyList<SnowDeltaRecord>> LoadSnowDeltasAsync(long worldSeed, int chunkX, int chunkY, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _snowLoads);
            return inner.LoadSnowDeltasAsync(worldSeed, chunkX, chunkY, cancellationToken);
        }

        public Task SaveSnowDeltasAsync(IReadOnlyList<SnowDeltaRecord> deltas, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _snowSaves);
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
        int chunkCapacity = 4)
    {
        return new WorldChunkCache(
            new ChunkGenerator(),
            store ?? new InMemoryWorldPersistenceStore(),
            Options.Create(new WorldOptions { WorldSeed = TestWorldSeed, GeneratorVersion = 1 }),
            Options.Create(new RealtimeOptions
            {
                ChunkCacheCapacity = chunkCapacity,
                InteriorColliderCacheCapacity = Math.Max(4, chunkCapacity * 2),
                PlayerSnowChunkTrackingCapacity = 4,
                MaxRecentSnowRestoresPerChunk = 8,
            }),
            timeProvider ?? TimeProvider.System);
    }

    private static (int X, int Y) FindEligibleTile(ChunkDescriptor chunk, int skip = 0)
    {
        for (var x = 2; x < 62; x++)
        {
            for (var y = 2; y < 62; y++)
            {
                if (SnowRules.IsSnowEligibleTile(chunk, x, y))
                {
                    if (skip == 0)
                    {
                        return (x, y);
                    }

                    skip--;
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

    private static void ClearSeatOccupancy(ChunkDescriptor chunk)
    {
        foreach (var interior in chunk.Interiors)
        {
            foreach (var seat in interior.Seats)
            {
                seat.OccupiedByPlayerId = string.Empty;
            }
        }
    }

    private static void AssertWireChunksEquivalent(ChunkDescriptor expected, ChunkDescriptor actual)
    {
        var expectedClone = expected.Clone();
        var actualClone = actual.Clone();
        ClearSeatOccupancy(expectedClone);
        ClearSeatOccupancy(actualClone);
        Assert.Equal(expectedClone.ToByteString(), actualClone.ToByteString());
    }

    private static void PlacePlayer(WebApplicationFactory<Program> factory, string playerId, Vector2 position, string interiorId = "")
    {
        var simulation = factory.Services.GetRequiredService<SimulationBackgroundService>();
        var player = simulation.GetPlayer(playerId) ?? throw new InvalidOperationException($"Player {playerId} not found.");
        lock (player.Gate)
        {
            player.Position = position;
            player.InteriorId = interiorId;
            player.Velocity = Vector2.Zero;
            player.Moving = false;
            player.PendingInput = null;
            player.LastSafePosition = position;
            player.LastSafeInteriorId = interiorId;
            player.NeedsWorldSync = true;
        }

        simulation.MarkPlayerSpaceChanged(player);
    }

    [Fact]
    public void BoundedLru_SetAndRemoveIfMatches_ReplaceStaleMappingWithoutRemovingNewerValue()
    {
        var evicted = new List<(int Key, string Value)>();
        var lru = new BoundedLruCache<int, string>(2, onEvicted: (key, value) => evicted.Add((key, value)));
        var stale = new string("stale");
        var current = new string("current");

        lru.GetOrAdd(1, _ => stale);
        Assert.False(lru.RemoveIfMatches(1, current));
        Assert.True(lru.TryGet(1, out var stillStale));
        Assert.Same(stale, stillStale);

        lru.Set(1, current);
        Assert.True(lru.TryGet(1, out var replaced));
        Assert.Same(current, replaced);
        Assert.Single(evicted);
        Assert.Equal((1, stale), evicted[0]);

        Assert.False(lru.RemoveIfMatches(1, stale));
        Assert.True(lru.TryGet(1, out var stillCurrent));
        Assert.Same(current, stillCurrent);

        lru.Set(2, "two");
        lru.Set(1, current); // touch 1 so 2 becomes LRU head
        lru.Set(3, "three");
        Assert.Equal(2, lru.Count);
        Assert.False(lru.TryGet(2, out _));
        Assert.True(lru.TryGet(1, out _));
        Assert.True(lru.TryGet(3, out _));

        Assert.True(lru.RemoveIfMatches(1, current));
        Assert.False(lru.TryGet(1, out _));
        Assert.Equal(1, lru.Count);
        Assert.Equal(2, evicted.Count); // explicit RemoveIfMatches must not invoke onEvicted
    }

    [Fact]
    public async Task OverlayLru_TrimmedEviction_RemovesLruMapping_RecreatedOverlayIsUsableAndEvictableAgain()
    {
        var store = new CountingPersistenceStore(new InMemoryWorldPersistenceStore());
        var cache = CreateCache(store, chunkCapacity: 4);
        var tile0 = FindEligibleTile(cache.GetBaseChunk(0, 0));
        var tile1 = FindEligibleTile(cache.GetBaseChunk(1, 0));
        var tile2 = FindEligibleTile(cache.GetBaseChunk(2, 0));

        // Persist snow for chunks 1 and 2 so reloading evicted overlays returns real deltas.
        cache.ApplySnowDelta(1, 0, MakeClearedDelta(tile1.X, tile1.Y));
        cache.ApplySnowDelta(2, 0, MakeClearedDelta(tile2.X, tile2.Y));
        await cache.FlushDirtySnowAsync();

        // Keep chunk 0 dirty so it stays in _overlays when the 4-entry LRU overflows.
        cache.ApplySnowDelta(0, 0, MakeClearedDelta(tile0.X, tile0.Y));
        await cache.GetChunkPayloadAsync(1, 0); // touch 1, then 2, so 0 becomes LRU head
        await cache.GetChunkPayloadAsync(2, 0);
        await cache.GetChunkPayloadAsync(3, 0);
        await cache.GetChunkPayloadAsync(4, 0); // evicts dirty 0 from LRU (stays in _overlays)
        await cache.GetChunkPayloadAsync(5, 0); // evicts clean 1 from both caches

        Assert.Equal(4, cache.OverlayLruCapacity);
        Assert.True(cache.OverlayLruCount <= cache.OverlayLruCapacity);

        // Trim evicts clean chunk 2 (currently tracked in the LRU) while dirty chunk 0 survives.
        var trimmed = cache.TrimOverlaysToCapacity();
        Assert.Equal(1, trimmed);
        Assert.False(cache.IsOverlayCached(2, 0));
        Assert.True(cache.IsOverlayCached(0, 0));
        Assert.True(cache.OverlayCacheCount <= cache.OverlayLruCapacity);

        // Re-request evicted chunk 2: must build a fresh, usable overlay tracked by the LRU.
        var loadsBefore = store.SnowLoads;
        var reloadedPayload = await cache.GetChunkPayloadAsync(2, 0);
        var reloaded = ChunkDescriptor.Parser.ParseFrom(reloadedPayload);
        Assert.Contains(reloaded.SnowDeltas, d => d.Tile.X == tile2.X && d.Tile.Y == tile2.Y && d.State == SnowTileState.Cleared);
        Assert.True(store.SnowLoads > loadsBefore, "Recreated overlay should load persisted deltas.");

        // Flush dirty chunk 0 so every cached overlay is clean and 1-to-1 with the LRU.
        await cache.FlushDirtySnowAsync();
        Assert.True(cache.OverlayCacheCount <= cache.OverlayLruCapacity, $"Overlay count {cache.OverlayCacheCount} exceeded LRU capacity after recreate+flush.");
        Assert.Equal(cache.OverlayCacheCount, cache.OverlayLruCount);

        // Apply a second delta to chunk 2, flush, and push more chunks through the small LRU
        // using only LRU capacity pressure (no explicit trim) to evict chunk 2 again.
        var secondTile2 = FindEligibleTile(cache.GetBaseChunk(2, 0), skip: 1);
        cache.ApplySnowDelta(2, 0, MakeClearedDelta(secondTile2.X, secondTile2.Y));
        await cache.FlushDirtySnowAsync();
        Assert.True(store.SnowSaves > 0);

        for (var cx = 6; cx <= 12; cx++)
        {
            await cache.GetChunkPayloadAsync(cx, 0);
            Assert.True(cache.OverlayCacheCount <= cache.OverlayLruCapacity, $"Overlay count {cache.OverlayCacheCount} exceeded capacity at chunk {cx}.");
            Assert.Equal(cache.OverlayCacheCount, cache.OverlayLruCount);
        }

        Assert.False(cache.IsOverlayCached(2, 0), "Recreated overlay must be evictable by subsequent LRU pressure.");

        // Reload once more from persistence and verify both deltas survived eviction cycles.
        var twiceReloaded = await cache.GetChunkWithSnowAsync(2, 0);
        Assert.Equal(2, twiceReloaded.SnowDeltas.Count);
        Assert.Contains(twiceReloaded.SnowDeltas, d => d.Tile.X == tile2.X && d.Tile.Y == tile2.Y);
        Assert.Contains(twiceReloaded.SnowDeltas, d => d.Tile.X == secondTile2.X && d.Tile.Y == secondTile2.Y);
        Assert.True(cache.OverlayCacheCount <= cache.OverlayLruCapacity);
        Assert.True(cache.OverlayLruCount <= cache.OverlayLruCapacity);
    }

    [Fact]
    public async Task OverlayLru_ConcurrentAccessAndTrim_StaysBoundedAfterFlush()
    {
        var store = new CountingPersistenceStore(new InMemoryWorldPersistenceStore());
        var cache = CreateCache(store, chunkCapacity: 4);
        var tiles = new (int X, int Y)[8];
        for (var cx = 0; cx < tiles.Length; cx++)
        {
            tiles[cx] = FindEligibleTile(cache.GetBaseChunk(cx, 0));
        }

        await Task.WhenAll(Enumerable.Range(0, 4).Select(worker => Task.Run(async () =>
        {
            for (var i = 0; i < 16; i++)
            {
                var cx = (worker * 16 + i) % tiles.Length;
                cache.ApplySnowDelta(cx, 0, MakeClearedDelta(tiles[cx].X, tiles[cx].Y));
                _ = cache.GetNextSnowCycle(cx, 0, tiles[cx].X, tiles[cx].Y);
                await cache.GetChunkPayloadAsync((cx + 1) % tiles.Length, 0);
                if (i % 4 == 0)
                {
                    await cache.FlushDirtySnowAsync();
                }

                cache.TrimOverlaysToCapacity();
            }
        })));

        await cache.FlushDirtySnowAsync();
        cache.TrimOverlaysToCapacity();

        Assert.True(cache.OverlayCacheCount <= cache.OverlayLruCapacity, $"Overlays={cache.OverlayCacheCount}, LRU={cache.OverlayLruCount}");
        Assert.Equal(cache.OverlayCacheCount, cache.OverlayLruCount);
    }

    [Fact]
    public async Task WirePayload_BaseCachedAndLivePaths_AreEquivalent_WhenNoSnowDeltas()
    {
        var cache = CreateCache();
        var cachedBytes = await cache.GetChunkPayloadAsync(1, 0);
        var cached = ChunkDescriptor.Parser.ParseFrom(cachedBytes);
        var live = await cache.GetChunkWithSnowAsync(1, 0);

        Assert.Equal(1, cached.ChunkX);
        Assert.Equal(0, cached.ChunkY);
        Assert.Empty(cached.SnowDeltas);
        Assert.Empty(live.SnowDeltas);
        Assert.NotEmpty(cached.Collisions);
        AssertWireChunksEquivalent(cached, live);
        Assert.All(cached.Decor, d => Assert.Null(d.Collision));
        Assert.All(cached.Interiors.SelectMany(i => i.Decor), d => Assert.Null(d.Collision));
    }

    [Fact]
    public async Task WirePayload_SnowDeltaAndExpiry_AreConsistentAcrossCachedAndLivePaths()
    {
        var time = new ManualTimeProvider(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
        var cache = CreateCache(timeProvider: time);
        var chunk = cache.GetBaseChunk(2, 0);
        var tile = FindEligibleTile(chunk);
        var nowMs = time.GetUtcNow().ToUnixTimeMilliseconds();
        var basePayload = await cache.GetChunkPayloadAsync(2, 0);

        cache.ApplySnowDelta(2, 0, MakeClearedDelta(tile.X, tile.Y, nowMs + 5000));

        var cachedActive = ChunkDescriptor.Parser.ParseFrom(await cache.GetChunkPayloadAsync(2, 0));
        var liveActive = await cache.GetChunkWithSnowAsync(2, 0);
        var cachedDelta = Assert.Single(cachedActive.SnowDeltas);
        var liveDelta = Assert.Single(liveActive.SnowDeltas);
        Assert.Equal(SnowTileState.Cleared, cachedDelta.State);
        Assert.Equal(10000u, cachedDelta.ClearedPermyriad);
        Assert.Equal(nowMs + 5000, cachedDelta.RestoreAfterUnixMs);
        Assert.Equal(2, cachedDelta.ChunkX);
        Assert.Equal(0, cachedDelta.ChunkY);
        Assert.Equal(cachedDelta, liveDelta);
        AssertWireChunksEquivalent(cachedActive, liveActive);

        // Cached payload should be reused while the overlay version is unchanged.
        var cachedActiveAgain = await cache.GetChunkPayloadAsync(2, 0);
        Assert.Equal(cachedActive.ToByteString(), cachedActiveAgain);

        time.Advance(TimeSpan.FromMilliseconds(5001));
        var afterMs = time.GetUtcNow().ToUnixTimeMilliseconds();
        var cachedExpired = ChunkDescriptor.Parser.ParseFrom(await cache.GetChunkPayloadAsync(2, 0));
        var liveExpired = await cache.GetChunkWithSnowAsync(2, 0);

        Assert.Empty(cachedExpired.SnowDeltas);
        Assert.Empty(liveExpired.SnowDeltas);
        Assert.Equal(SnowTileState.Deep, SnowRules.ResolveSnowState(cachedExpired, tile.X, tile.Y, afterMs));
        Assert.Equal(SnowTileState.Deep, cache.ResolveSnowState(2, 0, tile.X, tile.Y, afterMs));
        AssertWireChunksEquivalent(cachedExpired, liveExpired);
        Assert.Equal(ChunkDescriptor.Parser.ParseFrom(basePayload).ToByteString(), cachedExpired.ToByteString());
    }

    [Fact]
    public async Task ChunkRequest_ExtremeCoordinates_ReturnNonFatalErrors_AndSessionCommandLoopSurvives()
    {
        using var server = new RealtimeServerFixture();
        await using var client = await server.ConnectAndJoinAsync("ExtremeChunkWizard");
        var chunkCache = server.Factory.Services.GetRequiredService<WorldChunkCache>();

        PlacePlayer(server.Factory, client.PlayerId, new Vector2(1024f, 1040f));

        var extremeRequests = new[]
        {
            (int.MinValue, int.MinValue),
            (int.MaxValue, int.MaxValue),
            (int.MinValue, int.MaxValue),
            (int.MaxValue, int.MinValue),
            (int.MinValue, 0),
            (0, int.MinValue),
            (int.MaxValue, 0),
        };

        for (var i = 0; i < extremeRequests.Length; i++)
        {
            var (cx, cy) = extremeRequests[i];
            var requestId = $"extreme-outdoor-{i}";
            await client.SendAsync(MessageType.ChunkRequest, new ChunkRequest { ChunkX = cx, ChunkY = cy }, requestId: requestId);
            var error = await client.WaitForAsync(MessageType.Error, Error.Parser, e => e.RequestId == requestId);
            Assert.False(error.Fatal, $"Extreme chunk request ({cx},{cy}) must not be fatal.");
            Assert.True(error.Code is ErrorCode.PermissionDenied or ErrorCode.InvalidPayload, $"Unexpected error code {error.Code}.");
        }

        // Interior resolution path must also reject extreme coordinates without throwing.
        ChunkDescriptor? ownerChunk = null;
        DoorDescriptor? ownerDoor = null;
        for (var cx = 1; cx <= 3 && ownerDoor is null; cx++)
        {
            var chunk = chunkCache.GetBaseChunk(cx, 0);
            var door = chunk.Doors.FirstOrDefault(d => !string.IsNullOrEmpty(d.TargetInteriorId));
            if (door is not null)
            {
                ownerChunk = chunk;
                ownerDoor = door;
            }
        }

        Assert.NotNull(ownerChunk);
        Assert.NotNull(ownerDoor);

        var (ax, ay) = WorldMath.TileCenterToWorld(ownerDoor.ApproachTile.X, ownerDoor.ApproachTile.Y);
        PlacePlayer(server.Factory, client.PlayerId, new Vector2(ax, ay));
        await client.SendAsync(MessageType.EnterDoor, new EnterDoor { DoorId = ownerDoor.DoorId }, requestId: "enter-extreme");
        Assert.True((await client.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "enter-extreme")).Success);

        await client.SendAsync(MessageType.ChunkRequest, new ChunkRequest { ChunkX = int.MinValue, ChunkY = int.MaxValue }, requestId: "extreme-interior");
        var interiorError = await client.WaitForAsync(MessageType.Error, Error.Parser, e => e.RequestId == "extreme-interior");
        Assert.False(interiorError.Fatal);
        Assert.Equal(ErrorCode.PermissionDenied, interiorError.Code);

        await client.SendAsync(MessageType.ChunkRequest, new ChunkRequest { ChunkX = 0, ChunkY = 0 }, requestId: "interior-after-extreme");
        var interiorChunk = await client.WaitForAsync(MessageType.ChunkDescriptor, ChunkDescriptor.Parser, c => c.ChunkX == ownerChunk.ChunkX && c.ChunkY == 0);
        Assert.Equal(ownerChunk.ChunkX, interiorChunk.ChunkX);

        // Return outdoors and verify slow commands (ChunkRequest) still execute on the same connection.
        PlacePlayer(server.Factory, client.PlayerId, new Vector2(1024f, 1040f));
        await client.SendAsync(MessageType.ChunkRequest, new ChunkRequest { ChunkX = 0, ChunkY = 0 }, requestId: "outdoor-after-extreme");
        var validChunk = await client.WaitForAsync(MessageType.ChunkDescriptor, ChunkDescriptor.Parser, c => c.ChunkX == 0 && c.ChunkY == 0);
        Assert.Equal(0, validChunk.ChunkY);

        await client.SendAsync(MessageType.Ping, new Ping { Nonce = 42 }, requestId: "ping-after-extreme");
        var pong = await client.WaitForAsync(MessageType.Pong, Pong.Parser, p => p.Nonce == 42);
        Assert.Equal(42UL, pong.Nonce);
        Assert.Equal(WebSocketState.Open, client.Socket.State);

        lock (server.ServerLogs)
        {
            Assert.DoesNotContain(server.ServerLogs, log => log.Contains("Command loop failed", StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task ChunkRequest_LivePath_StampsSeatOccupancy_AndCachedPathUsedWhenSeatsAreFree()
    {
        using var server = new RealtimeServerFixture();
        await using var client = await server.ConnectAndJoinAsync("SeatedChunkWizard");
        var chunkCache = server.Factory.Services.GetRequiredService<WorldChunkCache>();
        var simulation = server.Factory.Services.GetRequiredService<SimulationBackgroundService>();
        var player = simulation.GetPlayer(client.PlayerId) ?? throw new InvalidOperationException("Joined player missing.");

        ChunkDescriptor? targetChunk = null;
        InteriorDescriptor? targetInterior = null;
        SeatDescriptor? targetSeat = null;
        for (var cx = 1; cx <= 4 && targetSeat is null; cx++)
        {
            var chunk = chunkCache.GetBaseChunk(cx, 0);
            var interior = chunk.Interiors.FirstOrDefault(i => i.Seats.Count > 0);
            if (interior is not null)
            {
                targetChunk = chunk;
                targetInterior = interior;
                targetSeat = interior.Seats[0];
            }
        }

        Assert.NotNull(targetChunk);
        Assert.NotNull(targetInterior);
        Assert.NotNull(targetSeat);
        var chunkX = targetChunk.ChunkX;
        var chunkY = targetChunk.ChunkY;
        PlacePlayer(server.Factory, client.PlayerId, new Vector2(chunkX * WorldMath.ChunkSizePx + 1024f, chunkY * WorldMath.ChunkSizePx + 1040f));

        // No occupied seats: cached payload path serves the chunk with all seats free.
        Assert.False(simulation.HasOccupiedSeats(player.InstanceId));
        await client.SendAsync(MessageType.ChunkRequest, new ChunkRequest { ChunkX = chunkX, ChunkY = chunkY }, requestId: "seats-free");
        var freeChunk = await client.WaitForAsync(MessageType.ChunkDescriptor, ChunkDescriptor.Parser, c => c.ChunkX == chunkX && c.ChunkY == chunkY);
        Assert.All(freeChunk.Interiors.SelectMany(i => i.Seats), s => Assert.True(string.IsNullOrEmpty(s.OccupiedByPlayerId)));

        // Sit on an interior seat via the real interaction flow.
        PlacePlayer(server.Factory, client.PlayerId, new Vector2(targetSeat.Position.X, targetSeat.Position.Y), targetInterior.InteriorId);
        await client.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            Kind = InteractionKind.Sit,
            TargetId = targetSeat.SeatId,
        }, requestId: "sit-seat");
        var sitResult = await client.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "sit-seat");
        Assert.True(sitResult.Success, sitResult.Message);
        Assert.True(simulation.HasOccupiedSeats(player.InstanceId));

        // Live path must stamp OccupiedByPlayerId without polluting the cached base payload.
        await client.SendAsync(MessageType.ChunkRequest, new ChunkRequest { ChunkX = chunkX, ChunkY = chunkY }, requestId: "seats-occupied");
        var occupiedChunk = await client.WaitForAsync(MessageType.ChunkDescriptor, ChunkDescriptor.Parser, c => c.ChunkX == chunkX && c.ChunkY == chunkY);
        var occupiedSeat = Assert.Single(occupiedChunk.Interiors.SelectMany(i => i.Seats), s => s.SeatId == targetSeat.SeatId);
        Assert.Equal(client.PlayerId, occupiedSeat.OccupiedByPlayerId);
        Assert.All(occupiedChunk.Interiors.SelectMany(i => i.Seats).Where(s => s.SeatId != targetSeat.SeatId), s => Assert.True(string.IsNullOrEmpty(s.OccupiedByPlayerId)));

        var cachedWhileOccupied = ChunkDescriptor.Parser.ParseFrom(await chunkCache.GetChunkPayloadAsync(chunkX, chunkY));
        Assert.All(cachedWhileOccupied.Interiors.SelectMany(i => i.Seats), s => Assert.True(string.IsNullOrEmpty(s.OccupiedByPlayerId)));

        // Stand up: occupancy must clear again.
        await client.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            Kind = InteractionKind.StandUp,
            TargetId = targetSeat.SeatId,
        }, requestId: "stand-seat");
        var standResult = await client.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "stand-seat");
        Assert.True(standResult.Success, standResult.Message);
        Assert.False(simulation.HasOccupiedSeats(player.InstanceId));

        await client.SendAsync(MessageType.ChunkRequest, new ChunkRequest { ChunkX = chunkX, ChunkY = chunkY }, requestId: "seats-released");
        var releasedChunk = await client.WaitForAsync(MessageType.ChunkDescriptor, ChunkDescriptor.Parser, c => c.ChunkX == chunkX && c.ChunkY == chunkY);
        var releasedSeat = Assert.Single(releasedChunk.Interiors.SelectMany(i => i.Seats), s => s.SeatId == targetSeat.SeatId);
        Assert.True(string.IsNullOrEmpty(releasedSeat.OccupiedByPlayerId));
        AssertWireChunksEquivalent(freeChunk, releasedChunk);
    }
}
