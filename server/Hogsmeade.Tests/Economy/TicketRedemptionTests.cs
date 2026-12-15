using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Persistence.Stores;

namespace Hogsmeade.Tests.Economy;

public sealed class TicketRedemptionTests
{
    private static EconomyService CreateService()
    {
        var db = new InMemoryEconomyDatabase();
        return new EconomyService(new InMemoryEconomyStore(db), new ServerShopCatalog());
    }

    [Fact]
    public async Task Catalog_ContainsAtLeastTwoTicketCosmetics_AndGalleonPurchaseRejectsThem()
    {
        var service = CreateService();
        var playerId = Guid.NewGuid();
        await service.GrantAsync(playerId, new GrantRequestDto(100, 10, "grant", "g1"));

        var catalog = await service.GetCatalogAsync();
        var ticketItems = catalog.Items.Where(x => x.PriceTickets is > 0).ToArray();

        Assert.True(ticketItems.Length >= 2);
        Assert.All(ticketItems, item =>
        {
            Assert.Equal(ShopItemKind.Cosmetic, item.Kind);
            Assert.Equal(0L, item.PriceGalleons);
            Assert.True(ServerShopCatalog.TryGetCosmeticAppearance(item, out _, out _));
        });

        var viaGalleons = await service.PurchaseAsync(playerId, new PurchaseRequestDto(ticketItems[0].ItemId, 1, "buy-ticket-item"));
        Assert.False(viaGalleons.Success);
        Assert.Equal(ErrorCode.InvalidPayload, viaGalleons.ErrorCode);
        Assert.Equal(100L, (await service.GetWalletAsync(playerId)).Galleons);
    }

    [Fact]
    public async Task Redeem_DebitsTickets_WritesLedger_AndAddsInventory()
    {
        var service = CreateService();
        var playerId = Guid.NewGuid();
        await service.GrantAsync(playerId, new GrantRequestDto(50, 8, "grant", "g1"));

        var result = await service.RedeemAsync(playerId, new RedeemRequestDto("scarf_frost_knit", "redeem-1"));

        Assert.True(result.Success);
        Assert.Equal(3L, result.TicketsSpent);
        Assert.NotNull(result.LedgerEntryId);
        Assert.Equal(5L, result.Wallet.Tickets);
        Assert.Equal(50L, result.Wallet.Galleons);

        var inventory = Assert.Single(await service.GetInventoryAsync(playerId));
        Assert.Equal("scarf_frost_knit", inventory.ItemId);
        Assert.Equal(1, inventory.Quantity);

        var entry = Assert.Single(await service.GetLedgerAsync(playerId), x => x.Reason == "redeem");
        Assert.Equal(0L, entry.GalleonsDelta);
        Assert.Equal(-3L, entry.TicketsDelta);
        Assert.Equal("scarf_frost_knit", entry.ItemId);
    }

    [Fact]
    public async Task Redeem_RepeatSameKey_ReturnsOriginalResultWithoutDoubleDebit()
    {
        var service = CreateService();
        var playerId = Guid.NewGuid();
        await service.GrantAsync(playerId, new GrantRequestDto(0, 10, "grant", "g1"));
        var request = new RedeemRequestDto("robe_midnight_snow", "redeem-repeat");

        var first = await service.RedeemAsync(playerId, request);
        var replay = await service.RedeemAsync(playerId, request);

        Assert.True(first.Success);
        Assert.True(replay.Success);
        Assert.True(replay.IsReplay);
        Assert.Equal(first.LedgerEntryId, replay.LedgerEntryId);
        Assert.Equal(first.Wallet, replay.Wallet);
        Assert.Equal(5L, (await service.GetWalletAsync(playerId)).Tickets);
        Assert.Equal(1, Assert.Single(await service.GetInventoryAsync(playerId)).Quantity);
        Assert.Single(await service.GetLedgerAsync(playerId), x => x.Reason == "redeem");
    }

