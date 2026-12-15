using System.Collections.Concurrent;
using System.Security.Cryptography;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.MiniGames.Games.ExplodingSnap;
using Hogsmeade.Server.Modules.MiniGames.Games.Gobstones;
using Hogsmeade.Server.Modules.MiniGames.Games.WizardChess;
using Hogsmeade.Server.Modules.MiniGames.Time;

namespace Hogsmeade.Server.Modules.MiniGames;

public interface IMiniGameManager
{
    MiniGameJoinResult Join(string playerId, MiniGameKind gameKind, MiniGameJoinRequest? request = null);

    MiniGameCommandResult Command(string playerId, string matchId, ulong commandSeq, string commandJson);

    void Tick();

    MiniGameStateSnapshot? GetPersonalizedState(string playerId, string matchId);

    MiniGameStateSnapshot? GetPersonalizedStateIfChanged(string playerId, string matchId, ulong lastKnownStateSeq, bool force = false);

    MiniGameStateSnapshot? GetActiveMatch(string playerId);

    MiniGameStateSnapshot? Disconnect(string playerId, string? matchId = null);

    MiniGameStateSnapshot? CancelWaiting(string playerId, string? matchId = null);

    MiniGameStateSnapshot? Reconnect(string playerId, string? matchId = null);

    MiniGameJoinResult Rematch(string playerId, string matchId);

    IReadOnlyList<MiniGameCompletion> DrainCompletions();

    MiniGameCompletion? GetMatchResult(string matchId);
}

public sealed class MiniGameManager : IMiniGameManager
{
    private readonly MiniGamesOptions _options;
    private readonly IMiniGameClock _clock;
    private readonly Func<ulong> _seedFactory;
    private readonly ConcurrentDictionary<string, MiniGameMatch> _matches = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<MiniGameCompletion> _completions = new();

    // Leaf lock: protects only the lookup dictionaries below and never acquires a match Gate.
    private readonly object _registryGate = new();
    private readonly Dictionary<string, string> _activeMatchByPlayer = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _latestMatchByPlayer = new(StringComparer.Ordinal);
    private readonly Dictionary<JoinIdempotencyKey, string> _joinIdempotency = [];

    public MiniGameManager(MiniGamesOptions options, IMiniGameClock clock, Func<ulong>? seedFactory = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _seedFactory = seedFactory ?? GenerateSeed;
    }

    public MiniGameManager(Microsoft.Extensions.Options.IOptions<MiniGamesOptions> options, IMiniGameClock clock)
        : this(options.Value, clock)
    {
    }

