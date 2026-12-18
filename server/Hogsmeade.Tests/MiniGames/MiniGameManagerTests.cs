using System.Text.Json;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.MiniGames;
using Hogsmeade.Server.Modules.MiniGames.Time;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hogsmeade.Tests.MiniGames;

public sealed class MiniGameManagerTests
{
    [Fact]
    public void Join_Gobstones_WaitsForSecondPlayer_ThenStarts()
    {
        var h = new MiniGameTestHarness();
        var first = h.Manager.Join("alice", MiniGameKind.Gobstones, new MiniGameJoinRequest(DisplayName: "Alice", Seed: 2));

        Assert.True(first.Success);
        Assert.Equal(5, first.Entry!.EntryFeeGalleons);
        Assert.False(first.Entry.Waived);
        Assert.Equal("waiting", MiniGameTestHarness.ReadPhase(first.State!));
        Assert.Null(h.Manager.GetActiveMatch("bob"));

        var second = h.Manager.Join("bob", MiniGameKind.Gobstones, new MiniGameJoinRequest(TableId: first.State!.MatchId, DisplayName: "Bob", Seed: 2));
        Assert.True(second.Success);
        Assert.Equal(first.State.MatchId, second.State!.MatchId);
        Assert.Equal("active", MiniGameTestHarness.ReadPhase(second.State));

        using var doc = MiniGameTestHarness.ParseState(second.State);
        var players = doc.RootElement.GetProperty("players").EnumerateArray().ToArray();
        Assert.Equal(2, players.Length);
        Assert.Equal("Alice", players[0].GetProperty("name").GetString());
        Assert.Equal("Bob", players[1].GetProperty("name").GetString());
        Assert.Equal(second.State.MatchId, h.Manager.GetActiveMatch("alice")!.MatchId);
        Assert.Equal(second.State.MatchId, h.Manager.GetActiveMatch("bob")!.MatchId);
    }

    [Fact]
    public void Join_PrivateTable_DoesNotMixWithOtherTables()
    {
        var h = new MiniGameTestHarness();
        var t1 = h.Manager.Join("p1", MiniGameKind.Gobstones, new MiniGameJoinRequest(TableId: "table-1", Seed: 1));
        var t2 = h.Manager.Join("p2", MiniGameKind.Gobstones, new MiniGameJoinRequest(TableId: "table-2", Seed: 1));
        var t1Join = h.Manager.Join("p3", MiniGameKind.Gobstones, new MiniGameJoinRequest(TableId: "table-1", Seed: 1));

        Assert.NotEqual(t1.State!.MatchId, t2.State!.MatchId);
        Assert.Equal(t1.State.MatchId, t1Join.State!.MatchId);
        Assert.Equal("waiting", MiniGameTestHarness.ReadPhase(t2.State));
        Assert.Equal("active", MiniGameTestHarness.ReadPhase(t1Join.State));
    }

    [Theory]
    [InlineData(MiniGameKind.Gobstones, 5L)]
    [InlineData(MiniGameKind.ExplodingSnap, 3L)]
    [InlineData(MiniGameKind.WizardChess, 2L)]
    public void Join_UsesConfiguredEntryFees(MiniGameKind kind, long expectedFee)
    {
        var h = new MiniGameTestHarness();
        var result = h.Manager.Join("solo", kind, new MiniGameJoinRequest(VsNpc: kind == MiniGameKind.ExplodingSnap, Seed: 5));

        Assert.True(result.Success);
        Assert.Equal(expectedFee, result.Entry!.EntryFeeGalleons);
        Assert.False(result.Entry.IsRematch);
        Assert.False(result.Entry.Waived);
        Assert.Empty(h.Manager.DrainCompletions());
    }

    [Fact]
    public void Join_RespectsGlobalAndPerGameFlags()
    {
        var options = new MiniGamesOptions();
        options.ExplodingSnap.Enabled = false;
        var h = new MiniGameTestHarness(options);

        var disabledGame = h.Manager.Join("p1", MiniGameKind.ExplodingSnap, new MiniGameJoinRequest(VsNpc: true));
        Assert.False(disabledGame.Success);
        Assert.Equal(MiniGameErrorCode.FeatureDisabled, disabledGame.ErrorCode);

        options.Gobstones.Enabled = true;
        options.Enabled = false;
        var disabledGlobal = h.Manager.Join("p1", MiniGameKind.Gobstones);
        Assert.False(disabledGlobal.Success);
        Assert.Equal(MiniGameErrorCode.FeatureDisabled, disabledGlobal.ErrorCode);
    }

