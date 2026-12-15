using Hogsmeade.Server.Modules.MiniGames;
using Hogsmeade.Server.Modules.MiniGames.Games.WizardChess;
using Xunit;

namespace Hogsmeade.Tests.MiniGames;

public sealed class MiniGameLocalizationTests
{
    [Fact]
    public void PuzzleTitlesAndDescriptions_AreLocalizedRussian()
    {
        Assert.NotEmpty(WizardChessPuzzles.All);
        foreach (var puzzle in WizardChessPuzzles.All)
        {
            Assert.True(ContainsCyrillic(puzzle.Title), $"{puzzle.Id}: title is not localized: {puzzle.Title}");
            Assert.True(ContainsCyrillic(puzzle.Description), $"{puzzle.Id}: description is not localized: {puzzle.Description}");
        }
    }

    [Fact]
    public void ExplodingSnapNpc_DisplayName_IsLocalizedRussian()
    {
        var h = new MiniGameTestHarness();
        var join = h.JoinSnapSolo();
        Assert.True(join.Success, join.Message);

        using var doc = MiniGameTestHarness.ParseState(join.State!);
        var npc = doc.RootElement
            .GetProperty("players")
            .EnumerateArray()
            .Single(p => p.GetProperty("id").GetString() == "npc:snap");
        var displayName = npc.GetProperty("name").GetString()!;
        Assert.True(ContainsCyrillic(displayName), $"NPC display name is not localized: {displayName}");
    }

    [Fact]
    public void MatchRejectMessages_AreLocalizedRussian()
    {
        var h = new MiniGameTestHarness();

        var snap = h.JoinSnapSolo();
        var snapReject = h.Manager.Command("alice", snap.State!.MatchId, 1, "{\"type\":\"dance\"}");
        Assert.False(snapReject.Accepted);
        Assert.True(ContainsCyrillic(snapReject.Message!), $"Snap reject is not localized: {snapReject.Message}");

        var chess = h.JoinChess(playerId: "carol", puzzleId: "back-rank-mate");
        var chessReject = h.Manager.Command("carol", chess.State!.MatchId, 1, "{\"type\":\"shoot\"}");
        Assert.False(chessReject.Accepted);
        Assert.True(ContainsCyrillic(chessReject.Message!), $"Chess reject is not localized: {chessReject.Message}");

        var gobstones = h.JoinGobstones(p1: "dave", p2: "erin");
        var gobstonesReject = h.Manager.Command("dave", gobstones.State!.MatchId, 1, "{\"type\":\"flip\"}");
        Assert.False(gobstonesReject.Accepted);
        Assert.True(ContainsCyrillic(gobstonesReject.Message!), $"Gobstones reject is not localized: {gobstonesReject.Message}");
    }

    [Fact]
    public void ChessBoard_ValidationErrors_AreLocalizedRussian()
    {
        var board = new ChessBoard(
        [
            new ChessPiece("wK", ChessPieceType.King, ChessColor.White, 4, 0),
            new ChessPiece("bK", ChessPieceType.King, ChessColor.Black, 4, 7),
        ]);

        Assert.False(board.ValidateMove(new ChessMove(4, 0, 4, 0), ChessColor.White, out var sameSquare));
        Assert.True(ContainsCyrillic(sameSquare!), $"Validation error is not localized: {sameSquare}");

        Assert.False(board.ValidateMove(Move("e1e3"), ChessColor.White, out var geometry));
        Assert.True(ContainsCyrillic(geometry!), $"Validation error is not localized: {geometry}");
    }

    private static ChessMove Move(string uci) =>
        ChessMove.TryParse(uci, out var move) ? move : throw new InvalidOperationException($"Invalid UCI {uci}.");

    private static bool ContainsCyrillic(string text) => text.Any(c => c is >= 'А' and <= 'я' or 'Ё' or 'ё');
}
