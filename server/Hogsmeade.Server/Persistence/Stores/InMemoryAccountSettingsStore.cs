using Hogsmeade.Server.Persistence.Entities;

namespace Hogsmeade.Server.Persistence.Stores;

public sealed class InMemoryAccountSettingsStore(InMemoryEconomyDatabase database) : IAccountSettingsStore
{
    public async Task<AccountSettingsSnapshot> GetAsync(Guid playerId, CancellationToken cancellationToken = default)
    {
        using var _ = await database.LockPlayerAsync(playerId, cancellationToken);
        var account = GetOrCreateAccount(playerId);
        return ToSnapshot(account);
    }

    public async Task<AccountSettingsWriteResult> UpdateAsync(
        Guid playerId,
        string settingsJson,
        string equippedCosmeticsJson,
        IReadOnlyCollection<string> requiredOwnedItemIds,
        CancellationToken cancellationToken = default)
    {
        using var _ = await database.LockPlayerAsync(playerId, cancellationToken);
        var missing = requiredOwnedItemIds.FirstOrDefault(itemId =>
            !database.Inventory.TryGetValue((playerId, itemId), out var item) || item.Quantity <= 0);
        if (missing is not null)
        {
            return new AccountSettingsWriteResult(false, null, missing);
        }

        var account = GetOrCreateAccount(playerId);
        account.SettingsJson = settingsJson;
        account.EquippedCosmeticsJson = equippedCosmeticsJson;
        return new AccountSettingsWriteResult(true, ToSnapshot(account));
    }

    private Account GetOrCreateAccount(Guid playerId)
    {
        if (!database.Accounts.TryGetValue(playerId, out var account))
        {
            var now = PostgresTransactionRunner.UtcNow();
            account = new Account
            {
                Id = playerId,
                Provider = "dev",
                ExternalId = playerId.ToString("D"),
                DisplayName = "DevWizard",
                CreatedAtUtc = now,
                LastLoginAtUtc = now,
            };
            database.Accounts[playerId] = account;
        }

        return account;
    }

    private static AccountSettingsSnapshot ToSnapshot(Account account) =>
        new(
            account.Id,
            string.IsNullOrWhiteSpace(account.SettingsJson) ? "{}" : account.SettingsJson,
            string.IsNullOrWhiteSpace(account.EquippedCosmeticsJson) ? "{}" : account.EquippedCosmeticsJson,
            account.LastLoginAtUtc ?? account.CreatedAtUtc);
}
