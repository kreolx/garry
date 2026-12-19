using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Persistence.Stores;

namespace Hogsmeade.Tests.Economy;

public sealed class WardrobeCosmeticsTests
{
    private static (AccountSettingsService Settings, EconomyService Economy) CreateServices()
    {
        var db = new InMemoryEconomyDatabase();
        var catalog = new ServerShopCatalog();
        var economy = new EconomyService(new InMemoryEconomyStore(db), catalog);
        var settings = new AccountSettingsService(new InMemoryAccountSettingsStore(db), catalog);
        return (settings, economy);
    }

    private static UpdateAccountSettingsRequestDto ValidRequest(
        string quality = "low",
        bool reducedMotion = true,
        bool mute = true,
        double volume = 0.4,
        Dictionary<string, string>? equipped = null) =>
        new(quality, reducedMotion, mute, null, volume, equipped);

    [Fact]
    public void Catalog_BumpsVersion_AndExposesWardrobeCosmeticSlots()
    {
        var catalog = new ServerShopCatalog();

        Assert.Equal(6UL, catalog.CatalogVersion);
        Assert.Contains("robe_color", ServerShopCatalog.CosmeticSlots);
        Assert.Contains("scarf_color", ServerShopCatalog.CosmeticSlots);
        Assert.Contains("hat_color", ServerShopCatalog.CosmeticSlots);
        Assert.Contains("skin_id", ServerShopCatalog.CosmeticSlots);
        Assert.Contains("accessory_id", ServerShopCatalog.CosmeticSlots);
        Assert.Contains("wand_trail", ServerShopCatalog.CosmeticSlots);
        Assert.Contains("broom_id", ServerShopCatalog.CosmeticSlots);
    }

    [Theory]
    [InlineData("robe_emerald", "robe_color", "emerald", 45L)]
    [InlineData("robe_plum", "robe_color", "plum", 50L)]
    [InlineData("scarf_gold", "scarf_color", "gold", 25L)]
    [InlineData("scarf_crimson", "scarf_color", "crimson", 30L)]
    [InlineData("scarf_frost", "scarf_color", "frost", 35L)]
    [InlineData("scarf_pine", "scarf_color", "pine", 40L)]
    [InlineData("hat_burgundy", "hat_color", "burgundy", 25L)]
    [InlineData("hat_forest", "hat_color", "forest", 30L)]
    [InlineData("hat_plum", "hat_color", "plum", 35L)]
    [InlineData("hat_snow", "hat_color", "snow", 40L)]
    [InlineData("broom_oak", "broom_id", "oak", 40L)]
    public void Catalog_ContainsNewWardrobeCosmetic_WithExpectedMetadata(
        string itemId,
        string expectedSlot,
        string expectedValue,
        long expectedPriceGalleons)
    {
        var catalog = new ServerShopCatalog();

        Assert.True(catalog.TryGet(itemId, out var item));
        Assert.Contains(catalog.Items, x => x.ItemId == itemId);
        Assert.Equal(itemId, item.ItemId);
        Assert.Equal(ShopItemKind.Cosmetic, item.Kind);
        Assert.Equal(expectedPriceGalleons, item.PriceGalleons);
        Assert.True(item.PriceGalleons > 0);
        Assert.Null(item.PriceTickets);
        Assert.True(ServerShopCatalog.TryGetCosmeticAppearance(item, out var slot, out var value));
        Assert.Equal(expectedSlot, slot);
        Assert.Equal(expectedValue, value);
    }

