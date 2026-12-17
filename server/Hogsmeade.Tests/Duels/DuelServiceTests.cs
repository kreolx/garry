using Hogsmeade.Server.Modules.Duels;

namespace Hogsmeade.Tests.Duels;

public sealed class DuelServiceTests
{
    private const string InstanceId = "d_0_0:i0";
    private const string InteriorId = "";

    [Fact]
    public void Constants_MatchAgreedDuelRules()
    {
        Assert.Equal(1000, DuelService.DefaultRating);
        Assert.Equal(25, DuelService.WinnerRatingDelta);
        Assert.Equal(0, DuelService.LoserRatingDelta);
        Assert.Equal(5, DuelService.DuelRewardGalleons);
        Assert.Equal(30_000L, DuelService.ChallengeLifetimeMs);
    }

    [Fact]
    public async Task TryCreateChallenge_CreatesPendingChallengeWithLifetime_AndRegistersDefaultRatings()
    {
        var service = new DuelService();
        const long nowMs = 1_000_000L;

        var created = service.TryCreateChallenge("p_a", "Alice", "p_b", "Bob", InstanceId, "interior_1", nowMs, out var challenge, out var error);

        Assert.True(created);
        Assert.Equal(string.Empty, error);
        Assert.False(string.IsNullOrWhiteSpace(challenge.ChallengeId));
        Assert.Equal("p_a", challenge.ChallengerId);
        Assert.Equal("Alice", challenge.ChallengerName);
        Assert.Equal("p_b", challenge.TargetId);
        Assert.Equal("Bob", challenge.TargetName);
        Assert.Equal(InstanceId, challenge.InstanceId);
        Assert.Equal("interior_1", challenge.InteriorId);
        Assert.Equal(nowMs + DuelService.ChallengeLifetimeMs, challenge.ExpiresAtUnixMs);
        Assert.Equal(DuelService.DefaultRating, await service.GetRatingAsync("p_a"));
        Assert.Equal(DuelService.DefaultRating, await service.GetRatingAsync("p_b"));
        Assert.False(service.TryGetDuelForPlayer("p_a", out _));
        Assert.False(service.TryGetDuelForPlayer("p_b", out _));
    }

    [Fact]
    public void TryCreateChallenge_RejectsEmptyOrSelfParticipants()
    {
        var service = new DuelService();

        Assert.False(service.TryCreateChallenge("", "Alice", "p_b", "Bob", InstanceId, InteriorId, 1000L, out _, out var emptyChallengerError));
        Assert.False(string.IsNullOrWhiteSpace(emptyChallengerError));

        Assert.False(service.TryCreateChallenge("p_a", "Alice", "", "Bob", InstanceId, InteriorId, 1000L, out _, out var emptyTargetError));
        Assert.False(string.IsNullOrWhiteSpace(emptyTargetError));

        Assert.False(service.TryCreateChallenge("p_a", "Alice", "p_a", "Alice", InstanceId, InteriorId, 1000L, out _, out var selfError));
        Assert.False(string.IsNullOrWhiteSpace(selfError));

        Assert.True(service.TryCreateChallenge("p_a", "Alice", "p_b", "Bob", InstanceId, InteriorId, 1000L, out _, out _));
    }

    [Fact]
    public void TryCreateChallenge_EnforcesSinglePendingChallengePerPlayer()
    {
        var service = new DuelService();
        Assert.True(service.TryCreateChallenge("p_a", "Alice", "p_b", "Bob", InstanceId, InteriorId, 1000L, out var first, out _));

        Assert.False(service.TryCreateChallenge("p_a", "Alice", "p_c", "Carol", InstanceId, InteriorId, 1001L, out _, out _));
        Assert.False(service.TryCreateChallenge("p_c", "Carol", "p_b", "Bob", InstanceId, InteriorId, 1001L, out _, out _));
        Assert.False(service.TryCreateChallenge("p_b", "Bob", "p_a", "Alice", InstanceId, InteriorId, 1001L, out _, out _));
        Assert.False(service.TryCreateChallenge("p_b", "Bob", "p_c", "Carol", InstanceId, InteriorId, 1001L, out _, out _));

        // Declining frees both participants for new challenges.
        var declined = service.Respond(first.ChallengeId, "p_b", accept: false, nowMs: 1002L);
        Assert.Equal(DuelResponseStatus.Declined, declined.Status);
        Assert.True(service.TryCreateChallenge("p_a", "Alice", "p_c", "Carol", InstanceId, InteriorId, 1003L, out _, out _));
    }