    public MiniGameJoinResult Join(string playerId, MiniGameKind gameKind, MiniGameJoinRequest? request = null)
    {
        if (string.IsNullOrWhiteSpace(playerId))
        {
            return MiniGameJoinResult.Fail(MiniGameErrorCode.InvalidRequest, "Идентификатор игрока обязателен.");
        }

        if (gameKind is not (MiniGameKind.Gobstones or MiniGameKind.ExplodingSnap or MiniGameKind.WizardChess))
        {
            return MiniGameJoinResult.Fail(MiniGameErrorCode.InvalidGameKind, "Неподдерживаемый вид мини-игры.");
        }

        if (!_options.IsEnabled(gameKind))
        {
            return MiniGameJoinResult.Fail(MiniGameErrorCode.FeatureDisabled, $"{gameKind} сейчас отключена.");
        }

        request ??= new MiniGameJoinRequest();
        if (gameKind == MiniGameKind.ExplodingSnap && request.DeckSize.HasValue && request.DeckSize.Value is not (12 or 16))
        {
            return MiniGameJoinResult.Fail(MiniGameErrorCode.InvalidRequest, "В Exploding Snap размер колоды deckSize должен быть 12 или 16.");
        }

        WizardChessPuzzle? requestedPuzzle = null;
        if (gameKind == MiniGameKind.WizardChess && !string.IsNullOrWhiteSpace(request.PuzzleId))
        {
            requestedPuzzle = WizardChessPuzzles.FindById(request.PuzzleId);
            if (requestedPuzzle is null)
            {
                return MiniGameJoinResult.Fail(MiniGameErrorCode.InvalidRequest, $"Неизвестная шахматная задача '{request.PuzzleId}'.");
            }
        }

        var now = _clock.UtcNow;
        var serverTick = _clock.ServerTick;
        var displayName = string.IsNullOrWhiteSpace(request.DisplayName) ? playerId : request.DisplayName.Trim();

        if (!string.IsNullOrWhiteSpace(request.TableId)
            && _matches.TryGetValue(request.TableId, out var finishedCandidate)
            && finishedCandidate.GameKind == gameKind)
        {
            bool isFinishedParticipant;
            lock (finishedCandidate.Gate)
            {
                finishedCandidate.EnsureAdvanced(now);
                isFinishedParticipant = finishedCandidate.Phase == MiniGamePhase.Finished
                    && finishedCandidate.HasHumanPlayer(playerId);
            }

            if (isFinishedParticipant)
            {
                return Rematch(playerId, finishedCandidate.MatchId);
            }
        }

        JoinIdempotencyKey? joinKey = string.IsNullOrWhiteSpace(request.IdempotencyKey)
            ? null
            : new JoinIdempotencyKey(playerId, gameKind, request.IdempotencyKey);

        if (joinKey.HasValue)
        {
            string? existingId;
            lock (_registryGate)
            {
                existingId = _joinIdempotency.TryGetValue(joinKey.Value, out var id) ? id : null;
            }

            if (existingId is not null && _matches.TryGetValue(existingId, out var existingMatch))
            {
                lock (existingMatch.Gate)
                {
                    existingMatch.EnsureAdvanced(now);
                    PublishCompletionIfNeeded(existingMatch);
                    return new MiniGameJoinResult(
                        true,
                        MiniGameErrorCode.None,
                        null,
                        new MiniGameEntryTerms(gameKind, _options.For(gameKind).EntryFeeGalleons, existingMatch.IsRematch, existingMatch.IsRematch, request.IdempotencyKey),
                        existingMatch.BuildSnapshot(playerId, serverTick, now));
                }
            }
        }

        string? activeId;
        lock (_registryGate)
        {
            activeId = _activeMatchByPlayer.TryGetValue(playerId, out var id) ? id : null;
        }

        if (activeId is not null && _matches.TryGetValue(activeId, out var activeMatch))
        {
            var cancelledWaiting = false;
            lock (activeMatch.Gate)
            {
                activeMatch.EnsureAdvanced(now);
                if (activeMatch.Phase == MiniGamePhase.WaitingForPlayers
                    && activeMatch.GameKind != gameKind
                    && activeMatch.Cancel(now, "cancelled"))
                {
                    cancelledWaiting = true;
                }

                PublishCompletionIfNeeded(activeMatch);
                if (!cancelledWaiting && activeMatch.Phase is MiniGamePhase.WaitingForPlayers or MiniGamePhase.Active)
                {
                    if (activeMatch.GameKind != gameKind)
                    {
                        return MiniGameJoinResult.Fail(
                            MiniGameErrorCode.AlreadyInMatch,
                            $"Игрок уже участвует в активном матче {activeMatch.MatchId} ({activeMatch.GameKind}).");
                    }

                    if (joinKey.HasValue)
                    {
                        lock (_registryGate)
                        {
                            _joinIdempotency[joinKey.Value] = activeMatch.MatchId;
                        }
                    }

                    return new MiniGameJoinResult(
                        true,
                        MiniGameErrorCode.None,
                        "Вы уже в матче; возвращён текущий матч без повторного списания взноса.",
                        new MiniGameEntryTerms(gameKind, 0, activeMatch.IsRematch, true, request.IdempotencyKey),
                        activeMatch.BuildSnapshot(playerId, serverTick, now));
                }
            }

            CleanupIfTerminal(activeMatch);
        }

        var match = FindJoinableMatch(gameKind, request, playerId);
        var created = false;
        if (match is null)
        {
            var seed = request.Seed ?? _seedFactory();
            match = CreateMatch(gameKind, seed, playerId, request, requestedPuzzle, isRematch: false, previousMatchId: null, now);
            match.TableId = request.TableId;
            _matches[match.MatchId] = match;
            created = true;
        }

        MiniGameStateSnapshot snapshot;
        lock (match.Gate)
        {
            match.EnsureAdvanced(now);
            if (!match.CanAcceptPlayer(new MatchPlayer { PlayerId = playerId, DisplayName = displayName }))
            {
                if (created)
                {
                    _matches.TryRemove(match.MatchId, out _);
                }

                return MiniGameJoinResult.Fail(MiniGameErrorCode.MatchFull, "Матч больше не принимает игроков.");
            }

            match.AddPlayer(new MatchPlayer
            {
                PlayerId = playerId,
                DisplayName = displayName,
                Kind = MiniGameParticipantKind.Human,
                IsConnected = true,
                EntrySpendKey = match.IsRematch ? null : request.EntrySpendKey,
                EntryFeeGalleons = match.IsRematch ? 0 : request.EntryFeeGalleons,
            }, now);

            if (joinKey.HasValue)
            {
                lock (_registryGate)
                {
                    _joinIdempotency[joinKey.Value] = match.MatchId;
                }
            }

            RegisterPlayerMatch(playerId, match.MatchId, match.Phase is MiniGamePhase.WaitingForPlayers or MiniGamePhase.Active);
            snapshot = match.BuildSnapshot(playerId, serverTick, now);
        }

        CleanupIfTerminal(match);
        var entry = new MiniGameEntryTerms(
            gameKind,
            match.IsRematch ? 0 : _options.For(gameKind).EntryFeeGalleons,
            match.IsRematch,
            match.IsRematch,
            request.IdempotencyKey);
        return new MiniGameJoinResult(true, MiniGameErrorCode.None, null, entry, snapshot);
    }

