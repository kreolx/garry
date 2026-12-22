using System.Numerics;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.Realtime;
using Hogsmeade.Server.Modules.World;
using Hogsmeade.Tests.Realtime;
using Microsoft.Extensions.DependencyInjection;

namespace Hogsmeade.Tests.Integration;

public sealed class RealtimeLootAndSurvivalTests
{
    [Fact]
    public async Task EnemyHit_OnShieldedPlayer_DealsHalfDamage()
    {
        using var server = new RealtimeServerFixture();
        await using var alice = await server.ConnectAndJoinAsync("ShieldedWizard");
        PlacePlayer(server, alice.PlayerId, new Vector2(900f, 1040f));

        var simulation = GetSimulation(server);
        var player = simulation.GetPlayer(alice.PlayerId)!;
        Assert.True(simulation.TryGetInstance(player.InstanceId, out var instance));

        lock (player.Gate)
        {
            player.HealthCurrent = player.HealthMax;
            player.ShieldUntilMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 60_000;
        }

        AddEnemy(instance, ThornWolfSimulation.Create(0, 0, new Vector2(940f, 1040f), simulation.Clock.CurrentTick));

        var hitSnapshot = await alice.WaitForAsync(
            MessageType.Snapshot,
            Snapshot.Parser,
            snapshot => snapshot.Players.Any(p => p.PlayerId == alice.PlayerId && p.HealthCurrent < 100.0),
            TimeSpan.FromSeconds(5));
        var hitState = hitSnapshot.Players.Single(p => p.PlayerId == alice.PlayerId);
        var expectedDamage = ThornWolfSimulation.AttackDamage
            * SimulationBackgroundService.EnemyPlayerDamageMultiplier
            * (1.0 - SimulationBackgroundService.ShieldDamageReduction);
        Assert.Equal(player.HealthMax - expectedDamage, hitState.HealthCurrent, 6);
    }

    [Fact]
    public async Task EnemyHit_DownsPlayer_ThenRespawnsAtVillageWithPartialHealth()
    {
        using var server = new RealtimeServerFixture();
        await using var alice = await server.ConnectAndJoinAsync("DownedWizard");
        PlacePlayer(server, alice.PlayerId, new Vector2(900f, 1040f));

        var simulation = GetSimulation(server);
        var player = simulation.GetPlayer(alice.PlayerId)!;
        Assert.True(simulation.TryGetInstance(player.InstanceId, out var instance));

        lock (player.Gate)
        {
            player.HealthCurrent = 1.0;
            player.ShieldUntilMs = 0;
            player.DownedAtMs = 0;
        }

        AddEnemy(instance, ThornWolfSimulation.Create(0, 0, new Vector2(940f, 1040f), simulation.Clock.CurrentTick));

        await WaitUntilAsync(
            () =>
            {
                lock (player.Gate)
                {
                    return player.IsDowned;
                }
            },
            TimeSpan.FromSeconds(5));

        lock (player.Gate)
        {
            Assert.True(player.DownedAtMs > 0);
            Assert.Equal(0.0, player.HealthCurrent);
            Assert.Equal(Vector2.Zero, player.Velocity);
            Assert.False(player.Moving);
            player.DownedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - SimulationBackgroundService.DownedRespawnMs - 1000;
        }

        var spawn = WorldTopology.GetVillageSpawnPoint();
        await WaitUntilAsync(
            () =>
            {
                lock (player.Gate)
                {
                    return !player.IsDowned && Vector2.Distance(player.Position, spawn) < 1f;
                }
            },
            TimeSpan.FromSeconds(5));

        lock (player.Gate)
        {
            Assert.Equal(player.HealthMax * SimulationBackgroundService.DownedHealthPercent / 100.0, player.HealthCurrent, 6);
            Assert.Equal(0, player.DownedAtMs);
            Assert.Equal(0, player.ShieldUntilMs);
            Assert.Equal(string.Empty, player.InteriorId);
            Assert.Equal(string.Empty, player.SeatId);
            Assert.Equal(Vector2.Zero, player.Velocity);
            Assert.False(player.Moving);
        }
    }

