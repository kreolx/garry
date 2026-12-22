using System.Numerics;
using Hogsmeade.Contracts.Protocol;

namespace Hogsmeade.Server.Modules.Realtime;

public sealed class EnemyRuntimeState
{
    public required string EnemyId { get; init; }
    public required string EnemyKind { get; init; }
    public required Vector2 SpawnPosition { get; init; }
    public EnemyDefinition Definition => EnemyCatalog.Get(EnemyKind);
    public Vector2 Position { get; set; }
    public Vector2 Velocity { get; set; }
    public Direction Direction { get; set; } = Direction.Left;
    public double HealthCurrent { get; set; }
    public double HealthMax { get; set; }
    public EnemyAnimation Animation { get; set; } = EnemyAnimation.Idle;
    public ulong AnimationStartedServerTick { get; set; }
    public string TargetPlayerId { get; set; } = string.Empty;
    public long AttackStartedAtMs { get; set; }
    public long AttackHitAtMs { get; set; }
    public long NextAttackAllowedAtMs { get; set; }
    public long DeadAtMs { get; set; }
    public Vector2 PatrolDestination { get; set; }
    public long NextPatrolAtMs { get; set; }
    public HashSet<string> DamageContributors { get; } = new(StringComparer.Ordinal);

    public EnemyState ToProto() => new()
    {
        EnemyId = EnemyId,
        EnemyKind = EnemyKind,
        Position = new Vec2 { X = Position.X, Y = Position.Y },
        Velocity = new Vec2 { X = Velocity.X, Y = Velocity.Y },
        Direction = Direction,
        HealthCurrent = HealthCurrent,
        HealthMax = HealthMax,
        Animation = Animation,
        AnimationStartedServerTick = AnimationStartedServerTick,
        InteriorId = string.Empty,
    };
}

public readonly record struct EnemyTargetSnapshot(string PlayerId, Vector2 Position);

public static class EnemySimulation
{
    public const long AttackWindupMs = 260;
    public const long AttackAnimationMs = 700;
    public const long AttackCooldownMs = 1300;
    public const long DeathAnimationMs = 3_000;
    // Multiplier applied to damage dealt by players to enemies.
    public const double PlayerDamageMultiplier = 2.0;

    public static EnemyRuntimeState Create(string kind, int chunkX, int chunkY, Vector2 spawnPosition, ulong serverTick, int ordinal = 0)
    {
        var definition = EnemyCatalog.Get(kind);
        return new EnemyRuntimeState
        {
            EnemyId = $"{kind}:{chunkX}:{chunkY}:{ordinal}",
            EnemyKind = kind,
            SpawnPosition = spawnPosition,
            Position = spawnPosition,
            PatrolDestination = spawnPosition,
            HealthCurrent = definition.MaxHealth,
            HealthMax = definition.MaxHealth,
            AnimationStartedServerTick = serverTick,
        };
    }