    public MiniGameCommandResult Command(string playerId, string matchId, ulong commandSeq, string commandJson)
    {
        if (!_matches.TryGetValue(matchId, out var match))
        {
            return MiniGameCommandResult.Reject(MiniGameErrorCode.MatchNotFound, "Матч не найден.", matchId, commandSeq, 0);
        }

        var now = _clock.UtcNow;
        var serverTick = _clock.ServerTick;
        MiniGameCommandResult result;

        lock (match.Gate)
        {
            match.EnsureAdvanced(now);
            if (!match.TryRegisterCommandSequence(playerId, commandSeq, out var seqError))
            {
                PublishCompletionIfNeeded(match);
                var message = seqError == MiniGameErrorCode.NotParticipant
                    ? "Игрок не является участником-человеком этого матча."
                    : "Команда с повторным или не по порядку command_seq.";
                return MiniGameCommandResult.Reject(seqError, message, matchId, commandSeq, match.Revision);
            }

            if (match.Phase is MiniGamePhase.Finished or MiniGamePhase.Cancelled)
            {
                PublishCompletionIfNeeded(match);
                return MiniGameCommandResult.Reject(
                    MiniGameErrorCode.MatchAlreadyFinished,
                    "Матч уже завершён.",
                    matchId,
                    commandSeq,
                    match.Revision);
            }

            if (!MiniGameJson.TryParseCommand(commandJson, out var document))
            {
                return MiniGameCommandResult.Reject(
                    MiniGameErrorCode.InvalidJson,
                    "command_json должен быть корректным JSON-объектом (не более 16 КиБ).",
                    matchId,
                    commandSeq,
                    match.Revision);
            }

            using (document)
            {
                var player = match.FindPlayer(playerId)!;
                if (MiniGameJson.TryGetString(document!.RootElement, "type", out var actionType)
                    && string.Equals(actionType, "leave", StringComparison.OrdinalIgnoreCase))
                {
                    if (match.Phase == MiniGamePhase.WaitingForPlayers)
                    {
                        match.Cancel(now, "cancelled");
                        result = new MiniGameCommandResult(true, MiniGameErrorCode.None, null, matchId, commandSeq, match.Revision, null, match.Completion);
                    }
                    else
                    {
                        var opponent = match.PlayerSlots.FirstOrDefault(
                            p => p.Kind == MiniGameParticipantKind.Human && p.PlayerId != playerId);
                        var completion = match.CompleteForfeit(now, "forfeit", opponent?.PlayerId, isDraw: false);
                        result = new MiniGameCommandResult(true, MiniGameErrorCode.None, null, matchId, commandSeq, match.Revision, null, completion);
                    }
                }
                else
                {
                    result = match.ExecuteAction(player, document.RootElement, now);
                }
            }

            PublishCompletionIfNeeded(match);
            var snapshot = match.BuildSnapshot(playerId, serverTick, now);
            result = result with { StateSeq = match.StateVersion, State = snapshot, Completion = match.Completion };
        }

        CleanupIfTerminal(match);
        return result;
    }

