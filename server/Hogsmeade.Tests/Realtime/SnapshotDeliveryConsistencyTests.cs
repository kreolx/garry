using System.Diagnostics.Metrics;
using System.Net.WebSockets;
using System.Numerics;
using System.Threading.Channels;
using Google.Protobuf;
using Hogsmeade.Contracts;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.MiniGames;
using Hogsmeade.Server.Modules.MiniGames.Time;
using Hogsmeade.Server.Modules.Realtime;
using Hogsmeade.Server.Modules.World;
using Hogsmeade.Server.Persistence.Stores;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SnowDelta = Hogsmeade.Contracts.Protocol.SnowDelta;

namespace Hogsmeade.Tests.Realtime;

public sealed class SnapshotDeliveryConsistencyTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task SendLoop_DeliversEveryDeltaInOrder_WhenFollowedByDeltasOrOtherMessages()
    {
        using var context = new RealtimeTestContext();
        await using var harness = context.CreateSessionHarness(startSendLoop: false);

        Assert.True(harness.Session.Enqueue(MessageType.Snapshot, new Snapshot { IsFull = false, BaseTick = 10 }, critical: false, snapshotTick: 12, isDeltaSnapshot: true));
        Assert.True(harness.Session.Enqueue(MessageType.Snapshot, new Snapshot { IsFull = false, BaseTick = 12 }, critical: false, snapshotTick: 14, isDeltaSnapshot: true));
        Assert.True(harness.Session.Enqueue(MessageType.Ping, new Ping { Nonce = 7 }));
        Assert.True(harness.Session.Enqueue(MessageType.Snapshot, new Snapshot { IsFull = false, BaseTick = 14 }, critical: false, snapshotTick: 16, isDeltaSnapshot: true));
        Assert.True(harness.Session.Enqueue(MessageType.Pong, new Pong { Nonce = 999 }));

        harness.StartSendLoop();

        var received = await harness.ReadUntilPongNonceAsync(999);
        Assert.Equal(4, received.Count);
        Assert.Equal(MessageType.Snapshot, received[0].Type);
        Assert.Equal(10UL, Snapshot.Parser.ParseFrom(received[0].Payload).BaseTick);
        Assert.False(Snapshot.Parser.ParseFrom(received[0].Payload).IsFull);
        Assert.Equal(MessageType.Snapshot, received[1].Type);
        Assert.Equal(12UL, Snapshot.Parser.ParseFrom(received[1].Payload).BaseTick);
        Assert.False(Snapshot.Parser.ParseFrom(received[1].Payload).IsFull);
        Assert.Equal(MessageType.Ping, received[2].Type);
        Assert.Equal(MessageType.Snapshot, received[3].Type);
        Assert.Equal(14UL, Snapshot.Parser.ParseFrom(received[3].Payload).BaseTick);
        Assert.False(Snapshot.Parser.ParseFrom(received[3].Payload).IsFull);
    }

    [Fact]
    public async Task SendLoop_DropsDelta_OnlyWhenImmediatelySupersededByFullSnapshot()
    {
        using var context = new RealtimeTestContext();
        await using var harness = context.CreateSessionHarness(startSendLoop: false);

        Assert.True(harness.Session.Enqueue(MessageType.Snapshot, new Snapshot { IsFull = false, BaseTick = 8 }, critical: false, snapshotTick: 10, isDeltaSnapshot: true));
        Assert.True(harness.Session.Enqueue(MessageType.Snapshot, new Snapshot { IsFull = false, BaseTick = 10 }, critical: false, snapshotTick: 12, isDeltaSnapshot: true));
        Assert.True(harness.Session.Enqueue(MessageType.Snapshot, new Snapshot { IsFull = true, BaseTick = 0 }, critical: false, snapshotTick: 14, isDeltaSnapshot: false));
        Assert.True(harness.Session.Enqueue(MessageType.Snapshot, new Snapshot { IsFull = false, BaseTick = 14 }, critical: false, snapshotTick: 16, isDeltaSnapshot: true));
        Assert.True(harness.Session.Enqueue(MessageType.Snapshot, new Snapshot { IsFull = false, BaseTick = 16 }, critical: false, snapshotTick: 18, isDeltaSnapshot: true));
        Assert.True(harness.Session.Enqueue(MessageType.Pong, new Pong { Nonce = 1000 }));

        harness.StartSendLoop();

        var received = await harness.ReadUntilPongNonceAsync(1000);

        // Delta(Base=8) is sent (followed by delta Base=10). Delta(Base=10) is superseded by Full(14) and skipped.
        // Full(14), Delta(Base=14) and Delta(Base=16) are all sent in order.
        Assert.Equal(4, received.Count);
        Assert.Equal(new ulong[] { 8UL, 0UL, 14UL, 16UL }, received.Select(e => Snapshot.Parser.ParseFrom(e.Payload).BaseTick).ToArray());
        Assert.True(Snapshot.Parser.ParseFrom(received[1].Payload).IsFull);
        Assert.False(Snapshot.Parser.ParseFrom(received[0].Payload).IsFull);
        Assert.False(Snapshot.Parser.ParseFrom(received[2].Payload).IsFull);
        Assert.False(Snapshot.Parser.ParseFrom(received[3].Payload).IsFull);
    }

    [Fact]
    public async Task FailedSnapshotEnqueue_ForcesNextSnapshotToBeFull_AndResyncsSnow()
    {
        using var context = new RealtimeTestContext(o =>
        {
            o.MaxOutboundQueueMessages = 16;
            o.SlowConsumerQueueThreshold = 1000;
            o.SnapshotAckGraceSeconds = 2.0;
        });
        await using var harness = context.CreateSessionHarness(startSendLoop: false);
        var player = context.CreateJoinedPlayer("viewer-1", new Vector2(1024f, 1024f), harness.Session);
        player.ForceFullSnapshot = false;
        player.LastSnapshotTick = 10;
        player.LastAckedSnapshotTick = 10;

        context.ChunkCache.ApplySnowDelta(0, 0, new SnowDelta
        {
            Tile = new TileCoord { X = 10, Y = 10 },
            State = SnowTileState.Cleared,
            ClearedPermyriad = 10000,
            UpdatedServerTick = 10,
        });

        var instance = context.Simulation.GetOrCreateInstance("d_0_0:i0", DistrictKey.Default);

        // Saturate the bounded outbound channel (capacity = 16) without a reader.
        for (var i = 0; i < 15; i++)
        {
            Assert.True(harness.Session.Enqueue(MessageType.Ping, new Ping { Nonce = (ulong)i }));
        }

        Assert.True(harness.Session.Enqueue(MessageType.Pong, new Pong { Nonce = 4242 }));

        // Delta at tick 12 cannot be written and is dropped; viewer must be marked for full resync.
        context.Simulation.BuildInstanceSnapshots(instance, 12);
        Assert.True(player.ForceFullSnapshot);
        Assert.Equal(12UL, player.LastSnapshotTick);

        harness.StartSendLoop();
        await harness.ReadUntilPongNonceAsync(4242);

        context.Simulation.BuildInstanceSnapshots(instance, 14);
        Assert.False(player.ForceFullSnapshot);
        Assert.Equal(14UL, player.LastSnapshotTick);
        Assert.True(player.SeenSnowChunks.Count > 0);

        var envelope = await harness.ReadNextAsync();
        Assert.Equal(MessageType.Snapshot, envelope.Type);
        var snapshot = Snapshot.Parser.ParseFrom(envelope.Payload);
        Assert.True(snapshot.IsFull);
        Assert.Equal(0UL, snapshot.BaseTick);
        Assert.Contains(snapshot.SnowUpdates, s => s.Tile.X == 10 && s.Tile.Y == 10 && s.State == SnowTileState.Cleared);
    }

    [Fact]
    public async Task AckLag_ForcesFullSnapshot_WithCooldownAndNoSpam()
    {
        using var context = new RealtimeTestContext(o => o.SnapshotAckGraceSeconds = 2.0);
        await using var harness = context.CreateSessionHarness();
        var player = context.CreateJoinedPlayer("viewer-ack", new Vector2(1024f, 1024f), harness.Session);
        var instance = context.Simulation.GetOrCreateInstance("d_0_0:i0", DistrictKey.Default);
        var graceTicks = SimulationBackgroundService.ComputeSnapshotAckGraceTicks(context.Options.SnapshotAckGraceSeconds);
        Assert.Equal(40UL, graceTicks);

        // Steady state: client acks every ~5 ticks (0.25s) -> regular deltas, no forced fulls.
        player.ForceFullSnapshot = false;
        player.LastSnapshotTick = 100;
        player.LastAckedSnapshotTick = 95;
        context.Simulation.BuildInstanceSnapshots(instance, 102);
        var steady = Snapshot.Parser.ParseFrom((await harness.ReadNextAsync()).Payload);
        Assert.False(steady.IsFull);
        Assert.Equal(100UL, steady.BaseTick);

        // Client stops acking: once LastSnapshotTick - LastAckedSnapshotTick >= 40, force a full snapshot.
        lock (player.SnapshotGate)
        {
            player.LastAckedSnapshotTick = 102 - graceTicks;
        }

        context.Simulation.BuildInstanceSnapshots(instance, 104);
        var forced = Snapshot.Parser.ParseFrom((await harness.ReadNextAsync()).Payload);
        Assert.True(forced.IsFull);
        Assert.Equal(0UL, forced.BaseTick);
        Assert.Equal(104UL, player.LastAckedSnapshotTick);

        // Client still has not acked: cooldown suppresses full-snapshot spam within the grace window.
        for (ulong tick = 106; tick <= 144; tick += 2)
        {
            context.Simulation.BuildInstanceSnapshots(instance, tick);
            var delta = Snapshot.Parser.ParseFrom((await harness.ReadNextAsync()).Payload);
            Assert.False(delta.IsFull, $"Unexpected full snapshot at tick {tick} inside the ack grace window.");
        }

        // After another full grace window without acks, exactly one more full snapshot is sent.
        context.Simulation.BuildInstanceSnapshots(instance, 146);
        var forcedAgain = Snapshot.Parser.ParseFrom((await harness.ReadNextAsync()).Payload);
        Assert.True(forcedAgain.IsFull);
        Assert.Equal(0UL, forcedAgain.BaseTick);
        Assert.Equal(146UL, player.LastAckedSnapshotTick);
    }

    [Fact]
    public async Task SlowConsumer_QueueAboveThreshold_SkipsPendingFullSnapshot_WithoutMutatingState_AndResyncsAfterDrain()
    {
        using var context = new RealtimeTestContext(o =>
        {
            o.MaxOutboundQueueMessages = 16;
            o.SlowConsumerQueueThreshold = 4;
        });
        await using var harness = context.CreateSessionHarness(startSendLoop: false);
        var viewer = context.CreateJoinedPlayer("slow-viewer", new Vector2(1024f, 1024f), harness.Session);
        var nearby = context.CreateJoinedPlayer("nearby-player", new Vector2(1100f, 1024f));
        var instance = context.Simulation.GetOrCreateInstance("d_0_0:i0", DistrictKey.Default);

        context.ChunkCache.ApplySnowDelta(0, 0, new SnowDelta
        {
            Tile = new TileCoord { X = 5, Y = 5 },
            State = SnowTileState.Cleared,
            ClearedPermyriad = 10000,
            UpdatedServerTick = 50,
        });

        viewer.ForceFullSnapshot = true;
        viewer.LastSnapshotTick = 50;
        viewer.LastAckedSnapshotTick = 48;

        // Push outbound depth above SlowConsumerQueueThreshold (4) without a reader.
        for (var i = 0; i < 5; i++)
        {
            Assert.True(harness.Session.Enqueue(MessageType.Ping, new Ping { Nonce = (ulong)i }));
        }

        Assert.True(harness.Session.OutboundQueueDepth > context.Options.SlowConsumerQueueThreshold);

        // Full snapshots must also be throttled: no frame enqueued, no markers/baselines mutated.
        context.Simulation.BuildInstanceSnapshots(instance, 52);
        context.Simulation.BuildInstanceSnapshots(instance, 54);

        Assert.Equal(5, harness.Session.OutboundQueueDepth);
        Assert.True(viewer.ForceFullSnapshot);
        Assert.Equal(50UL, viewer.LastSnapshotTick);
        Assert.Equal(48UL, viewer.LastAckedSnapshotTick);
        Assert.Empty(viewer.KnownPlayers);
        Assert.Empty(viewer.LastSentPlayers);
        Assert.Empty(viewer.NearbyBuffer);
        Assert.Empty(viewer.CurrentPlayerIdsBuffer);
        Assert.Empty(viewer.SnowUpdateBuffer);
        Assert.Equal(0, viewer.SeenSnowChunks.Count);

        // Drain the queue: the next snapshot must be the deferred FULL resync.
        harness.StartSendLoop();
        Assert.True(harness.Session.Enqueue(MessageType.Pong, new Pong { Nonce = 7001 }));
        var drained = await harness.ReadUntilPongNonceAsync(7001);
        Assert.Equal(5, drained.Count);
        Assert.All(drained, e => Assert.Equal(MessageType.Ping, e.Type));

        context.Simulation.BuildInstanceSnapshots(instance, 56);
        Assert.False(viewer.ForceFullSnapshot);
        Assert.Equal(56UL, viewer.LastSnapshotTick);
        Assert.Equal(56UL, viewer.LastAckedSnapshotTick);
        Assert.Contains(viewer.PlayerId, viewer.KnownPlayers);
        Assert.Contains(nearby.PlayerId, viewer.KnownPlayers);
        Assert.True(viewer.SeenSnowChunks.Count > 0);

        var envelope = await harness.ReadNextAsync();
        Assert.Equal(MessageType.Snapshot, envelope.Type);
        var snapshot = Snapshot.Parser.ParseFrom(envelope.Payload);
        Assert.True(snapshot.IsFull);
        Assert.Equal(0UL, snapshot.BaseTick);
        Assert.Contains(snapshot.Players, p => p.PlayerId == nearby.PlayerId);
        Assert.Contains(snapshot.SnowUpdates, s => s.Tile.X == 5 && s.Tile.Y == 5 && s.State == SnowTileState.Cleared);
    }

    [Fact]
    public async Task SlowConsumer_QueueAboveThreshold_LatchesAckLagFull_WithoutResettingAckBaseline()
    {
        using var context = new RealtimeTestContext(o =>
        {
            o.MaxOutboundQueueMessages = 16;
            o.SlowConsumerQueueThreshold = 4;
            o.SnapshotAckGraceSeconds = 2.0;
        });
        await using var harness = context.CreateSessionHarness(startSendLoop: false);
        var viewer = context.CreateJoinedPlayer("ack-lag-slow", new Vector2(1024f, 1024f), harness.Session);
        var instance = context.Simulation.GetOrCreateInstance("d_0_0:i0", DistrictKey.Default);
        var graceTicks = SimulationBackgroundService.ComputeSnapshotAckGraceTicks(context.Options.SnapshotAckGraceSeconds);

        viewer.ForceFullSnapshot = false;
        viewer.LastSnapshotTick = 100;
        viewer.LastAckedSnapshotTick = 100 - graceTicks;

        for (var i = 0; i < 5; i++)
        {
            Assert.True(harness.Session.Enqueue(MessageType.Ping, new Ping { Nonce = (ulong)i }));
        }

        // Ack lag is detected while congested: latch ForceFullSnapshot, but do not reset the ack
        // baseline or snapshot tick until a full snapshot is actually built.
        context.Simulation.BuildInstanceSnapshots(instance, 102);
        context.Simulation.BuildInstanceSnapshots(instance, 104);

        Assert.Equal(5, harness.Session.OutboundQueueDepth);
        Assert.True(viewer.ForceFullSnapshot);
        Assert.Equal(100UL, viewer.LastSnapshotTick);
        Assert.Equal(100UL - graceTicks, viewer.LastAckedSnapshotTick);
        Assert.Empty(viewer.KnownPlayers);
        Assert.Empty(viewer.NearbyBuffer);
        Assert.Equal(0, viewer.SeenSnowChunks.Count);

        harness.StartSendLoop();
        Assert.True(harness.Session.Enqueue(MessageType.Pong, new Pong { Nonce = 7002 }));
        await harness.ReadUntilPongNonceAsync(7002);

        context.Simulation.BuildInstanceSnapshots(instance, 106);
        var fullEnvelope = await harness.ReadNextAsync();
        Assert.Equal(MessageType.Snapshot, fullEnvelope.Type);
        var full = Snapshot.Parser.ParseFrom(fullEnvelope.Payload);
        Assert.True(full.IsFull);
        Assert.Equal(0UL, full.BaseTick);
        Assert.Equal(106UL, viewer.LastSnapshotTick);
        Assert.Equal(106UL, viewer.LastAckedSnapshotTick);
        Assert.False(viewer.ForceFullSnapshot);
    }

    [Fact]
    public async Task SlowConsumer_QueueAboveThreshold_SkipsDelta_WithoutLatchingFull_AndContinuesDeltasAfterDrain()
    {
        using var context = new RealtimeTestContext(o =>
        {
            o.MaxOutboundQueueMessages = 16;
            o.SlowConsumerQueueThreshold = 4;
        });
        await using var harness = context.CreateSessionHarness(startSendLoop: false);
        var viewer = context.CreateJoinedPlayer("delta-slow", new Vector2(1024f, 1024f), harness.Session);
        var instance = context.Simulation.GetOrCreateInstance("d_0_0:i0", DistrictKey.Default);

        viewer.ForceFullSnapshot = false;
        viewer.LastSnapshotTick = 200;
        viewer.LastAckedSnapshotTick = 200;
        viewer.KnownPlayers.Add(viewer.PlayerId);

        for (var i = 0; i < 5; i++)
        {
            Assert.True(harness.Session.Enqueue(MessageType.Ping, new Ping { Nonce = (ulong)i }));
        }

        context.Simulation.BuildInstanceSnapshots(instance, 202);

        Assert.Equal(5, harness.Session.OutboundQueueDepth);
        Assert.False(viewer.ForceFullSnapshot);
        Assert.Equal(200UL, viewer.LastSnapshotTick);
        Assert.Equal(200UL, viewer.LastAckedSnapshotTick);
        Assert.Single(viewer.KnownPlayers);
        Assert.Empty(viewer.NearbyBuffer);

        harness.StartSendLoop();
        Assert.True(harness.Session.Enqueue(MessageType.Pong, new Pong { Nonce = 7003 }));
        await harness.ReadUntilPongNonceAsync(7003);

        context.Simulation.BuildInstanceSnapshots(instance, 204);
        var envelope = await harness.ReadNextAsync();
        Assert.Equal(MessageType.Snapshot, envelope.Type);
        var delta = Snapshot.Parser.ParseFrom(envelope.Payload);
        Assert.False(delta.IsFull);
        Assert.Equal(200UL, delta.BaseTick);
        Assert.Equal(204UL, viewer.LastSnapshotTick);
    }

    [Fact]
    public void AckLagHelpers_HandleMisconfiguredGraceAndFarFutureAcks()
    {
        Assert.Equal(40UL, SimulationBackgroundService.ComputeSnapshotAckGraceTicks(2.0));
        Assert.Equal(1UL, SimulationBackgroundService.ComputeSnapshotAckGraceTicks(0.001));
        Assert.Equal(40UL, SimulationBackgroundService.ComputeSnapshotAckGraceTicks(0));
        Assert.Equal(40UL, SimulationBackgroundService.ComputeSnapshotAckGraceTicks(-1));
        Assert.Equal(40UL, SimulationBackgroundService.ComputeSnapshotAckGraceTicks(double.NaN));
        Assert.Equal(40UL, SimulationBackgroundService.ComputeSnapshotAckGraceTicks(double.PositiveInfinity));

        var player = new PlayerRuntimeState
        {
            PlayerId = "p",
            AccountId = Guid.NewGuid(),
            DisplayName = "p",
            LastSnapshotTick = 100,
            LastAckedSnapshotTick = ulong.MaxValue,
        };
        Assert.False(SimulationBackgroundService.IsSnapshotAckLagging(player, 40));

        player.LastAckedSnapshotTick = 60;
        Assert.True(SimulationBackgroundService.IsSnapshotAckLagging(player, 40));
        player.LastAckedSnapshotTick = 61;
        Assert.False(SimulationBackgroundService.IsSnapshotAckLagging(player, 40));
        player.LastSnapshotTick = 0;
        player.LastAckedSnapshotTick = 0;
        Assert.False(SimulationBackgroundService.IsSnapshotAckLagging(player, 40));
    }

    [Fact]
    public async Task ChunkDescriptor_OutboundLimit_AllowsChunkMaxEnvelopeBytes_AndRejectsLarger()
    {
        using var context = new RealtimeTestContext(o =>
        {
            o.MaxEnvelopeBytes = 1024;
            o.ChunkMaxEnvelopeBytes = 32 * 1024;
        });
        await using var harness = context.CreateSessionHarness();

        var chunk = new ChunkDescriptor { ChunkX = 0, ChunkY = 0, SizeTiles = 64, TileSizePx = 32 };
        while (EnvelopeSize(MessageType.ChunkDescriptor, chunk) < 8 * 1024)
        {
            chunk.Decor.Add(new DecorInstance { DecorId = new string('d', 200), TemplateId = "lamp" });
        }

        Assert.InRange(EnvelopeSize(MessageType.ChunkDescriptor, chunk), 1025, 32 * 1024);

        Assert.True(harness.Session.Enqueue(MessageType.ChunkDescriptor, chunk, "chunk-typed", maxBytes: context.Options.ChunkMaxEnvelopeBytes));
        Assert.True(harness.Session.EnqueuePreSerialized(MessageType.ChunkDescriptor, chunk.ToByteString(), "chunk-preserialized", maxBytes: context.Options.ChunkMaxEnvelopeBytes));

        // Without the chunk-specific override, the same payload exceeds MaxEnvelopeBytes.
        Assert.False(harness.Session.Enqueue(MessageType.ChunkDescriptor, chunk, "chunk-default-limit"));
        Assert.Equal("chunk-typed", (await harness.ReadNextAsync()).RequestId);
        Assert.Equal("chunk-preserialized", (await harness.ReadNextAsync()).RequestId);
        var oversizedErrorEnvelope = await harness.ReadNextAsync();
        Assert.Equal(MessageType.Error, oversizedErrorEnvelope.Type);
        var oversizedError = Error.Parser.ParseFrom(oversizedErrorEnvelope.Payload);
        Assert.Equal(ErrorCode.PayloadTooLarge, oversizedError.Code);
        Assert.Equal("chunk-default-limit", oversizedError.RequestId);

        // Beyond ChunkMaxEnvelopeBytes it is still rejected.
        while (EnvelopeSize(MessageType.ChunkDescriptor, chunk) <= 32 * 1024)
        {
            chunk.Decor.Add(new DecorInstance { DecorId = new string('d', 200), TemplateId = "lamp" });
        }

        Assert.False(harness.Session.Enqueue(MessageType.ChunkDescriptor, chunk, "chunk-too-big", maxBytes: context.Options.ChunkMaxEnvelopeBytes));
        Assert.Equal(ErrorCode.PayloadTooLarge, Error.Parser.ParseFrom((await harness.ReadNextAsync()).Payload).Code);

        // Oversized error when the outbound queue is also full returns the rented error buffer without throwing.
        await using var fullQueueHarness = context.CreateSessionHarness(startSendLoop: false);
        for (var i = 0; i < 16; i++)
        {
            Assert.True(fullQueueHarness.Session.Enqueue(MessageType.Ping, new Ping { Nonce = (ulong)i }));
        }

        Assert.False(fullQueueHarness.Session.Enqueue(MessageType.ChunkDescriptor, chunk, "chunk-too-big-full-queue", maxBytes: context.Options.ChunkMaxEnvelopeBytes));
    }

    [Fact]
    public async Task ChunkRequest_Pipeline_DeliversLargeChunk_OnBothCachedAndOccupiedSeatPaths()
    {
        using var context = new RealtimeTestContext(o =>
        {
            o.MaxEnvelopeBytes = 4096;
            o.ChunkMaxEnvelopeBytes = 256 * 1024;
        });

        var found = false;
        for (var cx = 0; cx < 4 && !found; cx++)
        {
            for (var cy = 0; cy < 4 && !found; cy++)
            {
                var payload = await context.ChunkCache.GetChunkPayloadAsync(cx, cy, CancellationToken.None);
                var size = new Envelope { Type = MessageType.ChunkDescriptor, Payload = payload }.CalculateSize();
                if (size <= context.Options.MaxEnvelopeBytes || size > context.Options.ChunkMaxEnvelopeBytes)
                {
                    continue;
                }

                found = true;
                await using var harness = context.CreateSessionHarness();
                var player = context.CreateJoinedPlayer(
                    "chunk-viewer",
                    new Vector2(cx * WorldMath.ChunkSizePx + WorldMath.ChunkSizePx / 2f, cy * WorldMath.ChunkSizePx + WorldMath.ChunkSizePx / 2f),
                    harness.Session);

                // Path 1: pre-serialized cached payload (no occupied seats).
                await context.Processor.ProcessSlowCommandAsync(
                    harness.Session,
                    CreateEnvelope(MessageType.ChunkRequest, new ChunkRequest { ChunkX = cx, ChunkY = cy }, "cached-chunk"),
                    CancellationToken.None);
                var cachedEnvelope = await harness.ReadNextAsync();
                Assert.Equal(MessageType.ChunkDescriptor, cachedEnvelope.Type);
                Assert.Equal("cached-chunk", cachedEnvelope.RequestId);

                // Path 2: live chunk with occupied seats.
                Assert.True(context.Simulation.TryOccupySeat(player, "seat-test-1", out _, out _));
                await context.Processor.ProcessSlowCommandAsync(
                    harness.Session,
                    CreateEnvelope(MessageType.ChunkRequest, new ChunkRequest { ChunkX = cx, ChunkY = cy }, "live-chunk"),
                    CancellationToken.None);
                var liveEnvelope = await harness.ReadNextAsync();
                Assert.Equal(MessageType.ChunkDescriptor, liveEnvelope.Type);
                Assert.Equal("live-chunk", liveEnvelope.RequestId);
            }
        }

        Assert.True(found, "Expected at least one generated chunk larger than 4 KiB.");

        // Negative control: when ChunkMaxEnvelopeBytes equals MaxEnvelopeBytes, the same request is rejected.
        using var restricted = new RealtimeTestContext(o =>
        {
            o.MaxEnvelopeBytes = 4096;
            o.ChunkMaxEnvelopeBytes = 4096;
        });
        await using var restrictedHarness = restricted.CreateSessionHarness();
        restricted.CreateJoinedPlayer("chunk-viewer-2", new Vector2(1024f, 1024f), restrictedHarness.Session);
        await restricted.Processor.ProcessSlowCommandAsync(
            restrictedHarness.Session,
            CreateEnvelope(MessageType.ChunkRequest, new ChunkRequest { ChunkX = 0, ChunkY = 0 }, "restricted-chunk"),
            CancellationToken.None);
        var rejectedEnvelope = await restrictedHarness.ReadNextAsync();
        Assert.Equal(MessageType.Error, rejectedEnvelope.Type);
        Assert.Equal(ErrorCode.PayloadTooLarge, Error.Parser.ParseFrom(rejectedEnvelope.Payload).Code);
    }

    [Fact]
    public async Task Snowball_TargetDistance_UsesConfiguredOption_AndFallback()
    {
        using var context = new RealtimeTestContext(o =>
        {
            o.SnowballMaxTargetDistancePx = 128f;
            o.SnowballCooldownMs = 0;
        });
        await using var harness = context.CreateSessionHarness();
        context.CreateJoinedPlayer("thrower", new Vector2(1000f, 1000f), harness.Session);

        // Distance 200 > configured 128 (would have passed the old hardcoded 4096 check).
        await context.Processor.ProcessSlowCommandAsync(harness.Session, CreateEnvelope(MessageType.ThrowSnowball, new ThrowSnowball
        {
            InputSeq = 1,
            TargetPosition = new Vec2 { X = 1200f, Y = 1000f },
        }, "throw-too-far"), CancellationToken.None);
        var rejected = ActionResult.Parser.ParseFrom((await harness.ReadNextAsync()).Payload);
        Assert.False(rejected.Success);
        Assert.Equal(ErrorCode.InvalidPayload, rejected.ErrorCode);

        // Distance 128 <= configured 128 -> accepted.
        await context.Processor.ProcessSlowCommandAsync(harness.Session, CreateEnvelope(MessageType.ThrowSnowball, new ThrowSnowball
        {
            InputSeq = 2,
            TargetPosition = new Vec2 { X = 1128f, Y = 1000f },
        }, "throw-ok"), CancellationToken.None);
        var accepted = ActionResult.Parser.ParseFrom((await harness.ReadNextAsync()).Payload);
        Assert.True(accepted.Success, accepted.Message);

        // Misconfigured option (0) falls back to 512px.
        context.Options.SnowballMaxTargetDistancePx = 0f;
        await context.Processor.ProcessSlowCommandAsync(harness.Session, CreateEnvelope(MessageType.ThrowSnowball, new ThrowSnowball
        {
            InputSeq = 3,
            TargetPosition = new Vec2 { X = 1300f, Y = 1000f },
        }, "throw-fallback-ok"), CancellationToken.None);
        Assert.True(ActionResult.Parser.ParseFrom((await harness.ReadNextAsync()).Payload).Success);

        await context.Processor.ProcessSlowCommandAsync(harness.Session, CreateEnvelope(MessageType.ThrowSnowball, new ThrowSnowball
        {
            InputSeq = 4,
            TargetPosition = new Vec2 { X = 1600f, Y = 1000f },
        }, "throw-fallback-far"), CancellationToken.None);
        var fallbackRejected = ActionResult.Parser.ParseFrom((await harness.ReadNextAsync()).Payload);
        Assert.False(fallbackRejected.Success);
        Assert.Equal(ErrorCode.InvalidPayload, fallbackRejected.ErrorCode);
    }

    [Fact]
    public void Snowball_Rollback_RestoresPreviousLastSnowballThrownAtMs()
    {
        var player = new PlayerRuntimeState
        {
            PlayerId = "thrower",
            AccountId = Guid.NewGuid(),
            DisplayName = "thrower",
            SnowballsThrown = 3,
            LastSnowballThrownAtMs = 12_345,
        };
        var instance = new InstanceSimulation("d_0_0:i0", DistrictKey.Default);
        instance.Snowballs.Add(new SnowballRuntimeState
        {
            SnowballId = "sb-existing",
            OwnerPlayerId = "other",
            InstanceId = "d_0_0:i0",
            InteriorId = string.Empty,
        });

        var added = RealtimeCommandProcessor.TryAddSnowballWithPlayerAccounting(
            instance,
            player,
            new SnowballRuntimeState
            {
                SnowballId = "sb-new",
                OwnerPlayerId = player.PlayerId,
                InstanceId = "d_0_0:i0",
                InteriorId = string.Empty,
            },
            maxSnowballsPerInstance: 1,
            nowMs: 99_999);

        Assert.False(added);
        Assert.Equal(3UL, player.SnowballsThrown);
        Assert.Equal(12_345L, player.LastSnowballThrownAtMs);
        Assert.Single(instance.Snowballs);

        instance.Snowballs.Clear();
        var addedAfterSpaceFreed = RealtimeCommandProcessor.TryAddSnowballWithPlayerAccounting(
            instance,
            player,
            new SnowballRuntimeState
            {
                SnowballId = "sb-new-2",
                OwnerPlayerId = player.PlayerId,
                InstanceId = "d_0_0:i0",
                InteriorId = string.Empty,
            },
            maxSnowballsPerInstance: 1,
            nowMs: 99_999);

        Assert.True(addedAfterSpaceFreed);
        Assert.Equal(4UL, player.SnowballsThrown);
        Assert.Equal(99_999L, player.LastSnowballThrownAtMs);
    }

    [Fact]
    public async Task InteractionRequest_RejectsOptionIdLongerThan128()
    {
        using var context = new RealtimeTestContext();
        await using var harness = context.CreateSessionHarness();
        context.CreateJoinedPlayer("interactor", new Vector2(1000f, 1000f), harness.Session);

        await context.Processor.ProcessSlowCommandAsync(harness.Session, CreateEnvelope(MessageType.InteractionRequest, new InteractionRequest
        {
            Kind = InteractionKind.UseObject,
            TargetId = "missing-decor-id",
            OptionId = new string('x', 129),
        }, "opt-too-long"), CancellationToken.None);
        var rejected = ActionResult.Parser.ParseFrom((await harness.ReadNextAsync()).Payload);
        Assert.False(rejected.Success);
        Assert.Equal(ErrorCode.InvalidPayload, rejected.ErrorCode);

        // Exactly 128 characters passes validation (fails later with NotFound for unknown decor).
        await context.Processor.ProcessSlowCommandAsync(harness.Session, CreateEnvelope(MessageType.InteractionRequest, new InteractionRequest
        {
            Kind = InteractionKind.UseObject,
            TargetId = "missing-decor-id",
            OptionId = new string('x', 128),
        }, "opt-max"), CancellationToken.None);
        var allowed = ActionResult.Parser.ParseFrom((await harness.ReadNextAsync()).Payload);
        Assert.False(allowed.Success);
        Assert.Equal(ErrorCode.NotFound, allowed.ErrorCode);
    }

    [Fact]
    public async Task PreprocessAsync_MessageRateLimit_IsNonFatal_AndProtocolErrorsRemainFatal()
    {
        using var context = new RealtimeTestContext(o =>
        {
            o.ConnectionMessagesPerSecond = 1;
            o.ConnectionMessagesBurst = 2;
            o.AccountMessagesPerSecond = 120;
            o.IpMessagesPerSecond = 600;
        });
        await using var harness = context.CreateSessionHarness();

        // 1st message: ClientHello (consumes 1 connection token, leaves 1).
        Assert.False(await context.Processor.PreprocessAsync(harness.Session, CreateEnvelope(MessageType.ClientHello, new ClientHello
        {
            ProtocolVersion = ProtocolConstants.CurrentProtocolVersion,
        }, "hello-1"), CancellationToken.None));
        Assert.True(harness.Session.HandshakeCompleted);
        Assert.Equal(MessageType.Welcome, (await harness.ReadNextAsync()).Type);

        // 2nd message: consumes the last connection token -> allowed through.
        Assert.True(await context.Processor.PreprocessAsync(harness.Session, CreateEnvelope(MessageType.JoinWorld, new JoinWorld(), "join-1"), CancellationToken.None));

        // 3rd message: rate limited -> non-fatal error, connection stays open.
        Assert.False(await context.Processor.PreprocessAsync(harness.Session, CreateEnvelope(MessageType.JoinWorld, new JoinWorld(), "join-2"), CancellationToken.None));
        Assert.False(harness.Session.CloseInitiated);
        Assert.Equal(WebSocketState.Open, harness.Socket.State);

        var rateLimitedEnvelope = await harness.ReadNextAsync();
        Assert.Equal(MessageType.Error, rateLimitedEnvelope.Type);
        var rateLimited = Error.Parser.ParseFrom(rateLimitedEnvelope.Payload);
        Assert.Equal(ErrorCode.RateLimited, rateLimited.Code);
        Assert.False(rateLimited.Fatal);
        Assert.Equal("join-2", rateLimited.RequestId);

        // After token refill, the same session continues processing messages.
        context.Time.Advance(TimeSpan.FromSeconds(1.1));
        Assert.True(await context.Processor.PreprocessAsync(harness.Session, CreateEnvelope(MessageType.JoinWorld, new JoinWorld(), "join-3"), CancellationToken.None));

        // Protocol version mismatch remains fatal and closes the session.
        await using var badVersion = context.CreateSessionHarness();
        Assert.False(await context.Processor.PreprocessAsync(badVersion.Session, new Envelope
        {
            ProtocolVersion = 99,
            Type = MessageType.ClientHello,
            RequestId = "bad-version",
        }, CancellationToken.None));
        Assert.True(badVersion.Session.CloseInitiated);
        var fatal = Error.Parser.ParseFrom((await badVersion.ReadNextAsync()).Payload);
        Assert.Equal(ErrorCode.ProtocolVersionMismatch, fatal.Code);
        Assert.True(fatal.Fatal);
    }

    [Fact]
    public async Task MiniGameEntryLockStripes_AreDeterministicAndSerializeSameAccount()
    {
        using var context = new RealtimeTestContext();
        var seen = new HashSet<int>();
        for (var i = 0; i < 500; i++)
        {
            var accountId = Guid.NewGuid();
            var stripe = RealtimeCommandProcessor.GetMiniGameEntryLockStripe(accountId);
            Assert.InRange(stripe, 0, 63);
            Assert.Equal(stripe, RealtimeCommandProcessor.GetMiniGameEntryLockStripe(accountId));
            seen.Add(stripe);
        }

        Assert.True(seen.Count > 32, "Expected GUIDs to spread across the 64 lock stripes.");

        // Concurrent mini-game joins for the same account remain serialized by the stripe semaphore.
        await using var harness = context.CreateSessionHarness();
        context.CreateJoinedPlayer("minigamer", new Vector2(1000f, 1000f), harness.Session);
        var joins = Enumerable.Range(0, 8).Select(i => context.Processor.ProcessSlowCommandAsync(
            harness.Session,
            CreateEnvelope(MessageType.MiniGameJoin, new MiniGameJoin
            {
                GameKind = MiniGameKind.Gobstones,
                TableId = string.Empty,
                IdempotencyKey = $"join-{i}",
            }, $"mg-{i}"),
            CancellationToken.None)).ToArray();
        await Task.WhenAll(joins);
    }

    private static int EnvelopeSize(MessageType type, IMessage payload) =>
        new Envelope { Type = type, Payload = payload.ToByteString() }.CalculateSize();

    private static Envelope CreateEnvelope(MessageType type, IMessage payload, string requestId) => new()
    {
        ProtocolVersion = ProtocolConstants.CurrentProtocolVersion,
        Type = type,
        Sequence = 1,
        RequestId = requestId,
        Payload = payload.ToByteString(),
    };

    private sealed class RealtimeTestContext : IDisposable
    {
        private readonly TestMeterFactory _meterFactory = new();

        public RealtimeOptions Options { get; }
        public WorldOptions WorldOptions { get; } = new() { WorldSeed = 77L, GeneratorVersion = 1, NodeId = "test-node" };
        public ManualTimeProvider Time { get; } = new(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
        public SimulationClock Clock { get; } = new();
        public RealtimeMetrics Metrics { get; }
        public WorldDirector Director { get; }
        public MiniGameManager MiniGames { get; }
        public EconomyService Economy { get; }
        public WorldChunkCache ChunkCache { get; }
        public SimulationBackgroundService Simulation { get; }
        public RealtimeConnectionManager Connections { get; }
        public RealtimeRateLimiters RateLimiters { get; }
        public RealtimeCommandProcessor Processor { get; }

        public RealtimeTestContext(Action<RealtimeOptions>? configure = null)
        {
            Options = new RealtimeOptions();
            configure?.Invoke(Options);

            var worldOptions = Microsoft.Extensions.Options.Options.Create(WorldOptions);
            var realtimeOptions = Microsoft.Extensions.Options.Options.Create(Options);
            Metrics = new RealtimeMetrics(_meterFactory);
            Director = new WorldDirector(worldOptions, new InstanceRegistry(), null, Time);
            MiniGames = new MiniGameManager(new MiniGamesOptions(), new StubMiniGameClock());
            Economy = new EconomyService(new InMemoryEconomyStore(new InMemoryEconomyDatabase()), new ServerShopCatalog());
            ChunkCache = new WorldChunkCache(new ChunkGenerator(), new InMemoryWorldPersistenceStore(), worldOptions, realtimeOptions, Time, Metrics);
            Simulation = new SimulationBackgroundService(
                Director,
                MiniGames,
                Economy,
                ChunkCache,
                Clock,
                Metrics,
                Time,
                realtimeOptions,
                worldOptions,
                NullLogger<SimulationBackgroundService>.Instance);
            Connections = new RealtimeConnectionManager(NullLogger<RealtimeConnectionManager>.Instance);
            RateLimiters = new RealtimeRateLimiters(Time, realtimeOptions);
            Processor = new RealtimeCommandProcessor(
                Director,
                Economy,
                MiniGames,
                Microsoft.Extensions.Options.Options.Create(new MiniGamesOptions()),
                ChunkCache,
                Simulation,
                Connections,
                RateLimiters,
                Clock,
                Metrics,
                Time,
                realtimeOptions,
                worldOptions,
                NullLogger<RealtimeCommandProcessor>.Instance);
        }

        public SessionHarness CreateSessionHarness(bool startSendLoop = true)
        {
            var socket = new RecordingWebSocket();
            var session = new RealtimeSession(
                socket,
                Guid.NewGuid().ToString("D"),
                Guid.NewGuid(),
                "TestWizard",
                "127.0.0.1",
                "snapshot-consistency-tests",
                Time,
                Clock,
                Microsoft.Extensions.Options.Options.Create(Options));
            var harness = new SessionHarness(this, socket, session);
            if (startSendLoop)
            {
                harness.StartSendLoop();
            }

            return harness;
        }

        public PlayerRuntimeState CreateJoinedPlayer(string playerId, Vector2 position, RealtimeSession? session = null, string instanceId = "d_0_0:i0")
        {
            var player = new PlayerRuntimeState
            {
                PlayerId = session?.PlayerId ?? playerId,
                AccountId = Guid.NewGuid(),
                DisplayName = playerId,
                District = DistrictKey.Default,
                InstanceId = instanceId,
                Position = position,
                JoinedWorld = true,
                ActiveSession = session,
                ForceFullSnapshot = true,
                SeenSnowChunks = new SnowVersionTracker(Options.PlayerSnowChunkTrackingCapacity),
            };
            Simulation.RegisterPlayer(player);
            return player;
        }

        public void Dispose()
        {
            Metrics.Dispose();
            _meterFactory.Dispose();
        }
    }

    private sealed class SessionHarness(RealtimeTestContext context, RecordingWebSocket socket, RealtimeSession session) : IAsyncDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private Task? _sendTask;

        public RecordingWebSocket Socket { get; } = socket;
        public RealtimeSession Session { get; } = session;

        public void StartSendLoop() =>
            _sendTask ??= Task.Run(() => Session.RunSendLoopAsync(context.Metrics, NullLogger<RealtimeSession>.Instance, _cts.Token));

        public async Task<Envelope> ReadNextAsync()
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            cts.CancelAfter(TestTimeout);
            var bytes = await Socket.Frames.ReadAsync(cts.Token);
            return Envelope.Parser.ParseFrom(bytes);
        }

        public async Task<List<Envelope>> ReadUntilPongNonceAsync(ulong nonce)
        {
            var received = new List<Envelope>();
            while (true)
            {
                var envelope = await ReadNextAsync();
                if (envelope.Type == MessageType.Pong && Pong.Parser.ParseFrom(envelope.Payload).Nonce == nonce)
                {
                    return received;
                }

                received.Add(envelope);
            }
        }

        public async ValueTask DisposeAsync()
        {
            _cts.Cancel();
            if (_sendTask is not null)
            {
                try
                {
                    await _sendTask;
                }
                catch (OperationCanceledException)
                {
                }
            }

            await Session.DisposeAsync();
            _cts.Dispose();
        }
    }

    private sealed class RecordingWebSocket : WebSocket
    {
        private readonly Channel<byte[]> _frames = Channel.CreateUnbounded<byte[]>();
        private WebSocketState _state = WebSocketState.Open;

        public ChannelReader<byte[]> Frames => _frames.Reader;
        public WebSocketCloseStatus? LastCloseStatus { get; private set; }
        public string? LastCloseDescription { get; private set; }
        public override WebSocketCloseStatus? CloseStatus => LastCloseStatus;
        public override string? CloseStatusDescription => LastCloseDescription;
        public override WebSocketState State => _state;
        public override string? SubProtocol => null;

        public override void Abort() => _state = WebSocketState.Aborted;

        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            LastCloseStatus = closeStatus;
            LastCloseDescription = statusDescription;
            _state = WebSocketState.Closed;
            return Task.CompletedTask;
        }

        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            LastCloseStatus = closeStatus;
            LastCloseDescription = statusDescription;
            _state = WebSocketState.CloseSent;
            return Task.CompletedTask;
        }

        public override void Dispose() => _state = WebSocketState.Closed;

        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken) =>
            Task.FromResult(new WebSocketReceiveResult(0, WebSocketMessageType.Close, true));

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken) =>
            SendAsync(buffer.AsMemory(), messageType, endOfMessage, cancellationToken).AsTask();

        public override ValueTask SendAsync(ReadOnlyMemory<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            _frames.Writer.TryWrite(buffer.ToArray());
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TestMeterFactory : IMeterFactory
    {
        public Meter Create(MeterOptions options) => new(options);
        public void Dispose() { }
    }

    private sealed class StubMiniGameClock : IMiniGameClock
    {
        public DateTimeOffset UtcNow => new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        public long ServerTick => 0;
    }

    private sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        private long _timestamp;

        public override DateTimeOffset GetUtcNow() => _now;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref _timestamp);

        public void Advance(TimeSpan delta)
        {
            _now += delta;
            Interlocked.Add(ref _timestamp, delta.Ticks);
        }
    }
}
