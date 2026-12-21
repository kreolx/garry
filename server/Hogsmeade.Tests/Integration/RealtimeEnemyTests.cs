using System.Numerics;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Duels;
using Hogsmeade.Server.Modules.Realtime;
using Hogsmeade.Server.Modules.World;
using Hogsmeade.Server.Persistence.Stores;
using Hogsmeade.Tests.Realtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hogsmeade.Tests.Integration;

public sealed class RealtimeEnemyTests
{
    [Fact]
    public async Task ThornWolf_AsyncRatingUpdateDoesNotStallSimulation()
    {
        using var server = new RealtimeServerFixture(configureServices: services =>
        {
            services.RemoveAll<IDuelRatingStore>();
            services.AddSingleton<IDuelRatingStore>(new YieldingDuelRatingStore(new InMemoryDuelRatingStore()));
        });
        var (cookie, _, _) = await server.LoginAsync("WolfHunter");
        await using var alice = await server.ConnectAsync(cookie);
        await alice.HelloAsync();
        await alice.JoinAsync();
        await server.GrantAsync(cookie, 500);

        await alice.SendAsync(MessageType.ChunkRequest, new ChunkRequest { ChunkX = 0, ChunkY = 0 });
        var city = await alice.WaitForAsync(MessageType.ChunkDescriptor, ChunkDescriptor.Parser);
        var teacher = city.Npcs.Single(npc => npc.Role == "spell_teacher" && npc.DialogueId == "lake_dark");
        PlacePlayer(server, alice.PlayerId, new Vector2(teacher.Position.X + 24f, teacher.Position.Y));
        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            TargetId = teacher.NpcId,
            Kind = InteractionKind.LearnSpell,
            OptionId = "avada_kedavra",
        }, requestId: "learn-wolf-spell");
        var learned = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, result => result.RequestId == "learn-wolf-spell");
        Assert.True(learned.Success, $"{learned.ErrorCode}: {learned.Message}");

        await alice.SendAsync(MessageType.PurchaseRequest, new PurchaseRequest
        {
            ItemId = "wand_elder",
            Quantity = 1,
            IdempotencyKey = "wolf-hunter-elder-wand",
        }, requestId: "buy-wolf-hunter-wand");
        var purchased = await alice.WaitForAsync(MessageType.PurchaseResult, PurchaseResult.Parser, result => result.ItemId == "wand_elder");
        Assert.True(purchased.Success);
        await alice.WaitForAsync(MessageType.MagicState, MagicState.Parser, state => state.ActiveWandId == "wand_elder");

        var simulation = server.Factory.Services.GetRequiredService<SimulationBackgroundService>();
        var player = simulation.GetPlayer(alice.PlayerId)!;
        Assert.True(simulation.TryGetInstance(player.InstanceId, out var instance));
        EnemyRuntimeState enemy;
        using (LockOrderGuard.EnterInstance(instance.Gate))
        {
            var chunkMobCount = instance.Enemies.Values.Count(value => value.EnemyId.Contains(":-2:0:", StringComparison.Ordinal));
            Assert.InRange(chunkMobCount, SimulationBackgroundService.MobsPerChunkMin, SimulationBackgroundService.MobsPerChunkMax);
            Assert.DoesNotContain(instance.Enemies.Values, value => WorldTopology.IsVillageChunk(
                WorldMath.ChunkFromWorld(value.SpawnPosition.X, value.SpawnPosition.Y).ChunkX,
                WorldMath.ChunkFromWorld(value.SpawnPosition.X, value.SpawnPosition.Y).ChunkY));
            // Automatic spawning is enabled; overwrite any auto-spawned enemy that
            // reused the manual wolf id so the test controls exactly one wolf.
            enemy = ThornWolfSimulation.Create(-2, 0, new Vector2(-4500f, 2032f), 0);
            instance.Enemies[enemy.EnemyId] = enemy;
        }

        PlacePlayer(server, alice.PlayerId, EnemyPosition(instance, enemy) + new Vector2(40f, 0f));
        await alice.SendAsync(MessageType.ResyncRequest, new ResyncRequest { Reason = "wolf-initial" });
        var initial = await alice.WaitForAsync(MessageType.Snapshot, Snapshot.Parser,
            snapshot => snapshot.IsFull && snapshot.Enemies.Any(value => value.EnemyId == enemy.EnemyId));
        var initialEnemy = initial.Enemies.Single(value => value.EnemyId == enemy.EnemyId);
        Assert.Equal("thorn_wolf", initialEnemy.EnemyKind);
        Assert.Equal(220.0, initialEnemy.HealthCurrent);

        var firstTarget = EnemyPosition(instance, enemy);
        await alice.SendAsync(MessageType.CastSpell, new CastSpell
        {
            InputSeq = 1,
            SpellId = "avada_kedavra",
            TargetPosition = new Vec2 { X = firstTarget.X, Y = firstTarget.Y },
            Direction = Direction.Left,
        }, requestId: "wolf-hit-1");
        var firstResult = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, result => result.RequestId == "wolf-hit-1");
        Assert.True(firstResult.Success, $"{firstResult.ErrorCode}: {firstResult.Message}");
        await alice.WaitForAsync(MessageType.Snapshot, Snapshot.Parser,
            snapshot => snapshot.Enemies.Any(value => value.EnemyId == enemy.EnemyId && value.HealthCurrent == 110.0));

        await Task.Delay(1800);
        var secondTarget = EnemyPosition(instance, enemy);
        await alice.SendAsync(MessageType.CastSpell, new CastSpell
        {
            InputSeq = 2,
            SpellId = "avada_kedavra",
            TargetPosition = new Vec2 { X = secondTarget.X, Y = secondTarget.Y },
            Direction = Direction.Left,
        }, requestId: "wolf-hit-2");
        var secondResult = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, result => result.RequestId == "wolf-hit-2");
        Assert.True(secondResult.Success, $"{secondResult.ErrorCode}: {secondResult.Message}");

        var death = await alice.WaitForAsync(MessageType.Snapshot, Snapshot.Parser,
            snapshot => snapshot.Enemies.Any(value => value.EnemyId == enemy.EnemyId && value.Animation == EnemyAnimation.Death));
        var deadEnemy = death.Enemies.Single(value => value.EnemyId == enemy.EnemyId);
        Assert.Equal(0.0, deadEnemy.HealthCurrent);
        Assert.Equal(220.0, deadEnemy.HealthMax);

        await alice.SendAsync(MessageType.DuelLeaderboardRequest, new DuelLeaderboardRequest(), requestId: "board-after-wolf-kill");
        var board = await alice.WaitForAsync(
            MessageType.DuelLeaderboard,
            DuelLeaderboard.Parser,
            snapshot => snapshot.Self.Rating == DuelService.DefaultRating + DuelService.MobKillRatingDelta);
        Assert.Equal(DuelService.DefaultRating + DuelService.MobKillRatingDelta, board.Self.Rating);
        Assert.Equal(0, board.Self.Wins);
        Assert.Equal(0, board.Self.Losses);

        var tickAfterKill = simulation.Clock.CurrentTick;
        await WaitUntilAsync(() => simulation.Clock.CurrentTick > tickAfterKill, TimeSpan.FromSeconds(2));
        Assert.DoesNotContain(server.ServerLogs, log => log.Contains(nameof(SynchronizationLockException), StringComparison.Ordinal));
    }

    [Fact]
    public async Task EnemySpawning_IsLazyAndLimitedToChunksNearPlayers()
    {
        using var server = new RealtimeServerFixture();
        await using var alice = await server.ConnectAndJoinAsync("LazyScout");
        var simulation = server.Factory.Services.GetRequiredService<SimulationBackgroundService>();
        var player = simulation.GetPlayer(alice.PlayerId)!;
        Assert.True(simulation.TryGetInstance(player.InstanceId, out var instance));

        using (LockOrderGuard.EnterInstance(instance.Gate))
        {
            Assert.Contains((-2, 0), instance.EnemyChunksInitialized);
            Assert.DoesNotContain((4, 4), instance.EnemyChunksInitialized);
            Assert.DoesNotContain(instance.Enemies.Values, enemy => enemy.EnemyId.Contains(":4:4:", StringComparison.Ordinal));
        }

        var farChunkCenter = new Vector2(
            4 * WorldMath.ChunkSizePx + WorldMath.ChunkSizePx / 2f,
            4 * WorldMath.ChunkSizePx + WorldMath.ChunkSizePx / 2f);
        PlacePlayer(server, alice.PlayerId, farChunkCenter);
        await WaitUntilAsync(
            () =>
            {
                using (LockOrderGuard.EnterInstance(instance.Gate))
                {
                    return instance.EnemyChunksInitialized.Contains((4, 4));
                }
            },
            TimeSpan.FromSeconds(5));

        using (LockOrderGuard.EnterInstance(instance.Gate))
        {
            var farMobs = instance.Enemies.Values.Count(enemy => enemy.EnemyId.Contains(":4:4:", StringComparison.Ordinal));
            Assert.InRange(farMobs, SimulationBackgroundService.MobsPerChunkMin, SimulationBackgroundService.MobsPerChunkMax);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (predicate())
            {
                return;
            }

            await Task.Delay(25);
        }

        Assert.True(predicate(), "Timed out waiting for condition.");
    }

    private static Vector2 EnemyPosition(InstanceSimulation instance, EnemyRuntimeState enemy)
    {
        using (LockOrderGuard.EnterInstance(instance.Gate))
        {
            return enemy.Position;
        }
    }

    private static void PlacePlayer(RealtimeServerFixture server, string playerId, Vector2 position)
    {
        var simulation = server.Factory.Services.GetRequiredService<SimulationBackgroundService>();
        var player = simulation.GetPlayer(playerId) ?? throw new InvalidOperationException($"Player {playerId} not found.");
        lock (player.Gate)
        {
            player.Position = position;
            player.InteriorId = string.Empty;
            player.Velocity = Vector2.Zero;
            player.Moving = false;
            player.PendingInput = null;
            player.LastSafePosition = position;
            player.LastSafeInteriorId = string.Empty;
            simulation.SyncWorldState(player, updateSafeState: true);
        }
    }

    private sealed class YieldingDuelRatingStore(IDuelRatingStore inner) : IDuelRatingStore
    {
        public Task<DuelRatingRecord?> GetAsync(string playerId, CancellationToken cancellationToken = default) =>
            inner.GetAsync(playerId, cancellationToken);

        public Task<IReadOnlyList<DuelRatingRecord>> GetAllAsync(CancellationToken cancellationToken = default) =>
            inner.GetAllAsync(cancellationToken);

        public Task<DuelRatingRecord> EnsureAsync(string playerId, string displayName, CancellationToken cancellationToken = default) =>
            inner.EnsureAsync(playerId, displayName, cancellationToken);

        public Task<(DuelRatingRecord Winner, DuelRatingRecord Loser)> RecordResultAsync(
            string winnerId,
            string winnerName,
            string loserId,
            string loserName,
            int winnerRatingDelta,
            CancellationToken cancellationToken = default) =>
            inner.RecordResultAsync(winnerId, winnerName, loserId, loserName, winnerRatingDelta, cancellationToken);

        public async Task<DuelRatingRecord> AddRatingAsync(
            string playerId,
            string displayName,
            int delta,
            CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            return await inner.AddRatingAsync(playerId, displayName, delta, cancellationToken);
        }
    }
}
