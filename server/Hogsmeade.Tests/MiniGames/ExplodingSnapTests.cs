using System.Text.Json;
using Hogsmeade.Server.Modules.MiniGames;
using Xunit;

namespace Hogsmeade.Tests.MiniGames;

public sealed class ExplodingSnapTests
{
    [Fact]
    public void Shuffle_IsDeterministicForSameSeed_AndNotIdentity()
    {
        var h1 = new MiniGameTestHarness();
        var h2 = new MiniGameTestHarness();
        var h3 = new MiniGameTestHarness();

        var d1 = MapDeckByPlaying(h1, h1.JoinSnapPvp(seed: 123).State!.MatchId);
        var d2 = MapDeckByPlaying(h2, h2.JoinSnapPvp(seed: 123).State!.MatchId);
        var d3 = MapDeckByPlaying(h3, h3.JoinSnapPvp(seed: 124).State!.MatchId);

        Assert.Equal(12, d1.Count);
        Assert.Equal(d1.OrderBy(kv => kv.Key), d2.OrderBy(kv => kv.Key));
        Assert.NotEqual(d1.OrderBy(kv => kv.Key), d3.OrderBy(kv => kv.Key));
        Assert.Equal(6, d1.Values.Distinct().Count());
        Assert.Equal(2, d1.Values.Count(v => v == "exploding"));
    }

