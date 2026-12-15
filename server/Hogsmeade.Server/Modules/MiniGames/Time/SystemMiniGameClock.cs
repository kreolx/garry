namespace Hogsmeade.Server.Modules.MiniGames.Time;

public sealed class SystemMiniGameClock(TimeProvider timeProvider) : IMiniGameClock
{
    private readonly object _tickGate = new();
    private long _serverTick;
    private long _lastTickTimestamp = timeProvider.GetTimestamp();

    public DateTimeOffset UtcNow => timeProvider.GetUtcNow();

    public long ServerTick
    {
        get
        {
            lock (_tickGate)
            {
                var now = timeProvider.GetTimestamp();
                var elapsed = timeProvider.GetElapsedTime(_lastTickTimestamp, now);
                var ticks = (long)(elapsed.TotalSeconds * Hogsmeade.Contracts.ProtocolConstants.SimulationTickRateHz);
                if (ticks > 0)
                {
                    _serverTick += ticks;
                    _lastTickTimestamp = now;
                }

                return _serverTick;
            }
        }
    }

    public SystemMiniGameClock() : this(TimeProvider.System)
    {
    }
}
