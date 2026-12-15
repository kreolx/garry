using Hogsmeade.Contracts.Protocol;

namespace Hogsmeade.Server.Modules.MiniGames;

public enum MiniGamePhase
{
    WaitingForPlayers,
    Active,
    Finished,
    Cancelled,
}

public sealed class MatchPlayer
{
    public required string PlayerId { get; init; }

    public required string DisplayName { get; set; }

    public MiniGameParticipantKind Kind { get; init; }

    public bool IsConnected { get; set; } = true;

    public DateTimeOffset? DisconnectedAtUtc { get; set; }

    public int Score { get; set; }

    public ulong LastCommandSeq { get; set; }

    public int TurnTimeouts { get; set; }

    public string? EntrySpendKey { get; set; }

    public long EntryFeeGalleons { get; set; }
}

public abstract class MiniGameMatch
{
    protected const double MaxCatchUpSeconds = 1.0;

    protected readonly MiniGamesOptions Options;
    protected readonly List<MatchPlayer> Players = [];
    private ulong _revision;
    private ulong _stateVersion;

    protected MiniGameMatch(
        string matchId,
        MiniGameKind gameKind,
        ulong seed,
        bool isRematch,
        string? previousMatchId,
        DateTimeOffset createdAtUtc,
        MiniGamesOptions options)
    {
        MatchId = matchId;
        GameKind = gameKind;
        Seed = seed;
        IsRematch = isRematch;
        PreviousMatchId = previousMatchId;
        CreatedAtUtc = createdAtUtc;
        LastUpdateUtc = createdAtUtc;
        Options = options;
    }

    public string MatchId { get; }

    public MiniGameKind GameKind { get; }

    public ulong Seed { get; }

    public bool IsRematch { get; }

    public string? PreviousMatchId { get; }

    public string? RematchMatchId { get; set; }

    public string? RematchOfferedByPlayerId { get; set; }

    public DateTimeOffset? RematchOfferExpiresAtUtc { get; set; }

    public IReadOnlyList<string> PreviousMatchHumanPlayerIds { get; set; } = [];

    public bool IsRematchOfferPending => IsRematch && Phase == MiniGamePhase.WaitingForPlayers && MinHumanPlayers > 1;

    public DateTimeOffset CreatedAtUtc { get; }

    public DateTimeOffset LastUpdateUtc { get; protected set; }

    public DateTimeOffset? StartedAtUtc { get; protected set; }

    public DateTimeOffset? FinishedAtUtc { get; protected set; }

    public MiniGamePhase Phase { get; protected set; } = MiniGamePhase.WaitingForPlayers;

    public MiniGameCompletion? Completion { get; protected set; }

    public bool CompletionPublished { get; set; }

    public string? TableId { get; set; }

    public virtual bool IsVsNpc => false;

    public virtual int? DeckSize => null;

    public virtual string? PuzzleId => null;

    public object Gate { get; } = new();

    public ulong Revision => _revision;

    public ulong StateVersion => _stateVersion;

    public void MarkStateChanged() => _stateVersion++;

    public string GameKey => GameKind switch
    {
        MiniGameKind.Gobstones => "gobstones",
        MiniGameKind.ExplodingSnap => "explodingSnap",
        MiniGameKind.WizardChess => "wizardChess",
        _ => "unknown",
    };

    public bool IsParticipant(string playerId) => Players.Any(p => p.PlayerId == playerId);

    public bool HasHumanPlayer(string playerId) =>
        Players.Any(p => p.PlayerId == playerId && p.Kind == MiniGameParticipantKind.Human);

    public IReadOnlyList<MatchPlayer> PlayerSlots => Players;

    public IReadOnlyList<string> HumanPlayerIds =>
        Players.Where(p => p.Kind == MiniGameParticipantKind.Human).Select(p => p.PlayerId).ToArray();

