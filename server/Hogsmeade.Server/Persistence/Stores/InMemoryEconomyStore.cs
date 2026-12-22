using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Persistence.Entities;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Persistence.Stores;

public sealed class InMemoryEconomyStore(
    InMemoryEconomyDatabase database,
    IShopCatalog? catalog = null,
    IOptionsMonitor<ManaOptions>? manaOptions = null,
    TimeProvider? timeProvider = null) : IEconomyStore
{
    private readonly IShopCatalog _catalog = catalog ?? new ServerShopCatalog();
    private readonly IOptionsMonitor<ManaOptions> _manaOptions = manaOptions ?? StaticManaOptionsMonitor.Default;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private DateTimeOffset Now()
    {
        var now = _timeProvider.GetUtcNow();
        return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    }

    public async Task<WalletDto> EnsureWalletAsync(Guid playerId, string? displayName = null, CancellationToken cancellationToken = default)
    {
        using var _ = await database.LockPlayerAsync(playerId, cancellationToken);
        var wallet = GetOrCreateWallet(playerId, displayName, Now());
        return InMemoryEconomyDatabase.ToDto(wallet);
    }

    public async Task EnsureItemsAsync(Guid playerId, IReadOnlyList<string> itemIds, CancellationToken cancellationToken = default)
    {
        using var _ = await database.LockPlayerAsync(playerId, cancellationToken);
        var now = Now();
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
        var now = Now();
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
        var now = Now();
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
        CancellationToken cancellationToken = default,
        ManaProgressionBonus? progressionBonus = null)
    {
        using var _ = await database.LockPlayerAsync(playerId, cancellationToken);
        var now = Now();
        var wallet = GetOrCreateWallet(playerId, null, now);
        database.LedgerByKey.TryGetValue((playerId, idempotencyKey), out var existing);
        var currentQuantity = database.Inventory.TryGetValue((playerId, item.ItemId), out var inventory) ? inventory.Quantity : 0;

        var decision = EconomyDomain.DecideConsume(
            playerId,
            item,
            quantity,
            idempotencyKey,
            new EconomySnapshot(
                InMemoryEconomyDatabase.ToDto(wallet),
                existing,
                currentQuantity,
                CreateManaSnapshot(wallet, now, progressionBonus)),
            now);

        Apply(playerId, item.ItemId, decision.UpdatedWallet, decision.InventoryDelta, decision.NewLedgerEntry, now, decision.Mana);
        return decision.Result;
    }

    public async Task<ManaStoreState> GetManaStateAsync(Guid playerId, CancellationToken cancellationToken = default)
    {
        using var _ = await database.LockPlayerAsync(playerId, cancellationToken);
        var wallet = GetOrCreateWallet(playerId, null, Now());
        return new ManaStoreState(
            wallet.CurrentMana,
            wallet.ManaUpdatedAtUtc,
            GetOwnedItemIds(playerId),
            GetEquippedItemIds(playerId));
    }

    public async Task<ManaSpendResultDto> SpendManaAsync(
        Guid playerId,
        int manaCost,
        CancellationToken cancellationToken = default,
        ManaProgressionBonus? progressionBonus = null)
    {
        using var _ = await database.LockPlayerAsync(playerId, cancellationToken);
        var now = Now();
        var wallet = GetOrCreateWallet(playerId, null, now);
        var maxMana = ManaDomain.ComputeMaxMana(GetOwnedItemIds(playerId), GetEquippedItemIds(playerId), _catalog, progressionBonus);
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
        return new ManaSpendResultDto(
            true,
            ErrorCode.Unspecified,
            new ManaStateDto(wallet.CurrentMana, maxMana, regenerationPercentPerMinute));
    }

    public async Task<ManaStateDto> RestoreManaAsync(
        Guid playerId,
        double percentOfMax,
        CancellationToken cancellationToken = default,
        ManaProgressionBonus? progressionBonus = null)
    {
        using var _ = await database.LockPlayerAsync(playerId, cancellationToken);
        var now = Now();
        var wallet = GetOrCreateWallet(playerId, null, now);
        var maxMana = ManaDomain.ComputeMaxMana(GetOwnedItemIds(playerId), GetEquippedItemIds(playerId), _catalog, progressionBonus);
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
        return new ManaStateDto(updated, maxMana, regenerationPercentPerMinute);
    }

    private ManaEconomySnapshot? CreateManaSnapshot(Wallet wallet, DateTimeOffset now, ManaProgressionBonus? progressionBonus = null)
    {
        var percent = ManaDomain.AddRegenerationBonus(
            _manaOptions.CurrentValue.ResolveRegenerationPercentPerMinute(),
            progressionBonus);
        return new ManaEconomySnapshot(
            wallet.CurrentMana,
            wallet.ManaUpdatedAtUtc,
            ManaDomain.ComputeMaxMana(GetOwnedItemIds(wallet.PlayerId), GetEquippedItemIds(wallet.PlayerId), _catalog, progressionBonus),
            percent);
    }

    private IReadOnlyList<string> GetOwnedItemIds(Guid playerId) =>
        database.Inventory.Values
            .Where(x => x.PlayerId == playerId && x.Quantity > 0)
            .Select(x => x.ItemId)
            .ToArray();

    private IReadOnlyList<string> GetEquippedItemIds(Guid playerId) =>
        database.Accounts.TryGetValue(playerId, out var account)
            ? EquippedCosmeticsParser.ParseEquippedItemIds(account.EquippedCosmeticsJson)
            : [];

    public async Task<SpendResultDto> SpendAsync(
        Guid playerId,
        SpendRequestDto request,
        CancellationToken cancellationToken = default)
    {
        using var _ = await database.LockPlayerAsync(playerId, cancellationToken);
        var now = Now();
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
        var now = Now();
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
        var now = Now();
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

    public async Task<bool> GrantItemAsync(
        Guid playerId,
        string itemId,
        int quantity,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        using var _ = await database.LockPlayerAsync(playerId, cancellationToken);
        var now = Now();
        GetOrCreateWallet(playerId, null, now);
        if (database.LedgerByKey.ContainsKey((playerId, idempotencyKey)))
        {
            return true;
        }

        var key = (playerId, itemId);
        if (database.Inventory.TryGetValue(key, out var existing))
        {
            existing.Quantity = checked(existing.Quantity + quantity);
            existing.UpdatedAtUtc = now;
        }
        else
        {
            database.Inventory[key] = new InventoryItem
            {
                Id = Guid.NewGuid(),
                PlayerId = playerId,
                ItemId = itemId,
                Quantity = quantity,
                AcquiredAtUtc = now,
                UpdatedAtUtc = now,
            };
        }

        var entry = new LedgerEntry
        {
            Id = Guid.NewGuid(),
            PlayerId = playerId,
            IdempotencyKey = idempotencyKey,
            GalleonsDelta = 0,
            TicketsDelta = 0,
            Reason = "grant_item",
            ReferenceId = itemId,
            CreatedAtUtc = now,
        };
        database.LedgerByKey[(playerId, idempotencyKey)] = entry;
        database.LedgerEntries.Add(entry);
        return true;
    }

    public async Task<IReadOnlyList<InventoryItemDto>> GetInventoryAsync(Guid playerId, CancellationToken cancellationToken = default)
    {
        using var _ = await database.LockPlayerAsync(playerId, cancellationToken);
        return database.Inventory.Values
            .Where(x => x.PlayerId == playerId && x.Quantity > 0)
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
            var provider = database.Accounts[playerId].Provider;
            wallet = InMemoryEconomyDatabase.CreateZeroWallet(playerId, now);
            if (EconomyDomain.IsWelcomeBonusEligible(provider))
            {
                wallet.Galleons = EconomyDomain.WelcomeBonusGalleons;
                wallet.Version = 1;
                database.Wallets[playerId] = wallet;
                var walletDto = InMemoryEconomyDatabase.ToDto(wallet);
                var entry = EconomyDomain.CreateWelcomeBonusLedgerEntry(playerId, walletDto, now);
                database.LedgerByKey[(playerId, entry.IdempotencyKey)] = entry;
                database.LedgerEntries.Add(entry);
            }
            else
            {
                database.Wallets[playerId] = wallet;
            }
        }

        return wallet;
    }

    private void Apply(
        Guid playerId,
        string? itemId,
        WalletDto? updatedWallet,
        int inventoryDelta,
        LedgerEntry? entry,
        DateTimeOffset now,
        ManaMutation? mana = null)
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

        if (mana is not null)
        {
            var wallet = database.Wallets[playerId];
            wallet.CurrentMana = mana.CurrentMana;
            wallet.ManaUpdatedAtUtc = mana.UpdatedAtUtc;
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
