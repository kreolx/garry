using System.Text.Json;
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

    Task<Account?> GetAccountAsync(
        Guid accountId,
        CancellationToken cancellationToken = default);

    Task<AccountProfileSaveResult> SaveProfileAsync(
        Guid accountId,
        string displayName,
        string gender,
        string faculty,
        IReadOnlyDictionary<string, string?> initialCosmetics,
        CancellationToken cancellationToken = default);

    Task<PasswordAccountRecord?> FindPasswordAccountAsync(
        string normalizedLogin,
        CancellationToken cancellationToken = default);

    Task UpdateLastLoginAsync(
        Guid accountId,
        CancellationToken cancellationToken = default);
}

public enum AccountProfileSaveStatus
{
    Saved,
    NotFound,
    FacultyConflict,
}

public sealed record AccountProfileSaveResult(AccountProfileSaveStatus Status, Account? Account = null);

public sealed record PasswordAccountRecord(Account Account, string PasswordHash);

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
                    if (!string.IsNullOrWhiteSpace(displayName) && string.IsNullOrEmpty(existing.Faculty))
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

    public async Task<Account?> GetAccountAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.Accounts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == accountId, cancellationToken);
    }

    public Task<AccountProfileSaveResult> SaveProfileAsync(
        Guid accountId,
        string displayName,
        string gender,
        string faculty,
        IReadOnlyDictionary<string, string?> initialCosmetics,
        CancellationToken cancellationToken = default)
    {
        return PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
        {
            var account = await db.Accounts.SingleOrDefaultAsync(x => x.Id == accountId, ct);
            if (account is null)
            {
                return new AccountProfileSaveResult(AccountProfileSaveStatus.NotFound);
            }

            if (!string.IsNullOrEmpty(account.Faculty) && account.Faculty != faculty)
            {
                return new AccountProfileSaveResult(AccountProfileSaveStatus.FacultyConflict);
            }

            var firstAssignment = string.IsNullOrEmpty(account.Faculty);
            account.DisplayName = displayName;
            account.Gender = gender;
            account.Faculty = faculty;
            if (firstAssignment)
            {
                ApplyInitialCosmetics(account, initialCosmetics);
            }

            await db.SaveChangesAsync(ct);
            return new AccountProfileSaveResult(AccountProfileSaveStatus.Saved, account);
        }, logger: null, cancellationToken);
    }

    public async Task<PasswordAccountRecord?> FindPasswordAccountAsync(
        string normalizedLogin,
        CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var account = await db.Accounts
            .AsNoTracking()
            .SingleOrDefaultAsync(
                x => x.Provider == PasswordAuthConstants.ProviderName && x.ExternalId == normalizedLogin,
                cancellationToken);
        if (account is null || string.IsNullOrWhiteSpace(account.PasswordHash))
        {
            return null;
        }

        return new PasswordAccountRecord(account, account.PasswordHash);
    }

    public Task UpdateLastLoginAsync(
        Guid accountId,
        CancellationToken cancellationToken = default)
    {
        return PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
        {
            var account = await db.Accounts.SingleOrDefaultAsync(x => x.Id == accountId, ct);
            if (account is not null)
            {
                account.LastLoginAtUtc = PostgresTransactionRunner.UtcNow();
                await db.SaveChangesAsync(ct);
            }

            return true;
        }, logger: null, cancellationToken);
    }

    internal static void ApplyInitialCosmetics(Account account, IReadOnlyDictionary<string, string?> initialCosmetics)
    {
        Dictionary<string, string> equipped;
        try
        {
            equipped = JsonSerializer.Deserialize<Dictionary<string, string>>(account.EquippedCosmeticsJson) ?? new(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            equipped = new Dictionary<string, string>(StringComparer.Ordinal);
        }

        foreach (var (slot, itemId) in initialCosmetics)
        {
            if (string.IsNullOrEmpty(itemId))
            {
                equipped.Remove(slot);
            }
            else
            {
                equipped[slot] = itemId;
            }
        }

        account.EquippedCosmeticsJson = JsonSerializer.Serialize(equipped);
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
                if (!string.IsNullOrWhiteSpace(displayName) && string.IsNullOrEmpty(existing.Faculty))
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
                    if (!string.IsNullOrWhiteSpace(displayName) && string.IsNullOrEmpty(candidate.Faculty))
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

    public async Task<Account?> GetAccountAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return database.Accounts.GetValueOrDefault(accountId);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AccountProfileSaveResult> SaveProfileAsync(
        Guid accountId,
        string displayName,
        string gender,
        string faculty,
        IReadOnlyDictionary<string, string?> initialCosmetics,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!database.Accounts.TryGetValue(accountId, out var account))
            {
                return new AccountProfileSaveResult(AccountProfileSaveStatus.NotFound);
            }

            if (!string.IsNullOrEmpty(account.Faculty) && account.Faculty != faculty)
            {
                return new AccountProfileSaveResult(AccountProfileSaveStatus.FacultyConflict);
            }

            var firstAssignment = string.IsNullOrEmpty(account.Faculty);
            account.DisplayName = displayName;
            account.Gender = gender;
            account.Faculty = faculty;
            if (firstAssignment)
            {
                EfAccountStore.ApplyInitialCosmetics(account, initialCosmetics);
            }

            return new AccountProfileSaveResult(AccountProfileSaveStatus.Saved, account);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<PasswordAccountRecord?> FindPasswordAccountAsync(
        string normalizedLogin,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            foreach (var candidate in database.Accounts.Values)
            {
                if (string.Equals(candidate.Provider, PasswordAuthConstants.ProviderName, StringComparison.Ordinal)
                    && string.Equals(candidate.ExternalId, normalizedLogin, StringComparison.Ordinal))
                {
                    return string.IsNullOrWhiteSpace(candidate.PasswordHash)
                        ? null
                        : new PasswordAccountRecord(candidate, candidate.PasswordHash);
                }
            }

            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task UpdateLastLoginAsync(
        Guid accountId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (database.Accounts.TryGetValue(accountId, out var account))
            {
                account.LastLoginAtUtc = PostgresTransactionRunner.UtcNow();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public Account SeedPasswordAccount(string rawLogin, string displayName, string passwordHash)
    {
        if (!PasswordAuthService.TryNormalizeLogin(rawLogin, out var normalizedLogin))
        {
            throw new ArgumentException("Login is invalid.", nameof(rawLogin));
        }

        if (string.IsNullOrWhiteSpace(passwordHash))
        {
            throw new ArgumentException("Password hash must not be empty.", nameof(passwordHash));
        }

        _gate.Wait();
        try
        {
            if (_externalIndex.ContainsKey((PasswordAuthConstants.ProviderName, normalizedLogin))
                || database.Accounts.Values.Any(x =>
                    string.Equals(x.Provider, PasswordAuthConstants.ProviderName, StringComparison.Ordinal)
                    && string.Equals(x.ExternalId, normalizedLogin, StringComparison.Ordinal)))
            {
                throw new InvalidOperationException($"Password account '{normalizedLogin}' already exists.");
            }

            var account = new Account
            {
                Id = Guid.NewGuid(),
                Provider = PasswordAuthConstants.ProviderName,
                ExternalId = normalizedLogin,
                DisplayName = EfAccountStore.NormalizeDisplayName(displayName),
                PasswordHash = passwordHash,
                CreatedAtUtc = PostgresTransactionRunner.UtcNow(),
                LastLoginAtUtc = null,
            };
            database.Accounts[account.Id] = account;
            _externalIndex[(PasswordAuthConstants.ProviderName, normalizedLogin)] = account.Id;
            return account;
        }
        finally
        {
            _gate.Release();
        }
    }
}