    [Fact]
    public async Task PurchaseAndEquip_OneItemPerNewSlot_SucceedsAndPersists()
    {
        var (settings, economy) = CreateServices();
        var playerId = Guid.NewGuid();
        await economy.GrantAsync(playerId, new GrantRequestDto(95, 0, "grant", "g1"));

        var robePurchase = await economy.PurchaseAsync(playerId, new PurchaseRequestDto("robe_emerald", 1, "buy-robe-emerald"));
        var scarfPurchase = await economy.PurchaseAsync(playerId, new PurchaseRequestDto("scarf_gold", 1, "buy-scarf-gold"));
        var hatPurchase = await economy.PurchaseAsync(playerId, new PurchaseRequestDto("hat_burgundy", 1, "buy-hat-burgundy"));

        Assert.True(robePurchase.Success);
        Assert.True(scarfPurchase.Success);
        Assert.True(hatPurchase.Success);
        Assert.Equal(0L, (await economy.GetWalletAsync(playerId)).Galleons);

        var equipped = await settings.UpdateAsync(playerId, ValidRequest(equipped: new()
        {
            ["robe_color"] = "robe_emerald",
            ["scarf_color"] = "scarf_gold",
            ["hat_color"] = "hat_burgundy",
        }));

        Assert.True(equipped.Success);
        Assert.NotNull(equipped.Settings);
        Assert.Equal("robe_emerald", equipped.Settings.EquippedCosmetics["robe_color"]);
        Assert.Equal("scarf_gold", equipped.Settings.EquippedCosmetics["scarf_color"]);
        Assert.Equal("hat_burgundy", equipped.Settings.EquippedCosmetics["hat_color"]);

        var persisted = await settings.GetAsync(playerId);

        Assert.True(persisted.Success);
        Assert.NotNull(persisted.Settings);
        Assert.Equal("robe_emerald", persisted.Settings.EquippedCosmetics["robe_color"]);
        Assert.Equal("scarf_gold", persisted.Settings.EquippedCosmetics["scarf_color"]);
        Assert.Equal("hat_burgundy", persisted.Settings.EquippedCosmetics["hat_color"]);
    }

    [Theory]
    [InlineData("robe_emerald", "robe_color")]
    [InlineData("robe_plum", "robe_color")]
    [InlineData("scarf_gold", "scarf_color")]
    [InlineData("scarf_crimson", "scarf_color")]
    [InlineData("scarf_frost", "scarf_color")]
    [InlineData("scarf_pine", "scarf_color")]
    [InlineData("hat_burgundy", "hat_color")]
    [InlineData("hat_forest", "hat_color")]
    [InlineData("hat_plum", "hat_color")]
    [InlineData("hat_snow", "hat_color")]
    public async Task PurchaseAndEquip_EachNewCosmeticInItsOwnSlot_Succeeds(string itemId, string slot)
    {
        var (settings, economy) = CreateServices();
        var playerId = Guid.NewGuid();
        await economy.GrantAsync(playerId, new GrantRequestDto(500, 0, "grant", "g1"));

        var purchase = await economy.PurchaseAsync(playerId, new PurchaseRequestDto(itemId, 1, $"buy-{itemId}"));
        Assert.True(purchase.Success);

        var update = await settings.UpdateAsync(playerId, ValidRequest(equipped: new() { [slot] = itemId }));

        Assert.True(update.Success);
        Assert.NotNull(update.Settings);
        Assert.Equal(itemId, update.Settings.EquippedCosmetics[slot]);

        var reloaded = await settings.GetAsync(playerId);
        Assert.True(reloaded.Success);
        Assert.NotNull(reloaded.Settings);
        Assert.Equal(itemId, reloaded.Settings.EquippedCosmetics[slot]);
    }

    [Theory]
    [InlineData("hat_burgundy", "scarf_color")]
    [InlineData("hat_burgundy", "robe_color")]
    [InlineData("scarf_gold", "hat_color")]
    [InlineData("scarf_gold", "robe_color")]
    [InlineData("robe_emerald", "scarf_color")]
    [InlineData("robe_emerald", "hat_color")]
    [InlineData("hat_burgundy", "accessory_id")]
    [InlineData("scarf_gold", "wand_trail")]
    public async Task UpdateSettings_RejectsOwnedWardrobeItemInMismatchedSlot(string itemId, string targetSlot)
    {
        var (settings, economy) = CreateServices();
        var playerId = Guid.NewGuid();
        await economy.GrantAsync(playerId, new GrantRequestDto(500, 0, "grant", "g1"));
        var purchase = await economy.PurchaseAsync(playerId, new PurchaseRequestDto(itemId, 1, $"buy-{itemId}"));
        Assert.True(purchase.Success);

        var result = await settings.UpdateAsync(playerId, ValidRequest(equipped: new() { [targetSlot] = itemId }));

        Assert.False(result.Success);
        Assert.Equal(ErrorCode.InvalidPayload, result.ErrorCode);
        var persisted = await settings.GetAsync(playerId);
        Assert.True(persisted.Success);
        Assert.Empty(persisted.Settings!.EquippedCosmetics);
    }

