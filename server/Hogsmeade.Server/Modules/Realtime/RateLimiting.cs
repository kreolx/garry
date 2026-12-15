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
    private long _lastActivityUtcTicks;

    public TokenBucket(double capacity, double refillPerSecond, TimeProvider timeProvider)
    {
        _capacity = Math.Max(1.0, capacity);
        _refillPerSecond = Math.Max(0.01, refillPerSecond);
        _timeProvider = timeProvider;
        _tokens = _capacity;
        _lastTimestamp = timeProvider.GetTimestamp();
        _lastActivityUtcTicks = timeProvider.GetUtcNow().UtcTicks;
    }

    internal long LastActivityUtcTicks => Interlocked.Read(ref _lastActivityUtcTicks);

    public bool TryTake(double amount = 1.0)
    {
        lock (_gate)
        {
            var now = _timeProvider.GetTimestamp();
            var elapsed = _timeProvider.GetElapsedTime(_lastTimestamp, now).TotalSeconds;
            _lastTimestamp = now;
            Interlocked.Exchange(ref _lastActivityUtcTicks, _timeProvider.GetUtcNow().UtcTicks);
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
    private static readonly TimeSpan IdleBucketTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan IpConnectionWindowTimeout = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan PruneInterval = TimeSpan.FromMinutes(1);

    private readonly RealtimeOptions _options = options.Value;
    private readonly ConcurrentDictionary<string, TokenBucket> _connectionBuckets = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TokenBucket> _accountBuckets = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TokenBucket> _ipBuckets = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TokenBucket> _inputBuckets = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ConnectionWindow> _ipConnections = new(StringComparer.Ordinal);
    private readonly object _pruneGate = new();
    private long _nextPruneUtcTicks;

    public bool TryAcquireConnection(string remoteIp)
    {
        var now = timeProvider.GetUtcNow();
        PruneIfDue(now);
        var window = _ipConnections.AddOrUpdate(
            remoteIp,
            _ => new ConnectionWindow(now, 1),
            (_, current) => now - current.WindowStart >= IpConnectionWindowTimeout
                ? new ConnectionWindow(now, 1)
                : current with { Count = current.Count + 1 });

        return window.Count <= Math.Max(1, _options.IpConnectionsPerMinute);
    }

    public bool TryAcquireConnectionMessage(string connectionId)
    {
        PruneIfDue(timeProvider.GetUtcNow());
        return _connectionBuckets
            .GetOrAdd(connectionId, _ => new TokenBucket(_options.ConnectionMessagesBurst, _options.ConnectionMessagesPerSecond, timeProvider))
            .TryTake();
    }

    public bool TryAcquireAccountMessage(string playerId)
    {
        PruneIfDue(timeProvider.GetUtcNow());
        return _accountBuckets
            .GetOrAdd(playerId, _ => new TokenBucket(Math.Max(20, _options.AccountMessagesPerSecond), _options.AccountMessagesPerSecond, timeProvider))
            .TryTake();
    }

    public bool TryAcquireIpMessage(string remoteIp)
    {
        PruneIfDue(timeProvider.GetUtcNow());
        return _ipBuckets
            .GetOrAdd(remoteIp, _ => new TokenBucket(Math.Max(50, _options.IpMessagesPerSecond), _options.IpMessagesPerSecond, timeProvider))
            .TryTake();
    }

    public bool TryAcquireInput(string playerId)
    {
        PruneIfDue(timeProvider.GetUtcNow());
        return _inputBuckets
            .GetOrAdd(playerId, _ => new TokenBucket(Math.Max(1, _options.InputRateLimitBurst), Math.Max(1, _options.InputRateLimitHz), timeProvider))
            .TryTake();
    }

    public void RemoveConnection(string connectionId) => _connectionBuckets.TryRemove(connectionId, out _);

    internal int ConnectionBucketCount => _connectionBuckets.Count;

    internal int AccountBucketCount => _accountBuckets.Count;

    internal int IpBucketCount => _ipBuckets.Count;

    internal int InputBucketCount => _inputBuckets.Count;

    internal int IpConnectionWindowCount => _ipConnections.Count;

    internal int TotalTrackedCount =>
        _connectionBuckets.Count
        + _accountBuckets.Count
        + _ipBuckets.Count
        + _inputBuckets.Count
        + _ipConnections.Count;

    internal int PruneNow() => Prune(timeProvider.GetUtcNow());

    private void PruneIfDue(DateTimeOffset now)
    {
        if (now.UtcTicks < Interlocked.Read(ref _nextPruneUtcTicks))
        {
            return;
        }

        lock (_pruneGate)
        {
            if (now.UtcTicks < _nextPruneUtcTicks)
            {
                return;
            }

            _nextPruneUtcTicks = now.Add(PruneInterval).UtcTicks;
            Prune(now);
        }
    }

    private int Prune(DateTimeOffset now)
    {
        var bucketCutoffUtcTicks = now.Subtract(IdleBucketTimeout).UtcTicks;
        var removed = 0;
        removed += PruneIdleBuckets(_connectionBuckets, bucketCutoffUtcTicks);
        removed += PruneIdleBuckets(_accountBuckets, bucketCutoffUtcTicks);
        removed += PruneIdleBuckets(_ipBuckets, bucketCutoffUtcTicks);
        removed += PruneIdleBuckets(_inputBuckets, bucketCutoffUtcTicks);

        var windowCutoff = now.Subtract(IpConnectionWindowTimeout);
        foreach (var (key, window) in _ipConnections)
        {
            if (window.WindowStart <= windowCutoff
                && ((ICollection<KeyValuePair<string, ConnectionWindow>>)_ipConnections)
                    .Remove(new KeyValuePair<string, ConnectionWindow>(key, window)))
            {
                removed++;
            }
        }

        return removed;
    }

    private static int PruneIdleBuckets(ConcurrentDictionary<string, TokenBucket> buckets, long cutoffUtcTicks)
    {
        var removed = 0;
        foreach (var (key, bucket) in buckets)
        {
            if (bucket.LastActivityUtcTicks <= cutoffUtcTicks && buckets.TryRemove(key, out _))
            {
                removed++;
            }
        }

        return removed;
    }

    private sealed record ConnectionWindow(DateTimeOffset WindowStart, int Count);
}