    public IReadOnlyList<string> AllPlayerIds => Players.Select(p => p.PlayerId).ToArray();

    public abstract int MinHumanPlayers { get; }

    public abstract int MaxHumanPlayers { get; }

    public abstract bool SupportsMatchmaking { get; }

    public virtual bool CanAcceptPlayer(MatchPlayer player) =>
        Phase == MiniGamePhase.WaitingForPlayers
        && Players.Count(p => p.Kind == MiniGameParticipantKind.Human) < MaxHumanPlayers
        && !IsParticipant(player.PlayerId)
        && (!IsRematch || PreviousMatchHumanPlayerIds.Contains(player.PlayerId, StringComparer.Ordinal));

    public virtual void AddPlayer(MatchPlayer player, DateTimeOffset now)
    {
        Players.Add(player);
        Touch();
        MarkStateChanged();
        if (Players.Count(p => p.Kind == MiniGameParticipantKind.Human) >= MinHumanPlayers)
        {
            Start(now);
        }
    }

    protected virtual void Start(DateTimeOffset now)
    {
        Phase = MiniGamePhase.Active;
        StartedAtUtc = now;
        LastUpdateUtc = now;
        Touch();
        MarkStateChanged();
    }

    public void Touch() => _revision++;

    public bool TryRegisterCommandSequence(string playerId, ulong commandSeq, out MiniGameErrorCode error)
    {
        var player = Players.FirstOrDefault(p => p.PlayerId == playerId);
        if (player is null || player.Kind != MiniGameParticipantKind.Human)
        {
            error = MiniGameErrorCode.NotParticipant;
            return false;
        }

        if (commandSeq == 0 || commandSeq <= player.LastCommandSeq)
        {
            error = MiniGameErrorCode.DuplicateOrOutOfOrderSeq;
            return false;
        }

        player.LastCommandSeq = commandSeq;
        error = MiniGameErrorCode.None;
        return true;
    }

    public MatchPlayer? FindPlayer(string playerId) => Players.FirstOrDefault(p => p.PlayerId == playerId);

    public bool IsPlayersTurn(string playerId) => Phase == MiniGamePhase.Active && GetActivePlayerId() == playerId;

    public void EnsureAdvanced(DateTimeOffset now)
    {
        if (Phase == MiniGamePhase.WaitingForPlayers)
        {
            LastUpdateUtc = now;
            if (IsRematchOfferPending && RematchOfferExpiresAtUtc.HasValue && now >= RematchOfferExpiresAtUtc.Value)
            {
                Cancel(now, "rematch_expired");
            }

            return;
        }

        if (Phase != MiniGamePhase.Active)
        {
            LastUpdateUtc = now;
            return;
        }

        var elapsed = (now - LastUpdateUtc).TotalSeconds;
        if (elapsed > 0)
        {
            LastUpdateUtc = now;
            AdvanceActive(Math.Min(elapsed, MaxCatchUpSeconds), now);
            Touch();
        }
    }

    public bool Cancel(DateTimeOffset now, string reason)
    {
        if (Phase != MiniGamePhase.WaitingForPlayers)
        {
            return false;
        }

        Phase = MiniGamePhase.Cancelled;
        FinishedAtUtc = now;
        LastUpdateUtc = now;

        var scores = Players.ToDictionary(p => p.PlayerId, p => p.Score, StringComparer.Ordinal);
        var refunds = Players
            .Where(p => p.Kind == MiniGameParticipantKind.Human && p.EntryFeeGalleons > 0 && !string.IsNullOrEmpty(p.EntrySpendKey))
            .Select(p => new MiniGameEntryRefund(p.PlayerId, p.EntrySpendKey!, p.EntryFeeGalleons))
            .ToArray();
        var rewardKey = $"minigame:{MatchId}:reward";
        var started = StartedAtUtc ?? CreatedAtUtc;
        var resultDto = new MiniGameResultDto(
            reason,
            null,
            false,
            scores,
            Math.Max(0, MiniGameJson.ToUnixMs(now - started)),
            MiniGameJson.ToUnixMs(now),
            IsRematch,
            rewardKey,
            []);

        Completion = new MiniGameCompletion(
            MatchId,
            GameKind,
            reason,
            null,
            false,
            scores,
            IsRematch,
            rewardKey,
            [],
            MiniGameJson.Serialize(resultDto),
            now,
            Math.Max(0, MiniGameJson.ToUnixMs(now - started)),
            refunds.Length > 0 ? refunds : null);
        Touch();
        MarkStateChanged();
        return true;
    }

