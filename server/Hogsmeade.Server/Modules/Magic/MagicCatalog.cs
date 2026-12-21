using System.Text.Json;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;

namespace Hogsmeade.Server.Modules.Magic;

public sealed record WandDefinition(
    string ItemId,
    string Name,
    string Description,
    float Speed,
    float Power,
    float Duration,
    long PriceGalleons,
    float ManaCostMultiplier,
    uint MaxManaBonus)
{
    public string IconKey => $"icon_{ItemId}";
}

public sealed record TeacherDefinition(
    string TeacherId,
    string Name,
    NpcGender Gender,
    string Biome,
    string BiomeName);

public sealed record SpellDefinition(
    string SpellId,
    string Name,
    string Description,
    string IconKey,
    string EffectKey,
    string TeacherId,
    string Biome,
    long PriceGalleons,
    uint CooldownMs,
    float DurationSeconds,
    float Power,
    uint ManaCost,
    uint MaxManaBonus,
    string Category)
{
    public string ItemId => $"spell_{SpellId}";
}

public static class MagicCatalog
{
    public const string StarterWandId = "wand_rowan";
    public const string LightSpellId = "light";
    public const string SnowmanSpellId = "snowman";
    public const string MeditationSpellId = "meditation";
    public const float MaxTargetDistancePx = 320f;
    public const int MaxActiveEffectsPerInstance = 128;
    public const string CategoryJoke = "joke";
    public const string CategoryDamage = "damage";
    public const string CategoryHealing = "healing";
    public const string CategoryProtection = "protection";
    public const double DefaultMaxHealth = 100.0;

    public static readonly IReadOnlyList<WandDefinition> Wands =
    [
        new(StarterWandId, "Учебная рябиновая палочка", "Простая палочка новичка: скорость ×1, сила ×1, длительность ×1.", 1f, 1f, 1f, 0, 1f, 0),
        new("wand_willow", "Ивовая палочка", "Быстрые движения и более долгие безобидные чары.", 1.2f, 1.1f, 1.25f, 35, 0.9f, 60),
        new("wand_holly", "Палочка из остролиста", "Заметно усиливает толчки и зрелищные эффекты.", 1.35f, 1.5f, 1.35f, 80, 0.78f, 63),
        new("wand_yew", "Тисовая палочка", "Высокая скорость произнесения и стойкие иллюзии.", 1.65f, 1.65f, 1.7f, 160, 0.64f, 66),
        new("wand_elder", "Бузинная палочка мастера", "Лучшие характеристики: скорость ×2, сила ×2, длительность ×2.", 2f, 2f, 2f, 320, 0.5f, 69),
    ];

    public static readonly IReadOnlyList<TeacherDefinition> Teachers =
    [
        new("village_charms", "Профессор Пухль", NpcGender.Male, "village", "Заснеженная деревня"),
        new("village_tricks", "Мадам Лучезарная", NpcGender.Female, "village", "Заснеженная деревня"),
        new("village_dueling", "Профессор Дуэлянт", NpcGender.Male, "village", "Заснеженная деревня"),
        new("forest_creatures", "Магистр Трюфель", NpcGender.Male, "forest", "Чарованный лес"),
        new("forest_growth", "Профессор Ветвистая", NpcGender.Female, "forest", "Чарованный лес"),
        new("forest_combat", "Профессор Огневик", NpcGender.Male, "forest", "Чарованный лес"),
        new("lake_ice", "Леди Изморозь", NpcGender.Female, "frozen_lake", "Морозное озеро"),
        new("lake_water", "Профессор Плесень", NpcGender.Male, "frozen_lake", "Морозное озеро"),
        new("lake_dark", "Профессор Теневой", NpcGender.Male, "frozen_lake", "Морозное озеро"),
        new("mountain_wind", "Магистр Вихревой", NpcGender.Male, "highlands", "Ветреные холмы"),
        new("mountain_echo", "Профессор Гулькина", NpcGender.Female, "highlands", "Ветреные холмы"),
        new("mountain_healing", "Профессор Живица", NpcGender.Female, "highlands", "Ветреные холмы"),
        new("castle_transfiguration", "Мадам Чашкина", NpcGender.Female, "castle", "Заколдованный двор"),
        new("castle_illusions", "Профессор Мираж", NpcGender.Male, "castle", "Заколдованный двор"),
        new("castle_healing", "Мадам Милосердие", NpcGender.Female, "castle", "Заколдованный двор"),
    ];

