using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Persistence.Stores;

public sealed class EfEconomyStore(
    IDbContextFactory<HogsmeadeDbContext> contextFactory,
    ILogger<EfEconomyStore>? logger = null,
    IShopCatalog? catalog = null,
    IOptionsMonitor<ManaOptions>? manaOptions = null) : IEconomyStore
{
    private readonly IShopCatalog _catalog = catalog ?? new ServerShopCatalog();
    private readonly IOptionsMonitor<ManaOptions> _manaOptions = manaOptions ?? StaticManaOptionsMonitor.Default;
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
            var accountProvider = await db.Accounts
                .AsNoTracking()
                .Where(x => x.Id == playerId)
                .Select(x => x.Provider)
                .SingleOrDefaultAsync(ct);
            await EnsureAccountAsync(db, playerId, displayName, now, ct);
            var wallet = InMemoryEconomyDatabase.CreateZeroWallet(playerId, now);
            if (EconomyDomain.IsWelcomeBonusEligible(accountProvider))
            {
                wallet.Galleons = EconomyDomain.WelcomeBonusGalleons;
                wallet.Version = 1;
                db.Wallets.Add(wallet);
                db.LedgerEntries.Add(EconomyDomain.CreateWelcomeBonusLedgerEntry(
                    playerId,
                    InMemoryEconomyDatabase.ToDto(wallet),
                    now));
            }
            else
            {
                db.Wallets.Add(wallet);
            }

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
            (wallet, existing, inventoryQty, mana, now) => EconomyDomain.DecidePurchase(
                playerId,
                item,
                quantity,
                idempotencyKey,
                new EconomySnapshot(wallet, existing, inventoryQty),
                now),
            cancellationToken: cancellationToken);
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
            (wallet, existing, inventoryQty, mana, now) => EconomyDomain.DecideRedeem(
                playerId,
                item,
                idempotencyKey,
                new EconomySnapshot(wallet, existing, inventoryQty),
                now),
            cancellationToken: cancellationToken);
    }

    public Task<ConsumeResultDto> ConsumeAsync(
        Guid playerId,
        ShopItemDto item,
        uint quantity,
        string idempotencyKey,
        CancellationToken cancellationToken = default,
        ManaProgressionBonus? progressionBonus = null)
    {
        return ExecuteEconomyMutationAsync(
            playerId,
            idempotencyKey,
            item.ItemId,
            (wallet, existing, inventoryQty, mana, now) => EconomyDomain.DecideConsume(
                playerId,
                item,
                quantity,
                idempotencyKey,
                new EconomySnapshot(wallet, existing, inventoryQty, mana),
                now),
            withMana: item.ConsumeEffect?.ManaRestorePercent > 0,
            cancellationToken: cancellationToken,
            progressionBonus: progressionBonus);
    }

    public Task<ManaStoreState> GetManaStateAsync(Guid playerId, CancellationToken cancellationToken = default)
    {
        return PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
        {
            var now = PostgresTransactionRunner.UtcNow();
            var wallet = await LockWalletForUpdateAsync(db, playerId, ct);
            if (wallet is null)
            {
                await EnsureAccountAsync(db, playerId, null, now, ct);
                wallet = InMemoryEconomyDatabase.CreateZeroWallet(playerId, now);
                db.Wallets.Add(wallet);
                await db.SaveChangesAsync(ct);
            }

            var ownedItemIds = await db.InventoryItems
                .AsNoTracking()
                .Where(x => x.PlayerId == playerId && x.Quantity > 0)
                .Select(x => x.ItemId)
                .ToArrayAsync(ct);
            var equippedCosmeticsJson = await db.Accounts
                .AsNoTracking()
                .Where(x => x.Id == playerId)
                .Select(x => x.EquippedCosmeticsJson)
                .SingleOrDefaultAsync(ct);
            var equippedItemIds = EquippedCosmeticsParser.ParseEquippedItemIds(equippedCosmeticsJson);
            return new ManaStoreState(wallet.CurrentMana, wallet.ManaUpdatedAtUtc, ownedItemIds, equippedItemIds);
        }, logger, cancellationToken);
    }

    public Task<ManaSpendResultDto> SpendManaAsync(
        Guid playerId,
        int manaCost,
        CancellationToken cancellationToken = default,
        ManaProgressionBonus? progressionBonus = null)
    {
        return PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
        {
            var now = PostgresTransactionRunner.UtcNow();
            var wallet = await LockWalletForUpdateAsync(db, playerId, ct);
            if (wallet is null)
            {
                await EnsureAccountAsync(db, playerId, null, now, ct);
                wallet = InMemoryEconomyDatabase.CreateZeroWallet(playerId, now);
                db.Wallets.Add(wallet);
                await db.SaveChangesAsync(ct);
            }

            var maxMana = await ComputeMaxManaAsync(db, playerId, progressionBonus, ct);
            var regenerationPercentPerMinute = ManaDomain.AddRegenerationBonus(
                _manaOptions.CurrentValue.ResolveRegenerationPercentPerMinute(),
                progressionBonus);
            var current = ManaDomain.ApplyRegeneration(
                wallet.CurrentMana,
                maxMana,
                wallet.ManaUpdatedAtUtc,
                now,
                regenerationPercentPerMinute);
            var mana = new ManaStateDto(current, maxMana, regenerationPercentPerMinute);
            if (manaCost <= 0)
            {
                return new ManaSpendResultDto(false, ErrorCode.InvalidPayload, mana, "Стоимость заклинания должна быть положительной.");
            }

            if (current < manaCost)
            {
                return new ManaSpendResultDto(false, ErrorCode.InsufficientMana, mana, "Недостаточно манны для заклинания.");
            }

            wallet.CurrentMana = current - manaCost;
            wallet.ManaUpdatedAtUtc = now;
            await db.SaveChangesAsync(ct);
            return new ManaSpendResultDto(
                true,
                ErrorCode.Unspecified,
                new ManaStateDto(wallet.CurrentMana, maxMana, regenerationPercentPerMinute));
        }, logger, cancellationToken);
    }

    public Task<ManaStateDto> RestoreManaAsync(
        Guid playerId,
        double percentOfMax,
        CancellationToken cancellationToken = default,
        ManaProgressionBonus? progressionBonus = null)
    {
        return PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
        {
            var now = PostgresTransactionRunner.UtcNow();
            var wallet = await LockWalletForUpdateAsync(db, playerId, ct);
            if (wallet is null)
            {
                await EnsureAccountAsync(db, playerId, null, now, ct);
                wallet = InMemoryEconomyDatabase.CreateZeroWallet(playerId, now);
                db.Wallets.Add(wallet);
                await db.SaveChangesAsync(ct);
            }

            var maxMana = await ComputeMaxManaAsync(db, playerId, progressionBonus, ct);
            var regenerationPercentPerMinute = ManaDomain.AddRegenerationBonus(
                _manaOptions.CurrentValue.ResolveRegenerationPercentPerMinute(),
                progressionBonus);
            var current = ManaDomain.ApplyRegeneration(
                wallet.CurrentMana,
                maxMana,
                wallet.ManaUpdatedAtUtc,
                now,
                regenerationPercentPerMinute);
            var percent = double.IsFinite(percentOfMax) ? Math.Max(0, percentOfMax) : 0;
            var updated = Math.Min(maxMana, current + maxMana * percent / 100.0);
            wallet.CurrentMana = updated;
            wallet.ManaUpdatedAtUtc = now;
            await db.SaveChangesAsync(ct);
            return new ManaStateDto(updated, maxMana, regenerationPercentPerMinute);
        }, logger, cancellationToken);
    }

    private async Task<double> ComputeMaxManaAsync(
        HogsmeadeDbContext db,
        Guid playerId,
        ManaProgressionBonus? progressionBonus,
        CancellationToken cancellationToken)
    {
        var ownedItemIds = await db.InventoryItems
            .AsNoTracking()
            .Where(x => x.PlayerId == playerId && x.Quantity > 0)
            .Select(x => x.ItemId)
            .ToArrayAsync(cancellationToken);
        var equippedCosmeticsJson = await db.Accounts
            .AsNoTracking()
            .Where(x => x.Id == playerId)
            .Select(x => x.EquippedCosmeticsJson)
            .SingleOrDefaultAsync(cancellationToken);
        var equippedItemIds = EquippedCosmeticsParser.ParseEquippedItemIds(equippedCosmeticsJson);
        return ManaDomain.ComputeMaxMana(ownedItemIds, equippedItemIds, _catalog, progressionBonus);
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
            (wallet, existing, inventoryQty, mana, now) => EconomyDomain.DecideSpend(
                playerId,
                request,
                new EconomySnapshot(wallet, existing, inventoryQty),
                now),
            cancellationToken: cancellationToken);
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
            (wallet, existing, inventoryQty, mana, now) => EconomyDomain.DecideAwardTickets(
                playerId,
                request,
                new EconomySnapshot(wallet, existing, inventoryQty),
                now),
            cancellationToken: cancellationToken);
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
            (wallet, existing, inventoryQty, mana, now) => EconomyDomain.DecideGrant(
                playerId,
                request,
                new EconomySnapshot(wallet, existing, inventoryQty),
                now),
            cancellationToken: cancellationToken);
    }

    public Task<bool> GrantItemAsync(
        Guid playerId,
        string itemId,
        int quantity,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        return PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
        {
            var now = PostgresTransactionRunner.UtcNow();
            await LockWalletForUpdateAsync(db, playerId, ct);
            var existingEntry = await db.LedgerEntries
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.PlayerId == playerId && x.IdempotencyKey == idempotencyKey, ct);
            if (existingEntry is not null)
            {
                return true;
            }

            await EnsureAccountAsync(db, playerId, null, now, ct);
            var inventory = await db.InventoryItems
                .SingleOrDefaultAsync(x => x.PlayerId == playerId && x.ItemId == itemId, ct);
            if (inventory is null)
            {
                db.InventoryItems.Add(new InventoryItem
                {
                    Id = Guid.NewGuid(),
                    PlayerId = playerId,
                    ItemId = itemId,
                    Quantity = quantity,
                    AcquiredAtUtc = now,
                    UpdatedAtUtc = now,
                });
            }
            else
            {
                inventory.Quantity = checked(inventory.Quantity + quantity);
                inventory.UpdatedAtUtc = now;
            }

            db.LedgerEntries.Add(new LedgerEntry
            {
                Id = Guid.NewGuid(),
                PlayerId = playerId,
                IdempotencyKey = idempotencyKey,
                GalleonsDelta = 0,
                TicketsDelta = 0,
                Reason = "grant_item",
                ReferenceId = itemId,
                CreatedAtUtc = now,
            });
            await db.SaveChangesAsync(ct);
            return true;
        }, logger, cancellationToken);
    }

    public async Task<IReadOnlyList<InventoryItemDto>> GetInventoryAsync(Guid playerId, CancellationToken cancellationToken = default)
    {
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken);
        return await db.InventoryItems
            .AsNoTracking()
            .Where(x => x.PlayerId == playerId && x.Quantity > 0)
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
        Func<WalletDto, LedgerEntry?, int, ManaEconomySnapshot?, DateTimeOffset, EconomyDecision<T>> decide,
        bool withMana = false,
        CancellationToken cancellationToken = default,
        ManaProgressionBonus? progressionBonus = null)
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
            ManaEconomySnapshot? mana = null;
            if (withMana && wallet is not null)
            {
                var maxMana = await ComputeMaxManaAsync(db, playerId, progressionBonus, ct);
                mana = new ManaEconomySnapshot(
                    wallet.CurrentMana,
                    wallet.ManaUpdatedAtUtc,
                    maxMana,
                    ManaDomain.AddRegenerationBonus(
                        _manaOptions.CurrentValue.ResolveRegenerationPercentPerMinute(),
                        progressionBonus));
            }

            var decision = decide(walletDto, existing, inventory?.Quantity ?? 0, mana, now);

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

                if (decision.Mana is { } manaMutation && wallet is not null)
                {
                    wallet.CurrentMana = manaMutation.CurrentMana;
                    wallet.ManaUpdatedAtUtc = manaMutation.UpdatedAtUtc;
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
