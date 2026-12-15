namespace Hogsmeade.Server.Modules.MiniGames.Games.ExplodingSnap;

public sealed record ExplodingSnapBoardDto(
    int DeckSize,
    int PairsTotal,
    int PairsMatched,
    bool VsNpc,
    long? EndsAtMs,
    long? OverallRemainingMs,
    IReadOnlyList<ExplodingSnapCardDto> Cards,
    IReadOnlyList<string> FlippedIds,
    long? ResolveAtMs);

public sealed record ExplodingSnapCardDto(
    string Id,
    int Index,
    string State,
    string? Face = null,
    string? MatchedBy = null);
