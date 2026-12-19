using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.Magic;
using Hogsmeade.Server.Modules.Profile;

namespace Hogsmeade.Tests.Economy;

public sealed class BroomShopTests
{
    [Fact]
    public void Brooms_AreShopOnlyCosmeticsAndNeverStarterItems()
    {
        var catalog = new ServerShopCatalog();
        var brooms = catalog.Items.Where(item => item.ItemId.StartsWith("broom_", StringComparison.Ordinal)).ToArray();
        Assert.Equal(5, brooms.Length);
        Assert.All(brooms, item =>
        {
            Assert.Equal(ShopItemKind.Cosmetic, item.Kind);
            Assert.True(item.PriceGalleons > 0);
            Assert.True(ServerShopCatalog.TryGetCosmeticAppearance(item, out var slot, out _));
            Assert.Equal("broom_id", slot);
            Assert.DoesNotContain(item.ItemId, MagicCatalog.StarterItemIds);
            foreach (var house in PlayerProfileCatalog.Houses)
            {
                Assert.DoesNotContain(item.ItemId, PlayerProfileCatalog.StarterItemIds(house));
            }
        });
    }
}
