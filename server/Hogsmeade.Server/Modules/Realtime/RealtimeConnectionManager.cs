using System.Collections.Concurrent;
using System.Net.WebSockets;

namespace Hogsmeade.Server.Modules.Realtime;

public sealed class RealtimeConnectionManager(ILogger<RealtimeConnectionManager> logger)
{
    public const string ReplacedCloseDescription = "Replaced by a newer connection";

    private readonly ConcurrentDictionary<string, RealtimeSession> _sessionsByPlayer = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, RealtimeSession> _sessionsById = new(StringComparer.Ordinal);
    private readonly object _attachGate = new();

    public int ActiveConnectionCount => _sessionsByPlayer.Count;

    public bool TryGetSession(string playerId, out RealtimeSession session) =>
        _sessionsByPlayer.TryGetValue(playerId, out session!);

    public RealtimeSession? Attach(RealtimeSession session)
    {
        RealtimeSession? previous = null;
        lock (_attachGate)
        {
            _sessionsById[session.ConnectionId] = session;
            if (_sessionsByPlayer.TryGetValue(session.PlayerId, out var existing) && !ReferenceEquals(existing, session))
            {
                previous = existing;
                // MarkReplaced задаёт close reason до отмены lifetime: иначе DisposeAsync
                // сессии успевает перезаписать reason на "Session disposed" и клиент не
                // узнает, что соединение заменено (старая вкладка начнёт reconnect).
                // Также выполняем mark под _attachGate: Detach старой сессии (берёт тот же
                // gate) не сможет завершиться и запустить DisposeAsync раньше, чем старая
                // сессия будет помечена как заменённая.
                try
                {
                    previous.MarkReplaced(ReplacedCloseDescription);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(
                        ex,
                        "Failed to mark connection {OldConnectionId} as replaced for player {PlayerId}",
                        previous.ConnectionId,
                        session.PlayerId);
                }
            }

            _sessionsByPlayer[session.PlayerId] = session;
        }

        if (previous is not null)
        {
            logger.LogInformation(
                "Player {PlayerId} reconnected: connection {OldConnectionId} replaced by {NewConnectionId}",
                session.PlayerId,
                previous.ConnectionId,
                session.ConnectionId);
            _ = previous.CloseAsync(WebSocketCloseStatus.NormalClosure, ReplacedCloseDescription);
        }

        return previous;
    }

    public void Detach(RealtimeSession session)
    {
        lock (_attachGate)
        {
            _sessionsById.TryRemove(session.ConnectionId, out _);
            if (_sessionsByPlayer.TryGetValue(session.PlayerId, out var current) && ReferenceEquals(current, session))
            {
                _sessionsByPlayer.TryRemove(session.PlayerId, out _);
            }
        }
    }

    public IReadOnlyList<RealtimeSession> GetAllSessions() => _sessionsById.Values.ToArray();
}
