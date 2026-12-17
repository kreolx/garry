using System.Diagnostics.CodeAnalysis;
using Hogsmeade.Contracts.Protocol;

namespace Hogsmeade.Server.Modules.Duels;

public sealed record DuelChallengeState(
    string ChallengeId,
    string ChallengerId,
    string ChallengerName,
    string TargetId,
    string TargetName,
    string InstanceId,
    string InteriorId,
    long ExpiresAtUnixMs);

public sealed record DuelState(
    string DuelId,
    string PlayerAId,
    string PlayerAName,
    string PlayerBId,
    string PlayerBName)
{
    public string? OpponentOf(string playerId)
    {
        if (string.Equals(playerId, PlayerAId, StringComparison.Ordinal))
        {
            return PlayerBId;
        }

        if (string.Equals(playerId, PlayerBId, StringComparison.Ordinal))
        {
            return PlayerAId;
        }

        return null;
    }

    public string? OpponentNameOf(string playerId)
    {
        if (string.Equals(playerId, PlayerAId, StringComparison.Ordinal))
        {
            return PlayerBName;
        }

        if (string.Equals(playerId, PlayerBId, StringComparison.Ordinal))
        {
            return PlayerAName;
        }

        return null;
    }
}

public enum DuelResponseStatus
{
    NotFound,
    Expired,
    NotAllowed,
    Busy,
    Declined,
    Accepted,
}

public sealed record DuelResponseResult(
    DuelResponseStatus Status,
    DuelChallengeState? Challenge = null,
    DuelState? Duel = null);

public sealed record DuelCompletion(
    DuelState Duel,
    string WinnerId,
    string WinnerName,
    string LoserId,
    string LoserName,
    int WinnerRating,
    int LoserRating,
    int WinnerDelta,
    int LoserDelta);

public sealed record DuelDisconnectResult(
    IReadOnlyList<DuelState> CancelledDuels,
    IReadOnlyList<DuelChallengeState> RemovedChallenges);

public sealed class DuelService
{
    public const int DefaultRating = 1000;
    public const int WinnerRatingDelta = 25;
    public const int LoserRatingDelta = 0;
    public const int DuelRewardGalleons = 5;
    public const long ChallengeLifetimeMs = 30_000;

    private readonly object _sync = new();
    private readonly Dictionary<string, DuelProfile> _profiles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DuelChallengeState> _challengesById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DuelState> _duelsById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _duelIdByPlayer = new(StringComparer.Ordinal);

    public bool TryCreateChallenge(
        string challengerId,
        string challengerName,
        string targetId,
        string targetName,
        string instanceId,
        string interiorId,
        long nowMs,
        out DuelChallengeState challenge,
        out string error)
    {
        lock (_sync)
        {
            PruneExpiredChallenges(nowMs);

            if (string.IsNullOrEmpty(challengerId) || string.IsNullOrEmpty(targetId))
            {
                challenge = null!;
                error = "Некорректный участник дуэли.";
                return false;
            }

            if (string.Equals(challengerId, targetId, StringComparison.Ordinal))
            {
                challenge = null!;
                error = "Нельзя вызвать на дуэль самого себя.";
                return false;
            }

            if (_duelIdByPlayer.ContainsKey(challengerId)
                || _duelIdByPlayer.ContainsKey(targetId)
                || HasPendingChallenge(challengerId, ignoreChallengeId: null)
                || HasPendingChallenge(targetId, ignoreChallengeId: null))
            {
                challenge = null!;
                error = "Один из игроков уже участвует в дуэли или у него есть активный вызов.";
                return false;
            }

            EnsureProfile(challengerId, challengerName);
            EnsureProfile(targetId, targetName);

            challenge = new DuelChallengeState(
                $"duelch-{Guid.NewGuid():N}",
                challengerId,
                challengerName,
                targetId,
                targetName,
                instanceId,
                interiorId,
                nowMs + ChallengeLifetimeMs);
            _challengesById[challenge.ChallengeId] = challenge;
            error = string.Empty;
            return true;
        }
    }

