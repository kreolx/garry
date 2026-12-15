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
        var transfer = await client.WaitForAsync(MessageType.TransferBegin, TransferBegin.Parser, null, TimeSpan.FromSeconds(3));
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

        await Task.Delay(1100);
        PlacePlayer(server.Factory, client.PlayerId, new Vector2(-8192f + 14f, 1040f));
        await client.SendAsync(MessageType.InputCommand, new InputCommand
        {
            InputSeq = 1,
            MoveX = -1f,
        });
        var secondTransfer = await client.WaitForAsync(MessageType.TransferBegin, TransferBegin.Parser, t => t.DistrictId == "d_-2_0", TimeSpan.FromSeconds(3));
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
