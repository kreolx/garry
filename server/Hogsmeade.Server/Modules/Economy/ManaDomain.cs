using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Magic;

namespace Hogsmeade.Server.Modules.Economy;

public readonly record struct ManaProgressionBonus(
    double MaxManaBonus,
    double RegenerationPercentPerMinuteBonus)
{
    public static ManaProgressionBonus Zero => default;
    public static ManaProgressionBonus None => default;
}

public static class ManaDomain
{
    public const double BaseMaxMana = 100.0;

    public static double ComputeMaxMana(IEnumerable<string> ownedItemIds, IShopCatalog catalog) =>
        ComputeMaxMana(ownedItemIds, Array.Empty<string>(), catalog);

    public static double ComputeMaxMana(
        IEnumerable<string> ownedItemIds,
        IEnumerable<string> equippedItemIds,
        IShopCatalog catalog,
        ManaProgressionBonus? progressionBonus = null)
    {
        var owned = new HashSet<string>(ownedItemIds, StringComparer.Ordinal);
        var maxMana = BaseMaxMana;

        var activeWand = MagicCatalog.ResolveActiveWand(owned);
        if (catalog.TryGet(activeWand.ItemId, out var wandItem) && wandItem.MaxManaBonus > 0)
        {
            maxMana += wandItem.MaxManaBonus;
        }

        var countedEquipped = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rawItemId in equippedItemIds)
        {
            if (string.IsNullOrWhiteSpace(rawItemId) || rawItemId.Any(char.IsControl))
            {
                continue;
            }

            var itemId = rawItemId.Trim();
            if (itemId.Length == 0
                || itemId.Length > 64
                || !countedEquipped.Add(itemId)
                || !owned.Contains(itemId))
            {
                continue;
            }

            if (catalog.TryGet(itemId, out var item)
                && item.Kind == ShopItemKind.Cosmetic
                && item.MaxManaBonus > 0)
            {
                maxMana += item.MaxManaBonus;
            }
        }

        return AddMaxManaBonus(maxMana, progressionBonus);
    }

    public static double AddMaxManaBonus(double maxMana, ManaProgressionBonus? progressionBonus)
    {
        var bonus = progressionBonus?.MaxManaBonus ?? 0.0;
        if (!double.IsFinite(bonus) || bonus <= 0.0)
        {
            return maxMana;
        }

        return maxMana + bonus;
    }

    public static double AddRegenerationBonus(double regenerationPercentPerMinute, ManaProgressionBonus? progressionBonus)
    {
        var bonus = progressionBonus?.RegenerationPercentPerMinuteBonus ?? 0.0;
        if (!double.IsFinite(bonus) || bonus == 0.0)
        {
            return regenerationPercentPerMinute;
        }

        return Math.Max(0.0, regenerationPercentPerMinute + bonus);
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