    [Fact]
    public void TryCreateChallenge_RejectsPlayersWhoAreAlreadyDueling()
    {
        var service = new DuelService();
        var duel = StartDuel(service, "p_a", "Alice", "p_b", "Bob", nowMs: 1000L);

        Assert.False(service.TryCreateChallenge("p_a", "Alice", "p_c", "Carol", InstanceId, InteriorId, 1001L, out _, out _));
        Assert.False(service.TryCreateChallenge("p_c", "Carol", "p_b", "Bob", InstanceId, InteriorId, 1001L, out _, out _));
        Assert.False(service.TryCreateChallenge("p_b", "Bob", "p_c", "Carol", InstanceId, InteriorId, 1001L, out _, out _));
        Assert.False(service.TryCreateChallenge("p_c", "Carol", "p_a", "Alice", InstanceId, InteriorId, 1001L, out _, out _));

        // Uninvolved players can still challenge each other.
        Assert.True(service.TryCreateChallenge("p_c", "Carol", "p_d", "Dave", InstanceId, InteriorId, 1002L, out _, out _));
        Assert.True(service.TryGetDuelForPlayer("p_a", out var active));
        Assert.Equal(duel.DuelId, active.DuelId);
    }

    [Fact]
    public void Respond_ReturnsNotFound_WhenChallengeDoesNotExist()
    {
        var service = new DuelService();

        var result = service.Respond("duelch-missing", "p_b", accept: true, nowMs: 1000L);

        Assert.Equal(DuelResponseStatus.NotFound, result.Status);
        Assert.Null(result.Challenge);
        Assert.Null(result.Duel);
    }

    [Fact]
    public void Respond_ReturnsNotAllowed_WhenResponderIsNotTarget_AndKeepsChallengePending()
    {
        var service = new DuelService();
        Assert.True(service.TryCreateChallenge("p_a", "Alice", "p_b", "Bob", InstanceId, InteriorId, 1000L, out var challenge, out _));

        var bystander = service.Respond(challenge.ChallengeId, "p_c", accept: true, nowMs: 1001L);
        Assert.Equal(DuelResponseStatus.NotAllowed, bystander.Status);
        Assert.Equal(challenge, bystander.Challenge);
        Assert.Null(bystander.Duel);

        var challenger = service.Respond(challenge.ChallengeId, "p_a", accept: true, nowMs: 1002L);
        Assert.Equal(DuelResponseStatus.NotAllowed, challenger.Status);
        Assert.Null(challenger.Duel);

        var accepted = service.Respond(challenge.ChallengeId, "p_b", accept: true, nowMs: 1003L);
        Assert.Equal(DuelResponseStatus.Accepted, accepted.Status);
        Assert.NotNull(accepted.Duel);
    }

    [Fact]
    public async Task Respond_Decline_RemovesChallengeWithoutStartingDuel()
    {
        var service = new DuelService();
        Assert.True(service.TryCreateChallenge("p_a", "Alice", "p_b", "Bob", InstanceId, InteriorId, 1000L, out var challenge, out _));

        var declined = service.Respond(challenge.ChallengeId, "p_b", accept: false, nowMs: 1001L);

        Assert.Equal(DuelResponseStatus.Declined, declined.Status);
        Assert.Equal(challenge, declined.Challenge);
        Assert.Null(declined.Duel);
        Assert.False(service.TryGetDuelForPlayer("p_a", out _));
        Assert.False(service.TryGetDuelForPlayer("p_b", out _));
        Assert.Equal(DuelResponseStatus.NotFound, service.Respond(challenge.ChallengeId, "p_b", accept: false, nowMs: 1002L).Status);
        Assert.Equal(DuelService.DefaultRating, await service.GetRatingAsync("p_a"));
        Assert.Equal(DuelService.DefaultRating, await service.GetRatingAsync("p_b"));
    }