    public static string? Step(
        EnemyRuntimeState enemy,
        IReadOnlyList<EnemyTargetSnapshot> targets,
        Func<Vector2, Vector2, Vector2> move,
        float dt,
        long nowMs,
        ulong serverTick)
    {
        var definition = enemy.Definition;
        if (enemy.Animation == EnemyAnimation.Death)
        {
            if (nowMs - enemy.DeadAtMs < definition.RespawnMs)
            {
                return null;
            }

            enemy.HealthCurrent = enemy.HealthMax;
            enemy.Position = enemy.SpawnPosition;
            enemy.Velocity = Vector2.Zero;
            enemy.PatrolDestination = enemy.SpawnPosition;
            enemy.DamageContributors.Clear();
            enemy.NextPatrolAtMs = nowMs;
            enemy.NextAttackAllowedAtMs = nowMs + AttackCooldownMs;
            SetAnimation(enemy, EnemyAnimation.Idle, serverTick);
            return null;
        }

        var target = FindNearestTarget(enemy, targets, definition.AggroRangePx * 1.35f);
        if (enemy.Animation == EnemyAnimation.Attack)
        {
            enemy.Velocity = Vector2.Zero;
            string? hitPlayerId = null;
            if (enemy.AttackHitAtMs > 0 && nowMs >= enemy.AttackHitAtMs)
            {
                enemy.AttackHitAtMs = 0;
                var victim = targets.FirstOrDefault(candidate => candidate.PlayerId == enemy.TargetPlayerId);
                if (victim.PlayerId is not null
                    && Vector2.DistanceSquared(enemy.Position, victim.Position) <= definition.AttackHitRangePx * definition.AttackHitRangePx)
                {
                    hitPlayerId = victim.PlayerId;
                }
            }

            if (nowMs - enemy.AttackStartedAtMs >= AttackAnimationMs)
            {
                SetAnimation(enemy, EnemyAnimation.Idle, serverTick);
            }

            return hitPlayerId;
        }

        if (target.PlayerId is not null)
        {
            var offset = target.Position - enemy.Position;
            var distance = offset.Length();
            Face(enemy, offset);
            if (distance <= definition.AttackRangePx && nowMs >= enemy.NextAttackAllowedAtMs)
            {
                enemy.TargetPlayerId = target.PlayerId;
                enemy.AttackStartedAtMs = nowMs;
                enemy.AttackHitAtMs = nowMs + AttackWindupMs;
                enemy.NextAttackAllowedAtMs = nowMs + AttackCooldownMs;
                enemy.Velocity = Vector2.Zero;
                SetAnimation(enemy, EnemyAnimation.Attack, serverTick);
                return null;
            }

            if (distance <= definition.AggroRangePx)
            {
                MoveEnemy(enemy, offset, definition.ChaseSpeedPxPerSecond, move, dt, serverTick);
                return null;
            }
        }

        Patrol(enemy, definition, move, dt, nowMs, serverTick);
        return null;
    }

    public static bool ApplyDamage(EnemyRuntimeState enemy, double amount, long nowMs, ulong serverTick)
    {
        if (enemy.Animation == EnemyAnimation.Death)
        {
            return false;
        }

        enemy.HealthCurrent = Math.Max(0.0, enemy.HealthCurrent - Math.Max(1.0, amount));
        if (enemy.HealthCurrent > 0.0)
        {
            return false;
        }

        enemy.DeadAtMs = nowMs;
        enemy.TargetPlayerId = string.Empty;
        enemy.AttackHitAtMs = 0;
        enemy.Velocity = Vector2.Zero;
        SetAnimation(enemy, EnemyAnimation.Death, serverTick);
        return true;
    }

    public static void Respawn(EnemyRuntimeState enemy, ulong serverTick)
    {
        enemy.HealthCurrent = enemy.HealthMax;
        enemy.Position = enemy.SpawnPosition;
        enemy.Velocity = Vector2.Zero;
        enemy.PatrolDestination = enemy.SpawnPosition;
        enemy.NextPatrolAtMs = 0;
        enemy.NextAttackAllowedAtMs = 0;
        enemy.DeadAtMs = 0;
        enemy.TargetPlayerId = string.Empty;
        enemy.AttackHitAtMs = 0;
        enemy.DamageContributors.Clear();
        SetAnimation(enemy, EnemyAnimation.Idle, serverTick);
    }

    private static EnemyTargetSnapshot FindNearestTarget(EnemyRuntimeState enemy, IReadOnlyList<EnemyTargetSnapshot> targets, float range)
    {
        var best = default(EnemyTargetSnapshot);
        var bestDistance = range * range;
        foreach (var candidate in targets)
        {
            var distance = Vector2.DistanceSquared(enemy.Position, candidate.Position);
            if (distance <= bestDistance)
            {
                best = candidate;
                bestDistance = distance;
            }
        }

        return best;
    }

    private static void Patrol(
        EnemyRuntimeState enemy,
        EnemyDefinition definition,
        Func<Vector2, Vector2, Vector2> move,
        float dt,
        long nowMs,
        ulong serverTick)
    {
        if (nowMs >= enemy.NextPatrolAtMs)
        {
            var hash = enemy.EnemyId.Aggregate(17, (current, value) => unchecked(current * 31 + value));
            var directionIndex = Math.Abs(hash + (int)(nowMs / 4000)) % 8;
            var angle = directionIndex * MathF.PI / 4f;
            enemy.PatrolDestination = enemy.SpawnPosition + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * 96f;
            enemy.NextPatrolAtMs = nowMs + 4000;
        }

        var offset = enemy.PatrolDestination - enemy.Position;
        if (offset.LengthSquared() <= 100f)
        {
            enemy.Velocity = Vector2.Zero;
            SetAnimation(enemy, EnemyAnimation.Idle, serverTick);
            return;
        }

        MoveEnemy(enemy, offset, definition.PatrolSpeedPxPerSecond, move, dt, serverTick);
    }

