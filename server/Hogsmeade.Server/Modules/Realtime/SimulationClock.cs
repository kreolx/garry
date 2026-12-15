namespace Hogsmeade.Server.Modules.Realtime;

public sealed class SimulationClock
{
    private long _tick;

    public ulong CurrentTick => (ulong)Interlocked.Read(ref _tick);

    public ulong Advance() => (ulong)Interlocked.Increment(ref _tick);
}
