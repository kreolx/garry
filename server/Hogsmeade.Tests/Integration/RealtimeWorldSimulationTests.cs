using System.Numerics;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Realtime;
using Hogsmeade.Server.Modules.World;
using Hogsmeade.Server.Persistence.Entities;
using Hogsmeade.Server.Persistence.Stores;
using Hogsmeade.Tests.Realtime;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Hogsmeade.Tests.Integration;

public sealed class RealtimeWorldSimulationTests
{
    [Fact]
    public async Task TwoPlayers_SeeMovement_DiagonalIsNormalized_AndClientCannotTeleport()
    {
        using var server = new RealtimeServerFixture();
        await using var alice = await server.ConnectAndJoinAsync("Alice");
        await using var bob = await server.ConnectAndJoinAsync("Bob");

        await bob.SendAsync(MessageType.ResyncRequest, new ResyncRequest { Reason = "initial-aoi-check" });
        var bobSeesAlice = await bob.WaitForAsync(MessageType.Snapshot, Snapshot.Parser,
            s => s.IsFull && s.Players.Any(p => p.PlayerId == alice.PlayerId));
        var aliceStart = bobSeesAlice.Players.Single(p => p.PlayerId == alice.PlayerId).Position;
        Assert.NotNull(aliceStart);

        await alice.SendAsync(MessageType.InputCommand, new InputCommand
        {
            InputSeq = 1,
            MoveX = 1f,
            MoveY = 1f,
            Facing = Direction.Down,
        });

        var started = DateTime.UtcNow;
        await Task.Delay(400);
        var bobSeesMoved = await bob.WaitForAsync(MessageType.Snapshot, Snapshot.Parser,
            s => s.Players.Any(p => p.PlayerId == alice.PlayerId && p.Moving));
        var elapsed = (DateTime.UtcNow - started).TotalSeconds + 0.05;
        var movedState = bobSeesMoved.Players.Single(p => p.PlayerId == alice.PlayerId);
        var distance = Vector2.Distance(
            new Vector2(aliceStart.X, aliceStart.Y),
            new Vector2(movedState.Position.X, movedState.Position.Y));

        Assert.True(distance > 5f, $"Expected Alice to move, got {distance}.");
        Assert.True(distance <= 170f * elapsed + 15f, $"Diagonal movement was not normalized: {distance}px in {elapsed}s.");

        await alice.SendAsync(MessageType.InputCommand, new InputCommand
        {
            InputSeq = 2,
            MoveX = 5000f,
            MoveY = 0f,
            Facing = Direction.Right,
            ClientTick = 999999,
        });
        await Task.Delay(300);
        var afterCheat = await alice.WaitForAsync(MessageType.Snapshot, Snapshot.Parser, s => s.LastProcessedInputSeq >= 2, TimeSpan.FromSeconds(10));
        var aliceSelf = afterCheat.Players.Single(p => p.PlayerId == alice.PlayerId);
        var totalElapsed = (DateTime.UtcNow - started).TotalSeconds + 0.1;
        var totalDistance = Vector2.Distance(
            new Vector2(aliceStart.X, aliceStart.Y),
            new Vector2(aliceSelf.Position.X, aliceSelf.Position.Y));
        Assert.True(totalDistance <= 170f * totalElapsed + 25f, $"Client speed hack moved player too far: {totalDistance}px in {totalElapsed}s.");
    }

    [Fact]
    public async Task ChunkRequest_DoorRange_InteriorIsolation_SeatsAndExitWork()
    {
        using var server = new RealtimeServerFixture();
        await using var alice = await server.ConnectAndJoinAsync("Alice");
        await using var bob = await server.ConnectAndJoinAsync("Bob");

        await alice.SendAsync(MessageType.ChunkRequest, new ChunkRequest { ChunkX = 0, ChunkY = 0 });
        var chunk = await alice.WaitForAsync(MessageType.ChunkDescriptor, ChunkDescriptor.Parser);
        Assert.NotEmpty(chunk.Buildings);
        Assert.NotEmpty(chunk.Doors);
        Assert.NotEmpty(chunk.Interiors);

        var innDoor = chunk.Doors.First(d => chunk.Interiors.Any(i => i.InteriorId == d.TargetInteriorId
            && i.Npcs.Any(n => n.Role == "barkeeper")
            && i.Seats.Count >= 2));
        var interior = chunk.Interiors.Single(i => i.InteriorId == innDoor.TargetInteriorId);

        await alice.SendAsync(MessageType.EnterDoor, new EnterDoor { DoorId = innDoor.DoorId }, requestId: "far-door");
        var farResult = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "far-door");
        Assert.False(farResult.Success);
        Assert.Equal(ErrorCode.PermissionDenied, farResult.ErrorCode);

