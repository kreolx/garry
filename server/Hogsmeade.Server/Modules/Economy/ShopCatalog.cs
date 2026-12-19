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
    public const string ManaPotionItemId = "mana_potion";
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
            new ConsumeEffectDto("butterbeer_foam_moustache", "На мгновение появляются пенные усы и поднимается немного магических сил.", 30, ManaRestorePercent: 6),
            MaxManaBonus: 5),

        new ShopItemDto(
            "hot_cocoa",
            "Зимнее горячее какао",
            "Густой горячий шоколад с маршмеллоу. Добавляет краткое косметическое облачко пара.",
            ShopItemKind.Consumable,
            8,
            "hot_cocoa",
            """{"shop":"three_broomsticks","flavor":"chocolate"}""",
            new ConsumeEffectDto("cocoa_steam_sparkle", "Вокруг вас сверкает сладкий шоколадный пар и магия понемногу восстанавливается.", 20, ManaRestorePercent: 9),
            MaxManaBonus: 8),

        new ShopItemDto(
            "gingerbread_cookie",
            "Имбирный пряник",
            "Хрустящее имбирное печенье из «Сладкого королевства» с безобидным следом крошек.",
            ShopItemKind.Consumable,
            4,
            "gingerbread_cookie",
            """{"shop":"honeydukes","flavor":"gingerbread"}""",
            new ConsumeEffectDto("gingerbread_crumb_trail", "Сверху осыпается несколько безобидных имбирных крошек, а манна слегка подрастает.", 15, ManaRestorePercent: 12),
            MaxManaBonus: 11),

        new ShopItemDto(
            "honeydukes_gift",
            "Подарочная коробка «Мёд и дюки»",
            "Завёрнутая зимняя подарочная коробка, которая при открытии рассыпается косметическим конфетти.",
            ShopItemKind.Consumable,
            20,
            "honeydukes_gift",
            """{"shop":"honeydukes","gift":true}""",
            new ConsumeEffectDto("gift_confetti_burst", "Вокруг вас разлетается разноцветное зимнее конфетти и приливает немного магии.", 10, ManaRestorePercent: 15),
            MaxManaBonus: 14),

        new ShopItemDto(
            ManaPotionItemId,
            "Зелье манны",
            "Светящееся синее зелье, мгновенно восстанавливающее половину запаса манны.",
            ShopItemKind.Consumable,
            25,
            "mana_potion",
            """{"shop":"three_broomsticks","potion":true}""",
            new ConsumeEffectDto("mana_potion_restore", "Зелье восстанавливает 50% от максимального запаса манны.", 0, CosmeticOnly: false, ManaRestorePercent: 50),
            MaxManaBonus: 17),

        new ShopItemDto(
            "festive_robe",
            "Праздничная бордовая мантия",
            "Уютная зимняя мантия для вашего волшебного образа.",
            ShopItemKind.Cosmetic,
            60,
            "festive_robe",
            """{"slot":"robe_color","value":"festive_burgundy"}""",
            MaxManaBonus: 20),

        new ShopItemDto(
            "wand_trail_starlight",
            "Звёздный след волшебной палочки",
            "Косметическое звёздное мерцание, следующее за кончиком палочки.",
            ShopItemKind.Cosmetic,
            35,
            "wand_trail_starlight",
            """{"slot":"wand_trail","value":"starlight"}""",
            MaxManaBonus: 23),

        new ShopItemDto(
            "scarf_frost_knit",
            "Морозный вязаный шарф",
            "Уютный шарф только за призовые билеты, связанный с чарами морозных узоров. Чисто косметический.",
            ShopItemKind.Cosmetic,
            0,
            "scarf_frost_knit",
            """{"slot":"accessory_id","value":"scarf_frost_knit"}""",
            PriceTickets: 3,
            MaxManaBonus: 56),

        new ShopItemDto(
            "robe_midnight_snow",
            "Мантия полуночного снега",
            "Глубокая индиговая мантия только за призовые билеты, припорошённая мерцающими снежинками. Чисто косметическая.",
            ShopItemKind.Cosmetic,
            0,
            "robe_midnight_snow",
            """{"slot":"robe_color","value":"midnight_snow"}""",
            PriceTickets: 5,
            MaxManaBonus: 58),

        new ShopItemDto(
            "robe_emerald",
            "Изумрудная мантия",
            "Глубокая изумрудная мантия с тёплой зимней отделкой.",
            ShopItemKind.Cosmetic,
            45,
            "robe_emerald",
            """{"slot":"robe_color","value":"emerald"}""",
            MaxManaBonus: 26),

        new ShopItemDto(
            "robe_plum",
            "Сливовая мантия",
            "Насыщенная сливовая мантия для зимних прогулок по Хогсмиду.",
            ShopItemKind.Cosmetic,
            50,
            "robe_plum",
            """{"slot":"robe_color","value":"plum"}""",
            MaxManaBonus: 29),

        new ShopItemDto(
            "scarf_gold",
            "Золотой шарф",
            "Тёплый золотистый шарф с праздничной искрой.",
            ShopItemKind.Cosmetic,
            25,
            "scarf_gold",
            """{"slot":"scarf_color","value":"gold"}""",
            MaxManaBonus: 32),

        new ShopItemDto(
            "scarf_crimson",
            "Алый шарф",
            "Яркий алый шарф, заметный даже в снегопад.",
            ShopItemKind.Cosmetic,
            30,
            "scarf_crimson",
            """{"slot":"scarf_color","value":"crimson"}""",
            MaxManaBonus: 35),

        new ShopItemDto(
            "scarf_frost",
            "Ледяной шарф",
            "Прохладный голубой шарф с морозным узором.",
            ShopItemKind.Cosmetic,
            35,
            "scarf_frost",
            """{"slot":"scarf_color","value":"frost"}""",
            MaxManaBonus: 38),

        new ShopItemDto(
            "scarf_pine",
            "Хвойный шарф",
            "Тёмно-зелёный шарф цвета зимней ели.",
            ShopItemKind.Cosmetic,
            40,
            "scarf_pine",
            """{"slot":"scarf_color","value":"pine"}""",
            MaxManaBonus: 41),

        new ShopItemDto(
            "hat_burgundy",
            "Бордовый колпак",
            "Остроконечный бордовый колпак с пушистым помпоном.",
            ShopItemKind.Cosmetic,
            25,
            "hat_burgundy",
            """{"slot":"hat_color","value":"burgundy"}""",
            MaxManaBonus: 44),

        new ShopItemDto(
            "hat_forest",
            "Лесной колпак",
            "Зелёный колпак в цвет хвойного леса.",
            ShopItemKind.Cosmetic,
            30,
            "hat_forest",
            """{"slot":"hat_color","value":"forest"}""",
            MaxManaBonus: 47),

        new ShopItemDto(
            "hat_plum",
            "Сливовый колпак",
            "Уютный колпак глубокого сливового оттенка.",
            ShopItemKind.Cosmetic,
            35,
            "hat_plum",
            """{"slot":"hat_color","value":"plum"}""",
            MaxManaBonus: 50),

        new ShopItemDto(
            "hat_snow",
            "Снежный колпак",
            "Светлый колпак, припорошённый зимним снегом.",
            ShopItemKind.Cosmetic,
            40,
            "hat_snow",
            """{"slot":"hat_color","value":"snow"}""",
            MaxManaBonus: 53),

        new ShopItemDto("broom_oak", "Дубовый странник", "Надёжная метла из тёплого дуба с широким золотым веником.", ShopItemKind.Cosmetic, 40, "broom_oak", """{"slot":"broom_id","value":"oak"}"""),
        new ShopItemDto("broom_frost", "Морозная стрела", "Серебристая метла с ледяными кристаллическими прутьями.", ShopItemKind.Cosmetic, 75, "broom_frost", """{"slot":"broom_id","value":"frost"}"""),
        new ShopItemDto("broom_emerald", "Изумрудный вихрь", "Полированная метла с изумрудными листьями и золотой оправой.", ShopItemKind.Cosmetic, 100, "broom_emerald", """{"slot":"broom_id","value":"emerald"}"""),
        new ShopItemDto("broom_nocturne", "Полуночная комета", "Чёрно-фиолетовая метла с индиговым веником и серебряным полумесяцем.", ShopItemKind.Cosmetic, 140, "broom_nocturne", """{"slot":"broom_id","value":"nocturne"}"""),
        new ShopItemDto("broom_phoenix", "Огненный хвост", "Алая метла с золотыми перьевыми прутьями и медной оправой.", ShopItemKind.Cosmetic, 200, "broom_phoenix", """{"slot":"broom_id","value":"phoenix"}"""),
    }.Concat(MagicCatalog.ShopItems).ToArray();

    private static readonly Dictionary<string, ShopItemDto> ById =
        CatalogItems.ToDictionary(x => x.ItemId, StringComparer.Ordinal);

    public static readonly IReadOnlySet<string> CosmeticSlots =
        new HashSet<string>(
            ["skin_id", "robe_color", "accessory_id", "wand_trail", "scarf_color", "hat_color", "broom_id"],
            StringComparer.Ordinal);

    public ulong CatalogVersion => 6;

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
