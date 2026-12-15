using System.Collections.Concurrent;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Realtime;

public sealed class TokenBucket
{
    private readonly double _capacity;
    private readonly double _refillPerSecond;
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();
    private double _tokens;
    private long _lastTimestamp;

    public TokenBucket(double capacity, double refillPerSecond, TimeProvider timeProvider)
    {
        _capacity = Math.Max(1.0, capacity);
        _refillPerSecond = Math.Max(0.01, refillPerSecond);
        _timeProvider = timeProvider;
        _tokens = _capacity;
        _lastTimestamp = timeProvider.GetTimestamp();
    }

    public bool TryTake(double amount = 1.0)
    {
        lock (_gate)
        {
            var now = _timeProvider.GetTimestamp();
            var elapsed = _timeProvider.GetElapsedTime(_lastTimestamp, now).TotalSeconds;
            _lastTimestamp = now;
            _tokens = Math.Min(_capacity, _tokens + elapsed * _refillPerSecond);
            if (_tokens < amount)
            {
                return false;
            }

            _tokens -= amount;
            return true;
        }
    }
}

public sealed class RealtimeRateLimiters(TimeProvider timeProvider, IOptions<RealtimeOptions> options)
{
    private readonly RealtimeOptions _options = options.Value;
    private readonly ConcurrentDictionary<string, TokenBucket> _connectionBuckets = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TokenBucket> _accountBuckets = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TokenBucket> _ipBuckets = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TokenBucket> _inputBuckets = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ConnectionWindow> _ipConnections = new(StringComparer.Ordinal);

    public bool TryAcquireConnection(string remoteIp)
    {
        var now = timeProvider.GetUtcNow();
        var window = _ipConnections.AddOrUpdate(
            remoteIp,
            _ => new ConnectionWindow(now, 1),
            (_, current) => now - current.WindowStart >= TimeSpan.FromMinutes(1)
                ? new ConnectionWindow(now, 1)
                : current with { Count = current.Count + 1 });

        return window.Count <= Math.Max(1, _options.IpConnectionsPerMinute);
    }

    public bool TryAcquireConnectionMessage(string connectionId) =>
        _connectionBuckets
            .GetOrAdd(connectionId, _ => new TokenBucket(_options.ConnectionMessagesBurst, _options.ConnectionMessagesPerSecond, timeProvider))
            .TryTake();

    public bool TryAcquireAccountMessage(string playerId) =>
        _accountBuckets
            .GetOrAdd(playerId, _ => new TokenBucket(Math.Max(20, _options.AccountMessagesPerSecond), _options.AccountMessagesPerSecond, timeProvider))
            .TryTake();

    public bool TryAcquireIpMessage(string remoteIp) =>
        _ipBuckets
            .GetOrAdd(remoteIp, _ => new TokenBucket(Math.Max(50, _options.IpMessagesPerSecond), _options.IpMessagesPerSecond, timeProvider))
            .TryTake();

    public bool TryAcquireInput(string playerId) =>
        _inputBuckets
            .GetOrAdd(playerId, _ => new TokenBucket(Math.Max(1, _options.InputRateLimitBurst), Math.Max(1, _options.InputRateLimitHz), timeProvider))
            .TryTake();

    public void RemoveConnection(string connectionId) => _connectionBuckets.TryRemove(connectionId, out _);

    private sealed record ConnectionWindow(DateTimeOffset WindowStart, int Count);
}