        var (ax, ay) = WorldMath.TileCenterToWorld(innDoor.ApproachTile.X, innDoor.ApproachTile.Y);
        PlacePlayer(server.Factory, alice.PlayerId, new Vector2(ax, ay));

        await alice.SendAsync(MessageType.EnterDoor, new EnterDoor { DoorId = innDoor.DoorId }, requestId: "enter-inn");
        Assert.True((await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "enter-inn")).Success);
        var insideSnapshot = await alice.WaitForAsync(MessageType.Snapshot, Snapshot.Parser, s => s.IsFull);
        var aliceInside = insideSnapshot.Players.Single(p => p.PlayerId == alice.PlayerId);
        Assert.Equal(interior.InteriorId, aliceInside.InteriorId);
        Assert.DoesNotContain(insideSnapshot.Players, p => p.PlayerId == bob.PlayerId);

        var bobRemoval = await bob.WaitForAsync(MessageType.Snapshot, Snapshot.Parser,
            s => s.RemovedPlayerIds.Contains(alice.PlayerId));
        Assert.DoesNotContain(bobRemoval.Players, p => p.PlayerId == alice.PlayerId);

        var barkeeper = interior.Npcs.First(n => n.Role == "barkeeper");
        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = barkeeper.NpcId,
            Kind = InteractionKind.Talk,
        }, requestId: "talk-far");
        Assert.False((await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "talk-far")).Success);

        PlacePlayer(server.Factory, alice.PlayerId, new Vector2(barkeeper.Position.X, barkeeper.Position.Y + 36f), interior.InteriorId);
        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = barkeeper.NpcId,
            Kind = InteractionKind.Talk,
        }, requestId: "talk-near");
        Assert.True((await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "talk-near")).Success);

        var seat = interior.Seats[0];
        PlacePlayer(server.Factory, alice.PlayerId, new Vector2(seat.Position.X, seat.Position.Y + 20f), interior.InteriorId);
        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = seat.SeatId,
            Kind = InteractionKind.Sit,
        }, requestId: "sit-1");
        Assert.True((await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "sit-1")).Success);

        PlacePlayer(server.Factory, bob.PlayerId, new Vector2(ax, ay));
        await bob.SendAsync(MessageType.EnterDoor, new EnterDoor { DoorId = innDoor.DoorId }, requestId: "bob-enter2");
        Assert.True((await bob.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "bob-enter2")).Success);

        PlacePlayer(server.Factory, bob.PlayerId, new Vector2(seat.Position.X, seat.Position.Y - 20f), interior.InteriorId);
        await bob.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = seat.SeatId,
            Kind = InteractionKind.Sit,
        }, requestId: "bob-sit");
        var occupied = await bob.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "bob-sit");
        Assert.False(occupied.Success);
        Assert.Equal(ErrorCode.Conflict, occupied.ErrorCode);

        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = seat.SeatId,
            Kind = InteractionKind.StandUp,
        }, requestId: "stand-1");
        Assert.True((await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "stand-1")).Success);

        var exit = interior.Exits[0];
        PlacePlayer(server.Factory, alice.PlayerId, new Vector2(exit.Position.X, exit.Position.Y - 24f), interior.InteriorId);
        await alice.SendAsync(MessageType.ExitInterior, new ExitInterior(), requestId: "exit-1");
        Assert.True((await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "exit-1")).Success);
        var outside = await alice.WaitForAsync(MessageType.Snapshot, Snapshot.Parser,
            s => s.IsFull && s.Players.Any(p => p.PlayerId == alice.PlayerId && p.InteriorId == string.Empty));
        var aliceOutside = outside.Players.Single(p => p.PlayerId == alice.PlayerId);
        Assert.Equal(interior.ReturnPoint.X, aliceOutside.Position.X, 1);
        Assert.Equal(interior.ReturnPoint.Y, aliceOutside.Position.Y, 1);
    }

    [Fact]
    public async Task Snowball_EnforcesCooldown_AndRegistersHitWithoutDamage()
    {
        using var server = new RealtimeServerFixture();
        await using var alice = await server.ConnectAndJoinAsync("Alice");
        await using var bob = await server.ConnectAndJoinAsync("Bob");

        PlacePlayer(server.Factory, alice.PlayerId, new Vector2(900f, 1040f));
        PlacePlayer(server.Factory, bob.PlayerId, new Vector2(960f, 1040f));
        await Task.Delay(100);

        await alice.SendAsync(MessageType.ThrowSnowball, new ThrowSnowball
        {
            InputSeq = 10,
            TargetPosition = new Vec2 { X = 960f, Y = 1040f },
        }, requestId: "throw-1");
        Assert.True((await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "throw-1")).Success);

        await alice.SendAsync(MessageType.ThrowSnowball, new ThrowSnowball
        {
            InputSeq = 11,
            TargetPosition = new Vec2 { X = 960f, Y = 1040f },
        }, requestId: "throw-2");
        var cooldown = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "throw-2");
        Assert.False(cooldown.Success);
        Assert.Equal(ErrorCode.RateLimited, cooldown.ErrorCode);

        var hitSnapshot = await alice.WaitForAsync(MessageType.Snapshot, Snapshot.Parser,
            s => s.Players.Any(p => p.PlayerId == alice.PlayerId && p.SnowballHits >= 1), TimeSpan.FromSeconds(10));
        var aliceState = hitSnapshot.Players.Single(p => p.PlayerId == alice.PlayerId);
        Assert.Equal(1UL, aliceState.SnowballsThrown);
        Assert.Equal(1UL, aliceState.SnowballHits);
    }

    [Fact]
    public async Task ClearSnow_RequiresHold_CancelsOnRelease_RewardsOnceWithAntiFarm_AndPersists()
    {
        using var server = new RealtimeServerFixture();
        await using var alice = await server.ConnectAndJoinAsync("Alice");
        var chunkCache = server.Factory.Services.GetRequiredService<WorldChunkCache>();
        var store = server.Factory.Services.GetRequiredService<IWorldPersistenceStore>();
        var chunk = chunkCache.GetBaseChunk(0, 0);

        var eligible = FindTwoEligibleTiles(chunk);
        var (tile1, playerPos1) = eligible[0];
        var (tile2, playerPos2) = eligible[1];

        PlacePlayer(server.Factory, alice.PlayerId, playerPos1);
        await Task.Delay(100);

        await alice.SendAsync(MessageType.ClearSnow, new ClearSnow
        {
            InputSeq = 1,
            ChunkX = 0,
            ChunkY = 0,
            Tile = new TileCoord { X = tile1.X, Y = tile1.Y },
            Active = true,
        }, requestId: "clear-start");
        Assert.True((await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "clear-start")).Success);

        await Task.Delay(150);
        await alice.SendAsync(MessageType.ClearSnow, new ClearSnow
        {
            InputSeq = 2,
            ChunkX = 0,
            ChunkY = 0,
            Tile = new TileCoord { X = tile1.X, Y = tile1.Y },
            Active = false,
        }, requestId: "clear-cancel");
        Assert.True((await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "clear-cancel")).Success);
        await Task.Delay(1300);
        Assert.Equal(SnowTileState.Deep, chunkCache.ResolveSnowState(0, 0, tile1.X, tile1.Y, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));

        await alice.SendAsync(MessageType.ClearSnow, new ClearSnow
        {
            InputSeq = 3,
            ChunkX = 0,
            ChunkY = 0,
            Tile = new TileCoord { X = tile1.X, Y = tile1.Y },
            Active = true,
        }, requestId: "clear-hold");
        var completed = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser,
            r => r.InputSeq == 3 && r.Success && r.Wallet is not null, TimeSpan.FromSeconds(4));
        Assert.NotNull(completed.Wallet);
        Assert.Equal(1L, completed.Wallet.Tickets);
        Assert.Equal(SnowTileState.Cleared, chunkCache.ResolveSnowState(0, 0, tile1.X, tile1.Y, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));

        var snowSnapshot = await WaitForSnapshotWithSkippedAsync(alice,
            s => s.SnowUpdates.Any(d => d.Tile.X == tile1.X && d.Tile.Y == tile1.Y && d.State == SnowTileState.Cleared));
        Assert.NotEmpty(snowSnapshot.SnowUpdates);

        await Task.Delay(1300);
        var persisted = await store.LoadSnowDeltasAsync(chunkCache.WorldSeed, 0, 0);
        Assert.Contains(persisted, d => d.TileX == tile1.X && d.TileY == tile1.Y && d.State == SnowCoverState.Cleared);

        PlacePlayer(server.Factory, alice.PlayerId, playerPos2);
        await Task.Delay(100);
        await alice.SendAsync(MessageType.ClearSnow, new ClearSnow
        {
            InputSeq = 4,
            ChunkX = 0,
            ChunkY = 0,
            Tile = new TileCoord { X = tile2.X, Y = tile2.Y },
            Active = true,
        });
        var second = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.InputSeq == 4 && r.Wallet is not null, TimeSpan.FromSeconds(4));
        Assert.Equal(1L, second.Wallet.Tickets);
        Assert.Contains("перезаряд", second.Message);
    }

    [Fact]
    public async Task ClearSnow_RestoresWeatherAfterExpiry_AndBroadcastsDeepState()
    {
        using var server = new RealtimeServerFixture(new Dictionary<string, string?>
        {
            ["Realtime:SnowRestoreSeconds"] = "1",
            ["Realtime:SnowClearRewardCooldownSeconds"] = "0",
        });
        await using var alice = await server.ConnectAndJoinAsync("WeatherWizard");
        var chunkCache = server.Factory.Services.GetRequiredService<WorldChunkCache>();
        var chunk = chunkCache.GetBaseChunk(0, 0);
        var (tile, playerPos) = FindTwoEligibleTiles(chunk)[0];

        PlacePlayer(server.Factory, alice.PlayerId, playerPos);
        await Task.Delay(100);
        await alice.SendAsync(MessageType.ClearSnow, new ClearSnow
        {
            InputSeq = 1,
            ChunkX = 0,
            ChunkY = 0,
            Tile = new TileCoord { X = tile.X, Y = tile.Y },
            Active = true,
        });
        await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.InputSeq == 1 && r.Success && r.Wallet is not null, TimeSpan.FromSeconds(4));
        Assert.Equal(SnowTileState.Cleared, chunkCache.ResolveSnowState(0, 0, tile.X, tile.Y, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));

        var restored = await WaitForSnapshotWithSkippedAsync(alice,
            s => s.SnowUpdates.Any(d => d.Tile.X == tile.X && d.Tile.Y == tile.Y && d.State == SnowTileState.Deep));
        Assert.NotNull(restored);
        await Task.Delay(1200);
        Assert.Equal(SnowTileState.Deep, chunkCache.ResolveSnowState(0, 0, tile.X, tile.Y, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
    }

    [Fact]
    public async Task ClearSnow_RepeatedHoldRefreshesForSameTile_DoNotResetProgress()
    {
        using var server = new RealtimeServerFixture(new Dictionary<string, string?>
        {
            ["Realtime:SnowClearHoldSeconds"] = "0.6",
            ["Realtime:SnowClearRewardCooldownSeconds"] = "0",
        });
        await using var alice = await server.ConnectAndJoinAsync("SnowHolder");
        var chunkCache = server.Factory.Services.GetRequiredService<WorldChunkCache>();
        var chunk = chunkCache.GetBaseChunk(0, 0);
        var (tile, playerPos) = FindTwoEligibleTiles(chunk)[0];

        PlacePlayer(server.Factory, alice.PlayerId, playerPos);
        await Task.Delay(100);

        for (var seq = 1UL; seq <= 8; seq++)
        {
            await alice.SendAsync(MessageType.ClearSnow, new ClearSnow
            {
                InputSeq = seq,
                ChunkX = 0,
                ChunkY = 0,
                Tile = new TileCoord { X = tile.X, Y = tile.Y },
                Active = true,
            }, requestId: $"hold-{seq}");
            await Task.Delay(100);
        }

        await Task.Delay(150);
        Assert.Equal(
            SnowTileState.Cleared,
            chunkCache.ResolveSnowState(0, 0, tile.X, tile.Y, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));

        var update = await WaitForSnapshotWithSkippedAsync(alice,
            s => s.SnowUpdates.Any(d => d.Tile.X == tile.X && d.Tile.Y == tile.Y && d.State == SnowTileState.Cleared));
        var delta = update.SnowUpdates.First(d => d.Tile.X == tile.X && d.Tile.Y == tile.Y && d.State == SnowTileState.Cleared);
        Assert.True(delta.HasChunkX);
        Assert.True(delta.HasChunkY);
        Assert.Equal(0, delta.ChunkX);
        Assert.Equal(0, delta.ChunkY);
    }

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

        return await client.WaitForAsync(MessageType.Snapshot, Snapshot.Parser, predicate);
    }

    private static void PlacePlayer(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory, string playerId, Vector2 position, string interiorId = "")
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
            simulation.SyncWorldState(player, updateSafeState: true);
        }
    }

    private static List<((int X, int Y) Tile, Vector2 PlayerPos)> FindTwoEligibleTiles(ChunkDescriptor chunk)
    {
        var result = new List<((int X, int Y), Vector2)>();
        for (var x = 4; x < 26 && result.Count < 2; x++)
        {
            for (var y = 4; y < 26 && result.Count < 2; y++)
            {
                if (!SnowRules.IsSnowEligibleTile(chunk, x, y))
                {
                    continue;
                }

                var center = SimulationBackgroundService.GetTileCenter(0, 0, x, y);
                foreach (var offset in new[] { new Vector2(36f, 0f), new Vector2(-36f, 0f), new Vector2(0f, 36f), new Vector2(0f, -36f) })
                {
                    var candidate = center + offset;
                    if (WorldCollision.IsCircleFree(candidate, 10f, chunk.Collisions))
                    {
                        result.Add(((x, y), candidate));
                        break;
                    }
                }
            }
        }

        Assert.Equal(2, result.Count);
        return result;
    }
}
