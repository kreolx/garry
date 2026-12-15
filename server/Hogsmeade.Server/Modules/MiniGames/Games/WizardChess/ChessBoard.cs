namespace Hogsmeade.Server.Modules.MiniGames.Games.WizardChess;

public enum ChessColor
{
    White,
    Black,
}

public enum ChessPieceType
{
    King,
    Queen,
    Rook,
    Bishop,
    Knight,
    Pawn,
}

public sealed record ChessPiece(string Id, ChessPieceType Type, ChessColor Color, int File, int Rank);

public readonly record struct ChessMove(int FromFile, int FromRank, int ToFile, int ToRank, ChessPieceType? Promotion = null)
{
    public static bool TryParse(string? text, out ChessMove move)
    {
        move = default;
        if (string.IsNullOrWhiteSpace(text) || (text.Length != 4 && text.Length != 5))
        {
            return false;
        }

        if (!TryParseSquare(text.AsSpan(0, 2), out var fromFile, out var fromRank)
            || !TryParseSquare(text.AsSpan(2, 2), out var toFile, out var toRank))
        {
            return false;
        }

        ChessPieceType? promotion = null;
        if (text.Length == 5)
        {
            promotion = text[4] switch
            {
                'q' or 'Q' => ChessPieceType.Queen,
                'r' or 'R' => ChessPieceType.Rook,
                'b' or 'B' => ChessPieceType.Bishop,
                'n' or 'N' => ChessPieceType.Knight,
                _ => null,
            };
            if (promotion is null)
            {
                return false;
            }
        }

        move = new ChessMove(fromFile, fromRank, toFile, toRank, promotion);
        return true;
    }

    public override string ToString()
    {
        var suffix = Promotion switch
        {
            ChessPieceType.Queen => "q",
            ChessPieceType.Rook => "r",
            ChessPieceType.Bishop => "b",
            ChessPieceType.Knight => "n",
            _ => string.Empty,
        };
        return $"{SquareName(FromFile, FromRank)}{SquareName(ToFile, ToRank)}{suffix}";
    }

    public static bool TryParseSquare(ReadOnlySpan<char> square, out int file, out int rank)
    {
        file = -1;
        rank = -1;
        if (square.Length != 2 || square[0] < 'a' || square[0] > 'h' || square[1] < '1' || square[1] > '8')
        {
            return false;
        }

        file = square[0] - 'a';
        rank = square[1] - '1';
        return true;
    }

    public static string SquareName(int file, int rank) => $"{(char)('a' + file)}{rank + 1}";
}

public sealed class ChessBoard
{
    private readonly List<ChessPiece> _pieces;

    public ChessBoard(IEnumerable<ChessPiece> pieces)
    {
        _pieces = pieces.ToList();
    }

    public IReadOnlyList<ChessPiece> Pieces => _pieces;

    public ChessPiece? GetPieceAt(int file, int rank) =>
        _pieces.FirstOrDefault(p => p.File == file && p.Rank == rank);

    public ChessPiece? FindKing(ChessColor color) =>
        _pieces.FirstOrDefault(p => p.Type == ChessPieceType.King && p.Color == color);

    public bool ValidateMove(ChessMove move, ChessColor mover, out string? error)
    {
        error = null;
        if (!IsInside(move.FromFile, move.FromRank) || !IsInside(move.ToFile, move.ToRank))
        {
            error = "Клетки должны быть в пределах a1..h8.";
            return false;
        }

        if (move.FromFile == move.ToFile && move.FromRank == move.ToRank)
        {
            error = "Начальная и конечная клетки должны различаться.";
            return false;
        }

        var piece = GetPieceAt(move.FromFile, move.FromRank);
        if (piece is null)
        {
            error = "На начальной клетке нет фигуры.";
            return false;
        }

        if (piece.Color != mover)
        {
            error = "Вы можете ходить только своими фигурами.";
            return false;
        }

        var destination = GetPieceAt(move.ToFile, move.ToRank);
        if (destination is not null)
        {
            if (destination.Color == mover)
            {
                error = "Клетка назначения занята вашей фигурой.";
                return false;
            }

            if (destination.Type == ChessPieceType.King)
            {
                error = "Короля нельзя взять напрямую.";
                return false;
            }
        }

        if (!IsGeometryLegal(piece, move, destination is not null, mover))
        {
            error = $"Так не ходит фигура «{PieceName(piece.Type)}» или путь закрыт.";
            return false;
        }

        var simulation = Clone();
        simulation.ApplyMove(move);
        var king = simulation.FindKing(mover);
        if (king is null || simulation.IsSquareAttacked(king.File, king.Rank, Opponent(mover)))
        {
            error = "После этого хода ваш король остаётся под шахом.";
            return false;
        }

        return true;
    }

    public void ApplyMove(ChessMove move)
    {
        var piece = GetPieceAt(move.FromFile, move.FromRank)
            ?? throw new InvalidOperationException("Source square is empty.");

        _pieces.RemoveAll(p => p.File == move.ToFile && p.Rank == move.ToRank);
        var promoted = piece.Type == ChessPieceType.Pawn && (move.ToRank == 0 || move.ToRank == 7)
            ? move.Promotion ?? ChessPieceType.Queen
            : piece.Type;
        var updated = piece with { File = move.ToFile, Rank = move.ToRank, Type = promoted };
        _pieces.RemoveAll(p => p.Id == piece.Id);
        _pieces.Add(updated);
    }