    public void Tick()
    {
        var now = _clock.UtcNow;
        foreach (var match in _matches.Values)
        {
            if (match.Phase is MiniGamePhase.Finished or MiniGamePhase.Cancelled)
            {
                continue;
            }

            lock (match.Gate)
            {
                match.EnsureAdvanced(now);
                PublishCompletionIfNeeded(match);
            }

            CleanupIfTerminal(match);
        }
    }

    public MiniGameStateSnapshot? GetPersonalizedState(string playerId, string matchId)
    {
        if (!_matches.TryGetValue(matchId, out var match))
        {
            return null;
        }

        var now = _clock.UtcNow;
        MiniGameStateSnapshot? snapshot;
        lock (match.Gate)
        {
            if (!match.IsParticipant(playerId))
            {
                return null;
            }

            match.EnsureAdvanced(now);
            PublishCompletionIfNeeded(match);
            snapshot = match.BuildSnapshot(playerId, _clock.ServerTick, now);
        }

        CleanupIfTerminal(match);
        return snapshot;
    }

    public MiniGameStateSnapshot? GetPersonalizedStateIfChanged(string playerId, string matchId, ulong lastKnownStateSeq, bool force = false)
    {
        if (!_matches.TryGetValue(matchId, out var match))
        {
            return null;
        }

        var now = _clock.UtcNow;
        MiniGameStateSnapshot? snapshot = null;
        lock (match.Gate)
        {
            if (!match.IsParticipant(playerId))
            {
                return null;
            }

            match.EnsureAdvanced(now);
            PublishCompletionIfNeeded(match);
            if (force || match.StateVersion != lastKnownStateSeq)
            {
                snapshot = match.BuildSnapshot(playerId, _clock.ServerTick, now);
            }
        }

        CleanupIfTerminal(match);
        return snapshot;
    }

    public MiniGameStateSnapshot? GetActiveMatch(string playerId)
    {
        string? matchId;
        lock (_registryGate)
        {
            matchId = _activeMatchByPlayer.TryGetValue(playerId, out var id) ? id : null;
        }

        if (matchId is null || !_matches.TryGetValue(matchId, out var match))
        {
            return null;
        }

        var now = _clock.UtcNow;
        MiniGameStateSnapshot? snapshot;
        lock (match.Gate)
        {
            match.EnsureAdvanced(now);
            PublishCompletionIfNeeded(match);
            snapshot = match.Phase is MiniGamePhase.WaitingForPlayers or MiniGamePhase.Active
                ? match.BuildSnapshot(playerId, _clock.ServerTick, now)
                : null;
        }

        if (snapshot is null)
        {
            CleanupIfTerminal(match);
        }

        return snapshot;
    }

    public MiniGameStateSnapshot? Disconnect(string playerId, string? matchId = null) =>
        UpdateConnection(playerId, matchId, connected: false);

    public MiniGameStateSnapshot? CancelWaiting(string playerId, string? matchId = null) =>
        UpdateConnection(playerId, matchId, connected: false, cancelWaitingOnly: true);

    public MiniGameStateSnapshot? Reconnect(string playerId, string? matchId = null) =>
        UpdateConnection(playerId, matchId, connected: true);

