using System.Text.Json;
using Hogsmeade.Contracts.Protocol;

namespace Hogsmeade.Server.Modules.MiniGames.Games.ExplodingSnap;

public sealed class ExplodingSnapMatch : MiniGameMatch
{
    public const string NpcPlayerId = "npc:snap";
    public const string ExplodingFace = "exploding";

    private static readonly string[] FacePool =
    [
        ExplodingFace,
        "phoenix",
        "dragon",
        "unicorn",
        "cauldron",
        "wand",
        "snitch",
        "broomstick",
    ];

    private readonly bool _vsNpc;
    private readonly int _deckSize;
    private readonly List<string> _cards = [];
    private readonly List<int> _flipped = [];
    private readonly string?[] _matchedBy;
    private readonly Dictionary<int, string> _npcMemory = [];
    private int _currentPlayerIndex;
    private int _turnNumber;
    private DateTimeOffset _turnStartedAtUtc;
    private DateTimeOffset? _endsAtUtc;
    private DateTimeOffset? _resolveAtUtc;
    private DateTimeOffset? _nextNpcActionAtUtc;
    private int? _npcPlannedSecond;

    public ExplodingSnapMatch(
        string matchId,
        ulong seed,
        bool vsNpc,
        int deckSize,
        bool isRematch,
        string? previousMatchId,
        DateTimeOffset createdAtUtc,
        MiniGamesOptions options)
        : base(matchId, MiniGameKind.ExplodingSnap, seed, isRematch, previousMatchId, createdAtUtc, options)
    {
        if (deckSize is not (12 or 16))
        {
            throw new ArgumentOutOfRangeException(nameof(deckSize), "Exploding Snap supports 12 or 16 cards.");
        }

        _vsNpc = vsNpc;
        _deckSize = deckSize;
        _matchedBy = new string?[deckSize];

        var pairCount = deckSize / 2;
        var deck = new List<string>(deckSize);
        for (var pair = 0; pair < pairCount; pair++)
        {
            var face = FacePool[pair];
            deck.Add(face);
            deck.Add(face);
        }

        new DeterministicRng(seed).Shuffle(deck);
        _cards.AddRange(deck);
    }

    public override int MinHumanPlayers => _vsNpc ? 1 : 2;

    public override int MaxHumanPlayers => _vsNpc ? 1 : 2;

    public override bool SupportsMatchmaking => !_vsNpc;

    public override bool IsVsNpc => _vsNpc;

    public override int? DeckSize => _deckSize;

    public override string? GetActivePlayerId() =>
        Phase == MiniGamePhase.Active && Players.Count > 0 ? Players[_currentPlayerIndex].PlayerId : null;

    public override void AddPlayer(MatchPlayer player, DateTimeOffset now)
    {
        Players.Add(player);
        Touch();
        if (Players.Count(p => p.Kind == MiniGameParticipantKind.Human) >= MinHumanPlayers)
        {
            if (_vsNpc)
            {
                Players.Add(new MatchPlayer
                {
                    PlayerId = NpcPlayerId,
                    DisplayName = "Салли Взрывница",
                    Kind = MiniGameParticipantKind.Npc,
                });
            }

            Start(now);
        }
    }

    protected override void Start(DateTimeOffset now)
    {
        base.Start(now);
        var rules = Options.ExplodingSnapRules;
        _endsAtUtc = now.AddSeconds(rules.OverallTimeLimitSeconds);
        _currentPlayerIndex = _vsNpc ? 0 : (int)(Seed % 2);
        _turnNumber = 1;
        _turnStartedAtUtc = now;
        if (IsNpcTurn)
        {
            _nextNpcActionAtUtc = now.AddSeconds(rules.NpcThinkDelaySeconds);
        }
    }

    private bool IsNpcTurn =>
        _vsNpc && Phase == MiniGamePhase.Active && Players[_currentPlayerIndex].Kind == MiniGameParticipantKind.Npc;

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

        if (!MiniGameJson.TryGetString(root, "type", out var type) || !string.Equals(type, "flip", StringComparison.OrdinalIgnoreCase))
        {
            return Reject(MiniGameErrorCode.UnknownCommand, "Взрывающаяся шашка ожидает команду {\"type\":\"flip\",\"cardId\":\"c0\"}.", player);
        }

