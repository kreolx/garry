using System.Text.Json;
using Hogsmeade.Contracts.Protocol;

namespace Hogsmeade.Server.Modules.MiniGames.Games.Gobstones;

public sealed class GobstonesMatch : MiniGameMatch
{
    private readonly List<GobstonesBall> _balls = [];
    private readonly List<GobstonesRemovedBallDto> _removedBalls = [];
    private int _currentPlayerIndex;
    private int _turnNumber;
    private int _turnsPlayed;
    private DateTimeOffset _turnStartedAtUtc;
    private bool _ballsMoving;
    private double _physicsAccumulator;

    public GobstonesMatch(
        string matchId,
        ulong seed,
        bool isRematch,
        string? previousMatchId,
        DateTimeOffset createdAtUtc,
        MiniGamesOptions options)
        : base(matchId, MiniGameKind.Gobstones, seed, isRematch, previousMatchId, createdAtUtc, options)
    {
    }

    public override int MinHumanPlayers => 2;

    public override int MaxHumanPlayers => 2;

    public override bool SupportsMatchmaking => true;

    public override string? GetActivePlayerId() =>
        Phase == MiniGamePhase.Active && Players.Count > 0 ? Players[_currentPlayerIndex].PlayerId : null;

    protected override void Start(DateTimeOffset now)
    {
        base.Start(now);
        var rules = Options.GobstonesRules;
        var p1 = Players[0];
        var p2 = Players[1];
        var yPositions = new[] { rules.TableHeight * 0.25, rules.TableHeight * 0.5, rules.TableHeight * 0.75 };

        for (var i = 0; i < 3; i++)
        {
            _balls.Add(new GobstonesBall
            {
                Id = $"p1-b{i + 1}",
                OwnerId = p1.PlayerId,
                X = rules.TableWidth * 0.2,
                Y = yPositions[i],
            });
            _balls.Add(new GobstonesBall
            {
                Id = $"p2-b{i + 1}",
                OwnerId = p2.PlayerId,
                X = rules.TableWidth * 0.8,
                Y = yPositions[i],
            });
        }

        _currentPlayerIndex = (int)(Seed % 2);
        _turnNumber = 1;
        _turnsPlayed = 0;
        _turnStartedAtUtc = now;
        _ballsMoving = false;
        _physicsAccumulator = 0;
    }

    public override MiniGameCommandResult ExecuteAction(MatchPlayer player, JsonElement root, DateTimeOffset now)
    {
        if (Phase == MiniGamePhase.Finished)
        {
            return Reject(MiniGameErrorCode.MatchAlreadyFinished, "Матч уже завершён.", player);
        }

        if (Phase == MiniGamePhase.WaitingForPlayers)
        {
            return Reject(MiniGameErrorCode.MatchNotActive, "Ожидание второго игрока.", player);
        }

        if (Phase != MiniGamePhase.Active)
        {
            return Reject(MiniGameErrorCode.MatchNotActive, "Матч не активен.", player);
        }

        if (!MiniGameJson.TryGetString(root, "type", out var type) || !string.Equals(type, "shoot", StringComparison.OrdinalIgnoreCase))
        {
            return Reject(MiniGameErrorCode.UnknownCommand, "Неизвестная команда. Используйте {\"type\":\"shoot\",...}.", player);
        }

        if (!IsPlayersTurn(player.PlayerId))
        {
            return Reject(MiniGameErrorCode.OutOfTurn, "Сейчас ход соперника.", player);
        }

        if (_ballsMoving)
        {
            return Reject(MiniGameErrorCode.InvalidAction, "Шары ещё движутся — дождитесь их остановки.", player);
        }

        if (!MiniGameJson.TryGetString(root, "ballId", out var ballId))
        {
            return Reject(MiniGameErrorCode.InvalidAction, "Не указан ballId.", player);
        }

        var ball = _balls.FirstOrDefault(b => b.Id == ballId && !b.Removed);
        if (ball is null)
        {
            return Reject(MiniGameErrorCode.InvalidAction, "Шар не найден или уже выбит из игры.", player);
        }

        if (!string.Equals(ball.OwnerId, player.PlayerId, StringComparison.Ordinal))
        {
            return Reject(MiniGameErrorCode.InvalidAction, "Бить можно только своим шаром.", player);
        }

        var rules = Options.GobstonesRules;
        double vx;
        double vy;

        if (root.TryGetProperty("vx", out _) || root.TryGetProperty("vy", out _))
        {
            if (!MiniGameJson.TryGetFiniteDouble(root, "vx", out vx)
                || !MiniGameJson.TryGetFiniteDouble(root, "vy", out vy))
            {
                return Reject(MiniGameErrorCode.InvalidAction, "vx и vy должны быть конечными числами.", player);
            }

            var speed = Math.Sqrt((vx * vx) + (vy * vy));
            if (speed < rules.MinShotSpeed)
            {
                return Reject(MiniGameErrorCode.InvalidAction, $"Скорость удара должна быть не меньше {rules.MinShotSpeed}.", player);
            }

            if (speed > rules.MaxShotSpeed)
            {
                var scale = rules.MaxShotSpeed / speed;
                vx *= scale;
                vy *= scale;
            }
        }
        else
        {
            if (!MiniGameJson.TryGetFiniteDouble(root, "angleDeg", out var angleDeg)
                || !MiniGameJson.TryGetFiniteDouble(root, "power", out var power))
            {
                return Reject(MiniGameErrorCode.InvalidAction, "Укажите angleDeg и power или vx и vy.", player);
            }

            if (power <= 0 || power > 1.0)
            {
                return Reject(MiniGameErrorCode.InvalidAction, "power должен быть в диапазоне (0, 1].", player);
            }

            var radians = (angleDeg % 360.0) * (Math.PI / 180.0);
            var shotSpeed = rules.MinShotSpeed + (power * (rules.MaxShotSpeed - rules.MinShotSpeed));
            vx = Math.Cos(radians) * shotSpeed;
            vy = Math.Sin(radians) * shotSpeed;
        }

        ball.Vx = vx;
        ball.Vy = vy;
        _ballsMoving = true;
        _physicsAccumulator = 0;
        Touch();
        MarkStateChanged();
        return new MiniGameCommandResult(true, MiniGameErrorCode.None, null, MatchId, player.LastCommandSeq, Revision, null, null);
    }

