using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.Magic;
using Hogsmeade.Server.Persistence.Stores;

namespace Hogsmeade.Tests.Economy;

public sealed class EconomyServiceTests
{
    private static (EconomyService Service, InMemoryEconomyDatabase Db) CreateService()
    {
        var db = new InMemoryEconomyDatabase();
        var service = new EconomyService(new InMemoryEconomyStore(db), new ServerShopCatalog());
        return (service, db);
    }

    private static Task<AwardTicketsResultDto> GrantGalleonsAsync(EconomyService service, Guid playerId, long amount, string key) =>
        service.GrantAsync(playerId, new GrantRequestDto(amount, 0, "test_grant", key));

    [Fact]
    public async Task GetWallet_CreatesZeroBalanceWallet()
    {
        var (service, _) = CreateService();
        var playerId = Guid.NewGuid();

        var wallet = await service.GetWalletAsync(playerId);

        Assert.Equal(playerId, wallet.PlayerId);
        Assert.Equal(0L, wallet.Galleons);
        Assert.Equal(0L, wallet.Tickets);
        Assert.Equal(0L, wallet.Version);
    }

    [Fact]
    public async Task Catalog_ContainsButterbeerForFiveGalleons_AndNoTicketsForSale()
    {
        var (service, _) = CreateService();

        var catalog = await service.GetCatalogAsync();

        Assert.True(catalog.CatalogVersion > 0);
        var butterbeer = Assert.Single(catalog.Items, x => x.ItemId == ServerShopCatalog.ButterbeerItemId);
        Assert.Equal(5L, butterbeer.PriceGalleons);
        Assert.Equal(ShopItemKind.Consumable, butterbeer.Kind);
        Assert.NotNull(butterbeer.ConsumeEffect);
        Assert.True(butterbeer.ConsumeEffect.CosmeticOnly);
        Assert.Contains(catalog.Items, x => x.Kind == ShopItemKind.Cosmetic);
        Assert.DoesNotContain(catalog.Items, x => x.ItemId.Contains("ticket", StringComparison.OrdinalIgnoreCase));
        Assert.All(catalog.Items, x => Assert.True(x.PriceGalleons > 0 || x.PriceTickets > 0 || MagicCatalog.StarterItemIds.Contains(x.ItemId)));
    }

    [Fact]
    public async Task Purchase_DeductsGalleons_WritesLedger_AndAddsInventory()
    {
        var (service, _) = CreateService();
        var playerId = Guid.NewGuid();
        await GrantGalleonsAsync(service, playerId, 20, "grant-1");

        var result = await service.PurchaseAsync(playerId, new PurchaseRequestDto("butterbeer", 2, "buy-1"));

        Assert.True(result.Success);
        Assert.Equal(ErrorCode.Unspecified, result.ErrorCode);
        Assert.Equal(10L, result.Wallet.Galleons);
        Assert.NotNull(result.LedgerEntryId);

        var inventory = await service.GetInventoryAsync(playerId);
        var item = Assert.Single(inventory);
        Assert.Equal("butterbeer", item.ItemId);
        Assert.Equal(2, item.Quantity);

        var ledger = await service.GetLedgerAsync(playerId);
        Assert.Equal(2, ledger.Count);
        var purchaseEntry = Assert.Single(ledger, x => x.Reason == "purchase");
        Assert.Equal(-10L, purchaseEntry.GalleonsDelta);
        Assert.Equal(0L, purchaseEntry.TicketsDelta);
        Assert.Equal("butterbeer", purchaseEntry.ItemId);
    }

    [Fact]
    public async Task Purchase_RepeatWithSameKeyAndPayload_ReturnsOriginalResultWithoutCharging()
    {
        var (service, _) = CreateService();
        var playerId = Guid.NewGuid();
        await GrantGalleonsAsync(service, playerId, 20, "grant-1");
        var request = new PurchaseRequestDto("butterbeer", 1, "buy-repeat");

        var first = await service.PurchaseAsync(playerId, request);
        await GrantGalleonsAsync(service, playerId, 50, "grant-2");
        var replay = await service.PurchaseAsync(playerId, request);

        Assert.True(first.Success);
        Assert.True(replay.Success);
        Assert.True(replay.IsReplay);
        Assert.Equal(first.LedgerEntryId, replay.LedgerEntryId);
        Assert.Equal(first.Wallet, replay.Wallet);
        Assert.Equal(65L, (await service.GetWalletAsync(playerId)).Galleons);
        Assert.Single(await service.GetInventoryAsync(playerId));
        Assert.Equal(3, (await service.GetLedgerAsync(playerId)).Count);
    }

