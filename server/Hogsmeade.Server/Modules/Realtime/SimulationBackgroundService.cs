using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Threading.Channels;
using Hogsmeade.Contracts;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.MiniGames;
using Hogsmeade.Server.Modules.Progression;
using Hogsmeade.Server.Modules.World;
using Hogsmeade.Server.Persistence.Stores;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Realtime;

public sealed class SimulationBackgroundService(
    IWorldDirector worldDirector,
    IMiniGameManager miniGameManager,
    IEconomyService economy,
    WorldChunkCache chunkCache,
    SimulationClock clock,
    RealtimeMetrics metrics,
    TimeProvider timeProvider,
    IOptions<RealtimeOptions> options,
    IOptions<WorldOptions> worldOptions,
    ILogger<SimulationBackgroundService> logger,
    IAccountCosmeticsNotifier? cosmeticsNotifier = null,
    IShopCatalog? catalog = null,
    IAccountManaNotifier? manaNotifier = null) : BackgroundService
{
    public const long RegularEnemyRespawnMs = 900_000;
    public const int LootDropChancePercent = 90;
    public const int LootPotionChancePercent = 75;
    public const long LootLifetimeMs = 600_000;
    public const long DownedRespawnMs = 3_000;
    public const int DownedHealthPercent = 20;
    public const double ShieldDamageReduction = 0.5;
    public const double EnemyPlayerDamageMultiplier = 0.5;
    public const int SpawnPointsPerChunk = 64;
    public const int MobsPerChunkMin = 30;
    public const int MobsPerChunkMax = 50;

    private const int SpawnGridSide = 8;

    private static readonly bool EnemySpawningEnabled = true;
    private const int EnemySpawnChunkRadius = 2;
    private const float EnemySpawnRadiusPx = 18f;
    private const float BossSpawnRadiusPx = 26f;

    // Boss arenas: forest bosses deep in the forest, castle bosses deep in the
    // ruins; the chimera guards a castle chunk on the forest boundary.
    private const int ForestHeartChunkX = -4;
    private const int ForestHeartChunkY = -4;
    private const int WebThicketMotherChunkX = 4;
    private const int WebThicketMotherChunkY = -4;
    private const int CastellanChunkX = 0;
    private const int CastellanChunkY = -4;
    private const int EmptyHallsKingChunkX = 0;
    private const int EmptyHallsKingChunkY = 4;
    private const int CitadelChimeraChunkX = -3;
    private const int CitadelChimeraChunkY = -1;

    private static readonly Vector2[] RegularSpawnOffsets =
    [
        Vector2.Zero,
        new Vector2(160f, 0f),
        new Vector2(-160f, 0f),
        new Vector2(0f, 160f),
        new Vector2(0f, -160f),
        new Vector2(256f, 256f),
        new Vector2(-256f, -256f),
    ];

    [ThreadStatic]
    private static List<CollisionRect>? _scratchColliders;

    [ThreadStatic]
    private static List<string>? _scratchHitOwners;

    private readonly RealtimeOptions _options = options.Value;
    private readonly ulong _snapshotAckGraceTicks = ComputeSnapshotAckGraceTicks(options.Value.SnapshotAckGraceSeconds);
    private readonly ConcurrentDictionary<string, PlayerRuntimeState> _players = new(StringComparer.Ordinal);
    private IDisposable? _cosmeticsSubscription;
    private IDisposable? _manaSubscription;
    private readonly ConcurrentDictionary<string, InstanceSimulation> _instances = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, MiniGameCompletion> _settledMiniGames = new(StringComparer.Ordinal);
    private readonly Channel<Func<CancellationToken, Task>> _ioQueue = Channel.CreateUnbounded<Func<CancellationToken, Task>>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly Channel<ulong> _snapshotTicks = Channel.CreateBounded<ulong>(new BoundedChannelOptions(1)
    {
        SingleReader = true,
        SingleWriter = true,
        FullMode = BoundedChannelFullMode.Wait,
    });
    private readonly object _snowRestoreGate = new();
    private List<RestoredSnowUpdate> _recentSnowRestores = new();
    private long _lastTickCompletedUnixMs;
    private int _activePlayerCount;

    public SimulationClock Clock => clock;
    public IEnumerable<PlayerRuntimeState> Players => _players.Values;
    public long LastTickCompletedAtUnixMs => Interlocked.Read(ref _lastTickCompletedUnixMs);

    public PlayerRuntimeState? GetPlayer(string playerId) => _players.GetValueOrDefault(playerId);

    public BotHostPresenceCount CountActivePlayers(IReadOnlySet<string> syntheticBotPlayerIds) =>
        BotHostPresenceCounter.Count(_players.Keys, syntheticBotPlayerIds);

    public bool IsMiniGameSettled(string matchId) => _settledMiniGames.ContainsKey(matchId);

    public bool TryGetInstance(string instanceId, out InstanceSimulation instance) =>
        _instances.TryGetValue(instanceId, out instance!);

    public InstanceSimulation GetOrCreateInstance(string instanceId, DistrictKey district) =>
        _instances.GetOrAdd(instanceId, id => new InstanceSimulation(id, district));

    public void EnqueueIo(Func<CancellationToken, Task> work)
    {
        if (!_ioQueue.Writer.TryWrite(work))
        {
            logger.LogWarning("Realtime I/O queue is closed; dropped background work item.");
        }
    }

    public void RegisterPlayer(PlayerRuntimeState player)
    {
        EnsureCosmeticsSubscription();
        EnsureManaSubscription();
        _players[player.PlayerId] = player;
        AttachToInstance(player);
        Interlocked.Increment(ref _activePlayerCount);
    }

    public PlayerRuntimeState GetOrCreatePlayerFromWorld(RealtimeSession session, PlayerWorldState worldState)
    {
        EnsureCosmeticsSubscription();
        EnsureManaSubscription();
        var created = false;
        var player = _players.GetOrAdd(session.PlayerId, _ =>
        {
            created = true;
            return new PlayerRuntimeState
            {
                PlayerId = session.PlayerId,
                AccountId = session.AccountId,
                DisplayName = session.DisplayName,
                District = worldState.District,
                InstanceId = worldState.InstanceId,
                InteriorId = worldState.InteriorId ?? string.Empty,
                Position = worldState.Position,
                FencingSessionId = worldState.FencingSessionId,
                LastSafeDistrict = worldState.LastSafeDistrict,
                LastSafeInstanceId = worldState.LastSafeInstanceId,
                LastSafePosition = worldState.LastSafePosition,
                LastSafeInteriorId = worldState.LastSafeInteriorId ?? string.Empty,
                JoinedWorld = true,
                ActiveSession = session,
                ForceFullSnapshot = true,
                SeenSnowChunks = new SnowVersionTracker(_options.PlayerSnowChunkTrackingCapacity),
            };
        });

        if (created)
        {
            metrics.PlayersJoined.Add(1);
            AttachToInstance(player);
            Interlocked.Increment(ref _activePlayerCount);
        }

        return player;
    }

    private void AttachToInstance(PlayerRuntimeState player)
    {
        var instance = GetOrCreateInstance(player.InstanceId, player.District);
        using (LockOrderGuard.EnterInstance(instance.Gate))
        {
            instance.Members[player.PlayerId] = player;
        }

        instance.MarkMembershipDirty();
    }

    private void EnsureCosmeticsSubscription()
    {
        if (_cosmeticsSubscription is not null || cosmeticsNotifier is null)
        {
            return;
        }

        // C# field initializers cannot capture 'this'; subscribe once before any player is added.
        var subscription = cosmeticsNotifier.Subscribe(
            (accountId, equipped) => UpdatePlayerAppearance(accountId, equipped, catalog));
        if (Interlocked.CompareExchange(ref _cosmeticsSubscription, subscription, null) is not null)
        {
            subscription.Dispose();
        }
    }

    private void EnsureManaSubscription()
    {
        if (_manaSubscription is not null || manaNotifier is null)
        {
            return;
        }

        // C# field initializers cannot capture 'this'; subscribe once before any player is added.
        var subscription = manaNotifier.Subscribe(
            (accountId, mana) => UpdatePlayerMana(accountId, mana));
        if (Interlocked.CompareExchange(ref _manaSubscription, subscription, null) is not null)
        {
            subscription.Dispose();
        }
    }

    private void UpdatePlayerAppearance(Guid accountId, IReadOnlyDictionary<string, string> equipped, IShopCatalog? catalog)
    {
        var resolved = PlayerAppearanceResolver.Resolve(equipped, catalog);
        if (!_players.TryGetValue(accountId.ToString("D"), out var player))
        {
            foreach (var candidate in _players.Values)
            {
                if (candidate.AccountId == accountId)
                {
                    player = candidate;
                    break;
                }
            }
        }

        if (player is null)
        {
            return;
        }

        RealtimeSession? capturedSession;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            resolved.WandId = player.ActiveWandId;
            resolved.ModelId = player.Appearance.ModelId;
            player.Appearance = resolved;
            capturedSession = player.ActiveSession;
        }

        if (capturedSession is null)
        {
            return;
        }

        EnqueueIo(async ct =>
        {
            try
            {
                var mana = await economy.GetManaAsync(player.AccountId, ct).ConfigureAwait(false);
                RealtimeSession? activeSession;
                using (LockOrderGuard.EnterPlayer(player.Gate))
                {
                    player.ManaCurrent = mana.CurrentMana;
                    player.ManaMax = mana.MaxMana;
                    player.ManaRegenerationPercentPerMinute = mana.RegenerationPercentPerMinute;
                    activeSession = player.ActiveSession;
                }

                if (ReferenceEquals(activeSession, capturedSession))
                {
                    activeSession.Enqueue(MessageType.ManaState, mana.ToProto());
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to push mana state after cosmetics update for account {AccountId}.", accountId);
            }
        });
    }

    private void UpdatePlayerMana(Guid accountId, ManaStateDto mana)
    {
        if (!_players.TryGetValue(accountId.ToString("D"), out var player))
        {
            foreach (var candidate in _players.Values)
            {
                if (candidate.AccountId == accountId)
                {
                    player = candidate;
                    break;
                }
            }
        }

        if (player is null)
        {
            return;
        }

        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            player.ManaCurrent = mana.CurrentMana;
            player.ManaMax = mana.MaxMana;
            player.ManaRegenerationPercentPerMinute = mana.RegenerationPercentPerMinute;
        }
    }

    public void MarkPlayerSpaceChanged(PlayerRuntimeState player)
    {
        if (TryGetInstance(player.InstanceId, out var instance))
        {
            instance.MarkMembershipDirty();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        EnsureCosmeticsSubscription();
        EnsureManaSubscription();

        if (!_options.SimulationEnabled)
        {
            logger.LogInformation("Realtime simulation loop is disabled by configuration.");
            return;
        }

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, Math.Min(_options.MaxParallelInstances, Environment.ProcessorCount)),
            CancellationToken = stoppingToken,
        };

        var ioLoop = Task.Run(() => RunIoLoopAsync(stoppingToken), CancellationToken.None);
        var snapshotLoop = Task.Run(() => RunSnapshotLoopAsync(parallelOptions, stoppingToken), CancellationToken.None);
        var watchdogLoop = Task.Run(() => RunWatchdogAsync(stoppingToken), CancellationToken.None);

        var tickInterval = TimeSpan.FromSeconds(1.0 / ProtocolConstants.SimulationTickRateHz);
        var nextTickAt = timeProvider.GetUtcNow();
        var lastSnapshotTick = 0UL;
        var lastWeatherCheck = timeProvider.GetUtcNow();
        var lastFlushAt = timeProvider.GetUtcNow();
        var lastCheckpointAt = timeProvider.GetUtcNow();
        var lastWorldSyncAt = timeProvider.GetUtcNow();
        Volatile.Write(ref _lastTickCompletedUnixMs, timeProvider.GetUtcNow().ToUnixTimeMilliseconds());

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var now = timeProvider.GetUtcNow();
                if (now < nextTickAt)
                {
                    var delay = nextTickAt - now;
                    if (delay > TimeSpan.FromMilliseconds(2))
                    {
                        await Task.Delay(delay - TimeSpan.FromMilliseconds(1), timeProvider, stoppingToken).ConfigureAwait(false);
                    }
                    else
                    {
                        await Task.Yield();
                    }

                    continue;
                }

                var behind = now - nextTickAt;
                if (behind >= tickInterval)
                {
                    var missed = Math.Min(1000L, (long)Math.Floor(behind.TotalSeconds * ProtocolConstants.SimulationTickRateHz));
                    if (missed > 0)
                    {
                        metrics.SimulationMissedTicks.Add(missed);
                        nextTickAt += TimeSpan.FromTicks(tickInterval.Ticks * missed);
                    }
                }

                var started = Stopwatch.GetTimestamp();
                var tick = clock.Advance();
                try
                {
                    SimulateTick(tick, parallelOptions);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Unhandled error during simulation tick {ServerTick}", tick);
                }

                metrics.SimulationTickDurationMs.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                var completedAtMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
                Volatile.Write(ref _lastTickCompletedUnixMs, completedAtMs);
                metrics.ReportTickCompleted(completedAtMs);
                nextTickAt += tickInterval;

                var afterTick = timeProvider.GetUtcNow();
                if (tick % 2 == 0 && tick != lastSnapshotTick)
                {
                    lastSnapshotTick = tick;
                    if (_snapshotTicks.Reader.Count == 0)
                    {
                        _snapshotTicks.Writer.TryWrite(tick);
                    }

                    metrics.SetActivePlayers(Volatile.Read(ref _activePlayerCount));
                }

                if (afterTick - lastWorldSyncAt >= TimeSpan.FromMilliseconds(Math.Max(100, _options.WorldStateSyncIntervalMs)))
                {
                    lastWorldSyncAt = afterTick;
                    EnqueueIo(SyncDirtyPlayersToWorldAsync);
                }

                if (afterTick - lastWeatherCheck >= TimeSpan.FromSeconds(1))
                {
                    lastWeatherCheck = afterTick;
                    RestoreExpiredSnow();
                }

                if (afterTick - lastFlushAt >= TimeSpan.FromSeconds(Math.Max(1, _options.PersistenceFlushIntervalSeconds)))
                {
                    lastFlushAt = afterTick;
                    EnqueueIo(ct => chunkCache.FlushDirtySnowAsync(ct));
                }

                if (afterTick - lastCheckpointAt >= TimeSpan.FromSeconds(Math.Max(1, _options.CheckpointIntervalSeconds)))
                {
                    lastCheckpointAt = afterTick;
                    EnqueueIo(ct => SavePeriodicCheckpointsAsync(ct));
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            _snapshotTicks.Writer.TryComplete();
            _ioQueue.Writer.TryComplete();
            await Task.WhenAny(Task.WhenAll(snapshotLoop, ioLoop, watchdogLoop), Task.Delay(TimeSpan.FromSeconds(3), CancellationToken.None)).ConfigureAwait(false);
            await FlushAllOnShutdownAsync().ConfigureAwait(false);
        }
    }

    private void SimulateTick(ulong tick, ParallelOptions parallelOptions)
    {
        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        miniGameManager.Tick();
        DrainMiniGameCompletions();

        var instances = _instances.Values.ToArray();
        if (instances.Length == 1)
        {
            SimulateInstance(instances[0], tick, nowMs);
        }
        else if (instances.Length > 1)
        {
            Parallel.ForEach(instances, parallelOptions, instance => SimulateInstance(instance, tick, nowMs));
        }
    }

    private void SimulateInstance(InstanceSimulation instance, ulong tick, long nowMs)
    {
        var members = instance.RefreshMembersIfDirty();
        if (members.Length == 0)
        {
            return;
        }

        var dt = 1f / ProtocolConstants.SimulationTickRateHz;
        foreach (var player in members)
        {
            SimulatePlayer(player, dt, nowMs);
        }

        var spatial = instance.PublishSpatialSnapshot(members);
        StepSnowballs(instance, spatial, nowMs);
        StepEnemies(instance, spatial, tick, nowMs);
        StepLoot(instance, nowMs);

        foreach (var player in members)
        {
            StepClearSnow(player, tick, nowMs);
        }
    }

    private void SimulatePlayer(PlayerRuntimeState player, float dt, long nowMs)
    {
        string? seatToRelease = null;
        string? instanceToReleaseSeat = null;
        string? timedOutTransferId = null;
        ulong expiredFencing = 0;
        var expiredDisconnect = false;
        var respawned = false;
        double meditationRestorePercent = -1;
        Guid meditationAccountId = Guid.Empty;
        bool meditationCompleted = false;
        bool meditationInterrupted = false;
        string meditationEffectId = string.Empty;
        Vector2 meditationPosition = Vector2.Zero;

        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            if (!player.JoinedWorld)
            {
                return;
            }

            if (player.ActiveSession is null)
            {
                player.Velocity = Vector2.Zero;
                player.Moving = false;
                player.PendingInput = null;
                player.ActiveClearSnow = null;
                if (player.DisconnectedAtMs.HasValue
                    && nowMs - player.DisconnectedAtMs.Value >= TimeSpan.FromSeconds(Math.Max(1, _options.ReconnectGraceSeconds)).TotalMilliseconds)
                {
                    expiredFencing = player.FencingSessionId;
                    player.JoinedWorld = false;
                    expiredDisconnect = true;
                }
            }
            else if (player.PendingHandoff is { } handoff)
            {
                player.Velocity = Vector2.Zero;
                player.Moving = false;
                player.PendingInput = null;
                if (nowMs - handoff.StartedAtMs >= TimeSpan.FromSeconds(Math.Max(1, _options.HandoffTimeoutSeconds)).TotalMilliseconds)
                {
                    player.PendingHandoff = null;
                    timedOutTransferId = handoff.TransferId;
                }
            }
            else if (player.IsDowned)
            {
                player.Velocity = Vector2.Zero;
                player.Moving = false;
                player.PendingInput = null;
                player.MeditationStartedAtMs = -1;
                if (player.DownedAtMs > 0 && nowMs - player.DownedAtMs >= DownedRespawnMs)
                {
                    player.Position = WorldTopology.GetVillageSpawnPoint();
                    player.InteriorId = string.Empty;
                    player.SeatId = string.Empty;
                    player.Velocity = Vector2.Zero;
                    player.Moving = false;
                    player.HealthCurrent = player.HealthMax * DownedHealthPercent / 100.0;
                    player.DownedAtMs = 0;
                    player.ShieldUntilMs = 0;
                    player.NeedsWorldSync = true;
                    player.CheckpointDirty = true;
                    player.ForceFullSnapshot = true;
                    respawned = true;
                }
            }
            else
            {
                var input = player.PendingInput;
                if (input is not null && nowMs - player.LastInputAtMs > Math.Max(50, _options.InputHoldMs))
                {
                    player.PendingInput = null;
                    input = null;
                }

                var move = Vector2.Zero;
                if (input is not null)
                {
                    if (float.IsFinite(input.MoveX) && float.IsFinite(input.MoveY))
                    {
                        move = new Vector2(input.MoveX, input.MoveY);
                        if (move.LengthSquared() > 1f)
                        {
                            move = Vector2.Normalize(move);
                        }
                    }

                    if (Enum.IsDefined(input.Facing) && input.Facing != Direction.Unspecified)
                    {
                        player.Direction = input.Facing;
                    }
                    else if (move.LengthSquared() > 0.0001f)
                    {
                        player.Direction = MathF.Abs(move.X) >= MathF.Abs(move.Y)
                            ? (move.X >= 0 ? Direction.Right : Direction.Left)
                            : (move.Y >= 0 ? Direction.Down : Direction.Up);
                    }

                    player.LastProcessedInputSeq = Math.Max(player.LastProcessedInputSeq, input.InputSeq);
                }

                if (move.LengthSquared() <= 0.0001f)
                {
                    player.Velocity = Vector2.Zero;
                    player.Moving = false;
                }
                else
                {
                    if (!string.IsNullOrEmpty(player.SeatId))
                    {
                        seatToRelease = player.SeatId;
                        instanceToReleaseSeat = player.InstanceId;
                        player.SeatId = string.Empty;
                    }

                    player.ActiveClearSnow = null;
                    var speed = ComputeMoveSpeed(_options.MoveSpeedPxPerSecond, player.BroomActive, player.Appearance.BroomId);
                    var desiredDelta = move * (speed * dt);
                    var newPosition = MovePlayerWithCollisions(player, desiredDelta);

                    if (string.IsNullOrEmpty(player.InteriorId))
                    {
                        newPosition = ClampToWorldBounds(newPosition, player.Position);
                    }

                    var actualDelta = WorldTopology.DeltaBetween(player.Position, newPosition);
                    if (actualDelta != Vector2.Zero)
                    {
                        player.Position = newPosition;
                        player.CheckpointDirty = true;
                        player.NeedsWorldSync = true;
                    }

                    var teleported = actualDelta.LengthSquared() > WorldMath.ChunkSizePx * WorldMath.ChunkSizePx;
                    player.Velocity = teleported ? Vector2.Zero : actualDelta / dt;
                    player.Moving = actualDelta.LengthSquared() > 0.0001f;
                }
            }

            if (player.JoinedWorld && player.PendingHandoff is null && !player.IsDowned && player.PushRemainingPx > 0.01f)
            {
                var step = Math.Min(player.PushRemainingPx, player.PushSpeedPxPerSecond * dt);
                var pushed = MovePlayerWithCollisions(player, player.PushDirection * step);
                if (string.IsNullOrEmpty(player.InteriorId))
                {
                    pushed = ClampToWorldBounds(pushed, player.Position);
                }

                var actualPush = WorldTopology.DeltaBetween(player.Position, pushed);
                if (actualPush.LengthSquared() <= 0.0001f)
                {
                    player.PushRemainingPx = 0f;
                }
                else if (actualPush.LengthSquared() > WorldMath.ChunkSizePx * WorldMath.ChunkSizePx)
                {
                    player.Position = pushed;
                    player.Velocity = Vector2.Zero;
                    player.PushRemainingPx = 0f;
                    player.Moving = true;
                    player.CheckpointDirty = true;
                    player.NeedsWorldSync = true;
                }
                else
                {
                    player.Position = pushed;
                    player.PushRemainingPx = Math.Max(0f, player.PushRemainingPx - actualPush.Length());
                    player.Velocity += actualPush / dt;
                    player.Moving = true;
                    player.CheckpointDirty = true;
                    player.NeedsWorldSync = true;
                }
            }

            if (player.MeditationStartedAtMs >= 0 && player.PendingHandoff is null && !player.IsDowned)
            {
                var totalMs = Math.Max(1L, player.MeditationEndsAtMs - player.MeditationStartedAtMs);
                var progress = Math.Clamp((nowMs - player.MeditationStartedAtMs) / (double)totalMs, 0.0, 1.0);
                var moved = Vector2.DistanceSquared(player.Position, player.MeditationOrigin) > 0.5f;
                var damaged = player.HealthCurrent < player.MeditationHealthAtStart - 0.01;
                if (moved || damaged || nowMs >= player.MeditationEndsAtMs)
                {
                    var completed = nowMs >= player.MeditationEndsAtMs;
                    player.MeditationStartedAtMs = -1;
                    player.MeditationEndsAtMs = -1;
                    player.NeedsWorldSync = true;
                    player.CheckpointDirty = true;
                    var missingFraction = player.ManaMax > 0
                        ? Math.Clamp((player.ManaMax - player.MeditationManaAtStart) / player.ManaMax, 0.0, 1.0)
                        : 0.0;
                    if (completed && !damaged)
                    {
                        // The last interpolated tick lands just below the maximum.
                        player.HealthCurrent = player.HealthMax;
                    }

                    meditationRestorePercent = (completed ? 1.0 : progress) * missingFraction * 100.0;
                    meditationAccountId = player.AccountId;
                    meditationCompleted = completed;
                    if (!completed && player.MeditationEffectId.Length > 0)
                    {
                        meditationInterrupted = true;
                        meditationEffectId = player.MeditationEffectId;
                        meditationPosition = player.Position;
                    }
                }
                else
                {
                    player.ManaCurrent = Math.Min(player.ManaMax, player.MeditationManaAtStart + (player.ManaMax - player.MeditationManaAtStart) * progress);
                    player.HealthCurrent = Math.Min(player.HealthMax, player.MeditationHealthAtStart + (player.HealthMax - player.MeditationHealthAtStart) * progress);
                    player.NeedsWorldSync = true;
                    player.CheckpointDirty = true;
                }
            }
        }

        if (respawned)
        {
            using (LockOrderGuard.EnterSnapshot(player.SnapshotGate))
            {
                player.KnownPlayers.Clear();
                player.LastSentPlayers.Clear();
                player.KnownSnowballs.Clear();
                player.KnownEnemies.Clear();
                player.KnownLoot.Clear();
                player.SeenSnowChunks.Clear();
                player.ForceFullSnapshot = true;
            }

            MarkPlayerSpaceChanged(player);
        }

        if (seatToRelease is not null && instanceToReleaseSeat is not null)
        {
            RemoveSeatOccupancy(player.PlayerId, instanceToReleaseSeat, seatToRelease);
        }

        if (timedOutTransferId is not null)
        {
            EnqueueIo(ct => AbortHandoffAndRestoreAsync(player.PlayerId, timedOutTransferId, "Handoff timed out.", ct));
        }

        if (expiredDisconnect)
        {
            EnqueueIo(ct => RemoveExpiredPlayerAsync(player.PlayerId, expiredFencing, ct));
        }

        if (meditationRestorePercent >= 0)
        {
            if (meditationInterrupted && meditationEffectId.Length > 0)
            {
                player.ActiveSession?.Enqueue(MessageType.SpellEffect, new SpellEffect
                {
                    EffectId = meditationEffectId,
                    OwnerPlayerId = player.PlayerId,
                    SpellId = "meditation",
                    EffectKey = "meditation",
                    TargetPlayerId = player.PlayerId,
                    Position = new Vec2 { X = meditationPosition.X, Y = meditationPosition.Y },
                    ExpiresAtUnixMs = nowMs - 1000,
                });
            }
            SendActionResult(
                player,
                string.Empty,
                0,
                meditationCompleted,
                ErrorCode.Unspecified,
                meditationCompleted
                    ? "Медитация завершена: мана и здоровье восстановлены."
                    : "Медитация прервана.");
            var accountId = meditationAccountId;
            var percent = meditationRestorePercent;
            var capturedSession = player.ActiveSession;
            EnqueueIo(async ct =>
            {
                try
                {
                    var mana = await economy.RestoreManaAsync(accountId, percent, ct).ConfigureAwait(false);
                    using (LockOrderGuard.EnterPlayer(player.Gate))
                    {
                        player.ManaCurrent = mana.CurrentMana;
                        player.ManaMax = mana.MaxMana;
                        player.ManaRegenerationPercentPerMinute = mana.RegenerationPercentPerMinute;
                    }
                    var activeSession = player.ActiveSession;
                    if (activeSession is not null && ReferenceEquals(activeSession, capturedSession))
                    {
                        activeSession.Enqueue(MessageType.ManaState, mana.ToProto());
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Meditation mana restore failed for player {PlayerId}.", player.PlayerId);
                }
            });
        }
    }

    private Vector2 MovePlayerWithCollisions(PlayerRuntimeState player, Vector2 desiredDelta)
    {
        if (string.IsNullOrEmpty(player.InteriorId))
        {
            _scratchColliders ??= new List<CollisionRect>(16);
            return chunkCache.MoveCircleOutdoor(player.Position, desiredDelta, _options.PlayerRadiusPx, _scratchColliders);
        }

        var colliders = chunkCache.GetInteriorColliders(player.InteriorId);
        return WorldCollision.MoveCircle(player.Position, desiredDelta, _options.PlayerRadiusPx, colliders);
    }

    private void StepClearSnow(PlayerRuntimeState player, ulong tick, long nowMs)
    {
        ClearSnowHold? hold;
        Vector2 playerPos;
        string interiorId;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            if (player.ActiveClearSnow is null)
            {
                return;
            }

            hold = player.ActiveClearSnow;
            playerPos = player.Position;
            interiorId = player.InteriorId;
        }

        var tileCenter = GetTileCenter(hold.ChunkX, hold.ChunkY, hold.LocalX, hold.LocalY);
        var baseChunk = chunkCache.GetBaseChunk(hold.ChunkX, hold.ChunkY);
        if (!string.IsNullOrEmpty(interiorId)
            || Vector2.Distance(playerPos, tileCenter) > _options.SnowClearRangePx
            || !SnowRules.IsSnowEligibleTile(baseChunk, hold.LocalX, hold.LocalY)
            || chunkCache.ResolveSnowState(hold.ChunkX, hold.ChunkY, hold.LocalX, hold.LocalY, nowMs) != SnowTileState.Deep)
        {
            using (LockOrderGuard.EnterPlayer(player.Gate))
            {
                if (ReferenceEquals(player.ActiveClearSnow, hold) || Equals(player.ActiveClearSnow, hold))
                {
                    player.ActiveClearSnow = null;
                }
            }

            SendActionResult(player, string.Empty, hold.InputSeq, false, ErrorCode.Conflict, "Расчистка снега прервана.");
            return;
        }

        if (nowMs - hold.StartedAtMs < (long)Math.Ceiling(_options.SnowClearHoldSeconds * 1000.0))
        {
            return;
        }

        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            if (Equals(player.ActiveClearSnow, hold))
            {
                player.ActiveClearSnow = null;
            }
        }

        var cycle = chunkCache.GetNextSnowCycle(hold.ChunkX, hold.ChunkY, hold.LocalX, hold.LocalY);
        var restoreAfterMs = _options.SnowRestoreSeconds > 0 ? nowMs + (long)TimeSpan.FromSeconds(_options.SnowRestoreSeconds).TotalMilliseconds : 0;
        var delta = new SnowDelta
        {
            Tile = new TileCoord { X = hold.LocalX, Y = hold.LocalY },
            State = SnowTileState.Cleared,
            ClearedPermyriad = 10000,
            UpdatedServerTick = tick,
            RestoreAfterUnixMs = restoreAfterMs,
            ChunkX = hold.ChunkX,
            ChunkY = hold.ChunkY,
        };
        chunkCache.ApplySnowDelta(hold.ChunkX, hold.ChunkY, delta);

        EnqueueIo(async ct =>
        {
            var wallet = await economy.GetWalletAsync(player.AccountId, ct).ConfigureAwait(false);
            string message = "Снег расчищен.";
            var tileKey = (hold.ChunkX, hold.ChunkY, hold.LocalX * WorldMath.ChunkSizeTiles + hold.LocalY);
            bool alreadyRewarded;
            long lastRewardAtMs;
            using (LockOrderGuard.EnterPlayer(player.Gate))
            {
                alreadyRewarded = player.ClearedTileCycles.TryGetValue(tileKey, out var rewardedCycle) && rewardedCycle == cycle;
                lastRewardAtMs = player.LastSnowRewardAtMs;
            }

            var cooldownMs = (long)(Math.Max(0, _options.SnowClearRewardCooldownSeconds) * 1000.0);
            var cooldownActive = lastRewardAtMs >= 0 && nowMs - lastRewardAtMs < cooldownMs;

            if (_options.SnowClearRewardTickets > 0 && !alreadyRewarded && !cooldownActive)
            {
                var idempotencyKey = $"snow-clear:{chunkCache.WorldSeed}:{hold.ChunkX}:{hold.ChunkY}:{hold.LocalX}:{hold.LocalY}:{cycle}";
                var award = await economy.AwardTicketsAsync(
                    player.AccountId,
                    new AwardTicketsRequestDto(
                        _options.SnowClearRewardTickets,
                        "snow_clear",
                        idempotencyKey,
                        $"tile:{hold.ChunkX}:{hold.ChunkY}:{hold.LocalX}:{hold.LocalY}"),
                    ct).ConfigureAwait(false);

                if (award.Success)
                {
                    using (LockOrderGuard.EnterPlayer(player.Gate))
                    {
                        player.ClearedTileCycles[tileKey] = cycle;
                        player.LastSnowRewardAtMs = nowMs;
                    }

                    wallet = award.Wallet;
                    message = $"Снег расчищен (+{award.TicketsAwarded} {FormatTicketsWord(award.TicketsAwarded)}).";
                }
            }
            else if (cooldownActive && !alreadyRewarded)
            {
                message = "Снег расчищен (награда на перезарядке).";
            }

            SendActionResult(player, string.Empty, hold.InputSeq, true, ErrorCode.Unspecified, message, wallet.ToProto(tick));
        });
    }

    private void StepSnowballs(InstanceSimulation instance, PlayerSpatialSnapshot[] spatial, long nowMs)
    {
        _scratchHitOwners ??= new List<string>(8);
        _scratchHitOwners.Clear();
        var hits = 0;

        using (LockOrderGuard.EnterInstance(instance.Gate))
        {
            for (var i = instance.Snowballs.Count - 1; i >= 0; i--)
            {
                var snowball = instance.Snowballs[i];
                if (nowMs >= snowball.ExpiresAtMs)
                {
                    instance.Snowballs.RemoveAt(i);
                    continue;
                }

                var next = snowball.Position + snowball.Velocity * (1f / ProtocolConstants.SimulationTickRateHz);
                var free = string.IsNullOrEmpty(snowball.InteriorId)
                    ? chunkCache.IsCircleFreeOutdoor(next, snowball.Radius)
                    : WorldCollision.IsCircleFree(next, snowball.Radius, chunkCache.GetInteriorColliders(snowball.InteriorId));

                if (!free)
                {
                    instance.Snowballs.RemoveAt(i);
                    continue;
                }

                snowball.Position = next;
                var combinedRadius = snowball.Radius + _options.PlayerRadiusPx;
                var combinedRadiusSq = combinedRadius * combinedRadius;
                var hit = false;
                foreach (var entry in spatial)
                {
                    if (entry.PlayerId.Length == 0
                        || string.Equals(entry.PlayerId, snowball.OwnerPlayerId, StringComparison.Ordinal)
                        || !string.Equals(entry.InteriorId, snowball.InteriorId, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (Vector2.DistanceSquared(entry.Position, next) <= combinedRadiusSq)
                    {
                        hit = true;
                        break;
                    }
                }

                if (hit)
                {
                    _scratchHitOwners.Add(snowball.OwnerPlayerId);
                    hits++;
                    instance.Snowballs.RemoveAt(i);
                }
            }
        }

        for (var i = 0; i < _scratchHitOwners.Count; i++)
        {
            if (_players.TryGetValue(_scratchHitOwners[i], out var owner))
            {
                using (LockOrderGuard.EnterPlayer(owner.Gate))
                {
                    owner.SnowballHits++;
                    owner.CheckpointDirty = true;
                    owner.NeedsWorldSync = true;
                }
            }
        }

        if (hits > 0)
        {
            metrics.SnowballHits.Add(hits);
        }
    }

    private void StepEnemies(InstanceSimulation instance, PlayerSpatialSnapshot[] spatial, ulong tick, long nowMs)
    {
        var targets = new List<EnemyTargetSnapshot>(spatial.Length);
        var playerChunks = new HashSet<(int ChunkX, int ChunkY)>();
        foreach (var entry in spatial)
        {
            if (entry.PlayerId.Length == 0 || entry.InteriorId.Length != 0)
            {
                continue;
            }

            bool downed;
            using (LockOrderGuard.EnterPlayer(entry.Player.Gate))
            {
                downed = entry.Player.IsDowned;
            }

            if (downed)
            {
                continue;
            }

            targets.Add(new EnemyTargetSnapshot(entry.PlayerId, entry.Position));
            var (chunkX, chunkY) = WorldMath.ChunkFromWorld(entry.Position.X, entry.Position.Y);
            playerChunks.Add((chunkX, chunkY));
        }

        var dt = 1f / ProtocolConstants.SimulationTickRateHz;
        using (LockOrderGuard.EnterInstance(instance.Gate))
        {
            EnsureNearbyEnemiesInitialized(instance, tick, playerChunks);
            foreach (var enemy in instance.Enemies.Values)
            {
                var hitPlayerId = EnemySimulation.Step(
                    enemy,
                    targets,
                    (position, delta) =>
                    {
                        _scratchColliders ??= new List<CollisionRect>(16);
                        var next = chunkCache.MoveCircleOutdoor(position, delta, 18f, _scratchColliders);
                        return ClampToWorldBounds(next, position);
                    },
                    dt,
                    nowMs,
                    tick);

                if (hitPlayerId is not null && _players.TryGetValue(hitPlayerId, out var target))
                {
                    using (LockOrderGuard.EnterPlayer(target.Gate))
                    {
                        if (target.HealthCurrent <= 0)
                        {
                            continue;
                        }

                        var shieldReduction = 0.0;
                        if (nowMs < target.ShieldUntilMs)
                        {
                            var shieldBonus = ProgressionRules.GetBonuses(target.Level).ShieldDamageReductionBonus;
                            if (double.IsFinite(shieldBonus))
                            {
                                shieldReduction = Math.Clamp(ShieldDamageReduction + shieldBonus, 0.0, 1.0);
                            }
                            else
                            {
                                shieldReduction = Math.Clamp(ShieldDamageReduction, 0.0, 1.0);
                            }
                        }

                        var amount = enemy.Definition.AttackDamage * EnemyPlayerDamageMultiplier
                            * (1.0 - shieldReduction);
                        target.HealthCurrent = Math.Max(0.0, target.HealthCurrent - amount);
                        if (target.HealthCurrent <= 0)
                        {
                            target.DownedAtMs = nowMs;
                            target.Velocity = Vector2.Zero;
                            target.Moving = false;
                            target.PendingInput = null;
                            target.ActiveClearSnow = null;
                        }

                        target.CheckpointDirty = true;
                        target.NeedsWorldSync = true;
                    }
                }
            }

            var deadToRemove = new List<EnemyRuntimeState>();
            foreach (var enemy in instance.Enemies.Values)
            {
                if (enemy.Animation == EnemyAnimation.Death && nowMs - enemy.DeadAtMs >= EnemySimulation.DeathAnimationMs)
                {
                    deadToRemove.Add(enemy);
                }
            }

            foreach (var enemy in deadToRemove)
            {
                instance.Enemies.Remove(enemy.EnemyId);
                instance.PendingEnemyRespawns.Add(enemy);
            }

            for (var i = instance.PendingEnemyRespawns.Count - 1; i >= 0; i--)
            {
                var enemy = instance.PendingEnemyRespawns[i];
                if (nowMs - enemy.DeadAtMs >= enemy.Definition.RespawnMs)
                {
                    instance.PendingEnemyRespawns.RemoveAt(i);
                    EnemySimulation.Respawn(enemy, tick);
                    instance.Enemies[enemy.EnemyId] = enemy;
                }
            }
        }
    }

    private void StepLoot(InstanceSimulation instance, long nowMs)
    {
        using (LockOrderGuard.EnterInstance(instance.Gate))
        {
            if (instance.Loot.Count == 0)
            {
                return;
            }

            List<string>? expired = null;
            foreach (var (lootId, loot) in instance.Loot)
            {
                if (loot.ExpiresAtMs <= nowMs)
                {
                    (expired ??= new List<string>()).Add(lootId);
                }
            }

            if (expired is null)
            {
                return;
            }

            foreach (var lootId in expired)
            {
                instance.Loot.Remove(lootId);
            }
        }
    }

    private void EnsureNearbyEnemiesInitialized(
        InstanceSimulation instance,
        ulong tick,
        IEnumerable<(int ChunkX, int ChunkY)> playerChunks)
    {
        if (!EnemySpawningEnabled)
        {
            return;
        }

        var targetChunks = new HashSet<(int ChunkX, int ChunkY)>();
        foreach (var (playerChunkX, playerChunkY) in playerChunks)
        {
            for (var dy = -EnemySpawnChunkRadius; dy <= EnemySpawnChunkRadius; dy++)
            {
                for (var dx = -EnemySpawnChunkRadius; dx <= EnemySpawnChunkRadius; dx++)
                {
                    targetChunks.Add((playerChunkX + dx, playerChunkY + dy));
                }
            }
        }

        var nextOrdinal = new Dictionary<(int ChunkX, int ChunkY), int>();
        foreach (var (chunkX, chunkY) in targetChunks)
        {
            var chunkKind = WorldTopology.GetChunkKind(chunkX, chunkY);
            if (chunkKind != WorldChunkKind.Forest && chunkKind != WorldChunkKind.CastleRuins)
            {
                continue;
            }

            if (!instance.EnemyChunksInitialized.Add((chunkX, chunkY)))
            {
                continue;
            }

            if (chunkKind == WorldChunkKind.Forest)
            {
                var kindIndex = WorldMath.FloorMod(chunkX + chunkY * 2, EnemyCatalog.ForestEnemyKinds.Length);
                var forestKind = EnemyCatalog.ForestEnemyKinds[kindIndex];
                SpawnRegularMobsInChunk(instance, forestKind, chunkX, chunkY, tick, nextOrdinal);
            }
            else
            {
                var kindIndex = WorldMath.FloorMod(chunkX * 2 + chunkY, EnemyCatalog.CastleEnemyKinds.Length);
                var castleKind = EnemyCatalog.CastleEnemyKinds[kindIndex];
                SpawnRegularMobsInChunk(instance, castleKind, chunkX, chunkY, tick, nextOrdinal);
            }

            if (TryGetBossKindForChunk(chunkX, chunkY) is { } bossKind)
            {
                SpawnEnemyGroup(
                    instance,
                    bossKind,
                    chunkX,
                    chunkY,
                    ChunkCenter(chunkX, chunkY),
                    RegularSpawnOffsets,
                    1,
                    tick,
                    nextOrdinal,
                    BossSpawnRadiusPx);
            }
        }
    }

    private static string? TryGetBossKindForChunk(int chunkX, int chunkY) =>
        (chunkX, chunkY) switch
        {
            (ForestHeartChunkX, ForestHeartChunkY) => EnemyCatalog.CursedForestHeartKind,
            (WebThicketMotherChunkX, WebThicketMotherChunkY) => EnemyCatalog.WebThicketMotherKind,
            (CastellanChunkX, CastellanChunkY) => EnemyCatalog.UnbendingCastellanKind,
            (EmptyHallsKingChunkX, EmptyHallsKingChunkY) => EnemyCatalog.EmptyHallsKingKind,
            (CitadelChimeraChunkX, CitadelChimeraChunkY) => EnemyCatalog.CitadelChimeraKind,
            _ => null,
        };

    private void SpawnRegularMobsInChunk(
        InstanceSimulation instance,
        string kind,
        int chunkX,
        int chunkY,
        ulong tick,
        Dictionary<(int ChunkX, int ChunkY), int> nextOrdinal)
    {
        var countSpread = MobsPerChunkMax - MobsPerChunkMin + 1;
        var mobCount = MobsPerChunkMin + (int)((uint)Math.Abs(chunkX * 31 + chunkY * 17) % countSpread);
        var cell = WorldMath.ChunkSizePx / (float)SpawnGridSide;
        var originX = chunkX * WorldMath.ChunkSizePx;
        var originY = chunkY * WorldMath.ChunkSizePx;
        var created = 0;
        for (var candidate = 0; candidate < SpawnPointsPerChunk && created < mobCount; candidate++)
        {
            var gridIndex = (candidate * 5) % SpawnPointsPerChunk;
            var col = gridIndex % SpawnGridSide;
            var row = gridIndex / SpawnGridSide;
            var spawn = new Vector2(
                originX + (col + 0.5f) * cell,
                originY + (row + 0.5f) * cell);
            if (!chunkCache.IsCircleFreeOutdoor(spawn, EnemySpawnRadiusPx))
            {
                continue;
            }

            var chunkKey = (chunkX, chunkY);
            var ordinal = nextOrdinal.TryGetValue(chunkKey, out var current) ? current : 0;
            var enemy = EnemySimulation.Create(kind, chunkX, chunkY, spawn, tick, ordinal);
            nextOrdinal[chunkKey] = ordinal + 1;
            if (!instance.Enemies.TryAdd(enemy.EnemyId, enemy))
            {
                logger.LogWarning(
                    "Skipped spawning {Kind} in chunk ({ChunkX}, {ChunkY}): duplicate enemy id {EnemyId}.",
                    kind,
                    chunkX,
                    chunkY,
                    enemy.EnemyId);
                continue;
            }

            created++;
        }

        if (created < mobCount)
        {
            logger.LogWarning(
                "Created {Created} of {Target} {Kind} enemies in chunk ({ChunkX}, {ChunkY}).",
                created,
                mobCount,
                kind,
                chunkX,
                chunkY);
        }
    }

    private static Vector2 ChunkCenter(int chunkX, int chunkY) =>
        new((chunkX + 0.5f) * WorldMath.ChunkSizePx, (chunkY + 0.5f) * WorldMath.ChunkSizePx);

    private void SpawnEnemyGroup(
        InstanceSimulation instance,
        string kind,
        int chunkX,
        int chunkY,
        Vector2 center,
        IEnumerable<Vector2> offsets,
        int targetCount,
        ulong tick,
        Dictionary<(int ChunkX, int ChunkY), int> nextOrdinal,
        float spawnRadius)
    {
        var created = 0;
        foreach (var offset in offsets)
        {
            if (created >= targetCount)
            {
                break;
            }

            var spawn = center + offset;
            if (!chunkCache.IsCircleFreeOutdoor(spawn, spawnRadius))
            {
                continue;
            }

            var chunkKey = (chunkX, chunkY);
            var ordinal = nextOrdinal.TryGetValue(chunkKey, out var current) ? current : 0;
            var enemy = EnemySimulation.Create(kind, chunkX, chunkY, spawn, tick, ordinal);
            nextOrdinal[chunkKey] = ordinal + 1;
            if (!instance.Enemies.TryAdd(enemy.EnemyId, enemy))
            {
                logger.LogWarning(
                    "Skipped spawning {Kind} in chunk ({ChunkX}, {ChunkY}): duplicate enemy id {EnemyId}.",
                    kind,
                    chunkX,
                    chunkY,
                    enemy.EnemyId);
                continue;
            }

            created++;
        }

        if (created < targetCount)
        {
            logger.LogWarning(
                "Created {Created} of {Target} {Kind} enemies in chunk ({ChunkX}, {ChunkY}).",
                created,
                targetCount,
                kind,
                chunkX,
                chunkY);
        }
    }

    private async Task RunSnapshotLoopAsync(ParallelOptions parallelOptions, CancellationToken stoppingToken)
    {
        await foreach (var tick in _snapshotTicks.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            var started = Stopwatch.GetTimestamp();
            try
            {
                var instances = _instances.Values.ToArray();
                if (instances.Length == 1)
                {
                    BuildInstanceSnapshots(instances[0], tick);
                }
                else if (instances.Length > 1)
                {
                    Parallel.ForEach(instances, parallelOptions, instance => BuildInstanceSnapshots(instance, tick));
                }

                BroadcastMiniGameStates(tick);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Snapshot broadcast pass failed at tick {ServerTick}", tick);
            }

            metrics.SimulationSnapshotDurationMs.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    internal static float ComputeMoveSpeed(float baseSpeed, bool broomActive, string? broomId = null) =>
        baseSpeed * (broomActive ? BroomSpeedCatalog.GetSpeedMultiplier(broomId) : 1f);

    internal static ulong ComputeSnapshotAckGraceTicks(double graceSeconds)
    {
        if (!double.IsFinite(graceSeconds) || graceSeconds <= 0)
        {
            return 2UL * ProtocolConstants.SimulationTickRateHz;
        }

        return (ulong)Math.Max(1L, (long)Math.Ceiling(Math.Min(graceSeconds, 3600.0) * ProtocolConstants.SimulationTickRateHz));
    }

    internal static bool IsSnapshotAckLagging(PlayerRuntimeState viewer, ulong graceTicks)
    {
        // Acks at or beyond the last sent snapshot tick are not lagging (also guards
        // against unsigned overflow from bogus far-future client acks).
        if (viewer.LastSnapshotTick == 0 || viewer.LastAckedSnapshotTick >= viewer.LastSnapshotTick)
        {
            return false;
        }

        return viewer.LastSnapshotTick - viewer.LastAckedSnapshotTick >= Math.Max(1UL, graceTicks);
    }

    internal void BuildInstanceSnapshots(InstanceSimulation instance, ulong tick)
    {
        var members = instance.RefreshMembersIfDirty();
        if (members.Length == 0)
        {
            return;
        }

        var groups = instance.SpaceGroups;
        foreach (var group in groups.Values)
        {
            group.Clear();
        }

        foreach (var player in members)
        {
            string interior;
            bool joined;
            using (LockOrderGuard.EnterPlayer(player.Gate))
            {
                interior = player.InteriorId;
                joined = player.JoinedWorld;
            }

            if (!joined)
            {
                continue;
            }

            if (!groups.TryGetValue(interior, out var group))
            {
                group = new List<PlayerRuntimeState>();
                groups[interior] = group;
            }

            group.Add(player);
        }

        List<RestoredSnowUpdate> restores;
        lock (_snowRestoreGate)
        {
            restores = _recentSnowRestores;
        }

        foreach (var (interiorId, group) in groups)
        {
            if (group.Count == 0)
            {
                continue;
            }

            if (!instance.Grids.TryGetValue(interiorId, out var grid))
            {
                grid = new SpatialHashGrid(_options.AoiCellSizePx, _options.AoiRadiusPx);
                instance.Grids[interiorId] = grid;
            }

            if (!instance.SpaceMarkers.TryGetValue(interiorId, out var markers))
            {
                markers = new Dictionary<string, PlayerSnapshotMarker>(StringComparer.Ordinal);
                instance.SpaceMarkers[interiorId] = markers;
            }

            if (!instance.SpaceProtos.TryGetValue(interiorId, out var protos))
            {
                protos = new Dictionary<string, PlayerState>(StringComparer.Ordinal);
                instance.SpaceProtos[interiorId] = protos;
            }

            var groupIds = new HashSet<string>(group.Select(p => p.PlayerId), StringComparer.Ordinal);
            foreach (var staleId in markers.Keys.Where(id => !groupIds.Contains(id)).ToArray())
            {
                markers.Remove(staleId);
                protos.Remove(staleId);
            }

            grid.RemoveWhere(p => !groupIds.Contains(p.PlayerId));

            foreach (var player in group)
            {
                if (!protos.TryGetValue(player.PlayerId, out var proto))
                {
                    proto = new PlayerState();
                    protos[player.PlayerId] = proto;
                }

                using (LockOrderGuard.EnterPlayer(player.Gate))
                {
                    grid.Upsert(player, player.Position);
                    var marker = player.ToMarker();
                    if (!markers.TryGetValue(player.PlayerId, out var previous) || previous != marker)
                    {
                        markers[player.PlayerId] = marker;
                        player.WriteToProto(proto);
                    }
                }
            }

            List<SnowballRuntimeState> spaceSnowballs = new();
            List<EnemyRuntimeState> spaceEnemies = new();
            List<LootRuntimeState> spaceLoot = new();
            using (LockOrderGuard.EnterInstance(instance.Gate))
            {
                foreach (var snowball in instance.Snowballs)
                {
                    if (string.Equals(snowball.InteriorId, interiorId, StringComparison.Ordinal))
                    {
                        spaceSnowballs.Add(snowball);
                    }
                }

                if (interiorId.Length == 0)
                {
                    spaceEnemies.AddRange(instance.Enemies.Values);
                    spaceLoot.AddRange(instance.Loot.Values);
                }
            }

            foreach (var viewer in group)
            {
                Vector2 viewerPos;
                ulong processedSeq;
                RealtimeSession? session;
                using (LockOrderGuard.EnterPlayer(viewer.Gate))
                {
                    if (!viewer.JoinedWorld || viewer.ActiveSession is null)
                    {
                        continue;
                    }

                    viewerPos = viewer.Position;
                    processedSeq = viewer.LastProcessedInputSeq;
                    session = viewer.ActiveSession;
                }

                if (session.CloseInitiated)
                {
                    continue;
                }

                using (LockOrderGuard.EnterSnapshot(viewer.SnapshotGate))
                {
                    var ackLagging = IsSnapshotAckLagging(viewer, _snapshotAckGraceTicks);
                    var full = viewer.ForceFullSnapshot || ackLagging;
                    if (session.OutboundQueueDepth > _options.SlowConsumerQueueThreshold)
                    {
                        // Apply slow-consumer backpressure to full snapshots too: do not spend CPU
                        // building frames that would be dropped. Defer any pending/needed full resync
                        // until the queue drains without advancing ack or snapshot baselines.
                        if (full)
                        {
                            viewer.ForceFullSnapshot = true;
                        }

                        continue;
                    }

                    if (full)
                    {
                        // Start a fresh ack grace window from every full snapshot: a client that
                        // stops acking gets at most one forced full per grace window, and a bogus
                        // far-future ack baseline cannot get stuck.
                        viewer.LastAckedSnapshotTick = tick;
                    }

                    viewer.NearbyBuffer.Clear();
                    grid.QueryNearby(viewerPos, viewer.NearbyBuffer);
                    if (!grid.Contains(viewer))
                    {
                        viewer.NearbyBuffer.Add(viewer);
                    }

                    var snapshot = new Snapshot
                    {
                        BaseTick = full ? 0UL : viewer.LastSnapshotTick,
                        IsFull = full,
                        LastProcessedInputSeq = processedSeq,
                    };

                    var currentIds = viewer.CurrentPlayerIdsBuffer;
                    currentIds.Clear();
                    foreach (var other in viewer.NearbyBuffer)
                    {
                        currentIds.Add(other.PlayerId);
                        var marker = markers[other.PlayerId];
                        if (full
                            || ReferenceEquals(other, viewer)
                            || !viewer.LastSentPlayers.TryGetValue(other.PlayerId, out var sent)
                            || sent != marker)
                        {
                            snapshot.Players.Add(protos[other.PlayerId]);
                            viewer.LastSentPlayers[other.PlayerId] = marker;
                        }
                    }

                    viewer.RemovedIdsBuffer.Clear();
                    foreach (var knownId in viewer.KnownPlayers)
                    {
                        if (!currentIds.Contains(knownId))
                        {
                            viewer.RemovedIdsBuffer.Add(knownId);
                        }
                    }

                    foreach (var removedId in viewer.RemovedIdsBuffer)
                    {
                        snapshot.RemovedPlayerIds.Add(removedId);
                        viewer.KnownPlayers.Remove(removedId);
                        viewer.LastSentPlayers.Remove(removedId);
                    }

                    viewer.KnownPlayers.UnionWith(currentIds);

                    var currentSnowballIds = viewer.CurrentSnowballIdsBuffer;
                    currentSnowballIds.Clear();
                    foreach (var snowball in spaceSnowballs)
                    {
                        if (Vector2.DistanceSquared(snowball.Position, viewerPos) <= _options.AoiRadiusPx * _options.AoiRadiusPx)
                        {
                            currentSnowballIds.Add(snowball.SnowballId);
                            snapshot.Snowballs.Add(snowball.ToProto());
                        }
                    }

                    viewer.RemovedSnowballIdsBuffer.Clear();
                    foreach (var knownSnowballId in viewer.KnownSnowballs)
                    {
                        if (!currentSnowballIds.Contains(knownSnowballId))
                        {
                            viewer.RemovedSnowballIdsBuffer.Add(knownSnowballId);
                        }
                    }

                    foreach (var removedSnowballId in viewer.RemovedSnowballIdsBuffer)
                    {
                        snapshot.RemovedSnowballIds.Add(removedSnowballId);
                    }

                    viewer.KnownSnowballs.Clear();
                    viewer.KnownSnowballs.UnionWith(currentSnowballIds);

                    var currentEnemyIds = viewer.CurrentEnemyIdsBuffer;
                    currentEnemyIds.Clear();
                    foreach (var enemy in spaceEnemies)
                    {
                        if (Vector2.DistanceSquared(enemy.Position, viewerPos) <= _options.AoiRadiusPx * _options.AoiRadiusPx)
                        {
                            currentEnemyIds.Add(enemy.EnemyId);
                            snapshot.Enemies.Add(enemy.ToProto());
                        }
                    }

                    viewer.RemovedEnemyIdsBuffer.Clear();
                    foreach (var knownEnemyId in viewer.KnownEnemies)
                    {
                        if (!currentEnemyIds.Contains(knownEnemyId))
                        {
                            viewer.RemovedEnemyIdsBuffer.Add(knownEnemyId);
                        }
                    }

                    foreach (var removedEnemyId in viewer.RemovedEnemyIdsBuffer)
                    {
                        snapshot.RemovedEnemyIds.Add(removedEnemyId);
                    }

                    viewer.KnownEnemies.Clear();
                    viewer.KnownEnemies.UnionWith(currentEnemyIds);

                    var currentLootIds = viewer.CurrentLootIdsBuffer;
                    currentLootIds.Clear();
                    foreach (var loot in spaceLoot)
                    {
                        if (Vector2.DistanceSquared(loot.Position, viewerPos) <= _options.AoiRadiusPx * _options.AoiRadiusPx)
                        {
                            currentLootIds.Add(loot.LootId);
                            snapshot.Loot.Add(loot.ToProto());
                        }
                    }

                    viewer.RemovedLootIdsBuffer.Clear();
                    foreach (var knownLootId in viewer.KnownLoot)
                    {
                        if (!currentLootIds.Contains(knownLootId))
                        {
                            viewer.RemovedLootIdsBuffer.Add(knownLootId);
                        }
                    }

                    foreach (var removedLootId in viewer.RemovedLootIdsBuffer)
                    {
                        snapshot.RemovedLootIds.Add(removedLootId);
                    }

                    viewer.KnownLoot.Clear();
                    viewer.KnownLoot.UnionWith(currentLootIds);

                    if (full)
                    {
                        viewer.SeenSnowChunks.Clear();
                    }

                    chunkCache.GetSnowDeltasInRadius(
                        viewerPos,
                        _options.AoiRadiusPx,
                        viewer.SeenSnowChunks,
                        viewer.SnowUpdateBuffer);
                    foreach (var update in viewer.SnowUpdateBuffer)
                    {
                        var clone = update.Clone();
                        clone.UpdatedServerTick = tick;
                        snapshot.SnowUpdates.Add(clone);
                    }

                    if (string.IsNullOrEmpty(interiorId) && restores.Count > 0)
                    {
                        foreach (var restore in restores)
                        {
                            if (Vector2.DistanceSquared(restore.Center, viewerPos) <= _options.AoiRadiusPx * _options.AoiRadiusPx)
                            {
                                snapshot.SnowUpdates.Add(new SnowDelta
                                {
                                    Tile = new TileCoord { X = restore.LocalX, Y = restore.LocalY },
                                    State = SnowTileState.Deep,
                                    ClearedPermyriad = 0,
                                    UpdatedServerTick = tick,
                                    RestoreAfterUnixMs = 0,
                                    ChunkX = restore.ChunkX,
                                    ChunkY = restore.ChunkY,
                                });
                            }
                        }
                    }

                    viewer.LastSnapshotTick = tick;
                    viewer.ForceFullSnapshot = false;
                    if (!session.Enqueue(MessageType.Snapshot, snapshot, critical: false, snapshotTick: tick, isDeltaSnapshot: !full))
                    {
                        // The frame was dropped (e.g. outbound queue full). Deltas are not cumulative,
                        // so the next snapshot must be a full resync (which also resets SeenSnowChunks).
                        viewer.ForceFullSnapshot = true;
                    }
                }
            }
        }
    }

    private void BroadcastMiniGameStates(ulong tick)
    {
        var forceKeyframe = tick % (ulong)Math.Max(2, _options.MiniGameKeyframeIntervalTicks) == 0;
        foreach (var player in _players.Values)
        {
            RealtimeSession? session;
            string? matchId;
            ulong lastSeq;
            string? finalized;
            using (LockOrderGuard.EnterPlayer(player.Gate))
            {
                session = player.ActiveSession;
                if (session is null || !player.JoinedWorld)
                {
                    continue;
                }

                matchId = player.ActiveMiniGameMatchId;
                lastSeq = player.LastMiniGameStateSeq;
                finalized = player.LastFinalizedMiniGameMatchId;
            }

            if (matchId is null)
            {
                var active = miniGameManager.GetActiveMatch(player.PlayerId);
                if (active is null)
                {
                    continue;
                }

                using (LockOrderGuard.EnterPlayer(player.Gate))
                {
                    player.ActiveMiniGameMatchId = active.MatchId;
                    player.LastMiniGameStateSeq = active.StateSeq;
                    player.LastFinalizedMiniGameMatchId = null;
                }

                session.Enqueue(MessageType.MiniGameState, ToProtoState(active, tick));
                continue;
            }

            var matchFinished = miniGameManager.GetMatchResult(matchId) is not null;
            if (matchFinished && string.Equals(finalized, matchId, StringComparison.Ordinal))
            {
                continue;
            }

            var changed = miniGameManager.GetPersonalizedStateIfChanged(player.PlayerId, matchId, lastSeq, forceKeyframe && !matchFinished);
            if (changed is not null)
            {
                var isFinished = miniGameManager.GetMatchResult(matchId) is not null;
                using (LockOrderGuard.EnterPlayer(player.Gate))
                {
                    player.LastMiniGameStateSeq = changed.StateSeq;
                    if (isFinished)
                    {
                        player.LastFinalizedMiniGameMatchId = matchId;
                    }
                    else
                    {
                        player.LastFinalizedMiniGameMatchId = null;
                    }
                }

                session.Enqueue(MessageType.MiniGameState, ToProtoState(changed, tick));
            }
            else if (!string.Equals(finalized, matchId, StringComparison.Ordinal)
                && miniGameManager.GetMatchResult(matchId) is not null
                && miniGameManager.GetPersonalizedState(player.PlayerId, matchId) is { } finished)
            {
                using (LockOrderGuard.EnterPlayer(player.Gate))
                {
                    player.LastFinalizedMiniGameMatchId = matchId;
                }

                session.Enqueue(MessageType.MiniGameState, ToProtoState(finished, tick));
            }
        }
    }

    public static MiniGameState ToProtoState(MiniGameStateSnapshot state, ulong serverTick) => new()
    {
        MatchId = state.MatchId,
        GameKind = state.GameKind,
        StateSeq = state.StateSeq,
        ServerTick = serverTick,
        StateJson = state.StateJson,
        PlayerIds = { state.PlayerIds },
        Personalized = state.Personalized,
    };

    private void DrainMiniGameCompletions()
    {
        var completions = miniGameManager.DrainCompletions();
        foreach (var completion in completions)
        {
            EnqueueIo(ct => SettleMiniGameCompletionAsync(completion, ct));
        }
    }

    private async Task SettleMiniGameCompletionAsync(MiniGameCompletion completion, CancellationToken ct)
    {
        if (completion.EntryRefunds is { Count: > 0 })
        {
            foreach (var refund in completion.EntryRefunds)
            {
                if (refund.AmountGalleons <= 0 || !Guid.TryParse(refund.PlayerId, out var refundAccountId))
                {
                    continue;
                }

                var grant = await economy.GrantAsync(
                    refundAccountId,
                    new GrantRequestDto(refund.AmountGalleons, 0, "minigame_entry_refund", $"refund:{refund.SpendKey}"),
                    ct).ConfigureAwait(false);
                if (!grant.Success)
                {
                    logger.LogWarning(
                        "Failed to refund minigame entry for player {PlayerId} match {MatchId}: {ErrorCode}",
                        refund.PlayerId,
                        completion.MatchId,
                        grant.ErrorCode);
                }
            }
        }

        foreach (var reward in completion.Rewards)
        {
            if (reward.Tickets <= 0 || !Guid.TryParse(reward.PlayerId, out var accountId))
            {
                continue;
            }

            var award = await economy.AwardTicketsAsync(
                accountId,
                new AwardTicketsRequestDto(reward.Tickets, "minigame_reward", completion.RewardIdempotencyKey, completion.MatchId),
                ct).ConfigureAwait(false);
            if (!award.Success)
            {
                logger.LogWarning(
                    "Failed to award minigame tickets for player {PlayerId} match {MatchId}: {ErrorCode}",
                    reward.PlayerId,
                    completion.MatchId,
                    award.ErrorCode);
            }
        }

        _settledMiniGames[completion.MatchId] = completion;
        var isCancellation = completion.Reason is "cancelled" or "rematch_expired";
        foreach (var participantId in completion.Scores.Keys)
        {
            if (!Guid.TryParse(participantId, out var accountId) || !_players.TryGetValue(participantId, out var player))
            {
                continue;
            }

            var wallet = await economy.GetWalletAsync(accountId, ct).ConfigureAwait(false);
            RealtimeSession? session;
            using (LockOrderGuard.EnterPlayer(player.Gate))
            {
                if (isCancellation)
                {
                    if (string.Equals(player.ActiveMiniGameMatchId, completion.MatchId, StringComparison.Ordinal))
                    {
                        player.ActiveMiniGameMatchId = null;
                    }

                    player.LastFinalizedMiniGameMatchId = completion.MatchId;
                }
                else
                {
                    player.ActiveMiniGameMatchId = completion.MatchId;
                }

                player.DeliveredMiniGameEnds.Add(completion.MatchId);
                session = player.ActiveSession;
            }

            session?.Enqueue(MessageType.MiniGameEnd, new MiniGameEnd
            {
                MatchId = completion.MatchId,
                GameKind = completion.GameKind,
                Reason = completion.Reason,
                ResultJson = completion.ResultJson,
                Wallet = wallet.ToProto(clock.CurrentTick),
            });
        }
    }

    public int RecentSnowRestoreCount
    {
        get { lock (_snowRestoreGate) return _recentSnowRestores.Count; }
    }

    private void RestoreExpiredSnow()
    {
        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var restored = chunkCache.CollectExpiredRestores(nowMs);
        var updates = new List<RestoredSnowUpdate>(restored.Count);
        foreach (var (chunkX, chunkY, delta) in restored)
        {
            updates.Add(new RestoredSnowUpdate(GetTileCenter(chunkX, chunkY, delta.Tile.X, delta.Tile.Y), delta.Tile.X, delta.Tile.Y, chunkX, chunkY));
        }

        lock (_snowRestoreGate)
        {
            _recentSnowRestores = updates;
        }
    }

    private async Task BeginHandoffAsync(string playerId, DistrictKey targetDistrict, Vector2 safePosition, CancellationToken ct)
    {
        if (!_players.TryGetValue(playerId, out var player))
        {
            return;
        }

        ulong fencing;
        RealtimeSession? session;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            if (!player.JoinedWorld || player.PendingHandoff is not null || player.ActiveSession is null)
            {
                return;
            }

            fencing = player.FencingSessionId;
            session = player.ActiveSession;
        }

        var result = await worldDirector.BeginHandoffAsync(playerId, targetDistrict.ToId(), fencing, safePosition, ct).ConfigureAwait(false);
        if (!result.Success)
        {
            session.Enqueue(MessageType.Error, result.Error.ToProtocolError());
            return;
        }

        var ticket = result.Value!;
        var abortImmediately = false;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            player.PendingHandoff = new PendingHandoffState(
                ticket.TransferId,
                ticket.TargetDistrict.ToId(),
                ticket.TargetInstanceId,
                ticket.EndpointUrl,
                ticket.TransferToken,
                ticket.FencingSessionId,
                timeProvider.GetUtcNow().ToUnixTimeMilliseconds());
            player.FencingSessionId = ticket.FencingSessionId;
            session = player.ActiveSession;
            if (session is null || !player.JoinedWorld)
            {
                abortImmediately = true;
            }
            else
            {
                session.NegotiatedFencingSessionId = ticket.FencingSessionId;
                session.Enqueue(MessageType.TransferBegin, ticket.ToTransferBegin());
            }
        }

        if (abortImmediately)
        {
            EnqueueIo(innerCt => AbortHandoffAndRestoreAsync(playerId, ticket.TransferId, "Session closed during handoff.", innerCt));
            return;
        }

        MarkPlayerSpaceChanged(player);
        logger.LogInformation(
            "Handoff started for player {PlayerId} to district {DistrictId} instance {InstanceId} fencing {FencingSessionId}",
            playerId,
            ticket.TargetDistrict.ToId(),
            ticket.TargetInstanceId,
            ticket.FencingSessionId);
    }

    public async Task CompleteHandoffAsync(PlayerRuntimeState player, TransferComplete complete, string requestId, CancellationToken ct)
    {
        PendingHandoffState? handoff;
        RealtimeSession? session;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            handoff = player.PendingHandoff;
            session = player.ActiveSession;
        }

        if (handoff is null || !string.Equals(handoff.TransferId, complete.TransferId, StringComparison.Ordinal))
        {
            session?.Enqueue(MessageType.Error, new Error
            {
                Code = ErrorCode.TransferTokenInvalid,
                Message = "Transfer id does not match an active handoff.",
                Fatal = false,
                RequestId = requestId,
            });
            return;
        }

        if (complete.FencingSessionId != handoff.NewFencingSessionId)
        {
            EnqueueIo(ct2 => AbortHandoffAndRestoreAsync(player.PlayerId, handoff.TransferId, "Transfer fencing mismatch.", ct2));
            session?.Enqueue(MessageType.Error, new Error
            {
                Code = ErrorCode.StaleFencingSession,
                Message = "Transfer fencing session does not match.",
                Fatal = false,
                RequestId = requestId,
            });
            return;
        }

        var result = await worldDirector.CompleteHandoffAsync(handoff.TransferId, handoff.TransferToken, handoff.NewFencingSessionId, ct).ConfigureAwait(false);
        if (!result.Success)
        {
            EnqueueIo(ct2 => AbortHandoffAndRestoreAsync(player.PlayerId, handoff.TransferId, result.Error.Message, ct2));
            session?.Enqueue(MessageType.Error, result.Error.ToProtocolError(requestId));
            return;
        }

        var assignment = result.Value!;
        string oldInstanceId;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            oldInstanceId = player.InstanceId;
        }

        ReleaseSeat(player);
        DetachFromInstance(player.PlayerId, oldInstanceId, removeSnowballs: true);

        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            player.PendingHandoff = null;
            player.District = assignment.District;
            player.InstanceId = assignment.InstanceId;
            player.InteriorId = string.Empty;
            player.Position = assignment.SpawnPoint;
            player.Velocity = Vector2.Zero;
            player.Moving = false;
            player.FencingSessionId = assignment.FencingSessionId;
            player.LastSafeDistrict = assignment.District;
            player.LastSafeInstanceId = assignment.InstanceId;
            player.LastSafePosition = assignment.SpawnPoint;
            player.LastSafeInteriorId = string.Empty;
            player.LastProcessedInputSeq = 0;
            player.LastReceivedInputSeq = 0;
            player.RequireInputSeqReset = true;
            player.PendingInput = null;
            player.NeedsWorldSync = true;
            session = player.ActiveSession;
            session?.NegotiatedFencingSessionId = assignment.FencingSessionId;
        }

        AttachToInstance(player);
        using (LockOrderGuard.EnterSnapshot(player.SnapshotGate))
        {
            player.KnownPlayers.Clear();
            player.LastSentPlayers.Clear();
            player.KnownSnowballs.Clear();
            player.KnownEnemies.Clear();
            player.KnownLoot.Clear();
            player.SeenSnowChunks.Clear();
            player.ForceFullSnapshot = true;
        }

        session?.Enqueue(MessageType.InstanceAssigned, assignment.ToInstanceAssigned(), requestId);
        BroadcastFullSnapshotNow(player);
        logger.LogInformation(
            "Handoff completed for player {PlayerId} to instance {InstanceId} fencing {FencingSessionId}",
            player.PlayerId,
            assignment.InstanceId,
            assignment.FencingSessionId);
    }

    public async Task AbortHandoffAndRestoreAsync(string playerId, string transferId, string reason, CancellationToken ct)
    {
        if (!_players.TryGetValue(playerId, out var player))
        {
            return;
        }

        var abort = await worldDirector.AbortHandoffAsync(playerId, transferId, ct).ConfigureAwait(false);
        var worldPlayer = worldDirector.GetPlayer(playerId);
        if (worldPlayer is null)
        {
            return;
        }

        string oldInstanceId;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            oldInstanceId = player.InstanceId;
        }

        ReleaseSeat(player);
        DetachFromInstance(playerId, oldInstanceId, removeSnowballs: false);

        RealtimeSession? session;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            player.PendingHandoff = null;
            player.District = worldPlayer.District;
            player.InstanceId = worldPlayer.InstanceId;
            player.InteriorId = worldPlayer.InteriorId ?? string.Empty;
            player.Position = worldPlayer.Position;
            player.Velocity = Vector2.Zero;
            player.Moving = false;
            player.FencingSessionId = worldPlayer.FencingSessionId;
            player.LastReceivedInputSeq = 0;
            player.LastProcessedInputSeq = 0;
            player.RequireInputSeqReset = true;
            player.PendingInput = null;
            player.NeedsWorldSync = true;
            session = player.ActiveSession;
            session?.NegotiatedFencingSessionId = worldPlayer.FencingSessionId;
        }

        AttachToInstance(player);
        using (LockOrderGuard.EnterSnapshot(player.SnapshotGate))
        {
            player.KnownPlayers.Clear();
            player.LastSentPlayers.Clear();
            player.KnownSnowballs.Clear();
            player.KnownEnemies.Clear();
            player.KnownLoot.Clear();
            player.SeenSnowChunks.Clear();
            player.ForceFullSnapshot = true;
        }

        if (session is not null)
        {
            session.Enqueue(MessageType.Error, new Error
            {
                Code = abort.Success ? ErrorCode.Conflict : abort.Error.Code,
                Message = reason,
                Fatal = false,
            });
            session.Enqueue(MessageType.InstanceAssigned, new InstanceAssigned
            {
                DistrictId = worldPlayer.District.ToId(),
                InstanceId = worldPlayer.InstanceId,
                DistrictOriginChunkX = WorldMath.DistrictOriginChunk(worldPlayer.District).ChunkX,
                DistrictOriginChunkY = WorldMath.DistrictOriginChunk(worldPlayer.District).ChunkY,
                EndpointUrl = worldOptions.Value.PublicEndpointUrl,
                FencingSessionId = worldPlayer.FencingSessionId,
                WorldSeed = worldDirector.WorldSeed,
                GeneratorVersion = worldDirector.GeneratorVersion,
            });
        }

        BroadcastFullSnapshotNow(player);
    }

    private async Task RemoveExpiredPlayerAsync(string playerId, ulong fencingSessionId, CancellationToken ct)
    {
        if (!_players.TryGetValue(playerId, out var player))
        {
            return;
        }

        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            if (player.ActiveSession is not null || player.JoinedWorld)
            {
                return;
            }
        }

        await SaveCheckpointAsync(player, ct).ConfigureAwait(false);
        await worldDirector.LeaveWorldAsync(playerId, fencingSessionId, ct).ConfigureAwait(false);

        string instanceId;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            if (player.ActiveSession is not null)
            {
                player.JoinedWorld = true;
                return;
            }

            instanceId = player.InstanceId;
        }

        if (_players.TryRemove(playerId, out var removed))
        {
            ReleaseSeat(removed);
            DetachFromInstance(playerId, instanceId, removeSnowballs: true);
            Interlocked.Decrement(ref _activePlayerCount);
            metrics.PlayersLeft.Add(1);
            logger.LogInformation("Player {PlayerId} left world instance {InstanceId} after reconnect grace expired", playerId, instanceId);
        }
    }

    private void DetachFromInstance(string playerId, string instanceId, bool removeSnowballs)
    {
        if (!_instances.TryGetValue(instanceId, out var instance))
        {
            return;
        }

        using (LockOrderGuard.EnterInstance(instance.Gate))
        {
            instance.Members.Remove(playerId);
            if (instance.SeatByPlayer.Remove(playerId, out var seatId))
            {
                instance.SeatOccupants.Remove(seatId);
            }

            if (removeSnowballs)
            {
                instance.Snowballs.RemoveAll(s => s.OwnerPlayerId == playerId);
            }
        }

        instance.MarkMembershipDirty();
    }

    private static string FormatTicketsWord(long count)
    {
        var mod100 = count % 100;
        if (mod100 is >= 11 and <= 14)
        {
            return "билетов";
        }

        return (count % 10) switch
        {
            1 => "билет",
            2 or 3 or 4 => "билета",
            _ => "билетов",
        };
    }

    public bool TryOccupySeat(PlayerRuntimeState player, string seatId, out ErrorCode errorCode, out string message)
    {
        errorCode = ErrorCode.Unspecified;
        message = string.Empty;
        if (!TryGetInstance(player.InstanceId, out var instance))
        {
            errorCode = ErrorCode.NotFound;
            message = "Экземпляр не найден.";
            return false;
        }

        using (LockOrderGuard.EnterInstance(instance.Gate))
        {
            if (!instance.Members.ContainsKey(player.PlayerId))
            {
                errorCode = ErrorCode.NotFound;
                message = "Игрок не находится в этом экземпляре.";
                return false;
            }

            if (instance.SeatOccupants.TryGetValue(seatId, out var occupant)
                && !string.Equals(occupant, player.PlayerId, StringComparison.Ordinal)
                && instance.SeatByPlayer.TryGetValue(occupant, out var occupantSeat)
                && string.Equals(occupantSeat, seatId, StringComparison.Ordinal)
                && instance.Members.ContainsKey(occupant))
            {
                errorCode = ErrorCode.Conflict;
                message = "Место уже занято.";
                return false;
            }

            if (instance.SeatByPlayer.TryGetValue(player.PlayerId, out var previousSeat))
            {
                instance.SeatOccupants.Remove(previousSeat);
            }

            instance.SeatOccupants[seatId] = player.PlayerId;
            instance.SeatByPlayer[player.PlayerId] = seatId;
            return true;
        }
    }

    public void ReleaseSeat(PlayerRuntimeState player)
    {
        string seatId;
        string instanceId;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            if (string.IsNullOrEmpty(player.SeatId))
            {
                return;
            }

            seatId = player.SeatId;
            instanceId = player.InstanceId;
            player.SeatId = string.Empty;
            player.NeedsWorldSync = true;
        }

        RemoveSeatOccupancy(player.PlayerId, instanceId, seatId);
    }

    private void RemoveSeatOccupancy(string playerId, string instanceId, string seatId)
    {
        if (!_instances.TryGetValue(instanceId, out var instance))
        {
            return;
        }

        using (LockOrderGuard.EnterInstance(instance.Gate))
        {
            if (instance.SeatOccupants.TryGetValue(seatId, out var occupant) && occupant == playerId)
            {
                instance.SeatOccupants.Remove(seatId);
            }

            if (instance.SeatByPlayer.TryGetValue(playerId, out var current) && current == seatId)
            {
                instance.SeatByPlayer.Remove(playerId);
            }
        }
    }

    public bool HasOccupiedSeats(string instanceId)
    {
        if (!_instances.TryGetValue(instanceId, out var instance))
        {
            return false;
        }

        using (LockOrderGuard.EnterInstance(instance.Gate))
        {
            return instance.SeatOccupants.Count > 0;
        }
    }

    public void BroadcastFullSnapshotNow(PlayerRuntimeState player)
    {
        Vector2 position;
        string interiorId;
        string instanceId;
        ulong processedSeq;
        RealtimeSession? session;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            session = player.ActiveSession;
            if (session is null || !player.JoinedWorld)
            {
                return;
            }

            position = player.Position;
            interiorId = player.InteriorId;
            instanceId = player.InstanceId;
            processedSeq = player.LastProcessedInputSeq;
        }

        var nearby = new List<PlayerRuntimeState>();
        if (_instances.TryGetValue(instanceId, out var instance))
        {
            foreach (var other in instance.RefreshMembersIfDirty())
            {
                Vector2 otherPos;
                string otherInterior;
                bool joined;
                using (LockOrderGuard.EnterPlayer(other.Gate))
                {
                    otherPos = other.Position;
                    otherInterior = other.InteriorId;
                    joined = other.JoinedWorld;
                }

                if (joined
                    && string.Equals(otherInterior, interiorId, StringComparison.Ordinal)
                    && (ReferenceEquals(other, player) || Vector2.DistanceSquared(otherPos, position) <= _options.AoiRadiusPx * _options.AoiRadiusPx))
                {
                    nearby.Add(other);
                }
            }
        }

        nearby.Sort(static (a, b) => string.CompareOrdinal(a.PlayerId, b.PlayerId));
        var snapshot = new Snapshot
        {
            BaseTick = 0,
            IsFull = true,
            LastProcessedInputSeq = processedSeq,
        };
        var currentIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var other in nearby)
        {
            using (LockOrderGuard.EnterPlayer(other.Gate))
            {
                snapshot.Players.Add(other.ToProto());
            }

            currentIds.Add(other.PlayerId);
        }

        var snowballs = new List<SnowballRuntimeState>();
        var enemies = new List<EnemyRuntimeState>();
        var lootDrops = new List<LootRuntimeState>();
        if (_instances.TryGetValue(instanceId, out var snowInstance))
        {
            using (LockOrderGuard.EnterInstance(snowInstance.Gate))
            {
                var (viewerChunkX, viewerChunkY) = WorldMath.ChunkFromWorld(position.X, position.Y);
                EnsureNearbyEnemiesInitialized(snowInstance, clock.CurrentTick, [(viewerChunkX, viewerChunkY)]);
                foreach (var snowball in snowInstance.Snowballs)
                {
                    if (string.Equals(snowball.InteriorId, interiorId, StringComparison.Ordinal))
                    {
                        snowballs.Add(snowball);
                    }
                }

                if (interiorId.Length == 0)
                {
                    enemies.AddRange(snowInstance.Enemies.Values);
                    lootDrops.AddRange(snowInstance.Loot.Values);
                }
            }
        }

        foreach (var snowball in snowballs)
        {
            snapshot.Snowballs.Add(snowball.ToProto());
        }

        foreach (var enemy in enemies)
        {
            if (Vector2.DistanceSquared(enemy.Position, position) <= _options.AoiRadiusPx * _options.AoiRadiusPx)
            {
                snapshot.Enemies.Add(enemy.ToProto());
            }
        }

        foreach (var loot in lootDrops)
        {
            if (Vector2.DistanceSquared(loot.Position, position) <= _options.AoiRadiusPx * _options.AoiRadiusPx)
            {
                snapshot.Loot.Add(loot.ToProto());
            }
        }

        var snow = new List<SnowDelta>();
        chunkCache.GetSnowDeltasInRadius(position, _options.AoiRadiusPx, tracker: null, snow);
        foreach (var delta in snow)
        {
            delta.UpdatedServerTick = clock.CurrentTick;
            snapshot.SnowUpdates.Add(delta);
        }

        using (LockOrderGuard.EnterSnapshot(player.SnapshotGate))
        {
            foreach (var knownId in player.KnownPlayers)
            {
                if (!currentIds.Contains(knownId))
                {
                    snapshot.RemovedPlayerIds.Add(knownId);
                }
            }

            foreach (var knownSnowballId in player.KnownSnowballs)
            {
                if (!snapshot.Snowballs.Any(s => s.SnowballId == knownSnowballId))
                {
                    snapshot.RemovedSnowballIds.Add(knownSnowballId);
                }
            }

            foreach (var knownEnemyId in player.KnownEnemies)
            {
                if (!snapshot.Enemies.Any(e => e.EnemyId == knownEnemyId))
                {
                    snapshot.RemovedEnemyIds.Add(knownEnemyId);
                }
            }

            foreach (var knownLootId in player.KnownLoot)
            {
                if (!snapshot.Loot.Any(l => l.LootId == knownLootId))
                {
                    snapshot.RemovedLootIds.Add(knownLootId);
                }
            }

            player.KnownPlayers.Clear();
            player.KnownPlayers.UnionWith(currentIds);
            player.LastSentPlayers.Clear();
            foreach (var other in nearby)
            {
                player.LastSentPlayers[other.PlayerId] = other.ToMarker();
            }

            player.KnownSnowballs.Clear();
            player.KnownSnowballs.UnionWith(snapshot.Snowballs.Select(s => s.SnowballId));
            player.KnownEnemies.Clear();
            player.KnownEnemies.UnionWith(snapshot.Enemies.Select(e => e.EnemyId));
            player.KnownLoot.Clear();
            player.KnownLoot.UnionWith(snapshot.Loot.Select(l => l.LootId));
            player.LastSnapshotTick = clock.CurrentTick;
            player.SeenSnowChunks.Clear();
            player.ForceFullSnapshot = false;
        }

        session.Enqueue(MessageType.Snapshot, snapshot);
    }

    private async Task RunIoLoopAsync(CancellationToken stoppingToken)
    {
        await foreach (var work in _ioQueue.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await work(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Realtime background I/O operation failed.");
            }
        }
    }

    private async Task RunWatchdogAsync(CancellationToken stoppingToken)
    {
        var thresholdMs = Math.Max(500, _options.SimulationStallThresholdMs);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500), timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                var last = Interlocked.Read(ref _lastTickCompletedUnixMs);
                var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
                if (last > 0 && nowMs - last > thresholdMs)
                {
                    metrics.SetSimulationStalled(true);
                    logger.LogCritical(
                        "Simulation watchdog detected a stalled tick loop: no completed tick for {ElapsedMs} ms (activePlayers={ActivePlayers}, instances={Instances})",
                        nowMs - last,
                        Volatile.Read(ref _activePlayerCount),
                        _instances.Count);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task SyncDirtyPlayersToWorldAsync(CancellationToken ct)
    {
        foreach (var player in _players.Values)
        {
            ct.ThrowIfCancellationRequested();
            ulong fencing;
            Vector2 position;
            string interior;
            using (LockOrderGuard.EnterPlayer(player.Gate))
            {
                if (!player.NeedsWorldSync || !player.JoinedWorld || player.PendingHandoff is not null || string.IsNullOrEmpty(player.InstanceId))
                {
                    continue;
                }

                player.NeedsWorldSync = false;
                fencing = player.FencingSessionId;
                position = player.Position;
                interior = player.InteriorId;
            }

            var result = worldDirector.UpdatePlayerState(
                player.PlayerId,
                fencing,
                position,
                string.IsNullOrEmpty(interior) ? null : interior,
                updateSafeState: true);
            if (!result.Success && result.Error.Code != ErrorCode.StaleFencingSession && result.Error.Code != ErrorCode.NotFound)
            {
                logger.LogDebug("World state sync for {PlayerId} returned {Code}", player.PlayerId, result.Error.Code);
            }
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    private async Task SavePeriodicCheckpointsAsync(CancellationToken ct)
    {
        foreach (var player in _players.Values)
        {
            bool dirty;
            using (LockOrderGuard.EnterPlayer(player.Gate))
            {
                dirty = player.JoinedWorld && player.PendingHandoff is null && player.CheckpointDirty;
            }

            if (dirty)
            {
                await SaveCheckpointAsync(player, ct).ConfigureAwait(false);
            }
        }
    }

    public async Task SaveCheckpointAsync(PlayerRuntimeState player, CancellationToken ct)
    {
        Vector2 position;
        string interior;
        string instanceId;
        DistrictKey district;
        ulong fencing;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            if (!player.JoinedWorld || player.PendingHandoff is not null || string.IsNullOrEmpty(player.InstanceId))
            {
                return;
            }

            position = player.Position;
            interior = player.InteriorId;
            instanceId = player.InstanceId;
            district = player.District;
            fencing = player.FencingSessionId;
            player.CheckpointDirty = false;
        }

        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y))
        {
            return;
        }

        var (chunkX, chunkY) = string.IsNullOrEmpty(interior)
            ? WorldMath.ChunkFromWorld(position.X, position.Y)
            : (0, 0);

        await chunkCache.SaveCheckpointAsync(new PlayerCheckpointRecord(
            player.AccountId,
            district.ToId(),
            instanceId,
            chunkX,
            chunkY,
            position.X,
            position.Y,
            string.IsNullOrEmpty(interior) ? null : interior,
            (long)Math.Min(fencing, long.MaxValue),
            timeProvider.GetUtcNow()), ct).ConfigureAwait(false);
    }

    private async Task FlushAllOnShutdownAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            foreach (var player in _players.Values)
            {
                await SaveCheckpointAsync(player, cts.Token).ConfigureAwait(false);
            }

            await chunkCache.FlushDirtySnowAsync(cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Shutdown persistence flush did not complete.");
        }
    }

    public IReadOnlyList<CollisionRect> GetCollidersFor(PlayerRuntimeState player) =>
        string.IsNullOrEmpty(player.InteriorId)
            ? chunkCache.GetChunkColliders(WorldMath.ChunkFromWorld(player.Position.X, player.Position.Y).ChunkX, WorldMath.ChunkFromWorld(player.Position.X, player.Position.Y).ChunkY)
            : chunkCache.GetInteriorColliders(player.InteriorId);

    public void SyncWorldState(PlayerRuntimeState player, bool updateSafeState)
    {
        ulong fencing;
        Vector2 position;
        string interior;
        string playerId;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            if (!player.JoinedWorld || player.PendingHandoff is not null || string.IsNullOrEmpty(player.InstanceId))
            {
                return;
            }

            player.NeedsWorldSync = false;
            playerId = player.PlayerId;
            fencing = player.FencingSessionId;
            position = player.Position;
            interior = player.InteriorId;
        }

        var result = worldDirector.UpdatePlayerState(
            playerId,
            fencing,
            position,
            string.IsNullOrEmpty(interior) ? null : interior,
            updateSafeState);
        if (!result.Success && result.Error.Code == ErrorCode.StaleFencingSession)
        {
            logger.LogWarning("Rejected stale fencing state update for player {PlayerId}", playerId);
        }
    }

    public static Vector2 ClampToWorldBounds(Vector2 position, Vector2? previous = null) =>
        previous.HasValue
            ? WorldTopology.ResolveOutdoorPosition(previous.Value, position)
            : WorldTopology.NormalizeOutdoorPosition(position);

    public static Vector2 GetTileCenter(int chunkX, int chunkY, int localX, int localY)
    {
        var (originX, originY) = WorldMath.ChunkOriginTile(chunkX, chunkY);
        var (x, y) = WorldMath.TileCenterToWorld(originX + localX, originY + localY);
        return new Vector2(x, y);
    }

    public static void SendActionResult(
        PlayerRuntimeState player,
        string requestId,
        ulong inputSeq,
        bool success,
        ErrorCode errorCode,
        string message,
        WalletBalance? wallet = null)
    {
        player.ActiveSession?.Enqueue(MessageType.ActionResult, new ActionResult
        {
            RequestId = requestId,
            InputSeq = inputSeq,
            Success = success,
            ErrorCode = errorCode,
            Message = message,
            Wallet = wallet,
        }, requestId);
    }

    private sealed record RestoredSnowUpdate(Vector2 Center, int LocalX, int LocalY, int ChunkX, int ChunkY);
}
