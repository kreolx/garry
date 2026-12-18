using System.Numerics;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Magic;
using Hogsmeade.Server.Modules.Realtime;
using Hogsmeade.Server.Modules.World;
using Hogsmeade.Tests.Realtime;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Hogsmeade.Tests.Integration;

public sealed class RealtimeSnowAndChunkTests
{
    [Fact]
    public async Task InteriorChunkRequest_LocalZero_ReturnsOwningBuildingChunk_AndRejectsForeignChunk()
    {
        using var server = new RealtimeServerFixture();
        await using var client = await server.ConnectAndJoinAsync("InteriorChunkWizard");
        var chunkCache = server.Factory.Services.GetRequiredService<WorldChunkCache>();

        var targetChunk = chunkCache.GetBaseChunk(0, 0);
        var targetDoor = targetChunk.Doors.First(d => !string.IsNullOrEmpty(d.TargetInteriorId));

        await client.SendAsync(MessageType.ChunkRequest, new ChunkRequest { ChunkX = 0, ChunkY = 0 }, requestId: "outdoor-0");
        var outdoor = await client.WaitForAsync(MessageType.ChunkDescriptor, ChunkDescriptor.Parser, c => c.ChunkX == 0 && c.ChunkY == 0);
        Assert.NotNull(outdoor);

        var (ax, ay) = WorldMath.TileCenterToWorld(targetDoor.ApproachTile.X, targetDoor.ApproachTile.Y);
        PlacePlayer(server.Factory, client.PlayerId, new Vector2(ax, ay));
        await client.SendAsync(MessageType.EnterDoor, new EnterDoor { DoorId = targetDoor.DoorId }, requestId: "enter-owner");
        Assert.True((await client.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "enter-owner")).Success);

        await client.SendAsync(MessageType.ChunkRequest, new ChunkRequest { ChunkX = 0, ChunkY = 0 }, requestId: "interior-local-zero");
        var owned = await client.WaitForAsync(MessageType.ChunkDescriptor, ChunkDescriptor.Parser, c => c.ChunkX == targetChunk.ChunkX && c.ChunkY == 0);
        Assert.Contains(owned.Interiors, i => i.BuildingId == targetDoor.BuildingId);