    [Fact]
    public async Task Redeem_KeyConflictWithDifferentItemOrOperation_ReturnsConflict()
    {
        var service = CreateService();
        var playerId = Guid.NewGuid();
        await service.GrantAsync(playerId, new GrantRequestDto(0, 20, "grant", "g1"));
        await service.RedeemAsync(playerId, new RedeemRequestDto("scarf_frost_knit", "shared-key"));

        var differentItem = await service.RedeemAsync(playerId, new RedeemRequestDto("robe_midnight_snow", "shared-key"));
        var differentOp = await service.AwardTicketsAsync(playerId, new AwardTicketsRequestDto(1, "minigame_reward", "shared-key"));

        Assert.Equal(ErrorCode.IdempotencyConflict, differentItem.ErrorCode);
        Assert.Equal(ErrorCode.IdempotencyConflict, differentOp.ErrorCode);
        Assert.Equal(17L, (await service.GetWalletAsync(playerId)).Tickets);
    }

    [Fact]
    public async Task Redeem_InsufficientTickets_DoesNotMutate()
    {
        var service = CreateService();
        var playerId = Guid.NewGuid();
        await service.GrantAsync(playerId, new GrantRequestDto(100, 2, "grant", "g1"));

        var result = await service.RedeemAsync(playerId, new RedeemRequestDto("scarf_frost_knit", "redeem-poor"));

        Assert.False(result.Success);
        Assert.Equal(ErrorCode.InsufficientFunds, result.ErrorCode);
        Assert.Equal(2L, (await service.GetWalletAsync(playerId)).Tickets);
        Assert.Empty(await service.GetInventoryAsync(playerId));
        Assert.DoesNotContain(await service.GetLedgerAsync(playerId), x => x.Reason == "redeem");
    }

    [Fact]
    public async Task Redeem_RejectsUnknownAndNonTicketItems()
    {
        var service = CreateService();
        var playerId = Guid.NewGuid();
        await service.GrantAsync(playerId, new GrantRequestDto(0, 20, "grant", "g1"));

        var unknown = await service.RedeemAsync(playerId, new RedeemRequestDto("unknown_item", "r1"));
        var galleonCosmetic = await service.RedeemAsync(playerId, new RedeemRequestDto("festive_robe", "r2"));
        var consumable = await service.RedeemAsync(playerId, new RedeemRequestDto("butterbeer", "r3"));
        var badKey = await service.RedeemAsync(playerId, new RedeemRequestDto("scarf_frost_knit", " "));

        Assert.Equal(ErrorCode.NotFound, unknown.ErrorCode);
        Assert.Equal(ErrorCode.InvalidPayload, galleonCosmetic.ErrorCode);
        Assert.Equal(ErrorCode.InvalidPayload, consumable.ErrorCode);
        Assert.Equal(ErrorCode.InvalidPayload, badKey.ErrorCode);
        Assert.Equal(20L, (await service.GetWalletAsync(playerId)).Tickets);
        Assert.Empty(await service.GetInventoryAsync(playerId));
    }

    [Fact]
    public async Task Redeem_ConcurrentDistinctKeys_NeverMakesTicketsNegative()
    {
        var service = CreateService();
        var playerId = Guid.NewGuid();
        await service.GrantAsync(playerId, new GrantRequestDto(0, 9, "grant", "g1"));

        var results = await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(i => Task.Run(() => service.RedeemAsync(playerId, new RedeemRequestDto("scarf_frost_knit", $"redeem-{i}")))));

        Assert.Equal(3, results.Count(x => x.Success));
        Assert.Equal(9, results.Count(x => x.ErrorCode == ErrorCode.InsufficientFunds));
        Assert.Equal(0L, (await service.GetWalletAsync(playerId)).Tickets);
        Assert.Equal(3, Assert.Single(await service.GetInventoryAsync(playerId)).Quantity);
        Assert.Equal(3, (await service.GetLedgerAsync(playerId)).Count(x => x.Reason == "redeem"));
    }

    [Fact]
    public async Task Redeem_ConcurrentSameKey_DebitsOnce()
    {
        var service = CreateService();
        var playerId = Guid.NewGuid();
        await service.GrantAsync(playerId, new GrantRequestDto(0, 10, "grant", "g1"));
        var request = new RedeemRequestDto("scarf_frost_knit", "same-key");

        var results = await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(_ => Task.Run(() => service.RedeemAsync(playerId, request))));

        Assert.All(results, x => Assert.True(x.Success));
        Assert.Single(results.Select(x => x.LedgerEntryId).Distinct());
        Assert.Equal(9, results.Count(x => x.IsReplay));
        Assert.Equal(7L, (await service.GetWalletAsync(playerId)).Tickets);
        Assert.Equal(1, Assert.Single(await service.GetInventoryAsync(playerId)).Quantity);
    }
}