    [Theory]
    [InlineData(MiniGameKind.Unspecified)]
    [InlineData((MiniGameKind)99)]
    public void Join_RejectsInvalidGameKind(MiniGameKind kind)
    {
        var h = new MiniGameTestHarness();
        var result = h.Manager.Join("p1", kind);
        Assert.False(result.Success);
        Assert.Equal(MiniGameErrorCode.InvalidGameKind, result.ErrorCode);
    }

    [Fact]
    public void Join_RejectsInvalidSnapDeckSize_AndUnknownChessPuzzle()
    {
        var h = new MiniGameTestHarness();
        var badDeck = h.Manager.Join("p1", MiniGameKind.ExplodingSnap, new MiniGameJoinRequest(VsNpc: true, DeckSize: 14));
        Assert.False(badDeck.Success);
        Assert.Equal(MiniGameErrorCode.InvalidRequest, badDeck.ErrorCode);

        var badPuzzle = h.Manager.Join("p1", MiniGameKind.WizardChess, new MiniGameJoinRequest(PuzzleId: "missing"));
        Assert.False(badPuzzle.Success);
        Assert.Equal(MiniGameErrorCode.InvalidRequest, badPuzzle.ErrorCode);
    }

    [Fact]
    public void Join_IdempotencyKey_ReturnsSameMatchWithoutDuplicate()
    {
        var h = new MiniGameTestHarness();
        var first = h.Manager.Join("p1", MiniGameKind.WizardChess, new MiniGameJoinRequest(IdempotencyKey: "entry-1", Seed: 3));
        var retry = h.Manager.Join("p1", MiniGameKind.WizardChess, new MiniGameJoinRequest(IdempotencyKey: "entry-1", Seed: 99));

        Assert.True(first.Success);
        Assert.True(retry.Success);
        Assert.Equal(first.State!.MatchId, retry.State!.MatchId);
    }

    [Fact]
    public void Join_WhileInActiveMatch_SameKindReturnsExisting_DifferentKindConflicts()
    {
        var h = new MiniGameTestHarness();
        var first = h.Manager.Join("p1", MiniGameKind.WizardChess, new MiniGameJoinRequest(Seed: 3));

        var sameKind = h.Manager.Join("p1", MiniGameKind.WizardChess, new MiniGameJoinRequest(Seed: 8));
        Assert.True(sameKind.Success);
        Assert.Equal(first.State!.MatchId, sameKind.State!.MatchId);
        Assert.Equal(0, sameKind.Entry!.EntryFeeGalleons);
        Assert.True(sameKind.Entry.Waived);

        var otherKind = h.Manager.Join("p1", MiniGameKind.ExplodingSnap, new MiniGameJoinRequest(VsNpc: true));
        Assert.False(otherKind.Success);
        Assert.Equal(MiniGameErrorCode.AlreadyInMatch, otherKind.ErrorCode);
    }

    [Fact]
    public void Command_RejectsDuplicateOutOfOrderAndZeroSeq()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinSnapSolo(seed: 4);
        var matchId = join.State!.MatchId;
        var hiddenIndex = FindHiddenCard(join.State);

        var ok = h.Manager.Command("alice", matchId, 1, $"{{\"type\":\"flip\",\"index\":{hiddenIndex}}}");
        Assert.True(ok.Accepted, ok.Message);

        var duplicate = h.Manager.Command("alice", matchId, 1, $"{{\"type\":\"flip\",\"index\":{hiddenIndex}}}");
        Assert.False(duplicate.Accepted);
        Assert.Equal(MiniGameErrorCode.DuplicateOrOutOfOrderSeq, duplicate.ErrorCode);

        var outOfOrder = h.Manager.Command("alice", matchId, 0, $"{{\"type\":\"flip\",\"index\":{hiddenIndex}}}");
        Assert.False(outOfOrder.Accepted);
        Assert.Equal(MiniGameErrorCode.DuplicateOrOutOfOrderSeq, outOfOrder.ErrorCode);

