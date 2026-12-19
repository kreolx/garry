using Hogsmeade.Server.Modules.Magic;
using Hogsmeade.Server.Modules.Profile;

namespace Hogsmeade.Tests.Profile;

public sealed class PlayerProfileCatalogTests
{
    [Fact]
    public void Houses_HaveUniqueAttackProtectionAndHealingStarters()
    {
        Assert.Equal(4, PlayerProfileCatalog.Houses.Count);
        Assert.Equal(4, PlayerProfileCatalog.Houses.Select(house => house.Id).Distinct().Count());
        Assert.Equal(4, PlayerProfileCatalog.Houses.Select(house => house.AttackSpellId).Distinct().Count());
        Assert.Equal(4, PlayerProfileCatalog.Houses.Select(house => house.ProtectionSpellId).Distinct().Count());
        Assert.Equal(4, PlayerProfileCatalog.Houses.Select(house => house.HealingSpellId).Distinct().Count());
        Assert.Equal(4, PlayerProfileCatalog.Houses.Select(house => house.RobeColor).Distinct().Count());

        foreach (var house in PlayerProfileCatalog.Houses)
        {
            Assert.True(MagicCatalog.TryGetSpell(house.AttackSpellId, out var attack));
            Assert.True(MagicCatalog.TryGetSpell(house.ProtectionSpellId, out var protection));
            Assert.True(MagicCatalog.TryGetSpell(house.HealingSpellId, out var healing));
            Assert.Equal(MagicCatalog.CategoryDamage, attack.Category);
            Assert.Equal(MagicCatalog.CategoryProtection, protection.Category);
            Assert.Equal(MagicCatalog.CategoryHealing, healing.Category);
            Assert.Contains(attack.ItemId, PlayerProfileCatalog.StarterItemIds(house));
            Assert.Contains(protection.ItemId, PlayerProfileCatalog.StarterItemIds(house));
            Assert.Contains(healing.ItemId, PlayerProfileCatalog.StarterItemIds(house));
        }
    }
}
