using System.Diagnostics.Metrics;

namespace Hogsmeade.Server.Modules.Realtime;

public sealed class RealtimeMetrics : IDisposable
{
    public const string MeterName = "Hogsmeade.Realtime";

    private readonly Meter _meter;
    private readonly Func<int> _activePlayersProvider;
    private int _activePlayers;
    private int _simulationStalled;
    private long _lastTickUnixMs;

    public RealtimeMetrics(IMeterFactory meterFactory, Func<int>? activePlayersProvider = null)
    {
        _meter = meterFactory.Create(MeterName);
        _activePlayersProvider = activePlayersProvider ?? (() => Volatile.Read(ref _activePlayers));

        PlayersJoined = _meter.CreateCounter<long>("hogsmeade.players.joined", "{player}", "Players who completed world join.");
        PlayersLeft = _meter.CreateCounter<long>("hogsmeade.players.left", "{player}", "Players removed from active world simulation.");
        MessagesReceived = _meter.CreateCounter<long>("hogsmeade.messages.received", "{message}", "Inbound WebSocket protocol messages.");
        MessagesSent = _meter.CreateCounter<long>("hogsmeade.messages.sent", "{message}", "Outbound WebSocket protocol messages.");
        Errors = _meter.CreateCounter<long>("hogsmeade.errors", "{error}", "Protocol and command errors returned to clients.");
        SnowballsThrown = _meter.CreateCounter<long>("hogsmeade.snowballs.thrown", "{snowball}", "Snowballs spawned by server simulation.");
        SnowballHits = _meter.CreateCounter<long>("hogsmeade.snowballs.hits", "{hit}", "Snowball hits on players (no damage).");
        Purchases = _meter.CreateCounter<long>("hogsmeade.purchases", "{purchase}", "Shop purchase attempts by outcome.");
        MiniGameEntries = _meter.CreateCounter<long>("hogsmeade.minigames.entries", "{entry}", "Mini-game entry fee outcomes.");
        SimulationTickDurationMs = _meter.CreateHistogram<double>("hogsmeade.simulation.tick.duration", "ms", "Simulation tick execution time in milliseconds.");
        SimulationMissedTicks = _meter.CreateCounter<long>("hogsmeade.simulation.missed_ticks", "{tick}", "Simulation ticks skipped due to overrun.");
        SimulationSnapshotDurationMs = _meter.CreateHistogram<double>("hogsmeade.simulation.snapshot.duration", "ms", "10 Hz AOI snapshot broadcast pass duration in milliseconds.");
        ChunkCacheEvictions = _meter.CreateCounter<long>("hogsmeade.chunk_cache.evictions", "{entry}", "Chunk cache LRU evictions by cache tier.");
        _meter.CreateObservableGauge("hogsmeade.players.active", () => _activePlayersProvider(), "{player}", "Currently connected active players.");
        _meter.CreateObservableGauge("hogsmeade.simulation.stalled", () => Volatile.Read(ref _simulationStalled), "{bool}", "1 when the simulation watchdog detects a stalled tick loop.");
        _meter.CreateObservableGauge("hogsmeade.simulation.last_tick_unix_ms", () => Interlocked.Read(ref _lastTickUnixMs), "ms", "Unix timestamp of the last completed simulation tick.");
    }

    public Counter<long> PlayersJoined { get; }
    public Counter<long> PlayersLeft { get; }
    public Counter<long> MessagesReceived { get; }
    public Counter<long> MessagesSent { get; }
    public Counter<long> Errors { get; }
    public Counter<long> SnowballsThrown { get; }
    public Counter<long> SnowballHits { get; }
    public Counter<long> Purchases { get; }
    public Counter<long> MiniGameEntries { get; }
    public Histogram<double> SimulationTickDurationMs { get; }
    public Counter<long> SimulationMissedTicks { get; }
    public Histogram<double> SimulationSnapshotDurationMs { get; }
    public Counter<long> ChunkCacheEvictions { get; }

    public void SetActivePlayers(int count) => Volatile.Write(ref _activePlayers, count);

    public void ReportTickCompleted(long unixMs)
    {
        Volatile.Write(ref _lastTickUnixMs, unixMs);
        Volatile.Write(ref _simulationStalled, 0);
    }

    public void SetSimulationStalled(bool stalled) => Volatile.Write(ref _simulationStalled, stalled ? 1 : 0);

    public void Dispose() => _meter.Dispose();
}