        if (!IsPlayersTurn(player.PlayerId) || player.Kind == MiniGameParticipantKind.Npc)
        {
            return Reject(MiniGameErrorCode.OutOfTurn, "Сейчас не ваш ход.", player);
        }

        if (_resolveAtUtc.HasValue)
        {
            return Reject(MiniGameErrorCode.InvalidAction, "Дождитесь, пока несовпавшие карты закроются обратно.", player);
        }

        if (!TryResolveCardIndex(root, out var index))
        {
            return Reject(MiniGameErrorCode.InvalidAction, "Укажите корректный cardId (c0..cN) или index.", player);
        }

        var error = TryFlipCard(index, now);
        if (error is not null)
        {
            return Reject(MiniGameErrorCode.InvalidAction, error, player);
        }

        Touch();
        return new MiniGameCommandResult(true, MiniGameErrorCode.None, null, MatchId, player.LastCommandSeq, Revision, null, null);
    }

    private bool TryResolveCardIndex(JsonElement root, out int index)
    {
        if (MiniGameJson.TryGetInt32(root, "index", out index) && index >= 0 && index < _deckSize)
        {
            return true;
        }

        if (MiniGameJson.TryGetString(root, "cardId", out var cardId)
            && cardId!.Length >= 2
            && cardId[0] == 'c'
            && int.TryParse(cardId.AsSpan(1), out index)
            && index >= 0
            && index < _deckSize)
        {
            return true;
        }

        index = -1;
        return false;
    }

    private string? TryFlipCard(int index, DateTimeOffset now)
    {
        if (_matchedBy[index] is not null)
        {
            return "Эта карта уже собрана в пару.";
        }

        if (_flipped.Contains(index))
        {
            return "Эта карта уже открыта.";
        }

        _flipped.Add(index);
        ObserveCard(index, _cards[index]);

        if (_flipped.Count < 2)
        {
            return null;
        }

        var first = _flipped[0];
        var second = _flipped[1];
        var active = Players[_currentPlayerIndex];
        var rules = Options.ExplodingSnapRules;

        if (string.Equals(_cards[first], _cards[second], StringComparison.Ordinal))
        {
            _matchedBy[first] = active.PlayerId;
            _matchedBy[second] = active.PlayerId;
            _flipped.Clear();
            _npcMemory.Remove(first);
            _npcMemory.Remove(second);
            _npcPlannedSecond = null;

            if (string.Equals(_cards[first], ExplodingFace, StringComparison.Ordinal))
            {
                active.Score -= rules.ExplodingPairPenalty;
                if (!CheckAllPairsMatched(now))
                {
                    SwitchTurn(now);
                }
            }
            else
            {
                active.Score += rules.PointsPerMatch;
                if (!CheckAllPairsMatched(now))
                {
                    _turnStartedAtUtc = now;
                    if (IsNpcTurn)
                    {
                        _nextNpcActionAtUtc = now.AddSeconds(rules.NpcThinkDelaySeconds);
                    }
                }
            }
        }
        else
        {
            var revealSeconds = rules.MismatchRevealSeconds;
            if (revealSeconds <= 0)
            {
                _flipped.Clear();
                SwitchTurn(now);
            }
            else
            {
                _resolveAtUtc = now.AddSeconds(revealSeconds);
            }
        }

        return null;
    }

    private bool CheckAllPairsMatched(DateTimeOffset now)
    {
        if (_matchedBy.All(m => m is not null))
        {
            CompleteByScore(now, "all_pairs_matched");
            return true;
        }

        return false;
    }

    private void CompleteByScore(DateTimeOffset now, string reason)
    {
        var topScore = Players.Max(p => p.Score);
        var leaders = Players.Where(p => p.Score == topScore).ToList();
        if (leaders.Count == 1)
        {
            Complete(now, reason, leaders[0].PlayerId, false);
        }
        else
        {
            Complete(now, reason, null, true);
        }
    }

    private void CompleteWithWinner(DateTimeOffset now, string reason, MatchPlayer winner)
    {
        ArgumentNullException.ThrowIfNull(winner);

        if (winner.Kind != MiniGameParticipantKind.Human || !Players.Contains(winner))
        {
            throw new ArgumentException("Winner must be a human participant of this match.", nameof(winner));
        }

        Complete(now, reason, winner.PlayerId, false);
    }

    private void CompleteDraw(DateTimeOffset now, string reason)
    {
        Complete(now, reason, null, true);
    }

    private void SwitchTurn(DateTimeOffset turnStart)
    {
        _currentPlayerIndex = (_currentPlayerIndex + 1) % Players.Count;
        _turnNumber++;
        _turnStartedAtUtc = turnStart;
        _resolveAtUtc = null;
        _flipped.Clear();
        _npcPlannedSecond = null;
        _nextNpcActionAtUtc = IsNpcTurn
            ? turnStart.AddSeconds(Options.ExplodingSnapRules.NpcThinkDelaySeconds)
            : null;
        Touch();
    }

    private void ObserveCard(int index, string face)
    {
        if (_vsNpc && _matchedBy[index] is null)
        {
            _npcMemory[index] = face;
        }
    }

    protected override void AdvanceActive(double elapsedSeconds, DateTimeOffset now)
    {
        if (EvaluateDisconnectForfeit(now))
        {
            return;
        }

        var rules = Options.ExplodingSnapRules;

        if (_endsAtUtc.HasValue && now >= _endsAtUtc.Value)
        {
            CompleteByScore(_endsAtUtc.Value, "time_limit");
            return;
        }

        if (_resolveAtUtc.HasValue && now >= _resolveAtUtc.Value)
        {
            MarkStateChanged();
            SwitchTurn(_resolveAtUtc.Value);
        }

        var npcSteps = 0;
        while (IsNpcTurn
            && !_resolveAtUtc.HasValue
            && _flipped.Count < 2
            && _nextNpcActionAtUtc.HasValue
            && now >= _nextNpcActionAtUtc.Value
            && npcSteps++ < 8)
        {
            MarkStateChanged();
            RunNpcStep(_nextNpcActionAtUtc.Value);
        }

        if (Phase == MiniGamePhase.Active
            && !_resolveAtUtc.HasValue
            && now - _turnStartedAtUtc >= TimeSpan.FromSeconds(rules.TurnTimeoutSeconds))
        {
            MarkStateChanged();
            SwitchTurn(_turnStartedAtUtc.AddSeconds(rules.TurnTimeoutSeconds));
        }
    }

    private void RunNpcStep(DateTimeOffset actionTime)
    {
        var rules = Options.ExplodingSnapRules;
        if (_flipped.Count == 0)
        {
            var available = Enumerable.Range(0, _deckSize).Where(i => _matchedBy[i] is null).ToList();
            if (available.Count < 2)
            {
                return;
            }

            int first;
            int? plannedSecond = null;
            var knownPair = available
                .Where(i => _npcMemory.ContainsKey(i))
                .GroupBy(i => _npcMemory[i], StringComparer.Ordinal)
                .FirstOrDefault(g => g.Count() >= 2);

            if (knownPair is not null)
            {
                var pairCards = knownPair.OrderBy(i => i).ToArray();
                first = pairCards[0];
                plannedSecond = pairCards[1];
            }
            else
            {
                var unseen = available.Where(i => !_npcMemory.ContainsKey(i)).OrderBy(i => i).ToArray();
                first = unseen.Length > 0 ? unseen[0] : available[0];
            }

            TryFlipCard(first, actionTime);
            if (plannedSecond is null && _npcMemory.TryGetValue(first, out var flippedFace))
            {
                plannedSecond = available
                    .Where(i => i != first && _npcMemory.TryGetValue(i, out var f) && string.Equals(f, flippedFace, StringComparison.Ordinal))
                    .Select(i => (int?)i)
                    .FirstOrDefault();
            }

            _npcPlannedSecond = plannedSecond;
            _nextNpcActionAtUtc = actionTime.AddSeconds(rules.NpcThinkDelaySeconds);
        }
        else if (_flipped.Count == 1)
        {
            var first = _flipped[0];
            var second = _npcPlannedSecond;
            if (!second.HasValue || second.Value == first || _matchedBy[second.Value] is not null)
            {
                var unseen = Enumerable.Range(0, _deckSize)
                    .Where(i => i != first && _matchedBy[i] is null && !_npcMemory.ContainsKey(i))
                    .OrderBy(i => i)
                    .ToArray();
                if (unseen.Length > 0)
                {
                    second = unseen[0];
                }
                else
                {
                    second = Enumerable.Range(0, _deckSize)
                        .Where(i => i != first && _matchedBy[i] is null)
                        .Select(i => (int?)i)
                        .FirstOrDefault();
                }
            }

            _npcPlannedSecond = null;
            if (second.HasValue)
            {
                TryFlipCard(second.Value, actionTime);
            }

            if (Phase == MiniGamePhase.Active && IsNpcTurn && !_resolveAtUtc.HasValue)
            {
                _nextNpcActionAtUtc = actionTime.AddSeconds(rules.NpcThinkDelaySeconds);
            }
        }
    }

    public override void OnPlayerDisconnected(MatchPlayer player, DateTimeOffset now)
    {
    }

    public override void OnPlayerReconnected(MatchPlayer player, DateTimeOffset now)
    {
        if (Phase == MiniGamePhase.Active)
        {
            EvaluateDisconnectForfeit(now);
        }
    }

    private bool EvaluateDisconnectForfeit(DateTimeOffset now)
    {
        if (_vsNpc || Phase != MiniGamePhase.Active)
        {
            return false;
        }

        var rules = Options.ExplodingSnapRules;
        var humans = Players
            .Where(p => p.Kind == MiniGameParticipantKind.Human)
            .ToList();
        if (humans.Count == 0)
        {
            return false;
        }

        var disconnected = humans
            .Where(p => !p.IsConnected && p.DisconnectedAtUtc.HasValue)
            .ToList();
        if (disconnected.Count == 0)
        {
            return false;
        }

        var expired = disconnected
            .Where(p => (now - p.DisconnectedAtUtc!.Value).TotalSeconds >= rules.DisconnectGraceSeconds)
            .ToList();

        if (disconnected.Count == humans.Count)
        {
            // While both players are disconnected, the match is paused (overall timer and turn timer are not evaluated)
            // until either one reconnects or both grace periods expire — even before the first grace expires.
            if (expired.Count == humans.Count)
            {
                CompleteDraw(now, "both_disconnected");
            }

            return true;
        }

        if (expired.Count == 0)
        {
            return false;
        }

        var forfeited = expired[0];
        var winner = humans.First(p => p.PlayerId != forfeited.PlayerId && p.IsConnected);
        CompleteWithWinner(now, "disconnect_forfeit", winner);
        return true;
    }

    protected override MiniGameTurnDto BuildTurnDto(DateTimeOffset now)
    {
        if (Phase != MiniGamePhase.Active || Players.Count == 0)
        {
            return new MiniGameTurnDto(null, _turnNumber, null, null);
        }

        var deadline = _resolveAtUtc ?? _turnStartedAtUtc.AddSeconds(Options.ExplodingSnapRules.TurnTimeoutSeconds);
        var remaining = Math.Max(0, MiniGameJson.ToUnixMs(deadline - now));
        return new MiniGameTurnDto(GetActivePlayerId(), _turnNumber, MiniGameJson.ToUnixMs(deadline), remaining);
    }

    protected override object BuildBoardDto(string? viewerPlayerId, DateTimeOffset now)
    {
        var cards = new List<ExplodingSnapCardDto>(_deckSize);
        for (var i = 0; i < _deckSize; i++)
        {
            if (_matchedBy[i] is not null)
            {
                cards.Add(new ExplodingSnapCardDto($"c{i}", i, "matched", _cards[i], _matchedBy[i]));
            }
            else if (_flipped.Contains(i))
            {
                cards.Add(new ExplodingSnapCardDto($"c{i}", i, "revealed", _cards[i]));
            }
            else
            {
                cards.Add(new ExplodingSnapCardDto($"c{i}", i, "hidden"));
            }
        }

        return new ExplodingSnapBoardDto(
            _deckSize,
            _deckSize / 2,
            _matchedBy.Count(m => m is not null) / 2,
            _vsNpc,
            _endsAtUtc.HasValue ? MiniGameJson.ToUnixMs(_endsAtUtc.Value) : null,
            _endsAtUtc.HasValue ? Math.Max(0, MiniGameJson.ToUnixMs(_endsAtUtc.Value - now)) : null,
            cards,
            _flipped.Select(i => $"c{i}").ToArray(),
            _resolveAtUtc.HasValue ? MiniGameJson.ToUnixMs(_resolveAtUtc.Value) : null);
    }

    private MiniGameCommandResult Reject(MiniGameErrorCode code, string message, MatchPlayer player) =>
        MiniGameCommandResult.Reject(code, message, MatchId, player.LastCommandSeq, Revision);
}
