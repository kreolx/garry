using Hogsmeade.Server.Modules.Realtime;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Tests.Realtime;

public sealed class RateLimiterPruningTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void PruneNow_RemovesExpiredConnectionWindowsFirst_AndIdleBucketsAfterTenMinutes()
    {
        var time = new ManualTimeProvider(Start);
        var limiters = CreateLimiters(time);

        Assert.True(limiters.TryAcquireConnection("203.0.113.1"));
        Assert.True(limiters.TryAcquireConnectionMessage("conn-1"));
        Assert.True(limiters.TryAcquireAccountMessage("player-1"));
        Assert.True(limiters.TryAcquireIpMessage("203.0.113.1"));
        Assert.True(limiters.TryAcquireInput("player-1"));
        Assert.Equal(5, limiters.TotalTrackedCount);

        time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(0, limiters.PruneNow());
        Assert.Equal(5, limiters.TotalTrackedCount);

        time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(1, limiters.PruneNow());
        Assert.Equal(0, limiters.IpConnectionWindowCount);
        Assert.Equal(1, limiters.ConnectionBucketCount);
        Assert.Equal(1, limiters.AccountBucketCount);
        Assert.Equal(1, limiters.IpBucketCount);
        Assert.Equal(1, limiters.InputBucketCount);

        time.Advance(TimeSpan.FromMinutes(8));
        Assert.Equal(4, limiters.PruneNow());
        Assert.Equal(0, limiters.TotalTrackedCount);
    }

    [Fact]
    public void PruneNow_KeepsRecentlyActiveEntries_AndPrunesOnlyIdleOnes()
    {
        var time = new ManualTimeProvider(Start);
        var limiters = CreateLimiters(time);

        TouchAll(limiters, "idle-conn", "idle-player", "203.0.113.10");

        time.Advance(TimeSpan.FromMinutes(6));
        TouchAll(limiters, "active-conn", "active-player", "203.0.113.11");

        time.Advance(TimeSpan.FromMinutes(5));
        // 4 idle buckets + the active connection's window (older than 1 minute) are pruned.
        Assert.Equal(5, limiters.PruneNow());

        Assert.Equal(1, limiters.ConnectionBucketCount);
        Assert.Equal(1, limiters.AccountBucketCount);
        Assert.Equal(1, limiters.IpBucketCount);
        Assert.Equal(1, limiters.InputBucketCount);

        time.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal(4, limiters.PruneNow());
        Assert.Equal(0, limiters.TotalTrackedCount);
    }

    [Fact]
    public void LazyPruning_RunsAutomaticallyOnHotPath_AfterTimeAdvance()
    {
        var time = new ManualTimeProvider(Start);
        var limiters = CreateLimiters(time);

        TouchAll(limiters, "conn-old", "player-old", "198.51.100.20");
        Assert.Equal(5, limiters.TotalTrackedCount);

        time.Advance(TimeSpan.FromMinutes(11));

        // A regular rate-limit check (without calling PruneNow) triggers throttled lazy pruning.
        Assert.True(limiters.TryAcquireAccountMessage("player-new"));

        Assert.Equal(1, limiters.AccountBucketCount);
        Assert.Equal(0, limiters.ConnectionBucketCount);
        Assert.Equal(0, limiters.IpBucketCount);
        Assert.Equal(0, limiters.InputBucketCount);
        Assert.Equal(0, limiters.IpConnectionWindowCount);
        Assert.Equal(1, limiters.TotalTrackedCount);
    }

    [Fact]
    public void RejectedAttempts_KeepBucketActive_SoFloodedKeysAreNotPrunedMidAttack()
    {
        var time = new ManualTimeProvider(Start);
        var limiters = CreateLimiters(time, new RealtimeOptions { InputRateLimitBurst = 1, InputRateLimitHz = 1 });

        Assert.True(limiters.TryAcquireInput("flooder"));
        Assert.False(limiters.TryAcquireInput("flooder"));

        time.Advance(TimeSpan.FromMinutes(9));
        // Consume the token refilled during the idle window, then hit the limit again.
        Assert.True(limiters.TryAcquireInput("flooder"));
        Assert.False(limiters.TryAcquireInput("flooder"));

        time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(0, limiters.PruneNow());
        Assert.Equal(1, limiters.InputBucketCount);

        time.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal(1, limiters.PruneNow());
        Assert.Equal(0, limiters.InputBucketCount);
    }

    [Fact]
    public void ConnectionWindow_StillEnforcesPerMinuteLimit_AndResetsAfterWindowExpires()
    {
        var time = new ManualTimeProvider(Start);
        var limiters = CreateLimiters(time, new RealtimeOptions { IpConnectionsPerMinute = 2 });

        Assert.True(limiters.TryAcquireConnection("203.0.113.50"));
        Assert.True(limiters.TryAcquireConnection("203.0.113.50"));
        Assert.False(limiters.TryAcquireConnection("203.0.113.50"));
        Assert.True(limiters.TryAcquireConnection("203.0.113.51"));

        time.Advance(TimeSpan.FromSeconds(30));
        Assert.False(limiters.TryAcquireConnection("203.0.113.50"));

        time.Advance(TimeSpan.FromSeconds(31));
        Assert.True(limiters.TryAcquireConnection("203.0.113.50"));
    }

    [Fact]
    public void TokenBucketSemantics_AndRemoveConnection_RemainUnchanged()
    {
        var time = new ManualTimeProvider(Start);
        var limiters = CreateLimiters(time, new RealtimeOptions
        {
            ConnectionMessagesBurst = 2,
            ConnectionMessagesPerSecond = 1,
            AccountMessagesPerSecond = 20,
            IpMessagesPerSecond = 50,
            InputRateLimitBurst = 2,
            InputRateLimitHz = 1,
        });

        Assert.True(limiters.TryAcquireConnectionMessage("conn-1"));
        Assert.True(limiters.TryAcquireConnectionMessage("conn-1"));
        Assert.False(limiters.TryAcquireConnectionMessage("conn-1"));

        limiters.RemoveConnection("conn-1");
        Assert.Equal(0, limiters.ConnectionBucketCount);
        Assert.True(limiters.TryAcquireConnectionMessage("conn-1"));

        for (var i = 0; i < 20; i++)
        {
            Assert.True(limiters.TryAcquireAccountMessage("player-1"));
        }
        Assert.False(limiters.TryAcquireAccountMessage("player-1"));

        for (var i = 0; i < 50; i++)
        {
            Assert.True(limiters.TryAcquireIpMessage("203.0.113.99"));
        }
        Assert.False(limiters.TryAcquireIpMessage("203.0.113.99"));

        Assert.True(limiters.TryAcquireInput("player-1"));
        Assert.True(limiters.TryAcquireInput("player-1"));
        Assert.False(limiters.TryAcquireInput("player-1"));
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.True(limiters.TryAcquireInput("player-1"));
        Assert.False(limiters.TryAcquireInput("player-1"));
    }

    private static RealtimeRateLimiters CreateLimiters(TimeProvider timeProvider, RealtimeOptions? options = null) =>
        new(timeProvider, Options.Create(options ?? new RealtimeOptions()));

    private static void TouchAll(RealtimeRateLimiters limiters, string connectionId, string playerId, string remoteIp)
    {
        Assert.True(limiters.TryAcquireConnection(remoteIp));
        Assert.True(limiters.TryAcquireConnectionMessage(connectionId));
        Assert.True(limiters.TryAcquireAccountMessage(playerId));
        Assert.True(limiters.TryAcquireIpMessage(remoteIp));
        Assert.True(limiters.TryAcquireInput(playerId));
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
