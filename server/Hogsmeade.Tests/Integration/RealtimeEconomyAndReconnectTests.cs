using System.Net.WebSockets;
using System.Numerics;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Realtime;
using Hogsmeade.Server.Modules.World;
using Hogsmeade.Tests.Realtime;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Hogsmeade.Tests.Integration;

public sealed class RealtimeEconomyAndReconnectTests
{
    [Fact]
    public async Task Purchase_ReplayDoesNotChargeTwice_AndInsufficientFundsFails()
    {
        using var server = new RealtimeServerFixture();
        var (cookie, _, _) = await server.LoginAsync("Buyer");
        await server.GrantAsync(cookie, 20);
        await using var client = await server.ConnectAsync(cookie);
        await client.HelloAsync();
        await client.JoinAsync();

        Assert.Equal(20L, client.Wallet!.Galleons);
        Assert.NotEmpty(client.Catalog!.Items);

        await client.SendAsync(MessageType.PurchaseRequest, new PurchaseRequest
        {
            ItemId = "butterbeer",
            Quantity = 1,
            IdempotencyKey = "buy-beer-1",
        }, requestId: "p1");
        var first = await client.WaitForAsync(MessageType.PurchaseResult, PurchaseResult.Parser, r => r.ItemId == "butterbeer");
        Assert.True(first.Success);
        Assert.Equal(15L, first.Wallet.Galleons);
        Assert.False(string.IsNullOrEmpty(first.LedgerEntryId));

        await client.SendAsync(MessageType.PurchaseRequest, new PurchaseRequest
        {
            ItemId = "butterbeer",
            Quantity = 1,
            IdempotencyKey = "buy-beer-1",
        }, requestId: "p2");
        var replay = await client.WaitForAsync(MessageType.PurchaseResult, PurchaseResult.Parser, r => r.ItemId == "butterbeer");
        Assert.True(replay.Success);
        Assert.Equal(15L, replay.Wallet.Galleons);
        Assert.Equal(first.LedgerEntryId, replay.LedgerEntryId);

        await client.SendAsync(MessageType.PurchaseRequest, new PurchaseRequest
        {
            ItemId = "festive_robe",
            Quantity = 1,
            IdempotencyKey = "buy-robe-1",
        }, requestId: "p3");
        var poor = await client.WaitForAsync(MessageType.PurchaseResult, PurchaseResult.Parser, r => r.ItemId == "festive_robe");
        Assert.False(poor.Success);
        Assert.Equal(ErrorCode.InsufficientFunds, poor.ErrorCode);
        Assert.Equal(15L, poor.Wallet.Galleons);
    }

    [Fact]
    public async Task Reconnect_ReplacesOldSocket_WithoutDuplicateEntity_AndRestoresWorldAndMiniGame()
    {
        using var server = new RealtimeServerFixture();
        var (cookie, _, _) = await server.LoginAsync("Reconnecter");
        await server.GrantAsync(cookie, 20);
        await using var firstSocket = await server.ConnectAsync(cookie);
        await firstSocket.HelloAsync();
        await firstSocket.JoinAsync();
        await using var observer = await server.ConnectAndJoinAsync("Observer");

        await firstSocket.SendAsync(MessageType.MiniGameJoin, new MiniGameJoin
        {
            GameKind = MiniGameKind.WizardChess,
            IdempotencyKey = "chess-reconnect",
        });
        var miniBefore = await firstSocket.WaitForAsync(MessageType.MiniGameState, MiniGameState.Parser);
        Assert.Equal(MiniGameKind.WizardChess, miniBefore.GameKind);

        PlacePlayer(server.Factory, firstSocket.PlayerId, new Vector2(1000f, 1040f));
        await Task.Delay(100);

        await using var secondSocket = await server.ConnectAsync(cookie);
        var closed = false;
        var closeDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(4);
        while (DateTime.UtcNow < closeDeadline)
        {
            var envelope = await firstSocket.ReceiveAsync(TimeSpan.FromSeconds(1));
            if (envelope is null || firstSocket.Socket.State is WebSocketState.Closed or WebSocketState.Aborted)
            {
                closed = true;
                break;
            }
        }

        Assert.True(closed, "Old socket must be closed when a new socket connects for the same account.");

        await secondSocket.HelloAsync();
        var reassigned = await secondSocket.JoinAsync();
        Assert.Equal(firstSocket.Assignment!.InstanceId, reassigned.InstanceId);
        Assert.Equal(firstSocket.Assignment.FencingSessionId, reassigned.FencingSessionId);

        var restoredMini = await secondSocket.WaitForAsync(MessageType.MiniGameState, MiniGameState.Parser);
        Assert.Equal(miniBefore.MatchId, restoredMini.MatchId);

        await secondSocket.SendAsync(MessageType.InputCommand, new InputCommand
        {
            InputSeq = 1,
            MoveX = 1f,
            MoveY = 0f,
        });
        var observerSnapshot = await observer.WaitForAsync(MessageType.Snapshot, Snapshot.Parser,
            s => s.Players.Any(p => p.PlayerId == secondSocket.PlayerId && p.Position.X > 1000f));
        Assert.Single(observerSnapshot.Players, p => p.PlayerId == secondSocket.PlayerId);
        var restoredPlayer = observerSnapshot.Players.Single(p => p.PlayerId == secondSocket.PlayerId);
        Assert.Equal(1040f, restoredPlayer.Position.Y, 1f);

        var worldDirector = server.Factory.Services.GetRequiredService<IWorldDirector>();
        Assert.Equal(2, worldDirector.ActivePlayerCount);
        Assert.Single(worldDirector.GetInstancePlayers(reassigned.InstanceId), p => p.PlayerId == secondSocket.PlayerId);
    }

