namespace Hogsmeade.Server.Modules.MiniGames.Games.Gobstones;

public sealed record GobstonesBoardDto(
    double Width,
    double Height,
    double BallRadius,
    double PocketRadius,
    double MinShotSpeed,
    double MaxShotSpeed,
    int MaxTurns,
    int TurnsPlayed,
    bool BallsMoving,
    IReadOnlyList<GobstonesBallDto> Balls,
    IReadOnlyList<GobstonesRemovedBallDto> RemovedBalls,
    IReadOnlyDictionary<string, int> Timeouts);

public sealed record GobstonesBallDto(
    string Id,
    string OwnerId,
    double X,
    double Y,
    double Vx,
    double Vy,
    bool Moving);

public sealed record GobstonesRemovedBallDto(
    string Id,
    string OwnerId,
    string? CreditedPlayerId,
    int TurnNumber);