    [Fact]
    public void Deck16_HasEightPairs()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinSnapPvp(seed: 5, deckSize: 16);
        using var doc = MiniGameTestHarness.ParseState(join.State!);
        var board = doc.RootElement.GetProperty("board");
        Assert.Equal(16, board.GetProperty("deckSize").GetInt32());
        Assert.Equal(8, board.GetProperty("pairsTotal").GetInt32());
        Assert.Equal(16, board.GetProperty("cards").GetArrayLength());
    }

    [Fact]
    public void HiddenCards_NeverExposeFace_ToEitherPlayer()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinSnapPvp(seed: 9);
        var matchId = join.State!.MatchId;

        foreach (var viewer in new[] { "alice", "bob" })
        {
            using var doc = MiniGameTestHarness.ParseState(h.Manager.GetPersonalizedState(viewer, matchId)!);
            Assert.All(doc.RootElement.GetProperty("board").GetProperty("cards").EnumerateArray(), card =>
            {
                Assert.Equal("hidden", card.GetProperty("state").GetString());
                Assert.False(card.TryGetProperty("face", out _));
            });
        }

        var active = MiniGameTestHarness.ReadActivePlayer(join.State)!;
        var flip = h.Manager.Command(active, matchId, 1, "{\"type\":\"flip\",\"index\":0}");
        Assert.True(flip.Accepted);
        using var bobView = MiniGameTestHarness.ParseState(h.Manager.GetPersonalizedState("bob", matchId)!);
        var cards = bobView.RootElement.GetProperty("board").GetProperty("cards").EnumerateArray().ToArray();
        Assert.True(cards[0].TryGetProperty("face", out _));
        Assert.All(cards.Skip(1), c => Assert.False(c.TryGetProperty("face", out _)));
    }

    [Fact]
    public void Flip_RejectsSameCardTwice_MatchedCard_AndInvalidIndex()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinSnapPvp(seed: 21);
        var matchId = join.State!.MatchId;
        var deck = MapDeckByPlaying(h, matchId);
        var pair = deck.GroupBy(kv => kv.Value).First(g => g.Key != "exploding").Select(kv => kv.Key).ToArray();

        var h2 = new MiniGameTestHarness();
        var matchId2 = h2.JoinSnapPvp(seed: 21).State!.MatchId;
        var active = MiniGameTestHarness.ReadActivePlayer(h2.Manager.GetPersonalizedState("alice", matchId2)!)!;

        Assert.True(h2.Manager.Command(active, matchId2, 1, $"{{\"type\":\"flip\",\"index\":{pair[0]}}}").Accepted);
        var sameCard = h2.Manager.Command(active, matchId2, 2, $"{{\"type\":\"flip\",\"index\":{pair[0]}}}");
        Assert.False(sameCard.Accepted);
        Assert.Equal(MiniGameErrorCode.InvalidAction, sameCard.ErrorCode);

        Assert.True(h2.Manager.Command(active, matchId2, 3, $"{{\"type\":\"flip\",\"index\":{pair[1]}}}").Accepted);
        Assert.Equal(active, MiniGameTestHarness.ReadActivePlayer(h2.Manager.GetPersonalizedState(active, matchId2)!));

        var matchedCard = h2.Manager.Command(active, matchId2, 4, $"{{\"type\":\"flip\",\"cardId\":\"c{pair[0]}\"}}");
        Assert.False(matchedCard.Accepted);
        Assert.Equal(MiniGameErrorCode.InvalidAction, matchedCard.ErrorCode);

        var badIndex = h2.Manager.Command(active, matchId2, 5, "{\"type\":\"flip\",\"index\":99}");
        Assert.False(badIndex.Accepted);
    }

    [Fact]
    public void Match_GrantsPoint_AndExtraTurn()
    {
        var seedHarness = new MiniGameTestHarness();
        var deck = MapDeckByPlaying(seedHarness, seedHarness.JoinSnapPvp(seed: 33).State!.MatchId);
        var pair = deck.GroupBy(kv => kv.Value).First(g => g.Key != "exploding").Select(kv => kv.Key).ToArray();

        var h = new MiniGameTestHarness();
        var matchId = h.JoinSnapPvp(seed: 33).State!.MatchId;
        var active = MiniGameTestHarness.ReadActivePlayer(h.Manager.GetPersonalizedState("alice", matchId)!)!;

        Assert.True(h.Manager.Command(active, matchId, 1, $"{{\"type\":\"flip\",\"index\":{pair[0]}}}").Accepted);
        var second = h.Manager.Command(active, matchId, 2, $"{{\"type\":\"flip\",\"index\":{pair[1]}}}");
        Assert.True(second.Accepted, second.Message);

        using var doc = MiniGameTestHarness.ParseState(second.State!);
        var players = doc.RootElement.GetProperty("players").EnumerateArray().ToArray();
        Assert.Equal(1, players.Single(p => p.GetProperty("id").GetString() == active).GetProperty("score").GetInt32());
        Assert.Equal(active, MiniGameTestHarness.ReadActivePlayer(second.State!));
        Assert.Equal(2, doc.RootElement.GetProperty("board").GetProperty("cards").EnumerateArray()
            .Count(c => c.GetProperty("state").GetString() == "matched"));
    }

    [Fact]
    public void Mismatch_KeepsCardsVisibleDuringResolve_ThenFlipsBackAndPassesTurn()
    {
        var seedHarness = new MiniGameTestHarness();
        var deck = MapDeckByPlaying(seedHarness, seedHarness.JoinSnapPvp(seed: 44).State!.MatchId);
        var mismatch = deck.GroupBy(kv => kv.Value).Take(2).Select(g => g.First().Key).ToArray();

        var h = new MiniGameTestHarness();
        var matchId = h.JoinSnapPvp(seed: 44).State!.MatchId;
        var active = MiniGameTestHarness.ReadActivePlayer(h.Manager.GetPersonalizedState("alice", matchId)!)!;
        var other = active == "alice" ? "bob" : "alice";

        Assert.True(h.Manager.Command(active, matchId, 1, $"{{\"type\":\"flip\",\"index\":{mismatch[0]}}}").Accepted);
        var second = h.Manager.Command(active, matchId, 2, $"{{\"type\":\"flip\",\"index\":{mismatch[1]}}}");
        Assert.True(second.Accepted);

        using (var doc = MiniGameTestHarness.ParseState(second.State!))
        {
            Assert.Equal(active, MiniGameTestHarness.ReadActivePlayer(second.State!));
            Assert.True(doc.RootElement.GetProperty("board").GetProperty("resolveAtMs").ValueKind == JsonValueKind.Number);
            Assert.Equal(2, doc.RootElement.GetProperty("board").GetProperty("flippedIds").GetArrayLength());
        }

        var locked = h.Manager.Command(other, matchId, 1, $"{{\"type\":\"flip\",\"index\":{mismatch[0]}}}");
        Assert.False(locked.Accepted);
        Assert.Equal(MiniGameErrorCode.OutOfTurn, locked.ErrorCode);

        h.Clock.AdvanceSeconds(0.5);
        h.Manager.Tick();
        using (var mid = MiniGameTestHarness.ParseState(h.Manager.GetPersonalizedState(active, matchId)!))
        {
            Assert.Equal(2, mid.RootElement.GetProperty("board").GetProperty("flippedIds").GetArrayLength());
        }

        h.Clock.AdvanceSeconds(0.6);
        h.Manager.Tick();
        var after = h.Manager.GetPersonalizedState(other, matchId)!;
        Assert.Equal(other, MiniGameTestHarness.ReadActivePlayer(after));
        using var afterDoc = MiniGameTestHarness.ParseState(after);
        Assert.Equal(0, afterDoc.RootElement.GetProperty("board").GetProperty("flippedIds").GetArrayLength());
        Assert.All(afterDoc.RootElement.GetProperty("board").GetProperty("cards").EnumerateArray(),
            c => Assert.Equal("hidden", c.GetProperty("state").GetString()));
    }

    [Fact]
    public void ExplodingPair_AppliesFixedPenalty_AndPassesTurnWithoutExtraTurn()
    {
        var seedHarness = new MiniGameTestHarness();
        var deck = MapDeckByPlaying(seedHarness, seedHarness.JoinSnapPvp(seed: 55).State!.MatchId);
        var exploding = deck.Where(kv => kv.Value == "exploding").Select(kv => kv.Key).ToArray();
        Assert.Equal(2, exploding.Length);

        var h = new MiniGameTestHarness();
        var matchId = h.JoinSnapPvp(seed: 55).State!.MatchId;
        var active = MiniGameTestHarness.ReadActivePlayer(h.Manager.GetPersonalizedState("alice", matchId)!)!;
        var other = active == "alice" ? "bob" : "alice";

        Assert.True(h.Manager.Command(active, matchId, 1, $"{{\"type\":\"flip\",\"index\":{exploding[0]}}}").Accepted);
        var second = h.Manager.Command(active, matchId, 2, $"{{\"type\":\"flip\",\"index\":{exploding[1]}}}");
        Assert.True(second.Accepted, second.Message);

        using var doc = MiniGameTestHarness.ParseState(second.State!);
        var players = doc.RootElement.GetProperty("players").EnumerateArray().ToArray();
        Assert.Equal(-2, players.Single(p => p.GetProperty("id").GetString() == active).GetProperty("score").GetInt32());
        Assert.Equal(other, MiniGameTestHarness.ReadActivePlayer(second.State!));
        Assert.Equal(2, doc.RootElement.GetProperty("board").GetProperty("cards").EnumerateArray()
            .Count(c => c.GetProperty("state").GetString() == "matched"));
    }

    [Fact]
    public void TurnTimeout10Seconds_FlipsBackSingleCard_AndPassesTurn()
    {
        var h = new MiniGameTestHarness();
        var matchId = h.JoinSnapPvp(seed: 66).State!.MatchId;
        var active = MiniGameTestHarness.ReadActivePlayer(h.Manager.GetPersonalizedState("alice", matchId)!)!;
        var other = active == "alice" ? "bob" : "alice";

        Assert.True(h.Manager.Command(active, matchId, 1, "{\"type\":\"flip\",\"index\":3}").Accepted);
        h.Clock.AdvanceSeconds(9.9);
        h.Manager.Tick();
        Assert.Equal(active, MiniGameTestHarness.ReadActivePlayer(h.Manager.GetPersonalizedState(active, matchId)!));

        h.Clock.AdvanceSeconds(0.2);
        h.Manager.Tick();
        var state = h.Manager.GetPersonalizedState(other, matchId)!;
        Assert.Equal(other, MiniGameTestHarness.ReadActivePlayer(state));
        using var doc = MiniGameTestHarness.ParseState(state);
        Assert.Equal(0, doc.RootElement.GetProperty("board").GetProperty("flippedIds").GetArrayLength());
        Assert.Equal("hidden", doc.RootElement.GetProperty("board").GetProperty("cards")[3].GetProperty("state").GetString());
    }

    [Fact]
    public void Overall90Seconds_EndsMatch_ByScoreOrDraw()
    {
        var h = new MiniGameTestHarness();
        var matchId = h.JoinSnapPvp(seed: 77).State!.MatchId;
        var active = MiniGameTestHarness.ReadActivePlayer(h.Manager.GetPersonalizedState("alice", matchId)!)!;
        Assert.True(h.Manager.Command(active, matchId, 1, "{\"type\":\"flip\",\"index\":0}").Accepted);

        h.Clock.AdvanceSeconds(89.9);
        h.Manager.Tick();
        Assert.Equal("active", MiniGameTestHarness.ReadPhase(h.Manager.GetPersonalizedState("alice", matchId)!));

        h.Clock.AdvanceSeconds(0.2);
        h.Manager.Tick();
        var completion = h.Manager.GetMatchResult(matchId);
        Assert.NotNull(completion);
        Assert.Equal("time_limit", completion!.Reason);
        Assert.True(completion.IsDraw);
        Assert.Equal(1, completion.Rewards.Single(r => r.PlayerId == active).Tickets);
    }

    [Fact]
    public void AllPairsMatched_EndsMatchBeforeOverallTimer()
    {
        var seedHarness = new MiniGameTestHarness();
        var deck = MapDeckByPlaying(seedHarness, seedHarness.JoinSnapPvp(seed: 88).State!.MatchId);
        var h = new MiniGameTestHarness();
        var matchId = h.JoinSnapSolo(seed: 88).State!.MatchId;

        for (var step = 0; step < 40 && MiniGameTestHarness.ReadPhase(h.Manager.GetPersonalizedState("alice", matchId)!) == "active"; step++)
        {
            var state = h.Manager.GetPersonalizedState("alice", matchId)!;
            var active = MiniGameTestHarness.ReadActivePlayer(state)!;
            if (active == "npc:snap")
            {
                h.Clock.AdvanceSeconds(2.2);
                h.Manager.Tick();
                continue;
            }

            var matchedFaces = GetCards(state).Where(c => c.State == "matched").Select(c => c.Face).ToHashSet();
            var nextPair = deck.GroupBy(kv => kv.Value).First(g => !matchedFaces.Contains(g.Key)).Select(kv => kv.Key).ToArray();
            Assert.True(h.Manager.Command("alice", matchId, 100 + (ulong)(step * 2), $"{{\"type\":\"flip\",\"index\":{nextPair[0]}}}").Accepted);
            Assert.True(h.Manager.Command("alice", matchId, 101 + (ulong)(step * 2), $"{{\"type\":\"flip\",\"index\":{nextPair[1]}}}").Accepted);
        }

        var completion = h.Manager.GetMatchResult(matchId);
        Assert.NotNull(completion);
        Assert.Equal("all_pairs_matched", completion!.Reason);
        Assert.True(completion.DurationMs < 90_000);
        Assert.Equal("alice", completion.WinnerPlayerId);
        Assert.Equal(3, completion.Rewards.Single(r => r.PlayerId == "alice").Tickets);
    }

    [Fact]
    public void SoloVsNpc_NpcMakesLegalDeterministicMovesViaTick()
    {
        var h1 = new MiniGameTestHarness();
        var h2 = new MiniGameTestHarness();
        var m1 = h1.JoinSnapSolo(seed: 99).State!.MatchId;
        var m2 = h2.JoinSnapSolo(seed: 99).State!.MatchId;

        // Human flips 0 and 1, then lets NPC play out the game.
        Assert.True(h1.Manager.Command("alice", m1, 1, "{\"type\":\"flip\",\"index\":0}").Accepted);
        Assert.True(h1.Manager.Command("alice", m1, 2, "{\"type\":\"flip\",\"index\":1}").Accepted);
        Assert.True(h2.Manager.Command("alice", m2, 1, "{\"type\":\"flip\",\"index\":0}").Accepted);
        Assert.True(h2.Manager.Command("alice", m2, 2, "{\"type\":\"flip\",\"index\":1}").Accepted);

        for (var step = 0; step < 120; step++)
        {
            h1.Clock.AdvanceSeconds(0.5);
            h2.Clock.AdvanceSeconds(0.5);
            h1.Manager.Tick();
            h2.Manager.Tick();

            var s1 = h1.Manager.GetPersonalizedState("alice", m1)!;
            var s2 = h2.Manager.GetPersonalizedState("alice", m2)!;
            Assert.Equal(s1.StateJson.Replace(m1, "MATCH"), s2.StateJson.Replace(m2, "MATCH"));

            if (MiniGameTestHarness.ReadPhase(s1) != "active")
            {
                break;
            }
        }

        var completion = h1.Manager.GetMatchResult(m1);
        Assert.NotNull(completion);
        Assert.Equal("all_pairs_matched", completion!.Reason);
        Assert.Equal(3, completion.Scores.Values.Sum());
    }

    [Fact]
    public void SoloVsNpc_NpcUsesPubliclyRevealedMemory_ToCompleteKnownPair()
    {
        var seedHarness = new MiniGameTestHarness();
        var deck = MapDeckByPlaying(seedHarness, seedHarness.JoinSnapPvp(seed: 101).State!.MatchId);
        var groups = deck.GroupBy(kv => kv.Value).ToArray();
        var pairA = groups[0].Select(kv => kv.Key).ToArray();
        var pairB = groups[1].Select(kv => kv.Key).ToArray();

        var h = new MiniGameTestHarness();
        var matchId = h.JoinSnapSolo(seed: 101).State!.MatchId;

        // Alice reveals pairA cards separately? No: reveal one card of pairA and mismatch with pairB[0].
        Assert.True(h.Manager.Command("alice", matchId, 1, $"{{\"type\":\"flip\",\"index\":{pairA[0]}}}").Accepted);
        Assert.True(h.Manager.Command("alice", matchId, 2, $"{{\"type\":\"flip\",\"index\":{pairB[0]}}}").Accepted);
        h.Clock.AdvanceSeconds(1.1);
        h.Manager.Tick();
        Assert.Equal("npc:snap", MiniGameTestHarness.ReadActivePlayer(h.Manager.GetPersonalizedState("alice", matchId)!));

        // NPC now remembers pairA[0]. When it eventually flips pairA[1], it must flip pairA[0] as its second card.
        var sawKnownPairCompletion = false;
        for (var step = 0; step < 30 && MiniGameTestHarness.ReadPhase(h.Manager.GetPersonalizedState("alice", matchId)!) == "active"; step++)
        {
            var state = h.Manager.GetPersonalizedState("alice", matchId)!;
            var active = MiniGameTestHarness.ReadActivePlayer(state)!;
            if (active == "alice")
            {
                var cards = GetCards(state).Where(c => c.State == "hidden").Select(c => c.Index).ToArray();
                if (cards.Length < 2)
                {
                    break;
                }

                h.Manager.Command("alice", matchId, (ulong)(200 + step * 2), $"{{\"type\":\"flip\",\"index\":{cards[0]}}}");
                h.Manager.Command("alice", matchId, (ulong)(201 + step * 2), $"{{\"type\":\"flip\",\"index\":{cards[1]}}}");
                h.Clock.AdvanceSeconds(1.1);
                h.Manager.Tick();
                continue;
            }

            var before = GetCards(state);
            h.Clock.AdvanceSeconds(0.5);
            h.Manager.Tick();
            var after = h.Manager.GetPersonalizedState("alice", matchId)!;
            var afterCards = GetCards(after);
            if (afterCards.First(c => c.Index == pairA[0]).State == "matched"
                && afterCards.First(c => c.Index == pairA[1]).State == "matched")
            {
                sawKnownPairCompletion = true;
            }
        }

        Assert.True(sawKnownPairCompletion);
    }

    [Fact]
    public void SoloVsNpc_DisconnectContinuesMatch_AndReconnectRestoresState()
    {
        var h = new MiniGameTestHarness();
        var matchId = h.JoinSnapSolo(seed: 111).State!.MatchId;

        h.Manager.Disconnect("alice");
        using (var disconnectedDoc = MiniGameTestHarness.ParseState(h.Manager.GetPersonalizedState("alice", matchId)!))
        {
            Assert.False(disconnectedDoc.RootElement.GetProperty("players")[0].GetProperty("connected").GetBoolean());
        }

        // While Alice is away, her 10s turn expires, the NPC plays, and the overall 90s clock still ends the game.
        h.Clock.AdvanceSeconds(90.1);
        h.Manager.Tick();
        var completion = h.Manager.GetMatchResult(matchId);
        Assert.NotNull(completion);
        Assert.Contains(completion!.Reason, new[] { "all_pairs_matched", "time_limit" });

        var recovered = h.Manager.Reconnect("alice");
        Assert.NotNull(recovered);
        Assert.Equal("finished", MiniGameTestHarness.ReadPhase(recovered));
        using var finalDoc = MiniGameTestHarness.ParseState(recovered);
        Assert.True(finalDoc.RootElement.GetProperty("result").ValueKind == JsonValueKind.Object);
    }

    [Fact]
    public void SoloVsNpc_ReconnectMidMatch_AllowsHumanToResume()
    {
        var h = new MiniGameTestHarness();
        var matchId = h.JoinSnapSolo(seed: 112).State!.MatchId;

        h.Manager.Disconnect("alice");
        h.Clock.AdvanceSeconds(12);
        h.Manager.Tick();

        var resumed = h.Manager.Reconnect("alice");
        Assert.NotNull(resumed);
        Assert.Equal("active", MiniGameTestHarness.ReadPhase(resumed));

        for (var step = 0; step < 10 && MiniGameTestHarness.ReadActivePlayer(resumed) != "alice"; step++)
        {
            h.Clock.AdvanceSeconds(1);
            h.Manager.Tick();
            resumed = h.Manager.GetPersonalizedState("alice", matchId);
            if (resumed is null || MiniGameTestHarness.ReadPhase(resumed) != "active")
            {
                return;
            }
        }

        var hidden = GetCards(resumed!).First(c => c.State == "hidden").Index;
        var flip = h.Manager.Command("alice", matchId, 1, $"{{\"type\":\"flip\",\"index\":{hidden}}}");
        Assert.True(flip.Accepted, flip.Message);
    }

    [Fact]
    public void Pvp_DisconnectBeyondGrace_Forfeits()
    {
        var h = new MiniGameTestHarness();
        var matchId = h.JoinSnapPvp(seed: 121).State!.MatchId;

        h.Manager.Disconnect("alice");
        h.Clock.AdvanceSeconds(29.9);
        h.Manager.Tick();
        Assert.Equal("active", MiniGameTestHarness.ReadPhase(h.Manager.GetPersonalizedState("bob", matchId)!));

        h.Manager.Reconnect("alice");
        h.Clock.AdvanceSeconds(1);
        h.Manager.Disconnect("bob");
        h.Clock.AdvanceSeconds(30.1);
        h.Manager.Tick();

        var completion = h.Manager.GetMatchResult(matchId);
        Assert.NotNull(completion);
        Assert.Equal("disconnect_forfeit", completion!.Reason);
        Assert.Equal("alice", completion.WinnerPlayerId);
    }

    [Fact]
    public void BothDisconnected_WaitsForSecondGrace_ThenDraws()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinSnapPvp(seed: 2);
        var matchId = join.State!.MatchId;

        h.Manager.Disconnect("alice");
        h.Clock.AdvanceSeconds(10);
        h.Manager.Disconnect("bob");

        // Alice has been disconnected for 35s (grace expired), bob for 25s (still within grace).
        h.Clock.AdvanceSeconds(25);
        h.Manager.Tick();

        Assert.Equal("active", MiniGameTestHarness.ReadPhase(h.Manager.GetPersonalizedState("alice", matchId)!));
        Assert.Null(h.Manager.GetMatchResult(matchId));

        // Bob's grace expires as well (31s disconnected) -> both disconnected -> draw.
        h.Clock.AdvanceSeconds(6);
        h.Manager.Tick();

        Assert.Equal("finished", MiniGameTestHarness.ReadPhase(h.Manager.GetPersonalizedState("alice", matchId)!));
        var completion = h.Manager.GetMatchResult(matchId);
        Assert.NotNull(completion);
        Assert.Equal("both_disconnected", completion!.Reason);
        Assert.True(completion.IsDraw);
        Assert.Null(completion.WinnerPlayerId);

        Assert.Equal(2, completion.Rewards.Count);
        Assert.All(completion.Rewards, r =>
        {
            Assert.Contains(r.PlayerId, new[] { "alice", "bob" });
            Assert.Equal(1, r.Tickets);
            Assert.Equal("draw", r.RewardKind);
        });

        using var resultDoc = JsonDocument.Parse(completion.ResultJson);
        // MiniGameJson omits null properties (WhenWritingNull), so a draw has no winnerId in JSON.
        Assert.False(resultDoc.RootElement.TryGetProperty("winnerId", out _));
        Assert.True(resultDoc.RootElement.GetProperty("isDraw").GetBoolean());
    }

    [Fact]
    public void BothDisconnected_OneExpired_ReconnectOther_ImmediatelyWinsByForfeit()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinSnapPvp(seed: 2);
        var matchId = join.State!.MatchId;

        h.Manager.Disconnect("alice");
        h.Clock.AdvanceSeconds(10);
        h.Manager.Disconnect("bob");

        // Alice's grace has expired (35s), bob is still within grace (25s).
        h.Clock.AdvanceSeconds(25);
        var snapshot = h.Manager.Reconnect("bob");

        Assert.NotNull(snapshot);
        Assert.Equal("finished", MiniGameTestHarness.ReadPhase(snapshot!));

        var completion = h.Manager.GetMatchResult(matchId);
        Assert.NotNull(completion);
        Assert.Equal("disconnect_forfeit", completion!.Reason);
        Assert.Equal("bob", completion.WinnerPlayerId);
        Assert.False(completion.IsDraw);

        var winner = Assert.Single(completion.Rewards, r => r.PlayerId == "bob");
        Assert.Equal(3, winner.Tickets);
        Assert.Equal("winner", winner.RewardKind);
        var loser = Assert.Single(completion.Rewards, r => r.PlayerId == "alice");
        Assert.Equal(1, loser.Tickets);
        Assert.Equal("participant", loser.RewardKind);

        using var resultDoc = JsonDocument.Parse(completion.ResultJson);
        Assert.Equal("bob", resultDoc.RootElement.GetProperty("winnerId").GetString());
        Assert.False(resultDoc.RootElement.GetProperty("isDraw").GetBoolean());
    }

    [Fact]
    public void BothDisconnected_PausesOverallTimer_AndEndsByDisconnectNotTimeLimit()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinSnapPvp(seed: 2);
        var matchId = join.State!.MatchId;

        h.Manager.Disconnect("alice");
        h.Manager.Disconnect("bob");

        // Both grace periods expire at 30s, well before the 90s overall time limit.
        h.Clock.AdvanceSeconds(95);
        h.Manager.Tick();

        Assert.Equal("finished", MiniGameTestHarness.ReadPhase(h.Manager.GetPersonalizedState("alice", matchId)!));
        var completion = h.Manager.GetMatchResult(matchId);
        Assert.NotNull(completion);
        Assert.Equal("both_disconnected", completion!.Reason);
        Assert.True(completion.IsDraw);
        Assert.Null(completion.WinnerPlayerId);
    }

    [Fact]
    public void SingleDisconnectExpired_ForfeitsEvenWhenOverallTimeLimitReached()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinSnapPvp(seed: 2);
        var matchId = join.State!.MatchId;

        h.Manager.Disconnect("alice");

        // Alice's 30s grace expires long before the 90s overall time limit; disconnect forfeit takes precedence.
        h.Clock.AdvanceSeconds(95);
        h.Manager.Tick();

        Assert.Equal("finished", MiniGameTestHarness.ReadPhase(h.Manager.GetPersonalizedState("bob", matchId)!));
        var completion = h.Manager.GetMatchResult(matchId);
        Assert.NotNull(completion);
        Assert.Equal("disconnect_forfeit", completion!.Reason);
        Assert.Equal("bob", completion.WinnerPlayerId);
        Assert.False(completion.IsDraw);
    }

    [Fact]
    public void Rematch_CreatesFreshDeckWithoutEntryFee()
    {
        var h = new MiniGameTestHarness();
        var matchId = h.JoinSnapSolo(seed: 131).State!.MatchId;
        h.Clock.AdvanceSeconds(90.1);
        h.Manager.Tick();
        Assert.NotNull(h.Manager.GetMatchResult(matchId));

        var rematch = h.Manager.Rematch("alice", matchId);
        Assert.True(rematch.Success);
        Assert.True(rematch.Entry!.Waived);
        Assert.Equal(0, rematch.Entry.EntryFeeGalleons);
        using var doc = MiniGameTestHarness.ParseState(rematch.State!);
        Assert.Equal("active", doc.RootElement.GetProperty("phase").GetString());
        Assert.Equal(12, doc.RootElement.GetProperty("board").GetProperty("cards").GetArrayLength());
        Assert.Equal(0, doc.RootElement.GetProperty("board").GetProperty("pairsMatched").GetInt32());
    }

    private static Dictionary<int, string> MapDeckByPlaying(MiniGameTestHarness h, string matchId)
    {
        var seen = new Dictionary<int, string>();
        var seq = new Dictionary<string, ulong> { ["alice"] = 0, ["bob"] = 0 };
        for (var turn = 0; turn < 40 && seen.Count < 12; turn++)
        {
            var state = h.Manager.GetPersonalizedState("alice", matchId)!;
            if (MiniGameTestHarness.ReadPhase(state) != "active")
            {
                break;
            }

            var active = MiniGameTestHarness.ReadActivePlayer(state)!;
            var hidden = GetCards(state).Where(c => c.State == "hidden" && !seen.ContainsKey(c.Index)).Select(c => c.Index).ToArray();
            if (hidden.Length < 2)
            {
                break;
            }

            Assert.True(h.Manager.Command(active, matchId, ++seq[active], $"{{\"type\":\"flip\",\"index\":{hidden[0]}}}").Accepted);
            Assert.True(h.Manager.Command(active, matchId, ++seq[active], $"{{\"type\":\"flip\",\"index\":{hidden[1]}}}").Accepted);
            foreach (var card in GetCards(h.Manager.GetPersonalizedState("alice", matchId)!))
            {
                if (card.Face is not null)
                {
                    seen[card.Index] = card.Face;
                }
            }

            h.Clock.AdvanceSeconds(1.1);
            h.Manager.Tick();
        }

        return seen;
    }

    private static List<CardView> GetCards(MiniGameStateSnapshot snapshot)
    {
        using var doc = MiniGameTestHarness.ParseState(snapshot);
        return doc.RootElement.GetProperty("board").GetProperty("cards").EnumerateArray()
            .Select(c => new CardView(
                c.GetProperty("index").GetInt32(),
                c.GetProperty("state").GetString()!,
                c.TryGetProperty("face", out var f) ? f.GetString() : null))
            .ToList();
    }

    private sealed record CardView(int Index, string State, string? Face);
}
