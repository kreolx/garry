using Hogsmeade.Server.Modules.Magic;

namespace Hogsmeade.Server.Modules.Economy;

public static class ManaDomain
{
    public const double BaseMaxMana = 100.0;

    public static double ComputeMaxMana(IEnumerable<string> ownedItemIds, IShopCatalog catalog)
    {
        var maxMana = BaseMaxMana;
        foreach (var itemId in ownedItemIds.Distinct(StringComparer.Ordinal))
        {
            if (catalog.TryGet(itemId, out var item) && item.MaxManaBonus > 0)
            {
                maxMana += item.MaxManaBonus;
            }
        }

        return maxMana;
    }

    public static double ApplyRegeneration(
        double currentMana,
        double maxMana,
        DateTimeOffset updatedAtUtc,
        DateTimeOffset nowUtc,
        double regenerationPercentPerMinute)
    {
        if (nowUtc <= updatedAtUtc)
        {
            return Math.Min(currentMana, maxMana);
        }

        var elapsedMinutes = (nowUtc - updatedAtUtc).TotalMinutes;
        var restored = maxMana * (regenerationPercentPerMinute / 100.0) * elapsedMinutes;
        return Math.Min(maxMana, currentMana + restored);
    }

    public static int CalculateManaCost(SpellDefinition spell, WandDefinition wand)
    {
        var multiplier = double.IsFinite(wand.ManaCostMultiplier) && wand.ManaCostMultiplier > 0
            ? wand.ManaCostMultiplier
            : 1f;
        var cost = Math.Ceiling(spell.ManaCost * (double)multiplier);
        return Math.Max(1, (int)cost);
    }
}
