using System.Text.Json;
using Hogsmeade.Server.Modules.MiniGames;
using Hogsmeade.Server.Modules.MiniGames.Games.WizardChess;
using Xunit;

namespace Hogsmeade.Tests.MiniGames;

public sealed class WizardChessTests
{
    [Fact]
    public void Catalog_HasAtLeastThreePuzzles_WithMoveLimitsBetween1And3()
    {
        Assert.True(WizardChessPuzzles.All.Count >= 3);
        Assert.Contains(WizardChessPuzzles.All, p => p.MaxPlayerMoves == 1);
        Assert.Contains(WizardChessPuzzles.All, p => p.MaxPlayerMoves == 2);
        Assert.Contains(WizardChessPuzzles.All, p => p.MaxPlayerMoves == 3);
    }

    [Fact]
    public void PuzzleSelection_IsDeterministicBySeedAndPlayer()
    {
        var a1 = WizardChessPuzzles.SelectDeterministic(77, "alice");
        var a2 = WizardChessPuzzles.SelectDeterministic(77, "alice");
        Assert.Equal(a1.Id, a2.Id);

        var seen = new HashSet<string>();
        for (ulong seed = 0; seed < 40; seed++)
        {
            seen.Add(WizardChessPuzzles.SelectDeterministic(seed, "alice").Id);
        }

        Assert.True(seen.Count >= 3);
    }

    [Fact]
    public void AllPuzzles_HaveLegalScriptedReplies_AndEndInCheckmate()
    {
        foreach (var puzzle in WizardChessPuzzles.All)
        {
            foreach (var solution in puzzle.Solutions)
            {
                var board = new ChessBoard(puzzle.InitialPieces);
                Assert.False(board.IsInCheck(puzzle.PlayerColor), $"{puzzle.Id} starts with player in check.");

                for (var ply = 0; ply < solution.Count; ply++)
                {
                    var color = ply % 2 == 0 ? puzzle.PlayerColor : ChessBoard.Opponent(puzzle.PlayerColor);
                    var move = solution[ply];
                    Assert.True(board.ValidateMove(move, color, out var error), $"{puzzle.Id} ply {ply} ({move}): {error}");
                    board.ApplyMove(move);
                }

                Assert.True(board.IsCheckmate(ChessBoard.Opponent(puzzle.PlayerColor)), $"{puzzle.Id} solution {solution.Count} does not end in checkmate.");
            }
        }
    }

    [Fact]
    public void ChessBoard_EnforcesPieceGeometryAndPathBlocking()
    {
        var board = new ChessBoard(
        [
            new ChessPiece("wK", ChessPieceType.King, ChessColor.White, 4, 0),
            new ChessPiece("bK", ChessPieceType.King, ChessColor.Black, 4, 7),
            new ChessPiece("wR", ChessPieceType.Rook, ChessColor.White, 0, 0),
            new ChessPiece("wB", ChessPieceType.Bishop, ChessColor.White, 2, 0),
            new ChessPiece("wN", ChessPieceType.Knight, ChessColor.White, 6, 0),
            new ChessPiece("wQ", ChessPieceType.Queen, ChessColor.White, 3, 0),
            new ChessPiece("wPe3", ChessPieceType.Pawn, ChessColor.White, 4, 2),
            new ChessPiece("bP", ChessPieceType.Pawn, ChessColor.Black, 5, 2),
        ]);

        // Rook: straight legal, diagonal illegal, blocked by own bishop on c1 when going right
        Assert.True(board.ValidateMove(Move("a1a5"), ChessColor.White, out _));
        Assert.False(board.ValidateMove(Move("a1b2"), ChessColor.White, out _));
        Assert.False(board.ValidateMove(Move("a1h1"), ChessColor.White, out _));

        // Bishop: diagonal legal, straight illegal, blocked by own pawn on e3 when going g5
        Assert.True(board.ValidateMove(Move("c1a3"), ChessColor.White, out _));
        Assert.False(board.ValidateMove(Move("c1c4"), ChessColor.White, out _));
        Assert.False(board.ValidateMove(Move("c1g5"), ChessColor.White, out _));

        // Knight: jumps over pieces, wrong L-shape rejected
        Assert.True(board.ValidateMove(Move("g1f3"), ChessColor.White, out _));
        Assert.True(board.ValidateMove(Move("g1h3"), ChessColor.White, out _));
        Assert.False(board.ValidateMove(Move("g1g3"), ChessColor.White, out _));

        // Queen: blocked by pawn on f3 when moving d1-h5
        Assert.False(board.ValidateMove(Move("d1h5"), ChessColor.White, out _));
        Assert.True(board.ValidateMove(Move("d1d4"), ChessColor.White, out _));

        // King: one step to empty square legal, two steps illegal, blocked by own queen on d1
        Assert.True(board.ValidateMove(Move("e1f1"), ChessColor.White, out _));
        Assert.False(board.ValidateMove(Move("e1d1"), ChessColor.White, out _));
        Assert.False(board.ValidateMove(Move("e1e3"), ChessColor.White, out _));
    }

