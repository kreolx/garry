using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Persistence.Entities;

namespace Hogsmeade.Server.Persistence.Stores;

public sealed class InMemoryEconomyStore(InMemoryEconomyDatabase database) : IEconomyStore
{
    public async Task<WalletDto> EnsureWalletAsync(Guid playerId, string? displayName = null, CancellationToken cancellationToken = default)
    {
        using var _ = await database.LockPlayerAsync(playerId, cancellationToken);
        var wallet = GetOrCreateWallet(playerId, displayName, PostgresTransactionRunner.UtcNow());
        return InMemoryEconomyDatabase.ToDto(wallet);
    }

    public async Task EnsureItemsAsync(Guid playerId, IReadOnlyList<string> itemIds, CancellationToken cancellationToken = default)
    {
        using var _ = await database.LockPlayerAsync(playerId, cancellationToken);
        var now = PostgresTransactionRunner.UtcNow();
        GetOrCreateWallet(playerId, null, now);
        foreach (var itemId in itemIds.Distinct(StringComparer.Ordinal))
        {
            var key = (playerId, itemId);
            if (database.Inventory.TryGetValue(key, out var existing) && existing.Quantity > 0)
            {
                continue;
            }

            database.Inventory[key] = new InventoryItem
            {
                Id = existing?.Id ?? Guid.NewGuid(),
                PlayerId = playerId,
                ItemId = itemId,
                Quantity = 1,
                AcquiredAtUtc = existing?.AcquiredAtUtc ?? now,
                UpdatedAtUtc = now,
            };
        }
    }

    public async Task<PurchaseResultDto> PurchaseAsync(
        Guid playerId,
        ShopItemDto item,
        uint quantity,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        using var _ = await database.LockPlayerAsync(playerId, cancellationToken);
        var now = PostgresTransactionRunner.UtcNow();
        var wallet = GetOrCreateWallet(playerId, null, now);
        database.LedgerByKey.TryGetValue((playerId, idempotencyKey), out var existing);
        var currentQuantity = database.Inventory.TryGetValue((playerId, item.ItemId), out var inventory) ? inventory.Quantity : 0;

        var decision = EconomyDomain.DecidePurchase(
            playerId,
            item,
            quantity,
            idempotencyKey,
            new EconomySnapshot(InMemoryEconomyDatabase.ToDto(wallet), existing, currentQuantity),
            now);

        Apply(playerId, item.ItemId, decision.UpdatedWallet, decision.InventoryDelta, decision.NewLedgerEntry, now);
        return decision.Result;
    }

    public async Task<RedeemResultDto> RedeemAsync(
        Guid playerId,
        ShopItemDto item,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        using var _ = await database.LockPlayerAsync(playerId, cancellationToken);
        var now = PostgresTransactionRunner.UtcNow();
        var wallet = GetOrCreateWallet(playerId, null, now);
        database.LedgerByKey.TryGetValue((playerId, idempotencyKey), out var existing);
        var currentQuantity = database.Inventory.TryGetValue((playerId, item.ItemId), out var inventory) ? inventory.Quantity : 0;

        var decision = EconomyDomain.DecideRedeem(
            playerId,
            item,
            idempotencyKey,
            new EconomySnapshot(InMemoryEconomyDatabase.ToDto(wallet), existing, currentQuantity),
            now);

        Apply(playerId, item.ItemId, decision.UpdatedWallet, decision.InventoryDelta, decision.NewLedgerEntry, now);
        return decision.Result;
    }

    public async Task<ConsumeResultDto> ConsumeAsync(
        Guid playerId,
        ShopItemDto item,
        uint quantity,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        using var _ = await database.LockPlayerAsync(playerId, cancellationToken);
        var now = PostgresTransactionRunner.UtcNow();
        var wallet = GetOrCreateWallet(playerId, null, now);
        database.LedgerByKey.TryGetValue((playerId, idempotencyKey), out var existing);
        var currentQuantity = database.Inventory.TryGetValue((playerId, item.ItemId), out var inventory) ? inventory.Quantity : 0;

        var decision = EconomyDomain.DecideConsume(
            playerId,
            item,
            quantity,
            idempotencyKey,
            new EconomySnapshot(InMemoryEconomyDatabase.ToDto(wallet), existing, currentQuantity),
            now);

        Apply(playerId, item.ItemId, decision.UpdatedWallet, decision.InventoryDelta, decision.NewLedgerEntry, now);
        return decision.Result;
    }

    public async Task<SpendResultDto> SpendAsync(
        Guid playerId,
        SpendRequestDto request,
        CancellationToken cancellationToken = default)
    {
        using var _ = await database.LockPlayerAsync(playerId, cancellationToken);
        var now = PostgresTransactionRunner.UtcNow();
        var wallet = GetOrCreateWallet(playerId, null, now);
        database.LedgerByKey.TryGetValue((playerId, request.IdempotencyKey), out var existing);

        var decision = EconomyDomain.DecideSpend(
            playerId,
            request,
            new EconomySnapshot(InMemoryEconomyDatabase.ToDto(wallet), existing, 0),
            now);

        Apply(playerId, null, decision.UpdatedWallet, 0, decision.NewLedgerEntry, now);
        return decision.Result;
    }