    protected override void AdvanceActive(double elapsedSeconds, DateTimeOffset now)
    {
        if (EvaluateDisconnectForfeit(now))
        {
            return;
        }

        var rules = Options.GobstonesRules;
        var humans = Players
            .Where(p => p.Kind == MiniGameParticipantKind.Human)
            .ToList();

        if (_ballsMoving)
        {
            MarkStateChanged();
            _physicsAccumulator = Math.Min(_physicsAccumulator + elapsedSeconds, 0.5);
            var dt = 1.0 / rules.PhysicsHz;
            while (_physicsAccumulator >= dt)
            {
                GobstonesPhysics.Step(_balls, dt, rules, OnBallPocketed);
                _physicsAccumulator -= dt;
                if (!_balls.Any(b => b.IsMoving))
                {
                    break;
                }
            }

            if (!_balls.Any(b => b.IsMoving))
            {
                _ballsMoving = false;
                _physicsAccumulator = 0;
                EndTurnAndEvaluate(now);
            }

            return;
        }

        if (now - _turnStartedAtUtc >= TimeSpan.FromSeconds(rules.TurnTimeoutSeconds))
        {
            MarkStateChanged();
            var active = Players[_currentPlayerIndex];
            active.TurnTimeouts++;
            if (active.TurnTimeouts >= rules.MaxTurnTimeoutsBeforeForfeit)
            {
                var winner = humans.First(p => p.PlayerId != active.PlayerId);
                CompleteWithWinner(now, "turn_timeout_forfeit", winner);
                return;
            }

            EndTurnAndEvaluate(now);
        }
    }

    private void OnBallPocketed(GobstonesBall ball)
    {
        var scorer = Players.FirstOrDefault(p => p.Kind == MiniGameParticipantKind.Human && p.PlayerId != ball.OwnerId);
        if (scorer is null)
        {
            throw new InvalidOperationException("Gobstones requires two human players.");
        }

        scorer.Score += Options.GobstonesRules.PointsPerRemovedBall;
        _removedBalls.Add(new GobstonesRemovedBallDto(ball.Id, ball.OwnerId, scorer.PlayerId, _turnNumber));
    }

    private void EndTurnAndEvaluate(DateTimeOffset now)
    {
        _turnsPlayed++;
        var p1 = Players[0];
        var p2 = Players[1];
        var p1Remaining = _balls.Count(b => !b.Removed && b.OwnerId == p1.PlayerId);
        var p2Remaining = _balls.Count(b => !b.Removed && b.OwnerId == p2.PlayerId);

        if (p1Remaining == 0 || p2Remaining == 0)
        {
            if (p1Remaining == 0 && p2Remaining == 0)
            {
                CompleteDraw(now, "mutual_clear");
            }
            else if (p2Remaining == 0)
            {
                CompleteWithWinner(now, "opponent_cleared", p1);
            }
            else
            {
                CompleteWithWinner(now, "opponent_cleared", p2);
            }

            return;
        }

        if (_turnsPlayed >= Options.GobstonesRules.MaxTurns)
        {
            if (p1.Score == p2.Score)
            {
                CompleteDraw(now, "turn_limit");
            }
            else
            {
                CompleteWithWinner(now, "turn_limit", p1.Score > p2.Score ? p1 : p2);
            }

            return;
        }

        AdvanceToNextPlayer(now);
    }