    public bool IsInCheck(ChessColor color)
    {
        var king = FindKing(color);
        return king is null || IsSquareAttacked(king.File, king.Rank, Opponent(color));
    }

    public bool IsCheckmate(ChessColor color) =>
        IsInCheck(color) && !HasAnyLegalMove(color);

    public bool HasAnyLegalMove(ChessColor color)
    {
        foreach (var piece in _pieces.Where(p => p.Color == color).ToArray())
        {
            for (var file = 0; file < 8; file++)
            {
                for (var rank = 0; rank < 8; rank++)
                {
                    if (ValidateMove(new ChessMove(piece.File, piece.Rank, file, rank), color, out _))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    public bool IsSquareAttacked(int file, int rank, ChessColor byColor)
    {
        foreach (var piece in _pieces)
        {
            if (piece.Color != byColor)
            {
                continue;
            }

            var df = file - piece.File;
            var dr = rank - piece.Rank;
            var adf = Math.Abs(df);
            var adr = Math.Abs(dr);

            switch (piece.Type)
            {
                case ChessPieceType.King when Math.Max(adf, adr) == 1:
                    return true;
                case ChessPieceType.Pawn when adf == 1 && dr == PawnDirection(byColor):
                    return true;
                case ChessPieceType.Knight when (adf == 1 && adr == 2) || (adf == 2 && adr == 1):
                    return true;
                case ChessPieceType.Rook when (df == 0 || dr == 0) && IsPathClear(piece.File, piece.Rank, file, rank):
                    return true;
                case ChessPieceType.Bishop when adf == adr && IsPathClear(piece.File, piece.Rank, file, rank):
                    return true;
                case ChessPieceType.Queen when (df == 0 || dr == 0 || adf == adr) && IsPathClear(piece.File, piece.Rank, file, rank):
                    return true;
            }
        }

        return false;
    }

    public ChessBoard Clone() => new(_pieces);

    public static ChessColor Opponent(ChessColor color) =>
        color == ChessColor.White ? ChessColor.Black : ChessColor.White;

    private bool IsGeometryLegal(ChessPiece piece, ChessMove move, bool hasEnemyDestination, ChessColor mover)
    {
        var df = move.ToFile - move.FromFile;
        var dr = move.ToRank - move.FromRank;
        var adf = Math.Abs(df);
        var adr = Math.Abs(dr);

        switch (piece.Type)
        {
            case ChessPieceType.King:
                return Math.Max(adf, adr) == 1;
            case ChessPieceType.Queen:
                return (df == 0 || dr == 0 || adf == adr) && IsPathClear(move.FromFile, move.FromRank, move.ToFile, move.ToRank);
            case ChessPieceType.Rook:
                return (df == 0 || dr == 0) && IsPathClear(move.FromFile, move.FromRank, move.ToFile, move.ToRank);
            case ChessPieceType.Bishop:
                return adf == adr && IsPathClear(move.FromFile, move.FromRank, move.ToFile, move.ToRank);
            case ChessPieceType.Knight:
                return (adf == 1 && adr == 2) || (adf == 2 && adr == 1);
            case ChessPieceType.Pawn:
                var dir = PawnDirection(mover);
                var startRank = mover == ChessColor.White ? 1 : 6;
                if (move.ToRank is 0 or 7)
                {
                    if (move.Promotion.HasValue && move.Promotion is not (ChessPieceType.Queen or ChessPieceType.Rook or ChessPieceType.Bishop or ChessPieceType.Knight))
                    {
                        return false;
                    }
                }
                else if (move.Promotion.HasValue)
                {
                    return false;
                }

                if (df == 0 && dr == dir)
                {
                    return !hasEnemyDestination;
                }

                if (df == 0 && dr == 2 * dir && move.FromRank == startRank)
                {
                    return !hasEnemyDestination && GetPieceAt(move.FromFile, move.FromRank + dir) is null;
                }

                if (adf == 1 && dr == dir)
                {
                    return hasEnemyDestination;
                }

                return false;
            default:
                return false;
        }
    }

    private bool IsPathClear(int fromFile, int fromRank, int toFile, int toRank)
    {
        var stepFile = Math.Sign(toFile - fromFile);
        var stepRank = Math.Sign(toRank - fromRank);
        var file = fromFile + stepFile;
        var rank = fromRank + stepRank;
        while (file != toFile || rank != toRank)
        {
            if (GetPieceAt(file, rank) is not null)
            {
                return false;
            }

            file += stepFile;
            rank += stepRank;
        }

        return true;
    }

    private static bool IsInside(int file, int rank) => file is >= 0 and < 8 && rank is >= 0 and < 8;

    private static string PieceName(ChessPieceType type) => type switch
    {
        ChessPieceType.King => "король",
        ChessPieceType.Queen => "ферзь",
        ChessPieceType.Rook => "ладья",
        ChessPieceType.Bishop => "слон",
        ChessPieceType.Knight => "конь",
        ChessPieceType.Pawn => "пешка",
        _ => type.ToString(),
    };

    private static int PawnDirection(ChessColor color) => color == ChessColor.White ? 1 : -1;
}