    private static readonly int[] LegacyTeacherIndex = [0, 1, 3, 4, 6, 7, 9, 10, 12, 13];
    public static readonly IReadOnlyList<SpellDefinition> Spells = BuildSpells();
    public static readonly IReadOnlyList<string> StarterItemIds =
    [
        StarterWandId,
        $"spell_{LightSpellId}",
        $"spell_{SnowmanSpellId}",
        $"spell_{MeditationSpellId}",
    ];

    private static readonly Dictionary<string, SpellDefinition> SpellById =
        Spells.ToDictionary(x => x.SpellId, StringComparer.Ordinal);
    private static readonly Dictionary<string, SpellDefinition> SpellByItemId =
        Spells.ToDictionary(x => x.ItemId, StringComparer.Ordinal);
    private static readonly Dictionary<string, WandDefinition> WandById =
        Wands.ToDictionary(x => x.ItemId, StringComparer.Ordinal);
    private static readonly Dictionary<string, TeacherDefinition> TeacherById =
        Teachers.ToDictionary(x => x.TeacherId, StringComparer.Ordinal);

    public static IReadOnlyList<ShopItemDto> ShopItems { get; } = BuildShopItems();

    public static bool TryGetSpell(string? spellId, out SpellDefinition spell) =>
        SpellById.TryGetValue(spellId ?? string.Empty, out spell!);

    public static bool TryGetSpellByItemId(string? itemId, out SpellDefinition spell) =>
        SpellByItemId.TryGetValue(itemId ?? string.Empty, out spell!);

    public static bool TryGetWand(string? itemId, out WandDefinition wand) =>
        WandById.TryGetValue(itemId ?? string.Empty, out wand!);

    public static bool TryGetTeacher(string? teacherId, out TeacherDefinition teacher) =>
        TeacherById.TryGetValue(teacherId ?? string.Empty, out teacher!);

    public static TeacherDefinition TeacherForChunk(int chunkX, int chunkY)
    {
        var biomeIndex = FloorMod(chunkX + chunkY * 2, 5);
        var variant = FloorMod(chunkX / 2 + chunkY / 2 + (chunkX % 2) + 2 * (chunkY % 2), 3);
        return Teachers[biomeIndex * 3 + variant];
    }

    public static WandDefinition ResolveActiveWand(IEnumerable<string> ownedItemIds)
    {
        var owned = new HashSet<string>(ownedItemIds, StringComparer.Ordinal);
        return Wands
            .Where(w => owned.Contains(w.ItemId))
            .OrderByDescending(w => w.PriceGalleons)
            .FirstOrDefault() ?? Wands[0];
    }

    public static MagicState BuildMagicState(IEnumerable<InventoryItemDto> inventory, ManaStateDto? mana = null)
    {
        var owned = inventory.Where(x => x.Quantity > 0).Select(x => x.ItemId).ToHashSet(StringComparer.Ordinal);
        var activeWand = ResolveActiveWand(owned);
        var state = new MagicState { ActiveWandId = activeWand.ItemId };
        state.Wands.Add(Wands.Select(w => new WandDescriptor
        {
            ItemId = w.ItemId,
            Name = w.Name,
            Description = w.Description,
            IconKey = w.IconKey,
            Speed = w.Speed,
            Power = w.Power,
            Duration = w.Duration,
            PriceGalleons = w.PriceGalleons,
            Owned = owned.Contains(w.ItemId),
            ManaCostMultiplier = w.ManaCostMultiplier,
            MaxManaBonus = w.MaxManaBonus,
        }));
        state.Spells.Add(Spells.Select(s => new SpellDescriptor
        {
            SpellId = s.SpellId,
            Name = s.Name,
            Description = s.Description,
            IconKey = s.IconKey,
            EffectKey = s.EffectKey,
            TeacherId = s.TeacherId,
            Biome = s.Biome,
            PriceGalleons = s.PriceGalleons,
            Learned = owned.Contains(s.ItemId),
            CooldownMs = s.CooldownMs,
            DurationSeconds = s.DurationSeconds,
            Power = s.Power,
            ManaCost = s.ManaCost,
            MaxManaBonus = s.MaxManaBonus,
            Category = s.Category,
        }));
        if (mana is not null)
        {
            state.Mana = mana.ToProto();
        }

        return state;
    }

