using Hogsmeade.Server.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hogsmeade.Server.Persistence.Stores;

public sealed class EfAccountSettingsStore(
    IDbContextFactory<HogsmeadeDbContext> contextFactory,
    ILogger<EfAccountSettingsStore>? logger = null) : IAccountSettingsStore
{
    public Task<AccountSettingsSnapshot> GetAsync(Guid playerId, CancellationToken cancellationToken = default)
    {
        return PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
        {
            var account = await LockAccountForUpdateAsync(db, playerId, ct);
            if (account is null)
            {
                await EfEconomyStore.EnsureAccountAsync(db, playerId, null, PostgresTransactionRunner.UtcNow(), ct);
                account = await LockAccountForUpdateAsync(db, playerId, ct)
                    ?? await db.Accounts.FindAsync([playerId], ct);
                await db.SaveChangesAsync(ct);
            }

            return ToSnapshot(account!);
        }, logger, cancellationToken);
    }

    public Task<AccountSettingsWriteResult> UpdateAsync(
        Guid playerId,
        string settingsJson,
        string equippedCosmeticsJson,
        IReadOnlyCollection<string> requiredOwnedItemIds,
        CancellationToken cancellationToken = default)
    {
        return PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
        {
            var account = await LockAccountForUpdateAsync(db, playerId, ct);
            if (account is null)
            {
                await EfEconomyStore.EnsureAccountAsync(db, playerId, null, PostgresTransactionRunner.UtcNow(), ct);
                account = await LockAccountForUpdateAsync(db, playerId, ct)
                    ?? await db.Accounts.FindAsync([playerId], ct);
            }

            if (requiredOwnedItemIds.Count > 0)
            {
                var ownedIds = await db.InventoryItems
                    .AsNoTracking()
                    .Where(x => x.PlayerId == playerId && x.Quantity > 0 && requiredOwnedItemIds.Contains(x.ItemId))
                    .Select(x => x.ItemId)
                    .ToArrayAsync(ct);
                var ownedSet = new HashSet<string>(ownedIds, StringComparer.Ordinal);
                var missing = requiredOwnedItemIds.FirstOrDefault(x => !ownedSet.Contains(x));
                if (missing is not null)
                {
                    return new AccountSettingsWriteResult(false, null, missing);
                }
            }

            account!.SettingsJson = settingsJson;
            account.EquippedCosmeticsJson = equippedCosmeticsJson;
            await db.SaveChangesAsync(ct);
            return new AccountSettingsWriteResult(true, ToSnapshot(account));
        }, logger, cancellationToken);
    }

    private static Task<Account?> LockAccountForUpdateAsync(HogsmeadeDbContext db, Guid playerId, CancellationToken cancellationToken) =>
        db.Accounts
            .FromSqlInterpolated($"SELECT * FROM accounts WHERE id = {playerId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);

    private static AccountSettingsSnapshot ToSnapshot(Account account) =>
        new(
            account.Id,
            string.IsNullOrWhiteSpace(account.SettingsJson) ? "{}" : account.SettingsJson,
            string.IsNullOrWhiteSpace(account.EquippedCosmeticsJson) ? "{}" : account.EquippedCosmeticsJson,
            account.LastLoginAtUtc ?? account.CreatedAtUtc);
}
