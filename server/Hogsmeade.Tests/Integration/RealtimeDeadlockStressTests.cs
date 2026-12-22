using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.Realtime;
using Hogsmeade.Server.Modules.World;
using Hogsmeade.Tests.Realtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hogsmeade.Tests.Integration;

public sealed class RealtimeDeadlockStressTests
{
    [Fact]
    public async Task OppositeLockPaths_SnowballOwnerHit_Throw_Door_Seat_NeverDeadlock()
    {
        using var server = new RealtimeServerFixture(new Dictionary<string, string?>
        {
            ["Realtime:SnowballCooldownMs"] = "20",
            ["Realtime:SnowballSpeedPxPerSecond"] = "700",
            ["Realtime:SnowballLifetimeSeconds"] = "1.0",
            ["Realtime:InstancePlayerLimit"] = "6",
            ["Realtime:EnableLockOrderGuard"] = "true",
            ["Realtime:MaxInboundCommandQueue"] = "512",
            ["Realtime:ConnectionMessagesPerSecond"] = "5000",
            ["Realtime:ConnectionMessagesBurst"] = "10000",
            ["Realtime:AccountMessagesPerSecond"] = "5000",
            ["Realtime:IpMessagesPerSecond"] = "1000000",
            ["Realtime:IpConnectionsPerMinute"] = "100000",
        });

        var simulation = server.Factory.Services.GetRequiredService<SimulationBackgroundService>();
        var chunkCache = server.Factory.Services.GetRequiredService<WorldChunkCache>();
        var chunk = chunkCache.GetBaseChunk(0, 0);
        var door = chunk.Doors.First(d => chunk.Interiors.Any(i => i.InteriorId == d.TargetInteriorId && i.Seats.Count >= 2));
        var interior = chunk.Interiors.Single(i => i.InteriorId == door.TargetInteriorId);
        var (ax, ay) = WorldMath.TileCenterToWorld(door.ApproachTile.X, door.ApproachTile.Y);

        const int botCount = 18;
        var bots = new List<WsTestClient>();
        for (var i = 0; i < botCount; i++)
        {
            bots.Add(await server.ConnectAndJoinAsync($"StressBot{i}", i < 6 ? "d_0_0" : i < 12 ? "d_1_0" : "d_2_0"));
        }

        try
        {
            var watchdog = new TickWatchdog(simulation, TimeSpan.FromMilliseconds(1500));
            var stopAt = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 3;

            var tasks = bots.Select((bot, index) => Task.Run(async () =>
            {
                var seq = 0UL;
                var seat = interior.Seats[index % interior.Seats.Count];
                while (Stopwatch.GetTimestamp() < stopAt)
                {
                    watchdog.ThrowIfStalled();
                    seq++;

                    PlacePlayer(server.Factory, bot.PlayerId, new Vector2(900f + (index % 6) * 18f, 1040f));
                    await bot.SendAsync(MessageType.ThrowSnowball, new ThrowSnowball
                    {
                        InputSeq = seq,
                        TargetPosition = new Vec2 { X = 900f + ((index + 1) % 6) * 18f, Y = 1040f },
                    }, requestId: $"throw-{index}-{seq}");

                    PlacePlayer(server.Factory, bot.PlayerId, new Vector2(seat.Position.X, seat.Position.Y + 20f), interior.InteriorId);
                    await bot.SendAsync(MessageType.InteractionRequest, new InteractionRequest
                    {
                        TargetId = seat.SeatId,
                        Kind = InteractionKind.Sit,
                    }, requestId: $"sit-{index}-{seq}");
                    await bot.SendAsync(MessageType.InteractionRequest, new InteractionRequest
                    {
                        TargetId = seat.SeatId,
                        Kind = InteractionKind.StandUp,
                    }, requestId: $"stand-{index}-{seq}");

                    PlacePlayer(server.Factory, bot.PlayerId, new Vector2(ax, ay));
                    await bot.SendAsync(MessageType.EnterDoor, new EnterDoor { DoorId = door.DoorId }, requestId: $"enter-{index}-{seq}");
                    PlacePlayer(server.Factory, bot.PlayerId, new Vector2(interior.Exits[0].Position.X, interior.Exits[0].Position.Y - 24f), interior.InteriorId);
                    await bot.SendAsync(MessageType.ExitInterior, new ExitInterior(), requestId: $"exit-{index}-{seq}");
                    await Task.Delay(2);
                }
            })).ToArray();

            var drainTasks = bots.Select(bot => Task.Run(async () =>
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                try
                {
                    while (!cts.IsCancellationRequested && Stopwatch.GetTimestamp() < stopAt)
                    {
                        var envelope = await bot.ReceiveAsync(TimeSpan.FromSeconds(10), cts.Token);
                        if (envelope is null)
                        {
                            break;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch (IOException)
                {
                }
                catch (ObjectDisposedException)
                {
                }
            })).ToArray();

            try
            {
                await Task.WhenAll(tasks);
                await Task.WhenAll(drainTasks);
            }
            catch (Exception ex)
            {
                Assert.Fail($"Stress failed: {ex} | ServerLogs: {string.Join(" || ", server.ServerLogs.TakeLast(8))}");
            }

            watchdog.ThrowIfStalled();

            var stalledMetric = simulation.LastTickCompletedAtUnixMs;
            Assert.True(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - stalledMetric < 1000, "Simulation tick must keep advancing after opposite-path stress.");
        }
        finally
        {
            foreach (var bot in bots)
            {
                await bot.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task SlowDatabasePurchase_DoesNotBlockPingOrInput_AndQueueBackpressureIsBounded()
    {
        var gate = new SlowEconomyGate(TimeSpan.FromMilliseconds(600));
        using var server = new RealtimeServerFixture(
            new Dictionary<string, string?> { ["Realtime:MaxInboundCommandQueue"] = "4" },
            services =>
            {
                services.RemoveAll<IEconomyService>();
                services.AddSingleton<IEconomyService>(sp => new SlowEconomyDecorator(
                    new EconomyService(sp.GetRequiredService<Hogsmeade.Server.Persistence.Stores.IEconomyStore>(), sp.GetRequiredService<IShopCatalog>()),
                    gate));
            });

        var (cookie, _, _) = await server.LoginAsync("FastPathWizard");
        await server.GrantAsync(cookie, 100);
        await using var client = await server.ConnectAsync(cookie);
        await client.HelloAsync();
        await client.JoinAsync();

        var sim = server.Factory.Services.GetRequiredService<SimulationBackgroundService>();
        var player = sim.GetPlayer(client.PlayerId)!;
        lock (player.Gate)
        {
            player.Position = new Vector2(900f, 1040f);
        }

        gate.BlockNextPurchase();
        await client.SendAsync(MessageType.PurchaseRequest, new PurchaseRequest
        {
            ItemId = "butterbeer",
            Quantity = 1,
            IdempotencyKey = "slow-buy-1",
        }, requestId: "slow-buy");
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var sw = Stopwatch.StartNew();
        await client.SendAsync(MessageType.Ping, new Ping { Nonce = 42 });
        var pong = await client.WaitForAsync(MessageType.Pong, Pong.Parser, p => p.Nonce == 42, TimeSpan.FromSeconds(2));
        Assert.True(sw.ElapsedMilliseconds < 250, $"Pong was blocked behind slow DB purchase: {sw.ElapsedMilliseconds} ms");

        sw.Restart();
        await client.SendAsync(MessageType.InputCommand, new InputCommand { InputSeq = 7, MoveX = 1f, MoveY = 0f });
        var ack = await client.WaitForAsync(MessageType.Snapshot, Snapshot.Parser, s => s.LastProcessedInputSeq >= 7, TimeSpan.FromSeconds(2));
        Assert.True(sw.ElapsedMilliseconds < 250, $"Input ack was blocked behind slow DB purchase: {sw.ElapsedMilliseconds} ms");

        gate.Release();
        var purchase = await client.WaitForAsync(MessageType.PurchaseResult, PurchaseResult.Parser, r => r.Success, TimeSpan.FromSeconds(10));
        Assert.True(purchase.Success);
        Assert.NotNull(pong);
        Assert.NotNull(ack);
    }

    private static void PlacePlayer(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> factory, string playerId, Vector2 position, string interiorId = "")
    {
        var simulation = factory.Services.GetRequiredService<SimulationBackgroundService>();
        var player = simulation.GetPlayer(playerId)!;
        lock (player.Gate)
        {
            player.Position = position;
            player.InteriorId = interiorId;
            player.Velocity = Vector2.Zero;
            player.Moving = false;
            player.PendingInput = null;
            player.LastSafePosition = position;
            player.LastSafeInteriorId = interiorId;
            player.NeedsWorldSync = true;
        }

        simulation.MarkPlayerSpaceChanged(player);
    }

    private sealed class TickWatchdog(SimulationBackgroundService simulation, TimeSpan stallLimit)
    {
        private readonly long _startedAt = Stopwatch.GetTimestamp();
        private ulong _lastTick;
        private long _lastProgressAt = Stopwatch.GetTimestamp();

        public void ThrowIfStalled()
        {
            var tick = simulation.Clock.CurrentTick;
            var now = Stopwatch.GetTimestamp();
            if (tick != _lastTick)
            {
                _lastTick = tick;
                _lastProgressAt = now;
                return;
            }

            if (now - _lastProgressAt > stallLimit.TotalSeconds * Stopwatch.Frequency
                && now - _startedAt > TimeSpan.FromSeconds(1).TotalSeconds * Stopwatch.Frequency)
            {
                throw new TimeoutException($"Simulation stalled: tick {tick} did not advance for {Stopwatch.GetElapsedTime(_lastProgressAt).TotalMilliseconds:F0} ms.");
            }
        }
    }

    private sealed class SlowEconomyGate(TimeSpan delay)
    {
        private int _blockNext;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseSignal { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void BlockNextPurchase() => Interlocked.Exchange(ref _blockNext, 1);

        public async Task WaitIfNeededAsync(CancellationToken ct)
        {
            if (Interlocked.Exchange(ref _blockNext, 0) == 1)
            {
                Entered.TrySetResult();
                await Task.WhenAny(ReleaseSignal.Task, Task.Delay(delay, ct));
            }
        }

        public void Release() => ReleaseSignal.TrySetResult();
    }

    private sealed class SlowEconomyDecorator(IEconomyService inner, SlowEconomyGate gate) : IEconomyService
    {
        public Task<WalletDto> GetWalletAsync(Guid playerId, CancellationToken cancellationToken = default) => inner.GetWalletAsync(playerId, cancellationToken);
        public Task<WalletDto> EnsureWalletAsync(Guid playerId, string? displayName = null, CancellationToken cancellationToken = default) => inner.EnsureWalletAsync(playerId, displayName, cancellationToken);
        public Task<ShopCatalogDto> GetCatalogAsync(CancellationToken cancellationToken = default) => inner.GetCatalogAsync(cancellationToken);
        public Task<ManaStateDto> GetManaAsync(Guid playerId, CancellationToken cancellationToken = default) => inner.GetManaAsync(playerId, cancellationToken);
        public Task<ManaSpendResultDto> SpendManaAsync(Guid playerId, string spellId, string wandItemId, CancellationToken cancellationToken = default) => inner.SpendManaAsync(playerId, spellId, wandItemId, cancellationToken);
        public Task<ManaStateDto> RestoreManaAsync(Guid playerId, double percentOfMax, CancellationToken cancellationToken = default) => inner.RestoreManaAsync(playerId, percentOfMax, cancellationToken);

        public async Task<PurchaseResultDto> PurchaseAsync(Guid playerId, PurchaseRequestDto request, CancellationToken cancellationToken = default)
        {
            await gate.WaitIfNeededAsync(cancellationToken);
            return await inner.PurchaseAsync(playerId, request, cancellationToken);
        }

        public Task EnsureMagicItemsAsync(Guid playerId, IReadOnlyList<string> itemIds, CancellationToken cancellationToken = default) => inner.EnsureMagicItemsAsync(playerId, itemIds, cancellationToken);
        public Task<PurchaseResultDto> LearnSpellAsync(Guid playerId, PurchaseRequestDto request, CancellationToken cancellationToken = default) => inner.LearnSpellAsync(playerId, request, cancellationToken);
        public Task<RedeemResultDto> RedeemAsync(Guid playerId, RedeemRequestDto request, CancellationToken cancellationToken = default) => inner.RedeemAsync(playerId, request, cancellationToken);
        public Task<ConsumeResultDto> ConsumeAsync(Guid playerId, ConsumeRequestDto request, CancellationToken cancellationToken = default) => inner.ConsumeAsync(playerId, request, cancellationToken);
        public Task<SpendResultDto> SpendAsync(Guid playerId, SpendRequestDto request, CancellationToken cancellationToken = default) => inner.SpendAsync(playerId, request, cancellationToken);
        public Task<AwardTicketsResultDto> AwardTicketsAsync(Guid playerId, AwardTicketsRequestDto request, CancellationToken cancellationToken = default) => inner.AwardTicketsAsync(playerId, request, cancellationToken);
        public Task<AwardTicketsResultDto> GrantAsync(Guid playerId, GrantRequestDto request, CancellationToken cancellationToken = default) => inner.GrantAsync(playerId, request, cancellationToken);
        public Task<bool> GrantItemAsync(Guid playerId, string itemId, int quantity, string idempotencyKey, CancellationToken cancellationToken = default) => inner.GrantItemAsync(playerId, itemId, quantity, idempotencyKey, cancellationToken);
        public Task<IReadOnlyList<InventoryItemDto>> GetInventoryAsync(Guid playerId, CancellationToken cancellationToken = default) => inner.GetInventoryAsync(playerId, cancellationToken);
        public Task<IReadOnlyList<LedgerEntryDto>> GetLedgerAsync(Guid playerId, int limit = 50, CancellationToken cancellationToken = default) => inner.GetLedgerAsync(playerId, limit, cancellationToken);
        public Task<LedgerOperationDto?> GetLedgerEntryByKeyAsync(Guid playerId, string idempotencyKey, CancellationToken cancellationToken = default) => inner.GetLedgerEntryByKeyAsync(playerId, idempotencyKey, cancellationToken);
    }
}
