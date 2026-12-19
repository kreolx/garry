namespace Hogsmeade.Server.Modules.Realtime;

// Base stats come from docs/enemies.md; movement speeds and ranges follow the
// described role (melee vs ranged, slow vs very fast). Regular enemies respawn
// after 15 minutes of real time, while bosses respawn after 10 minutes.
public sealed record EnemyDefinition
{
    public required string Kind { get; init; }
    public required double MaxHealth { get; init; }
    public required double AttackDamage { get; init; }
    public float AggroRangePx { get; init; } = 360f;
    public float AttackRangePx { get; init; } = 52f;
    public float AttackHitRangePx { get; init; } = 70f;
    public float ChaseSpeedPxPerSecond { get; init; } = 120f;
    public float PatrolSpeedPxPerSecond { get; init; } = 45f;
    public long RespawnMs { get; init; } = SimulationBackgroundService.RegularEnemyRespawnMs;
    public bool IsBoss { get; init; }
}

public static class EnemyCatalog
{
    public const string ThornWolfKind = "thorn_wolf";
    public const string StonebackBoarKind = "stoneback_boar";
    public const string WebweaverSpiderKind = "webweaver_spider";
    public const string ForestPixieSwarmKind = "forest_pixie_swarm";
    public const string MarshWispKind = "marsh_wisp";
    public const string MushroomHerbalistKind = "mushroom_herbalist";
    public const string TreantRootGrabberKind = "treant_root_grabber";
    public const string ForestTrollBouldererKind = "forest_troll_boulderer";
    public const string AnimatedKnightArmorKind = "animated_knight_armor";
    public const string RuinedTowerGhostKind = "ruined_tower_ghost";
    public const string WingedGargoyleKind = "winged_gargoyle";
    public const string CursedRatSwarmKind = "cursed_rat_swarm";
    public const string SkeletalWarlockKind = "skeletal_warlock";
    public const string PortraitSentinelKind = "portrait_sentinel";
    public const string MarauderCrossbowmanKind = "marauder_crossbowman";
    public const string EchoDevourerKind = "echo_devourer";
    public const string CursedForestHeartKind = "cursed_forest_heart";
    public const string WebThicketMotherKind = "web_thicket_mother";
    public const string UnbendingCastellanKind = "unbending_castellan";
    public const string EmptyHallsKingKind = "empty_halls_king";
    public const string CitadelChimeraKind = "citadel_chimera";

    private const long BossRespawnMs = 600_000;