    [Fact]
    public void Respond_Accept_StartsDuelAndTracksOpponents()
    {
        var service = new DuelService();
        Assert.True(service.TryCreateChallenge("p_a", "Alice", "p_b", "Bob", InstanceId, InteriorId, 1000L, out var challenge, out _));

        var accepted = service.Respond(challenge.ChallengeId, "p_b", accept: true, nowMs: 1001L);

        Assert.Equal(DuelResponseStatus.Accepted, accepted.Status);
        Assert.Equal(challenge, accepted.Challenge);
        var duel = Assert.IsType<DuelState>(accepted.Duel);
        Assert.False(string.IsNullOrWhiteSpace(duel.DuelId));
        Assert.Equal("p_a", duel.PlayerAId);
        Assert.Equal("Alice", duel.PlayerAName);
        Assert.Equal("p_b", duel.PlayerBId);
        Assert.Equal("Bob", duel.PlayerBName);
        Assert.Equal("p_b", duel.OpponentOf("p_a"));
        Assert.Equal("Bob", duel.OpponentNameOf("p_a"));
        Assert.Equal("p_a", duel.OpponentOf("p_b"));
        Assert.Equal("Alice", duel.OpponentNameOf("p_b"));
        Assert.Null(duel.OpponentOf("p_c"));
        Assert.Null(duel.OpponentNameOf("p_c"));

        Assert.True(service.TryGetDuelForPlayer("p_a", out var forA));
        Assert.Equal(duel, forA);
        Assert.True(service.TryGetDuelForPlayer("p_b", out var forB));
        Assert.Equal(duel, forB);
        Assert.False(service.TryGetDuelForPlayer("p_c", out _));
        Assert.True(service.TryGetDuel(duel.DuelId, out var byId));
        Assert.Equal(duel, byId);

        // An already consumed challenge cannot be accepted twice.
        Assert.Equal(DuelResponseStatus.NotFound, service.Respond(challenge.ChallengeId, "p_b", accept: true, nowMs: 1002L).Status);
    }

    [Fact]
    public void Respond_ReturnsExpired_WhenChallengeLifetimeElapsed()
    {
        var service = new DuelService();
        const long nowMs = 5_000L;
        Assert.True(service.TryCreateChallenge("p_a", "Alice", "p_b", "Bob", InstanceId, InteriorId, nowMs, out var challenge, out _));

        // Just before expiry the challenge is still valid; at ExpiresAtUnixMs it is expired.
        var expired = service.Respond(challenge.ChallengeId, "p_b", accept: true, nowMs: challenge.ExpiresAtUnixMs);

        Assert.Equal(DuelResponseStatus.Expired, expired.Status);
        Assert.Equal(challenge, expired.Challenge);
        Assert.Null(expired.Duel);
        Assert.False(service.TryGetDuelForPlayer("p_a", out _));
        Assert.False(service.TryGetDuelForPlayer("p_b", out _));
        Assert.Equal(DuelResponseStatus.NotFound, service.Respond(challenge.ChallengeId, "p_b", accept: true, nowMs: challenge.ExpiresAtUnixMs + 1).Status);
    }

    [Fact]
    public void TryCreateChallenge_PrunesExpiredChallengesSoPlayersCanChallengeAgain()
    {
        var service = new DuelService();
        Assert.True(service.TryCreateChallenge("p_a", "Alice", "p_b", "Bob", InstanceId, InteriorId, 1000L, out var stale, out _));

        var afterExpiry = 1000L + DuelService.ChallengeLifetimeMs;
        Assert.True(service.TryCreateChallenge("p_a", "Alice", "p_c", "Carol", InstanceId, InteriorId, afterExpiry, out var fresh, out _));
        Assert.NotEqual(stale.ChallengeId, fresh.ChallengeId);
        Assert.Equal(DuelResponseStatus.NotFound, service.Respond(stale.ChallengeId, "p_b", accept: true, afterExpiry).Status);
    }