    [Fact]
    public void ChessBoard_EnforcesPawnRulesAndPromotion()
    {
        var board = new ChessBoard(
        [
            new ChessPiece("wK", ChessPieceType.King, ChessColor.White, 0, 0),
            new ChessPiece("bK", ChessPieceType.King, ChessColor.Black, 7, 7),
            new ChessPiece("wP", ChessPieceType.Pawn, ChessColor.White, 4, 1),
            new ChessPiece("wBlocked", ChessPieceType.Pawn, ChessColor.White, 2, 1),
            new ChessPiece("bBlocker", ChessPieceType.Pawn, ChessColor.Black, 2, 2),
            new ChessPiece("wPromo", ChessPieceType.Pawn, ChessColor.White, 6, 6),
            new ChessPiece("bCapture", ChessPieceType.Pawn, ChessColor.Black, 3, 2),
        ]);

        Assert.True(board.ValidateMove(Move("e2e3"), ChessColor.White, out _));
        Assert.True(board.ValidateMove(Move("e2e4"), ChessColor.White, out _));
        Assert.True(board.ValidateMove(Move("e2d3"), ChessColor.White, out _));
        Assert.False(board.ValidateMove(Move("e2f3"), ChessColor.White, out _));
        Assert.False(board.ValidateMove(Move("c2c4"), ChessColor.White, out _));
        Assert.False(board.ValidateMove(Move("e2e3q"), ChessColor.White, out _));

        Assert.True(board.ValidateMove(Move("g7g8q"), ChessColor.White, out _));
        board.ApplyMove(Move("g7g8r"));
        Assert.Equal(ChessPieceType.Rook, board.GetPieceAt(6, 7)!.Type);

        Assert.False(ChessMove.TryParse("g7g8k", out _));
        Assert.False(board.ValidateMove(new ChessMove(6, 6, 6, 7, ChessPieceType.King), ChessColor.White, out _));
    }

    [Fact]
    public void ChessBoard_RejectsMovesThatLeaveOwnKingInCheck()
    {
        var board = new ChessBoard(
        [
            new ChessPiece("wK", ChessPieceType.King, ChessColor.White, 4, 0),
            new ChessPiece("wPinned", ChessPieceType.Rook, ChessColor.White, 4, 1),
            new ChessPiece("bR1", ChessPieceType.Rook, ChessColor.Black, 4, 7),
            new ChessPiece("bR2", ChessPieceType.Rook, ChessColor.Black, 5, 7),
            new ChessPiece("bK", ChessPieceType.King, ChessColor.Black, 0, 7),
        ]);

        Assert.False(board.ValidateMove(Move("e2d2"), ChessColor.White, out var pinnedError));
        Assert.Contains("check", pinnedError, StringComparison.OrdinalIgnoreCase);
        Assert.False(board.ValidateMove(Move("e1f1"), ChessColor.White, out _));
        Assert.True(board.ValidateMove(Move("e2e8"), ChessColor.White, out _));
    }

    [Theory]
    [InlineData("{\"type\":\"move\",\"from\":\"z9\",\"to\":\"d8\"}")]
    [InlineData("{\"type\":\"move\",\"from\":\"d1\"}")]
    [InlineData("{\"type\":\"move\",\"uci\":\"bad\"}")]
    [InlineData("{\"type\":\"move\",\"from\":\"d1\",\"to\":\"h5\",\"promotion\":\"king\"}")]
    public void Command_RejectsMalformedMovePayloads(string json)
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinChess(puzzleId: "back-rank-mate");
        var result = h.Manager.Command("alice", join.State!.MatchId, 1, json);

