using System.Text.Json;
using Hogsmeade.Contracts.Protocol;

namespace Hogsmeade.Server.Modules.MiniGames.Games.WizardChess;

public sealed class WizardChessMatch : MiniGameMatch
{
    private readonly WizardChessPuzzle _puzzle;
    private readonly ChessBoard _board;
    private readonly List<WizardChessHistoryEntryDto> _history = [];
    private List<IReadOnlyList<ChessMove>> _matchingSolutions;
    private int _movesUsed;
    private int _wrongAttempts;
    private DateTimeOffset? _deadlineUtc;
    private TimeSpan? _remainingWhenPaused;
    private DateTimeOffset? _disconnectedAtUtc;

    public WizardChessMatch(
        string matchId,
        ulong seed,
        WizardChessPuzzle puzzle,
        bool isRematch,
        string? previousMatchId,
        DateTimeOffset createdAtUtc,
        MiniGamesOptions options)
        : base(matchId, MiniGameKind.WizardChess, seed, isRematch, previousMatchId, createdAtUtc, options)
    {
        _puzzle = puzzle;
        _board = new ChessBoard(puzzle.InitialPieces);
        _matchingSolutions = puzzle.Solutions.ToList();
    }

    public override int MinHumanPlayers => 1;

    public override int MaxHumanPlayers => 1;

    public override bool SupportsMatchmaking => false;

    public WizardChessPuzzle Puzzle => _puzzle;

    public override string? PuzzleId => _puzzle.Id;

    public ChessBoard Board => _board;

    public override string? GetActivePlayerId() =>
        Phase == MiniGamePhase.Active ? Players.FirstOrDefault(p => p.Kind == MiniGameParticipantKind.Human)?.PlayerId : null;

    protected override void Start(DateTimeOffset now)
    {
        base.Start(now);
        _deadlineUtc = now.AddSeconds(_puzzle.TimeLimitSeconds);
        _remainingWhenPaused = null;
        _disconnectedAtUtc = null;
    }

    public override MiniGameCommandResult ExecuteAction(MatchPlayer player, JsonElement root, DateTimeOffset now)
    {
        if (Phase == MiniGamePhase.Finished)
        {
            return Reject(MiniGameErrorCode.MatchAlreadyFinished, "Матч уже завершён.", player);
        }

        if (Phase != MiniGamePhase.Active)
        {
            return Reject(MiniGameErrorCode.MatchNotActive, "Матч не активен.", player);
        }

        if (!IsPlayersTurn(player.PlayerId))
        {
            return Reject(MiniGameErrorCode.OutOfTurn, "Сейчас не ваш ход.", player);
        }

        MarkStateChanged();
        if (!MiniGameJson.TryGetString(root, "type", out var type) || !string.Equals(type, "move", StringComparison.OrdinalIgnoreCase))
        {
            return Reject(MiniGameErrorCode.UnknownCommand, "Шахматы волшебников ожидают команду {\"type\":\"move\",\"from\":\"d1\",\"to\":\"h5\"}.", player);
        }

        if (!TryParseMove(root, out var move))
        {
            return Reject(MiniGameErrorCode.InvalidAction, "Укажите клетки from/to (a1..h8) или строку uci.", player);
        }

        if (!_board.ValidateMove(move, _puzzle.PlayerColor, out var validationError))
        {
            return Reject(MiniGameErrorCode.InvalidAction, validationError ?? "Недопустимый ход.", player);
        }

        var expectedPly = 2 * _movesUsed;
        var nextSolutions = _matchingSolutions
            .Where(s => s.Count > expectedPly && s[expectedPly] == move)
            .ToList();

        if (nextSolutions.Count == 0)
        {
            _wrongAttempts++;
            Touch();
            if (_wrongAttempts >= Options.WizardChessRules.MaxWrongAttempts)
            {
                Complete(now, "wrong_move_limit", null, false);
                return new MiniGameCommandResult(false, MiniGameErrorCode.InvalidAction, "Задача провалена: слишком много неверных ходов.", MatchId, player.LastCommandSeq, Revision, null, Completion);
            }

            return Reject(MiniGameErrorCode.InvalidAction, "Ход легален, но не приближает к решению задачи.", player);
        }

        ApplyPly(move, _puzzle.PlayerColor);
        _movesUsed++;
        _matchingSolutions = nextSolutions;

        if (_matchingSolutions.All(s => s.Count == expectedPly + 1))
        {
            Complete(now, "puzzle_solved", player.PlayerId, false);
            return new MiniGameCommandResult(true, MiniGameErrorCode.None, null, MatchId, player.LastCommandSeq, Revision, null, Completion);
        }

        var opponent = ChessBoard.Opponent(_puzzle.PlayerColor);
        var reply = _matchingSolutions
            .Select(s => s.Count > expectedPly + 1 ? s[expectedPly + 1] : (ChessMove?)null)
            .FirstOrDefault(m => m.HasValue);

        if (reply.HasValue)
        {
            if (!_board.ValidateMove(reply.Value, opponent, out var replyError))
            {
                throw new InvalidOperationException($"Puzzle {_puzzle.Id} has an illegal scripted reply {reply.Value}: {replyError}");
            }

            ApplyPly(reply.Value, opponent);
            _matchingSolutions = _matchingSolutions
                .Where(s => s.Count > expectedPly + 1 && s[expectedPly + 1] == reply.Value)
                .ToList();
        }

        Touch();
        return new MiniGameCommandResult(true, MiniGameErrorCode.None, null, MatchId, player.LastCommandSeq, Revision, null, null);
    }