    [Fact]
    public async Task CompleteDuel_AwardsWinnerRatingAndStats_AndLeavesLoserRatingUnchanged()
    {
        var service = new DuelService();
        var duel = StartDuel(service, "p_a", "Alice", "p_b", "Bob", nowMs: 1000L);

        var completion = await service.CompleteDuelAsync(duel.DuelId, "p_a");

        Assert.NotNull(completion);
        Assert.Equal(duel, completion.Duel);
        Assert.Equal("p_a", completion.WinnerId);
        Assert.Equal("Alice", completion.WinnerName);
        Assert.Equal("p_b", completion.LoserId);
        Assert.Equal("Bob", completion.LoserName);
        Assert.Equal(1025, completion.WinnerRating);
        Assert.Equal(1000, completion.LoserRating);
        Assert.Equal(DuelService.WinnerRatingDelta, completion.WinnerDelta);
        Assert.Equal(DuelService.LoserRatingDelta, completion.LoserDelta);
        Assert.Equal(1025, await service.GetRatingAsync("p_a"));
        Assert.Equal(1000, await service.GetRatingAsync("p_b"));
        Assert.False(service.TryGetDuelForPlayer("p_a", out _));
        Assert.False(service.TryGetDuelForPlayer("p_b", out _));
        Assert.False(service.TryGetDuel(duel.DuelId, out _));

        var board = await service.BuildLeaderboardAsync("p_b", "Bob");
        var winnerEntry = Assert.Single(board.Top, entry => entry.PlayerId == "p_a");
        Assert.Equal(1, winnerEntry.Rank);
        Assert.Equal(1, winnerEntry.Wins);
        Assert.Equal(0, winnerEntry.Losses);
        Assert.Equal(1025, winnerEntry.Rating);

        Assert.Equal(2, board.Self.Rank);
        Assert.Equal(0, board.Self.Wins);
        Assert.Equal(1, board.Self.Losses);
        Assert.Equal(1000, board.Self.Rating);

        // Rematch: previous loser can win and overtake on wins tie-break.
        var rematch = StartDuel(service, "p_b", "Bob", "p_a", "Alice", nowMs: 2000L);
        var rematchCompletion = await service.CompleteDuelAsync(rematch.DuelId, "p_b");
        Assert.NotNull(rematchCompletion);
        Assert.Equal(1025, rematchCompletion.WinnerRating);
        Assert.Equal(1025, rematchCompletion.LoserRating);
        var tied = await service.BuildLeaderboardAsync("p_a", "Alice");
        Assert.Equal("p_a", tied.Top[0].PlayerId); // "Alice" < "Bob" when rating and wins are tied.
        Assert.Equal(1, tied.Top[0].Wins);
        Assert.Equal(1, tied.Top[0].Losses);
    }

    [Fact]
    public async Task CompleteDuel_RejectsNonParticipantOrUnknownDuel_AndDoesNotCompleteTwice()
    {
        var service = new DuelService();
        var duel = StartDuel(service, "p_a", "Alice", "p_b", "Bob", nowMs: 1000L);

        Assert.Null(await service.CompleteDuelAsync("duel-missing", "p_a"));
        Assert.Null(await service.CompleteDuelAsync(duel.DuelId, "p_intruder"));
        Assert.True(service.TryGetDuelForPlayer("p_a", out _));

        Assert.NotNull(await service.CompleteDuelAsync(duel.DuelId, "p_b"));
        Assert.Null(await service.CompleteDuelAsync(duel.DuelId, "p_b"));
        Assert.Equal(1025, await service.GetRatingAsync("p_b"));
        Assert.Equal(1000, await service.GetRatingAsync("p_a"));
    }

    [Fact]
    public async Task CancelDuel_RemovesActiveDuelWithoutChangingRatingsOrStats()
    {
        var service = new DuelService();
        var duel = StartDuel(service, "p_a", "Alice", "p_b", "Bob", nowMs: 1000L);

        var cancelled = service.CancelDuel(duel.DuelId);

        Assert.Equal(duel, cancelled);
        Assert.Null(service.CancelDuel(duel.DuelId));
        Assert.False(service.TryGetDuelForPlayer("p_a", out _));
        Assert.False(service.TryGetDuelForPlayer("p_b", out _));
        Assert.Equal(DuelService.DefaultRating, await service.GetRatingAsync("p_a"));
        Assert.Equal(DuelService.DefaultRating, await service.GetRatingAsync("p_b"));

        // Challenges/cancelled duels do not persist profiles; ensure both participants before reading the board.
        await service.BuildLeaderboardAsync("p_b", "Bob");
        var board = await service.BuildLeaderboardAsync("p_a", "Alice");
        Assert.Equal(2, board.Top.Count);
        Assert.All(board.Top, entry =>
        {
            Assert.Equal(0, entry.Wins);
            Assert.Equal(0, entry.Losses);
            Assert.Equal(DuelService.DefaultRating, entry.Rating);
        });
        Assert.Contains(board.Top, entry => entry.PlayerId == "p_a" && entry.DisplayName == "Alice");
        Assert.Contains(board.Top, entry => entry.PlayerId == "p_b" && entry.DisplayName == "Bob");

        Assert.True(service.TryCreateChallenge("p_a", "Alice", "p_b", "Bob", InstanceId, InteriorId, 1500L, out _, out _));
    }

