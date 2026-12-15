using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Persistence.Stores;

namespace Hogsmeade.Tests;

public sealed class UserFacingLocalizationTests
{
    [Fact]
    public void ShopCatalog_AllItemsAndConsumeEffects_AreLocalizedRussian()
    {
        var catalog = new Hogsmeade.Server.Modules.Economy.ServerShopCatalog();

        Assert.NotEmpty(catalog.Items);
        foreach (var item in catalog.Items)
        {
            Assert.True(ContainsCyrillic(item.Title), $"{item.ItemId}: title is not localized: {item.Title}");
            Assert.True(ContainsCyrillic(item.Description), $"{item.ItemId}: description is not localized: {item.Description}");
            if (item.ConsumeEffect is not null)
            {
                Assert.True(
                    ContainsCyrillic(item.ConsumeEffect.DisplayText),
                    $"{item.ItemId}: consume effect display text is not localized: {item.ConsumeEffect.DisplayText}");
            }
        }
    }

    [Fact]
    public async Task EconomyService_CommonFailures_AreLocalizedRussian()
    {
        var db = new InMemoryEconomyDatabase();
        var service = new EconomyService(new InMemoryEconomyStore(db), new ServerShopCatalog());
        var playerId = Guid.NewGuid();
        await service.GetWalletAsync(playerId);

        var poorPurchase = await service.PurchaseAsync(playerId, new PurchaseRequestDto("butterbeer", 1, "buy-poor"));
        Assert.False(poorPurchase.Success);
        Assert.Equal(ErrorCode.InsufficientFunds, poorPurchase.ErrorCode);
        Assert.True(ContainsCyrillic(poorPurchase.Message!), $"Insufficient funds message is not localized: {poorPurchase.Message}");

        var unknownPurchase = await service.PurchaseAsync(playerId, new PurchaseRequestDto("missing_item", 1, "buy-unknown"));
        Assert.False(unknownPurchase.Success);
        Assert.Equal(ErrorCode.NotFound, unknownPurchase.ErrorCode);
        Assert.True(ContainsCyrillic(unknownPurchase.Message!), $"Unknown item message is not localized: {unknownPurchase.Message}");

        var ticketOnlyPurchase = await service.PurchaseAsync(playerId, new PurchaseRequestDto("scarf_frost_knit", 1, "buy-ticket-item"));
        Assert.False(ticketOnlyPurchase.Success);
        Assert.Equal(ErrorCode.InvalidPayload, ticketOnlyPurchase.ErrorCode);
        Assert.True(ContainsCyrillic(ticketOnlyPurchase.Message!), $"Ticket-only purchase message is not localized: {ticketOnlyPurchase.Message}");

        var galleonCosmeticRedeem = await service.RedeemAsync(playerId, new RedeemRequestDto("festive_robe", "redeem-galleon-item"));
        Assert.False(galleonCosmeticRedeem.Success);
        Assert.Equal(ErrorCode.InvalidPayload, galleonCosmeticRedeem.ErrorCode);
        Assert.True(ContainsCyrillic(galleonCosmeticRedeem.Message!), $"Non-ticket redeem message is not localized: {galleonCosmeticRedeem.Message}");

        var poorRedeem = await service.RedeemAsync(playerId, new RedeemRequestDto("scarf_frost_knit", "redeem-poor"));
        Assert.False(poorRedeem.Success);
        Assert.Equal(ErrorCode.InsufficientFunds, poorRedeem.ErrorCode);
        Assert.True(ContainsCyrillic(poorRedeem.Message!), $"Insufficient tickets message is not localized: {poorRedeem.Message}");

        var emptyConsume = await service.ConsumeAsync(playerId, new ConsumeRequestDto("butterbeer", "consume-empty"));
        Assert.False(emptyConsume.Success);
        Assert.Equal(ErrorCode.Conflict, emptyConsume.ErrorCode);
        Assert.True(ContainsCyrillic(emptyConsume.Message!), $"Empty inventory consume message is not localized: {emptyConsume.Message}");

        var poorSpend = await service.SpendAsync(playerId, new SpendRequestDto(10, "test_spend", "spend-poor"));
        Assert.False(poorSpend.Success);
        Assert.Equal(ErrorCode.InsufficientFunds, poorSpend.ErrorCode);
        Assert.True(ContainsCyrillic(poorSpend.Message!), $"Insufficient funds spend message is not localized: {poorSpend.Message}");
    }

    private static bool ContainsCyrillic(string text) => text.Any(c => c is >= 'А' and <= 'я' or 'Ё' or 'ё');
}
