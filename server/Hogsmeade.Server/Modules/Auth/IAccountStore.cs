using Hogsmeade.Server.Persistence;
using Hogsmeade.Server.Persistence.Entities;
using Hogsmeade.Server.Persistence.Stores;
using Microsoft.EntityFrameworkCore;

namespace Hogsmeade.Server.Modules.Auth;

public interface IAccountStore
{
    Task<Account> ResolveExternalAccountAsync(
        string provider,
        string externalId,
        string? displayName,
        CancellationToken cancellationToken = default);

    Task<Account?> UpdateDisplayNameAsync(
        Guid accountId,
        string displayName,
        CancellationToken cancellationToken = default);
}

public sealed class EfAccountStore(IDbContextFactory<HogsmeadeDbContext> contextFactory) : IAccountStore
{
    private const string AccountProviderExternalIdIndex = "ix_accounts_provider_external_id";

    public async Task<Account> ResolveExternalAccountAsync(
        string provider,
        string externalId,
        string? displayName,
        CancellationToken cancellationToken = default)
    {
        var normalizedName = NormalizeDisplayName(displayName);
        var now = PostgresTransactionRunner.UtcNow();

        try
        {
            return await PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
            {
                var existing = await db.Accounts
                    .SingleOrDefaultAsync(x => x.Provider == provider && x.ExternalId == externalId, ct);
                if (existing is not null)
                {
                    if (!string.IsNullOrWhiteSpace(displayName))
                    {
                        existing.DisplayName = normalizedName;
                    }
                    existing.LastLoginAtUtc = now;
                    await db.SaveChangesAsync(ct);
                    return existing;
                }

                var account = new Account
                {
                    Id = Guid.NewGuid(),
                    Provider = provider,
                    ExternalId = externalId,
                    DisplayName = normalizedName,
                    CreatedAtUtc = now,
                    LastLoginAtUtc = now,
                };
                db.Accounts.Add(account);
                await db.SaveChangesAsync(ct);
                return account;
            }, logger: null, cancellationToken);
        }
        catch (DbUpdateException ex) when (PostgresTransactionRunner.IsUniqueViolation(ex, AccountProviderExternalIdIndex))
        {
            await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
            return await db.Accounts
                .AsNoTracking()
                .SingleAsync(x => x.Provider == provider && x.ExternalId == externalId, cancellationToken);
        }
    }

    public Task<Account?> UpdateDisplayNameAsync(
        Guid accountId,
        string displayName,
        CancellationToken cancellationToken = default)
    {
        return PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
        {
            var account = await db.Accounts.SingleOrDefaultAsync(x => x.Id == accountId, ct);
            if (account is null)
            {
                return null;
            }

            account.DisplayName = displayName;
            await db.SaveChangesAsync(ct);
            return account;
        }, logger: null, cancellationToken);
    }

    internal static string NormalizeDisplayName(string? displayName)
    {
        var trimmed = displayName?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return "Волшебник";
        }

        return trimmed.Length <= 64 ? trimmed : trimmed[..64];
    }
}

public sealed class InMemoryAccountStore(InMemoryEconomyDatabase database) : IAccountStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<(string Provider, string ExternalId), Guid> _externalIndex = new();

    public async Task<Account> ResolveExternalAccountAsync(
        string provider,
        string externalId,
        string? displayName,
        CancellationToken cancellationToken = default)
    {
        var normalizedName = EfAccountStore.NormalizeDisplayName(displayName);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var now = PostgresTransactionRunner.UtcNow();
            if (_externalIndex.TryGetValue((provider, externalId), out var existingId)
                && database.Accounts.TryGetValue(existingId, out var existing))
            {
                if (!string.IsNullOrWhiteSpace(displayName))
                {
                    existing.DisplayName = normalizedName;
                }
                existing.LastLoginAtUtc = now;
                return existing;
            }

            foreach (var candidate in database.Accounts.Values)
            {
                if (string.Equals(candidate.Provider, provider, StringComparison.Ordinal)
                    && string.Equals(candidate.ExternalId, externalId, StringComparison.Ordinal))
                {
                    _externalIndex[(provider, externalId)] = candidate.Id;
                    if (!string.IsNullOrWhiteSpace(displayName))
                    {
                        candidate.DisplayName = normalizedName;
                    }
                    candidate.LastLoginAtUtc = now;
                    return candidate;
                }
            }

            var account = new Account
            {
                Id = Guid.NewGuid(),
                Provider = provider,
                ExternalId = externalId,
                DisplayName = normalizedName,
                CreatedAtUtc = now,
                LastLoginAtUtc = now,
            };
            database.Accounts[account.Id] = account;
            _externalIndex[(provider, externalId)] = account.Id;
            return account;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<Account?> UpdateDisplayNameAsync(
        Guid accountId,
        string displayName,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!database.Accounts.TryGetValue(accountId, out var account))
            {
                return null;
            }

            account.DisplayName = displayName;
            return account;
        }
        finally
        {
            _gate.Release();
        }
    }
}