        Assert.False(result.Accepted);
        Assert.Equal(MiniGameErrorCode.InvalidAction, result.ErrorCode);
    }

    [Fact]
    public void Command_RejectsEmptySource_OpponentPiece_AndFriendlyDestination()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinChess(puzzleId: "back-rank-mate");
        var matchId = join.State!.MatchId;

        Assert.Equal(MiniGameErrorCode.InvalidAction, h.Manager.Command("alice", matchId, 1, "{\"type\":\"move\",\"uci\":\"d2d4\"}").ErrorCode);
        Assert.Equal(MiniGameErrorCode.InvalidAction, h.Manager.Command("alice", matchId, 2, "{\"type\":\"move\",\"uci\":\"g8f8\"}").ErrorCode);
        Assert.Equal(MiniGameErrorCode.InvalidAction, h.Manager.Command("alice", matchId, 3, "{\"type\":\"move\",\"uci\":\"g1f2\"}").ErrorCode);
    }

    [Fact]
    public void WrongSolutionMove_DoesNotAdvanceBoardOrSolution()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinChess(puzzleId: "scholars-mate-finish");
        var matchId = join.State!.MatchId;

        // Legal chess move, but not part of the puzzle solution.
        var wrong = h.Manager.Command("alice", matchId, 1, "{\"type\":\"move\",\"uci\":\"e4e5\"}");
        Assert.False(wrong.Accepted);
        Assert.Equal(MiniGameErrorCode.InvalidAction, wrong.ErrorCode);

        using var doc = MiniGameTestHarness.ParseState(h.Manager.GetPersonalizedState("alice", matchId)!);
        var board = doc.RootElement.GetProperty("board");
        Assert.Equal(0, board.GetProperty("movesUsed").GetInt32());
        Assert.Equal(1, board.GetProperty("wrongAttempts").GetInt32());
        Assert.Equal(0, board.GetProperty("history").GetArrayLength());
        Assert.Equal("active", doc.RootElement.GetProperty("phase").GetString());

        // Correct move still works with the next sequence number.
        var right = h.Manager.Command("alice", matchId, 2, "{\"type\":\"move\",\"uci\":\"d1h5\"}");
        Assert.True(right.Accepted, right.Message);
    }

    [Fact]
    public void WrongAttemptsLimit_FailsPuzzle()
    {
        var options = new MiniGamesOptions();
        options.WizardChessRules.MaxWrongAttempts = 2;
        var h = new MiniGameTestHarness(options);
        var join = h.JoinChess(puzzleId: "back-rank-mate");
        var matchId = join.State!.MatchId;

        Assert.False(h.Manager.Command("alice", matchId, 1, "{\"type\":\"move\",\"uci\":\"f2f3\"}").Accepted);
        var second = h.Manager.Command("alice", matchId, 2, "{\"type\":\"move\",\"uci\":\"g2g3\"}");
        Assert.False(second.Accepted);
        Assert.NotNull(second.Completion);
        Assert.Equal("wrong_move_limit", h.Manager.GetMatchResult(matchId)!.Reason);
        Assert.Empty(h.Manager.GetMatchResult(matchId)!.Rewards);
    }

    [Theory]
    [InlineData("back-rank-mate")]
    [InlineData("scholars-mate-finish")]
    [InlineData("fools-mate-trap")]
    [InlineData("knight-deflection")]
    public void CorrectSequence_WinsPuzzle_WithScriptedRepliesAndReward(string puzzleId)
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinChess(puzzleId: puzzleId);
        var matchId = join.State!.MatchId;
        var puzzle = WizardChessPuzzles.FindById(puzzleId)!;
        var solution = puzzle.Solutions[0];
        var playerMoves = solution.Where((_, idx) => idx % 2 == 0).ToArray();

        for (var i = 0; i < playerMoves.Length; i++)
        {
            var move = playerMoves[i];
            var result = h.Manager.Command("alice", matchId, (ulong)(i + 1), $"{{\"type\":\"move\",\"uci\":\"{move}\"}}");
            Assert.True(result.Accepted, result.Message);
            if (i < playerMoves.Length - 1)
            {
                using var doc = MiniGameTestHarness.ParseState(result.State!);
                Assert.Equal(i + 1, doc.RootElement.GetProperty("board").GetProperty("movesUsed").GetInt32());
                Assert.Equal((i + 1) * 2, doc.RootElement.GetProperty("board").GetProperty("history").GetArrayLength());
            }
        }

        var completion = h.Manager.GetMatchResult(matchId);
        Assert.NotNull(completion);
        Assert.Equal("puzzle_solved", completion!.Reason);
        Assert.Equal("alice", completion.WinnerPlayerId);
        Assert.Equal(2, Assert.Single(completion.Rewards).Tickets);
    }

    [Fact]
    public void TimerExpiry_FailsPuzzle()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinChess(puzzleId: "back-rank-mate");
        var matchId = join.State!.MatchId;

        h.Clock.AdvanceSeconds(44.9);
        h.Manager.Tick();
        Assert.Equal("active", MiniGameTestHarness.ReadPhase(h.Manager.GetPersonalizedState("alice", matchId)!));

        h.Clock.AdvanceSeconds(0.2);
        h.Manager.Tick();
        var completion = h.Manager.GetMatchResult(matchId);
        Assert.NotNull(completion);
        Assert.Equal("puzzle_timeout", completion!.Reason);
        Assert.Null(completion.WinnerPlayerId);
    }

    [Fact]
    public void Disconnect_PausesTimer_ReconnectResumesWithRemainingTime()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinChess(puzzleId: "fools-mate-trap");
        var matchId = join.State!.MatchId;

        h.Clock.AdvanceSeconds(20);
        h.Manager.Disconnect("alice");
        h.Clock.AdvanceSeconds(120);
        h.Manager.Tick();

        var paused = h.Manager.GetPersonalizedState("alice", matchId)!;
        Assert.Equal("active", MiniGameTestHarness.ReadPhase(paused));
        using (var doc = MiniGameTestHarness.ParseState(paused))
        {
            var board = doc.RootElement.GetProperty("board");
            Assert.True(board.GetProperty("paused").GetBoolean());
            Assert.Equal(70_000, board.GetProperty("remainingMs").GetInt64());
        }

        h.Manager.Reconnect("alice");
        h.Clock.AdvanceSeconds(69.9);
        h.Manager.Tick();
        Assert.Equal("active", MiniGameTestHarness.ReadPhase(h.Manager.GetPersonalizedState("alice", matchId)!));

        h.Clock.AdvanceSeconds(0.2);
        h.Manager.Tick();
        Assert.Equal("puzzle_timeout", h.Manager.GetMatchResult(matchId)!.Reason);
    }

    [Fact]
    public void DisconnectTooLong_AbandonsPuzzle()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinChess(puzzleId: "back-rank-mate");
        var matchId = join.State!.MatchId;

        h.Manager.Disconnect("alice");
        h.Clock.AdvanceSeconds(301);
        h.Manager.Tick();

        Assert.Equal("disconnect_abandoned", h.Manager.GetMatchResult(matchId)!.Reason);
    }

    [Fact]
    public void Rematch_CreatesFreshPuzzleWithoutEntryFee()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinChess(puzzleId: "back-rank-mate");
        var oldMatchId = join.State!.MatchId;
        Assert.True(h.Manager.Command("alice", oldMatchId, 1, "{\"type\":\"move\",\"uci\":\"d1d8\"}").Accepted);

        var rematch = h.Manager.Rematch("alice", oldMatchId);
        Assert.True(rematch.Success);
        Assert.True(rematch.Entry!.IsRematch);
        Assert.True(rematch.Entry.Waived);
        Assert.Equal(0, rematch.Entry.EntryFeeGalleons);

        using var doc = MiniGameTestHarness.ParseState(rematch.State!);
        Assert.Equal("active", doc.RootElement.GetProperty("phase").GetString());
        Assert.Equal(0, doc.RootElement.GetProperty("board").GetProperty("movesUsed").GetInt32());
        Assert.Equal(0, doc.RootElement.GetProperty("board").GetProperty("history").GetArrayLength());
    }

    private static ChessMove Move(string uci)
    {
        Assert.True(ChessMove.TryParse(uci, out var move));
        return move;
    }
}
