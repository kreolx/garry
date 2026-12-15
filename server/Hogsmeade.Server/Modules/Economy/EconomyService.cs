using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Persistence.Stores;

namespace Hogsmeade.Server.Modules.Economy;

public interface IEconomyService
{
    Task<WalletDto> GetWalletAsync(Guid playerId, CancellationToken cancellationToken = default);

    Task<WalletDto> EnsureWalletAsync(Guid playerId, string? displayName = null, CancellationToken cancellationToken = default);

    Task<ShopCatalogDto> GetCatalogAsync(CancellationToken cancellationToken = default);

    Task<PurchaseResultDto> PurchaseAsync(Guid playerId, PurchaseRequestDto request, CancellationToken cancellationToken = default);

    Task<RedeemResultDto> RedeemAsync(Guid playerId, RedeemRequestDto request, CancellationToken cancellationToken = default);

    Task<ConsumeResultDto> ConsumeAsync(Guid playerId, ConsumeRequestDto request, CancellationToken cancellationToken = default);

    Task<SpendResultDto> SpendAsync(Guid playerId, SpendRequestDto request, CancellationToken cancellationToken = default);

    Task<AwardTicketsResultDto> AwardTicketsAsync(Guid playerId, AwardTicketsRequestDto request, CancellationToken cancellationToken = default);

