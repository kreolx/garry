using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Magic;
using Hogsmeade.Server.Modules.Progression;
using Hogsmeade.Server.Persistence.Stores;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Economy;

public interface IEconomyService
{
    Task<WalletDto> GetWalletAsync(Guid playerId, CancellationToken cancellationToken = default);

    Task<WalletDto> EnsureWalletAsync(Guid playerId, string? displayName = null, CancellationToken cancellationToken = default);

    Task<ShopCatalogDto> GetCatalogAsync(CancellationToken cancellationToken = default);

    Task<PurchaseResultDto> PurchaseAsync(Guid playerId, PurchaseRequestDto request, CancellationToken cancellationToken = default);

    Task EnsureMagicItemsAsync(Guid playerId, IReadOnlyList<string> itemIds, CancellationToken cancellationToken = default);

    Task<PurchaseResultDto> LearnSpellAsync(Guid playerId, PurchaseRequestDto request, CancellationToken cancellationToken = default);

    Task<RedeemResultDto> RedeemAsync(Guid playerId, RedeemRequestDto request, CancellationToken cancellationToken = default);

    Task<ConsumeResultDto> ConsumeAsync(Guid playerId, ConsumeRequestDto request, CancellationToken cancellationToken = default);

    Task<ManaStateDto> GetManaAsync(Guid playerId, CancellationToken cancellationToken = default);

    Task<ManaSpendResultDto> SpendManaAsync(Guid playerId, string spellId, string wandItemId, CancellationToken cancellationToken = default);

    Task<ManaStateDto> RestoreManaAsync(Guid playerId, double percentOfMax, CancellationToken cancellationToken = default);

    Task<SpendResultDto> SpendAsync(Guid playerId, SpendRequestDto request, CancellationToken cancellationToken = default);

    Task<AwardTicketsResultDto> AwardTicketsAsync(Guid playerId, AwardTicketsRequestDto request, CancellationToken cancellationToken = default);

    Task<AwardTicketsResultDto> GrantAsync(Guid playerId, GrantRequestDto request, CancellationToken cancellationToken = default);

    Task<bool> GrantItemAsync(Guid playerId, string itemId, int quantity, string idempotencyKey, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<InventoryItemDto>> GetInventoryAsync(Guid playerId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LedgerEntryDto>> GetLedgerAsync(Guid playerId, int limit = 50, CancellationToken cancellationToken = default);

    Task<LedgerOperationDto?> GetLedgerEntryByKeyAsync(Guid playerId, string idempotencyKey, CancellationToken cancellationToken = default);
}

public sealed class EconomyService(
    IEconomyStore store,
    IShopCatalog catalog,
    IOptionsMonitor<ManaOptions>? manaOptions = null,
    TimeProvider? timeProvider = null,
    IAccountManaNotifier? manaNotifier = null,
    IProgressionService? progression = null) : IEconomyService
{
    private readonly IOptionsMonitor<ManaOptions> _manaOptions = manaOptions ?? StaticManaOptionsMonitor.Default;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly IAccountManaNotifier? _manaNotifier = manaNotifier;
    private readonly IProgressionService? _progression = progression;

    private async Task<ManaProgressionBonus?> ResolveProgressionBonusAsync(Guid playerId, CancellationToken cancellationToken)
    {
        if (_progression is null)
        {
            return null;
        }

        try
        {
            var snapshot = await _progression.GetOrCreateAsync(playerId, cancellationToken).ConfigureAwait(false);
            var bonuses = ProgressionRules.GetBonuses(snapshot.Level);
            return new ManaProgressionBonus(bonuses.MaxManaBonus, bonuses.ManaRegenerationBonusPercentPerMinute);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Progression failures must not break mana or economy operations.
            return null;
        }
    }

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
            return new PurchaseResultDto(false, ErrorCode.Unauthenticated, request.ItemId, request.Quantity, EmptyWallet(playerId), null, "Игрок не авторизован.");
        }

        if (!EconomyValidation.IsValidIdempotencyKey(request.IdempotencyKey))
        {
            return await InvalidPurchaseAsync(playerId, request, ErrorCode.InvalidPayload, "Требуется корректный ключ идемпотентности (1..128 печатных символов).", cancellationToken);
        }

        if (request.Quantity == 0 || request.Quantity > ServerShopCatalog.MaxQuantityPerOperation)
        {
            return await InvalidPurchaseAsync(playerId, request, ErrorCode.InvalidPayload, $"Количество должно быть от 1 до {ServerShopCatalog.MaxQuantityPerOperation}.", cancellationToken);
        }

        if (!catalog.TryGet(request.ItemId, out var item))
        {
            return await InvalidPurchaseAsync(playerId, request, ErrorCode.NotFound, "Товар не найден.", cancellationToken);
        }

        if (item.Kind == ShopItemKind.Spell)
        {
            return await InvalidPurchaseAsync(playerId, request, ErrorCode.PermissionDenied, "Заклинания можно изучить только у подходящего учителя.", cancellationToken);
        }

        if (item.PriceTickets is > 0 || item.PriceGalleons <= 0)
        {
            return await InvalidPurchaseAsync(playerId, request, ErrorCode.InvalidPayload, "Товар нельзя купить за галлеоны.", cancellationToken);
        }

        return await store.PurchaseAsync(playerId, item, request.Quantity, request.IdempotencyKey, cancellationToken);
    }