    private static readonly EnemyDefinition[] Definitions =
    [
        new()
        {
            Kind = ThornWolfKind,
            MaxHealth = 220.0,
            AttackDamage = 18.0,
            AggroRangePx = 360f,
            AttackRangePx = 52f,
            AttackHitRangePx = 70f,
            ChaseSpeedPxPerSecond = 120f,
            PatrolSpeedPxPerSecond = 45f,
        },
        new()
        {
            Kind = StonebackBoarKind,
            MaxHealth = 450.0,
            AttackDamage = 32.0,
            AggroRangePx = 320f,
            AttackRangePx = 56f,
            AttackHitRangePx = 74f,
            ChaseSpeedPxPerSecond = 100f,
            PatrolSpeedPxPerSecond = 40f,
        },
        new()
        {
            Kind = WebweaverSpiderKind,
            MaxHealth = 280.0,
            AttackDamage = 14.0,
            AggroRangePx = 380f,
            AttackRangePx = 64f,
            AttackHitRangePx = 80f,
            ChaseSpeedPxPerSecond = 130f,
            PatrolSpeedPxPerSecond = 50f,
        },
        new()
        {
            Kind = ForestPixieSwarmKind,
            MaxHealth = 300.0,
            AttackDamage = 8.0,
            AggroRangePx = 400f,
            AttackRangePx = 48f,
            AttackHitRangePx = 64f,
            ChaseSpeedPxPerSecond = 150f,
            PatrolSpeedPxPerSecond = 60f,
        },
        new()
        {
            Kind = MarshWispKind,
            MaxHealth = 180.0,
            AttackDamage = 24.0,
            AggroRangePx = 420f,
            AttackRangePx = 150f,
            AttackHitRangePx = 170f,
            ChaseSpeedPxPerSecond = 90f,
            PatrolSpeedPxPerSecond = 45f,
        },
        new()
        {
            Kind = MushroomHerbalistKind,
            MaxHealth = 360.0,
            AttackDamage = 12.0,
            AggroRangePx = 260f,
            AttackRangePx = 52f,
            AttackHitRangePx = 70f,
            ChaseSpeedPxPerSecond = 55f,
            PatrolSpeedPxPerSecond = 25f,
        },
        new()
        {
            Kind = TreantRootGrabberKind,
            MaxHealth = 700.0,
            AttackDamage = 36.0,
            AggroRangePx = 300f,
            AttackRangePx = 64f,
            AttackHitRangePx = 82f,
            ChaseSpeedPxPerSecond = 50f,
            PatrolSpeedPxPerSecond = 20f,
        },
        new()
        {
            Kind = ForestTrollBouldererKind,
            MaxHealth = 1100.0,
            AttackDamage = 48.0,
            AggroRangePx = 420f,
            AttackRangePx = 140f,
            AttackHitRangePx = 160f,
            ChaseSpeedPxPerSecond = 55f,
            PatrolSpeedPxPerSecond = 22f,
        },
        new()
        {
            Kind = AnimatedKnightArmorKind,
            MaxHealth = 750.0,
            AttackDamage = 38.0,
            AggroRangePx = 300f,
            AttackRangePx = 58f,
            AttackHitRangePx = 78f,
            ChaseSpeedPxPerSecond = 55f,
            PatrolSpeedPxPerSecond = 25f,
        },
        new()
        {
            Kind = RuinedTowerGhostKind,
            MaxHealth = 300.0,
            AttackDamage = 26.0,
            AggroRangePx = 380f,
            AttackRangePx = 90f,
            AttackHitRangePx = 110f,
            ChaseSpeedPxPerSecond = 95f,
            PatrolSpeedPxPerSecond = 40f,
        },
        new()
        {
            Kind = WingedGargoyleKind,
            MaxHealth = 520.0,
            AttackDamage = 34.0,
            AggroRangePx = 400f,
            AttackRangePx = 60f,
            AttackHitRangePx = 80f,
            ChaseSpeedPxPerSecond = 135f,
            PatrolSpeedPxPerSecond = 55f,
        },
        new()
        {
            Kind = CursedRatSwarmKind,
            MaxHealth = 240.0,
            AttackDamage = 6.0,
            AggroRangePx = 360f,
            AttackRangePx = 40f,
            AttackHitRangePx = 56f,
            ChaseSpeedPxPerSecond = 150f,
            PatrolSpeedPxPerSecond = 60f,
        },
        new()
        {
            Kind = SkeletalWarlockKind,
            MaxHealth = 380.0,
            AttackDamage = 30.0,
            AggroRangePx = 440f,
            AttackRangePx = 160f,
            AttackHitRangePx = 180f,
            ChaseSpeedPxPerSecond = 55f,
            PatrolSpeedPxPerSecond = 25f,
        },
        new()
        {
            Kind = PortraitSentinelKind,
            MaxHealth = 260.0,
            AttackDamage = 18.0,
            AggroRangePx = 460f,
            AttackRangePx = 260f,
            AttackHitRangePx = 280f,
            ChaseSpeedPxPerSecond = 0f,
            PatrolSpeedPxPerSecond = 0f,
        },
        new()
        {
            Kind = MarauderCrossbowmanKind,
            MaxHealth = 420.0,
            AttackDamage = 36.0,
            AggroRangePx = 460f,
            AttackRangePx = 200f,
            AttackHitRangePx = 220f,
            ChaseSpeedPxPerSecond = 85f,
            PatrolSpeedPxPerSecond = 35f,
        },
        new()
        {
            Kind = EchoDevourerKind,
            MaxHealth = 620.0,
            AttackDamage = 30.0,
            AggroRangePx = 380f,
            AttackRangePx = 70f,
            AttackHitRangePx = 88f,
            ChaseSpeedPxPerSecond = 125f,
            PatrolSpeedPxPerSecond = 45f,
        },
        new()
        {
            Kind = CursedForestHeartKind,
            MaxHealth = 12_000.0,
            AttackDamage = 55.0,
            AggroRangePx = 480f,
            AttackRangePx = 170f,
            AttackHitRangePx = 190f,
            ChaseSpeedPxPerSecond = 40f,
            PatrolSpeedPxPerSecond = 15f,
            RespawnMs = BossRespawnMs,
            IsBoss = true,
        },
        new()
        {
            Kind = WebThicketMotherKind,
            MaxHealth = 10_500.0,
            AttackDamage = 42.0,
            AggroRangePx = 480f,
            AttackRangePx = 100f,
            AttackHitRangePx = 120f,
            ChaseSpeedPxPerSecond = 90f,
            PatrolSpeedPxPerSecond = 30f,
            RespawnMs = BossRespawnMs,
            IsBoss = true,
        },
        new()
        {
            Kind = UnbendingCastellanKind,
            MaxHealth = 15_000.0,
            AttackDamage = 65.0,
            AggroRangePx = 440f,
            AttackRangePx = 80f,
            AttackHitRangePx = 100f,
            ChaseSpeedPxPerSecond = 60f,
            PatrolSpeedPxPerSecond = 20f,
            RespawnMs = BossRespawnMs,
            IsBoss = true,
        },
        new()
        {
            Kind = EmptyHallsKingKind,
            MaxHealth = 14_000.0,
            AttackDamage = 50.0,
            AggroRangePx = 520f,
            AttackRangePx = 150f,
            AttackHitRangePx = 170f,
            ChaseSpeedPxPerSecond = 70f,
            PatrolSpeedPxPerSecond = 25f,
            RespawnMs = BossRespawnMs,
            IsBoss = true,
        },
        new()
        {
            Kind = CitadelChimeraKind,
            MaxHealth = 18_000.0,
            AttackDamage = 72.0,
            AggroRangePx = 520f,
            AttackRangePx = 130f,
            AttackHitRangePx = 150f,
            ChaseSpeedPxPerSecond = 85f,
            PatrolSpeedPxPerSecond = 30f,
            RespawnMs = BossRespawnMs,
            IsBoss = true,
        },
    ];