    private void CompleteWithWinner(DateTimeOffset now, string reason, MatchPlayer winner)
    {
        ArgumentNullException.ThrowIfNull(winner);

        if (winner.Kind != MiniGameParticipantKind.Human || !Players.Contains(winner))
        {
            throw new ArgumentException("Winner must be a human participant of this match.", nameof(winner));
        }

        Complete(now, reason, winner.PlayerId, false);
    }

    private void CompleteDraw(DateTimeOffset now, string reason)
    {
        Complete(now, reason, null, true);
    }

    private void AdvanceToNextPlayer(DateTimeOffset now)
    {
        _currentPlayerIndex = 1 - _currentPlayerIndex;
        _turnNumber++;
        _turnStartedAtUtc = now;
        Touch();
    }

    public override void OnPlayerDisconnected(MatchPlayer player, DateTimeOffset now)
    {
    }

    public override void OnPlayerReconnected(MatchPlayer player, DateTimeOffset now)
    {
        if (Phase == MiniGamePhase.Active)
        {
            EvaluateDisconnectForfeit(now);
        }
    }

    private bool EvaluateDisconnectForfeit(DateTimeOffset now)
    {
        if (Phase != MiniGamePhase.Active)
        {
            return false;
        }

        var rules = Options.GobstonesRules;
        var humans = Players
            .Where(p => p.Kind == MiniGameParticipantKind.Human)
            .ToList();
        var disconnected = humans
            .Where(p => !p.IsConnected && p.DisconnectedAtUtc.HasValue)
            .ToList();
        var expired = disconnected
            .Where(p => (now - p.DisconnectedAtUtc!.Value).TotalSeconds >= rules.DisconnectGraceSeconds)
            .ToList();

        if (expired.Count == 0)
        {
            return false;
        }

        if (disconnected.Count == humans.Count)
        {
            // While both players are disconnected, the match is paused (turn timer and ball physics are frozen)
            // until either one reconnects or both grace periods expire — no turn timeout accrues against an offline player.
            if (expired.Count == humans.Count)
            {
                CompleteDraw(now, "both_disconnected");
            }

            return true;
        }

        var forfeited = expired[0];
        var winner = humans.First(p => p.PlayerId != forfeited.PlayerId && p.IsConnected);
        CompleteWithWinner(now, "disconnect_forfeit", winner);
        return true;
    }

    protected override MiniGameTurnDto BuildTurnDto(DateTimeOffset now)
    {
        if (Phase != MiniGamePhase.Active || Players.Count == 0)
        {
            return new MiniGameTurnDto(null, _turnNumber, null, null);
        }

        var rules = Options.GobstonesRules;
        var deadline = _ballsMoving ? (DateTimeOffset?)null : _turnStartedAtUtc.AddSeconds(rules.TurnTimeoutSeconds);
        long? remaining = deadline.HasValue ? Math.Max(0, MiniGameJson.ToUnixMs(deadline.Value - now)) : null;
        return new MiniGameTurnDto(GetActivePlayerId(), _turnNumber, deadline.HasValue ? MiniGameJson.ToUnixMs(deadline.Value) : null, remaining);
    }

    protected override object BuildBoardDto(string? viewerPlayerId, DateTimeOffset now)
    {
        var rules = Options.GobstonesRules;
        return new GobstonesBoardDto(
            rules.TableWidth,
            rules.TableHeight,
            rules.BallRadius,
            rules.PocketRadius,
            rules.MinShotSpeed,
            rules.MaxShotSpeed,
            rules.MaxTurns,
            _turnsPlayed,
            _ballsMoving,
            _balls.Where(b => !b.Removed).Select(b => new GobstonesBallDto(
                b.Id,
                b.OwnerId,
                MiniGameJson.Round(b.X),
                MiniGameJson.Round(b.Y),
                MiniGameJson.Round(b.Vx),
                MiniGameJson.Round(b.Vy),
                b.IsMoving)).ToArray(),
            _removedBalls.ToArray(),
            Players.ToDictionary(p => p.PlayerId, p => p.TurnTimeouts, StringComparer.Ordinal));
    }

    private MiniGameCommandResult Reject(MiniGameErrorCode code, string message, MatchPlayer player) =>
        MiniGameCommandResult.Reject(code, message, MatchId, player.LastCommandSeq, Revision);
}
