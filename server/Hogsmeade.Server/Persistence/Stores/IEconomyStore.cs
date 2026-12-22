using Hogsmeade.Server.Modules.Economy;

namespace Hogsmeade.Server.Persistence.Stores;

public interface IEconomyStore
{
    Task<WalletDto> EnsureWalletAsync(Guid playerId, string? displayName = null, CancellationToken cancellationToken = default);

    Task EnsureItemsAsync(Guid playerId, IReadOnlyList<string> itemIds, CancellationToken cancellationToken = default);

    Task<PurchaseResultDto> PurchaseAsync(
        Guid playerId,
        ShopItemDto item,
        uint quantity,
        string idempotencyKey,
        CancellationToken cancellationToken = default);

    Task<RedeemResultDto> RedeemAsync(
        Guid playerId,
        ShopItemDto item,
        string idempotencyKey,
        CancellationToken cancellationToken = default);

    Task<ConsumeResultDto> ConsumeAsync(
        Guid playerId,
        ShopItemDto item,
        uint quantity,
        string idempotencyKey,
        CancellationToken cancellationToken = default,
        ManaProgressionBonus? progressionBonus = null);

    Task<SpendResultDto> SpendAsync(
        Guid playerId,
        SpendRequestDto request,
        CancellationToken cancellationToken = default);

    Task<AwardTicketsResultDto> AwardTicketsAsync(
        Guid playerId,
        AwardTicketsRequestDto request,
        CancellationToken cancellationToken = default);

    Task<AwardTicketsResultDto> GrantAsync(
        Guid playerId,
        GrantRequestDto request,
        CancellationToken cancellationToken = default);

    Task<bool> GrantItemAsync(
        Guid playerId,
        string itemId,
        int quantity,
        string idempotencyKey,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<InventoryItemDto>> GetInventoryAsync(Guid playerId, CancellationToken cancellationToken = default);

    Task<ManaStoreState> GetManaStateAsync(Guid playerId, CancellationToken cancellationToken = default);

    Task<ManaSpendResultDto> SpendManaAsync(
        Guid playerId,
        int manaCost,
        CancellationToken cancellationToken = default,
        ManaProgressionBonus? progressionBonus = null);

    Task<ManaStateDto> RestoreManaAsync(
        Guid playerId,
        double percentOfMax,
        CancellationToken cancellationToken = default,
        ManaProgressionBonus? progressionBonus = null);

    Task<IReadOnlyList<LedgerEntryDto>> GetLedgerAsync(Guid playerId, int limit, CancellationToken cancellationToken = default);

    Task<LedgerOperationDto?> GetLedgerEntryByKeyAsync(Guid playerId, string idempotencyKey, CancellationToken cancellationToken = default);
}

public sealed record ManaStoreState(
    double CurrentMana,
    DateTimeOffset ManaUpdatedAtUtc,
    IReadOnlyList<string> OwnedItemIds,
    IReadOnlyList<string> EquippedItemIds);
