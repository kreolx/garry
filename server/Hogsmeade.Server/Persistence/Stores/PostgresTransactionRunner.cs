using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Hogsmeade.Server.Persistence.Stores;

internal static class PostgresTransactionRunner
{
    private const int MaxAttempts = 12;

    public static DateTimeOffset UtcNow()
    {
        var now = DateTimeOffset.UtcNow;
        return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    }

    public static async Task<T> ExecuteAsync<T>(
        IDbContextFactory<HogsmeadeDbContext> contextFactory,
        Func<HogsmeadeDbContext, CancellationToken, Task<T>> operation,
        ILogger? logger,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
                await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
                var result = await operation(db, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return result;
            }
            catch (Exception ex) when (attempt < MaxAttempts && IsRetryableConflict(ex))
            {
                logger?.LogDebug(ex, "Retrying PostgreSQL economy transaction after conflict (attempt {Attempt}/{MaxAttempts}).", attempt, MaxAttempts);
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(25 * attempt, 200)), cancellationToken);
            }
        }
    }

    public static bool IsRetryableConflict(Exception exception) =>
        IsUniqueViolation(exception)
        || exception is DbUpdateConcurrencyException
        || HasSqlState(exception, Npgsql.PostgresErrorCodes.SerializationFailure)
        || HasSqlState(exception, Npgsql.PostgresErrorCodes.DeadlockDetected);

    public static bool IsUniqueViolation(Exception exception, string? constraintName = null)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException pg
                && pg.SqlState == Npgsql.PostgresErrorCodes.UniqueViolation
                && (constraintName is null || string.Equals(pg.ConstraintName, constraintName, StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasSqlState(Exception exception, string sqlState)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException pg && pg.SqlState == sqlState)
            {
                return true;
            }
        }

        return false;
    }
}