    [Fact]
    public async Task PickupLoot_GrantsRewardOnce_AndRejectsMissingOrDistantLoot()
    {
        using var server = new RealtimeServerFixture();
        var (cookie, accountId, _) = await server.LoginAsync("LootPicker");
        await using var alice = await server.ConnectAsync(cookie);
        await alice.HelloAsync();
        await alice.JoinAsync();
        PlacePlayer(server, alice.PlayerId, new Vector2(900f, 1040f));

        var simulation = GetSimulation(server);
        var player = simulation.GetPlayer(alice.PlayerId)!;
        Assert.True(simulation.TryGetInstance(player.InstanceId, out var instance));
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        using (LockOrderGuard.EnterInstance(instance.Gate))
        {
            instance.Loot["loot-galleon-test"] = new LootRuntimeState
            {
                LootId = "loot-galleon-test",
                LootKind = "galleon",
                Position = new Vector2(920f, 1040f),
                SpawnedServerTick = simulation.Clock.CurrentTick,
                ExpiresAtMs = now + SimulationBackgroundService.LootLifetimeMs,
            };
            instance.Loot["loot-potion-test"] = new LootRuntimeState
            {
                LootId = "loot-potion-test",
                LootKind = "mana_potion",
                Position = new Vector2(920f, 1040f),
                SpawnedServerTick = simulation.Clock.CurrentTick,
                ExpiresAtMs = now + SimulationBackgroundService.LootLifetimeMs,
            };
            instance.Loot["loot-far-test"] = new LootRuntimeState
            {
                LootId = "loot-far-test",
                LootKind = "galleon",
                Position = new Vector2(2000f, 2000f),
                SpawnedServerTick = simulation.Clock.CurrentTick,
                ExpiresAtMs = now + SimulationBackgroundService.LootLifetimeMs,
            };
        }

        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            Kind = InteractionKind.PickupLoot,
            TargetId = "loot-galleon-test",
        }, requestId: "pickup-galleon");
        var galleonResult = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "pickup-galleon");
        Assert.True(galleonResult.Success, $"{galleonResult.ErrorCode}: {galleonResult.Message}");
        Assert.Equal("Добыча подобрана.", galleonResult.Message);

        var economy = server.Factory.Services.GetRequiredService<IEconomyService>();
        Assert.Equal(1L, (await economy.GetWalletAsync(accountId)).Galleons);

        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            Kind = InteractionKind.PickupLoot,
            TargetId = "loot-galleon-test",
        }, requestId: "pickup-galleon-again");
        var againResult = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "pickup-galleon-again");
        Assert.False(againResult.Success);
        Assert.Equal(ErrorCode.NotFound, againResult.ErrorCode);
        Assert.Equal("Добыча не найдена.", againResult.Message);

        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            Kind = InteractionKind.PickupLoot,
            TargetId = "loot-potion-test",
        }, requestId: "pickup-potion");
        var potionResult = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "pickup-potion");
        Assert.True(potionResult.Success, $"{potionResult.ErrorCode}: {potionResult.Message}");
        var potion = Assert.Single(await economy.GetInventoryAsync(accountId), item => item.ItemId == "mana_potion");
        Assert.Equal(1, potion.Quantity);

        await alice.SendAsync(MessageType.InteractionRequest, new InteractionRequest
        {
            Kind = InteractionKind.PickupLoot,
            TargetId = "loot-far-test",
        }, requestId: "pickup-far");
        var farResult = await alice.WaitForAsync(MessageType.ActionResult, ActionResult.Parser, r => r.RequestId == "pickup-far");
        Assert.False(farResult.Success);
        Assert.Equal(ErrorCode.PermissionDenied, farResult.ErrorCode);
        Assert.Equal("Подойдите ближе к добыче.", farResult.Message);
    }

    [Fact]
    public async Task DownedPlayer_AcksNewerInputsWithoutMoving_UntilRespawnResumesMovement()
    {
        using var server = new RealtimeServerFixture();
        await using var alice = await server.ConnectAndJoinAsync("DownedInputWizard");
        var downedPosition = new Vector2(900f, 1040f);
        PlacePlayer(server, alice.PlayerId, downedPosition);

        var simulation = GetSimulation(server);
        var player = simulation.GetPlayer(alice.PlayerId)!;

        lock (player.Gate)
        {
            player.HealthCurrent = 0.0;
            player.HealthMax = 100.0;
            player.ShieldUntilMs = 0;
            player.DownedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }

        Assert.True(player.IsDowned);

        // Лежачий игрок: команда подтверждается (LastProcessedInputSeq растёт),
        // но позиция/скорость/флаг движения не меняются, PendingInput не сохраняется.
        await alice.SendAsync(MessageType.InputCommand, new InputCommand
        {
            InputSeq = 1,
            MoveX = 1f,
            MoveY = 0f,
            Facing = Direction.Right,
        });

        var firstAck = await alice.WaitForAsync(
            MessageType.Snapshot,
            Snapshot.Parser,
            s => s.LastProcessedInputSeq >= 1,
            TimeSpan.FromSeconds(5));
        var firstSelf = firstAck.Players.Single(p => p.PlayerId == alice.PlayerId);
        Assert.Equal(downedPosition.X, firstSelf.Position.X, 1);
        Assert.Equal(downedPosition.Y, firstSelf.Position.Y, 1);

        lock (player.Gate)
        {
            Assert.True(player.LastProcessedInputSeq >= 1);
            Assert.Equal(downedPosition, player.Position);
            Assert.False(player.Moving);
            Assert.Equal(Vector2.Zero, player.Velocity);
            Assert.Null(player.PendingInput);
        }

        // Более свежий ввод в downed-статусе тоже только подтверждается.
        await alice.SendAsync(MessageType.InputCommand, new InputCommand
        {
            InputSeq = 2,
            MoveX = 1f,
            MoveY = 0f,
            Facing = Direction.Right,
        });

        await alice.WaitForAsync(
            MessageType.Snapshot,
            Snapshot.Parser,
            s => s.LastProcessedInputSeq >= 2,
            TimeSpan.FromSeconds(5));

        lock (player.Gate)
        {
            Assert.True(player.LastProcessedInputSeq >= 2);
            Assert.Equal(downedPosition, player.Position);
            Assert.False(player.Moving);
            Assert.Equal(Vector2.Zero, player.Velocity);
            Assert.Null(player.PendingInput);
        }

        // Истекаем таймер респауна и ждём возрождения в деревне.
        lock (player.Gate)
        {
            player.DownedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - SimulationBackgroundService.DownedRespawnMs - 1000;
        }

        var spawn = WorldTopology.GetVillageSpawnPoint();
        await WaitUntilAsync(
            () =>
            {
                lock (player.Gate)
                {
                    return !player.IsDowned && Vector2.Distance(player.Position, spawn) < 1f;
                }
            },
            TimeSpan.FromSeconds(5));

        // После респауна новый ввод снова двигает игрока.
        await alice.SendAsync(MessageType.InputCommand, new InputCommand
        {
            InputSeq = 3,
            MoveX = 1f,
            MoveY = 0f,
            Facing = Direction.Right,
        });

        await alice.WaitForAsync(
            MessageType.Snapshot,
            Snapshot.Parser,
            s => s.Players.Any(p => p.PlayerId == alice.PlayerId && p.Moving),
            TimeSpan.FromSeconds(5));

        lock (player.Gate)
        {
            Assert.False(player.IsDowned);
            Assert.True(player.Moving);
            Assert.True(Vector2.Distance(player.Position, spawn) > 1f, "Respawned player did not resume movement.");
        }
    }

    private static SimulationBackgroundService GetSimulation(RealtimeServerFixture server) =>
        server.Factory.Services.GetRequiredService<SimulationBackgroundService>();

    private static void AddEnemy(InstanceSimulation instance, EnemyRuntimeState enemy)
    {
        using (LockOrderGuard.EnterInstance(instance.Gate))
        {
            instance.Enemies[enemy.EnemyId] = enemy;
        }
    }

    private static void PlacePlayer(RealtimeServerFixture server, string playerId, Vector2 position)
    {
        var simulation = GetSimulation(server);
        var player = simulation.GetPlayer(playerId) ?? throw new InvalidOperationException("Player not found.");
        lock (player.Gate)
        {
            player.Position = position;
            player.InteriorId = string.Empty;
            player.PendingInput = null;
            player.Velocity = Vector2.Zero;
            player.Moving = false;
            player.PushRemainingPx = 0f;
            simulation.SyncWorldState(player, updateSafeState: true);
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
}
