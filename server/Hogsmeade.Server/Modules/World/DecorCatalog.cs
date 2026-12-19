namespace Hogsmeade.Server.Modules.World;

public static class DecorCatalog
{
    private static readonly IReadOnlyDictionary<string, (float Width, float Height)> Sizes =
        new Dictionary<string, (float Width, float Height)>(StringComparer.Ordinal)
        {
            ["fir"] = (18f, 18f),
            ["snowdrift"] = (24f, 16f),
            ["snowman"] = (18f, 16f),
            ["cart"] = (26f, 18f),
            ["bench"] = (28f, 14f),
            ["lamp"] = (10f, 10f),
            ["sign"] = (10f, 10f),
            ["rubble"] = (20f, 14f),
            ["castle_tower"] = (42f, 42f),
            ["castle_wall"] = (64f, 20f),
            ["fountain"] = (72f, 72f),
            ["carousel"] = (84f, 84f),
            ["ferris_wheel"] = (84f, 56f),
            ["christmas_tree"] = (46f, 34f),
            ["ice_rink"] = (150f, 84f),
            ["gazebo"] = (76f, 64f),
            ["market_stall"] = (60f, 42f),
            ["gift_stack"] = (30f, 22f),
            ["candy_cane"] = (12f, 12f),
            ["snow_fort"] = (60f, 40f),
            ["festive_lamp"] = (12f, 12f),
            ["sled"] = (28f, 16f),
        };

    public static IReadOnlyDictionary<string, (float Width, float Height)> All => Sizes;

    public static bool TryGetSize(string? template, out float width, out float height)
    {
        if (template is not null && Sizes.TryGetValue(template, out var size))
        {
            width = size.Width;
            height = size.Height;
            return true;
        }

        width = 0f;
        height = 0f;
        return false;
    }
}
