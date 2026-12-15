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

public static class BuildingCatalog
{
    public const int InnVariantCount = 3;

    private static readonly BuildingTemplate[] Houses =
    [
        new(BuildingStyle.House, 0, 8, 7, 11, 8,
        [
            "Домик у пруда", "Заснеженная избушка", "Дом с камином", "Уютный дом", "Избушка лесника",
        ]),
        new(BuildingStyle.House, 1, 9, 7, 12, 8,
        [
            "Дом часовщика", "Усадьба «Лапник»", "Дом у колокола", "Старый особняк", "Дом с голубой дверью",
        ]),
        new(BuildingStyle.House, 2, 7, 8, 10, 9,
        [
            "Узкий домик", "Дом травницы", "Зимний приют", "Дом на холме", "Лавандовый дом",
        ]),
    ];

    private static readonly BuildingTemplate[] Inns =
    [
        new(BuildingStyle.Inn, 0, 11, 9, 15, 10,
        [
            "Три метлы", "Пенная кружка", "Тёплый очаг",
        ]),
        new(BuildingStyle.Inn, 1, 12, 9, 16, 10,
        [
            "Кабанья голова", "Каменный котёл", "Медвежий угол",
        ]),
        new(BuildingStyle.Inn, 2, 10, 9, 14, 10,
        [
            "Зимняя жар-птица", "Северное сияние", "Полярная звезда",
        ]),
    ];

    private static readonly BuildingTemplate[] Shops =
    [
        new(BuildingStyle.Shop, 0, 9, 8, 12, 9,
        [
            "Лавка сладостей", "Зимние товары", "Магазин сувениров", "Лавка пряностей",
        ]),
        new(BuildingStyle.Shop, 1, 8, 8, 12, 9,
        [
            "Магазин метёлок", "Лавка волшебника", "Всё для снеговиков", "Лавка свечей",
        ]),
    ];

    private static readonly string[] Householders =
    [
        "Агата", "Борис", "Вера", "Глеб", "Дарья", "Елисей", "Жанна", "Захар", "Ирина", "Кузьма",
    ];

    private static readonly string[] Barkeepers =
    [
        "Марта Пенная", "Григорий Кружкин", "Олаф Северный",
    ];

    private static readonly string[] Shopkeepers =
    [
        "Софья Сладкая", "Тимофей Мётлов", "Эмма Пряная", "Фёдор Свечкин",
    ];

    private static readonly string[] PatronNames =
    [
        "Путник", "Студент", "Охотник", "Сказочник", "Почтальон", "Садовник",
    ];

    public static BuildingTemplate PickHouse(ref DeterministicStream stream) =>
        Houses[stream.Range(0, Houses.Length)];

    public static BuildingTemplate PickInn(ref DeterministicStream stream, int? forcedVariant = null)
    {
        var variant = forcedVariant ?? stream.Range(0, Inns.Length);
        return Inns[variant % Inns.Length];
    }

    public static BuildingTemplate PickShop(ref DeterministicStream stream) =>
        Shops[stream.Range(0, Shops.Length)];

    public static string PickName(BuildingTemplate template, ref DeterministicStream stream) =>
        template.NamePool[stream.Range(0, template.NamePool.Length)];

    public static string PickHouseholder(ref DeterministicStream stream) =>
        Householders[stream.Range(0, Householders.Length)];

    public static string PickBarkeeper(int innVariant) =>
        Barkeepers[innVariant % Barkeepers.Length];

    public static string PickShopkeeper(ref DeterministicStream stream) =>
        Shopkeepers[stream.Range(0, Shopkeepers.Length)];

    public static string PickPatron(ref DeterministicStream stream) =>
        PatronNames[stream.Range(0, PatronNames.Length)];
}
