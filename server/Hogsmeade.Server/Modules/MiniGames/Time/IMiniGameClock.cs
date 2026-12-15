namespace Hogsmeade.Server.Modules.MiniGames.Time;

public interface IMiniGameClock
{
    DateTimeOffset UtcNow { get; }

    long ServerTick { get; }
}