    Task<AwardTicketsResultDto> GrantAsync(Guid playerId, GrantRequestDto request, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<InventoryItemDto>> GetInventoryAsync(Guid playerId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LedgerEntryDto>> GetLedgerAsync(Guid playerId, int limit = 50, CancellationToken cancellationToken = default);

    Task<LedgerOperationDto?> GetLedgerEntryByKeyAsync(Guid playerId, string idempotencyKey, CancellationToken cancellationToken = default);
}

public sealed class EconomyService(IEconomyStore store, IShopCatalog catalog) : IEconomyService
{
    public Task<WalletDto> GetWalletAsync(Guid playerId, CancellationToken cancellationToken = default) =>
        EnsureWalletAsync(playerId, null, cancellationToken);

    public Task<WalletDto> EnsureWalletAsync(Guid playerId, string? displayName = null, CancellationToken cancellationToken = default)
    {
        if (playerId == Guid.Empty)
        {
            throw new ArgumentException("Player id must not be empty.", nameof(playerId));
        }

        return store.EnsureWalletAsync(playerId, displayName, cancellationToken);
    }

    public Task<ShopCatalogDto> GetCatalogAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new ShopCatalogDto(catalog.CatalogVersion, catalog.Items));

    public async Task<PurchaseResultDto> PurchaseAsync(Guid playerId, PurchaseRequestDto request, CancellationToken cancellationToken = default)
    {
        if (playerId == Guid.Empty)
        {
            return new PurchaseResultDto(false, ErrorCode.Unauthenticated, request.ItemId, request.Quantity, EmptyWallet(playerId), null, "Player is not authenticated.");
        }

        if (!EconomyValidation.IsValidIdempotencyKey(request.IdempotencyKey))
        {
            return await InvalidPurchaseAsync(playerId, request, ErrorCode.InvalidPayload, "A valid idempotency key (1..128 printable characters) is required.", cancellationToken);
        }

        if (request.Quantity == 0 || request.Quantity > ServerShopCatalog.MaxQuantityPerOperation)
        {
            return await InvalidPurchaseAsync(playerId, request, ErrorCode.InvalidPayload, $"Quantity must be between 1 and {ServerShopCatalog.MaxQuantityPerOperation}.", cancellationToken);
        }

        if (!catalog.TryGet(request.ItemId, out var item))
        {
            return await InvalidPurchaseAsync(playerId, request, ErrorCode.NotFound, "Unknown shop item.", cancellationToken);
        }

        if (item.PriceTickets is > 0 || item.PriceGalleons <= 0)
        {
            return await InvalidPurchaseAsync(playerId, request, ErrorCode.InvalidPayload, "Item is not purchasable with galleons.", cancellationToken);
        }

        return await store.PurchaseAsync(playerId, item, request.Quantity, request.IdempotencyKey, cancellationToken);
    }

    public async Task<RedeemResultDto> RedeemAsync(Guid playerId, RedeemRequestDto request, CancellationToken cancellationToken = default)
    {
        if (playerId == Guid.Empty)
        {
            return new RedeemResultDto(false, ErrorCode.Unauthenticated, request.ItemId, 0, EmptyWallet(playerId), null, "Player is not authenticated.");
        }

        if (!EconomyValidation.IsValidIdempotencyKey(request.IdempotencyKey))
        {
            return await InvalidRedeemAsync(playerId, request, ErrorCode.InvalidPayload, "A valid idempotency key (1..128 printable characters) is required.", cancellationToken);
        }

        if (!catalog.TryGet(request.ItemId, out var item))
        {
            return await InvalidRedeemAsync(playerId, request, ErrorCode.NotFound, "Unknown shop item.", cancellationToken);
        }

        if (item.Kind != ShopItemKind.Cosmetic || item.PriceTickets is not > 0)
        {
            return await InvalidRedeemAsync(playerId, request, ErrorCode.InvalidPayload, "Item cannot be redeemed with tickets.", cancellationToken);
        }

        return await store.RedeemAsync(playerId, item, request.IdempotencyKey, cancellationToken);
    }

    public async Task<ConsumeResultDto> ConsumeAsync(Guid playerId, ConsumeRequestDto request, CancellationToken cancellationToken = default)
    {
        if (playerId == Guid.Empty)
        {
            return new ConsumeResultDto(false, ErrorCode.Unauthenticated, request.ItemId, request.Quantity, 0, null, EmptyWallet(playerId), null, "Player is not authenticated.");
        }

        if (!EconomyValidation.IsValidIdempotencyKey(request.IdempotencyKey))
        {
            return await InvalidConsumeAsync(playerId, request, ErrorCode.InvalidPayload, "A valid idempotency key (1..128 printable characters) is required.", cancellationToken);
        }

        if (request.Quantity == 0 || request.Quantity > ServerShopCatalog.MaxQuantityPerOperation)
        {
            return await InvalidConsumeAsync(playerId, request, ErrorCode.InvalidPayload, $"Quantity must be between 1 and {ServerShopCatalog.MaxQuantityPerOperation}.", cancellationToken);
        }

        if (!catalog.TryGet(request.ItemId, out var item))
        {
            return await InvalidConsumeAsync(playerId, request, ErrorCode.NotFound, "Unknown shop item.", cancellationToken);
        }

        return await store.ConsumeAsync(playerId, item, request.Quantity, request.IdempotencyKey, cancellationToken);
    }

    public async Task<SpendResultDto> SpendAsync(Guid playerId, SpendRequestDto request, CancellationToken cancellationToken = default)
    {
        if (playerId == Guid.Empty)
        {
            return new SpendResultDto(false, ErrorCode.Unauthenticated, 0, EmptyWallet(playerId), null, "Player is not authenticated.");
        }

        if (request.AmountGalleons <= 0
            || !EconomyValidation.IsValidIdempotencyKey(request.IdempotencyKey)
            || !EconomyValidation.IsValidReason(request.Reason)
            || !EconomyValidation.IsValidReferenceId(request.ReferenceId))
        {
            var wallet = await store.EnsureWalletAsync(playerId, null, cancellationToken);
            return new SpendResultDto(false, ErrorCode.InvalidPayload, 0, wallet, null, "Positive amount, valid reason (1..64 chars), referenceId (<=64 chars) and idempotency key are required.");
        }

        return await store.SpendAsync(playerId, request, cancellationToken);
    }

    public async Task<AwardTicketsResultDto> AwardTicketsAsync(Guid playerId, AwardTicketsRequestDto request, CancellationToken cancellationToken = default)
    {
        if (playerId == Guid.Empty)
        {
            return new AwardTicketsResultDto(false, ErrorCode.Unauthenticated, 0, EmptyWallet(playerId), null, "Player is not authenticated.");
        }

        if (!EconomyValidation.IsValidIdempotencyKey(request.IdempotencyKey)
            || !EconomyValidation.IsValidReason(request.Reason)
            || !EconomyValidation.IsValidReferenceId(request.ReferenceId))
        {
            return await InvalidAwardAsync(playerId, ErrorCode.InvalidPayload, "Valid reason (1..64 chars), referenceId (<=64 chars) and idempotency key are required.", cancellationToken);
        }

        if (request.Amount <= 0)
        {
            return await InvalidAwardAsync(playerId, ErrorCode.InvalidPayload, "Ticket reward amount must be positive.", cancellationToken);
        }

        return await store.AwardTicketsAsync(playerId, request, cancellationToken);
    }

    public async Task<AwardTicketsResultDto> GrantAsync(Guid playerId, GrantRequestDto request, CancellationToken cancellationToken = default)
    {
        if (playerId == Guid.Empty)
        {
            return new AwardTicketsResultDto(false, ErrorCode.Unauthenticated, 0, EmptyWallet(playerId), null, "Player is not authenticated.");
        }

        if (!EconomyValidation.IsValidIdempotencyKey(request.IdempotencyKey) || !EconomyValidation.IsValidReason(request.Reason))
        {
            return await InvalidAwardAsync(playerId, ErrorCode.InvalidPayload, "Valid reason and idempotency key are required.", cancellationToken);
        }

        if (request.Galleons < 0 || request.Tickets < 0 || (request.Galleons == 0 && request.Tickets == 0))
        {
            return await InvalidAwardAsync(playerId, ErrorCode.InvalidPayload, "Grant amounts must be non-negative and not both zero.", cancellationToken);
        }

        return await store.GrantAsync(playerId, request, cancellationToken);
    }

    public Task<IReadOnlyList<InventoryItemDto>> GetInventoryAsync(Guid playerId, CancellationToken cancellationToken = default)
    {
        if (playerId == Guid.Empty)
        {
            return Task.FromResult<IReadOnlyList<InventoryItemDto>>([]);
        }

        return store.GetInventoryAsync(playerId, cancellationToken);
    }

    public Task<IReadOnlyList<LedgerEntryDto>> GetLedgerAsync(Guid playerId, int limit = 50, CancellationToken cancellationToken = default)
    {
        if (playerId == Guid.Empty)
        {
            return Task.FromResult<IReadOnlyList<LedgerEntryDto>>([]);
        }

        var boundedLimit = Math.Clamp(limit, 1, 200);
        return store.GetLedgerAsync(playerId, boundedLimit, cancellationToken);
    }

    public Task<LedgerOperationDto?> GetLedgerEntryByKeyAsync(Guid playerId, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        if (playerId == Guid.Empty || string.IsNullOrWhiteSpace(idempotencyKey))
        {
            return Task.FromResult<LedgerOperationDto?>(null);
        }

        return store.GetLedgerEntryByKeyAsync(playerId, idempotencyKey, cancellationToken);
    }

    private static WalletDto EmptyWallet(Guid playerId) => new(playerId, 0, 0, 0, DateTimeOffset.UtcNow);

    private async Task<PurchaseResultDto> InvalidPurchaseAsync(
        Guid playerId,
        PurchaseRequestDto request,
        ErrorCode code,
        string message,
        CancellationToken cancellationToken)
    {
        var wallet = await store.EnsureWalletAsync(playerId, null, cancellationToken);
        return new PurchaseResultDto(false, code, request.ItemId, request.Quantity, wallet, null, message);
    }

    private async Task<RedeemResultDto> InvalidRedeemAsync(
        Guid playerId,
        RedeemRequestDto request,
        ErrorCode code,
        string message,
        CancellationToken cancellationToken)
    {
        var wallet = await store.EnsureWalletAsync(playerId, null, cancellationToken);
        return new RedeemResultDto(false, code, request.ItemId, 0, wallet, null, message);
    }

    private async Task<ConsumeResultDto> InvalidConsumeAsync(
        Guid playerId,
        ConsumeRequestDto request,
        ErrorCode code,
        string message,
        CancellationToken cancellationToken)
    {
        var wallet = await store.EnsureWalletAsync(playerId, null, cancellationToken);
        return new ConsumeResultDto(false, code, request.ItemId, request.Quantity, 0, null, wallet, null, message);
    }

    private async Task<AwardTicketsResultDto> InvalidAwardAsync(
        Guid playerId,
        ErrorCode code,
        string message,
        CancellationToken cancellationToken)
    {
        var wallet = await store.EnsureWalletAsync(playerId, null, cancellationToken);
        return new AwardTicketsResultDto(false, code, 0, wallet, null, message);
    }
}