    public abstract string? GetActivePlayerId();

    protected abstract void AdvanceActive(double elapsedSeconds, DateTimeOffset now);

    public abstract MiniGameCommandResult ExecuteAction(MatchPlayer player, System.Text.Json.JsonElement root, DateTimeOffset now);

    public abstract void OnPlayerDisconnected(MatchPlayer player, DateTimeOffset now);

    public abstract void OnPlayerReconnected(MatchPlayer player, DateTimeOffset now);

    protected abstract object BuildBoardDto(string? viewerPlayerId, DateTimeOffset now);

    public virtual bool CanRematch(string playerId) =>
        Phase == MiniGamePhase.Finished && IsParticipant(playerId);

    protected void Complete(
        DateTimeOffset now,
        string reason,
        string? winnerPlayerId,
        bool isDraw,
        long chessWinTicketsOverride = -1)
    {
        if (Phase == MiniGamePhase.Finished)
        {
            return;
        }

        Phase = MiniGamePhase.Finished;
        FinishedAtUtc = now;
        LastUpdateUtc = now;

        var scores = Players.ToDictionary(p => p.PlayerId, p => p.Score, StringComparer.Ordinal);
        var rewards = new List<MiniGameRewardGrant>();
        foreach (var player in Players.Where(p => p.Kind == MiniGameParticipantKind.Human))
        {
            if (IsRematch)
            {
                continue;
            }

            long tickets;
            string rewardKind;
            if (GameKind == MiniGameKind.WizardChess)
            {
                var won = winnerPlayerId == player.PlayerId && !isDraw;
                tickets = won
                    ? (chessWinTicketsOverride >= 0 ? chessWinTicketsOverride : Options.Rewards.ChessWinTickets)
                    : Options.Rewards.ChessParticipationTickets;
                rewardKind = won ? "chess_win" : "chess_participant";
            }
            else if (!isDraw && winnerPlayerId == player.PlayerId)
            {
                tickets = Options.Rewards.WinnerTickets;
                rewardKind = "winner";
            }
            else
            {
                tickets = Options.Rewards.ParticipantTickets;
                rewardKind = isDraw ? "draw" : "participant";
            }

            if (tickets > 0)
            {
                rewards.Add(new MiniGameRewardGrant(player.PlayerId, tickets, rewardKind));
            }
        }

        var rewardKey = $"minigame:{MatchId}:reward";
        var started = StartedAtUtc ?? CreatedAtUtc;
        var resultDto = new MiniGameResultDto(
            reason,
            winnerPlayerId,
            isDraw,
            scores,
            Math.Max(0, MiniGameJson.ToUnixMs(now - started)),
            MiniGameJson.ToUnixMs(now),
            IsRematch,
            rewardKey,
            rewards.Select(r => new MiniGameRewardDto(r.PlayerId, r.Tickets, r.RewardKind)).ToArray());

        Completion = new MiniGameCompletion(
            MatchId,
            GameKind,
            reason,
            winnerPlayerId,
            isDraw,
            scores,
            IsRematch,
            rewardKey,
            rewards,
            MiniGameJson.Serialize(resultDto),
            now,
            Math.Max(0, MiniGameJson.ToUnixMs(now - started)));
        Touch();
        MarkStateChanged();
    }