    [Fact]
    public async Task Handoff_AutomaticAtDistrictBoundary_EnforcesFencing_Completes_AndAbortsOnTimeout()
    {
        using var server = new RealtimeServerFixture(new Dictionary<string, string?>
        {
            ["Realtime:HandoffTimeoutSeconds"] = "2",
        });
        var (cookie, _, _) = await server.LoginAsync("Traveler");
        await using var client = await server.ConnectAsync(cookie);
        await client.HelloAsync();
        var initial = await client.JoinAsync();
        Assert.Equal(1UL, initial.FencingSessionId);
        var walletBefore = client.Wallet!;

        var director = server.Factory.Services.GetRequiredService<IWorldDirector>();
        PlacePlayer(server.Factory, client.PlayerId, new Vector2(14f, 1040f));

        await client.SendAsync(MessageType.InputCommand, new InputCommand
        {
            InputSeq = 1,
            MoveX = -1f,
            MoveY = 0f,
        });
        var transfer = await client.WaitForAsync(MessageType.TransferBegin, TransferBegin.Parser, null, TimeSpan.FromSeconds(10));
        Assert.Equal("d_-1_0", transfer.DistrictId);
        Assert.Equal(2UL, transfer.FencingSessionId);
        Assert.False(string.IsNullOrEmpty(transfer.TransferToken));
        Assert.False(director.TryValidateFencing(client.PlayerId, 1UL, out var stale));
        Assert.Equal(ErrorCode.StaleFencingSession, stale.Code);

        await client.SendAsync(MessageType.InputCommand, new InputCommand
        {
            InputSeq = 2,
            MoveX = 1f,
        }, requestId: "during-transit");
        var rejected = await client.WaitForAsync(MessageType.Error, Error.Parser, e => e.RequestId == "during-transit");
        Assert.Equal(ErrorCode.Conflict, rejected.Code);

        await client.SendAsync(MessageType.TransferComplete, new TransferComplete
        {
            TransferId = transfer.TransferId,
            FencingSessionId = transfer.FencingSessionId,
        });
        var target = await client.WaitForAsync(MessageType.InstanceAssigned, InstanceAssigned.Parser, a => a.DistrictId == "d_-1_0");
        Assert.Equal(2UL, target.FencingSessionId);
        Assert.True(director.TryValidateFencing(client.PlayerId, 2UL, out _));
        Assert.Single(director.GetInstancePlayers(target.InstanceId), p => p.PlayerId == client.PlayerId);
        Assert.Empty(director.GetInstancePlayers(initial.InstanceId));

        // Crossing west from d_0_0 at ~(14, 1040) crosses the x = 0 seam into the east edge of d_-1_0,
        // so the player must spawn just inside x < 0 near y = 1040, not at the district plaza.
        var boundaryCrossing = new Vector2(0f, 1040f);
        var expectedBoundarySpawn = new Vector2(-WorldCollision.DefaultPlayerRadiusPx - 1f, 1040f);
        var plazaSpawn = ChunkGenerator.GetDistrictSpawnPoint(new DistrictKey(-1, 0));
        var stateAfterHandoff = director.GetPlayer(client.PlayerId)!;
        Assert.False(stateAfterHandoff.IsInTransit);
        Assert.Equal("d_-1_0", stateAfterHandoff.District.ToId());
        Assert.Equal(stateAfterHandoff.Position, stateAfterHandoff.LastSafePosition);

        var handoffSpawn = stateAfterHandoff.Position;
        Assert.InRange(handoffSpawn.X, -256f, -0.001f);
        Assert.InRange(handoffSpawn.Y, 1040f - 256f, 1040f + 256f);
        Assert.NotEqual(plazaSpawn, handoffSpawn);

        var distanceToBoundarySpawn = Vector2.Distance(handoffSpawn, expectedBoundarySpawn);
        var distanceToCrossing = Vector2.Distance(handoffSpawn, boundaryCrossing);
        var plazaDistanceToCrossing = Vector2.Distance(plazaSpawn, boundaryCrossing);
        Assert.True(distanceToBoundarySpawn < 64f, $"Expected spawn near {expectedBoundarySpawn}, got {handoffSpawn}.");
        Assert.True(distanceToCrossing < 256f, $"Spawn {handoffSpawn} is too far from crossing {boundaryCrossing}.");
        Assert.True(
            distanceToCrossing * 10f < plazaDistanceToCrossing,
            $"Spawn {handoffSpawn} (dist {distanceToCrossing}) is not significantly closer to the crossing than plaza {plazaSpawn} (dist {plazaDistanceToCrossing}).");
        Assert.True(Vector2.Distance(handoffSpawn, plazaSpawn) > 6000f);

        var generator = new ChunkGenerator();
        var (spawnChunkX, spawnChunkY) = WorldMath.ChunkFromWorld(handoffSpawn.X, handoffSpawn.Y);
        var spawnChunk = generator.Generate(director.WorldSeed, director.GeneratorVersion, spawnChunkX, spawnChunkY);
        Assert.True(WorldCollision.IsCircleFree(handoffSpawn, WorldCollision.DefaultPlayerRadiusPx, spawnChunk.Collisions));

        var handoffSnapshot = await client.WaitForAsync(
            MessageType.Snapshot,
            Snapshot.Parser,
            s => s.IsFull && s.Players.Any(p => p.PlayerId == client.PlayerId),
            TimeSpan.FromSeconds(10));
        var selfInSnapshot = Assert.Single(handoffSnapshot.Players, p => p.PlayerId == client.PlayerId);
        Assert.Equal(handoffSpawn.X, selfInSnapshot.Position.X, 1f);
        Assert.Equal(handoffSpawn.Y, selfInSnapshot.Position.Y, 1f);

        await Task.Delay(1100);
        PlacePlayer(server.Factory, client.PlayerId, new Vector2(-8192f + 14f, 1040f));
        await client.SendAsync(MessageType.InputCommand, new InputCommand
        {
            InputSeq = 1,
            MoveX = -1f,
        });
        var secondTransfer = await client.WaitForAsync(MessageType.TransferBegin, TransferBegin.Parser, t => t.DistrictId == "d_-2_0", TimeSpan.FromSeconds(10));
        Assert.Equal(3UL, secondTransfer.FencingSessionId);

        var timeoutError = await client.WaitForAsync(MessageType.Error, Error.Parser, null, TimeSpan.FromSeconds(5));
        Assert.Equal(ErrorCode.Conflict, timeoutError.Code);
        var rolledBack = await client.WaitForAsync(MessageType.InstanceAssigned, InstanceAssigned.Parser, a => a.DistrictId == "d_-1_0");
        Assert.Equal(3UL, rolledBack.FencingSessionId);
        var stateAfterAbort = director.GetPlayer(client.PlayerId)!;
        Assert.False(stateAfterAbort.IsInTransit);
        Assert.Equal("d_-1_0", stateAfterAbort.District.ToId());
        Assert.Equal("d_-1_0:i0", stateAfterAbort.InstanceId);
        Assert.InRange(stateAfterAbort.Position.X, -8192f, -8170f);
        Assert.Equal(walletBefore.Galleons, client.Wallet!.Galleons);
    }

