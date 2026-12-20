using System.Numerics;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Realtime;

namespace Hogsmeade.Tests.Realtime;

public sealed class EnemyCatalogSimulationTests
{
    public static TheoryData<string, double, double> DocumentedStats => new()
    {
        { "thorn_wolf", 220.0, 18.0 },
        { "stoneback_boar", 450.0, 32.0 },
        { "webweaver_spider", 280.0, 14.0 },
        { "forest_pixie_swarm", 300.0, 8.0 },
        { "marsh_wisp", 180.0, 24.0 },
        { "mushroom_herbalist", 360.0, 12.0 },
        { "treant_root_grabber", 700.0, 36.0 },
        { "forest_troll_boulderer", 1100.0, 48.0 },
        { "animated_knight_armor", 750.0, 38.0 },
        { "ruined_tower_ghost", 300.0, 26.0 },
        { "winged_gargoyle", 520.0, 34.0 },
        { "cursed_rat_swarm", 240.0, 6.0 },
        { "skeletal_warlock", 380.0, 30.0 },
        { "portrait_sentinel", 260.0, 18.0 },
        { "marauder_crossbowman", 420.0, 36.0 },
        { "echo_devourer", 620.0, 30.0 },
        { "cursed_forest_heart", 12_000.0, 55.0 },
        { "web_thicket_mother", 10_500.0, 42.0 },
        { "unbending_castellan", 15_000.0, 65.0 },
        { "empty_halls_king", 14_000.0, 50.0 },
        { "citadel_chimera", 18_000.0, 72.0 },
    };

    [Theory]
    [MemberData(nameof(DocumentedStats))]
    public void Catalog_ContainsAllDocumentedKindsWithStats(string kind, double maxHealth, double attackDamage)
    {
        Assert.True(EnemyCatalog.TryGet(kind, out var definition));
        Assert.Equal(kind, definition.Kind);
        Assert.Equal(maxHealth, definition.MaxHealth);
        Assert.Equal(attackDamage, definition.AttackDamage);
        Assert.Matches("^[a-z0-9_]+$", kind);
    }

    [Fact]
    public void Catalog_ExposesEightForestEightCastleAndFiveBossKinds()
    {
        Assert.Equal(8, EnemyCatalog.ForestEnemyKinds.Length);
        Assert.Equal(8, EnemyCatalog.CastleEnemyKinds.Length);
        Assert.Equal(5, EnemyCatalog.BossEnemyKinds.Length);
        Assert.Equal(21, EnemyCatalog.AllDefinitions.Count);
        Assert.Equal(EnemyCatalog.AllDefinitions.Count, EnemyCatalog.AllDefinitions.Select(definition => definition.Kind).Distinct().Count());
        Assert.Equal(EnemyCatalog.BossEnemyKinds, EnemyCatalog.AllDefinitions.Where(definition => definition.IsBoss).Select(definition => definition.Kind).ToArray());
    }

    [Fact]
    public void WolfDefinition_MatchesThornWolfCompatibilityConstants()
    {
        var wolf = EnemyCatalog.Get(ThornWolfSimulation.Kind);
        Assert.Equal(ThornWolfSimulation.MaxHealth, wolf.MaxHealth);
        Assert.Equal(ThornWolfSimulation.AttackDamage, wolf.AttackDamage);
        Assert.Equal(ThornWolfSimulation.AggroRangePx, wolf.AggroRangePx);
        Assert.Equal(ThornWolfSimulation.AttackRangePx, wolf.AttackRangePx);
        Assert.Equal(ThornWolfSimulation.AttackHitRangePx, wolf.AttackHitRangePx);
        Assert.Equal(ThornWolfSimulation.ChaseSpeedPxPerSecond, wolf.ChaseSpeedPxPerSecond);
        Assert.Equal(ThornWolfSimulation.PatrolSpeedPxPerSecond, wolf.PatrolSpeedPxPerSecond);
        Assert.Equal(SimulationBackgroundService.RegularEnemyRespawnMs, wolf.RespawnMs);
    }

    [Fact]
    public void Catalog_RegularEnemiesRespawnAfter15Minutes_BossesAfter10Minutes()
    {
        Assert.Equal(900_000, SimulationBackgroundService.RegularEnemyRespawnMs);
        Assert.All(
            EnemyCatalog.AllDefinitions.Where(definition => !definition.IsBoss),
            definition => Assert.Equal(900_000, definition.RespawnMs));
        Assert.All(
            EnemyCatalog.AllDefinitions.Where(definition => definition.IsBoss),
            definition => Assert.Equal(600_000, definition.RespawnMs));
    }

    [Fact]
    public void Create_AllKinds_ProducesKindSpecificState()
    {
        foreach (var definition in EnemyCatalog.AllDefinitions)
        {
            var spawn = new Vector2(10f, 20f);
            var enemy = EnemySimulation.Create(definition.Kind, 1, 2, spawn, 5, 3);

            Assert.Equal(definition.Kind, enemy.EnemyKind);
            Assert.Equal(definition, enemy.Definition);
            Assert.Equal(definition.MaxHealth, enemy.HealthCurrent);
            Assert.Equal(definition.MaxHealth, enemy.HealthMax);
            Assert.Equal($"{definition.Kind}:1:2:3", enemy.EnemyId);
            Assert.Equal(spawn, enemy.Position);
            Assert.Equal(spawn, enemy.SpawnPosition);
            Assert.Equal(EnemyAnimation.Idle, enemy.Animation);
            Assert.Equal(5UL, enemy.AnimationStartedServerTick);
        }
    }

