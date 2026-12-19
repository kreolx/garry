using System.Numerics;
using Google.Protobuf;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Duels;
using Hogsmeade.Server.Modules.Realtime;
using Hogsmeade.Server.Modules.World;
using Hogsmeade.Tests.Realtime;
using Microsoft.Extensions.DependencyInjection;

namespace Hogsmeade.Tests.Integration;

public sealed class RealtimeDuelTests
{
    [Fact]
    public async Task JoinWorld_SendsLeaderboard_AndLeaderboardRequestReturnsPersonalizedEntries()
    {
        using var server = new RealtimeServerFixture();
        await using var alice = await server.ConnectAndJoinAsync("Alice");
        await using var bob = await server.ConnectAndJoinAsync("Bob");

        // JoinWorld pushes an initial leaderboard right after ShopCatalog.
        var joinBoard = await WaitForMessageAsync(alice, MessageType.DuelLeaderboard, DuelLeaderboard.Parser);
        Assert.NotNull(joinBoard.Self);
        Assert.Equal(alice.PlayerId, joinBoard.Self.PlayerId);
        Assert.Equal("Alice", joinBoard.Self.DisplayName);
        Assert.Equal(DuelService.DefaultRating, joinBoard.Self.Rating);
        Assert.Equal(0, joinBoard.Self.Wins);
        Assert.Equal(0, joinBoard.Self.Losses);
        Assert.Equal(1, joinBoard.Self.Rank);

        await bob.SendAsync(MessageType.DuelLeaderboardRequest, new DuelLeaderboardRequest(), requestId: "bob-board");
        var bobBoard = await WaitForMessageAsync(bob, MessageType.DuelLeaderboard, DuelLeaderboard.Parser, board => board.Top.Count == 2);
        Assert.Equal(bob.PlayerId, bobBoard.Self.PlayerId);
        Assert.Equal("Bob", bobBoard.Self.DisplayName);
        Assert.Equal(DuelService.DefaultRating, bobBoard.Self.Rating);
        Assert.Equal(2, bobBoard.Top.Count);
        Assert.All(bobBoard.Top, entry =>
        {
            Assert.Equal(DuelService.DefaultRating, entry.Rating);
            Assert.Equal(0, entry.Wins);
            Assert.Equal(0, entry.Losses);
        });
        Assert.Contains(bobBoard.Top, entry => entry.PlayerId == alice.PlayerId && entry.Rank == 1);
        Assert.Contains(bobBoard.Top, entry => entry.PlayerId == bob.PlayerId && entry.Rank == 2);
    }

