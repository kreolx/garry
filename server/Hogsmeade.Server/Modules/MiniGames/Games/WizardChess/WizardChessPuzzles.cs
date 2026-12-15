namespace Hogsmeade.Server.Modules.MiniGames.Games.WizardChess;

public sealed record WizardChessPuzzle(
    string Id,
    string Title,
    string Description,
    ChessColor PlayerColor,
    int MaxPlayerMoves,
    double TimeLimitSeconds,
    IReadOnlyList<ChessPiece> InitialPieces,
    IReadOnlyList<IReadOnlyList<ChessMove>> Solutions);

public static class WizardChessPuzzles
{
    private static readonly IReadOnlyList<WizardChessPuzzle> Catalog = BuildCatalog();

    public static IReadOnlyList<WizardChessPuzzle> All => Catalog;

    public static WizardChessPuzzle? FindById(string? puzzleId) =>
        puzzleId is null ? null : Catalog.FirstOrDefault(p => string.Equals(p.Id, puzzleId, StringComparison.OrdinalIgnoreCase));

    public static WizardChessPuzzle SelectDeterministic(ulong seed, string playerId)
    {
        var playerHash = 0UL;
        foreach (var ch in playerId)
        {
            playerHash = (playerHash * 31) + ch;
        }

        var index = (int)((seed ^ playerHash) % (ulong)Catalog.Count);
        return Catalog[index];
    }