    [Fact]
    public void RemovePlayer_RemovesPendingChallengesForChallengerAndTarget()
    {
        var service = new DuelService();
        Assert.True(service.TryCreateChallenge("p_a", "Alice", "p_b", "Bob", InstanceId, InteriorId, 1000L, out var ab, out _));
        Assert.True(service.TryCreateChallenge("p_c", "Carol", "p_d", "Dave", InstanceId, InteriorId, 1000L, out var cd, out _));

        var asChallenger = service.RemovePlayer("p_a");
        Assert.Empty(asChallenger.CancelledDuels);
        var removedOutgoing = Assert.Single(asChallenger.RemovedChallenges);
        Assert.Equal(ab.ChallengeId, removedOutgoing.ChallengeId);

        var asTarget = service.RemovePlayer("p_d");
        Assert.Empty(asTarget.CancelledDuels);
        var removedIncoming = Assert.Single(asTarget.RemovedChallenges);
        Assert.Equal(cd.ChallengeId, removedIncoming.ChallengeId);

        var unknown = service.RemovePlayer("p_unknown");
        Assert.Empty(unknown.CancelledDuels);
        Assert.Empty(unknown.RemovedChallenges);

        Assert.Equal(DuelResponseStatus.NotFound, service.Respond(ab.ChallengeId, "p_b", accept: true, 1001L).Status);
        Assert.Equal(DuelResponseStatus.NotFound, service.Respond(cd.ChallengeId, "p_c", accept: true, 1001L).Status);
        Assert.True(service.TryCreateChallenge("p_b", "Bob", "p_c", "Carol", InstanceId, InteriorId, 1002L, out _, out _));
    }

    [Fact]
    public async Task RemovePlayer_CancelsActiveDuelWithoutAffectingOtherDuelsOrRatings()
    {
        var service = new DuelService();
        var ab = StartDuel(service, "p_a", "Alice", "p_b", "Bob", nowMs: 1000L);
        var cd = StartDuel(service, "p_c", "Carol", "p_d", "Dave", nowMs: 1000L);

        var cleanup = service.RemovePlayer("p_b");

        var cancelled = Assert.Single(cleanup.CancelledDuels);
        Assert.Equal(ab.DuelId, cancelled.DuelId);
        Assert.Empty(cleanup.RemovedChallenges);
        Assert.False(service.TryGetDuelForPlayer("p_a", out _));
        Assert.False(service.TryGetDuelForPlayer("p_b", out _));
        Assert.True(service.TryGetDuelForPlayer("p_c", out var carolDuel));
        Assert.Equal(cd.DuelId, carolDuel.DuelId);
        Assert.Equal(DuelService.DefaultRating, await service.GetRatingAsync("p_a"));
        Assert.Equal(DuelService.DefaultRating, await service.GetRatingAsync("p_b"));
    }