    private static IReadOnlyList<SpellDefinition> BuildSpells()
    {
        var spells = new List<SpellDefinition>(76)
        {
            Starter(LightSpellId, "Люмос — светлячок", "Над палочкой загорается тёплый светлячок и следует за вами.", "✨", "light", 12, 3),
            Starter(SnowmanSpellId, "Снеговик", "Строит улыбчивого снеговика на выбранной клетке.", "⛄", "snowman", 60, 8),
            new SpellDefinition(
                MeditationSpellId,
                "Медитация",
                "Восстанавливает 100% маны и здоровья за 30 секунд. Движение или получение урона прерывают медитацию.",
                "🧘",
                "meditation",
                string.Empty,
                "village",
                0,
                35_000,
                30f,
                1f,
                0,
                0,
                CategoryHealing),
        };

        string[,] learned =
        {
            { "push", "Толчок", "Безболезненно отодвигает другого персонажа на небольшое расстояние.", "💨", "push" },
            { "bubbles", "Мыльные пузыри", "Выпускает стайку переливающихся пузырей.", "🫧", "bubbles" },
            { "feathers", "Перьевой вихрь", "Подбрасывает мягкие перья, которые медленно опускаются.", "🪶", "feathers" },
            { "giggle", "Хихикающие чары", "Над целью появляются весёлые нотки смеха.", "😄", "giggle" },
            { "confetti", "Конфетти-вспышка", "Устраивает безобидный взрыв разноцветного конфетти.", "🎊", "confetti" },

            { "snowflakes", "Снежный хоровод", "Закручивает снежинки в маленький хоровод.", "❄️", "snowflakes" },
            { "sparkle", "Звёздная пыль", "Осыпает выбранное место мерцающей пылью.", "🌟", "sparkle" },
            { "rainbow", "Карманная радуга", "На несколько секунд рисует маленькую радугу.", "🌈", "rainbow" },
            { "butterflies", "Светлые бабочки", "Призывает порхающих сказочных бабочек.", "🦋", "butterflies" },
            { "music", "Мелодия метлы", "Проигрывает видимую мелодию из золотых нот.", "🎵", "music" },

            { "toad", "Совесть жабы", "Призывает жабу, которая один раз важно квакает.", "🐸", "summon" },
            { "rabbit", "Снежный кролик", "Создаёт кролика, оставляющего исчезающие следы.", "🐇", "summon" },
            { "owl", "Почтовая сова", "Сова здоровается и показывает пустое письмо.", "🦉", "summon" },
            { "cat", "Кот-напоказ", "Призывает кота, который гордо принимает позу.", "🐈", "summon" },
            { "mouse", "Мышь-невидимка", "Мышь появляется, пищит и снова исчезает.", "🐁", "summon" },

            { "flower", "Мгновенный цветок", "Выращивает цветок даже в сугробе.", "🌻", "nature" },
            { "leaf", "Танец листьев", "Поднимает в воздух кружение золотых листьев.", "🍂", "nature" },
            { "mushroom", "Сказочный гриб", "Выращивает безобидный светящийся гриб.", "🍄", "nature" },
            { "acorn", "Жёлудь-попрыгун", "Призывает жёлудь, который весело подпрыгивает.", "🌰", "nature" },
            { "pinecone", "Шишка-зонтик", "Раскрывает шишку в крошечный декоративный зонтик.", "🌲", "nature" },

            { "ice_sparkle", "Ледяной блеск", "Покрывает место узорами сверкающего инея.", "💎", "ice" },
            { "snow_angel", "Снежный ангел", "Оставляет временный отпечаток крыльев на снегу.", "👼", "snowflakes" },
            { "icicle", "Сосулька-свистулька", "Создаёт сосульку, которая мелодично свистит.", "🧊", "ice" },
            { "skate", "Коньковый след", "Рисует на земле причудливую ледяную восьмёрку.", "⛸️", "ice" },
            { "frost_runes", "Морозные руны", "Высвечивает несколько таинственных ледяных рун.", "❄️", "ice" },

            { "fish", "Золотая рыбка", "Призывает рыбку, плывущую по воздуху кругами.", "🐟", "water" },
            { "water_orb", "Водяной шар", "Создаёт прозрачный шар с крошечной волной внутри.", "🔮", "water" },
            { "mist", "Туманная завеса", "Напускает небольшое облако мягкого тумана.", "🌫️", "mist" },
            { "droplets", "Дождь наоборот", "Заставляет капли подниматься вверх.", "💧", "water" },
            { "paper_boat", "Бумажный кораблик", "Запускает кораблик, плывущий по невидимой луже.", "⛵", "water" },

            { "gust", "Ветер в рукавах", "Поднимает забавный вихрь из снежной пыли.", "🌬️", "wind" },
            { "cloud", "Облако для шляпы", "Создаёт облачко, которое пытается стать шляпой.", "☁️", "mist" },
            { "kite", "Воздушный змей", "Запускает змея на невидимой нити.", "🪁", "wind" },
            { "scarf", "Шарф-призрак", "Показывает парящий шарф, который развевается сам.", "🧣", "wind" },
            { "paper_bird", "Бумажная птица", "Складывает из света порхающую птицу.", "🕊️", "butterflies" },

            { "echo", "Визуальное эхо", "Показывает три постепенно исчезающих отголоска заклинания.", "📣", "echo" },
            { "drum", "Барабанная дробь", "Вызывает круги от неслышной торжественной дроби.", "🥁", "echo" },
            { "bell", "Серебряный колокольчик", "Над целью расходятся музыкальные круги.", "🔔", "music" },
            { "hooting", "Совиный хор", "Три ноты отвечают друг другу как совы.", "🎶", "music" },
            { "thunder", "Гром в перчатке", "Показывает крошечную безопасную молнию и облачко.", "⚡", "sparkle" },

            { "teacup", "Чашка-пируэт", "Призывает чашку, исполняющую чайное па.", "🍵", "summon" },
            { "hat", "Шляпный фокус", "Шляпа подпрыгивает и изображает поклон.", "🎩", "summon" },
            { "book", "Книга-бабочка", "Раскрытая книга машет страницами как крыльями.", "📖", "butterflies" },
            { "candle", "Танцующая свеча", "Свеча плавает в воздухе и рисует круги светом.", "🕯️", "light" },
            { "clock", "Часы-торопыги", "Часы на мгновение показывают время чаепития.", "🕰️", "echo" },

            { "ghost", "Призрак-конфетка", "Милый призрак появляется и смущённо машет.", "👻", "mist" },
            { "mirror", "Зеркальный двойник", "Создаёт мерцающий силуэт, повторяющий поклон.", "🪞", "echo" },
            { "stars", "Созвездие дня", "Складывает звёзды в временное смешное созвездие.", "⭐", "sparkle" },
            { "moon", "Луна на верёвочке", "Опускает маленькую светящуюся луну над целью.", "🌙", "light" },
            { "fireworks", "Фейерверк без бабаха", "Запускает тихий фейерверк из искр и сердечек.", "🎆", "fireworks" },
        };

        for (var i = 0; i < learned.GetLength(0); i++)
        {
            var teacher = Teachers[LegacyTeacherIndex[i / 5]];
            spells.Add(new SpellDefinition(
                learned[i, 0],
                learned[i, 1],
                learned[i, 2],
                learned[i, 3],
                learned[i, 4],
                teacher.TeacherId,
                teacher.Biome,
                8 + (i / 5) * 3 + (i % 5) * 2,
                (uint)(900 + (i % 5) * 100),
                6 + (i % 5),
                1f + (i % 5) * 0.15f,
                (uint)(4 + (i / 5) * 2 + (i % 5)),
                (uint)(80 + i),
                CategoryJoke));
        }

        spells.AddRange(
        [
            Combat("stupefy", "Ступефай — оглушение", "Оглушающий алый луч: наносит урон цели рядом с прицелом.", "⚡", "damage_stun", "village_dueling", "village", 16, 1400, 4f, 15f, 10, 130),
            Combat("expelliarmus", "Экспеллиармус — обезоруживание", "Мощный луч сбивает цель с ног и наносит урон.", "🪄", "damage_disarm", "village_dueling", "village", 20, 1600, 4f, 12f, 11, 131),
            Combat("petrificus", "Петрификус Тоталус — оковы", "Сковывает тело цели, нанося урон.", "🗿", "damage_bind", "village_dueling", "village", 24, 1800, 5f, 14f, 12, 132),
            Combat("diffindo", "Диффиндо — разрез", "Режущий луч наносит цели глубокую рану.", "✂️", "damage_slash", "village_dueling", "village", 28, 1500, 4f, 18f, 12, 133),

            Combat("incendio", "Инчендио — пламя", "Поджигает цель и наносит урон огнём.", "🔥", "damage_fire", "forest_combat", "forest", 18, 1500, 4f, 16f, 11, 134),
            Combat("confringo", "Конфринго — взрыв", "Взрывное заклятие бьёт по цели у прицела.", "💥", "damage_blast", "forest_combat", "forest", 22, 1800, 4f, 22f, 13, 135),
            Combat("reducto", "Редукто — разрушение", "Мощный разрушающий луч наносит большой урон.", "🪨", "damage_crush", "forest_combat", "forest", 26, 2000, 4f, 24f, 14, 136),
            Combat("bombarda", "Бомбарда — взрыв", "Оглушительный взрыв наносит тяжёлый урон цели у прицела.", "🧨", "damage_boom", "forest_combat", "forest", 34, 2600, 4f, 28f, 18, 137),

            Combat("sectumsempra", "Сектумсемпра", "Наносит цели глубокие режущие раны.", "🩸", "damage_cut", "lake_dark", "frozen_lake", 32, 2200, 4f, 30f, 16, 138),
            Combat("crucio", "Круциатус — пытка", "Невыносимая боль: сильный урон цели.", "😖", "damage_pain", "lake_dark", "frozen_lake", 40, 2800, 3f, 28f, 20, 139),
            Combat("avada_kedavra", "Авада Кедавра", "Смертельное заклятие наносит огромный урон цели.", "💀", "damage_kill", "lake_dark", "frozen_lake", 64, 3400, 2f, 55f, 30, 140),
            Combat("expulso", "Экспульсо — отбрасывание", "Взрывная волна отбрасывает и ранит цель.", "🌪️", "damage_push", "lake_dark", "frozen_lake", 30, 1900, 4f, 16f, 14, 141),

            Heal("episkey", "Эпискей — малая помощь", "Затягивает мелкие травмы: лечит себя или союзника у прицела.", "💚", "heal_minor", "mountain_healing", "highlands", 14, 1500, 4f, 12f, 8, 142),
            Heal("vulnera_sanentur", "Вульнера Санентур", "Заживляет глубокие раны, восстанавливая много здоровья.", "❤️", "heal_wounds", "mountain_healing", "highlands", 30, 2200, 5f, 28f, 14, 143),
            Heal("ferula", "Ферула — шина", "Накладывает шину и бинт: лечит выбранного союзника или себя.", "🩹", "heal_bandage", "mountain_healing", "highlands", 20, 1800, 5f, 18f, 10, 144),
            Heal("brackium_emendo", "Бракиум Эмендо", "Сращивает кости: мощное лечение себя или союзника.", "🦴", "heal_bones", "mountain_healing", "highlands", 34, 2400, 5f, 32f, 16, 145),

            Heal("anapneo", "Анапнео — глоток воздуха", "Прочищает дыхание и восстанавливает силы.", "🌬️", "heal_breath", "castle_healing", "castle", 18, 1600, 4f, 16f, 9, 146),
            Heal("rennervate", "Реннервейт — пробуждение", "Возвращает в сознание и лечит союзника рядом с прицелом.", "✨", "heal_revive", "castle_healing", "castle", 28, 2200, 5f, 24f, 13, 147),
            Heal("protego", "Протего — щит", "Защитный барьер лечит выбранного союзника или себя.", "🛡️", "heal_shield", "castle_healing", "castle", 32, 2600, 6f, 20f, 15, 148),

            Protection("protego_maxima", "Протего Максима", "Создаёт яркий золотой защитный купол вокруг заклинателя.", "🛡️", "shield_gold", 149),
            Protection("serpens_ward", "Змеиный заслон", "Окружает заклинателя изумрудным защитным узором.", "🐍", "shield_green", 150),
            Protection("pufenduy_guard", "Щит верного барсука", "Поднимает стойкий янтарный барьер перед заклинателем.", "🦡", "shield_amber", 151),
            Protection("hufflpaf_ward", "Воздушный купол", "Собирает синюю воздушную стену вокруг заклинателя.", "🌬️", "shield_blue", 152),
        ]);

        return spells;
    }