    public DuelResponseResult Respond(string challengeId, string responderId, bool accept, long nowMs)
    {
        lock (_sync)
        {
            if (!_challengesById.TryGetValue(challengeId, out var challenge))
            {
                return new DuelResponseResult(DuelResponseStatus.NotFound);
            }

            if (challenge.ExpiresAtUnixMs <= nowMs)
            {
                _challengesById.Remove(challengeId);
                return new DuelResponseResult(DuelResponseStatus.Expired, challenge);
            }

            if (!string.Equals(responderId, challenge.TargetId, StringComparison.Ordinal))
            {
                return new DuelResponseResult(DuelResponseStatus.NotAllowed, challenge);
            }

            if (!accept)
            {
                _challengesById.Remove(challengeId);
                return new DuelResponseResult(DuelResponseStatus.Declined, challenge);
            }

            if (_duelIdByPlayer.ContainsKey(challenge.ChallengerId)
                || _duelIdByPlayer.ContainsKey(challenge.TargetId)
                || HasPendingChallenge(challenge.ChallengerId, ignoreChallengeId: challengeId)
                || HasPendingChallenge(challenge.TargetId, ignoreChallengeId: challengeId))
            {
                _challengesById.Remove(challengeId);
                return new DuelResponseResult(DuelResponseStatus.Busy, challenge);
            }

            _challengesById.Remove(challengeId);
            EnsureProfile(challenge.ChallengerId, challenge.ChallengerName);
            EnsureProfile(challenge.TargetId, challenge.TargetName);

            var duel = new DuelState(
                $"duel-{Guid.NewGuid():N}",
                challenge.ChallengerId,
                challenge.ChallengerName,
                challenge.TargetId,
                challenge.TargetName);
            _duelsById[duel.DuelId] = duel;
            _duelIdByPlayer[duel.PlayerAId] = duel.DuelId;
            _duelIdByPlayer[duel.PlayerBId] = duel.DuelId;
            return new DuelResponseResult(DuelResponseStatus.Accepted, challenge, duel);
        }
    }

    public bool TryGetDuelForPlayer(string playerId, [NotNullWhen(true)] out DuelState? duel)
    {
        lock (_sync)
        {
            if (_duelIdByPlayer.TryGetValue(playerId, out var duelId)
                && _duelsById.TryGetValue(duelId, out var found))
            {
                duel = found;
                return true;
            }
        }

        duel = null;
        return false;
    }

    public bool TryGetDuel(string duelId, [NotNullWhen(true)] out DuelState? duel)
    {
        lock (_sync)
        {
            if (_duelsById.TryGetValue(duelId, out var found))
            {
                duel = found;
                return true;
            }
        }

        duel = null;
        return false;
    }

    public DuelState? CancelDuel(string duelId)
    {
        lock (_sync)
        {
            return RemoveDuelLocked(duelId);
        }
    }

    public DuelCompletion? CompleteDuel(string duelId, string winnerId)
    {
        lock (_sync)
        {
            if (!_duelsById.TryGetValue(duelId, out var duel))
            {
                return null;
            }

            var winnerIsA = string.Equals(winnerId, duel.PlayerAId, StringComparison.Ordinal);
            var winnerIsB = string.Equals(winnerId, duel.PlayerBId, StringComparison.Ordinal);
            if (!winnerIsA && !winnerIsB)
            {
                return null;
            }

            RemoveDuelLocked(duelId);

            var winnerIdResolved = winnerIsA ? duel.PlayerAId : duel.PlayerBId;
            var winnerDuelName = winnerIsA ? duel.PlayerAName : duel.PlayerBName;
            var loserIdResolved = winnerIsA ? duel.PlayerBId : duel.PlayerAId;
            var loserDuelName = winnerIsA ? duel.PlayerBName : duel.PlayerAName;

            var winnerProfile = EnsureProfile(winnerIdResolved, winnerDuelName);
            var loserProfile = EnsureProfile(loserIdResolved, loserDuelName);

            winnerProfile.Rating += WinnerRatingDelta;
            winnerProfile.Wins += 1;
            loserProfile.Losses += 1;

            var winnerName = string.IsNullOrEmpty(winnerDuelName) ? winnerProfile.DisplayName : winnerDuelName;
            var loserName = string.IsNullOrEmpty(loserDuelName) ? loserProfile.DisplayName : loserDuelName;

            return new DuelCompletion(
                duel,
                winnerProfile.PlayerId,
                winnerName,
                loserProfile.PlayerId,
                loserName,
                winnerProfile.Rating,
                loserProfile.Rating,
                WinnerRatingDelta,
                LoserRatingDelta);
        }
    }

