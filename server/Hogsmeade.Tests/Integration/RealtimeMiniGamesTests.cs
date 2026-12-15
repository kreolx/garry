using System.Net.Http.Json;
using System.Text.Json;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.MiniGames;
using Hogsmeade.Server.Modules.MiniGames.Games.WizardChess;
using Hogsmeade.Tests.Realtime;
using Microsoft.Extensions.DependencyInjection;

namespace Hogsmeade.Tests.Integration;

public sealed class RealtimeMiniGamesTests
{
    [Fact]
    public async Task WizardChess_SoloEntryCommandValidation_Reward_AndFreeRematch()
    {
        using var server = new RealtimeServerFixture();
        var (cookie, _, _) = await server.LoginAsync("ChessPlayer");
        await server.GrantAsync(cookie, 20);
        await using var client = await server.ConnectAsync(cookie);
        await client.HelloAsync();
        await client.JoinAsync();

        await client.SendAsync(MessageType.MiniGameJoin, new MiniGameJoin
        {
            GameKind = MiniGameKind.WizardChess,
            IdempotencyKey = "chess-entry-1",
        });
        var state = await client.WaitForAsync(MessageType.MiniGameState, MiniGameState.Parser, s => s.GameKind == MiniGameKind.WizardChess);
        Assert.Equal(18L, (await GetWalletAsync(server, cookie)).Galleons);

        using var doc = JsonDocument.Parse(state.StateJson);
        Assert.Equal("active", doc.RootElement.GetProperty("phase").GetString());
        var puzzleId = doc.RootElement.GetProperty("board").GetProperty("puzzleId").GetString();
        var puzzle = WizardChessPuzzles.FindById(puzzleId)!;

        await client.SendAsync(MessageType.MiniGameCommand, new MiniGameCommand
        {
            MatchId = state.MatchId,
            CommandSeq = 1,
            CommandJson = "{bad json",
        }, requestId: "bad-json");
        Assert.Equal(ErrorCode.InvalidPayload, (await client.WaitForAsync(MessageType.Error, Error.Parser, e => e.RequestId == "bad-json")).Code);

        await client.SendAsync(MessageType.MiniGameCommand, new MiniGameCommand
        {
            MatchId = state.MatchId,
            CommandSeq = 2,
            CommandJson = "{\"type\":\"unknown\"}",
        }, requestId: "unknown-cmd");
        Assert.Equal(ErrorCode.InvalidPayload, (await client.WaitForAsync(MessageType.Error, Error.Parser, e => e.RequestId == "unknown-cmd")).Code);

        ulong seq = 3;
        foreach (var move in puzzle.Solutions[0].Where((_, index) => index % 2 == 0))
        {
            await client.SendAsync(MessageType.MiniGameCommand, new MiniGameCommand
            {
                MatchId = state.MatchId,
                CommandSeq = seq++,
                CommandJson = JsonSerializer.Serialize(new { type = "move", uci = ToUci(move) }),
            });
            await client.WaitForAsync(MessageType.MiniGameState, MiniGameState.Parser, s => s.MatchId == state.MatchId);
        }

        var end = await client.WaitForAsync(MessageType.MiniGameEnd, MiniGameEnd.Parser, e => e.MatchId == state.MatchId);
        Assert.Equal("puzzle_solved", end.Reason);
        Assert.Equal(2L, end.Wallet.Tickets);
        Assert.Equal(18L, end.Wallet.Galleons);
        Assert.Contains("minigame:", end.ResultJson);

        await client.SendAsync(MessageType.MiniGameJoin, new MiniGameJoin
        {
            GameKind = MiniGameKind.WizardChess,
            TableId = state.MatchId,
            IdempotencyKey = "rematch-1",
        });
        var rematch = await client.WaitForAsync(MessageType.MiniGameState, MiniGameState.Parser, s => s.MatchId != state.MatchId);
        using var rematchDoc = JsonDocument.Parse(rematch.StateJson);
        Assert.Equal("active", rematchDoc.RootElement.GetProperty("phase").GetString());
        Assert.Equal(0UL, rematchDoc.RootElement.GetProperty("lastSeq").GetUInt64());

        var wallet = await GetWalletAsync(server, cookie);
        Assert.Equal(18L, wallet.Galleons);
        Assert.Equal(2L, wallet.Tickets);
    }

