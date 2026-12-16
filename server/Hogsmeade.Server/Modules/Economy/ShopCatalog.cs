using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Magic;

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

    private static readonly IReadOnlyList<ShopItemDto> CatalogItems = new List<ShopItemDto>
    {
        new ShopItemDto(
            ButterbeerItemId,
            "Сливочное пиво",
            "Тёплое пенистое сливочное пиво из «Трёх метёл». Чисто косметические пенные усы.",
            ShopItemKind.Consumable,
            5,
            "butterbeer",
            """{"shop":"three_broomsticks","flavor":"butterscotch"}""",
            new ConsumeEffectDto("butterbeer_foam_moustache", "На мгновение появляются пенные усы.", 30)),

        new ShopItemDto(
            "hot_cocoa",
            "Зимнее горячее какао",
            "Густой горячий шоколад с маршмеллоу. Добавляет краткое косметическое облачко пара.",
            ShopItemKind.Consumable,
            8,
            "hot_cocoa",
            """{"shop":"three_broomsticks","flavor":"chocolate"}""",
            new ConsumeEffectDto("cocoa_steam_sparkle", "Вокруг вас сверкает сладкий шоколадный пар.", 20)),

        new ShopItemDto(
            "gingerbread_cookie",
            "Имбирный пряник",
            "Хрустящее имбирное печенье из «Сладкого королевства» с безобидным следом крошек.",
            ShopItemKind.Consumable,
            4,
            "gingerbread_cookie",
            """{"shop":"honeydukes","flavor":"gingerbread"}""",
            new ConsumeEffectDto("gingerbread_crumb_trail", "Сверху осыпается несколько безобидных имбирных крошек.", 15)),

        new ShopItemDto(
            "honeydukes_gift",
            "Подарочная коробка «Мёд и дюки»",
            "Завёрнутая зимняя подарочная коробка, которая при открытии рассыпается косметическим конфетти.",
            ShopItemKind.Consumable,
            20,
            "honeydukes_gift",
            """{"shop":"honeydukes","gift":true}""",
            new ConsumeEffectDto("gift_confetti_burst", "Вокруг вас разлетается разноцветное зимнее конфетти.", 10)),

        new ShopItemDto(
            "festive_robe",
            "Праздничная бордовая мантия",
            "Уютная зимняя мантия для вашего волшебного образа.",
            ShopItemKind.Cosmetic,
            60,
            "festive_robe",
            """{"slot":"robe_color","value":"festive_burgundy"}"""),

        new ShopItemDto(
            "wand_trail_starlight",
            "Звёздный след волшебной палочки",
            "Косметическое звёздное мерцание, следующее за кончиком палочки.",
            ShopItemKind.Cosmetic,
            35,
            "wand_trail_starlight",
            """{"slot":"wand_trail","value":"starlight"}"""),

        new ShopItemDto(
            "scarf_frost_knit",
            "Морозный вязаный шарф",
            "Уютный шарф только за призовые билеты, связанный с чарами морозных узоров. Чисто косметический.",
            ShopItemKind.Cosmetic,
            0,
            "scarf_frost_knit",
            """{"slot":"accessory_id","value":"scarf_frost_knit"}""",
            PriceTickets: 3),

        new ShopItemDto(
            "robe_midnight_snow",
            "Мантия полуночного снега",
            "Глубокая индиговая мантия только за призовые билеты, припорошённая мерцающими снежинками. Чисто косметическая.",
            ShopItemKind.Cosmetic,
            0,
            "robe_midnight_snow",
            """{"slot":"robe_color","value":"midnight_snow"}""",
            PriceTickets: 5),
    }.Concat(MagicCatalog.ShopItems).ToArray();

    private static readonly Dictionary<string, ShopItemDto> ById =
        CatalogItems.ToDictionary(x => x.ItemId, StringComparer.Ordinal);

    public static readonly IReadOnlySet<string> CosmeticSlots =
        new HashSet<string>(["skin_id", "robe_color", "accessory_id", "wand_trail"], StringComparer.Ordinal);

    public ulong CatalogVersion => 3;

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