    [Fact]
    public void ToProto_ReturnsConcreteKindInsteadOfAlwaysWolf()
    {
        var wolf = EnemySimulation.Create("thorn_wolf", 0, 0, Vector2.Zero, 0);
        var boar = EnemySimulation.Create("stoneback_boar", 0, 1, Vector2.Zero, 0);
        var boss = EnemySimulation.Create("citadel_chimera", -3, -1, Vector2.Zero, 0);

        Assert.Equal("thorn_wolf", wolf.ToProto().EnemyKind);
        Assert.Equal("stoneback_boar", boar.ToProto().EnemyKind);
        Assert.Equal("citadel_chimera", boss.ToProto().EnemyKind);
        Assert.Equal(18_000.0, boss.ToProto().HealthMax);
    }

    [Fact]
    public void Step_NonWolfEnemy_ChasesAndAttacksWithKindBehavior()
    {
        var troll = EnemySimulation.Create("forest_troll_boulderer", 0, 0, Vector2.Zero, 0);
        var targets = new[] { new EnemyTargetSnapshot("player", new Vector2(300f, 0f)) };
        static Vector2 Move(Vector2 position, Vector2 delta) => position + delta;

        var hit = EnemySimulation.Step(troll, targets, Move, 0.05f, 0, 1);

        Assert.Null(hit);
        Assert.Equal(EnemyAnimation.Walk, troll.Animation);
        Assert.True(troll.Position.X > 0f);

        targets[0] = new EnemyTargetSnapshot("player", new Vector2(20f, 0f));
        EnemySimulation.Step(troll, targets, Move, 0.05f, 100, 2);
        Assert.Equal(EnemyAnimation.Attack, troll.Animation);
        Assert.Equal("player", EnemySimulation.Step(troll, targets, Move, 0.05f, 361, 3));
    }

    [Fact]
    public void Step_StationarySentinel_DoesNotMoveButAttacksInRange()
    {
        var sentinel = EnemySimulation.Create("portrait_sentinel", 0, 0, new Vector2(50f, 50f), 0);
        var spawn = sentinel.Position;
        var targets = new[] { new EnemyTargetSnapshot("player", new Vector2(250f, 50f)) };
        static Vector2 Move(Vector2 position, Vector2 delta) => position + delta;

        for (var i = 0; i < 5; i++)
        {
            EnemySimulation.Step(sentinel, targets, Move, 0.05f, i * 100, (ulong)(i + 1));
        }

        Assert.Equal(spawn, sentinel.Position);
        Assert.Equal(Vector2.Zero, sentinel.Velocity);
        Assert.Equal(EnemyAnimation.Attack, sentinel.Animation);
    }

    [Fact]
    public void ApplyDamage_BossDiesAndRespawnsWithFullHealth()
    {
        var boss = EnemySimulation.Create("unbending_castellan", 0, 0, new Vector2(7f, 8f), 0);

        Assert.False(EnemySimulation.ApplyDamage(boss, 100.0, 0, 1));
        Assert.Equal(14_900.0, boss.HealthCurrent);
        Assert.True(EnemySimulation.ApplyDamage(boss, 20_000.0, 100, 2));
        Assert.Equal(0.0, boss.HealthCurrent);
        Assert.Equal(EnemyAnimation.Death, boss.Animation);

        var targets = Array.Empty<EnemyTargetSnapshot>();
        static Vector2 Move(Vector2 position, Vector2 delta) => position + delta;
        EnemySimulation.Step(boss, targets, Move, 0.05f, 100 + 600_000 - 1, 3);
        Assert.Equal(EnemyAnimation.Death, boss.Animation);

        EnemySimulation.Step(boss, targets, Move, 0.05f, 100 + 600_000, 4);
        Assert.Equal(EnemyAnimation.Idle, boss.Animation);
        Assert.Equal(15_000.0, boss.HealthCurrent);
        Assert.Equal(new Vector2(7f, 8f), boss.Position);
    }

    [Fact]
    public void DamageContributors_ArePreservedUntilRespawn_AndClearedByStepRespawn()
    {
        var boss = EnemySimulation.Create("web_thicket_mother", 0, 0, new Vector2(3f, 4f), 0);
        boss.DamageContributors.Add("player_a");
        boss.DamageContributors.Add("player_b");

        Assert.False(EnemySimulation.ApplyDamage(boss, 100.0, 0, 1));
        Assert.True(EnemySimulation.ApplyDamage(boss, 20_000.0, 100, 2));
        Assert.Equal(new[] { "player_a", "player_b" }, boss.DamageContributors.OrderBy(id => id).ToArray());

        var targets = Array.Empty<EnemyTargetSnapshot>();
        static Vector2 Move(Vector2 position, Vector2 delta) => position + delta;
        EnemySimulation.Step(boss, targets, Move, 0.05f, 100 + 600_000 - 1, 3);
        Assert.Equal(2, boss.DamageContributors.Count);

        EnemySimulation.Step(boss, targets, Move, 0.05f, 100 + 600_000, 4);
        Assert.Empty(boss.DamageContributors);
        Assert.Equal(EnemyAnimation.Idle, boss.Animation);
    }

    [Fact]
    public void Respawn_ClearsDamageContributors()
    {
        var boss = EnemySimulation.Create("citadel_chimera", 0, 0, Vector2.Zero, 0);
        boss.DamageContributors.Add("player_a");
        Assert.True(EnemySimulation.ApplyDamage(boss, 100_000.0, 0, 1));

        EnemySimulation.Respawn(boss, 2);

        Assert.Empty(boss.DamageContributors);
        Assert.Equal(EnemyAnimation.Idle, boss.Animation);
        Assert.Equal(18_000.0, boss.HealthCurrent);
    }
}
