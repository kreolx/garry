namespace Hogsmeade.Server.Modules.Realtime;

public sealed record BroomSpeedDefinition(string ItemId, long PriceGalleons, float SpeedMultiplier);

// Prices mirror ServerShopCatalog broom entries; higher price always yields a
// strictly higher speed multiplier. Unknown or unequipped brooms keep the
// original x1.50 movement multiplier.
public static class BroomSpeedCatalog
{
    public const float DefaultSpeedMultiplier = 1.5f;

    private static readonly BroomSpeedDefinition[] CatalogDefinitions =
    [
        new("broom_oak", 40, 1.50f),
        new("broom_frost", 75, 1.65f),
        new("broom_emerald", 100, 1.80f),
        new("broom_nocturne", 140, 2.00f),
        new("broom_phoenix", 200, 2.25f),
    ];

    private static readonly IReadOnlyDictionary<string, BroomSpeedDefinition> ById =
        CatalogDefinitions.ToDictionary(x => x.ItemId, StringComparer.Ordinal);

    public static IReadOnlyList<BroomSpeedDefinition> Definitions { get; } = Array.AsReadOnly(CatalogDefinitions);

    public static float GetSpeedMultiplier(string? broomId)
    {
        if (string.IsNullOrEmpty(broomId) || !ById.TryGetValue(broomId, out var definition))
        {
            return DefaultSpeedMultiplier;
        }

        return definition.SpeedMultiplier;
    }
}