    public MiniGameJoinResult Rematch(string playerId, string matchId)
    {
        if (!_matches.TryGetValue(matchId, out var previous))
        {
            return MiniGameJoinResult.Fail(MiniGameErrorCode.MatchNotFound, "Матч не найден.");
        }

        if (!_options.IsEnabled(previous.GameKind))
        {
            return MiniGameJoinResult.Fail(MiniGameErrorCode.FeatureDisabled, $"{previous.GameKind} сейчас отключена.");
        }

        var now = _clock.UtcNow;
        var serverTick = _clock.ServerTick;

        lock (previous.Gate)
        {
            previous.EnsureAdvanced(now);
            PublishCompletionIfNeeded(previous);
            if (!previous.HasHumanPlayer(playerId))
            {
                return MiniGameJoinResult.Fail(MiniGameErrorCode.NotParticipant, "Реванш может начать только участник матча.");
            }

            if (previous.Phase != MiniGamePhase.Finished)
            {
                return MiniGameJoinResult.Fail(MiniGameErrorCode.MatchNotActive, "Реванш доступен только после завершения матча.");
            }

            var requesterName = previous.FindPlayer(playerId)!.DisplayName;
            if (previous.RematchMatchId is { } existingId && _matches.TryGetValue(existingId, out var existingOffer))
            {
                lock (existingOffer.Gate)
                {
                    existingOffer.EnsureAdvanced(now);
                    PublishCompletionIfNeeded(existingOffer);
                    if (existingOffer.Phase == MiniGamePhase.WaitingForPlayers)
                    {
                        if (existingOffer.HasHumanPlayer(playerId))
                        {
                            RegisterPlayerMatch(playerId, existingOffer.MatchId, active: true);
                            return BuildRematchResult(existingOffer, playerId, serverTick, now);
                        }

                        if (HasOtherActiveMatch(playerId, existingOffer.MatchId, now))
                        {
                            return MiniGameJoinResult.Fail(MiniGameErrorCode.AlreadyInMatch, "Игрок уже участвует в другом активном матче.");
                        }

                        var accepterName = previous.FindPlayer(playerId)?.DisplayName ?? playerId;
                        if (!existingOffer.CanAcceptPlayer(new MatchPlayer { PlayerId = playerId, DisplayName = accepterName }))
                        {
                            return MiniGameJoinResult.Fail(MiniGameErrorCode.RematchNotAvailable, "Это предложение реванша уже нельзя принять.");
                        }

                        existingOffer.AddPlayer(new MatchPlayer
                        {
                            PlayerId = playerId,
                            DisplayName = accepterName,
                            Kind = MiniGameParticipantKind.Human,
                            IsConnected = true,
                        }, now);
                        RegisterPlayerMatch(playerId, existingOffer.MatchId, active: true);
                        return BuildRematchResult(existingOffer, playerId, serverTick, now);
                    }

                    if (existingOffer.Phase == MiniGamePhase.Active)
                    {
                        if (!existingOffer.HasHumanPlayer(playerId))
                        {
                            return MiniGameJoinResult.Fail(MiniGameErrorCode.NotParticipant, "К реваншу может присоединиться только участник матча.");
                        }

                        RegisterPlayerMatch(playerId, existingOffer.MatchId, active: true);
                        return BuildRematchResult(existingOffer, playerId, serverTick, now);
                    }

                    previous.RematchMatchId = null;
                }
            }

            if (HasOtherActiveMatch(playerId, previous.MatchId, now))
            {
                return MiniGameJoinResult.Fail(MiniGameErrorCode.AlreadyInMatch, "Игрок уже участвует в другом активном матче.");
            }

            var seed = _seedFactory();
            WizardChessPuzzle? puzzle = previous.GameKind == MiniGameKind.WizardChess
                ? WizardChessPuzzles.SelectDeterministic(seed, playerId)
                : null;

            var rematch = CreateMatch(
                previous.GameKind,
                seed,
                playerId,
                new MiniGameJoinRequest(TableId: previous.TableId, VsNpc: previous.IsVsNpc, DeckSize: previous.DeckSize),
                puzzle,
                isRematch: true,
                previousMatchId: previous.MatchId,
                now);
            rematch.TableId = previous.TableId;
            rematch.RematchOfferedByPlayerId = playerId;
            rematch.PreviousMatchHumanPlayerIds = previous.HumanPlayerIds;
            if (previous.MaxHumanPlayers > 1)
            {
                rematch.RematchOfferExpiresAtUtc = now.AddSeconds(_options.RematchOfferTimeoutSeconds);
            }

            previous.RematchMatchId = rematch.MatchId;
            _matches[rematch.MatchId] = rematch;

            lock (rematch.Gate)
            {
                rematch.AddPlayer(new MatchPlayer
                {
                    PlayerId = playerId,
                    DisplayName = requesterName,
                    Kind = MiniGameParticipantKind.Human,
                    IsConnected = true,
                }, now);
                RegisterPlayerMatch(playerId, rematch.MatchId, active: true);
            }

            return BuildRematchResult(rematch, playerId, serverTick, now);
        }
    }

