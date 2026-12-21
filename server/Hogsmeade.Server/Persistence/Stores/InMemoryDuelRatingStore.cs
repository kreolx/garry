using Hogsmeade.Server.Modules.Duels;

namespace Hogsmeade.Server.Persistence.Stores;

public sealed class InMemoryDuelRatingStore : IDuelRatingStore
{
    private const int DefaultRating = DuelService.DefaultRating;

    private readonly object _sync = new();
    private readonly Dictionary<string, DuelRatingRecord> _ratings = new(StringComparer.Ordinal);

    public Task<DuelRatingRecord?> GetAsync(string playerId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            return Task.FromResult(_ratings.TryGetValue(playerId, out var record) ? record : null);
        }
    }

    public Task<IReadOnlyList<DuelRatingRecord>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            return Task.FromResult<IReadOnlyList<DuelRatingRecord>>(_ratings.Values.ToArray());
        }
    }

    public Task<DuelRatingRecord> EnsureAsync(string playerId, string displayName, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            var record = EnsureLocked(playerId, displayName);
            return Task.FromResult(record);
        }
    }

    public Task<(DuelRatingRecord Winner, DuelRatingRecord Loser)> RecordResultAsync(
        string winnerId,
        string winnerName,
        string loserId,
        string loserName,
        int winnerRatingDelta,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            var winner = EnsureLocked(winnerId, winnerName);
            var loser = EnsureLocked(loserId, loserName);

            winner = winner with
            {
                Rating = winner.Rating + winnerRatingDelta,
                Wins = winner.Wins + 1,
            };
            loser = loser with
            {
                Losses = loser.Losses + 1,
            };
            _ratings[winnerId] = winner;
            _ratings[loserId] = loser;
            return Task.FromResult((winner, loser));
        }
    }

    public Task<DuelRatingRecord> AddRatingAsync(
        string playerId,
        string displayName,
        int delta,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            var record = EnsureLocked(playerId, displayName);
            record = record with
            {
                Rating = record.Rating + delta,
            };
            _ratings[playerId] = record;
            return Task.FromResult(record);
        }
    }

    private DuelRatingRecord EnsureLocked(string playerId, string displayName)
    {
        if (!_ratings.TryGetValue(playerId, out var record))
        {
            record = new DuelRatingRecord(playerId, string.Empty, DefaultRating, 0, 0);
        }

        if (!string.IsNullOrEmpty(displayName) && !string.Equals(record.DisplayName, displayName, StringComparison.Ordinal))
        {
            record = record with { DisplayName = displayName };
        }

        _ratings[playerId] = record;
        return record;
    }
}