    private static IReadOnlyList<WizardChessPuzzle> BuildCatalog()
    {
        var backRank = new WizardChessPuzzle(
            "back-rank-mate",
            "Мат на последней горизонтали",
            "Ход белых: поставьте мат в 1 ход. Воспользуйтесь открытой d-вертикалью.",
            ChessColor.White,
            1,
            45,
            [
                new ChessPiece("wK", ChessPieceType.King, ChessColor.White, 6, 0),
                new ChessPiece("wR", ChessPieceType.Rook, ChessColor.White, 3, 0),
                new ChessPiece("wPf2", ChessPieceType.Pawn, ChessColor.White, 5, 1),
                new ChessPiece("wPg2", ChessPieceType.Pawn, ChessColor.White, 6, 1),
                new ChessPiece("wPh2", ChessPieceType.Pawn, ChessColor.White, 7, 1),
                new ChessPiece("bK", ChessPieceType.King, ChessColor.Black, 6, 7),
                new ChessPiece("bPf7", ChessPieceType.Pawn, ChessColor.Black, 5, 6),
                new ChessPiece("bPg7", ChessPieceType.Pawn, ChessColor.Black, 6, 6),
                new ChessPiece("bPh7", ChessPieceType.Pawn, ChessColor.Black, 7, 6),
            ],
            [
                Moves("d1d8"),
            ]);

        var scholarsMate = new WizardChessPuzzle(
            "scholars-mate-finish",
            "Финал школьного мата",
            "Белые вывели слона на c4. Отвлеките коня и завершите атаку за 2 хода.",
            ChessColor.White,
            2,
            60,
            [
                new ChessPiece("wK", ChessPieceType.King, ChessColor.White, 4, 0),
                new ChessPiece("wQ", ChessPieceType.Queen, ChessColor.White, 3, 0),
                new ChessPiece("wBc4", ChessPieceType.Bishop, ChessColor.White, 2, 3),
                new ChessPiece("wRh1", ChessPieceType.Rook, ChessColor.White, 7, 0),
                new ChessPiece("wPe4", ChessPieceType.Pawn, ChessColor.White, 4, 3),
                new ChessPiece("wPf2", ChessPieceType.Pawn, ChessColor.White, 5, 1),
                new ChessPiece("wPg2", ChessPieceType.Pawn, ChessColor.White, 6, 1),
                new ChessPiece("wPh2", ChessPieceType.Pawn, ChessColor.White, 7, 1),
                new ChessPiece("bK", ChessPieceType.King, ChessColor.Black, 4, 7),
                new ChessPiece("bQ", ChessPieceType.Queen, ChessColor.Black, 3, 7),
                new ChessPiece("bBf8", ChessPieceType.Bishop, ChessColor.Black, 5, 7),
                new ChessPiece("bRh8", ChessPieceType.Rook, ChessColor.Black, 7, 7),
                new ChessPiece("bNg8", ChessPieceType.Knight, ChessColor.Black, 6, 7),
                new ChessPiece("bNb8", ChessPieceType.Knight, ChessColor.Black, 1, 7),
                new ChessPiece("bPa7", ChessPieceType.Pawn, ChessColor.Black, 0, 6),
                new ChessPiece("bPb7", ChessPieceType.Pawn, ChessColor.Black, 1, 6),
                new ChessPiece("bPc7", ChessPieceType.Pawn, ChessColor.Black, 2, 6),
                new ChessPiece("bPd7", ChessPieceType.Pawn, ChessColor.Black, 3, 6),
                new ChessPiece("bPe7", ChessPieceType.Pawn, ChessColor.Black, 4, 6),
                new ChessPiece("bPf7", ChessPieceType.Pawn, ChessColor.Black, 5, 6),
                new ChessPiece("bPg7", ChessPieceType.Pawn, ChessColor.Black, 6, 6),
                new ChessPiece("bPh7", ChessPieceType.Pawn, ChessColor.Black, 7, 6),
            ],
            [
                Moves("d1h5", "g8f6", "h5f7"),
                Moves("d1h5", "b8c6", "h5f7"),
            ]);

        var foolsMate = new WizardChessPuzzle(
            "fools-mate-trap",
            "Ловушка дурацкого мата",
            "С исходной позиции накажите слабые королевские пешки и поставьте мат за 3 хода.",
            ChessColor.White,
            3,
            90,
            StandardStartingPosition(),
            [
                Moves("e2e4", "f7f6", "f1c4", "g7g5", "d1h5"),
                Moves("e2e3", "f7f6", "f1c4", "g7g5", "d1h5"),
            ]);

        var knightDeflection = new WizardChessPuzzle(
            "knight-deflection",
            "Королевское отвлечение",
            "Пожертвуйте ферзём, чтобы отвлечь коня, затем поставьте мат на восьмой горизонтали за 2 хода.",
            ChessColor.White,
            2,
            60,
            [
                new ChessPiece("wK", ChessPieceType.King, ChessColor.White, 6, 0),
                new ChessPiece("wQ", ChessPieceType.Queen, ChessColor.White, 3, 0),
                new ChessPiece("wR", ChessPieceType.Rook, ChessColor.White, 4, 0),
                new ChessPiece("wPf2", ChessPieceType.Pawn, ChessColor.White, 5, 1),
                new ChessPiece("wPg2", ChessPieceType.Pawn, ChessColor.White, 6, 1),
                new ChessPiece("wPh2", ChessPieceType.Pawn, ChessColor.White, 7, 1),
                new ChessPiece("bK", ChessPieceType.King, ChessColor.Black, 6, 7),
                new ChessPiece("bQ", ChessPieceType.Queen, ChessColor.Black, 3, 7),
                new ChessPiece("bNc6", ChessPieceType.Knight, ChessColor.Black, 2, 5),
                new ChessPiece("bPf7", ChessPieceType.Pawn, ChessColor.Black, 5, 6),
                new ChessPiece("bPg7", ChessPieceType.Pawn, ChessColor.Black, 6, 6),
                new ChessPiece("bPh7", ChessPieceType.Pawn, ChessColor.Black, 7, 6),
            ],
            [
                Moves("d1d8", "c6d8", "e1e8"),
            ]);

        return [backRank, scholarsMate, foolsMate, knightDeflection];
    }

    private static IReadOnlyList<ChessMove> Moves(params string[] uci) =>
        uci.Select(m => ChessMove.TryParse(m, out var move) ? move : throw new InvalidOperationException($"Invalid puzzle move {m}.")).ToArray();

    private static IReadOnlyList<ChessPiece> StandardStartingPosition()
    {
        var pieces = new List<ChessPiece>();
        var backRank = new[]
        {
            ChessPieceType.Rook,
            ChessPieceType.Knight,
            ChessPieceType.Bishop,
            ChessPieceType.Queen,
            ChessPieceType.King,
            ChessPieceType.Bishop,
            ChessPieceType.Knight,
            ChessPieceType.Rook,
        };

        for (var file = 0; file < 8; file++)
        {
            var fileChar = (char)('a' + file);
            pieces.Add(new ChessPiece($"w{backRank[file]}{fileChar}1", backRank[file], ChessColor.White, file, 0));
            pieces.Add(new ChessPiece($"wP{fileChar}2", ChessPieceType.Pawn, ChessColor.White, file, 1));
            pieces.Add(new ChessPiece($"bP{fileChar}7", ChessPieceType.Pawn, ChessColor.Black, file, 6));
            pieces.Add(new ChessPiece($"b{backRank[file]}{fileChar}8", backRank[file], ChessColor.Black, file, 7));
        }

        return pieces;
    }
}