    public DuelDisconnectResult RemovePlayer(string playerId)
    {
        lock (_sync)
        {
            var removedChallenges = new List<DuelChallengeState>();
            foreach (var challenge in _challengesById.Values.ToArray())
            {
                if (string.Equals(challenge.ChallengerId, playerId, StringComparison.Ordinal)
                    || string.Equals(challenge.TargetId, playerId, StringComparison.Ordinal))
                {
                    removedChallenges.Add(challenge);
                }
            }

            foreach (var challenge in removedChallenges)
            {
                _challengesById.Remove(challenge.ChallengeId);
            }

            var cancelledDuels = new List<DuelState>();
            if (_duelIdByPlayer.TryGetValue(playerId, out var duelId))
            {
                var removed = RemoveDuelLocked(duelId);
                if (removed is not null)
                {
                    cancelledDuels.Add(removed);
                }
            }

            return new DuelDisconnectResult(cancelledDuels, removedChallenges);
        }
    }

    public int GetRating(string playerId)
    {
        lock (_sync)
        {
            return _profiles.TryGetValue(playerId, out var profile) ? profile.Rating : DefaultRating;
        }
    }

    public DuelLeaderboard BuildLeaderboard(string selfPlayerId, string selfDisplayName)
    {
        lock (_sync)
        {
            var selfProfile = EnsureProfile(selfPlayerId, selfDisplayName);
            var ordered = _profiles.Values
                .OrderByDescending(p => p.Rating)
                .ThenByDescending(p => p.Wins)
                .ThenBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(p => p.PlayerId, StringComparer.Ordinal)
                .ToList();

            var leaderboard = new DuelLeaderboard();
            var selfRank = 0;
            for (var i = 0; i < ordered.Count; i++)
            {
                var profile = ordered[i];
                var rank = i + 1;
                if (i < 20)
                {
                    leaderboard.Top.Add(ToRankEntry(profile, rank));
                }

                if (string.Equals(profile.PlayerId, selfPlayerId, StringComparison.Ordinal))
                {
                    selfRank = rank;
                }
            }

            if (selfRank == 0)
            {
                selfRank = ordered.Count + 1;
            }

            leaderboard.Self = ToRankEntry(selfProfile, selfRank);
            return leaderboard;
        }
    }

    private void PruneExpiredChallenges(long nowMs)
    {
        if (_challengesById.Count == 0)
        {
            return;
        }

        List<string>? expired = null;
        foreach (var (challengeId, challenge) in _challengesById)
        {
            if (challenge.ExpiresAtUnixMs <= nowMs)
            {
                expired ??= new List<string>();
                expired.Add(challengeId);
            }
        }

        if (expired is null)
        {
            return;
        }

        foreach (var challengeId in expired)
        {
            _challengesById.Remove(challengeId);
        }
    }

    private bool HasPendingChallenge(string playerId, string? ignoreChallengeId)
    {
        foreach (var challenge in _challengesById.Values)
        {
            if (ignoreChallengeId is not null
                && string.Equals(challenge.ChallengeId, ignoreChallengeId, StringComparison.Ordinal))
            {
                continue;
            }

            if (string.Equals(challenge.ChallengerId, playerId, StringComparison.Ordinal)
                || string.Equals(challenge.TargetId, playerId, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private DuelState? RemoveDuelLocked(string duelId)
    {
        if (!_duelsById.Remove(duelId, out var duel))
        {
            return null;
        }

        if (_duelIdByPlayer.TryGetValue(duel.PlayerAId, out var mappedA)
            && string.Equals(mappedA, duelId, StringComparison.Ordinal))
        {
            _duelIdByPlayer.Remove(duel.PlayerAId);
        }

        if (_duelIdByPlayer.TryGetValue(duel.PlayerBId, out var mappedB)
            && string.Equals(mappedB, duelId, StringComparison.Ordinal))
        {
            _duelIdByPlayer.Remove(duel.PlayerBId);
        }

        return duel;
    }

    private DuelProfile EnsureProfile(string playerId, string displayName)
    {
        if (!_profiles.TryGetValue(playerId, out var profile))
        {
            profile = new DuelProfile(playerId);
            _profiles[playerId] = profile;
        }

        if (!string.IsNullOrEmpty(displayName))
        {
            profile.DisplayName = displayName;
        }

        return profile;
    }

    private static DuelRankEntry ToRankEntry(DuelProfile profile, int rank) => new()
    {
        PlayerId = profile.PlayerId,
        DisplayName = profile.DisplayName,
        Rating = profile.Rating,
        Wins = profile.Wins,
        Losses = profile.Losses,
        Rank = rank,
    };

    private sealed class DuelProfile(string playerId)
    {
        public string PlayerId { get; } = playerId;
        public string DisplayName { get; set; } = string.Empty;
        public int Rating { get; set; } = DefaultRating;
        public int Wins { get; set; }
        public int Losses { get; set; }
    }
}
