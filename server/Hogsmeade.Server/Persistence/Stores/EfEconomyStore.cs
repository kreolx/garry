using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hogsmeade.Server.Persistence.Stores;

public sealed class EfEconomyStore(
    IDbContextFactory<HogsmeadeDbContext> contextFactory,
    ILogger<EfEconomyStore>? logger = null) : IEconomyStore
{
    public Task<WalletDto> EnsureWalletAsync(Guid playerId, string? displayName = null, CancellationToken cancellationToken = default)
    {
        return PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
        {
            var existing = await db.Wallets.AsNoTracking().SingleOrDefaultAsync(x => x.PlayerId == playerId, ct);
            if (existing is not null)
            {
                return InMemoryEconomyDatabase.ToDto(existing);
            }

            var now = PostgresTransactionRunner.UtcNow();
            await EnsureAccountAsync(db, playerId, displayName, now, ct);
            var wallet = InMemoryEconomyDatabase.CreateZeroWallet(playerId, now);
            db.Wallets.Add(wallet);
            await db.SaveChangesAsync(ct);
            return InMemoryEconomyDatabase.ToDto(wallet);
        }, logger, cancellationToken);
    }

    public Task EnsureItemsAsync(Guid playerId, IReadOnlyList<string> itemIds, CancellationToken cancellationToken = default)
    {
        return PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
        {
            var now = PostgresTransactionRunner.UtcNow();
            await EnsureAccountAsync(db, playerId, null, now, ct);
            var uniqueIds = itemIds.Distinct(StringComparer.Ordinal).ToArray();
            var existing = await db.InventoryItems
                .Where(x => x.PlayerId == playerId && uniqueIds.Contains(x.ItemId))
                .ToDictionaryAsync(x => x.ItemId, StringComparer.Ordinal, ct);
            foreach (var itemId in uniqueIds)
            {
                if (existing.TryGetValue(itemId, out var item))
                {
                    if (item.Quantity <= 0)
                    {
                        item.Quantity = 1;
                        item.UpdatedAtUtc = now;
                    }
                    continue;
                }

                db.InventoryItems.Add(new InventoryItem
                {
                    Id = Guid.NewGuid(),
                    PlayerId = playerId,
                    ItemId = itemId,
                    Quantity = 1,
                    AcquiredAtUtc = now,
                    UpdatedAtUtc = now,
                });
            }

            await db.SaveChangesAsync(ct);
            return true;
        }, logger, cancellationToken);
    }

    public Task<PurchaseResultDto> PurchaseAsync(
        Guid playerId,
        ShopItemDto item,
        uint quantity,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        return ExecuteEconomyMutationAsync(
            playerId,
            idempotencyKey,
            item.ItemId,
            (wallet, existing, inventoryQty, now) => EconomyDomain.DecidePurchase(
                playerId,
                item,
                quantity,
                idempotencyKey,
                new EconomySnapshot(wallet, existing, inventoryQty),
                now),
            cancellationToken);
    }

    public Task<RedeemResultDto> RedeemAsync(
        Guid playerId,
        ShopItemDto item,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        return ExecuteEconomyMutationAsync(
            playerId,
            idempotencyKey,
            item.ItemId,
            (wallet, existing, inventoryQty, now) => EconomyDomain.DecideRedeem(
                playerId,
                item,
                idempotencyKey,
                new EconomySnapshot(wallet, existing, inventoryQty),
                now),
            cancellationToken);
    }

    public Task<ConsumeResultDto> ConsumeAsync(
        Guid playerId,
        ShopItemDto item,
        uint quantity,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        return ExecuteEconomyMutationAsync(
            playerId,
            idempotencyKey,
            item.ItemId,
            (wallet, existing, inventoryQty, now) => EconomyDomain.DecideConsume(
                playerId,
                item,
                quantity,
                idempotencyKey,
                new EconomySnapshot(wallet, existing, inventoryQty),
                now),
            cancellationToken);
    }

    public Task<SpendResultDto> SpendAsync(
        Guid playerId,
        SpendRequestDto request,
        CancellationToken cancellationToken = default)
    {
        return ExecuteEconomyMutationAsync(
            playerId,
            request.IdempotencyKey,
            null,
            (wallet, existing, inventoryQty, now) => EconomyDomain.DecideSpend(
                playerId,
                request,
                new EconomySnapshot(wallet, existing, inventoryQty),
                now),
            cancellationToken);
    }

    public Task<AwardTicketsResultDto> AwardTicketsAsync(
        Guid playerId,
        AwardTicketsRequestDto request,
        CancellationToken cancellationToken = default)
    {
        return ExecuteEconomyMutationAsync(
            playerId,
            request.IdempotencyKey,
            null,
            (wallet, existing, inventoryQty, now) => EconomyDomain.DecideAwardTickets(
                playerId,
                request,
                new EconomySnapshot(wallet, existing, inventoryQty),
                now),
            cancellationToken);
    }

    public Task<AwardTicketsResultDto> GrantAsync(
        Guid playerId,
        GrantRequestDto request,
        CancellationToken cancellationToken = default)
    {
        return ExecuteEconomyMutationAsync(
            playerId,
            request.IdempotencyKey,
            null,
            (wallet, existing, inventoryQty, now) => EconomyDomain.DecideGrant(
                playerId,
                request,
                new EconomySnapshot(wallet, existing, inventoryQty),
                now),
            cancellationToken);
    }

    public async Task<IReadOnlyList<InventoryItemDto>> GetInventoryAsync(Guid playerId, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.InventoryItems
            .AsNoTracking()
            .Where(x => x.PlayerId == playerId)
            .OrderBy(x => x.AcquiredAtUtc)
            .Select(x => new InventoryItemDto(x.Id, x.ItemId, x.Quantity, x.AcquiredAtUtc, x.UpdatedAtUtc))
            .ToArrayAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<LedgerEntryDto>> GetLedgerAsync(Guid playerId, int limit, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        var entries = await db.LedgerEntries
            .AsNoTracking()
            .Where(x => x.PlayerId == playerId)
            .OrderByDescending(x => x.CreatedAtUtc)
            .Take(limit)
            .ToArrayAsync(cancellationToken);

        return entries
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

        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.LedgerEntries
            .AsNoTracking()
            .Where(x => x.PlayerId == playerId && x.IdempotencyKey == idempotencyKey)
            .Select(x => new LedgerOperationDto(
                x.Id,
                x.IdempotencyKey,
                x.GalleonsDelta,
                x.TicketsDelta,
                x.Reason,
                x.ReferenceId,
                x.CreatedAtUtc))
            .SingleOrDefaultAsync(cancellationToken);
    }

    internal static async Task<Wallet?> LockWalletForUpdateAsync(HogsmeadeDbContext db, Guid playerId, CancellationToken cancellationToken)
    {
        return await db.Wallets
            .FromSqlInterpolated($"SELECT * FROM wallets WHERE player_id = {playerId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);
    }

    private async Task<T> ExecuteEconomyMutationAsync<T>(
        Guid playerId,
        string idempotencyKey,
        string? inventoryItemId,
        Func<WalletDto, LedgerEntry?, int, DateTimeOffset, EconomyDecision<T>> decide,
        CancellationToken cancellationToken)
        where T : class
    {
        return await PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
        {
            var now = PostgresTransactionRunner.UtcNow();
            var wallet = await LockWalletForUpdateAsync(db, playerId, ct);
            var existing = await db.LedgerEntries
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.PlayerId == playerId && x.IdempotencyKey == idempotencyKey, ct);

            InventoryItem? inventory = null;
            if (inventoryItemId is not null)
            {
                inventory = await db.InventoryItems
                    .SingleOrDefaultAsync(x => x.PlayerId == playerId && x.ItemId == inventoryItemId, ct);
            }

            var walletDto = wallet is null ? new WalletDto(playerId, 0, 0, 0, now) : InMemoryEconomyDatabase.ToDto(wallet);
            var decision = decide(walletDto, existing, inventory?.Quantity ?? 0, now);

            if (decision.Mutates)
            {
                if (wallet is null)
                {
                    await EnsureAccountAsync(db, playerId, null, now, ct);
                    db.Wallets.Add(InMemoryEconomyDatabase.CreateZeroWallet(playerId, now));
                    wallet = await db.Wallets.FindAsync([playerId], ct);
                }

                if (decision.UpdatedWallet is { } updated && wallet is not null)
                {
                    wallet.Galleons = updated.Galleons;
                    wallet.Tickets = updated.Tickets;
                    wallet.Version = updated.Version;
                    wallet.UpdatedAtUtc = updated.UpdatedAtUtc;
                }

                if (decision.InventoryDelta != 0 && inventoryItemId is not null)
                {
                    if (inventory is null)
                    {
                        db.InventoryItems.Add(new InventoryItem
                        {
                            Id = Guid.NewGuid(),
                            PlayerId = playerId,
                            ItemId = inventoryItemId,
                            Quantity = decision.InventoryDelta,
                            AcquiredAtUtc = now,
                            UpdatedAtUtc = now,
                        });
                    }
                    else
                    {
                        inventory.Quantity = checked(inventory.Quantity + decision.InventoryDelta);
                        inventory.UpdatedAtUtc = now;
                    }
                }

                db.LedgerEntries.Add(decision.NewLedgerEntry!);
                await db.SaveChangesAsync(ct);
            }

            return decision.Result;
        }, logger, cancellationToken);
    }

    internal static async Task EnsureAccountAsync(
        HogsmeadeDbContext db,
        Guid playerId,
        string? displayName,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var accountExists = await db.Accounts.AsNoTracking().AnyAsync(x => x.Id == playerId, cancellationToken);
        if (!accountExists)
        {
            db.Accounts.Add(new Account
            {
                Id = playerId,
                Provider = "dev",
                ExternalId = playerId.ToString("D"),
                DisplayName = displayName ?? "DevWizard",
                CreatedAtUtc = now,
                LastLoginAtUtc = now,
            });
        }
    }
}