    [Fact]
    public async Task ExplodingSnap_SoloVsNpc_ViaNpcTableId_HidesHiddenFaces_AndAcceptsCommands()
    {
        using var server = new RealtimeServerFixture();
        var (cookie, _, _) = await server.LoginAsync("SnapPlayer");
        await server.GrantAsync(cookie, 10);
        await using var client = await server.ConnectAsync(cookie);
        await client.HelloAsync();
        await client.JoinAsync();

        await client.SendAsync(MessageType.MiniGameJoin, new MiniGameJoin
        {
            GameKind = MiniGameKind.ExplodingSnap,
            TableId = "npc",
            IdempotencyKey = "snap-npc-1",
        });
        var state = await client.WaitForAsync(MessageType.MiniGameState, MiniGameState.Parser, s => s.GameKind == MiniGameKind.ExplodingSnap);
        Assert.Equal(7L, (await GetWalletAsync(server, cookie)).Galleons);

        using var doc = JsonDocument.Parse(state.StateJson);
        var board = doc.RootElement.GetProperty("board");
        Assert.True(board.GetProperty("vsNpc").GetBoolean());
        var cards = board.GetProperty("cards").EnumerateArray().ToArray();
        Assert.Contains(cards, c => c.GetProperty("state").GetString() == "hidden" && !c.TryGetProperty("face", out _));
        Assert.DoesNotContain(cards, c => c.GetProperty("state").GetString() == "hidden" && c.TryGetProperty("face", out _));
        var hiddenIndex = cards.First(c => c.GetProperty("state").GetString() == "hidden").GetProperty("index").GetInt32();

        await client.SendAsync(MessageType.MiniGameCommand, new MiniGameCommand
        {
            MatchId = state.MatchId,
            CommandSeq = 1,
            CommandJson = $"{{\"type\":\"flip\",\"index\":{hiddenIndex}}}",
        });
        var afterFlip = await client.WaitForAsync(MessageType.MiniGameState, MiniGameState.Parser,
            s => s.MatchId == state.MatchId && s.StateJson.Contains("\"revealed\"", StringComparison.Ordinal));
        Assert.Contains("\"lastSeq\":1", afterFlip.StateJson);
    }

    [Fact]
    public async Task Gobstones_PvPMatchmaking_StartsForBothPlayers_AndShoots()
    {
        using var server = new RealtimeServerFixture();
        var (cookie1, _, _) = await server.LoginAsync("Gobstones1");
        var (cookie2, _, _) = await server.LoginAsync("Gobstones2");
        await server.GrantAsync(cookie1, 10);
        await server.GrantAsync(cookie2, 10);

        await using var p1 = await server.ConnectAsync(cookie1);
        await using var p2 = await server.ConnectAsync(cookie2);
        await p1.HelloAsync();
        await p1.JoinAsync();
        await p2.HelloAsync();
        await p2.JoinAsync();

        await p1.SendAsync(MessageType.MiniGameJoin, new MiniGameJoin
        {
            GameKind = MiniGameKind.Gobstones,
            IdempotencyKey = "gob-p1",
        });
        var waiting = await p1.WaitForAsync(MessageType.MiniGameState, MiniGameState.Parser);
        Assert.Equal("waiting", JsonDocument.Parse(waiting.StateJson).RootElement.GetProperty("phase").GetString());

        await p2.SendAsync(MessageType.MiniGameJoin, new MiniGameJoin
        {
            GameKind = MiniGameKind.Gobstones,
            IdempotencyKey = "gob-p2",
        });
        var active2 = await p2.WaitForAsync(MessageType.MiniGameState, MiniGameState.Parser);
        Assert.Equal(waiting.MatchId, active2.MatchId);
        Assert.Equal("active", JsonDocument.Parse(active2.StateJson).RootElement.GetProperty("phase").GetString());

        var active1 = await p1.WaitForAsync(MessageType.MiniGameState, MiniGameState.Parser,
            s => s.StateJson.Contains("\"phase\":\"active\"", StringComparison.Ordinal));
        using var boardDoc = JsonDocument.Parse(active1.StateJson);
        var activePlayer = boardDoc.RootElement.GetProperty("turn").GetProperty("playerId").GetString();
        var shooter = activePlayer == p1.PlayerId ? p1 : p2;
        var ownBall = boardDoc.RootElement.GetProperty("board").GetProperty("balls").EnumerateArray()
            .First(b => b.GetProperty("ownerId").GetString() == activePlayer)
            .GetProperty("id").GetString();

        await shooter.SendAsync(MessageType.MiniGameCommand, new MiniGameCommand
        {
            MatchId = waiting.MatchId,
            CommandSeq = 1,
            CommandJson = $"{{\"type\":\"shoot\",\"ballId\":\"{ownBall}\",\"angleDeg\":0,\"power\":0.9}}",
        });
        var shot = await shooter.WaitForAsync(MessageType.MiniGameState, MiniGameState.Parser,
            s => s.MatchId == waiting.MatchId && s.StateJson.Contains("\"ballsMoving\":true", StringComparison.Ordinal));
        Assert.NotNull(shot);
    }