    public MiniGameStateSnapshot BuildSnapshot(string? viewerPlayerId, long serverTick, DateTimeOffset now)
    {
        var personalized = viewerPlayerId is not null && IsParticipant(viewerPlayerId);
        var activePlayerId = Phase == MiniGamePhase.Active ? GetActivePlayerId() : null;
        var turn = BuildTurnDto(now);
        var dto = new MiniGameStateDto(
            1,
            GameKey,
            MatchId,
            Phase switch
            {
                MiniGamePhase.WaitingForPlayers => "waiting",
                MiniGamePhase.Active => "active",
                MiniGamePhase.Cancelled => "cancelled",
                _ => "finished",
            },
            personalized ? viewerPlayerId : null,
            viewerPlayerId is not null ? FindPlayer(viewerPlayerId)?.LastCommandSeq ?? 0UL : 0UL,
            MiniGameJson.ToUnixMs(now),
            Players.Select(p => new MiniGamePlayerDto(
                p.PlayerId,
                p.DisplayName,
                p.Kind == MiniGameParticipantKind.Npc ? "npc" : "human",
                p.Kind == MiniGameParticipantKind.Npc || p.IsConnected,
                p.Score)).ToArray(),
            turn,
            BuildBoardDto(personalized ? viewerPlayerId : null, now),
            Completion is null ? null : ToResultDto(Completion),
            IsRematch,
            RewardsEnabled: !IsRematch,
            IsRematchOfferPending && RematchOfferExpiresAtUtc.HasValue
                ? MiniGameJson.ToUnixMs(RematchOfferExpiresAtUtc.Value)
                : null);

        return new MiniGameStateSnapshot(
            MatchId,
            GameKind,
            StateVersion,
            serverTick,
            MiniGameJson.Serialize(dto),
            AllPlayerIds,
            personalized,
            activePlayerId);
    }

    protected virtual MiniGameTurnDto? BuildTurnDto(DateTimeOffset now) => null;

    private static MiniGameResultDto ToResultDto(MiniGameCompletion completion) => new(
        completion.Reason,
        completion.WinnerPlayerId,
        completion.IsDraw,
        completion.Scores,
        completion.DurationMs,
        MiniGameJson.ToUnixMs(completion.CompletedAtUtc),
        completion.IsRematch,
        completion.RewardIdempotencyKey,
        completion.Rewards.Select(r => new MiniGameRewardDto(r.PlayerId, r.Tickets, r.RewardKind)).ToArray());

    public MiniGameCompletion CompleteForfeit(DateTimeOffset now, string reason, string? winnerPlayerId, bool isDraw)
    {
        Complete(now, reason, winnerPlayerId, isDraw);
        return Completion!;
    }
}

public sealed record MiniGameStateDto(
    int V,
    string Game,
    string MatchId,
    string Phase,
    string? You,
    ulong LastSeq,
    long ServerTimeMs,
    IReadOnlyList<MiniGamePlayerDto> Players,
    MiniGameTurnDto? Turn,
    object Board,
    MiniGameResultDto? Result,
    bool IsRematch = false,
    bool RewardsEnabled = true,
    long? RematchOfferExpiresAtMs = null);

public sealed record MiniGamePlayerDto(
    string Id,
    string Name,
    string Kind,
    bool Connected,
    int Score);

public sealed record MiniGameTurnDto(
    string? PlayerId,
    int Number,
    long? DeadlineMs,
    long? RemainingMs);

public sealed record MiniGameResultDto(
    string Reason,
    string? WinnerId,
    bool IsDraw,
    IReadOnlyDictionary<string, int> Scores,
    long DurationMs,
    long CompletedAtMs,
    bool IsRematch,
    string RewardIdempotencyKey,
    IReadOnlyList<MiniGameRewardDto> Rewards);

public sealed record MiniGameRewardDto(string PlayerId, long Tickets, string Kind);