    [Theory]
    [InlineData("hot_cocoa", 1)]
    [InlineData("butterbeer", 2)]
    public async Task Purchase_ReusingKeyWithDifferentPayload_ReturnsIdempotencyConflict(string itemId, uint quantity)
    {
        var (service, _) = CreateService();
        var playerId = Guid.NewGuid();
        await GrantGalleonsAsync(service, playerId, 50, "grant-1");
        await service.PurchaseAsync(playerId, new PurchaseRequestDto("butterbeer", 1, "shared-key"));

        var conflict = await service.PurchaseAsync(playerId, new PurchaseRequestDto(itemId, quantity, "shared-key"));

        Assert.False(conflict.Success);
        Assert.False(conflict.IsReplay);
        Assert.Equal(ErrorCode.IdempotencyConflict, conflict.ErrorCode);
        Assert.Equal(45L, (await service.GetWalletAsync(playerId)).Galleons);
        var inventory = await service.GetInventoryAsync(playerId);
        Assert.Single(inventory);
        Assert.Equal(1, inventory[0].Quantity);
    }

    [Fact]
    public async Task Purchase_InsufficientFunds_DoesNotChargeOrAddInventory()
    {
        var (service, _) = CreateService();
        var playerId = Guid.NewGuid();

        var result = await service.PurchaseAsync(playerId, new PurchaseRequestDto("butterbeer", 1, "poor-1"));

        Assert.False(result.Success);
        Assert.Equal(ErrorCode.InsufficientFunds, result.ErrorCode);
        Assert.Null(result.LedgerEntryId);
        Assert.Equal(0L, (await service.GetWalletAsync(playerId)).Galleons);
        Assert.Empty(await service.GetInventoryAsync(playerId));
        Assert.Empty(await service.GetLedgerAsync(playerId));
    }

    [Fact]
    public async Task Purchase_ConcurrentDistinctKeys_NeverOverdrawsWallet()
    {
        var (service, _) = CreateService();
        var playerId = Guid.NewGuid();
        await GrantGalleonsAsync(service, playerId, 25, "grant-1");

        var tasks = Enumerable.Range(0, 20)
            .Select(i => Task.Run(() => service.PurchaseAsync(playerId, new PurchaseRequestDto("butterbeer", 1, $"concurrent-{i}"))))
            .ToArray();
        var results = await Task.WhenAll(tasks);

        Assert.Equal(5, results.Count(x => x.Success));
        Assert.Equal(15, results.Count(x => x.ErrorCode == ErrorCode.InsufficientFunds));
        var wallet = await service.GetWalletAsync(playerId);
        Assert.Equal(0L, wallet.Galleons);
        Assert.True(wallet.Galleons >= 0);
        var inventory = Assert.Single(await service.GetInventoryAsync(playerId));
        Assert.Equal(5, inventory.Quantity);
        Assert.Equal(5, (await service.GetLedgerAsync(playerId)).Count(x => x.Reason == "purchase"));
    }

    [Fact]
    public async Task Purchase_ConcurrentSameKey_ChargesOnlyOnce()
    {
        var (service, _) = CreateService();
        var playerId = Guid.NewGuid();
        await GrantGalleonsAsync(service, playerId, 100, "grant-1");
        var request = new PurchaseRequestDto("butterbeer", 3, "same-key");

        var results = await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(_ => Task.Run(() => service.PurchaseAsync(playerId, request))));