    public Task EnsureMagicItemsAsync(Guid playerId, IReadOnlyList<string> itemIds, CancellationToken cancellationToken = default)
    {
        if (playerId == Guid.Empty)
        {
            throw new ArgumentException("Player id must not be empty.", nameof(playerId));
        }

        return store.EnsureItemsAsync(playerId, itemIds, cancellationToken);
    }

    public async Task<PurchaseResultDto> LearnSpellAsync(Guid playerId, PurchaseRequestDto request, CancellationToken cancellationToken = default)
    {
        if (playerId == Guid.Empty)
        {
            return new PurchaseResultDto(false, ErrorCode.Unauthenticated, request.ItemId, 1, EmptyWallet(playerId), null, "Игрок не авторизован.");
        }

        if (!EconomyValidation.IsValidIdempotencyKey(request.IdempotencyKey))
        {
            return await InvalidPurchaseAsync(playerId, request, ErrorCode.InvalidPayload, "Требуется корректный ключ идемпотентности (1..128 печатных символов).", cancellationToken);
        }

        if (!catalog.TryGet(request.ItemId, out var item) || item.Kind != ShopItemKind.Spell)
        {
            return await InvalidPurchaseAsync(playerId, request, ErrorCode.NotFound, "Заклинание не найдено.", cancellationToken);
        }

        return await store.PurchaseAsync(playerId, item, 1, request.IdempotencyKey, cancellationToken);
    }

    public async Task<RedeemResultDto> RedeemAsync(Guid playerId, RedeemRequestDto request, CancellationToken cancellationToken = default)
    {
        if (playerId == Guid.Empty)
        {
            return new RedeemResultDto(false, ErrorCode.Unauthenticated, request.ItemId, 0, EmptyWallet(playerId), null, "Игрок не авторизован.");
        }

        if (!EconomyValidation.IsValidIdempotencyKey(request.IdempotencyKey))
        {
            return await InvalidRedeemAsync(playerId, request, ErrorCode.InvalidPayload, "Требуется корректный ключ идемпотентности (1..128 печатных символов).", cancellationToken);
        }

        if (!catalog.TryGet(request.ItemId, out var item))
        {
            return await InvalidRedeemAsync(playerId, request, ErrorCode.NotFound, "Товар не найден.", cancellationToken);
        }

        if (item.Kind != ShopItemKind.Cosmetic || item.PriceTickets is not > 0)
        {
            return await InvalidRedeemAsync(playerId, request, ErrorCode.InvalidPayload, "Товар нельзя приобрести за билеты.", cancellationToken);
        }

        return await store.RedeemAsync(playerId, item, request.IdempotencyKey, cancellationToken);
    }