    [Fact]
    public async Task BuildLeaderboard_OrdersByRatingThenWinsThenDisplayNameThenPlayerId()
    {
        var service = new DuelService();
        var zedFirst = StartDuel(service, "p_zed", "Zed", "p_bag", "Bag", nowMs: 1000L);
        await service.CompleteDuelAsync(zedFirst.DuelId, "p_zed");
        var zedSecond = StartDuel(service, "p_zed", "Zed", "p_bag", "Bag", nowMs: 2000L);
        await service.CompleteDuelAsync(zedSecond.DuelId, "p_zed");

        var amyWins = StartDuel(service, "p_amy", "amy", "p_bag", "Bag", nowMs: 3000L);
        await service.CompleteDuelAsync(amyWins.DuelId, "p_amy");
        for (var i = 0; i < 3; i++)
        {
            var amyLoss = StartDuel(service, "p_amy", "amy", "p_foe", "Foe", nowMs: 4000L + i);
            await service.CompleteDuelAsync(amyLoss.DuelId, "p_foe");
        }

        var bobWins = StartDuel(service, "p_bob", "Bob", "p_bag", "Bag", nowMs: 5000L);
        await service.CompleteDuelAsync(bobWins.DuelId, "p_bob");

        // Same rating (1000) and same wins (0): ordinal-ignore-case name, then ordinal player id.
        await service.BuildLeaderboardAsync("p_same_b", "Same");
        await service.BuildLeaderboardAsync("p_same_a", "Same");
        await service.BuildLeaderboardAsync("p_new", "New");

        var board = await service.BuildLeaderboardAsync("p_zed", "ZedRenamed");

        // "Foe" has 1075 rating (3 wins against Amy).
        Assert.Equal(
            ["p_foe", "p_zed", "p_amy", "p_bob", "p_bag", "p_new", "p_same_a", "p_same_b"],
            board.Top.Select(entry => entry.PlayerId).ToArray());
        Assert.Equal("ZedRenamed", board.Top[1].DisplayName);
        Assert.Equal(2, board.Top[1].Wins);
        Assert.Equal(3, board.Top.Single(entry => entry.PlayerId == "p_amy").Losses);
        Assert.Equal(0, board.Top.Single(entry => entry.PlayerId == "p_bob").Losses);
        // Losses are not a tie-breaker: Bag (4 losses) still precedes New (0 losses) alphabetically at 1000 rating.
        Assert.Equal(4, board.Top.Single(entry => entry.PlayerId == "p_bag").Losses);
        Assert.Equal(2, board.Self.Rank);
        Assert.Equal("p_zed", board.Self.PlayerId);
    }

    [Fact]
    public async Task BuildLeaderboard_CapsTopAtTwenty_AndReturnsPersonalizedSelfOutsideTop()
    {
        var service = new DuelService();
        for (var i = 0; i < 24; i++)
        {
            await service.BuildLeaderboardAsync($"p_{i:D2}", $"Player{i:D2}");
        }

        var decisive = StartDuel(service, "p_24", "Player24", "p_00", "Player00", nowMs: 1000L);
        await service.CompleteDuelAsync(decisive.DuelId, "p_24");

        var board = await service.BuildLeaderboardAsync("p_23", "Player23");

        Assert.Equal(20, board.Top.Count);
        for (var i = 0; i < board.Top.Count; i++)
        {
            Assert.Equal(i + 1, board.Top[i].Rank);
        }

        Assert.Equal("p_24", board.Top[0].PlayerId);
        Assert.Equal(1025, board.Top[0].Rating);
        // Losses are not part of the tie-break: Player00 (0 wins, 1 loss) sorts before Player01 by name.
        Assert.Equal("p_00", board.Top[1].PlayerId);
        Assert.Equal(1, board.Top[1].Losses);
        Assert.Equal("p_18", board.Top[19].PlayerId);
        Assert.DoesNotContain(board.Top, entry => entry.PlayerId == "p_23");

        Assert.Equal("p_23", board.Self.PlayerId);
        Assert.Equal(25, board.Self.Rank);
        Assert.Equal(DuelService.DefaultRating, board.Self.Rating);

        var newcomer = await service.BuildLeaderboardAsync("p_25", "Player25");
        Assert.Equal(26, newcomer.Self.Rank);
        Assert.Equal(DuelService.DefaultRating, newcomer.Self.Rating);
        Assert.Equal(0, newcomer.Self.Wins);
        Assert.Equal(0, newcomer.Self.Losses);
    }

    private static DuelState StartDuel(DuelService service, string challengerId, string challengerName, string targetId, string targetName, long nowMs)
    {
        Assert.True(service.TryCreateChallenge(challengerId, challengerName, targetId, targetName, InstanceId, InteriorId, nowMs, out var challenge, out var error), error);
        var response = service.Respond(challenge.ChallengeId, targetId, accept: true, nowMs + 1);
        Assert.Equal(DuelResponseStatus.Accepted, response.Status);
        return Assert.IsType<DuelState>(response.Duel);
    }
}