    private void ApplyPly(ChessMove move, ChessColor color)
    {
        _board.ApplyMove(move);
        _history.Add(new WizardChessHistoryEntryDto(
            ChessMove.SquareName(move.FromFile, move.FromRank),
            ChessMove.SquareName(move.ToFile, move.ToRank),
            color == ChessColor.White ? "white" : "black",
            move.ToString()));
    }

    private static bool TryParseMove(JsonElement root, out ChessMove move)
    {
        if (MiniGameJson.TryGetString(root, "uci", out var uci) && ChessMove.TryParse(uci, out move))
        {
            return true;
        }

        if (MiniGameJson.TryGetString(root, "from", out var from)
            && MiniGameJson.TryGetString(root, "to", out var to)
            && ChessMove.TryParseSquare(from!.AsSpan(), out var fromFile, out var fromRank)
            && ChessMove.TryParseSquare(to!.AsSpan(), out var toFile, out var toRank))
        {
            ChessPieceType? promotion = null;
            if (MiniGameJson.TryGetString(root, "promotion", out var promo))
            {
                promotion = promo!.ToLowerInvariant() switch
                {
                    "q" or "queen" => ChessPieceType.Queen,
                    "r" or "rook" => ChessPieceType.Rook,
                    "b" or "bishop" => ChessPieceType.Bishop,
                    "n" or "knight" => ChessPieceType.Knight,
                    _ => null,
                };
                if (promotion is null)
                {
                    move = default;
                    return false;
                }
            }

            move = new ChessMove(fromFile, fromRank, toFile, toRank, promotion);
            return true;
        }

        move = default;
        return false;
    }

    protected override void AdvanceActive(double elapsedSeconds, DateTimeOffset now)
    {
        if (_remainingWhenPaused.HasValue)
        {
            if (_disconnectedAtUtc.HasValue
                && now - _disconnectedAtUtc.Value >= TimeSpan.FromSeconds(Options.WizardChessRules.DisconnectAbandonSeconds))
            {
                Complete(now, "disconnect_abandoned", null, false);
            }

            return;
        }

        if (_deadlineUtc.HasValue && now >= _deadlineUtc.Value)
        {
            Complete(_deadlineUtc.Value, "puzzle_timeout", null, false);
        }
    }

    public override void OnPlayerDisconnected(MatchPlayer player, DateTimeOffset now)
    {
        if (Phase != MiniGamePhase.Active || _remainingWhenPaused.HasValue)
        {
            return;
        }

        _remainingWhenPaused = _deadlineUtc!.Value - now;
        _disconnectedAtUtc = now;
        Touch();
    }

    public override void OnPlayerReconnected(MatchPlayer player, DateTimeOffset now)
    {
        if (Phase != MiniGamePhase.Active || !_remainingWhenPaused.HasValue)
        {
            return;
        }

        if (_disconnectedAtUtc.HasValue
            && now - _disconnectedAtUtc.Value >= TimeSpan.FromSeconds(Options.WizardChessRules.DisconnectAbandonSeconds))
        {
            Complete(now, "disconnect_abandoned", null, false);
            return;
        }

        _deadlineUtc = now + _remainingWhenPaused.Value;
        _remainingWhenPaused = null;
        _disconnectedAtUtc = null;
        Touch();
    }

    protected override MiniGameTurnDto BuildTurnDto(DateTimeOffset now)
    {
        var activeId = GetActivePlayerId();
        return new MiniGameTurnDto(
            activeId,
            _movesUsed + 1,
            _deadlineUtc.HasValue ? MiniGameJson.ToUnixMs(_deadlineUtc.Value) : null,
            GetRemainingMs(now));
    }

    private long? GetRemainingMs(DateTimeOffset now)
    {
        if (_remainingWhenPaused.HasValue)
        {
            return Math.Max(0, MiniGameJson.ToUnixMs(_remainingWhenPaused.Value));
        }

        return _deadlineUtc.HasValue ? Math.Max(0, MiniGameJson.ToUnixMs(_deadlineUtc.Value - now)) : null;
    }

    protected override object BuildBoardDto(string? viewerPlayerId, DateTimeOffset now)
    {
        var status = Phase switch
        {
            MiniGamePhase.WaitingForPlayers => "waiting",
            MiniGamePhase.Finished or MiniGamePhase.Cancelled => Completion?.Reason ?? "finished",
            _ when _remainingWhenPaused.HasValue => "paused",
            _ => "awaiting_move",
        };

        return new WizardChessBoardDto(
            _puzzle.Id,
            _puzzle.Title,
            _puzzle.Description,
            _puzzle.PlayerColor == ChessColor.White ? "white" : "black",
            _puzzle.PlayerColor == ChessColor.White ? "white" : "black",
            _puzzle.MaxPlayerMoves,
            _movesUsed,
            _wrongAttempts,
            Options.WizardChessRules.MaxWrongAttempts,
            _deadlineUtc.HasValue ? MiniGameJson.ToUnixMs(_deadlineUtc.Value) : null,
            GetRemainingMs(now),
            _remainingWhenPaused.HasValue,
            _board.Pieces.OrderBy(p => p.Id, StringComparer.Ordinal).Select(p => new WizardChessPieceDto(
                p.Id,
                p.Type.ToString().ToLowerInvariant(),
                p.Color == ChessColor.White ? "white" : "black",
                ChessMove.SquareName(p.File, p.Rank))).ToArray(),
            _history.ToArray(),
            _board.IsInCheck(ChessBoard.Opponent(_puzzle.PlayerColor)),
            status);
    }

    private MiniGameCommandResult Reject(MiniGameErrorCode code, string message, MatchPlayer player) =>
        MiniGameCommandResult.Reject(code, message, MatchId, player.LastCommandSeq, Revision);
}