    public async Task<ConsumeResultDto> ConsumeAsync(Guid playerId, ConsumeRequestDto request, CancellationToken cancellationToken = default)
    {
        if (playerId == Guid.Empty)
        {
            return new ConsumeResultDto(false, ErrorCode.Unauthenticated, request.ItemId, request.Quantity, 0, null, EmptyWallet(playerId), null, "Игрок не авторизован.");
        }

        if (!EconomyValidation.IsValidIdempotencyKey(request.IdempotencyKey))
        {
            return await InvalidConsumeAsync(playerId, request, ErrorCode.InvalidPayload, "Требуется корректный ключ идемпотентности (1..128 печатных символов).", cancellationToken);
        }

        if (request.Quantity == 0 || request.Quantity > ServerShopCatalog.MaxQuantityPerOperation)
        {
            return await InvalidConsumeAsync(playerId, request, ErrorCode.InvalidPayload, $"Количество должно быть от 1 до {ServerShopCatalog.MaxQuantityPerOperation}.", cancellationToken);
        }

        if (!catalog.TryGet(request.ItemId, out var item))
        {
            return await InvalidConsumeAsync(playerId, request, ErrorCode.NotFound, "Товар не найден.", cancellationToken);
        }

        var progressionBonus = await ResolveProgressionBonusAsync(playerId, cancellationToken).ConfigureAwait(false);
        var result = await store.ConsumeAsync(playerId, item, request.Quantity, request.IdempotencyKey, cancellationToken, progressionBonus).ConfigureAwait(false);
        if (result.Mana is not null)
        {
            _manaNotifier?.Notify(playerId, result.Mana);
        }

        return result;
    }

    public async Task<ManaStateDto> GetManaAsync(Guid playerId, CancellationToken cancellationToken = default)
    {
        if (playerId == Guid.Empty)
        {
            throw new ArgumentException("Player id must not be empty.", nameof(playerId));
        }

        var progressionBonus = await ResolveProgressionBonusAsync(playerId, cancellationToken).ConfigureAwait(false);
        var state = await store.GetManaStateAsync(playerId, cancellationToken).ConfigureAwait(false);
        var maxMana = ManaDomain.ComputeMaxMana(state.OwnedItemIds, state.EquippedItemIds, catalog, progressionBonus);
        var regenerationPercentPerMinute = ManaDomain.AddRegenerationBonus(
            _manaOptions.CurrentValue.ResolveRegenerationPercentPerMinute(),
            progressionBonus);
        var currentMana = ManaDomain.ApplyRegeneration(
            state.CurrentMana,
            maxMana,
            state.ManaUpdatedAtUtc,
            _timeProvider.GetUtcNow(),
            regenerationPercentPerMinute);
        return new ManaStateDto(currentMana, maxMana, regenerationPercentPerMinute);
    }

    public async Task<ManaSpendResultDto> SpendManaAsync(Guid playerId, string spellId, string wandItemId, CancellationToken cancellationToken = default)
    {
        if (playerId == Guid.Empty)
        {
            throw new ArgumentException("Player id must not be empty.", nameof(playerId));
        }

        if (!MagicCatalog.TryGetSpell(spellId, out var spell))
        {
            var mana = await GetManaAsync(playerId, cancellationToken);
            return new ManaSpendResultDto(false, ErrorCode.NotFound, mana, "Заклинание не найдено.");
        }

        if (!MagicCatalog.TryGetWand(wandItemId, out var wand))
        {
            var mana = await GetManaAsync(playerId, cancellationToken);
            return new ManaSpendResultDto(false, ErrorCode.NotFound, mana, "Волшебная палочка не найдена.");
        }

        var manaCost = ManaDomain.CalculateManaCost(spell, wand);
        var progressionBonus = await ResolveProgressionBonusAsync(playerId, cancellationToken).ConfigureAwait(false);
        return await store.SpendManaAsync(playerId, manaCost, cancellationToken, progressionBonus).ConfigureAwait(false);
    }