        var state = h.Manager.GetPersonalizedState("alice", matchId)!;
        using var doc = MiniGameTestHarness.ParseState(state);
        Assert.Equal(1UL, doc.RootElement.GetProperty("lastSeq").GetUInt64());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{not json")]
    [InlineData("[1,2,3]")]
    [InlineData("null")]
    [InlineData("{\"type\":\"flip\",}")]
    public void Command_RejectsInvalidJson(string payload)
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinSnapSolo();
        var result = h.Manager.Command("alice", join.State!.MatchId, 1, payload);

        Assert.False(result.Accepted);
        Assert.Equal(MiniGameErrorCode.InvalidJson, result.ErrorCode);
    }

    [Fact]
    public void Command_RejectsOversizedJson_AndUnknownMatch_AndNonParticipant()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinSnapSolo();
        var matchId = join.State!.MatchId;

        var missing = h.Manager.Command("alice", "mg-missing", 1, "{\"type\":\"flip\",\"index\":0}");
        Assert.Equal(MiniGameErrorCode.MatchNotFound, missing.ErrorCode);

        var stranger = h.Manager.Command("mallory", matchId, 1, "{\"type\":\"flip\",\"index\":0}");
        Assert.False(stranger.Accepted);
        Assert.Equal(MiniGameErrorCode.NotParticipant, stranger.ErrorCode);
        Assert.Null(h.Manager.GetPersonalizedState("mallory", matchId));