    public async Task<AwardTicketsResultDto> AwardTicketsAsync(
        Guid playerId,
        AwardTicketsRequestDto request,
        CancellationToken cancellationToken = default)
    {
        using var _ = await database.LockPlayerAsync(playerId, cancellationToken);
        var now = PostgresTransactionRunner.UtcNow();
        var wallet = GetOrCreateWallet(playerId, null, now);
        database.LedgerByKey.TryGetValue((playerId, request.IdempotencyKey), out var existing);

        var decision = EconomyDomain.DecideAwardTickets(
            playerId,
            request,
            new EconomySnapshot(InMemoryEconomyDatabase.ToDto(wallet), existing, 0),
            now);

        Apply(playerId, null, decision.UpdatedWallet, 0, decision.NewLedgerEntry, now);
        return decision.Result;
    }

    public async Task<AwardTicketsResultDto> GrantAsync(
        Guid playerId,
        GrantRequestDto request,
        CancellationToken cancellationToken = default)
    {
        using var _ = await database.LockPlayerAsync(playerId, cancellationToken);
        var now = PostgresTransactionRunner.UtcNow();
        var wallet = GetOrCreateWallet(playerId, null, now);
        database.LedgerByKey.TryGetValue((playerId, request.IdempotencyKey), out var existing);

        var decision = EconomyDomain.DecideGrant(
            playerId,
            request,
            new EconomySnapshot(InMemoryEconomyDatabase.ToDto(wallet), existing, 0),
            now);

        Apply(playerId, null, decision.UpdatedWallet, 0, decision.NewLedgerEntry, now);
        return decision.Result;
    }

    public async Task<IReadOnlyList<InventoryItemDto>> GetInventoryAsync(Guid playerId, CancellationToken cancellationToken = default)
    {
        using var _ = await database.LockPlayerAsync(playerId, cancellationToken);
        return database.Inventory.Values
            .Where(x => x.PlayerId == playerId)
            .OrderBy(x => x.AcquiredAtUtc)
            .Select(x => new InventoryItemDto(x.Id, x.ItemId, x.Quantity, x.AcquiredAtUtc, x.UpdatedAtUtc))
            .ToArray();
    }

    public async Task<IReadOnlyList<LedgerEntryDto>> GetLedgerAsync(Guid playerId, int limit, CancellationToken cancellationToken = default)
    {
        using var _ = await database.LockPlayerAsync(playerId, cancellationToken);
        return database.LedgerEntries
            .Where(x => x.PlayerId == playerId)
            .OrderByDescending(x => x.CreatedAtUtc)
            .Take(limit)
            .Select(x => new LedgerEntryDto(
                x.Id,
                x.GalleonsDelta,
                x.TicketsDelta,
                x.Reason,
                LedgerReceipt.ExtractItemId(x.ReferenceId),
                LedgerReceipt.ExtractDisplayReference(x.ReferenceId),
                x.CreatedAtUtc))
            .ToArray();
    }

    public async Task<LedgerOperationDto?> GetLedgerEntryByKeyAsync(Guid playerId, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(idempotencyKey))
        {
            return null;
        }

        using var _ = await database.LockPlayerAsync(playerId, cancellationToken);
        return database.LedgerByKey.TryGetValue((playerId, idempotencyKey), out var entry)
            ? new LedgerOperationDto(
                entry.Id,
                entry.IdempotencyKey,
                entry.GalleonsDelta,
                entry.TicketsDelta,
                entry.Reason,
                entry.ReferenceId,
                entry.CreatedAtUtc)
            : null;
    }

    private Wallet GetOrCreateWallet(Guid playerId, string? displayName, DateTimeOffset now)
    {
        if (!database.Accounts.ContainsKey(playerId))
        {
            database.Accounts[playerId] = new Account
            {
                Id = playerId,
                Provider = "dev",
                ExternalId = playerId.ToString("D"),
                DisplayName = displayName ?? "DevWizard",
                CreatedAtUtc = now,
                LastLoginAtUtc = now,
            };
        }

        if (!database.Wallets.TryGetValue(playerId, out var wallet))
        {
            wallet = InMemoryEconomyDatabase.CreateZeroWallet(playerId, now);
            database.Wallets[playerId] = wallet;
        }

        return wallet;
    }

    private void Apply(
        Guid playerId,
        string? itemId,
        WalletDto? updatedWallet,
        int inventoryDelta,
        LedgerEntry? entry,
        DateTimeOffset now)
    {
        if (entry is null)
        {
            return;
        }

        if (updatedWallet is not null)
        {
            var wallet = database.Wallets[playerId];
            wallet.Galleons = updatedWallet.Galleons;
            wallet.Tickets = updatedWallet.Tickets;
            wallet.Version = updatedWallet.Version;
            wallet.UpdatedAtUtc = updatedWallet.UpdatedAtUtc;
        }

        if (inventoryDelta != 0 && itemId is not null)
        {
            var key = (playerId, itemId);
            if (database.Inventory.TryGetValue(key, out var inventory))
            {
                inventory.Quantity = checked(inventory.Quantity + inventoryDelta);
                inventory.UpdatedAtUtc = now;
            }
            else
            {
                database.Inventory[key] = new InventoryItem
                {
                    Id = Guid.NewGuid(),
                    PlayerId = playerId,
                    ItemId = itemId,
                    Quantity = inventoryDelta,
                    AcquiredAtUtc = now,
                    UpdatedAtUtc = now,
                };
            }
        }

        database.LedgerByKey[(playerId, entry.IdempotencyKey)] = entry;
        database.LedgerEntries.Add(entry);
    }
}