    [Fact]
    public async Task DeclinedChallenge_NotifiesChallenger_WithoutChangingWalletHealthOrRating()
    {
        using var server = new RealtimeServerFixture();
        var (aliceCookie, _, _) = await server.LoginAsync("Alice");
        await server.GrantAsync(aliceCookie, 100);
        await using var alice = await server.ConnectAsync(aliceCookie);
        await alice.HelloAsync();
        await alice.JoinAsync();

        var (bobCookie, _, _) = await server.LoginAsync("Bob");
        await server.GrantAsync(bobCookie, 50);
        await using var bob = await server.ConnectAsync(bobCookie);
        await bob.HelloAsync();
        await bob.JoinAsync();

        Assert.Equal(100L, alice.Wallet!.Galleons);
        Assert.Equal(50L, bob.Wallet!.Galleons);

        await LearnStupefyAsync(server, alice, "learn-stupefy-decline-alice");
        await LearnStupefyAsync(server, bob, "learn-stupefy-decline-bob");

        PlacePlayer(server, alice.PlayerId, new Vector2(900f, 1040f));
        PlacePlayer(server, bob.PlayerId, new Vector2(950f, 1040f));

        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = bob.PlayerId,
            Kind = InteractionKind.DuelChallenge,
        }, requestId: "challenge-decline");
        var challengeResult = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "challenge-decline");
        Assert.True(challengeResult.Success, $"{challengeResult.ErrorCode}: {challengeResult.Message}");

        var challenge = await WaitForMessageAsync(bob, MessageType.DuelChallenge, DuelChallenge.Parser);
        Assert.False(string.IsNullOrWhiteSpace(challenge.ChallengeId));
        Assert.Equal(alice.PlayerId, challenge.ChallengerPlayerId);
        Assert.Equal("Alice", challenge.ChallengerDisplayName);
        Assert.True(challenge.ExpiresAtUnixMs > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

        await bob.SendAsync(MessageType.DuelResponse, new DuelResponse
        {
            ChallengeId = challenge.ChallengeId,
            Accept = false,
        }, requestId: "decline-response");
        var declineResult = await bob.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "decline-response");
        Assert.True(declineResult.Success, $"{declineResult.ErrorCode}: {declineResult.Message}");

        var declinedEvent = await WaitForMessageAsync(alice, MessageType.DuelEvent, DuelEvent.Parser);
        Assert.Equal(DuelEventKind.Declined, declinedEvent.Kind);
        Assert.Equal(challenge.ChallengeId, declinedEvent.DuelId);
        Assert.Equal(bob.PlayerId, declinedEvent.OpponentPlayerId);
        Assert.Equal("Bob", declinedEvent.OpponentDisplayName);

        Assert.DoesNotContain(alice.Skipped, e => e.Type == MessageType.DuelEvent && DuelEvent.Parser.ParseFrom(e.Payload).Kind != DuelEventKind.Declined);
        Assert.DoesNotContain(bob.Skipped, e => e.Type == MessageType.DuelEvent);
        Assert.DoesNotContain(alice.Skipped, e => e.Type == MessageType.WalletBalance);
        Assert.DoesNotContain(bob.Skipped, e => e.Type == MessageType.WalletBalance);

        var aliceSnapshot = await RequestFullSnapshotAsync(alice);
        var bobSnapshot = await RequestFullSnapshotAsync(bob);
        Assert.Equal(100.0, aliceSnapshot.Players.Single(p => p.PlayerId == alice.PlayerId).HealthCurrent, 6);
        Assert.Equal(100.0, bobSnapshot.Players.Single(p => p.PlayerId == bob.PlayerId).HealthCurrent, 6);

        await alice.SendAsync(MessageType.DuelLeaderboardRequest, new DuelLeaderboardRequest(), requestId: "board-after-decline");
        var board = await WaitForMessageAsync(alice, MessageType.DuelLeaderboard, DuelLeaderboard.Parser, b => b.Top.Count >= 2);
        Assert.Equal(alice.PlayerId, board.Self.PlayerId);
        Assert.Equal(DuelService.DefaultRating, board.Self.Rating);
        Assert.Equal(0, board.Self.Wins);
        Assert.Equal(0, board.Self.Losses);
        Assert.Contains(board.Top, e => e.PlayerId == alice.PlayerId && e.Rating == 1000 && e.Wins == 0 && e.Losses == 0);
        Assert.Contains(board.Top, e => e.PlayerId == bob.PlayerId && e.Rating == 1000 && e.Wins == 0 && e.Losses == 0);
    }

    [Fact]
    public async Task Challenge_RejectsSelfTooFarDuplicateAndBusyTargets()
    {
        using var server = new RealtimeServerFixture();
        var (aliceCookie, _, _) = await server.LoginAsync("Alice");
        await server.GrantAsync(aliceCookie, 100);
        await using var alice = await server.ConnectAsync(aliceCookie);
        await alice.HelloAsync();
        await alice.JoinAsync();
        var (bobCookie, _, _) = await server.LoginAsync("Bob");
        await server.GrantAsync(bobCookie, 100);
        await using var bob = await server.ConnectAsync(bobCookie);
        await bob.HelloAsync();
        await bob.JoinAsync();
        var (carolCookie, _, _) = await server.LoginAsync("Carol");
        await server.GrantAsync(carolCookie, 100);
        await using var carol = await server.ConnectAsync(carolCookie);
        await carol.HelloAsync();
        await carol.JoinAsync();

        await LearnStupefyAsync(server, alice, "learn-stupefy-busy-alice");
        await LearnStupefyAsync(server, bob, "learn-stupefy-busy-bob");
        await LearnStupefyAsync(server, carol, "learn-stupefy-busy-carol");

        PlacePlayer(server, alice.PlayerId, new Vector2(900f, 1040f));
        PlacePlayer(server, bob.PlayerId, new Vector2(956f, 1040f));
        PlacePlayer(server, carol.PlayerId, new Vector2(900f, 1400f));

        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = alice.PlayerId,
            Kind = InteractionKind.DuelChallenge,
        }, requestId: "duel-self");
        var selfResult = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "duel-self");
        Assert.False(selfResult.Success);
        Assert.Equal(ErrorCode.InvalidPayload, selfResult.ErrorCode);

        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = carol.PlayerId,
            Kind = InteractionKind.DuelChallenge,
        }, requestId: "duel-too-far");
        var tooFarResult = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "duel-too-far");
        Assert.False(tooFarResult.Success);
        Assert.Equal(ErrorCode.PermissionDenied, tooFarResult.ErrorCode);

        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = bob.PlayerId,
            Kind = InteractionKind.DuelChallenge,
        }, requestId: "duel-valid");
        Assert.True((await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "duel-valid")).Success);
        var challenge = await WaitForMessageAsync(bob, MessageType.DuelChallenge, DuelChallenge.Parser);

        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = bob.PlayerId,
            Kind = InteractionKind.DuelChallenge,
        }, requestId: "duel-duplicate");
        var duplicate = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "duel-duplicate");
        Assert.False(duplicate.Success);
        Assert.Equal(ErrorCode.Conflict, duplicate.ErrorCode);

        PlacePlayer(server, carol.PlayerId, new Vector2(950f, 1080f));
        await carol.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = bob.PlayerId,
            Kind = InteractionKind.DuelChallenge,
        }, requestId: "duel-busy-target");
        var busyTarget = await carol.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "duel-busy-target");
        Assert.False(busyTarget.Success);
        Assert.Equal(ErrorCode.Conflict, busyTarget.ErrorCode);

        await carol.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = alice.PlayerId,
            Kind = InteractionKind.DuelChallenge,
        }, requestId: "duel-busy-challenger");
        var busyChallenger = await carol.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "duel-busy-challenger");
        Assert.False(busyChallenger.Success);
        Assert.Equal(ErrorCode.Conflict, busyChallenger.ErrorCode);

        await bob.SendAsync(MessageType.DuelResponse, new DuelResponse
        {
            ChallengeId = "duelch-unknown",
            Accept = true,
        }, requestId: "respond-unknown");
        var unknown = await bob.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "respond-unknown");
        Assert.False(unknown.Success);
        Assert.Equal(ErrorCode.NotFound, unknown.ErrorCode);

        await carol.SendAsync(MessageType.DuelResponse, new DuelResponse
        {
            ChallengeId = challenge.ChallengeId,
            Accept = true,
        }, requestId: "respond-not-target");
        var notTarget = await carol.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "respond-not-target");
        Assert.False(notTarget.Success);
        Assert.Equal(ErrorCode.NotFound, notTarget.ErrorCode);

        await bob.SendAsync(MessageType.DuelResponse, new DuelResponse
        {
            ChallengeId = challenge.ChallengeId,
            Accept = false,
        }, requestId: "respond-decline");
        Assert.True((await bob.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "respond-decline")).Success);
        Assert.Equal(DuelEventKind.Declined, (await WaitForMessageAsync(alice, MessageType.DuelEvent, DuelEvent.Parser)).Kind);

        // Once the pending challenge is resolved, Bob is free to accept new challenges.
        await carol.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = bob.PlayerId,
            Kind = InteractionKind.DuelChallenge,
        }, requestId: "duel-after-decline");
        Assert.True((await carol.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "duel-after-decline")).Success);
        var newChallenge = await WaitForMessageAsync(bob, MessageType.DuelChallenge, DuelChallenge.Parser, c => c.ChallengerPlayerId == carol.PlayerId);
        Assert.NotEqual(challenge.ChallengeId, newChallenge.ChallengeId);
    }

    [Fact]
    public async Task FullDuel_TwoAvadaKedavraCasts_SettleRewardsRatingsHealthAndLeaderboard()
    {
        using var server = new RealtimeServerFixture();
        var (aliceCookie, _, _) = await server.LoginAsync("Alice");
        await using var alice = await server.ConnectAsync(aliceCookie);
        await alice.HelloAsync();
        await alice.JoinAsync();
        var (bobCookie, _, _) = await server.LoginAsync("Bob");
        await server.GrantAsync(bobCookie, 100);
        await using var bob = await server.ConnectAsync(bobCookie);
        await bob.HelloAsync();
        await bob.JoinAsync();
        await server.GrantAsync(aliceCookie, 100);

        await alice.SendAsync(MessageType.ChunkRequest, new ChunkRequest { ChunkX = 0, ChunkY = 0 });
        var chunk = await alice.WaitForAsync(
            MessageType.ChunkDescriptor,
            ChunkDescriptor.Parser,
            c => c.ChunkX == 0 && c.ChunkY == 0);
        Assert.Equal("village", chunk.Biome);
        var teacher = Assert.Single(chunk.Npcs, npc => npc.Role == "spell_teacher" && npc.DialogueId == "lake_dark");

        PlacePlayer(server, alice.PlayerId, new Vector2(teacher.Position.X + 24f, teacher.Position.Y));
        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = teacher.NpcId,
            Kind = InteractionKind.LearnSpell,
            OptionId = "avada_kedavra",
        }, requestId: "learn-avada");
        var learned = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "learn-avada");
        Assert.True(learned.Success, $"{learned.ErrorCode}: {learned.Message}");
        Assert.Equal(36L, learned.Wallet.Galleons);

        // Both duelists need a learned attack spell to participate in duels.
        await LearnStupefyAsync(server, bob, "learn-stupefy-bob");

        await alice.SendAsync(MessageType.DuelLeaderboardRequest, new DuelLeaderboardRequest(), requestId: "board-before-duel");
        var beforeBoard = await WaitForMessageAsync(alice, MessageType.DuelLeaderboard, DuelLeaderboard.Parser, b => b.Top.Count >= 2);
        Assert.Equal(DuelService.DefaultRating, beforeBoard.Self.Rating);
        Assert.Equal(0, beforeBoard.Self.Wins);
        Assert.Equal(0, beforeBoard.Self.Losses);

        PlacePlayer(server, alice.PlayerId, new Vector2(900f, 1040f));
        PlacePlayer(server, bob.PlayerId, new Vector2(956f, 1040f));
        var positioned = await RequestFullSnapshotAsync(bob);
        Assert.Equal(100.0, positioned.Players.Single(p => p.PlayerId == bob.PlayerId).HealthCurrent, 6);

        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = bob.PlayerId,
            Kind = InteractionKind.DuelChallenge,
        }, requestId: "full-duel-challenge");
        Assert.True((await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "full-duel-challenge")).Success);
        var challenge = await WaitForMessageAsync(bob, MessageType.DuelChallenge, DuelChallenge.Parser);

        await bob.SendAsync(MessageType.DuelResponse, new DuelResponse
        {
            ChallengeId = challenge.ChallengeId,
            Accept = true,
        }, requestId: "full-duel-accept");
        Assert.True((await bob.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "full-duel-accept")).Success);

        var aliceStarted = await WaitForMessageAsync(alice, MessageType.DuelEvent, DuelEvent.Parser, e => e.Kind == DuelEventKind.Started);
        var bobStarted = await WaitForMessageAsync(bob, MessageType.DuelEvent, DuelEvent.Parser, e => e.Kind == DuelEventKind.Started);
        Assert.False(string.IsNullOrWhiteSpace(aliceStarted.DuelId));
        Assert.Equal(aliceStarted.DuelId, bobStarted.DuelId);
        Assert.Equal(bob.PlayerId, aliceStarted.OpponentPlayerId);
        Assert.Equal("Bob", aliceStarted.OpponentDisplayName);
        Assert.Equal(DuelService.DefaultRating, aliceStarted.YourRating);
        Assert.Equal(alice.PlayerId, bobStarted.OpponentPlayerId);
        Assert.Equal("Alice", bobStarted.OpponentDisplayName);
        Assert.Equal(DuelService.DefaultRating, bobStarted.YourRating);

        // First cast: 100 - 55 = 45 health, duel continues.
        await alice.SendAsync(MessageType.CastSpell, new CastSpell
        {
            InputSeq = 1,
            SpellId = "avada_kedavra",
            TargetPosition = new Vec2 { X = 956f, Y = 1040f },
            Direction = Direction.Right,
        }, requestId: "avada-cast-1");
        var firstCast = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "avada-cast-1");
        Assert.True(firstCast.Success, $"{firstCast.ErrorCode}: {firstCast.Message}");
        Assert.Equal(1UL, firstCast.InputSeq);

        var firstEffect = await WaitForMessageAsync(bob, MessageType.SpellEffect, SpellEffect.Parser, e => e.SpellId == "avada_kedavra");
        Assert.Equal(alice.PlayerId, firstEffect.OwnerPlayerId);
        Assert.Equal(bob.PlayerId, firstEffect.TargetPlayerId);
        Assert.Equal("damage_kill", firstEffect.EffectKey);
        Assert.Equal(55f, firstEffect.Power, 3);

        var afterFirst = await RequestFullSnapshotAsync(bob);
        Assert.Equal(45.0, afterFirst.Players.Single(p => p.PlayerId == bob.PlayerId).HealthCurrent, 6);
        Assert.Equal(100.0, afterFirst.Players.Single(p => p.PlayerId == bob.PlayerId).HealthMax, 6);
        Assert.DoesNotContain(alice.Skipped, e => e.Type == MessageType.DuelEvent && DuelEvent.Parser.ParseFrom(e.Payload).Kind == DuelEventKind.Ended);

        // avada_kedavra cooldown is 3400 ms with the starter wand (speed x1).
        await Task.Delay(3600);

        // Second cast: 45 - 55 <= 1 -> clamps at 1, ends the duel and restores both to 100.
        await alice.SendAsync(MessageType.CastSpell, new CastSpell
        {
            InputSeq = 2,
            SpellId = "avada_kedavra",
            TargetPosition = new Vec2 { X = 956f, Y = 1040f },
            Direction = Direction.Right,
        }, requestId: "avada-cast-2");
        var secondCast = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "avada-cast-2");
        Assert.True(secondCast.Success, $"{secondCast.ErrorCode}: {secondCast.Message}");

        var (aliceEnded, aliceEndedSeq) = await WaitForSequencedAsync(alice, MessageType.DuelEvent, DuelEvent.Parser, e => e.Kind == DuelEventKind.Ended);
        var (bobEnded, bobEndedSeq) = await WaitForSequencedAsync(bob, MessageType.DuelEvent, DuelEvent.Parser, e => e.Kind == DuelEventKind.Ended);

        Assert.Equal(aliceStarted.DuelId, aliceEnded.DuelId);
        Assert.Equal(aliceStarted.DuelId, bobEnded.DuelId);
        Assert.Equal(alice.PlayerId, aliceEnded.WinnerPlayerId);
        Assert.Equal("Alice", aliceEnded.WinnerDisplayName);
        Assert.Equal(bob.PlayerId, aliceEnded.LoserPlayerId);
        Assert.Equal("Bob", aliceEnded.LoserDisplayName);
        Assert.Equal(bob.PlayerId, aliceEnded.OpponentPlayerId);
        Assert.Equal(DuelService.DuelRewardGalleons, aliceEnded.GalleonsReward);
        Assert.Equal(DuelService.WinnerRatingDelta, aliceEnded.RatingDelta);
        Assert.Equal(1025, aliceEnded.YourRating);

        Assert.Equal(alice.PlayerId, bobEnded.WinnerPlayerId);
        Assert.Equal(bob.PlayerId, bobEnded.LoserPlayerId);
        Assert.Equal(alice.PlayerId, bobEnded.OpponentPlayerId);
        Assert.Equal(DuelService.DuelRewardGalleons, bobEnded.GalleonsReward);
        Assert.Equal(DuelService.LoserRatingDelta, bobEnded.RatingDelta);
        Assert.Equal(DuelService.DefaultRating, bobEnded.YourRating);

        // Winner receives the +5 galleons grant via WalletBalance (100 - 64 lesson + 5 reward = 41).
        var rewardWallet = await WaitForMessageAsync(alice, MessageType.WalletBalance, WalletBalance.Parser, w => w.Galleons == 41L);
        Assert.Equal(41L, rewardWallet.Galleons);
        Assert.DoesNotContain(bob.Skipped, e => e.Type == MessageType.WalletBalance);

        // Both receive personalized leaderboards pushed on settlement.
        var alicePushedBoard = await WaitForMessageAsync(alice, MessageType.DuelLeaderboard, DuelLeaderboard.Parser, b => b.Self.Wins == 1);
        Assert.Equal(alice.PlayerId, alicePushedBoard.Self.PlayerId);
        Assert.Equal(1025, alicePushedBoard.Self.Rating);
        Assert.Equal(1, alicePushedBoard.Self.Rank);
        Assert.Equal(1, alicePushedBoard.Self.Wins);
        Assert.Equal(0, alicePushedBoard.Self.Losses);
        Assert.Equal(alice.PlayerId, alicePushedBoard.Top[0].PlayerId);
        Assert.Equal(1, alicePushedBoard.Top[0].Rank);
        var bobInAliceTop = Assert.Single(alicePushedBoard.Top, e => e.PlayerId == bob.PlayerId);
        Assert.Equal(2, bobInAliceTop.Rank);
        Assert.Equal(1000, bobInAliceTop.Rating);
        Assert.Equal(0, bobInAliceTop.Wins);
        Assert.Equal(1, bobInAliceTop.Losses);

        var bobPushedBoard = await WaitForMessageAsync(bob, MessageType.DuelLeaderboard, DuelLeaderboard.Parser, b => b.Self.Losses == 1);
        Assert.Equal(bob.PlayerId, bobPushedBoard.Self.PlayerId);
        Assert.Equal(1000, bobPushedBoard.Self.Rating);
        Assert.Equal(2, bobPushedBoard.Self.Rank);
        Assert.Equal(0, bobPushedBoard.Self.Wins);
        Assert.Equal(1, bobPushedBoard.Self.Losses);

        // Health of both duelists is restored to max after settlement.
        var aliceAfter = await RequestFullSnapshotAsync(alice, aliceEndedSeq);
        Assert.Equal(100.0, aliceAfter.Players.Single(p => p.PlayerId == alice.PlayerId).HealthCurrent, 6);
        Assert.Equal(100.0, aliceAfter.Players.Single(p => p.PlayerId == bob.PlayerId).HealthCurrent, 6);

        var bobAfter = await RequestFullSnapshotAsync(bob, bobEndedSeq);
        Assert.Equal(100.0, bobAfter.Players.Single(p => p.PlayerId == alice.PlayerId).HealthCurrent, 6);
        Assert.Equal(100.0, bobAfter.Players.Single(p => p.PlayerId == bob.PlayerId).HealthCurrent, 6);

        // Explicit leaderboard request returns the updated standings as well.
        await alice.SendAsync(MessageType.DuelLeaderboardRequest, new DuelLeaderboardRequest(), requestId: "board-after-duel");
        var requestedBoard = await WaitForMessageAsync(
            alice,
            MessageType.DuelLeaderboard,
            DuelLeaderboard.Parser,
            b => b.Self.Rating == 1025 && b.Self.Wins == 1);
        Assert.Equal(1025, requestedBoard.Self.Rating);
        Assert.Equal(1, requestedBoard.Self.Rank);
        Assert.Contains(requestedBoard.Top, e => e.PlayerId == bob.PlayerId && e.Losses == 1 && e.Rank == 2);
    }

    [Fact]
    public async Task DamageSpells_RespectDuelBoundaries_ForBystandersAndDuelists()
    {
        using var server = new RealtimeServerFixture();
        var (aliceCookie, _, _) = await server.LoginAsync("Alice");
        await server.GrantAsync(aliceCookie, 100);
        await using var alice = await server.ConnectAsync(aliceCookie);
        await alice.HelloAsync();
        await alice.JoinAsync();

        var (carolCookie, _, _) = await server.LoginAsync("Carol");
        await server.GrantAsync(carolCookie, 100);
        await using var carol = await server.ConnectAsync(carolCookie);
        await carol.HelloAsync();
        await carol.JoinAsync();
        var (bobCookie, _, _) = await server.LoginAsync("Bob");
        await server.GrantAsync(bobCookie, 100);
        await using var bob = await server.ConnectAsync(bobCookie);
        await bob.HelloAsync();
        await bob.JoinAsync();

        await LearnStupefyAsync(server, alice, "learn-stupefy-alice");
        await LearnStupefyAsync(server, carol, "learn-stupefy-carol");
        await LearnStupefyAsync(server, bob, "learn-stupefy-bob");

        PlacePlayer(server, alice.PlayerId, new Vector2(900f, 1040f));
        PlacePlayer(server, bob.PlayerId, new Vector2(956f, 1040f));
        PlacePlayer(server, carol.PlayerId, new Vector2(900f, 1180f));

        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = bob.PlayerId,
            Kind = InteractionKind.DuelChallenge,
        }, requestId: "boundary-challenge");
        Assert.True((await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "boundary-challenge")).Success);
        var challenge = await WaitForMessageAsync(bob, MessageType.DuelChallenge, DuelChallenge.Parser);
        await bob.SendAsync(MessageType.DuelResponse, new DuelResponse { ChallengeId = challenge.ChallengeId, Accept = true });
        await WaitForMessageAsync(alice, MessageType.DuelEvent, DuelEvent.Parser, e => e.Kind == DuelEventKind.Started);
        await WaitForMessageAsync(bob, MessageType.DuelEvent, DuelEvent.Parser, e => e.Kind == DuelEventKind.Started);

        // Non-duelist casts directly at a duelist: cast succeeds, but the duelist takes no damage.
        await carol.SendAsync(MessageType.CastSpell, new CastSpell
        {
            InputSeq = 1,
            SpellId = "stupefy",
            TargetPosition = new Vec2 { X = 956f, Y = 1040f },
            Direction = Direction.Right,
        }, requestId: "carol-hits-duelist");
        Assert.True((await carol.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "carol-hits-duelist")).Success);
        await WaitForMessageAsync(bob, MessageType.SpellEffect, SpellEffect.Parser, e => e.OwnerPlayerId == carol.PlayerId && e.SpellId == "stupefy");

        var bobAfterCarol = await RequestFullSnapshotAsync(bob);
        Assert.Equal(100.0, bobAfterCarol.Players.Single(p => p.PlayerId == bob.PlayerId).HealthCurrent, 6);
        Assert.Equal(100.0, bobAfterCarol.Players.Single(p => p.PlayerId == alice.PlayerId).HealthCurrent, 6);

        // Duelist casts at a bystander outside duel-opponent range: bystander takes no damage.
        await alice.SendAsync(MessageType.CastSpell, new CastSpell
        {
            InputSeq = 1,
            SpellId = "stupefy",
            TargetPosition = new Vec2 { X = 900f, Y = 1180f },
            Direction = Direction.Down,
        }, requestId: "alice-hits-bystander");
        Assert.True((await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "alice-hits-bystander")).Success);
        await WaitForMessageAsync(carol, MessageType.SpellEffect, SpellEffect.Parser, e => e.OwnerPlayerId == alice.PlayerId && e.SpellId == "stupefy");

        var carolAfterAlice = await RequestFullSnapshotAsync(carol);
        Assert.Equal(100.0, carolAfterAlice.Players.Single(p => p.PlayerId == carol.PlayerId).HealthCurrent, 6);
    }

    [Fact]
    public async Task DisconnectDuringDuel_CancelsWithoutRewards_AndRestoresOpponentHealth()
    {
        using var server = new RealtimeServerFixture();
        var (aliceCookie, _, _) = await server.LoginAsync("Alice");
        await server.GrantAsync(aliceCookie, 100);
        await using var alice = await server.ConnectAsync(aliceCookie);
        await alice.HelloAsync();
        await alice.JoinAsync();
        var (bobCookie, _, _) = await server.LoginAsync("Bob");
        await server.GrantAsync(bobCookie, 100);
        var bob = await server.ConnectAsync(bobCookie);
        await bob.HelloAsync();
        await bob.JoinAsync();

        await LearnStupefyAsync(server, alice, "learn-stupefy-disconnect");
        await LearnStupefyAsync(server, bob, "learn-stupefy-disconnect-bob");

        PlacePlayer(server, alice.PlayerId, new Vector2(900f, 1040f));
        PlacePlayer(server, bob.PlayerId, new Vector2(956f, 1040f));

        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = bob.PlayerId,
            Kind = InteractionKind.DuelChallenge,
        }, requestId: "disconnect-challenge");
        Assert.True((await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "disconnect-challenge")).Success);
        var challenge = await WaitForMessageAsync(bob, MessageType.DuelChallenge, DuelChallenge.Parser);
        await bob.SendAsync(MessageType.DuelResponse, new DuelResponse { ChallengeId = challenge.ChallengeId, Accept = true });
        var started = await WaitForMessageAsync(alice, MessageType.DuelEvent, DuelEvent.Parser, e => e.Kind == DuelEventKind.Started);
        await WaitForMessageAsync(bob, MessageType.DuelEvent, DuelEvent.Parser, e => e.Kind == DuelEventKind.Started);

        await alice.SendAsync(MessageType.CastSpell, new CastSpell
        {
            InputSeq = 1,
            SpellId = "stupefy",
            TargetPosition = new Vec2 { X = 956f, Y = 1040f },
            Direction = Direction.Right,
        }, requestId: "disconnect-cast");
        Assert.True((await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "disconnect-cast")).Success);
        var damaged = await RequestFullSnapshotAsync(alice);
        Assert.Equal(85.0, damaged.Players.Single(p => p.PlayerId == bob.PlayerId).HealthCurrent, 6);

        await bob.DisposeAsync();

        var cancelled = await WaitForMessageAsync(alice, MessageType.DuelEvent, DuelEvent.Parser, e => e.Kind == DuelEventKind.Cancelled);
        Assert.Equal(started.DuelId, cancelled.DuelId);
        Assert.Equal(bob.PlayerId, cancelled.OpponentPlayerId);
        Assert.Equal("Bob", cancelled.OpponentDisplayName);

        var restored = await RequestFullSnapshotAsync(alice);
        Assert.Equal(100.0, restored.Players.Single(p => p.PlayerId == alice.PlayerId).HealthCurrent, 6);

        await alice.SendAsync(MessageType.DuelLeaderboardRequest, new DuelLeaderboardRequest(), requestId: "board-after-disconnect");
        var board = await WaitForMessageAsync(alice, MessageType.DuelLeaderboard, DuelLeaderboard.Parser, b => b.Top.Count >= 2);
        Assert.Equal(DuelService.DefaultRating, board.Self.Rating);
        Assert.Equal(0, board.Self.Wins);
        Assert.Equal(0, board.Self.Losses);
        Assert.Contains(board.Top, e => e.PlayerId == bob.PlayerId && e.Rating == 1000 && e.Wins == 0 && e.Losses == 0);
        Assert.DoesNotContain(alice.Skipped, e => e.Type == MessageType.WalletBalance);
    }

    [Fact]
    public async Task DisconnectWithPendingChallenge_NotifiesTargetWithCancelledEvent()
    {
        using var server = new RealtimeServerFixture();
        var (aliceCookie, _, _) = await server.LoginAsync("Alice");
        await server.GrantAsync(aliceCookie, 100);
        var alice = await server.ConnectAsync(aliceCookie);
        await alice.HelloAsync();
        await alice.JoinAsync();
        var (bobCookie, _, _) = await server.LoginAsync("Bob");
        await server.GrantAsync(bobCookie, 100);
        await using var bob = await server.ConnectAsync(bobCookie);
        await bob.HelloAsync();
        await bob.JoinAsync();

        await LearnStupefyAsync(server, alice, "learn-stupefy-pending-alice");
        await LearnStupefyAsync(server, bob, "learn-stupefy-pending-bob");

        PlacePlayer(server, alice.PlayerId, new Vector2(900f, 1040f));
        PlacePlayer(server, bob.PlayerId, new Vector2(956f, 1040f));

        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = bob.PlayerId,
            Kind = InteractionKind.DuelChallenge,
        }, requestId: "pending-disconnect-challenge");
        Assert.True((await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "pending-disconnect-challenge")).Success);
        var challenge = await WaitForMessageAsync(bob, MessageType.DuelChallenge, DuelChallenge.Parser);

        await alice.DisposeAsync();

        var cancelled = await WaitForMessageAsync(bob, MessageType.DuelEvent, DuelEvent.Parser, e => e.Kind == DuelEventKind.Cancelled);
        Assert.Equal(challenge.ChallengeId, cancelled.DuelId);
        Assert.Equal(alice.PlayerId, cancelled.OpponentPlayerId);
        Assert.Equal("Alice", cancelled.OpponentDisplayName);
    }

    [Fact]
    public async Task Challenge_Rejected_WhenParticipantHealthNotFull()
    {
        using var server = new RealtimeServerFixture();
        var (aliceCookie, _, _) = await server.LoginAsync("Alice");
        await server.GrantAsync(aliceCookie, 100);
        await using var alice = await server.ConnectAsync(aliceCookie);
        await alice.HelloAsync();
        await alice.JoinAsync();
        var (bobCookie, _, _) = await server.LoginAsync("Bob");
        await server.GrantAsync(bobCookie, 100);
        await using var bob = await server.ConnectAsync(bobCookie);
        await bob.HelloAsync();
        await bob.JoinAsync();

        await LearnStupefyAsync(server, alice, "learn-stupefy-health-alice");
        await LearnStupefyAsync(server, bob, "learn-stupefy-health-bob");

        PlacePlayer(server, alice.PlayerId, new Vector2(900f, 1040f));
        PlacePlayer(server, bob.PlayerId, new Vector2(956f, 1040f));

        SetHealth(server, bob.PlayerId, 50.0);
        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = bob.PlayerId,
            Kind = InteractionKind.DuelChallenge,
        }, requestId: "duel-target-hurt");
        var targetHurt = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "duel-target-hurt");
        Assert.False(targetHurt.Success);
        Assert.Equal(ErrorCode.Conflict, targetHurt.ErrorCode);
        Assert.Equal("Нельзя вызвать на дуэль игрока с неполным здоровьем.", targetHurt.Message);

        SetHealth(server, bob.PlayerId, 100.0);
        SetHealth(server, alice.PlayerId, 50.0);
        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = bob.PlayerId,
            Kind = InteractionKind.DuelChallenge,
        }, requestId: "duel-challenger-hurt");
        var challengerHurt = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "duel-challenger-hurt");
        Assert.False(challengerHurt.Success);
        Assert.Equal(ErrorCode.Conflict, challengerHurt.ErrorCode);
        Assert.Equal("Нельзя вызвать на дуэль игрока с неполным здоровьем.", challengerHurt.Message);
    }

    [Fact]
    public async Task Challenge_Rejected_WhenParticipantHasNoAttackSpell()
    {
        using var server = new RealtimeServerFixture();
        var (aliceCookie, _, _) = await server.LoginAsync("Alice");
        await server.GrantAsync(aliceCookie, 100);
        await using var alice = await server.ConnectAsync(aliceCookie);
        await alice.HelloAsync();
        await alice.JoinAsync();
        var (bobCookie, _, _) = await server.LoginAsync("Bob");
        await server.GrantAsync(bobCookie, 100);
        await using var bob = await server.ConnectAsync(bobCookie);
        await bob.HelloAsync();
        await bob.JoinAsync();

        PlacePlayer(server, alice.PlayerId, new Vector2(900f, 1040f));
        PlacePlayer(server, bob.PlayerId, new Vector2(956f, 1040f));

        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = bob.PlayerId,
            Kind = InteractionKind.DuelChallenge,
        }, requestId: "duel-no-spells");
        var noSpells = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "duel-no-spells");
        Assert.False(noSpells.Success);
        Assert.Equal(ErrorCode.Conflict, noSpells.ErrorCode);
        Assert.Equal("У игрока нет изученных атакующих заклинаний.", noSpells.Message);

        // Target learns an attack spell, but the challenger still has none.
        await LearnStupefyAsync(server, bob, "learn-stupefy-no-spells-bob");
        PlacePlayer(server, alice.PlayerId, new Vector2(900f, 1040f));
        PlacePlayer(server, bob.PlayerId, new Vector2(956f, 1040f));
        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = bob.PlayerId,
            Kind = InteractionKind.DuelChallenge,
        }, requestId: "duel-challenger-no-spells");
        var challengerNoSpells = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "duel-challenger-no-spells");
        Assert.False(challengerNoSpells.Success);
        Assert.Equal(ErrorCode.Conflict, challengerNoSpells.ErrorCode);
        Assert.Equal("У игрока нет изученных атакующих заклинаний.", challengerNoSpells.Message);

        // Once the challenger learns an attack spell the challenge is accepted.
        await LearnStupefyAsync(server, alice, "learn-stupefy-no-spells-alice");
        PlacePlayer(server, alice.PlayerId, new Vector2(900f, 1040f));
        PlacePlayer(server, bob.PlayerId, new Vector2(956f, 1040f));
        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = bob.PlayerId,
            Kind = InteractionKind.DuelChallenge,
        }, requestId: "duel-with-spells");
        var withSpells = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "duel-with-spells");
        Assert.True(withSpells.Success, $"{withSpells.ErrorCode}: {withSpells.Message}");
    }

    [Fact]
    public async Task DuelLoser_OutdoorsInNonVillageChunk_IsTeleportedToVillage()
    {
        using var server = new RealtimeServerFixture();
        var (aliceCookie, _, _) = await server.LoginAsync("Alice");
        await server.GrantAsync(aliceCookie, 100);
        await using var alice = await server.ConnectAsync(aliceCookie);
        await alice.HelloAsync();
        await alice.JoinAsync();
        var (bobCookie, _, _) = await server.LoginAsync("Bob");
        await server.GrantAsync(bobCookie, 100);
        await using var bob = await server.ConnectAsync(bobCookie);
        await bob.HelloAsync();
        await bob.JoinAsync();

        await LearnSpellAsync(server, alice, "avada_kedavra", "lake_dark", "learn-avada-teleport");
        await LearnStupefyAsync(server, bob, "learn-stupefy-teleport-bob");

        // Chunk (-2, 0) is a Forest chunk; keep both duelists away from spawn points.
        var alicePos = new Vector2(-8128f, 64f);
        var bobPos = new Vector2(-8072f, 64f);
        PlacePlayer(server, alice.PlayerId, alicePos);
        PlacePlayer(server, bob.PlayerId, bobPos);

        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = bob.PlayerId,
            Kind = InteractionKind.DuelChallenge,
        }, requestId: "teleport-duel-challenge");
        Assert.True((await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "teleport-duel-challenge")).Success);
        var challenge = await WaitForMessageAsync(bob, MessageType.DuelChallenge, DuelChallenge.Parser);
        await bob.SendAsync(MessageType.DuelResponse, new DuelResponse { ChallengeId = challenge.ChallengeId, Accept = true }, requestId: "teleport-duel-accept");
        Assert.True((await bob.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "teleport-duel-accept")).Success);
        await WaitForMessageAsync(alice, MessageType.DuelEvent, DuelEvent.Parser, e => e.Kind == DuelEventKind.Started);
        await WaitForMessageAsync(bob, MessageType.DuelEvent, DuelEvent.Parser, e => e.Kind == DuelEventKind.Started);

        await alice.SendAsync(MessageType.CastSpell, new CastSpell
        {
            InputSeq = 1,
            SpellId = "avada_kedavra",
            TargetPosition = new Vec2 { X = bobPos.X, Y = bobPos.Y },
            Direction = Direction.Right,
        }, requestId: "teleport-avada-1");
        Assert.True((await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "teleport-avada-1")).Success);
        await Task.Delay(3600);
        await alice.SendAsync(MessageType.CastSpell, new CastSpell
        {
            InputSeq = 2,
            SpellId = "avada_kedavra",
            TargetPosition = new Vec2 { X = bobPos.X, Y = bobPos.Y },
            Direction = Direction.Right,
        }, requestId: "teleport-avada-2");
        Assert.True((await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "teleport-avada-2")).Success);

        await WaitForMessageAsync(alice, MessageType.DuelEvent, DuelEvent.Parser, e => e.Kind == DuelEventKind.Ended);
        await WaitForMessageAsync(bob, MessageType.DuelEvent, DuelEvent.Parser, e => e.Kind == DuelEventKind.Ended);

        var simulation = server.Factory.Services.GetRequiredService<SimulationBackgroundService>();
        var loser = simulation.GetPlayer(bob.PlayerId)!;
        var expectedSpawn = WorldTopology.GetVillageSpawnPoint();
        lock (loser.Gate)
        {
            Assert.Equal(string.Empty, loser.InteriorId);
            Assert.True(Vector2.Distance(loser.Position, expectedSpawn) < 1f, $"Expected loser at village spawn {expectedSpawn}, got {loser.Position}.");
            Assert.Equal(loser.HealthMax, loser.HealthCurrent, 6);
        }
    }

    private static async Task LearnStupefyAsync(RealtimeServerFixture server, WsTestClient client, string requestId) =>
        await LearnSpellAsync(server, client, "stupefy", "village_dueling", requestId);

    private static async Task LearnSpellAsync(RealtimeServerFixture server, WsTestClient client, string spellId, string teacherDialogue, string requestId)
    {
        await client.SendAsync(MessageType.ChunkRequest, new ChunkRequest { ChunkX = 0, ChunkY = 0 });
        var chunk = await client.WaitForAsync(
            MessageType.ChunkDescriptor,
            ChunkDescriptor.Parser,
            c => c.ChunkX == 0 && c.ChunkY == 0);
        var teacher = Assert.Single(chunk.Npcs, npc => npc.Role == "spell_teacher" && npc.DialogueId == teacherDialogue);
        PlacePlayer(server, client.PlayerId, new Vector2(teacher.Position.X + 24f, teacher.Position.Y));

        await client.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = teacher.NpcId,
            Kind = InteractionKind.LearnSpell,
            OptionId = spellId,
        }, requestId: requestId);
        var learned = await client.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == requestId);
        Assert.True(learned.Success, $"{learned.ErrorCode}: {learned.Message}");
    }

    private static void SetHealth(RealtimeServerFixture server, string playerId, double health)
    {
        var simulation = server.Factory.Services.GetRequiredService<SimulationBackgroundService>();
        var player = simulation.GetPlayer(playerId) ?? throw new InvalidOperationException("Player not found.");
        lock (player.Gate)
        {
            player.HealthCurrent = health;
        }
    }

    private static async Task<Snapshot> RequestFullSnapshotAsync(WsTestClient client, ulong afterSequence = 0)
    {
        var baseline = afterSequence;
        if (baseline == 0 && client.Skipped.Count > 0)
        {
            baseline = client.Skipped.Max(e => e.Sequence);
        }

        await client.SendAsync(MessageType.ResyncRequest, new ResyncRequest());
        var (snapshot, _) = await WaitForSequencedAsync(
            client,
            MessageType.Snapshot,
            Snapshot.Parser,
            s => s.IsFull,
            TimeSpan.FromSeconds(5),
            baseline);
        return snapshot;
    }

    private static async Task<T> WaitForMessageAsync<T>(
        WsTestClient client,
        MessageType type,
        MessageParser<T> parser,
        Func<T, bool>? predicate = null,
        TimeSpan? timeout = null)
        where T : class, IMessage<T>
    {
        var (value, _) = await WaitForSequencedAsync(client, type, parser, predicate, timeout);
        return value;
    }

    private static async Task<(T Value, ulong Sequence)> WaitForSequencedAsync<T>(
        WsTestClient client,
        MessageType type,
        MessageParser<T> parser,
        Func<T, bool>? predicate = null,
        TimeSpan? timeout = null,
        ulong afterSequence = 0)
        where T : class, IMessage<T>
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        foreach (var envelope in client.Skipped)
        {
            if (envelope.Type == type && envelope.Sequence > afterSequence)
            {
                var parsed = parser.ParseFrom(envelope.Payload);
                if (predicate is null || predicate(parsed))
                {
                    return (parsed, envelope.Sequence);
                }
            }
        }

        while (DateTime.UtcNow < deadline)
        {
            var envelope = await client.ReceiveAsync(deadline - DateTime.UtcNow);
            if (envelope is null)
            {
                break;
            }

            if (envelope.Type == type && envelope.Sequence > afterSequence)
            {
                var parsed = parser.ParseFrom(envelope.Payload);
                if (predicate is null || predicate(parsed))
                {
                    return (parsed, envelope.Sequence);
                }
            }

            client.Skipped.Add(envelope);
        }

        throw new TimeoutException(
            $"Did not receive matching {type} within {timeout ?? TimeSpan.FromSeconds(5)}. " +
            $"Skipped: {string.Join(", ", client.Skipped.Select(s => s.Type))}");
    }

    private static void PlacePlayer(RealtimeServerFixture server, string playerId, Vector2 position)
    {
        var simulation = server.Factory.Services.GetRequiredService<SimulationBackgroundService>();
        var player = simulation.GetPlayer(playerId) ?? throw new InvalidOperationException("Player not found.");
        lock (player.Gate)
        {
            player.Position = position;
            player.InteriorId = string.Empty;
            player.PendingInput = null;
            player.Velocity = Vector2.Zero;
            player.Moving = false;
            player.PushRemainingPx = 0f;
            simulation.SyncWorldState(player, updateSafeState: true);
        }
    }
}
