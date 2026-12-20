using Hogsmeade.Server.Modules.Duels;
using Hogsmeade.Server.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hogsmeade.Server.Persistence.Stores;

public sealed class EfDuelRatingStore(
    IDbContextFactory<HogsmeadeDbContext> contextFactory,
    ILogger<EfDuelRatingStore>? logger = null) : IDuelRatingStore
{
    private const int MaxNameLength = 64;

    public async Task<DuelRatingRecord?> GetAsync(string playerId, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var row = await db.DuelRatings
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.PlayerId == playerId, cancellationToken)
            .ConfigureAwait(false);
        return row is null ? null : ToRecord(row);
    }

    public async Task<IReadOnlyList<DuelRatingRecord>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await db.DuelRatings
            .AsNoTracking()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var records = new List<DuelRatingRecord>(rows.Count);
        foreach (var row in rows)
        {
            records.Add(ToRecord(row));
        }

        return records;
    }

    public Task<DuelRatingRecord> EnsureAsync(string playerId, string displayName, CancellationToken cancellationToken = default)
    {
        return PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
        {
            var clampedName = ClampName(displayName);
            var row = await db.DuelRatings
                .SingleOrDefaultAsync(x => x.PlayerId == playerId, ct)
                .ConfigureAwait(false);
            var now = PostgresTransactionRunner.UtcNow();
            if (row is null)
            {
                row = new DuelRating
                {
                    PlayerId = playerId,
                    DisplayName = clampedName,
                    Rating = DuelService.DefaultRating,
                    Wins = 0,
                    Losses = 0,
                    UpdatedAtUtc = now,
                };
                db.DuelRatings.Add(row);
            }
            else if (!string.IsNullOrEmpty(clampedName)
                && !string.Equals(row.DisplayName, clampedName, StringComparison.Ordinal))
            {
                row.DisplayName = clampedName;
                row.UpdatedAtUtc = now;
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return ToRecord(row);
        }, logger, cancellationToken);
    }

    public Task<(DuelRatingRecord Winner, DuelRatingRecord Loser)> RecordResultAsync(
        string winnerId,
        string winnerName,
        string loserId,
        string loserName,
        int winnerRatingDelta,
        CancellationToken cancellationToken = default)
    {
        return PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
        {
            var clampedWinnerName = ClampName(winnerName);
            var clampedLoserName = ClampName(loserName);
            var now = PostgresTransactionRunner.UtcNow();

            var rowsById = new Dictionary<string, DuelRating>(StringComparer.Ordinal);
            var orderedIds = new[] { winnerId, loserId }
                .Distinct(StringComparer.Ordinal)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToArray();

            foreach (var id in orderedIds)
            {
                var row = await db.DuelRatings
                    .FromSqlInterpolated($"SELECT * FROM duel_ratings WHERE player_id = {id} FOR UPDATE")
                    .SingleOrDefaultAsync(ct)
                    .ConfigureAwait(false);
                if (row is null)
                {
                    var name = string.Equals(id, winnerId, StringComparison.Ordinal)
                        ? clampedWinnerName
                        : clampedLoserName;
                    row = new DuelRating
                    {
                        PlayerId = id,
                        DisplayName = name,
                        Rating = DuelService.DefaultRating,
                        Wins = 0,
                        Losses = 0,
                        UpdatedAtUtc = now,
                    };
                    db.DuelRatings.Add(row);
                }

                rowsById[id] = row;
            }

            var winner = rowsById[winnerId];
            var loser = rowsById[loserId];

            if (!string.IsNullOrEmpty(clampedWinnerName)
                && !string.Equals(winner.DisplayName, clampedWinnerName, StringComparison.Ordinal))
            {
                winner.DisplayName = clampedWinnerName;
            }

            if (!string.IsNullOrEmpty(clampedLoserName)
                && !string.Equals(loser.DisplayName, clampedLoserName, StringComparison.Ordinal))
            {
                loser.DisplayName = clampedLoserName;
            }

            winner.Rating += winnerRatingDelta;
            winner.Wins += 1;
            winner.UpdatedAtUtc = now;
            loser.Losses += 1;
            loser.UpdatedAtUtc = now;

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return (ToRecord(winner), ToRecord(loser));
        }, logger, cancellationToken);
    }

    public Task<DuelRatingRecord> AddRatingAsync(
        string playerId,
        string displayName,
        int delta,
        CancellationToken cancellationToken = default)
    {
        return PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
        {
            var clampedName = ClampName(displayName);
            var now = PostgresTransactionRunner.UtcNow();
            var row = await db.DuelRatings
                .FromSqlInterpolated($"SELECT * FROM duel_ratings WHERE player_id = {playerId} FOR UPDATE")
                .SingleOrDefaultAsync(ct)
                .ConfigureAwait(false);
            if (row is null)
            {
                row = new DuelRating
                {
                    PlayerId = playerId,
                    DisplayName = clampedName,
                    Rating = DuelService.DefaultRating,
                    Wins = 0,
                    Losses = 0,
                    UpdatedAtUtc = now,
                };
                db.DuelRatings.Add(row);
            }
            else if (!string.IsNullOrEmpty(clampedName)
                && !string.Equals(row.DisplayName, clampedName, StringComparison.Ordinal))
            {
                row.DisplayName = clampedName;
            }

            row.Rating += delta;
            row.UpdatedAtUtc = now;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return ToRecord(row);
        }, logger, cancellationToken);
    }

    private static string ClampName(string? displayName)
    {
        if (string.IsNullOrEmpty(displayName))
        {
            return string.Empty;
        }

        return displayName.Length <= MaxNameLength ? displayName : displayName[..MaxNameLength];
    }

    private static DuelRatingRecord ToRecord(DuelRating row) =>
        new(row.PlayerId, row.DisplayName, row.Rating, row.Wins, row.Losses);
}
