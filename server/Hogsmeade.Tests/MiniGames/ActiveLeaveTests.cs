using System.Text.Json;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.MiniGames;

namespace Hogsmeade.Tests.MiniGames;

public sealed class ActiveLeaveTests
{
    [Fact]
    public void GobstonesPvp_ActiveLeave_FinishesForfeit_OpponentWins_NoRefunds_RewardsByExistingPath()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinGobstones("alice", "bob", seed: 2);
        var matchId = join.State!.MatchId;
        Assert.Equal("active", MiniGameTestHarness.ReadPhase(join.State));

        var leave = h.Manager.Command("alice", matchId, 1, "{\"type\":\"leave\"}");
        Assert.True(leave.Accepted, leave.Message);
        Assert.Equal("finished", MiniGameTestHarness.ReadPhase(leave.State!));

        var completion = leave.Completion!;
        Assert.Equal("forfeit", completion.Reason);
        Assert.Equal("bob", completion.WinnerPlayerId);
        Assert.False(completion.IsDraw);
        Assert.Null(completion.EntryRefunds);
        Assert.False(completion.IsRematch);

        var winner = Assert.Single(completion.Rewards, r => r.PlayerId == "bob");
        Assert.Equal(3, winner.Tickets);
        Assert.Equal("winner", winner.RewardKind);
        var loser = Assert.Single(completion.Rewards, r => r.PlayerId == "alice");
        Assert.Equal(1, loser.Tickets);
        Assert.Equal("participant", loser.RewardKind);

        using var resultDoc = JsonDocument.Parse(completion.ResultJson);
        Assert.Equal("forfeit", resultDoc.RootElement.GetProperty("reason").GetString());
        Assert.Equal("bob", resultDoc.RootElement.GetProperty("winnerId").GetString());
        Assert.False(resultDoc.RootElement.GetProperty("isDraw").GetBoolean());

        var drained = h.Manager.DrainCompletions();
        var published = Assert.Single(drained);
        Assert.Equal(matchId, published.MatchId);
        Assert.Equal(completion.RewardIdempotencyKey, published.RewardIdempotencyKey);
        Assert.Empty(h.Manager.DrainCompletions());

        Assert.Null(h.Manager.GetActiveMatch("alice"));
        Assert.Null(h.Manager.GetActiveMatch("bob"));
        Assert.Equal(matchId, h.Manager.Reconnect("bob")!.MatchId);
    }

    [Fact]
    public void SnapSolo_ActiveLeave_FinishesForfeit_SoloLoss_ParticipantRewardOnly()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinSnapSolo();
        var matchId = join.State!.MatchId;
        Assert.Equal("active", MiniGameTestHarness.ReadPhase(join.State));

        var leave = h.Manager.Command("alice", matchId, 1, "{\"type\":\"leave\"}");
        Assert.True(leave.Accepted, leave.Message);
        Assert.Equal("finished", MiniGameTestHarness.ReadPhase(leave.State!));

        var completion = leave.Completion!;
        Assert.Equal("forfeit", completion.Reason);
        Assert.Null(completion.WinnerPlayerId);
        Assert.False(completion.IsDraw);
        Assert.Null(completion.EntryRefunds);

        var grant = Assert.Single(completion.Rewards);
        Assert.Equal("alice", grant.PlayerId);
        Assert.Equal(1, grant.Tickets);
        Assert.Equal("participant", grant.RewardKind);
        Assert.DoesNotContain(completion.Rewards, r => r.PlayerId == "npc:snap");

        Assert.Single(h.Manager.DrainCompletions());
        Assert.Null(h.Manager.GetActiveMatch("alice"));
    }

    [Fact]
    public void ChessSolo_ActiveLeave_FinishesForfeit_SoloLoss_NoWinTickets()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinChess(puzzleId: "back-rank-mate");
        var matchId = join.State!.MatchId;
        Assert.Equal("active", MiniGameTestHarness.ReadPhase(join.State));

        var leave = h.Manager.Command("alice", matchId, 1, "{\"type\":\"leave\"}");
        Assert.True(leave.Accepted, leave.Message);
        Assert.Equal("finished", MiniGameTestHarness.ReadPhase(leave.State!));

        var completion = leave.Completion!;
        Assert.Equal("forfeit", completion.Reason);
        Assert.Null(completion.WinnerPlayerId);
        Assert.False(completion.IsDraw);
        Assert.Null(completion.EntryRefunds);
        Assert.Empty(completion.Rewards);

        Assert.Single(h.Manager.DrainCompletions());
        Assert.Null(h.Manager.GetActiveMatch("alice"));
    }

    [Fact]
    public void ActiveLeave_Twice_SecondLeaveRejectedAsAlreadyFinished()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinGobstones("alice", "bob", seed: 2);
        var matchId = join.State!.MatchId;

        var first = h.Manager.Command("alice", matchId, 1, "{\"type\":\"leave\"}");
        Assert.True(first.Accepted, first.Message);
        Assert.Equal("forfeit", first.Completion!.Reason);

        var second = h.Manager.Command("alice", matchId, 2, "{\"type\":\"leave\"}");
        Assert.False(second.Accepted);
        Assert.Equal(MiniGameErrorCode.MatchAlreadyFinished, second.ErrorCode);

        var opponentMove = h.Manager.Command("bob", matchId, 1, "{\"type\":\"shoot\",\"ballId\":\"p2-b1\",\"angleDeg\":0,\"power\":0.5}");
        Assert.False(opponentMove.Accepted);
        Assert.Equal(MiniGameErrorCode.MatchAlreadyFinished, opponentMove.ErrorCode);

        Assert.Equal("finished", MiniGameTestHarness.ReadPhase(h.Manager.GetPersonalizedState("bob", matchId)!));
    }

    [Fact]
    public void WaitingLeave_StillCancelsWithRefund_AfterActiveLeaveFeature()
    {
        var h = new MiniGameTestHarness();
        var waiting = h.Manager.Join("p1", MiniGameKind.Gobstones, new MiniGameJoinRequest(Seed: 2, EntrySpendKey: "mg-entry:Gobstones:k1", EntryFeeGalleons: 5));
        Assert.Equal("waiting", MiniGameTestHarness.ReadPhase(waiting.State!));

        var leave = h.Manager.Command("p1", waiting.State!.MatchId, 1, "{\"type\":\"leave\"}");
        Assert.True(leave.Accepted, leave.Message);
        Assert.Equal("cancelled", MiniGameTestHarness.ReadPhase(leave.State!));
        Assert.Equal("cancelled", leave.Completion!.Reason);
        Assert.Empty(leave.Completion.Rewards);
        var refund = Assert.Single(leave.Completion.EntryRefunds!);
        Assert.Equal("mg-entry:Gobstones:k1", refund.SpendKey);
        Assert.Equal(5, refund.AmountGalleons);

        var drained = h.Manager.DrainCompletions();
        var published = Assert.Single(drained);
        Assert.Equal("cancelled", published.Reason);
        Assert.Null(h.Manager.GetActiveMatch("p1"));
        Assert.Null(h.Manager.Reconnect("p1"));
    }
}