    private static void MoveEnemy(
        EnemyRuntimeState enemy,
        Vector2 offset,
        float speed,
        Func<Vector2, Vector2, Vector2> move,
        float dt,
        ulong serverTick)
    {
        var desiredDelta = offset.LengthSquared() > 0.0001f ? Vector2.Normalize(offset) * speed * dt : Vector2.Zero;
        var next = move(enemy.Position, desiredDelta);
        var actualDelta = next - enemy.Position;
        enemy.Position = next;
        enemy.Velocity = actualDelta / dt;
        if (actualDelta.LengthSquared() > 0.0001f)
        {
            Face(enemy, actualDelta);
            SetAnimation(enemy, EnemyAnimation.Walk, serverTick);
        }
        else
        {
            SetAnimation(enemy, EnemyAnimation.Idle, serverTick);
        }
    }

    private static void Face(EnemyRuntimeState enemy, Vector2 offset)
    {
        if (MathF.Abs(offset.X) >= MathF.Abs(offset.Y) && MathF.Abs(offset.X) > 0.001f)
        {
            enemy.Direction = offset.X >= 0 ? Direction.Right : Direction.Left;
        }
        else if (MathF.Abs(offset.Y) > 0.001f)
        {
            enemy.Direction = offset.Y >= 0 ? Direction.Down : Direction.Up;
        }
    }

    private static void SetAnimation(EnemyRuntimeState enemy, EnemyAnimation animation, ulong serverTick)
    {
        if (enemy.Animation == animation)
        {
            return;
        }

        enemy.Animation = animation;
        enemy.AnimationStartedServerTick = serverTick;
    }
}

// Compatibility wrapper for the original thorn wolf implementation: keeps the
// documented constants and the legacy hyphenated enemy id format while sharing
// the generalized simulation in EnemySimulation.
public static class ThornWolfSimulation
{
    public const string Kind = EnemyCatalog.ThornWolfKind;
    public const double MaxHealth = 220.0;
    public const double AttackDamage = 18.0;
    public const float AggroRangePx = 360f;
    public const float AttackRangePx = 52f;
    public const float AttackHitRangePx = 70f;
    public const float ChaseSpeedPxPerSecond = 120f;
    public const float PatrolSpeedPxPerSecond = 45f;
    public const long AttackWindupMs = 260;
    public const long AttackAnimationMs = 700;
    public const long AttackCooldownMs = 1300;
    public const long RespawnMs = 30_000;

    public static EnemyRuntimeState Create(int chunkX, int chunkY, Vector2 spawnPosition, ulong serverTick, int ordinal = 0)
    {
        var suffix = ordinal > 0 ? $":{ordinal}" : string.Empty;
        return new EnemyRuntimeState
        {
            EnemyId = $"thorn-wolf:{chunkX}:{chunkY}{suffix}",
            EnemyKind = Kind,
            SpawnPosition = spawnPosition,
            Position = spawnPosition,
            PatrolDestination = spawnPosition,
            HealthCurrent = MaxHealth,
            HealthMax = MaxHealth,
            AnimationStartedServerTick = serverTick,
        };
    }

    public static string? Step(
        EnemyRuntimeState enemy,
        IReadOnlyList<EnemyTargetSnapshot> targets,
        Func<Vector2, Vector2, Vector2> move,
        float dt,
        long nowMs,
        ulong serverTick) =>
        EnemySimulation.Step(enemy, targets, move, dt, nowMs, serverTick);

    public static bool ApplyDamage(EnemyRuntimeState enemy, double amount, long nowMs, ulong serverTick) =>
        EnemySimulation.ApplyDamage(enemy, amount, nowMs, serverTick);
}