    public async Task<ManaStateDto> RestoreManaAsync(Guid playerId, double percentOfMax, CancellationToken cancellationToken = default)
    {
        if (playerId == Guid.Empty)
        {
            throw new ArgumentException("Player id must not be empty.", nameof(playerId));
        }

        var progressionBonus = await ResolveProgressionBonusAsync(playerId, cancellationToken).ConfigureAwait(false);
        return await store.RestoreManaAsync(playerId, percentOfMax, cancellationToken, progressionBonus).ConfigureAwait(false);
    }

    public async Task<SpendResultDto> SpendAsync(Guid playerId, SpendRequestDto request, CancellationToken cancellationToken = default)
    {
        if (playerId == Guid.Empty)
        {
            return new SpendResultDto(false, ErrorCode.Unauthenticated, 0, EmptyWallet(playerId), null, "Игрок не авторизован.");
        }

        if (request.AmountGalleons <= 0
            || !EconomyValidation.IsValidIdempotencyKey(request.IdempotencyKey)
            || !EconomyValidation.IsValidReason(request.Reason)
            || !EconomyValidation.IsValidReferenceId(request.ReferenceId))
        {
            var wallet = await store.EnsureWalletAsync(playerId, null, cancellationToken);
            return new SpendResultDto(false, ErrorCode.InvalidPayload, 0, wallet, null, "Требуются положительная сумма, корректная причина (1..64 символов), referenceId (<=64 символов) и ключ идемпотентности.");
        }

        return await store.SpendAsync(playerId, request, cancellationToken);
    }

    public async Task<AwardTicketsResultDto> AwardTicketsAsync(Guid playerId, AwardTicketsRequestDto request, CancellationToken cancellationToken = default)
    {
        if (playerId == Guid.Empty)
        {
            return new AwardTicketsResultDto(false, ErrorCode.Unauthenticated, 0, EmptyWallet(playerId), null, "Игрок не авторизован.");
        }

        if (!EconomyValidation.IsValidIdempotencyKey(request.IdempotencyKey)
            || !EconomyValidation.IsValidReason(request.Reason)
            || !EconomyValidation.IsValidReferenceId(request.ReferenceId))
        {
            return await InvalidAwardAsync(playerId, ErrorCode.InvalidPayload, "Требуются корректная причина (1..64 символов), referenceId (<=64 символов) и ключ идемпотентности.", cancellationToken);
        }

        if (request.Amount <= 0)
        {
            return await InvalidAwardAsync(playerId, ErrorCode.InvalidPayload, "Количество начисляемых билетов должно быть положительным.", cancellationToken);
        }

        return await store.AwardTicketsAsync(playerId, request, cancellationToken);
    }

    public async Task<AwardTicketsResultDto> GrantAsync(Guid playerId, GrantRequestDto request, CancellationToken cancellationToken = default)
    {
        if (playerId == Guid.Empty)
        {
            return new AwardTicketsResultDto(false, ErrorCode.Unauthenticated, 0, EmptyWallet(playerId), null, "Игрок не авторизован.");
        }

        if (!EconomyValidation.IsValidIdempotencyKey(request.IdempotencyKey) || !EconomyValidation.IsValidReason(request.Reason))
        {
            return await InvalidAwardAsync(playerId, ErrorCode.InvalidPayload, "Требуются корректная причина и ключ идемпотентности.", cancellationToken);
        }

        if (request.Galleons < 0 || request.Tickets < 0 || (request.Galleons == 0 && request.Tickets == 0))
        {
            return await InvalidAwardAsync(playerId, ErrorCode.InvalidPayload, "Суммы начисления должны быть неотрицательными и не обе равны нулю.", cancellationToken);
        }

        return await store.GrantAsync(playerId, request, cancellationToken);
    }

    public Task<bool> GrantItemAsync(Guid playerId, string itemId, int quantity, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        if (playerId == Guid.Empty)
        {
            throw new ArgumentException("Player id must not be empty.", nameof(playerId));
        }

        if (quantity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(quantity), "Quantity must be positive.");
        }

        if (!EconomyValidation.IsValidIdempotencyKey(idempotencyKey))
        {
            throw new ArgumentException("Idempotency key is invalid.", nameof(idempotencyKey));
        }

        return store.GrantItemAsync(playerId, itemId, quantity, idempotencyKey, cancellationToken);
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
