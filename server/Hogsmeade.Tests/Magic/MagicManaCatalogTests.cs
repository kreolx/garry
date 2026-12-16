using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.Magic;

namespace Hogsmeade.Tests.Magic;

public sealed class MagicManaCatalogTests
{
    [Fact]
    public void Wands_ExposeManaCostMultiplier_AndMaxManaBonus()
    {
        var multipliers = MagicCatalog.Wands.Select(w => w.ManaCostMultiplier).ToArray();
        Assert.Equal([1f, 0.9f, 0.78f, 0.64f, 0.5f], multipliers);
        Assert.True(multipliers.Zip(multipliers.Skip(1), (a, b) => b < a).All(x => x));
        Assert.Equal(0u, MagicCatalog.Wands.Single(w => w.ItemId == MagicCatalog.StarterWandId).MaxManaBonus);
        Assert.All(MagicCatalog.Wands.Where(w => w.ItemId != MagicCatalog.StarterWandId), w => Assert.True(w.MaxManaBonus > 0));
    }

    [Fact]
    public void Spells_HaveDistinctManaBonuses_ForPurchasableOnes()
    {
        var learned = MagicCatalog.Spells.Where(s => s.PriceGalleons > 0).ToArray();
        Assert.All(learned, s => Assert.True(s.ManaCost > 0, s.SpellId));
        Assert.Equal(learned.Length, learned.Select(s => s.MaxManaBonus).Distinct().Count());
        Assert.All(MagicCatalog.Spells.Where(s => s.PriceGalleons == 0), s => Assert.Equal(0u, s.MaxManaBonus));
    }

    [Fact]
    public void BuildMagicState_WithoutMana_KeepsProtoManaUnset_AndFillsDescriptors()
    {
        var state = MagicCatalog.BuildMagicState([]);

        Assert.Null(state.Mana);
        Assert.All(state.Wands, wand =>
        {
            Assert.True(wand.ManaCostMultiplier > 0);
            Assert.Equal(MagicCatalog.Wands.Single(w => w.ItemId == wand.ItemId).MaxManaBonus, wand.MaxManaBonus);
        });
        Assert.All(state.Spells, spell =>
        {
            Assert.Equal(MagicCatalog.Spells.Single(s => s.SpellId == spell.SpellId).ManaCost, spell.ManaCost);
            Assert.Equal(MagicCatalog.Spells.Single(s => s.SpellId == spell.SpellId).MaxManaBonus, spell.MaxManaBonus);
        });
    }

    [Fact]
    public void BuildMagicState_WithMana_PopulatesProtoMana()
    {
        var mana = new ManaStateDto(42.5, 211.0, 1.5);

        var state = MagicCatalog.BuildMagicState([], mana);

        Assert.NotNull(state.Mana);
        Assert.Equal(42.5, state.Mana.CurrentMana, 6);
        Assert.Equal(211.0, state.Mana.MaxMana, 6);
        Assert.Equal(1.5, state.Mana.RegenerationPercentPerMinute, 6);
    }

    [Fact]
    public void ManaStateDto_RoundTripsThroughProtoMapping()
    {
        var mana = new ManaStateDto(7.25, 150.0, 2.0);

        var proto = mana.ToProto();
        var restored = new ManaStateDto(proto.CurrentMana, proto.MaxMana, proto.RegenerationPercentPerMinute);

        Assert.Equal(mana, restored);
    }
}
