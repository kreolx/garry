using Hogsmeade.Contracts.Protocol;

namespace Hogsmeade.Server.Modules.MiniGames;

public enum MiniGameParticipantKind
{
    Human,
    Npc,
}

public enum MiniGameErrorCode
{
    None = 0,
    FeatureDisabled,
    InvalidGameKind,
    InvalidRequest,
    AlreadyInMatch,
    MatchNotFound,
    MatchFull,
    NotParticipant,
    MatchNotActive,
    MatchAlreadyFinished,
    RematchNotAvailable,
    DuplicateOrOutOfOrderSeq,
    InvalidJson,
    UnknownCommand,
    OutOfTurn,
    InvalidAction,
}

public sealed record MiniGameJoinRequest(
    string? TableId = null,
    string? IdempotencyKey = null,
    string? DisplayName = null,
    bool VsNpc = false,
    int? DeckSize = null,
    string? PuzzleId = null,
    ulong? Seed = null,
    string? EntrySpendKey = null,
    long EntryFeeGalleons = 0);

public sealed record MiniGameEntryTerms(
    MiniGameKind GameKind,
    long EntryFeeGalleons,
    bool IsRematch,
    bool Waived,
    string? IdempotencyKey);

public sealed record MiniGameStateSnapshot(
    string MatchId,
    MiniGameKind GameKind,
    ulong StateSeq,
    long ServerTick,
    string StateJson,
    IReadOnlyList<string> PlayerIds,
    bool Personalized,
    string? ActivePlayerId);

public sealed record MiniGameJoinResult(
    bool Success,
    MiniGameErrorCode ErrorCode,
    string? Message,
    MiniGameEntryTerms? Entry,
    MiniGameStateSnapshot? State)
{
    public static MiniGameJoinResult Fail(MiniGameErrorCode code, string message) =>
        new(false, code, message, null, null);
}

public sealed record MiniGameCommandResult(
    bool Accepted,
    MiniGameErrorCode ErrorCode,
    string? Message,
    string MatchId,
    ulong CommandSeq,
    ulong StateSeq,
    MiniGameStateSnapshot? State,
    MiniGameCompletion? Completion)
{
    public static MiniGameCommandResult Reject(
        MiniGameErrorCode code,
        string message,
        string matchId,
        ulong commandSeq,
        ulong stateSeq) =>
        new(false, code, message, matchId, commandSeq, stateSeq, null, null);
}

public sealed record MiniGameRewardGrant(string PlayerId, long Tickets, string RewardKind);

public sealed record MiniGameEntryRefund(string PlayerId, string SpendKey, long AmountGalleons);

public sealed record MiniGameCompletion(
    string MatchId,
    MiniGameKind GameKind,
    string Reason,
    string? WinnerPlayerId,
    bool IsDraw,
    IReadOnlyDictionary<string, int> Scores,
    bool IsRematch,
    string RewardIdempotencyKey,
    IReadOnlyList<MiniGameRewardGrant> Rewards,
    string ResultJson,
    DateTimeOffset CompletedAtUtc,
    long DurationMs,
    IReadOnlyList<MiniGameEntryRefund>? EntryRefunds = null);
