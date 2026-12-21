using Hogsmeade.Contracts.Protocol;

namespace Hogsmeade.Server.Modules.World;

public sealed record BuildingTemplate(
    BuildingStyle Style,
    int Variant,
    int WidthTiles,
    int HeightTiles,
    int InteriorWidthTiles,
    int InteriorHeightTiles,
    string[] NamePool);

public sealed record NpcName(string Value, NpcGender Gender);

public static class BuildingCatalog
{
    public const int InnVariantCount = 4;

    public static int HouseVariantCount => Houses.Length;

    public static int ShopVariantCount => Shops.Length;

    private static readonly BuildingTemplate[] Houses =
    [
        // 1-story cottages: variants 0..3.
        new(BuildingStyle.House, 0, 9, 7, 11, 8,
        [
            "Домик у пруда", "Заснеженная избушка", "Дом с камином", "Уютный дом", "Избушка лесника",
            "Домик с резным крыльцом",
        ]),
        new(BuildingStyle.House, 1, 10, 7, 12, 8,
        [
            "Дом часовщика", "Усадьба «Лапник»", "Дом у колокола", "Старый особняк", "Дом с голубой дверью",
            "Домик пекаря",
        ]),
        new(BuildingStyle.House, 2, 11, 8, 13, 9,
        [
            "Узкий домик", "Дом травницы", "Зимний приют", "Дом на холме", "Лавандовый дом",
            "Дом с вьющейся розой",
        ]),
        new(BuildingStyle.House, 3, 12, 8, 14, 9,
        [
            "Дом сапожника", "Снежный терем", "Домик у мельницы", "Дом с трубой", "Тихая обитель",
            "Дом с зелёными ставнями",
        ]),
        // 2-story townhouses: variants 4..7.
        new(BuildingStyle.House, 4, 11, 9, 13, 10,
        [
            "Городской Дом", "Двухэтажный особняк", "Дом купца", "Узкий терем", "Дом с балконом",
            "Дом аптекаря",
        ]),
        new(BuildingStyle.House, 5, 12, 9, 14, 10,
        [
            "Дом с мансардой", "Каменный дом", "Дом судьи", "Резной терем", "Дом с флюгером",
            "Усадьба Ветров",
        ]),
        new(BuildingStyle.House, 6, 13, 10, 15, 11,
        [
            "Большой дом", "Дом с колоннами", "Зимняя усадьба", "Дом с библиотекой", "Особняк у площади",
            "Дом с витражами",
        ]),
        new(BuildingStyle.House, 7, 14, 10, 16, 11,
        [
            "Парадный особняк", "Дом с башенкой", "Купеческая усадьба", "Дом с зимним садом", "Белый терем",
            "Дом с лепниной",
        ]),
    ];

    private static readonly BuildingTemplate[] Inns =
    [
        new(BuildingStyle.Inn, 0, 16, 11, 17, 11,
        [
            "Три метлы", "Пенная кружка", "Тёплый очаг", "Весёлый гоблин", "Снежный гусь",
        ]),
        new(BuildingStyle.Inn, 1, 17, 11, 18, 11,
        [
            "Кабанья голова", "Каменный котёл", "Медвежий угол", "Серебряный рог", "Старый дуб",
        ]),
        new(BuildingStyle.Inn, 2, 15, 11, 16, 11,
        [
            "Зимняя жар-птица", "Северное сияние", "Полярная звезда", "Хрустальный кубок", "Сова и свеча",
        ]),
        new(BuildingStyle.Inn, 3, 18, 12, 19, 12,
        [
            "Королевский олень", "Большой котёл", "Золотая подкова", "Приют путника", "Трактир у моста",
        ]),
    ];

    private static readonly BuildingTemplate[] Shops =
    [
        new(BuildingStyle.Shop, 0, 13, 9, 15, 10,
        [
            "Лавка сладостей", "Зимние товары", "Магазин сувениров", "Лавка пряностей", "Сладкий уголок",
        ]),
        new(BuildingStyle.Shop, 1, 12, 9, 14, 10,
        [
            "Магазин метёлок", "Лавка волшебника", "Всё для снеговиков", "Лавка свечей", "Чудесные мелочи",
        ]),
        new(BuildingStyle.Shop, 2, 14, 10, 16, 11,
        [
            "Лавка зелий", "Книжная лавка", "Магазин мантий", "Лавка редкостей", "Травы и коренья",
        ]),
        new(BuildingStyle.Shop, 3, 12, 8, 14, 9,
        [
            "Лавка игрушек", "Снежная ярмарка", "Магазин открыток", "Лавка булочника", "Тёплые вещи",
        ]),
    ];

    private static readonly NpcName[] Householders =
    [
        new("Агата", NpcGender.Female), new("Борис", NpcGender.Male), new("Вера", NpcGender.Female),
        new("Глеб", NpcGender.Male), new("Дарья", NpcGender.Female), new("Елисей", NpcGender.Male),
        new("Жанна", NpcGender.Female), new("Захар", NpcGender.Male), new("Ирина", NpcGender.Female),
        new("Кузьма", NpcGender.Male),
    ];

    private static readonly NpcName[] Barkeepers =
    [
        new("Марта Пенная", NpcGender.Female), new("Григорий Кружкин", NpcGender.Male),
        new("Олаф Северный", NpcGender.Male),
    ];

    private static readonly NpcName[] Shopkeepers =
    [
        new("Софья Сладкая", NpcGender.Female), new("Тимофей Мётлов", NpcGender.Male),
        new("Эмма Пряная", NpcGender.Female), new("Фёдор Свечкин", NpcGender.Male),
    ];

    private static readonly NpcName[] PatronNames =
    [
        new("Путник", NpcGender.Male), new("Студент", NpcGender.Male), new("Охотник", NpcGender.Male),
        new("Сказочник", NpcGender.Male), new("Почтальон", NpcGender.Male), new("Садовник", NpcGender.Male),
    ];

    public static BuildingTemplate GetHouseTemplate(int variant) =>
        Houses[Math.Clamp(variant, 0, Houses.Length - 1)];

    public static BuildingTemplate GetInnTemplate(int variant) =>
        Inns[WorldMath.FloorMod(variant, Inns.Length)];

    public static BuildingTemplate GetShopTemplate(int variant) =>
        Shops[Math.Clamp(variant, 0, Shops.Length - 1)];

    public static BuildingTemplate PickHouse(ref DeterministicStream stream) =>
        Houses[stream.Range(0, Houses.Length)];

    public static BuildingTemplate PickInn(ref DeterministicStream stream, int? forcedVariant = null)
    {
        var variant = forcedVariant ?? stream.Range(0, Inns.Length);
        return Inns[WorldMath.FloorMod(variant, Inns.Length)];
    }

    public static BuildingTemplate PickShop(ref DeterministicStream stream) =>
        Shops[stream.Range(0, Shops.Length)];

    public static string PickName(BuildingTemplate template, ref DeterministicStream stream) =>
        template.NamePool[stream.Range(0, template.NamePool.Length)];

    public static NpcName PickHouseholder(ref DeterministicStream stream) =>
        Householders[stream.Range(0, Householders.Length)];

    public static NpcName PickBarkeeper(int innVariant) =>
        Barkeepers[innVariant % Barkeepers.Length];

    public static NpcName PickShopkeeper(ref DeterministicStream stream) =>
        Shopkeepers[stream.Range(0, Shopkeepers.Length)];

    public static NpcName PickPatron(ref DeterministicStream stream) =>
        PatronNames[stream.Range(0, PatronNames.Length)];
}