    private static readonly Dictionary<string, EnemyDefinition> DefinitionsByKind = CreateLookup();

    // Order matters: EnsureEnemiesInitialized cycles these lists per chunk.
    public static readonly string[] ForestEnemyKinds =
    [
        ThornWolfKind,
        StonebackBoarKind,
        WebweaverSpiderKind,
        ForestPixieSwarmKind,
        MarshWispKind,
        MushroomHerbalistKind,
        TreantRootGrabberKind,
        ForestTrollBouldererKind,
    ];

    public static readonly string[] CastleEnemyKinds =
    [
        AnimatedKnightArmorKind,
        RuinedTowerGhostKind,
        WingedGargoyleKind,
        CursedRatSwarmKind,
        SkeletalWarlockKind,
        PortraitSentinelKind,
        MarauderCrossbowmanKind,
        EchoDevourerKind,
    ];

    public static readonly string[] BossEnemyKinds =
    [
        CursedForestHeartKind,
        WebThicketMotherKind,
        UnbendingCastellanKind,
        EmptyHallsKingKind,
        CitadelChimeraKind,
    ];

    public static IReadOnlyList<EnemyDefinition> AllDefinitions => Definitions;

    public static EnemyDefinition Get(string kind) =>
        DefinitionsByKind.TryGetValue(kind, out var definition)
            ? definition
            : throw new ArgumentException($"Unknown enemy kind '{kind}'.", nameof(kind));

    public static bool TryGet(string kind, out EnemyDefinition definition) =>
        DefinitionsByKind.TryGetValue(kind, out definition!);

    private static Dictionary<string, EnemyDefinition> CreateLookup()
    {
        var lookup = new Dictionary<string, EnemyDefinition>(StringComparer.Ordinal);
        foreach (var definition in Definitions)
        {
            lookup.Add(definition.Kind, definition);
        }

        return lookup;
    }
}
