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

        PlacePlayer(server.Factory, firstSocket.PlayerId, new Vector2(1000f, 2048f));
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
        Assert.Equal(2048f, restoredPlayer.Position.Y, 1f);

        var worldDirector = server.Factory.Services.GetRequiredService<IWorldDirector>();
        Assert.Equal(2, worldDirector.ActivePlayerCount);
        Assert.Single(worldDirector.GetInstancePlayers(reassigned.InstanceId), p => p.PlayerId == secondSocket.PlayerId);
    }

    [Fact]
    public async Task Wrap_WestMapExit_WrapsToEastEdgeWithoutHandoffOrFencingChange()
    {
        using var server = new RealtimeServerFixture();
        var (cookie, _, _) = await server.LoginAsync("TeleportWestTraveler");
        await using var client = await server.ConnectAsync(cookie);
        await client.HelloAsync();
        var initial = await client.JoinAsync();
        var walletBefore = client.Wallet!;
        var director = server.Factory.Services.GetRequiredService<IWorldDirector>();
        const float inset = WorldCollision.DefaultPlayerRadiusPx + 1f;
        PlacePlayer(server.Factory, client.PlayerId, new Vector2(WorldTopology.WorldMinX + 14f, 2048f));

        await client.SendAsync(MessageType.InputCommand, new InputCommand
        {
            InputSeq = 1,
            MoveX = -0.25f,
            MoveY = 0f,
            Facing = Direction.Left,
        });
        var snapshot = await client.WaitForAsync(MessageType.Snapshot, Snapshot.Parser,
            s => s.LastProcessedInputSeq >= 1
                && s.Players.Any(p => p.PlayerId == client.PlayerId && p.Position.X > 20000f),
            TimeSpan.FromSeconds(5));
        var self = Assert.Single(snapshot.Players, p => p.PlayerId == client.PlayerId);
        Assert.InRange(self.Position.X, WorldTopology.WorldMaxX - inset - 32f, WorldTopology.WorldMaxX - inset + 1f);
        Assert.Equal(2048f, self.Position.Y, 3f);
        Assert.DoesNotContain(client.Skipped, e => e.Type == MessageType.TransferBegin);

        var state = director.GetPlayer(client.PlayerId)!;
        Assert.False(state.IsInTransit);
        Assert.Equal(DistrictKey.Default, state.District);
        Assert.Equal(initial.InstanceId, state.InstanceId);
        Assert.Equal(initial.FencingSessionId, state.FencingSessionId);
        Assert.Equal(walletBefore.Galleons, client.Wallet!.Galleons);
        // WorldDirector state syncs periodically from the simulation; assert the live wrapped snapshot position.
        var landing = WorldMath.ChunkFromWorld(self.Position.X, self.Position.Y);
        Assert.Equal((4, 0), landing);
        Assert.Equal(WorldChunkKind.Forest, WorldTopology.GetChunkKind(landing.ChunkX, landing.ChunkY));
        var chunk = new ChunkGenerator().Generate(director.WorldSeed, director.GeneratorVersion, landing.ChunkX, landing.ChunkY);
        Assert.True(WorldCollision.IsCircleFree(new Vector2(self.Position.X, self.Position.Y), WorldCollision.DefaultPlayerRadiusPx, chunk.Collisions));
    }

    [Fact]
    public async Task Wrap_EastMapExit_WrapsToWestEdgeAndAllJoinsStartInVillage()
    {
        using var server = new RealtimeServerFixture();
        var (cookie, _, _) = await server.LoginAsync("TeleportEastTraveler");
        await using var client = await server.ConnectAsync(cookie);
        await client.HelloAsync();
        var initial = await client.JoinAsync("d_-2_0");
        Assert.Equal(DistrictKey.DefaultDistrictId, initial.DistrictId);
        var director = server.Factory.Services.GetRequiredService<IWorldDirector>();
        Assert.Equal(WorldTopology.GetVillageSpawnPoint(), director.GetPlayer(client.PlayerId)!.Position);
        const float inset = WorldCollision.DefaultPlayerRadiusPx + 1f;
        PlacePlayer(server.Factory, client.PlayerId, new Vector2(WorldTopology.WorldMaxX - 14f, 2048f));

        await client.SendAsync(MessageType.InputCommand, new InputCommand
        {
            InputSeq = 1,
            MoveX = 0.25f,
            MoveY = 0f,
            Facing = Direction.Right,
        });
        var snapshot = await client.WaitForAsync(MessageType.Snapshot, Snapshot.Parser,
            s => s.LastProcessedInputSeq >= 1
                && s.Players.Any(p => p.PlayerId == client.PlayerId && p.Position.X < -15000f),
            TimeSpan.FromSeconds(5));
        var self = Assert.Single(snapshot.Players, p => p.PlayerId == client.PlayerId);
        Assert.InRange(self.Position.X, WorldTopology.WorldMinX + inset - 1f, WorldTopology.WorldMinX + inset + 32f);
        Assert.Equal(2048f, self.Position.Y, 3f);
        Assert.DoesNotContain(client.Skipped, e => e.Type == MessageType.TransferBegin);

        var state = director.GetPlayer(client.PlayerId)!;
        Assert.False(state.IsInTransit);
        Assert.Equal(DistrictKey.Default, state.District);
        Assert.Equal(initial.InstanceId, state.InstanceId);
        Assert.Equal(initial.FencingSessionId, state.FencingSessionId);
        // WorldDirector state syncs periodically from the simulation; assert the live wrapped snapshot position.
        var landing = WorldMath.ChunkFromWorld(self.Position.X, self.Position.Y);
        Assert.Equal((-4, 0), landing);
        Assert.Equal(WorldChunkKind.Forest, WorldTopology.GetChunkKind(landing.ChunkX, landing.ChunkY));
        var chunk = new ChunkGenerator().Generate(director.WorldSeed, director.GeneratorVersion, landing.ChunkX, landing.ChunkY);
        Assert.True(WorldCollision.IsCircleFree(new Vector2(self.Position.X, self.Position.Y), WorldCollision.DefaultPlayerRadiusPx, chunk.Collisions));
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