        Assert.All(results, x => Assert.True(x.Success));
        Assert.Single(results.Select(x => x.LedgerEntryId).Distinct());
        Assert.Equal(11, results.Count(x => x.IsReplay));
        Assert.Equal(85L, (await service.GetWalletAsync(playerId)).Galleons);
        Assert.Equal(3, Assert.Single(await service.GetInventoryAsync(playerId)).Quantity);
    }

    [Fact]
    public async Task Consume_DecrementsInventory_ReturnsCosmeticEffect_AndIsIdempotent()
    {
        var (service, _) = CreateService();
        var playerId = Guid.NewGuid();
        await GrantGalleonsAsync(service, playerId, 10, "grant-1");
        await service.PurchaseAsync(playerId, new PurchaseRequestDto("butterbeer", 2, "buy-1"));

        var first = await service.ConsumeAsync(playerId, new ConsumeRequestDto("butterbeer", "consume-1"));
        var replay = await service.ConsumeAsync(playerId, new ConsumeRequestDto("butterbeer", "consume-1"));

        Assert.True(first.Success);
        Assert.Equal(1, first.RemainingQuantity);
        Assert.NotNull(first.Effect);
        Assert.True(first.Effect.CosmeticOnly);
        Assert.False(string.IsNullOrWhiteSpace(first.Effect.EffectKey));
        Assert.Equal(0L, first.Wallet.Galleons);

        Assert.True(replay.Success);
        Assert.True(replay.IsReplay);
        Assert.Equal(first.LedgerEntryId, replay.LedgerEntryId);
        Assert.Equal(1, replay.RemainingQuantity);
        Assert.Equal(1, Assert.Single(await service.GetInventoryAsync(playerId)).Quantity);
        var consumeEntry = Assert.Single(await service.GetLedgerAsync(playerId), x => x.Reason == "consume");
        Assert.Equal(0L, consumeEntry.GalleonsDelta);
        Assert.Equal(0L, consumeEntry.TicketsDelta);
    }

    [Fact]
    public async Task Consume_RejectsEmptyInventoryNonConsumableAndConflictingKey()
    {
        var (service, _) = CreateService();
        var playerId = Guid.NewGuid();
        await GrantGalleonsAsync(service, playerId, 100, "grant-1");
        await service.PurchaseAsync(playerId, new PurchaseRequestDto("butterbeer", 1, "buy-butter"));
        await service.PurchaseAsync(playerId, new PurchaseRequestDto("festive_robe", 1, "buy-robe"));

        var empty = await service.ConsumeAsync(playerId, new ConsumeRequestDto("hot_cocoa", "consume-empty"));
        var nonConsumable = await service.ConsumeAsync(playerId, new ConsumeRequestDto("festive_robe", "consume-robe"));
        var valid = await service.ConsumeAsync(playerId, new ConsumeRequestDto("butterbeer", "consume-butter"));
        var conflict = await service.ConsumeAsync(playerId, new ConsumeRequestDto("butterbeer", "consume-butter", 2));

        Assert.False(empty.Success);
        Assert.Equal(ErrorCode.Conflict, empty.ErrorCode);
        Assert.False(nonConsumable.Success);
        Assert.Equal(ErrorCode.InvalidPayload, nonConsumable.ErrorCode);
        Assert.True(valid.Success);
        Assert.False(conflict.Success);
        Assert.Equal(ErrorCode.IdempotencyConflict, conflict.ErrorCode);
        var inventory = await service.GetInventoryAsync(playerId);
        var robe = Assert.Single(inventory);
        Assert.Equal("festive_robe", robe.ItemId);
        Assert.Equal(1, robe.Quantity);
        Assert.DoesNotContain(inventory, x => x.ItemId == "butterbeer");
    }

    [Fact]
    public async Task AwardTickets_IsLedgerIdempotent_AndRejectsKeyConflict()
    {
        var (service, _) = CreateService();
        var playerId = Guid.NewGuid();
        var request = new AwardTicketsRequestDto(10, "minigame_reward", "reward-1", "match-42");

        var first = await service.AwardTicketsAsync(playerId, request);
        var replay = await service.AwardTicketsAsync(playerId, request);
        var conflict = await service.AwardTicketsAsync(playerId, request with { Amount = 20 });

        Assert.True(first.Success);
        Assert.Equal(10L, first.Wallet.Tickets);
        Assert.True(replay.Success);
        Assert.True(replay.IsReplay);
        Assert.Equal(first.LedgerEntryId, replay.LedgerEntryId);
        Assert.False(conflict.Success);
        Assert.Equal(ErrorCode.IdempotencyConflict, conflict.ErrorCode);

        var wallet = await service.GetWalletAsync(playerId);
        Assert.Equal(10L, wallet.Tickets);
        Assert.Equal(0L, wallet.Galleons);
        var entry = Assert.Single(await service.GetLedgerAsync(playerId));
        Assert.Equal(10L, entry.TicketsDelta);
        Assert.Equal("match-42", entry.ReferenceId);
    }

    [Fact]
    public async Task GrantItemAsync_AddsToInventory_IsIdempotent_AndValidatesInput()
    {
        var (service, _) = CreateService();
        var playerId = Guid.NewGuid();

        Assert.True(await service.GrantItemAsync(playerId, "mana_potion", 2, "loot:a"));
        Assert.True(await service.GrantItemAsync(playerId, "mana_potion", 2, "loot:a"));

        var item = Assert.Single(await service.GetInventoryAsync(playerId));
        Assert.Equal("mana_potion", item.ItemId);
        Assert.Equal(2, item.Quantity);

        Assert.True(await service.GrantItemAsync(playerId, "mana_potion", 1, "loot:b"));
        Assert.Equal(3, Assert.Single(await service.GetInventoryAsync(playerId)).Quantity);
        var entry = await service.GetLedgerEntryByKeyAsync(playerId, "loot:a");
        Assert.NotNull(entry);
        Assert.Equal("grant_item", entry!.Reason);

        await Assert.ThrowsAsync<ArgumentException>(() => service.GrantItemAsync(Guid.Empty, "mana_potion", 1, "loot:empty-player"));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => service.GrantItemAsync(playerId, "mana_potion", 0, "loot:zero-quantity"));
        await Assert.ThrowsAsync<ArgumentException>(() => service.GrantItemAsync(playerId, "mana_potion", 1, " "));
    }

    [Fact]
    public async Task Purchase_ValidatesInputAndOverflow()
    {
        var (service, _) = CreateService();
        var playerId = Guid.NewGuid();
        await service.GrantAsync(playerId, new GrantRequestDto(long.MaxValue, long.MaxValue, "max_grant", "grant-max"));

        var zeroQty = await service.PurchaseAsync(playerId, new PurchaseRequestDto("butterbeer", 0, "k1"));
        var hugeQty = await service.PurchaseAsync(playerId, new PurchaseRequestDto("butterbeer", 1000, "k2"));
        var unknown = await service.PurchaseAsync(playerId, new PurchaseRequestDto("nimbus_2000", 1, "k3"));
        var badKey = await service.PurchaseAsync(playerId, new PurchaseRequestDto("butterbeer", 1, " "));
        var longKey = await service.PurchaseAsync(playerId, new PurchaseRequestDto("butterbeer", 1, new string('x', 129)));
        var overflow = await service.AwardTicketsAsync(playerId, new AwardTicketsRequestDto(1, "minigame_reward", "overflow-1"));

        Assert.Equal(ErrorCode.InvalidPayload, zeroQty.ErrorCode);
        Assert.Equal(ErrorCode.InvalidPayload, hugeQty.ErrorCode);
        Assert.Equal(ErrorCode.NotFound, unknown.ErrorCode);
        Assert.Equal(ErrorCode.InvalidPayload, badKey.ErrorCode);
        Assert.Equal(ErrorCode.InvalidPayload, longKey.ErrorCode);
        Assert.Equal(ErrorCode.Conflict, overflow.ErrorCode);
        Assert.Equal(long.MaxValue, (await service.GetWalletAsync(playerId)).Tickets);
    }

    [Fact]
    public async Task ProtoMapping_MapsWalletPurchaseAndCatalog()
    {
        var (service, _) = CreateService();
        var playerId = Guid.NewGuid();
        await GrantGalleonsAsync(service, playerId, 10, "grant-1");
        var purchase = await service.PurchaseAsync(playerId, new PurchaseRequestDto("butterbeer", 1, "buy-1"));
        var catalog = await service.GetCatalogAsync();

        var walletProto = purchase.Wallet.ToProto(serverTick: 77);
        var purchaseProto = purchase.ToProto(serverTick: 77);
        var catalogProto = catalog.ToProto();

        Assert.Equal(5L, walletProto.Galleons);
        Assert.Equal(77UL, walletProto.UpdatedServerTick);
        Assert.True(purchaseProto.Success);
        Assert.Equal("butterbeer", purchaseProto.ItemId);
        Assert.Equal(purchase.LedgerEntryId!.Value.ToString("D"), purchaseProto.LedgerEntryId);
        Assert.Equal(5L, purchaseProto.Wallet.Galleons);
        Assert.Equal(catalog.CatalogVersion, catalogProto.CatalogVersion);
        Assert.Equal(catalog.Items.Count, catalogProto.Items.Count);
        Assert.Equal(5L, Assert.Single(catalogProto.Items, x => x.ItemId == "butterbeer").PriceGalleons);
    }
}
