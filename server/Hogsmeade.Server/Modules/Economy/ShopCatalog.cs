using Hogsmeade.Contracts.Protocol;

namespace Hogsmeade.Server.Modules.Economy;

public interface IShopCatalog
{
    ulong CatalogVersion { get; }
    IReadOnlyList<ShopItemDto> Items { get; }
    bool TryGet(string? itemId, out ShopItemDto item);
}

public sealed class ServerShopCatalog : IShopCatalog
{
    public const string ButterbeerItemId = "butterbeer";
    public const int MaxItemIdLength = 48;
    public const uint MaxQuantityPerOperation = 999;

    private static readonly IReadOnlyList<ShopItemDto> CatalogItems =
    [
        new ShopItemDto(
            ButterbeerItemId,
            "Butterbeer",
            "Warm frothy butterbeer from the Three Broomsticks. Purely cosmetic foam moustache.",
            ShopItemKind.Consumable,
            5,
            "butterbeer",
            """{"shop":"three_broomsticks","flavor":"butterscotch"}""",
            new ConsumeEffectDto("butterbeer_foam_moustache", "A frothy foam moustache appears for a moment.", 30)),

        new ShopItemDto(
            "hot_cocoa",
            "Winter Hot Cocoa",
            "Rich hot chocolate with marshmallows. Adds a brief cosmetic steam sparkle.",
            ShopItemKind.Consumable,
            8,
            "hot_cocoa",
            """{"shop":"three_broomsticks","flavor":"chocolate"}""",
            new ConsumeEffectDto("cocoa_steam_sparkle", "A swirl of sweet cocoa steam sparkles around you.", 20)),

        new ShopItemDto(
            "gingerbread_cookie",
            "Gingerbread Cookie",
            "A crisp gingerbread biscuit from Honeydukes with a harmless crumbly trail effect.",
            ShopItemKind.Consumable,
            4,
            "gingerbread_cookie",
            """{"shop":"honeydukes","flavor":"gingerbread"}""",
            new ConsumeEffectDto("gingerbread_crumb_trail", "A few harmless gingerbread crumbs tumble down.", 15)),

        new ShopItemDto(
            "honeydukes_gift",
            "Honeydukes Gift Box",
            "A wrapped winter gift box that bursts into cosmetic confetti when opened.",
            ShopItemKind.Consumable,
            20,
            "honeydukes_gift",
            """{"shop":"honeydukes","gift":true}""",
            new ConsumeEffectDto("gift_confetti_burst", "A burst of colorful winter confetti surrounds you.", 10)),

        new ShopItemDto(
            "festive_robe",
            "Festive Burgundy Robe",
            "A cozy winter robe cosmetic for your wizard appearance.",
            ShopItemKind.Cosmetic,
            60,
            "festive_robe",
            """{"slot":"robe_color","value":"festive_burgundy"}"""),

        new ShopItemDto(
            "wand_trail_starlight",
            "Starlight Wand Trail",
            "A cosmetic starlight shimmer that follows your wand tip.",
            ShopItemKind.Cosmetic,
            35,
            "wand_trail_starlight",
            """{"slot":"wand_trail","value":"starlight"}"""),

        new ShopItemDto(
            "scarf_frost_knit",
            "Frost-Knit Scarf",
            "A prize-only cozy scarf knitted with enchanted frost patterns. Purely cosmetic.",
            ShopItemKind.Cosmetic,
            0,
            "scarf_frost_knit",
            """{"slot":"accessory_id","value":"scarf_frost_knit"}""",
            PriceTickets: 3),

        new ShopItemDto(
            "robe_midnight_snow",
            "Midnight Snow Robe",
            "A prize-only deep indigo robe dusted with shimmering snowflakes. Purely cosmetic.",
            ShopItemKind.Cosmetic,
            0,
            "robe_midnight_snow",
            """{"slot":"robe_color","value":"midnight_snow"}""",
            PriceTickets: 5),
    ];

    private static readonly Dictionary<string, ShopItemDto> ById =
        CatalogItems.ToDictionary(x => x.ItemId, StringComparer.Ordinal);

    public static readonly IReadOnlySet<string> CosmeticSlots =
        new HashSet<string>(["skin_id", "robe_color", "accessory_id", "wand_trail"], StringComparer.Ordinal);

    public ulong CatalogVersion => 2;

    public IReadOnlyList<ShopItemDto> Items => CatalogItems;

    public bool TryGet(string? itemId, out ShopItemDto item)
    {
        if (!string.IsNullOrEmpty(itemId) && ById.TryGetValue(itemId, out var found))
        {
            item = found;
            return true;
        }

        item = null!;
        return false;
    }

    public static bool TryGetCosmeticAppearance(ShopItemDto item, out string slot, out string value)
    {
        slot = string.Empty;
        value = string.Empty;
        if (item.Kind != ShopItemKind.Cosmetic || string.IsNullOrWhiteSpace(item.MetadataJson))
        {
            return false;
        }

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(item.MetadataJson);
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("slot", out var slotProp)
                || !doc.RootElement.TryGetProperty("value", out var valueProp)
                || slotProp.ValueKind != System.Text.Json.JsonValueKind.String
                || valueProp.ValueKind != System.Text.Json.JsonValueKind.String)
            {
                return false;
            }

            var parsedSlot = slotProp.GetString();
            var parsedValue = valueProp.GetString();
            if (string.IsNullOrWhiteSpace(parsedSlot) || !CosmeticSlots.Contains(parsedSlot)
                || string.IsNullOrWhiteSpace(parsedValue) || parsedValue.Length > 64)
            {
                return false;
            }

            slot = parsedSlot;
            value = parsedValue;
            return true;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }
}
