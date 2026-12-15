using Hogsmeade.Contracts.Protocol;

namespace Hogsmeade.Server.Modules.MiniGames;

public sealed class MiniGamesOptions
{
    public const string SectionName = "MiniGames";

    public bool Enabled { get; set; } = true;

    public double RematchOfferTimeoutSeconds { get; set; } = 30;

    public GameEntryOptions Gobstones { get; set; } = new()
    {
        Enabled = true,
        EntryFeeGalleons = 5,
    };

    public GameEntryOptions ExplodingSnap { get; set; } = new()
    {
        Enabled = true,
        EntryFeeGalleons = 3,
    };

    public GameEntryOptions WizardChess { get; set; } = new()
    {
        Enabled = true,
        EntryFeeGalleons = 2,
    };

    public RewardOptions Rewards { get; set; } = new();

    public GobstonesOptions GobstonesRules { get; set; } = new();

    public ExplodingSnapOptions ExplodingSnapRules { get; set; } = new();

    public WizardChessOptions WizardChessRules { get; set; } = new();

    public GameEntryOptions For(MiniGameKind kind) => kind switch
    {
        MiniGameKind.Gobstones => Gobstones,
        MiniGameKind.ExplodingSnap => ExplodingSnap,
        MiniGameKind.WizardChess => WizardChess,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported mini-game kind."),
    };

    public bool IsEnabled(MiniGameKind kind) => Enabled && For(kind).Enabled;
}

public sealed class GameEntryOptions
{
    public bool Enabled { get; set; } = true;

    public long EntryFeeGalleons { get; set; }
}

public sealed class RewardOptions
{
    public long WinnerTickets { get; set; } = 3;

    public long ParticipantTickets { get; set; } = 1;

    public long ChessWinTickets { get; set; } = 2;

    public long ChessParticipationTickets { get; set; }
}

public sealed class GobstonesOptions
{
    public double TableWidth { get; set; } = 800;

    public double TableHeight { get; set; } = 400;

    public double BallRadius { get; set; } = 12;

    public double PocketRadius { get; set; } = 30;

    public double MinShotSpeed { get; set; } = 60;

    public double MaxShotSpeed { get; set; } = 600;

    public double BallRestitution { get; set; } = 0.92;

    public double WallRestitution { get; set; } = 0.78;

    public double FrictionDeceleration { get; set; } = 140;

    public double RestSpeedThreshold { get; set; } = 6;

    public int PhysicsHz { get; set; } = 60;

    public int PointsPerRemovedBall { get; set; } = 1;

    public int MaxTurns { get; set; } = 30;

    public double TurnTimeoutSeconds { get; set; } = 30;

    public int MaxTurnTimeoutsBeforeForfeit { get; set; } = 2;

    public double DisconnectGraceSeconds { get; set; } = 30;
}

public sealed class ExplodingSnapOptions
{
    public int DefaultDeckSize { get; set; } = 12;

    public int PointsPerMatch { get; set; } = 1;

    public int ExplodingPairPenalty { get; set; } = 2;

    public double TurnTimeoutSeconds { get; set; } = 10;

    public double OverallTimeLimitSeconds { get; set; } = 90;

    public double MismatchRevealSeconds { get; set; } = 1.0;

    public double NpcThinkDelaySeconds { get; set; } = 0.5;

    public double DisconnectGraceSeconds { get; set; } = 30;
}

public sealed class WizardChessOptions
{
    public double DefaultTimeLimitSeconds { get; set; } = 60;

    public int MaxWrongAttempts { get; set; } = 3;

    public double DisconnectAbandonSeconds { get; set; } = 300;
}
