using Hogsmeade.Server.Modules.Magic;

namespace Hogsmeade.Server.Modules.Profile;

public sealed record HouseDefinition(
    string Id,
    string DisplayName,
    string RobeColor,
    string HatColor,
    string? RobeItemId,
    string? HatItemId,
    string AttackSpellId,
    string ProtectionSpellId,
    string HealingSpellId)
{
    public IReadOnlyList<string> SpellItemIds =>
        [$"spell_{AttackSpellId}", $"spell_{ProtectionSpellId}", $"spell_{HealingSpellId}"];
}

public static class PlayerProfileCatalog
{
    public const string Female = "female";
    public const string Male = "male";

    public static readonly IReadOnlyList<HouseDefinition> Houses =
    [
        new("gryffindor", "Гриффиндор", "festive_burgundy", "burgundy", "festive_robe", "hat_burgundy", "stupefy", "protego_maxima", "episkey"),
        new("slytherin", "Слизерин", "emerald", "forest", "robe_emerald", "hat_forest", "sectumsempra", "serpens_ward", "vulnera_sanentur"),
        new("pufenduy", "Пуфендуй", "midnight_snow", "snow", "robe_midnight_snow", "hat_snow", "expulso", "pufenduy_guard", "ferula"),
        new("hufflpaf", "Хафлпаф", "navy", "midnight", null, null, "expelliarmus", "hufflpaf_ward", "brackium_emendo"),
    ];

    public static bool IsGenderValid(string? gender) =>
        gender is Female or Male;

    public static HouseDefinition? GetHouse(string? faculty) =>
        Houses.FirstOrDefault(house => house.Id == faculty);

    public static IReadOnlyDictionary<string, string?> InitialCosmetics(HouseDefinition house) =>
        new Dictionary<string, string?>
        {
            ["robe_color"] = house.RobeItemId,
            ["hat_color"] = house.HatItemId,
        };

    public static IReadOnlyList<string> StarterItemIds(HouseDefinition house)
    {
        var items = new List<string>(MagicCatalog.StarterItemIds);
        items.AddRange(house.SpellItemIds);
        if (house.RobeItemId is not null) items.Add(house.RobeItemId);
        if (house.HatItemId is not null) items.Add(house.HatItemId);
        return items.Distinct(StringComparer.Ordinal).ToArray();
    }
}