    [Theory]
    [InlineData("robe_color", "robe_plum")]
    [InlineData("scarf_color", "scarf_crimson")]
    [InlineData("hat_color", "hat_snow")]
    public async Task UpdateSettings_RejectsUnownedWardrobeItem(string slot, string itemId)
    {
        var (settings, _) = CreateServices();
        var playerId = Guid.NewGuid();

        var result = await settings.UpdateAsync(playerId, ValidRequest(equipped: new() { [slot] = itemId }));

        Assert.False(result.Success);
        Assert.Equal(ErrorCode.PermissionDenied, result.ErrorCode);
        var persisted = await settings.GetAsync(playerId);
        Assert.True(persisted.Success);
        Assert.Empty(persisted.Settings!.EquippedCosmetics);
    }

    [Fact]
    public async Task UpdateSettings_OwningAnotherItemInSameSlot_DoesNotAllowEquippingUnownedItem()
    {
        var (settings, economy) = CreateServices();
        var playerId = Guid.NewGuid();
        await economy.GrantAsync(playerId, new GrantRequestDto(200, 0, "grant", "g1"));
        var purchase = await economy.PurchaseAsync(playerId, new PurchaseRequestDto("robe_emerald", 1, "buy-robe-emerald"));
        Assert.True(purchase.Success);

        var valid = await settings.UpdateAsync(playerId, ValidRequest(equipped: new() { ["robe_color"] = "robe_emerald" }));
        Assert.True(valid.Success);

        var unowned = await settings.UpdateAsync(playerId, ValidRequest(equipped: new() { ["robe_color"] = "robe_plum" }));

        Assert.False(unowned.Success);
        Assert.Equal(ErrorCode.PermissionDenied, unowned.ErrorCode);
        var persisted = await settings.GetAsync(playerId);
        Assert.Equal("robe_emerald", persisted.Settings!.EquippedCosmetics["robe_color"]);
    }

    [Theory]
    [InlineData("scarf_color", "nonexistent")]
    [InlineData("hat_color", "nonexistent")]
    [InlineData("robe_color", "nonexistent")]
    public async Task UpdateSettings_RejectsUnknownItemInWardrobeSlot_WithNotFound(string slot, string itemId)
    {
        var (settings, economy) = CreateServices();
        var playerId = Guid.NewGuid();
        await economy.GrantAsync(playerId, new GrantRequestDto(500, 0, "grant", "g1"));

        var result = await settings.UpdateAsync(playerId, ValidRequest(equipped: new() { [slot] = itemId }));

        Assert.False(result.Success);
        Assert.Equal(ErrorCode.NotFound, result.ErrorCode);
    }

    [Theory]
    [InlineData("scarf_style", "scarf_gold")]
    [InlineData("hat_style", "hat_burgundy")]
    public async Task UpdateSettings_RejectsUnknownWardrobeSlot_WithInvalidPayload(string slot, string itemId)
    {
        var (settings, economy) = CreateServices();
        var playerId = Guid.NewGuid();
        await economy.GrantAsync(playerId, new GrantRequestDto(500, 0, "grant", "g1"));
        var purchase = await economy.PurchaseAsync(playerId, new PurchaseRequestDto(itemId, 1, $"buy-{itemId}"));
        Assert.True(purchase.Success);

        var result = await settings.UpdateAsync(playerId, ValidRequest(equipped: new() { [slot] = itemId }));

        Assert.False(result.Success);
        Assert.Equal(ErrorCode.InvalidPayload, result.ErrorCode);
    }
}
