namespace Hogsmeade.Server.Modules.Duels;

public sealed record DuelRatingRecord(string PlayerId, string DisplayName, int Rating, int Wins, int Losses);

public interface IDuelRatingStore
{
    Task<DuelRatingRecord?> GetAsync(string playerId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DuelRatingRecord>> GetAllAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Ensures a row exists (default rating 1000 / 0 wins / 0 losses) and updates display name when non-empty; returns the current record.
    /// </summary>
    Task<DuelRatingRecord> EnsureAsync(string playerId, string displayName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically records a finished duel: winner rating += winnerRatingDelta, winner wins += 1, loser losses += 1 (loser rating unchanged),
    /// updates both display names when non-empty, returns updated records.
    /// </summary>
    Task<(DuelRatingRecord Winner, DuelRatingRecord Loser)> RecordResultAsync(
        string winnerId,
        string winnerName,
        string loserId,
        string loserName,
        int winnerRatingDelta,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Ensures a row exists (default rating 1000), updates display name when non-empty and adds delta to rating only
    /// (wins/losses unchanged); returns the updated record.
    /// </summary>
    Task<DuelRatingRecord> AddRatingAsync(
        string playerId,
        string displayName,
        int delta,
        CancellationToken cancellationToken = default);
}