    [Fact]
    public async Task Gobstones_TickDrivenCompletion_BroadcastsFinishedStateToBothPlayers()
    {
        using var server = new RealtimeServerFixture();
        var (cookie1, _, _) = await server.LoginAsync("GobFinisher1");
        var (cookie2, _, _) = await server.LoginAsync("GobFinisher2");
        await server.GrantAsync(cookie1, 10);
        await server.GrantAsync(cookie2, 10);

        await using var p1 = await server.ConnectAsync(cookie1);
        await using var p2 = await server.ConnectAsync(cookie2);
        await p1.HelloAsync();
        await p1.JoinAsync();
        await p2.HelloAsync();
        await p2.JoinAsync();

        await p1.SendAsync(MessageType.MiniGameJoin, new MiniGameJoin { GameKind = MiniGameKind.Gobstones, IdempotencyKey = "gob-fin-1" });
        var waiting = await p1.WaitForAsync(MessageType.MiniGameState, MiniGameState.Parser);
        await p2.SendAsync(MessageType.MiniGameJoin, new MiniGameJoin { GameKind = MiniGameKind.Gobstones, IdempotencyKey = "gob-fin-2" });
        await p2.WaitForAsync(MessageType.MiniGameState, MiniGameState.Parser, s => s.MatchId == waiting.MatchId);

        var clients = new[] { p1, p2 };
        var seqByPlayer = new Dictionary<string, ulong> { [p1.PlayerId] = 0, [p2.PlayerId] = 0 };

        for (var turn = 0; turn < 10; turn++)
        {
            var settled = await p1.WaitForAsync(
                MessageType.MiniGameState,
                MiniGameState.Parser,
                s => s.MatchId == waiting.MatchId
                     && s.StateJson.Contains("\"phase\":\"active\"", StringComparison.Ordinal)
                     && s.StateJson.Contains("\"ballsMoving\":false", StringComparison.Ordinal),
                TimeSpan.FromSeconds(6));

            using var doc = JsonDocument.Parse(settled.StateJson);
            var activePlayerId = doc.RootElement.GetProperty("turn").GetProperty("playerId").GetString()!;
            var ownBalls = doc.RootElement.GetProperty("board").GetProperty("balls").EnumerateArray()
                .Where(b => b.GetProperty("ownerId").GetString() == activePlayerId)
                .ToArray();
            var ball = ownBalls[0];
            var bx = ball.GetProperty("x").GetDouble();
            var by = ball.GetProperty("y").GetDouble();
            var corners = new[] { (X: 0.0, Y: 0.0), (X: 800.0, Y: 0.0), (X: 0.0, Y: 400.0), (X: 800.0, Y: 400.0) };
            var pocket = corners.OrderBy(c => (c.X - bx) * (c.X - bx) + (c.Y - by) * (c.Y - by)).First();
            var angleDeg = Math.Atan2(pocket.Y - by, pocket.X - bx) * 180.0 / Math.PI;

            var shooter = activePlayerId == p1.PlayerId ? p1 : p2;
            seqByPlayer[activePlayerId]++;
            await shooter.SendAsync(MessageType.MiniGameCommand, new MiniGameCommand
            {
                MatchId = waiting.MatchId,
                CommandSeq = seqByPlayer[activePlayerId],
                CommandJson = JsonSerializer.Serialize(new { type = "shoot", ballId = ball.GetProperty("id").GetString(), angleDeg, power = 1.0 }),
            });

            if (ownBalls.Length == 1)
            {
                foreach (var observer in clients)
                {
                    var finished = await WaitForWithSkippedAsync(
                        observer,
                        MessageType.MiniGameState,
                        MiniGameState.Parser,
                        s => s.MatchId == waiting.MatchId && s.StateJson.Contains("\"phase\":\"finished\"", StringComparison.Ordinal));
                    using var finDoc = JsonDocument.Parse(finished.StateJson);
                    Assert.Equal("opponent_cleared", finDoc.RootElement.GetProperty("result").GetProperty("reason").GetString());

                    var end = await WaitForWithSkippedAsync(observer, MessageType.MiniGameEnd, MiniGameEnd.Parser, e => e.MatchId == waiting.MatchId);
                    Assert.Equal("opponent_cleared", end.Reason);
                }

                var wallet1 = await GetWalletAsync(server, cookie1);
                var wallet2 = await GetWalletAsync(server, cookie2);
                Assert.Equal(3L, Math.Max(wallet1.Tickets, wallet2.Tickets));
                Assert.Equal(1L, Math.Min(wallet1.Tickets, wallet2.Tickets));
                return;
            }
        }

        Assert.Fail("Gobstones match did not finish within 10 turns.");
    }

