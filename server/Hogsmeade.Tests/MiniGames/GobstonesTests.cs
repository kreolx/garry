using System.Globalization;
using System.Text.Json;
using Hogsmeade.Server.Modules.MiniGames;
using Xunit;

namespace Hogsmeade.Tests.MiniGames;

public sealed class GobstonesTests
{
    [Fact]
    public void InitialState_HasThreeBallsPerPlayer_OnRectangularTable()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinGobstones(seed: 2);

        using var doc = MiniGameTestHarness.ParseState(join.State!);
        var board = doc.RootElement.GetProperty("board");
        Assert.Equal(800, board.GetProperty("width").GetDouble());
        Assert.Equal(400, board.GetProperty("height").GetDouble());
        Assert.Equal(6, board.GetProperty("balls").GetArrayLength());
        Assert.False(board.GetProperty("ballsMoving").GetBoolean());
        Assert.Equal("alice", MiniGameTestHarness.ReadActivePlayer(join.State!));

        var p1Balls = board.GetProperty("balls").EnumerateArray().Where(b => b.GetProperty("ownerId").GetString() == "alice").ToArray();
        Assert.Equal(3, p1Balls.Length);
        Assert.All(p1Balls, b => Assert.False(b.GetProperty("moving").GetBoolean()));
    }

    [Theory]
    [InlineData("p2-b1")]
    [InlineData("missing-ball")]
    public void Shoot_RejectsOpponentOrMissingBall(string ballId)
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinGobstones(seed: 2);
        var matchId = join.State!.MatchId;

        var result = h.Manager.Command("alice", matchId, 1, $"{{\"type\":\"shoot\",\"ballId\":\"{ballId}\",\"angleDeg\":0,\"power\":0.5}}");
        Assert.False(result.Accepted);
        Assert.Equal(MiniGameErrorCode.InvalidAction, result.ErrorCode);
    }

    [Theory]
    [InlineData("{\"type\":\"shoot\",\"ballId\":\"p1-b1\",\"angleDeg\":0,\"power\":0}")]
    [InlineData("{\"type\":\"shoot\",\"ballId\":\"p1-b1\",\"angleDeg\":0,\"power\":1.5}")]
    [InlineData("{\"type\":\"shoot\",\"ballId\":\"p1-b1\",\"angleDeg\":0,\"power\":-0.2}")]
    [InlineData("{\"type\":\"shoot\",\"ballId\":\"p1-b1\",\"angleDeg\":\"fast\",\"power\":0.5}")]
    [InlineData("{\"type\":\"shoot\",\"ballId\":\"p1-b1\",\"vx\":1,\"vy\":1}")]
    [InlineData("{\"type\":\"shoot\",\"ballId\":\"p1-b1\",\"vx\":1e400,\"vy\":0}")]
    public void Shoot_RejectsOutOfRangePowerAndNonFiniteVelocity(string json)
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinGobstones(seed: 2);
        var result = h.Manager.Command("alice", join.State!.MatchId, 1, json);

        Assert.False(result.Accepted);
        Assert.Equal(MiniGameErrorCode.InvalidAction, result.ErrorCode);
    }

    [Fact]
    public void Shoot_ClampsExcessiveVelocity_ToServerMaxSpeed()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinGobstones(seed: 2);
        var result = h.Manager.Command("alice", join.State!.MatchId, 1, "{\"type\":\"shoot\",\"ballId\":\"p1-b1\",\"vx\":6000,\"vy\":0}");

        Assert.True(result.Accepted, result.Message);
        using var doc = MiniGameTestHarness.ParseState(result.State!);
        var ball = doc.RootElement.GetProperty("board").GetProperty("balls").EnumerateArray()
            .First(b => b.GetProperty("id").GetString() == "p1-b1");
        Assert.Equal(600, ball.GetProperty("vx").GetDouble(), 3);
        Assert.Equal(0, ball.GetProperty("vy").GetDouble(), 3);
    }

    [Fact]
    public void Shoot_AngleAndPower_ProducesExpectedVelocity_AndBlocksSecondShotUntilRest()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinGobstones(seed: 2);
        var matchId = join.State!.MatchId;

        // MinShotSpeed=60, MaxShotSpeed=600 => power=0.5 -> 330 px/s; angle 90 deg -> +Y
        var shot = h.Manager.Command("alice", matchId, 1, "{\"type\":\"shoot\",\"ballId\":\"p1-b3\",\"angleDeg\":90,\"power\":0.5}");
        Assert.True(shot.Accepted, shot.Message);

        using (var doc = MiniGameTestHarness.ParseState(shot.State!))
        {
            var ball = doc.RootElement.GetProperty("board").GetProperty("balls").EnumerateArray()
                .First(b => b.GetProperty("id").GetString() == "p1-b3");
            Assert.Equal(0, ball.GetProperty("vx").GetDouble(), 2);
            Assert.Equal(330, ball.GetProperty("vy").GetDouble(), 1);
            Assert.Equal("alice", MiniGameTestHarness.ReadActivePlayer(shot.State!));
        }

        var secondShot = h.Manager.Command("alice", matchId, 2, "{\"type\":\"shoot\",\"ballId\":\"p1-b2\",\"angleDeg\":0,\"power\":0.5}");
        Assert.False(secondShot.Accepted);
        Assert.Equal(MiniGameErrorCode.InvalidAction, secondShot.ErrorCode);

        var outOfTurn = h.Manager.Command("bob", matchId, 1, "{\"type\":\"shoot\",\"ballId\":\"p2-b1\",\"angleDeg\":180,\"power\":0.5}");
        Assert.False(outOfTurn.Accepted);
        Assert.Equal(MiniGameErrorCode.OutOfTurn, outOfTurn.ErrorCode);

        AdvanceUntilRest(h, matchId);
        var state = h.Manager.GetPersonalizedState("alice", matchId)!;
        Assert.Equal("bob", MiniGameTestHarness.ReadActivePlayer(state));
        using var rested = MiniGameTestHarness.ParseState(state);
        Assert.All(rested.RootElement.GetProperty("board").GetProperty("balls").EnumerateArray(), b =>
        {
            Assert.False(b.GetProperty("moving").GetBoolean());
            Assert.Equal(0, b.GetProperty("vx").GetDouble());
            Assert.Equal(0, b.GetProperty("vy").GetDouble());
        });
    }

    [Fact]
    public void Physics_BallBallCollision_TransfersMomentum()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinGobstones(seed: 2);
        var matchId = join.State!.MatchId;

        // p1-b2 at (160,200) shoots right into p2-b2 at (640,200)
        var shot = h.Manager.Command("alice", matchId, 1, "{\"type\":\"shoot\",\"ballId\":\"p1-b2\",\"angleDeg\":0,\"power\":1}");
        Assert.True(shot.Accepted);

        h.Clock.AdvanceSeconds(0.5);
        h.Manager.Tick();
        h.Clock.AdvanceSeconds(0.45);
        h.Manager.Tick();
        using var doc = MiniGameTestHarness.ParseState(h.Manager.GetPersonalizedState("alice", matchId)!);
        var balls = doc.RootElement.GetProperty("board").GetProperty("balls").EnumerateArray().ToArray();
        var shooter = balls.First(b => b.GetProperty("id").GetString() == "p1-b2");
        var target = balls.First(b => b.GetProperty("id").GetString() == "p2-b2");

        Assert.True(target.GetProperty("vx").GetDouble() > 200, "Target ball should gain forward velocity after collision.");
        Assert.True(shooter.GetProperty("vx").GetDouble() < target.GetProperty("vx").GetDouble());
        Assert.True(shooter.GetProperty("x").GetDouble() < target.GetProperty("x").GetDouble());
    }

    [Fact]
    public void Physics_WallCollision_BouncesBallBack()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinGobstones(seed: 2);
        var matchId = join.State!.MatchId;

        // p1-b3 at (160,300) shoots right-down toward bottom cushion at y=388
        var shot = h.Manager.Command("alice", matchId, 1, "{\"type\":\"shoot\",\"ballId\":\"p1-b3\",\"vx\":80,\"vy\":300}");
        Assert.True(shot.Accepted);

        var sawDownward = false;
        var sawBounceUpward = false;
        for (var i = 0; i < 40; i++)
        {
            h.Clock.AdvanceSeconds(0.05);
            h.Manager.Tick();
            using var doc = MiniGameTestHarness.ParseState(h.Manager.GetPersonalizedState("alice", matchId)!);
            var ball = doc.RootElement.GetProperty("board").GetProperty("balls").EnumerateArray()
                .First(b => b.GetProperty("id").GetString() == "p1-b3");
            var vy = ball.GetProperty("vy").GetDouble();
            var y = ball.GetProperty("y").GetDouble();
            if (vy > 0)
            {
                sawDownward = true;
            }

            if (sawDownward && vy < 0)
            {
                sawBounceUpward = true;
                Assert.True(y <= 400 - 12 + 0.01);
                break;
            }
        }

        Assert.True(sawDownward && sawBounceUpward, "Ball should bounce off the bottom cushion.");
    }

    [Fact]
    public void Physics_OwnBallPocketed_AwardsPointToRemainingOwner_AndPassesTurn()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinGobstones(seed: 2);
        var matchId = join.State!.MatchId;

        // p1-b1 at (160,100) aimed straight into top-left corner (0,0)
        var angle = (Math.Atan2(-100.0, -160.0) * 180.0 / Math.PI).ToString("R", CultureInfo.InvariantCulture);
        var shot = h.Manager.Command("alice", matchId, 1, $"{{\"type\":\"shoot\",\"ballId\":\"p1-b1\",\"angleDeg\":{angle},\"power\":0.9}}");
        Assert.True(shot.Accepted, shot.Message);

        AdvanceUntilRest(h, matchId);
        var state = h.Manager.GetPersonalizedState("bob", matchId)!;
        using var doc = MiniGameTestHarness.ParseState(state);
        var root = doc.RootElement;
        var board = root.GetProperty("board");

        Assert.Equal(5, board.GetProperty("balls").GetArrayLength());
        Assert.Equal(1, root.GetProperty("players")[1].GetProperty("score").GetInt32());
        Assert.Equal(0, root.GetProperty("players")[0].GetProperty("score").GetInt32());
        var removed = Assert.Single(board.GetProperty("removedBalls").EnumerateArray());
        Assert.Equal("p1-b1", removed.GetProperty("id").GetString());
        Assert.Equal("bob", removed.GetProperty("creditedPlayerId").GetString());
        Assert.Equal("bob", MiniGameTestHarness.ReadActivePlayer(state));
    }

    [Fact]
    public void Physics_OpponentBallPocketedByCollision_AwardsShooter()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinGobstones(seed: 2);
        var matchId = join.State!.MatchId;

        // Strike p2-b3 (640,300) so its line of centers points into the bottom-right corner (800,400).
        var dx = 800.0 - 640.0;
        var dy = 400.0 - 300.0;
        var len = Math.Sqrt((dx * dx) + (dy * dy));
        var contactX = 640.0 - (24.0 * dx / len);
        var contactY = 300.0 - (24.0 * dy / len);
        var angle = (Math.Atan2(contactY - 300.0, contactX - 160.0) * 180.0 / Math.PI).ToString("R", CultureInfo.InvariantCulture);

        var shot = h.Manager.Command("alice", matchId, 1, $"{{\"type\":\"shoot\",\"ballId\":\"p1-b3\",\"angleDeg\":{angle},\"power\":1}}");
        Assert.True(shot.Accepted, shot.Message);

        AdvanceUntilRest(h, matchId);
        var state = h.Manager.GetPersonalizedState("alice", matchId)!;
        using var doc = MiniGameTestHarness.ParseState(state);
        var board = doc.RootElement.GetProperty("board");
        var removed = Assert.Single(board.GetProperty("removedBalls").EnumerateArray());
        Assert.Equal("p2-b3", removed.GetProperty("id").GetString());
        Assert.Equal("alice", removed.GetProperty("creditedPlayerId").GetString());
        Assert.Equal(1, doc.RootElement.GetProperty("players")[0].GetProperty("score").GetInt32());
    }

    [Fact]
    public void Win_WhenOpponentLosesAllBalls_EndsMatchWithRewards()
    {
        var options = new MiniGamesOptions();
        options.GobstonesRules.PocketRadius = 120;
        var h = new MiniGameTestHarness(options);
        var join = h.JoinGobstones(seed: 2);
        var matchId = join.State!.MatchId;

        // Enlarge pockets so shooting each opponent ball toward a corner clears them.
        var seq = 1UL;
        for (var turn = 0; turn < 20 && MiniGameTestHarness.ReadPhase(h.Manager.GetPersonalizedState("alice", matchId)!) == "active"; turn++)
        {
            var state = h.Manager.GetPersonalizedState("alice", matchId)!;
            var active = MiniGameTestHarness.ReadActivePlayer(state)!;
            var prefix = active == "alice" ? "p1" : "p2";
            string ballId;
            double angle;
            using (var doc = MiniGameTestHarness.ParseState(state))
            {
                var balls = doc.RootElement.GetProperty("board").GetProperty("balls").EnumerateArray()
                    .Where(b => b.GetProperty("ownerId").GetString() == active).ToArray();
                if (balls.Length == 0)
                {
                    break;
                }

                ballId = balls[0].GetProperty("id").GetString()!;
                var bx = balls[0].GetProperty("x").GetDouble();
                var by = balls[0].GetProperty("y").GetDouble();
                var tx = bx < 400 ? 0 : 800;
                var ty = by < 200 ? 0 : 400;
                angle = Math.Atan2(ty - by, tx - bx) * 180.0 / Math.PI;
            }

            var angleText = angle.ToString("R", CultureInfo.InvariantCulture);

            var shot = h.Manager.Command(active, matchId, seq++, $"{{\"type\":\"shoot\",\"ballId\":\"{ballId}\",\"angleDeg\":{angleText},\"power\":1}}");
            Assert.True(shot.Accepted, shot.Message);
            AdvanceUntilRest(h, matchId);
        }

        var final = h.Manager.GetPersonalizedState("alice", matchId)!;
        Assert.Equal("finished", MiniGameTestHarness.ReadPhase(final));
        var completion = h.Manager.GetMatchResult(matchId)!;
        Assert.Equal("opponent_cleared", completion.Reason);
        Assert.NotNull(completion.WinnerPlayerId);
        Assert.Equal(3, completion.Rewards.Single(r => r.PlayerId == completion.WinnerPlayerId).Tickets);
        Assert.Equal(1, completion.Rewards.Single(r => r.PlayerId != completion.WinnerPlayerId).Tickets);
    }

    [Fact]
    public void TurnTimeout_FirstSkipsTurn_SecondForfeits()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinGobstones(seed: 2);
        var matchId = join.State!.MatchId;

        h.Clock.AdvanceSeconds(29.9);
        h.Manager.Tick();
        Assert.Equal("alice", MiniGameTestHarness.ReadActivePlayer(h.Manager.GetPersonalizedState("alice", matchId)!));

        h.Clock.AdvanceSeconds(0.2);
        h.Manager.Tick();
        var afterFirst = h.Manager.GetPersonalizedState("alice", matchId)!;
        Assert.Equal("bob", MiniGameTestHarness.ReadActivePlayer(afterFirst));
        Assert.Equal("active", MiniGameTestHarness.ReadPhase(afterFirst));

        h.Clock.AdvanceSeconds(30.1);
        h.Manager.Tick();
        var afterSecond = h.Manager.GetPersonalizedState("alice", matchId)!;
        Assert.Equal("alice", MiniGameTestHarness.ReadActivePlayer(afterSecond));

        h.Clock.AdvanceSeconds(30.1);
        h.Manager.Tick();
        var final = h.Manager.GetPersonalizedState("alice", matchId)!;
        Assert.Equal("finished", MiniGameTestHarness.ReadPhase(final));
        var completion = h.Manager.GetMatchResult(matchId)!;
        Assert.Equal("turn_timeout_forfeit", completion.Reason);
        Assert.Equal("bob", completion.WinnerPlayerId);
    }

    [Fact]
    public void TurnTimeout_DoesNotFireWhileBallsAreMoving()
    {
        var options = new MiniGamesOptions();
        options.GobstonesRules.FrictionDeceleration = 1;
        options.GobstonesRules.RestSpeedThreshold = 0.5;
        options.GobstonesRules.TurnTimeoutSeconds = 1;
        var h = new MiniGameTestHarness(options);
        var join = h.JoinGobstones(seed: 2);
        var matchId = join.State!.MatchId;

        Assert.True(h.Manager.Command("alice", matchId, 1, "{\"type\":\"shoot\",\"ballId\":\"p1-b2\",\"angleDeg\":0,\"power\":1}").Accepted);
        h.Clock.AdvanceSeconds(3);
        h.Manager.Tick();

        using var doc = MiniGameTestHarness.ParseState(h.Manager.GetPersonalizedState("alice", matchId)!);
        Assert.True(doc.RootElement.GetProperty("board").GetProperty("ballsMoving").GetBoolean());
        Assert.Equal(0, doc.RootElement.GetProperty("board").GetProperty("timeouts").GetProperty("alice").GetInt32());
    }

    [Fact]
    public void MaxTurns_EndsInDraw_WhenScoresAreTied()
    {
        var options = new MiniGamesOptions();
        options.GobstonesRules.MaxTurns = 2;
        var h = new MiniGameTestHarness(options);
        var join = h.JoinGobstones(seed: 2);
        var matchId = join.State!.MatchId;

        for (var turn = 0; turn < 2; turn++)
        {
            var state = h.Manager.GetPersonalizedState("alice", matchId)!;
            var active = MiniGameTestHarness.ReadActivePlayer(state)!;
            var ballId = active == "alice" ? "p1-b2" : "p2-b2";
            Assert.True(h.Manager.Command(active, matchId, 1, $"{{\"type\":\"shoot\",\"ballId\":\"{ballId}\",\"angleDeg\":0,\"power\":0.2}}").Accepted);
            AdvanceUntilRest(h, matchId);
        }

        var completion = h.Manager.GetMatchResult(matchId);
        Assert.NotNull(completion);
        Assert.Equal("turn_limit", completion!.Reason);
        Assert.True(completion.IsDraw);
        Assert.Null(completion.WinnerPlayerId);
        Assert.Equal(2, completion.Rewards.Count);
        Assert.All(completion.Rewards, r => Assert.Equal(1, r.Tickets));
    }

    [Fact]
    public void Disconnect_ReconnectWithinGrace_KeepsMatchAlive_BeyondGraceForfeits()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinGobstones(seed: 2);
        var matchId = join.State!.MatchId;

        h.Manager.Disconnect("alice");
        h.Clock.AdvanceSeconds(29);
        h.Manager.Tick();
        Assert.Equal("active", MiniGameTestHarness.ReadPhase(h.Manager.GetPersonalizedState("alice", matchId)!));

        var reconnected = h.Manager.Reconnect("alice");
        Assert.NotNull(reconnected);
        using (var doc = MiniGameTestHarness.ParseState(reconnected!))
        {
            Assert.True(doc.RootElement.GetProperty("players")[0].GetProperty("connected").GetBoolean());
        }

        h.Clock.AdvanceSeconds(40);
        h.Manager.Disconnect("alice");
        h.Clock.AdvanceSeconds(30.1);
        h.Manager.Tick();

        var completion = h.Manager.GetMatchResult(matchId);
        Assert.NotNull(completion);
        Assert.Equal("disconnect_forfeit", completion!.Reason);
        Assert.Equal("bob", completion.WinnerPlayerId);
    }

    [Fact]
    public void Rematch_ResetsBallsScoresAndTimeouts()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinGobstones(seed: 2);
        var oldMatchId = join.State!.MatchId;

        h.Clock.AdvanceSeconds(30.1);
        h.Manager.Tick();
        h.Clock.AdvanceSeconds(30.1);
        h.Manager.Tick();
        h.Clock.AdvanceSeconds(30.1);
        h.Manager.Tick();
        Assert.NotNull(h.Manager.GetMatchResult(oldMatchId));

        var offer = h.Manager.Rematch("bob", oldMatchId);
        Assert.True(offer.Success);
        Assert.Equal("waiting", MiniGameTestHarness.ReadPhase(offer.State!));
        Assert.Null(h.Manager.GetActiveMatch("alice"));

        var rematch = h.Manager.Rematch("alice", oldMatchId);
        Assert.True(rematch.Success);
        Assert.Equal(offer.State!.MatchId, rematch.State!.MatchId);
        using var doc = MiniGameTestHarness.ParseState(rematch.State);
        var board = doc.RootElement.GetProperty("board");
        Assert.Equal("active", doc.RootElement.GetProperty("phase").GetString());
        Assert.True(doc.RootElement.GetProperty("isRematch").GetBoolean());
        Assert.False(doc.RootElement.GetProperty("rewardsEnabled").GetBoolean());
        Assert.Equal(6, board.GetProperty("balls").GetArrayLength());
        Assert.Equal(0, board.GetProperty("turnsPlayed").GetInt32());
        Assert.Equal(0, board.GetProperty("timeouts").GetProperty("alice").GetInt32());
        Assert.Equal(0, doc.RootElement.GetProperty("players")[0].GetProperty("score").GetInt32());
        Assert.False(doc.RootElement.TryGetProperty("result", out _));
    }

    private static void AdvanceUntilRest(MiniGameTestHarness h, string matchId)
    {
        for (var i = 0; i < 200; i++)
        {
            h.Clock.AdvanceSeconds(0.1);
            h.Manager.Tick();
            using var doc = MiniGameTestHarness.ParseState(h.Manager.GetPersonalizedState("alice", matchId)!);
            if (doc.RootElement.GetProperty("phase").GetString() != "active"
                || !doc.RootElement.GetProperty("board").GetProperty("ballsMoving").GetBoolean())
            {
                return;
            }
        }

        throw new Xunit.Sdk.XunitException("Balls did not come to rest in time.");
    }
}