        await client.SendAsync(MessageType.ChunkRequest, new ChunkRequest { ChunkX = 6, ChunkY = 6 }, requestId: "interior-foreign");
        var denied = await client.WaitForAsync(MessageType.Error, Error.Parser, e => e.RequestId == "interior-foreign");
        Assert.Equal(ErrorCode.PermissionDenied, denied.Code);
    }

    [Fact]
    public async Task FarForestChunk_ChunkRequestAndClearSnow_AreAcceptedOutsideVillage()
    {
        using var server = new RealtimeServerFixture();
        await using var client = await server.ConnectAndJoinAsync("FarSnowWizard");
        var chunkCache = server.Factory.Services.GetRequiredService<WorldChunkCache>();

        const int chunkX = 3;
        const int chunkY = 0;
        Assert.Equal(WorldChunkKind.Forest, WorldTopology.GetChunkKind(chunkX, chunkY));
        var chunk = chunkCache.GetBaseChunk(chunkX, chunkY);
        var (tile, playerPos) = FindEligibleTileWithFreePlayerPosition(chunk);

        // Chunk requests are range-checked against the player's live position, so move into the far chunk first.
        PlacePlayer(server.Factory, client.PlayerId, playerPos);
        await Task.Delay(100);

        await client.SendAsync(MessageType.ChunkRequest, new ChunkRequest { ChunkX = chunkX, ChunkY = chunkY }, requestId: "far-forest-chunk");
        var descriptor = await client.WaitForAsync(MessageType.ChunkDescriptor, ChunkDescriptor.Parser,
            c => c.ChunkX == chunkX && c.ChunkY == chunkY);
        Assert.Equal("forest", descriptor.Biome);
        Assert.Empty(descriptor.Buildings);

        await client.SendAsync(MessageType.ClearSnow, new ClearSnow
        {
            InputSeq = 1,
            ChunkX = chunkX,
            ChunkY = chunkY,
            Tile = new TileCoord { X = tile.X, Y = tile.Y },
            Active = true,
        }, requestId: "far-clear-start");

        var completed = await client.WaitForAsync(
            MessageType.ActionResult,
            ActionResult.Parser,
            r => r.InputSeq == 1 && r.Wallet is not null,
            TimeSpan.FromSeconds(4));
        Assert.True(completed.Success, $"{completed.ErrorCode}: {completed.Message}");
        Assert.Equal(1L, completed.Wallet!.Tickets);
        Assert.Equal(
            SnowTileState.Cleared,
            chunkCache.ResolveSnowState(chunkX, chunkY, tile.X, tile.Y, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));

        await WaitForSnapshotWithSkippedAsync(client,
            s => s.SnowUpdates.Any(d => d.ChunkX == chunkX && d.ChunkY == chunkY && d.Tile.X == tile.X && d.Tile.Y == tile.Y && d.State == SnowTileState.Cleared));
    }

    [Fact]
    public async Task FarForestChunk_SnowmanCast_PlacesEffectOnPlayableTile()
    {
        using var server = new RealtimeServerFixture();
        await using var client = await server.ConnectAndJoinAsync("FarSnowmanWizard");

        const int chunkX = -1;
        const int chunkY = 2;
        Assert.Equal(WorldChunkKind.Forest, WorldTopology.GetChunkKind(chunkX, chunkY));

        var laneY = WorldMath.RoadStartTile + 2;
        var (casterX, casterY) = WorldMath.TileCenterToWorld(
            chunkX * (long)WorldMath.ChunkSizeTiles + 30,
            chunkY * (long)WorldMath.ChunkSizeTiles + laneY);
        var (targetX, targetY) = WorldMath.TileCenterToWorld(
            chunkX * (long)WorldMath.ChunkSizeTiles + 33,
            chunkY * (long)WorldMath.ChunkSizeTiles + laneY);
        PlacePlayer(server.Factory, client.PlayerId, new Vector2(casterX, casterY));
        await Task.Delay(100);

        await client.SendAsync(MessageType.CastSpell, new CastSpell
        {
            InputSeq = 1,
            SpellId = MagicCatalog.SnowmanSpellId,
            TargetPosition = new Vec2 { X = targetX, Y = targetY },
            Direction = Direction.Right,
        }, requestId: "far-snowman");

        var effect = await client.WaitForAsync(MessageType.SpellEffect, SpellEffect.Parser,
            e => e.SpellId == MagicCatalog.SnowmanSpellId);
        Assert.Equal(targetX, effect.Position.X, 1f);
        Assert.Equal(targetY, effect.Position.Y, 1f);

        var result = await client.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "far-snowman");
        Assert.True(result.Success, $"{result.ErrorCode}: {result.Message}");
    }

    [Fact]
    public async Task PerChunkSnowVersions_TwoClients_ReceiveUpdatesFromBothChunksRegardlessOfVersionOrder()
    {
        using var server = new RealtimeServerFixture();
        await using var clientA = await server.ConnectAndJoinAsync("SnowClientA");
        await using var clientB = await server.ConnectAndJoinAsync("SnowClientB");
        var chunkCache = server.Factory.Services.GetRequiredService<WorldChunkCache>();

        var chunk0 = chunkCache.GetBaseChunk(0, 0);
        var chunk1 = chunkCache.GetBaseChunk(1, 0);
        var tile0 = FindEligibleTile(chunk0);
        var tile1 = FindEligibleTile(chunk1);

        PlacePlayer(server.Factory, clientA.PlayerId, new Vector2(1024f, 2048f));
        PlacePlayer(server.Factory, clientB.PlayerId, new Vector2(1024f, 2048f));

        for (var i = 0; i < 50; i++)
        {
            chunkCache.ApplySnowDelta(0, 0, MakeDelta(tile0.X, tile0.Y));
        }

        await WaitForSnapshotWithSkippedAsync(clientA, s => s.SnowUpdates.Any(d => d.ChunkX == 0 && d.ChunkY == 0 && d.Tile.X == tile0.X && d.Tile.Y == tile0.Y));
        await WaitForSnapshotWithSkippedAsync(clientB, s => s.SnowUpdates.Any(d => d.ChunkX == 0 && d.ChunkY == 0 && d.Tile.X == tile0.X && d.Tile.Y == tile0.Y));

        PlacePlayer(server.Factory, clientA.PlayerId, new Vector2(WorldMath.ChunkSizePx + 1024f, 2048f));
        chunkCache.ApplySnowDelta(1, 0, MakeDelta(tile1.X, tile1.Y));
        chunkCache.ApplySnowDelta(1, 0, MakeDelta(tile1.X, tile1.Y));

        var updateA = await WaitForSnapshotWithSkippedAsync(clientA,
            s => s.SnowUpdates.Any(d => d.ChunkX == 1 && d.ChunkY == 0 && d.Tile.X == tile1.X && d.Tile.Y == tile1.Y && d.State == SnowTileState.Cleared));
        Assert.NotNull(updateA);

        PlacePlayer(server.Factory, clientB.PlayerId, new Vector2(WorldMath.ChunkSizePx + 1024f, 2048f));
        var updateB = await WaitForSnapshotWithSkippedAsync(clientB,
            s => s.SnowUpdates.Any(d => d.ChunkX == 1 && d.ChunkY == 0 && d.Tile.X == tile1.X && d.Tile.Y == tile1.Y && d.State == SnowTileState.Cleared));
        Assert.NotNull(updateB);
    }

    [Fact]
    public async Task RecentSnowRestores_AreClearedAfterBroadcast_AndNotSentForever()
    {
        using var server = new RealtimeServerFixture(new Dictionary<string, string?>
        {
            ["Realtime:SnowRestoreSeconds"] = "1",
            // This test uses a non-acking client and runs >2s; disable the ack-lag full resync
            // so it isolates snow-restore expiry rather than full-snapshot snow resync.
            ["Realtime:SnapshotAckGraceSeconds"] = "30",
        });
        await using var client = await server.ConnectAndJoinAsync("WeatherCleanupWizard");
        var chunkCache = server.Factory.Services.GetRequiredService<WorldChunkCache>();
        var simulation = server.Factory.Services.GetRequiredService<SimulationBackgroundService>();
        var chunk = chunkCache.GetBaseChunk(0, 0);
        var tile = FindEligibleTile(chunk);

        var center = SimulationBackgroundService.GetTileCenter(0, 0, tile.X, tile.Y);
        var playerPos = new Vector2(center.X + 36f, center.Y);
        PlacePlayer(server.Factory, client.PlayerId, playerPos);

        await client.SendAsync(MessageType.ClearSnow, new ClearSnow
        {
            InputSeq = 1,
            ChunkX = 0,
            ChunkY = 0,
            Tile = new TileCoord { X = tile.X, Y = tile.Y },
            Active = true,
        });
        await client.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.InputSeq == 1 && r.Success && r.Wallet is not null, TimeSpan.FromSeconds(4));

        await WaitForSnapshotWithSkippedAsync(client,
            s => s.SnowUpdates.Any(d => d.ChunkX == 0 && d.ChunkY == 0 && d.Tile.X == tile.X && d.Tile.Y == tile.Y && d.State == SnowTileState.Deep && d.UpdatedServerTick > 0));

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(4);
        while (simulation.RecentSnowRestoreCount > 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100);
        }

        Assert.Equal(0, simulation.RecentSnowRestoreCount);
        // Drain snapshots that were already queued/in-flight before the restore entry expired.
        var drainDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(1);
        while (DateTime.UtcNow < drainDeadline
            && await client.ReceiveAsync(TimeSpan.FromMilliseconds(10)) is not null)
        {
        }
        client.Skipped.Clear();
        for (var i = 0; i < 6; i++)
        {
            var snap = await client.WaitForAsync(MessageType.Snapshot, Snapshot.Parser);
            Assert.DoesNotContain(snap.SnowUpdates, d => d.ChunkX == 0 && d.Tile.X == tile.X && d.Tile.Y == tile.Y);
        }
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

        throw new InvalidOperationException("No eligible snow tile.");
    }

    private static ((int X, int Y) Tile, Vector2 PlayerPos) FindEligibleTileWithFreePlayerPosition(ChunkDescriptor chunk)
    {
        for (var x = 2; x < WorldMath.ChunkSizeTiles - 2; x++)
        {
            for (var y = 2; y < WorldMath.ChunkSizeTiles - 2; y++)
            {
                if (!SnowRules.IsSnowEligibleTile(chunk, x, y))
                {
                    continue;
                }

                var center = SimulationBackgroundService.GetTileCenter(chunk.ChunkX, chunk.ChunkY, x, y);
                foreach (var offset in new[] { new Vector2(36f, 0f), new Vector2(-36f, 0f), new Vector2(0f, 36f), new Vector2(0f, -36f) })
                {
                    var candidate = center + offset;
                    if (WorldCollision.IsCircleFree(candidate, WorldCollision.DefaultPlayerRadiusPx, chunk.Collisions))
                    {
                        return ((x, y), candidate);
                    }
                }
            }
        }

        throw new InvalidOperationException($"No eligible snow tile with free approach in chunk ({chunk.ChunkX},{chunk.ChunkY}).");
    }

    private static SnowDelta MakeDelta(int x, int y) => new()
    {
        Tile = new TileCoord { X = x, Y = y },
        State = SnowTileState.Cleared,
        ClearedPermyriad = 10000,
    };

    private static async Task<Snapshot> WaitForSnapshotWithSkippedAsync(WsTestClient client, Func<Snapshot, bool> predicate)
    {
        var buffered = client.Skipped
            .Where(e => e.Type == MessageType.Snapshot)
            .Select(e => Snapshot.Parser.ParseFrom(e.Payload))
            .FirstOrDefault(predicate);
        if (buffered is not null)
        {
            return buffered;
        }

        return await client.WaitForAsync(MessageType.Snapshot, Snapshot.Parser, predicate, TimeSpan.FromSeconds(5));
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
}