    [Fact]
    public async Task MiniGameJoin_ParsesPuzzleAndNpcDeckTableIds()
    {
        using var server = new RealtimeServerFixture();
        var (cookie, _, _) = await server.LoginAsync("TableOptionsPlayer");
        await server.GrantAsync(cookie, 10);
        await using var client = await server.ConnectAsync(cookie);
        await client.HelloAsync();
        await client.JoinAsync();

        await client.SendAsync(MessageType.MiniGameJoin, new MiniGameJoin
        {
            GameKind = MiniGameKind.WizardChess,
            TableId = "puzzle:back-rank-mate",
            IdempotencyKey = "chess-puzzle-table",
        });
        var chess = await client.WaitForAsync(MessageType.MiniGameState, MiniGameState.Parser, s => s.GameKind == MiniGameKind.WizardChess);
        using (var chessDoc = JsonDocument.Parse(chess.StateJson))
        {
            Assert.Equal("back-rank-mate", chessDoc.RootElement.GetProperty("board").GetProperty("puzzleId").GetString());
        }

        await client.SendAsync(MessageType.MiniGameCommand, new MiniGameCommand
        {
            MatchId = chess.MatchId,
            CommandSeq = 1,
            CommandJson = "{\"type\":\"move\",\"uci\":\"d1d8\"}",
        });
        await client.WaitForAsync(MessageType.MiniGameEnd, MiniGameEnd.Parser, e => e.MatchId == chess.MatchId);

        await client.SendAsync(MessageType.MiniGameJoin, new MiniGameJoin
        {
            GameKind = MiniGameKind.ExplodingSnap,
            TableId = "npc:16",
            IdempotencyKey = "snap-npc-16-table",
        });
        var snap = await client.WaitForAsync(MessageType.MiniGameState, MiniGameState.Parser, s => s.GameKind == MiniGameKind.ExplodingSnap);
        using (var snapDoc = JsonDocument.Parse(snap.StateJson))
        {
            Assert.True(snapDoc.RootElement.GetProperty("board").GetProperty("vsNpc").GetBoolean());
            Assert.Equal(16, snapDoc.RootElement.GetProperty("board").GetProperty("deckSize").GetInt32());
        }
    }

    [Fact]
    public async Task MiniGameJoin_InsufficientFunds_DoesNotChargeOrLeavePlayerInMatch()
    {
        using var server = new RealtimeServerFixture();
        var (cookie, _, _) = await server.LoginAsync("PoorPlayer");
        await using var client = await server.ConnectAsync(cookie);
        await client.HelloAsync();
        await client.JoinAsync();

        await client.SendAsync(MessageType.MiniGameJoin, new MiniGameJoin
        {
            GameKind = MiniGameKind.Gobstones,
            IdempotencyKey = "gob-poor",
        }, requestId: "poor-join");
        var error = await client.WaitForAsync(MessageType.Error, Error.Parser, e => e.RequestId == "poor-join");
        Assert.Equal(ErrorCode.InsufficientFunds, error.Code);

        var manager = server.Factory.Services.GetRequiredService<IMiniGameManager>();
        Assert.Null(manager.GetActiveMatch(client.PlayerId));
        Assert.Equal(0L, (await GetWalletAsync(server, cookie)).Galleons);
    }

    private static async Task<T> WaitForWithSkippedAsync<T>(WsTestClient client, MessageType type, Google.Protobuf.MessageParser<T> parser, Func<T, bool> predicate)
        where T : class, Google.Protobuf.IMessage<T>
    {
        var buffered = client.Skipped
            .Where(e => e.Type == type)
            .Select(e => parser.ParseFrom(e.Payload))
            .FirstOrDefault(predicate);
        if (buffered is not null)
        {
            return buffered;
        }

        return await client.WaitForAsync(type, parser, predicate, TimeSpan.FromSeconds(6));
    }

    private static async Task<WalletDto> GetWalletAsync(RealtimeServerFixture server, string cookie)
    {
        using var http = server.Factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false });
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/economy/wallet");
        req.Headers.Add("Cookie", cookie);
        return (await (await http.SendAsync(req)).Content.ReadFromJsonAsync<WalletDto>())!;
    }

    private static string ToUci(ChessMove move)
    {
        var from = $"{(char)('a' + move.FromFile)}{move.FromRank + 1}";
        var to = $"{(char)('a' + move.ToFile)}{move.ToRank + 1}";
        var promo = move.Promotion switch
        {
            ChessPieceType.Queen => "q",
            ChessPieceType.Rook => "r",
            ChessPieceType.Bishop => "b",
            ChessPieceType.Knight => "n",
            _ => string.Empty,
        };
        return from + to + promo;
    }
}
