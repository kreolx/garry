using System.Numerics;
using Google.Protobuf;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Realtime;

namespace Hogsmeade.Tests.Realtime;

public sealed class ThornWolfSimulationTests
{
    [Fact]
    public void Create_UsesDocumentedWolfStats()
    {
        var enemy = ThornWolfSimulation.Create(-2, 0, new Vector2(100f, 200f), 7);

        Assert.Equal("thorn-wolf:-2:0", enemy.EnemyId);
        Assert.Equal(220.0, enemy.HealthCurrent);
        Assert.Equal(220.0, enemy.HealthMax);
        Assert.Equal(18.0, ThornWolfSimulation.AttackDamage);
        Assert.Equal(EnemyAnimation.Idle, enemy.Animation);
        Assert.Equal(7UL, enemy.AnimationStartedServerTick);
    }

    [Fact]
    public void Step_ChasesThenAttacksOncePerCooldown()
    {
        var enemy = ThornWolfSimulation.Create(-2, 0, Vector2.Zero, 0);
        var targets = new[] { new EnemyTargetSnapshot("player", new Vector2(200f, 0f)) };
        static Vector2 Move(Vector2 position, Vector2 delta) => position + delta;

        var hit = ThornWolfSimulation.Step(enemy, targets, Move, 0.05f, 0, 1);

        Assert.Null(hit);
        Assert.Equal(EnemyAnimation.Walk, enemy.Animation);
        Assert.Equal(6f, enemy.Position.X, 3);

        targets[0] = new EnemyTargetSnapshot("player", new Vector2(40f, 0f));
        ThornWolfSimulation.Step(enemy, targets, Move, 0.05f, 50, 2);
        Assert.Equal(EnemyAnimation.Attack, enemy.Animation);

        Assert.Null(ThornWolfSimulation.Step(enemy, targets, Move, 0.05f, 200, 5));
        Assert.Equal("player", ThornWolfSimulation.Step(enemy, targets, Move, 0.05f, 310, 8));
        Assert.Null(ThornWolfSimulation.Step(enemy, targets, Move, 0.05f, 320, 9));
        Assert.Null(ThornWolfSimulation.Step(enemy, targets, Move, 0.05f, 800, 17));
        Assert.Equal(EnemyAnimation.Idle, enemy.Animation);

        ThornWolfSimulation.Step(enemy, targets, Move, 0.05f, 1200, 25);
        Assert.NotEqual(EnemyAnimation.Attack, enemy.Animation);
        ThornWolfSimulation.Step(enemy, targets, Move, 0.05f, 1350, 28);
        Assert.Equal(EnemyAnimation.Attack, enemy.Animation);
    }

    [Fact]
    public void Damage_DeathAndRespawn_ResetWolfAtSpawn()
    {
        var spawn = new Vector2(100f, 200f);
        var enemy = ThornWolfSimulation.Create(-2, 0, spawn, 0);
        enemy.Position = spawn + new Vector2(30f, 20f);

        Assert.False(ThornWolfSimulation.ApplyDamage(enemy, 100.0, 1000, 20));
        Assert.Equal(120.0, enemy.HealthCurrent);
        Assert.True(ThornWolfSimulation.ApplyDamage(enemy, 200.0, 1100, 22));
        Assert.Equal(0.0, enemy.HealthCurrent);
        Assert.Equal(EnemyAnimation.Death, enemy.Animation);
        Assert.False(ThornWolfSimulation.ApplyDamage(enemy, 200.0, 1200, 24));

        var targets = Array.Empty<EnemyTargetSnapshot>();
        static Vector2 Move(Vector2 position, Vector2 delta) => position + delta;
        ThornWolfSimulation.Step(enemy, targets, Move, 0.05f, 20_000, 400);
        Assert.Equal(EnemyAnimation.Death, enemy.Animation);

        // Regular enemies respawn after 15 minutes of real time.
        ThornWolfSimulation.Step(enemy, targets, Move, 0.05f, 1100 + SimulationBackgroundService.RegularEnemyRespawnMs - 1, 621);
        Assert.Equal(EnemyAnimation.Death, enemy.Animation);

        var respawnAt = 1100 + SimulationBackgroundService.RegularEnemyRespawnMs;
        ThornWolfSimulation.Step(enemy, targets, Move, 0.05f, respawnAt, 622);
        Assert.Equal(EnemyAnimation.Idle, enemy.Animation);
        Assert.Equal(220.0, enemy.HealthCurrent);
        Assert.Equal(spawn, enemy.Position);
    }

    [Fact]
    public void EnemyState_ProtoRoundTrip_PreservesAnimationAndHealth()
    {
        var enemy = ThornWolfSimulation.Create(3, -1, new Vector2(50f, 60f), 3);
        ThornWolfSimulation.ApplyDamage(enemy, 25.0, 100, 4);
        var proto = enemy.ToProto();

        var parsed = EnemyState.Parser.ParseFrom(proto.ToByteArray());

        Assert.Equal("thorn_wolf", parsed.EnemyKind);
        Assert.Equal(195.0, parsed.HealthCurrent);
        Assert.Equal(220.0, parsed.HealthMax);
        Assert.Equal(EnemyAnimation.Idle, parsed.Animation);
        Assert.Equal(3UL, parsed.AnimationStartedServerTick);
    }
}