    [Fact]
    public async Task Handoff_WestBoundaryOfDistrictAtMinus8192_CompletesNearWestSeam_NotDistrictPlaza()
    {
        using var server = new RealtimeServerFixture();
        var (cookie, _, _) = await server.LoginAsync("WestTraveler");
        await using var client = await server.ConnectAsync(cookie);
        await client.HelloAsync();
        await client.JoinAsync("d_-2_0");

        var director = server.Factory.Services.GetRequiredService<IWorldDirector>();
        PlacePlayer(server.Factory, client.PlayerId, new Vector2(-8192f - 14f, 1040f));

        await client.SendAsync(MessageType.InputCommand, new InputCommand
        {
            InputSeq = 1,
            MoveX = 1f,
            MoveY = 0f,
        });
        var transfer = await client.WaitForAsync(MessageType.TransferBegin, TransferBegin.Parser, t => t.DistrictId == "d_-1_0", TimeSpan.FromSeconds(10));
        await client.SendAsync(MessageType.TransferComplete, new TransferComplete
        {
            TransferId = transfer.TransferId,
            FencingSessionId = transfer.FencingSessionId,
        });
        var assigned = await client.WaitForAsync(MessageType.InstanceAssigned, InstanceAssigned.Parser, a => a.DistrictId == "d_-1_0");
        Assert.Equal(2UL, assigned.FencingSessionId);

        var boundaryCrossing = new Vector2(-8192f, 1040f);
        var expectedBoundarySpawn = new Vector2(-8192f + WorldCollision.DefaultPlayerRadiusPx + 1f, 1040f);
        var plazaSpawn = ChunkGenerator.GetDistrictSpawnPoint(new DistrictKey(-1, 0));
        var player = director.GetPlayer(client.PlayerId)!;
        Assert.False(player.IsInTransit);
        Assert.Equal("d_-1_0", player.District.ToId());

        var spawn = player.Position;
        Assert.InRange(spawn.X, -8192f, -8192f + 256f);
        Assert.InRange(spawn.Y, 1040f - 256f, 1040f + 256f);
        Assert.NotEqual(plazaSpawn, spawn);
        Assert.True(Vector2.Distance(spawn, expectedBoundarySpawn) < 64f, $"Expected spawn near {expectedBoundarySpawn}, got {spawn}.");
        Assert.True(Vector2.Distance(spawn, boundaryCrossing) * 10f < Vector2.Distance(plazaSpawn, boundaryCrossing));
        Assert.True(Vector2.Distance(spawn, new Vector2(-4096f, 4096f)) > 3000f);

        var chunk = new ChunkGenerator().Generate(director.WorldSeed, director.GeneratorVersion, -4, 0);
        Assert.True(WorldCollision.IsCircleFree(spawn, WorldCollision.DefaultPlayerRadiusPx, chunk.Collisions));

        var snapshot = await client.WaitForAsync(
            MessageType.Snapshot,
            Snapshot.Parser,
            s => s.IsFull && s.Players.Any(p => p.PlayerId == client.PlayerId),
            TimeSpan.FromSeconds(10));
        var self = Assert.Single(snapshot.Players, p => p.PlayerId == client.PlayerId);
        Assert.Equal(spawn.X, self.Position.X, 1f);
        Assert.Equal(spawn.Y, self.Position.Y, 1f);
    }

    private static void PlacePlayer(WebApplicationFactory<Program> factory, string playerId, Vector2 position)
    {
        var simulation = factory.Services.GetRequiredService<SimulationBackgroundService>();
        var player = simulation.GetPlayer(playerId) ?? throw new InvalidOperationException($"Player {playerId} not found.");
        lock (player.Gate)
        {
            player.Position = position;
            player.InteriorId = string.Empty;
            player.Velocity = Vector2.Zero;
            player.Moving = false;
            player.PendingInput = null;
            player.LastSafePosition = position;
            player.LastSafeInteriorId = string.Empty;
            simulation.SyncWorldState(player, updateSafeState: true);
        }
    }
}