        var oversized = h.Manager.Command("alice", matchId, 1, new string(' ', 17 * 1024));
        Assert.False(oversized.Accepted);
        Assert.Equal(MiniGameErrorCode.InvalidJson, oversized.ErrorCode);
    }

    [Fact]
    public void Command_RejectsUnknownActionType()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinSnapSolo();
        var result = h.Manager.Command("alice", join.State!.MatchId, 1, "{\"type\":\"dance\"}");

        Assert.False(result.Accepted);
        Assert.Equal(MiniGameErrorCode.UnknownCommand, result.ErrorCode);
    }

    [Fact]
    public void Completion_PublishesOnce_WithConfiguredRewardsAndStableIdempotencyKey()
    {
        var options = new MiniGamesOptions();
        options.Rewards.WinnerTickets = 3;
        options.Rewards.ParticipantTickets = 1;
        var h = new MiniGameTestHarness(options);
        var join = h.JoinChess(puzzleId: "back-rank-mate");

        var move = h.Manager.Command("alice", join.State!.MatchId, 1, "{\"type\":\"move\",\"from\":\"d1\",\"to\":\"d8\"}");
        Assert.True(move.Accepted, move.Message);
        Assert.NotNull(move.Completion);

        var later = h.Manager.GetPersonalizedState("alice", join.State.MatchId);
        Assert.NotNull(later);
        var drained = h.Manager.DrainCompletions();
        var completion = Assert.Single(drained);
        Assert.Equal(join.State.MatchId, completion.MatchId);
        Assert.Equal("puzzle_solved", completion.Reason);
        Assert.Equal("alice", completion.WinnerPlayerId);
        Assert.Equal($"minigame:{join.State.MatchId}:reward", completion.RewardIdempotencyKey);
        var grant = Assert.Single(completion.Rewards);
        Assert.Equal("alice", grant.PlayerId);
        Assert.Equal(2, grant.Tickets);
        Assert.Empty(h.Manager.DrainCompletions());
        Assert.Null(h.Manager.GetActiveMatch("alice"));
        Assert.Equal(completion.RewardIdempotencyKey, h.Manager.GetMatchResult(join.State.MatchId)!.RewardIdempotencyKey);
    }

    [Fact]
    public void PvpCompletion_RewardsWinnerAndParticipant_ExcludesNpc()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinSnapSolo();
        var matchId = join.State!.MatchId;

        for (var step = 0; step < 200 && MiniGameTestHarness.ReadPhase(h.Manager.GetPersonalizedState("alice", matchId)!) == "active"; step++)
        {
            h.Clock.AdvanceSeconds(5);
            h.Manager.Tick();
        }

        var completion = h.Manager.GetMatchResult(matchId);
        Assert.NotNull(completion);
        Assert.All(completion!.Rewards, r => Assert.NotEqual("npc:snap", r.PlayerId));
    }

    [Fact]
    public void Rematch_RejectsUnfinishedMatch_AndNonParticipant()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinGobstones();
        var unfinished = h.Manager.Rematch("alice", join.State!.MatchId);
        Assert.False(unfinished.Success);
        Assert.Equal(MiniGameErrorCode.MatchNotActive, unfinished.ErrorCode);

        var stranger = h.Manager.Rematch("mallory", join.State.MatchId);
        Assert.False(stranger.Success);
        Assert.Equal(MiniGameErrorCode.NotParticipant, stranger.ErrorCode);
    }

    [Fact]
    public void Rematch_CreatesFreshStateWithoutEntryFee_AndIsIdempotent()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinChess(puzzleId: "back-rank-mate");
        var matchId = join.State!.MatchId;
        Assert.True(h.Manager.Command("alice", matchId, 1, "{\"type\":\"move\",\"uci\":\"d1d8\"}").Accepted);

        var rematch = h.Manager.Rematch("alice", matchId);
        Assert.True(rematch.Success);
        Assert.NotEqual(matchId, rematch.State!.MatchId);
        Assert.Equal(0, rematch.Entry!.EntryFeeGalleons);
        Assert.True(rematch.Entry.IsRematch);
        Assert.True(rematch.Entry.Waived);
        Assert.Equal("active", MiniGameTestHarness.ReadPhase(rematch.State));
        Assert.Equal(0UL, ReadLastSeq(rematch.State));

        var secondCall = h.Manager.Rematch("alice", matchId);
        Assert.True(secondCall.Success);
        Assert.Equal(rematch.State.MatchId, secondCall.State!.MatchId);
    }

    [Fact]
    public async Task ConcurrentCommands_AreSerializedPerMatch()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinSnapSolo(seed: 12);
        var matchId = join.State!.MatchId;

        using var startGate = new ManualResetEventSlim(initialState: false);
        var tasks = Enumerable.Range(0, 20).Select(i => Task.Run(() =>
        {
            startGate.Wait();
            var index = i % 12;
            var result = h.Manager.Command("alice", matchId, 1, $"{{\"type\":\"flip\",\"index\":{index}}}");
            return (Index: index, Result: result);
        })).ToArray();

        startGate.Set();
        var attempts = await Task.WhenAll(tasks);
        var results = attempts.Select(a => a.Result).ToArray();

        var accepted = Assert.Single(results, r => r.Accepted);
        Assert.Equal(MiniGameErrorCode.None, accepted.ErrorCode);
        Assert.Equal(matchId, accepted.MatchId);
        Assert.Equal(1UL, accepted.CommandSeq);
        Assert.NotNull(accepted.State);
        Assert.Null(accepted.Completion);
        var acceptedIndex = attempts.Single(a => a.Result.Accepted).Index;

        var rejected = results.Where(r => !r.Accepted).ToArray();
        Assert.Equal(19, rejected.Length);
        Assert.All(rejected, r =>
        {
            Assert.Equal(MiniGameErrorCode.DuplicateOrOutOfOrderSeq, r.ErrorCode);
            Assert.Equal(matchId, r.MatchId);
            Assert.Equal(1UL, r.CommandSeq);
            Assert.Null(r.State);
            Assert.Null(r.Completion);
        });

        var state = h.Manager.GetPersonalizedState("alice", matchId);
        Assert.NotNull(state);
        using var doc = MiniGameTestHarness.ParseState(state);
        Assert.Equal("active", doc.RootElement.GetProperty("phase").GetString());
        Assert.Equal(1UL, doc.RootElement.GetProperty("lastSeq").GetUInt64());

        var board = doc.RootElement.GetProperty("board");
        var cards = board.GetProperty("cards").EnumerateArray().ToArray();
        Assert.Equal(12, cards.Length);
        Assert.Equal(11, cards.Count(c => c.GetProperty("state").GetString() == "hidden"));
        var nonHidden = Assert.Single(cards, c => c.GetProperty("state").GetString() != "hidden");
        Assert.Equal("revealed", nonHidden.GetProperty("state").GetString());
        Assert.Equal(acceptedIndex, nonHidden.GetProperty("index").GetInt32());
        Assert.Single(board.GetProperty("flippedIds").EnumerateArray());
    }

    [Fact]
    public async Task ConcurrentAscendingCommands_KeepBoardStateConsistent()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinSnapSolo(seed: 12);
        var matchId = join.State!.MatchId;

        using var startGate = new ManualResetEventSlim(initialState: false);
        var tasks = Enumerable.Range(1, 20).Select(i => Task.Run(() =>
        {
            startGate.Wait();
            var index = i % 12;
            var result = h.Manager.Command("alice", matchId, (ulong)i, $"{{\"type\":\"flip\",\"index\":{index}}}");
            return (Seq: (ulong)i, Result: result);
        })).ToArray();

        startGate.Set();
        var attempts = await Task.WhenAll(tasks);

        Assert.All(attempts, a =>
        {
            var r = a.Result;
            Assert.Equal(matchId, r.MatchId);
            Assert.Equal(a.Seq, r.CommandSeq);
            if (r.Accepted)
            {
                Assert.Equal(MiniGameErrorCode.None, r.ErrorCode);
                Assert.NotNull(r.State);
            }
            else
            {
                Assert.Contains(r.ErrorCode, new[]
                {
                    MiniGameErrorCode.DuplicateOrOutOfOrderSeq,
                    MiniGameErrorCode.InvalidAction,
                    MiniGameErrorCode.OutOfTurn,
                    MiniGameErrorCode.MatchAlreadyFinished,
                });
                if (r.ErrorCode == MiniGameErrorCode.DuplicateOrOutOfOrderSeq)
                {
                    Assert.Null(r.State);
                }

                if (r.State is not null)
                {
                    using var resultDoc = MiniGameTestHarness.ParseState(r.State);
                    Assert.Equal(matchId, resultDoc.RootElement.GetProperty("matchId").GetString());
                }
            }
        });

        var acceptedSeqs = attempts.Where(a => a.Result.Accepted).Select(a => a.Seq).ToArray();
        Assert.NotEmpty(acceptedSeqs);
        Assert.Equal(acceptedSeqs.Length, acceptedSeqs.Distinct().Count());

        var state = h.Manager.GetPersonalizedState("alice", matchId);
        Assert.NotNull(state);
        using var doc = MiniGameTestHarness.ParseState(state);
        Assert.Contains(doc.RootElement.GetProperty("phase").GetString(), new[] { "active", "finished" });
        Assert.Equal(20UL, doc.RootElement.GetProperty("lastSeq").GetUInt64());

        var board = doc.RootElement.GetProperty("board");
        var cards = board.GetProperty("cards").EnumerateArray().ToArray();
        Assert.Equal(12, cards.Length);
        Assert.All(cards, c =>
        {
            var cardState = c.GetProperty("state").GetString();
            Assert.Contains(cardState, new[] { "hidden", "revealed", "matched" });
            if (cardState == "hidden")
            {
                Assert.False(c.TryGetProperty("face", out _));
            }
        });

        var matchedCount = cards.Count(c => c.GetProperty("state").GetString() == "matched");
        var revealedCount = cards.Count(c => c.GetProperty("state").GetString() == "revealed");
        Assert.Equal(0, matchedCount % 2);
        Assert.Equal(matchedCount / 2, board.GetProperty("pairsMatched").GetInt32());
        Assert.InRange(revealedCount, 0, 2);
        Assert.Equal(revealedCount, board.GetProperty("flippedIds").GetArrayLength());
        Assert.InRange(matchedCount + revealedCount, 0, cards.Length);
    }

    [Fact]
    public void ModuleRegistration_ResolvesManagerAndClock()
    {
        var services = new ServiceCollection();
        services.AddMiniGamesModule();
        using var provider = services.BuildServiceProvider();

        Assert.NotNull(provider.GetService<IMiniGamesModule>());
        Assert.NotNull(provider.GetService<IMiniGameClock>());
        Assert.Same(provider.GetService<IMiniGameManager>(), provider.GetService<IMiniGameManager>());
    }

    [Fact]
    public void ModuleRegistration_BindsConfigurationSection()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MiniGames:Enabled"] = "true",
                ["MiniGames:Gobstones:EntryFeeGalleons"] = "9",
                ["MiniGames:ExplodingSnap:Enabled"] = "false",
                ["MiniGames:Rewards:WinnerTickets"] = "7",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddMiniGamesModule(config);
        using var provider = services.BuildServiceProvider();
        var manager = provider.GetRequiredService<IMiniGameManager>();

        var gobstones = manager.Join("p1", MiniGameKind.Gobstones);
        Assert.Equal(9, gobstones.Entry!.EntryFeeGalleons);

        var snap = manager.Join("p1", MiniGameKind.ExplodingSnap, new MiniGameJoinRequest(VsNpc: true));
        Assert.False(snap.Success);
        Assert.Equal(MiniGameErrorCode.FeatureDisabled, snap.ErrorCode);
    }

    private static int FindHiddenCard(MiniGameStateSnapshot snapshot)
    {
        using var doc = MiniGameTestHarness.ParseState(snapshot);
        return doc.RootElement.GetProperty("board").GetProperty("cards").EnumerateArray()
            .First(c => c.GetProperty("state").GetString() == "hidden")
            .GetProperty("index").GetInt32();
    }

    [Fact]
    public void WaitingLobby_LeaveCommand_CancelsLobby_AndAllowsNewJoin_ActiveLeaveForfeits()
    {
        var h = new MiniGameTestHarness();
        var waiting = h.Manager.Join("p1", MiniGameKind.Gobstones, new MiniGameJoinRequest(Seed: 2, EntrySpendKey: "mg-entry:Gobstones:k1", EntryFeeGalleons: 5));
        var matchId = waiting.State!.MatchId;
        Assert.Equal("waiting", MiniGameTestHarness.ReadPhase(waiting.State));

        var leave = h.Manager.Command("p1", matchId, 1, "{\"type\":\"leave\"}");
        Assert.True(leave.Accepted, leave.Message);
        Assert.Equal("cancelled", MiniGameTestHarness.ReadPhase(leave.State!));
        Assert.NotNull(leave.Completion);
        Assert.Equal("cancelled", leave.Completion!.Reason);
        Assert.Empty(leave.Completion.Rewards);
        var refund = Assert.Single(leave.Completion.EntryRefunds!);
        Assert.Equal("mg-entry:Gobstones:k1", refund.SpendKey);
        Assert.Equal(5, refund.AmountGalleons);
        Assert.Null(h.Manager.GetActiveMatch("p1"));
        Assert.Null(h.Manager.Reconnect("p1"));

        var chess = h.JoinChess("p1");
        Assert.Equal("active", MiniGameTestHarness.ReadPhase(chess.State!));
        var activeLeave = h.Manager.Command("p1", chess.State!.MatchId, 1, "{\"type\":\"leave\"}");
        Assert.True(activeLeave.Accepted, activeLeave.Message);
        Assert.Equal("finished", MiniGameTestHarness.ReadPhase(activeLeave.State!));
        Assert.Equal("forfeit", activeLeave.Completion!.Reason);
        Assert.Null(activeLeave.Completion.WinnerPlayerId);
        Assert.Null(h.Manager.GetActiveMatch("p1"));
    }

    [Fact]
    public void WaitingLobby_JoinDifferentGame_CancelsWaitingLobby()
    {
        var h = new MiniGameTestHarness();
        var waiting = h.Manager.Join("p1", MiniGameKind.Gobstones, new MiniGameJoinRequest(Seed: 2));
        var snap = h.Manager.Join("p1", MiniGameKind.ExplodingSnap, new MiniGameJoinRequest(VsNpc: true, Seed: 3));

        Assert.True(snap.Success, snap.Message);
        Assert.Equal("active", MiniGameTestHarness.ReadPhase(snap.State!));
        Assert.Equal("cancelled", MiniGameTestHarness.ReadPhase(h.Manager.GetPersonalizedState("p1", waiting.State!.MatchId)!));
        Assert.Equal(snap.State!.MatchId, h.Manager.GetActiveMatch("p1")!.MatchId);
    }

    [Fact]
    public void WaitingLobby_Disconnect_CancelsLobby_ReconnectDoesNotResurrect()
    {
        var h = new MiniGameTestHarness();
        var waiting = h.Manager.Join("p1", MiniGameKind.ExplodingSnap, new MiniGameJoinRequest(Seed: 3));
        Assert.Equal("waiting", MiniGameTestHarness.ReadPhase(waiting.State!));

        var disconnected = h.Manager.Disconnect("p1");
        Assert.NotNull(disconnected);
        Assert.Equal("cancelled", MiniGameTestHarness.ReadPhase(disconnected));
        Assert.Null(h.Manager.GetActiveMatch("p1"));
        Assert.Null(h.Manager.Reconnect("p1"));
        Assert.Equal("cancelled", MiniGameTestHarness.ReadPhase(h.Manager.GetPersonalizedState("p1", waiting.State!.MatchId)!));
    }

    [Fact]
    public void PvPRematch_RequiresMutualConsent_AndAwardsNoTickets()
    {
        var options = new MiniGamesOptions();
        options.GobstonesRules.MaxTurns = 2;
        var h = new MiniGameTestHarness(options);
        var join = h.JoinGobstones(seed: 2);
        var finishedId = join.State!.MatchId;

        for (var turn = 0; turn < 2; turn++)
        {
            var state = h.Manager.GetPersonalizedState("alice", finishedId)!;
            var active = MiniGameTestHarness.ReadActivePlayer(state)!;
            var ball = active == "alice" ? "p1-b2" : "p2-b2";
            Assert.True(h.Manager.Command(active, finishedId, 1, $"{{\"type\":\"shoot\",\"ballId\":\"{ball}\",\"angleDeg\":0,\"power\":0.2}}").Accepted);
            for (var i = 0; i < 100; i++)
            {
                h.Clock.AdvanceSeconds(0.1);
                h.Manager.Tick();
                using var doc = MiniGameTestHarness.ParseState(h.Manager.GetPersonalizedState("alice", finishedId)!);
                if (doc.RootElement.GetProperty("phase").GetString() != "active"
                    || !doc.RootElement.GetProperty("board").GetProperty("ballsMoving").GetBoolean())
                {
                    break;
                }
            }
        }

        Assert.Equal("finished", MiniGameTestHarness.ReadPhase(h.Manager.GetPersonalizedState("alice", finishedId)!));

        var offer = h.Manager.Rematch("alice", finishedId);
        Assert.True(offer.Success, offer.Message);
        Assert.Equal("waiting", MiniGameTestHarness.ReadPhase(offer.State!));
        Assert.True(offer.Entry!.Waived);
        Assert.Equal(0, offer.Entry.EntryFeeGalleons);
        Assert.Null(h.Manager.GetActiveMatch("bob"));

        var repeatOffer = h.Manager.Rematch("alice", finishedId);
        Assert.Equal("waiting", MiniGameTestHarness.ReadPhase(repeatOffer.State!));
        Assert.Equal(offer.State!.MatchId, repeatOffer.State!.MatchId);

        var viaJoin = h.Manager.Join("bob", MiniGameKind.Gobstones, new MiniGameJoinRequest(TableId: finishedId));
        Assert.True(viaJoin.Success, viaJoin.Message);
        Assert.Equal(offer.State.MatchId, viaJoin.State!.MatchId);
        Assert.Equal("active", MiniGameTestHarness.ReadPhase(viaJoin.State));
        Assert.True(viaJoin.Entry!.Waived);
        Assert.Equal(0, viaJoin.Entry.EntryFeeGalleons);

        for (var turn = 0; turn < 2; turn++)
        {
            var state = h.Manager.GetPersonalizedState("alice", offer.State.MatchId)!;
            var active = MiniGameTestHarness.ReadActivePlayer(state)!;
            var ball = active == "alice" ? "p1-b2" : "p2-b2";
            Assert.True(h.Manager.Command(active, offer.State.MatchId, 1, $"{{\"type\":\"shoot\",\"ballId\":\"{ball}\",\"angleDeg\":0,\"power\":0.2}}").Accepted);
            for (var i = 0; i < 100; i++)
            {
                h.Clock.AdvanceSeconds(0.1);
                h.Manager.Tick();
                using var doc = MiniGameTestHarness.ParseState(h.Manager.GetPersonalizedState("alice", offer.State.MatchId)!);
                if (doc.RootElement.GetProperty("phase").GetString() != "active"
                    || !doc.RootElement.GetProperty("board").GetProperty("ballsMoving").GetBoolean())
                {
                    break;
                }
            }
        }

        var rematchResult = h.Manager.GetMatchResult(offer.State.MatchId);
        Assert.NotNull(rematchResult);
        Assert.True(rematchResult!.IsRematch);
        Assert.Empty(rematchResult.Rewards);
        using var resultDoc = JsonDocument.Parse(rematchResult.ResultJson);
        Assert.Empty(resultDoc.RootElement.GetProperty("rewards").EnumerateArray());
        Assert.True(resultDoc.RootElement.GetProperty("isRematch").GetBoolean());
    }

    [Fact]
    public void PvPRematch_CancelAndExpiry_AllowFreshOffer()
    {
        var options = new MiniGamesOptions();
        options.RematchOfferTimeoutSeconds = 10;
        var h = new MiniGameTestHarness(options);
        var pvp = h.JoinGobstones("bob", "carol", seed: 2);
        var pvpId = pvp.State!.MatchId;
        for (var i = 0; i < 3; i++)
        {
            h.Clock.AdvanceSeconds(30.1);
            h.Manager.Tick();
        }

        Assert.Equal("finished", MiniGameTestHarness.ReadPhase(h.Manager.GetPersonalizedState("bob", pvpId)!));
        var offer1 = h.Manager.Rematch("bob", pvpId);
        Assert.Equal("waiting", MiniGameTestHarness.ReadPhase(offer1.State!));

        var leave = h.Manager.Command("bob", offer1.State!.MatchId, 1, "{\"type\":\"leave\"}");
        Assert.True(leave.Accepted);
        Assert.Equal("cancelled", MiniGameTestHarness.ReadPhase(leave.State!));

        var offer2 = h.Manager.Rematch("bob", pvpId);
        Assert.True(offer2.Success);
        Assert.NotEqual(offer1.State.MatchId, offer2.State!.MatchId);
        Assert.Equal("waiting", MiniGameTestHarness.ReadPhase(offer2.State));
        Assert.Null(h.Manager.GetActiveMatch("carol"));

        h.Clock.AdvanceSeconds(10.1);
        h.Manager.Tick();
        Assert.Equal("cancelled", MiniGameTestHarness.ReadPhase(h.Manager.GetPersonalizedState("bob", offer2.State.MatchId)!));
        Assert.Equal("rematch_expired", h.Manager.GetMatchResult(offer2.State.MatchId)!.Reason);
        Assert.Null(h.Manager.GetActiveMatch("bob"));
    }

    [Fact]
    public void SoloRematch_NeverAwardsTickets()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinChess(puzzleId: "back-rank-mate");
        Assert.True(h.Manager.Command("alice", join.State!.MatchId, 1, "{\"type\":\"move\",\"uci\":\"d1d8\"}").Accepted);
        Assert.Single(h.Manager.GetMatchResult(join.State.MatchId)!.Rewards);
        h.Manager.DrainCompletions();

        var currentMatchId = join.State.MatchId;
        for (var round = 0; round < 3; round++)
        {
            var rematch = h.Manager.Rematch("alice", currentMatchId);
            Assert.True(rematch.Success);
            Assert.Equal("active", MiniGameTestHarness.ReadPhase(rematch.State!));
            currentMatchId = rematch.State!.MatchId;

            string puzzleId;
            using (var doc = MiniGameTestHarness.ParseState(rematch.State))
            {
                puzzleId = doc.RootElement.GetProperty("board").GetProperty("puzzleId").GetString()!;
            }

            var puzzle = Hogsmeade.Server.Modules.MiniGames.Games.WizardChess.WizardChessPuzzles.FindById(puzzleId)!;
            ulong seq = 1;
            foreach (var move in puzzle.Solutions[0].Where((_, idx) => idx % 2 == 0))
            {
                Assert.True(h.Manager.Command("alice", currentMatchId, seq++, $"{{\"type\":\"move\",\"uci\":\"{move}\"}}").Accepted);
            }

            var result = h.Manager.GetMatchResult(currentMatchId)!;
            Assert.Equal("puzzle_solved", result.Reason);
            Assert.Empty(result.Rewards);
            Assert.Empty(h.Manager.DrainCompletions().SelectMany(c => c.Rewards));
        }
    }

    private static ulong ReadLastSeq(MiniGameStateSnapshot snapshot)
    {
        using var doc = MiniGameTestHarness.ParseState(snapshot);
        return doc.RootElement.GetProperty("lastSeq").GetUInt64();
    }
}