    public IReadOnlyList<MiniGameCompletion> DrainCompletions()
    {
        var drained = new List<MiniGameCompletion>();
        while (_completions.TryDequeue(out var completion))
        {
            drained.Add(completion);
        }

        return drained;
    }

    public MiniGameCompletion? GetMatchResult(string matchId) =>
        _matches.TryGetValue(matchId, out var match) ? match.Completion : null;

    private MiniGameJoinResult BuildRematchResult(MiniGameMatch rematch, string playerId, long serverTick, DateTimeOffset now)
    {
        lock (rematch.Gate)
        {
            rematch.EnsureAdvanced(now);
            var entry = new MiniGameEntryTerms(
                rematch.GameKind,
                0,
                IsRematch: true,
                Waived: true,
                $"rematch:{rematch.PreviousMatchId}");
            return new MiniGameJoinResult(true, MiniGameErrorCode.None, null, entry, rematch.BuildSnapshot(playerId, serverTick, now));
        }
    }

    private bool HasOtherActiveMatch(string playerId, string allowedMatchId, DateTimeOffset now)
    {
        string? activeId;
        lock (_registryGate)
        {
            activeId = _activeMatchByPlayer.TryGetValue(playerId, out var id) ? id : null;
        }

        if (activeId is null || string.Equals(activeId, allowedMatchId, StringComparison.Ordinal)
            || !_matches.TryGetValue(activeId, out var active))
        {
            return false;
        }

        lock (active.Gate)
        {
            active.EnsureAdvanced(now);
            PublishCompletionIfNeeded(active);
            return active.Phase is MiniGamePhase.WaitingForPlayers or MiniGamePhase.Active;
        }
    }

    private MiniGameStateSnapshot? UpdateConnection(string playerId, string? matchId, bool connected, bool cancelWaitingOnly = false)
    {
        string? resolvedId = matchId;
        if (resolvedId is null)
        {
            lock (_registryGate)
            {
                if (!_activeMatchByPlayer.TryGetValue(playerId, out resolvedId)
                    && !_latestMatchByPlayer.TryGetValue(playerId, out resolvedId))
                {
                    return null;
                }
            }
        }

        if (!_matches.TryGetValue(resolvedId, out var match))
        {
            return null;
        }

        var now = _clock.UtcNow;
        MiniGameStateSnapshot? snapshot;
        var forgetCancelled = false;
        lock (match.Gate)
        {
            match.EnsureAdvanced(now);
            var player = match.FindPlayer(playerId);
            if (player is null || player.Kind != MiniGameParticipantKind.Human)
            {
                return null;
            }

            if (connected && match.Phase == MiniGamePhase.Cancelled)
            {
                return null;
            }

            if (cancelWaitingOnly && match.Phase != MiniGamePhase.WaitingForPlayers)
            {
                return null;
            }

            if (!connected && match.Phase == MiniGamePhase.WaitingForPlayers)
            {
                player.IsConnected = false;
                player.DisconnectedAtUtc = now;
                match.Cancel(now, "cancelled");
                forgetCancelled = true;
            }
            else if (match.Phase == MiniGamePhase.Active && player.IsConnected != connected)
            {
                player.IsConnected = connected;
                player.DisconnectedAtUtc = connected ? null : now;
                if (connected)
                {
                    match.OnPlayerReconnected(player, now);
                }
                else
                {
                    match.OnPlayerDisconnected(player, now);
                }

                match.Touch();
                match.MarkStateChanged();
            }

            PublishCompletionIfNeeded(match);
            snapshot = match.BuildSnapshot(playerId, _clock.ServerTick, now);
        }

        if (forgetCancelled)
        {
            lock (_registryGate)
            {
                if (_activeMatchByPlayer.TryGetValue(playerId, out var activeId) && activeId == match.MatchId)
                {
                    _activeMatchByPlayer.Remove(playerId);
                }

                if (_latestMatchByPlayer.TryGetValue(playerId, out var latestId) && latestId == match.MatchId)
                {
                    _latestMatchByPlayer.Remove(playerId);
                }
            }
        }

        CleanupIfTerminal(match);
        return snapshot;
    }