    private static SpellDefinition Starter(
        string id,
        string name,
        string description,
        string icon,
        string effect,
        float duration,
        uint manaCost) =>
        new(id, name, description, icon, effect, string.Empty, "village", 0, id == LightSpellId ? 700u : 1200u, duration, 1f, manaCost, 0, CategoryJoke);

    private static SpellDefinition Combat(
        string id,
        string name,
        string description,
        string icon,
        string effect,
        string teacherId,
        string biome,
        long priceGalleons,
        uint cooldownMs,
        float durationSeconds,
        float power,
        uint manaCost,
        uint maxManaBonus) =>
        new(id, name, description, icon, effect, teacherId, biome, priceGalleons, cooldownMs, durationSeconds, power, manaCost, maxManaBonus, CategoryDamage);

    private static SpellDefinition Heal(
        string id,
        string name,
        string description,
        string icon,
        string effect,
        string teacherId,
        string biome,
        long priceGalleons,
        uint cooldownMs,
        float durationSeconds,
        float power,
        uint manaCost,
        uint maxManaBonus) =>
        new(id, name, description, icon, effect, teacherId, biome, priceGalleons, cooldownMs, durationSeconds, power, manaCost, maxManaBonus, CategoryHealing);

    private static SpellDefinition Protection(
        string id,
        string name,
        string description,
        string icon,
        string effect,
        uint maxManaBonus) =>
        new(id, name, description, icon, effect, string.Empty, "village", 12, 2200, 6f, 1f, 8, maxManaBonus, CategoryProtection);

    private static IReadOnlyList<ShopItemDto> BuildShopItems()
    {
        var items = new List<ShopItemDto>(Wands.Count + Spells.Count);
        items.AddRange(Wands.Select(w => new ShopItemDto(
            w.ItemId,
            w.Name,
            w.Description,
            ShopItemKind.Wand,
            w.PriceGalleons,
            w.IconKey,
            JsonSerializer.Serialize(new { speed = w.Speed, power = w.Power, duration = w.Duration }),
            MaxManaBonus: (int)w.MaxManaBonus)));
        items.AddRange(Spells.Select(s => new ShopItemDto(
            s.ItemId,
            s.Name,
            s.Description,
            ShopItemKind.Spell,
            s.PriceGalleons,
            s.IconKey,
            JsonSerializer.Serialize(new { spellId = s.SpellId, teacherId = s.TeacherId, biome = s.Biome, category = s.Category }),
            MaxManaBonus: (int)s.MaxManaBonus)));
        return items;
    }

    private static int FloorMod(int value, int divisor)
    {
        var result = value % divisor;
        return result < 0 ? result + divisor : result;
    }
}
