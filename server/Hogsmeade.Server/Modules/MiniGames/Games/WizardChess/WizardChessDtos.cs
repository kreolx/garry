namespace Hogsmeade.Server.Modules.MiniGames.Games.WizardChess;

public sealed record WizardChessBoardDto(
    string PuzzleId,
    string Title,
    string Description,
    string PlayerColor,
    string Orientation,
    int MaxMoves,
    int MovesUsed,
    int WrongAttempts,
    int MaxWrongAttempts,
    long? DeadlineMs,
    long? RemainingMs,
    bool Paused,
    IReadOnlyList<WizardChessPieceDto> Pieces,
    IReadOnlyList<WizardChessHistoryEntryDto> History,
    bool InCheck,
    string Status);

public sealed record WizardChessPieceDto(
    string Id,
    string Type,
    string Color,
    string Square);

public sealed record WizardChessHistoryEntryDto(
    string From,
    string To,
    string Color,
    string Uci);