    private MiniGameMatch? FindJoinableMatch(MiniGameKind gameKind, MiniGameJoinRequest request, string playerId)
    {
        if (gameKind == MiniGameKind.WizardChess || request.VsNpc)
        {
            return null;
        }

        foreach (var candidate in _matches.Values)
        {
            if (candidate.GameKind != gameKind || candidate.Phase != MiniGamePhase.WaitingForPlayers || candidate.IsRematch)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(request.TableId)
                && !string.Equals(candidate.TableId, request.TableId, StringComparison.Ordinal)
                && !string.Equals(candidate.MatchId, request.TableId, StringComparison.Ordinal))
            {
                continue;
            }

            if (candidate.IsVsNpc != request.VsNpc)
            {
                continue;
            }

            if (gameKind == MiniGameKind.ExplodingSnap
                && candidate.DeckSize != (request.DeckSize ?? _options.ExplodingSnapRules.DefaultDeckSize))
            {
                continue;
            }

            lock (candidate.Gate)
            {
                if (candidate.CanAcceptPlayer(new MatchPlayer { PlayerId = playerId, DisplayName = playerId }))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private MiniGameMatch CreateMatch(
        MiniGameKind gameKind,
        ulong seed,
        string playerId,
        MiniGameJoinRequest request,
        WizardChessPuzzle? requestedPuzzle,
        bool isRematch,
        string? previousMatchId,
        DateTimeOffset now)
    {
        var matchId = $"mg-{Guid.NewGuid():N}";
        return gameKind switch
        {
            MiniGameKind.Gobstones => new GobstonesMatch(matchId, seed, isRematch, previousMatchId, now, _options),
            MiniGameKind.ExplodingSnap => new ExplodingSnapMatch(
                matchId,
                seed,
                request.VsNpc,
                request.DeckSize ?? _options.ExplodingSnapRules.DefaultDeckSize,
                isRematch,
                previousMatchId,
                now,
                _options),
            MiniGameKind.WizardChess => new WizardChessMatch(
                matchId,
                seed,
                requestedPuzzle ?? WizardChessPuzzles.SelectDeterministic(seed, playerId),
                isRematch,
                previousMatchId,
                now,
                _options),
            _ => throw new ArgumentOutOfRangeException(nameof(gameKind)),
        };
    }

    private void PublishCompletionIfNeeded(MiniGameMatch match)
    {
        if (match.Completion is not null && !match.CompletionPublished)
        {
            match.CompletionPublished = true;
            _completions.Enqueue(match.Completion);
        }
    }

    private void CleanupIfTerminal(MiniGameMatch match)
    {
        if (match.Phase is not (MiniGamePhase.Finished or MiniGamePhase.Cancelled))
        {
            return;
        }

        lock (_registryGate)
        {
            foreach (var playerId in match.HumanPlayerIds)
            {
                if (_activeMatchByPlayer.TryGetValue(playerId, out var activeId) && activeId == match.MatchId)
                {
                    _activeMatchByPlayer.Remove(playerId);
                }
            }
        }
    }

    private void RegisterPlayerMatch(string playerId, string matchId, bool active)
    {
        lock (_registryGate)
        {
            _latestMatchByPlayer[playerId] = matchId;
            if (active)
            {
                _activeMatchByPlayer[playerId] = matchId;
            }
            else if (_activeMatchByPlayer.TryGetValue(playerId, out var current) && current == matchId)
            {
                _activeMatchByPlayer.Remove(playerId);
            }
        }
    }

    private static ulong GenerateSeed()
    {
        Span<byte> bytes = stackalloc byte[8];
        RandomNumberGenerator.Fill(bytes);
        return BitConverter.ToUInt64(bytes);
    }

    private readonly record struct JoinIdempotencyKey(string PlayerId, MiniGameKind GameKind, string IdempotencyKey);
}
