using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.World;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Hogsmeade.Tests.World;

public sealed class WorldCatalogAndModuleTests
{
    [Fact]
    public async Task WorldModule_RegistersServices_WithoutRequiringRedis()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["World:InstancePlayerLimit"] = "50",
                ["World:WorldSeed"] = "424242",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWorldModule(configuration);

        await using var provider = services.BuildServiceProvider();
        Assert.IsType<ChunkGenerator>(provider.GetRequiredService<IChunkGenerator>());
        Assert.IsType<InstanceRegistry>(provider.GetRequiredService<IInstanceRegistry>());
        Assert.IsType<InMemoryWorldCatalog>(provider.GetRequiredService<IWorldCatalog>());

        var director = provider.GetRequiredService<IWorldDirector>();
        Assert.Equal(424242L, director.WorldSeed);

        var join = await director.JoinWorldAsync("p1");
        Assert.True(join.Success);
        var handoff = await director.BeginHandoffAsync("p1", "d_0_1", 1UL, join.Value!.SpawnPoint);
        Assert.True(handoff.Success);
        var complete = await director.CompleteHandoffAsync(handoff.Value!.TransferId, handoff.Value.TransferToken, 2UL);
        Assert.True(complete.Success);
        Assert.Equal("d_0_1:i0", complete.Value!.InstanceId);
    }

    [Fact]
    public void WorldModule_CanRegisterRedisCatalog_WhenEnabled()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["World:EnableRedisCatalog"] = "true",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConnectionMultiplexer>(_ => throw new InvalidOperationException("Must not connect during registration."));
        services.AddWorldModule(configuration);

        using var provider = services.BuildServiceProvider();
        var descriptor = Assert.Single(services, d => d.ServiceType == typeof(IWorldCatalog));
        Assert.Equal(typeof(RedisWorldCatalog), descriptor.ImplementationType);
    }

    [Fact]
    public async Task InMemoryWorldCatalog_TracksInstancesPresenceAndOwnership()
    {
        var catalog = new InMemoryWorldCatalog();
        var entry = new WorldInstanceCatalogEntry("d_0_0:i0", DistrictKey.Default, 0, WorldInstanceStatus.Active, 1, "node1", "ws://node1/ws", 1000);

        await catalog.RegisterOrUpdateInstanceAsync(entry, TimeSpan.FromSeconds(30));
        var instances = await catalog.GetDistrictInstancesAsync(DistrictKey.Default);
        Assert.Single(instances);

        Assert.True(await catalog.TryAcquireOwnershipAsync("d_0_0:i0", "node1", TimeSpan.FromSeconds(30)));
        Assert.False(await catalog.TryAcquireOwnershipAsync("d_0_0:i0", "node2", TimeSpan.FromSeconds(30)));
        await catalog.ReleaseOwnershipAsync("d_0_0:i0", "node2");
        Assert.False(await catalog.TryAcquireOwnershipAsync("d_0_0:i0", "node2", TimeSpan.FromSeconds(30)));
        await catalog.ReleaseOwnershipAsync("d_0_0:i0", "node1");
        Assert.True(await catalog.TryAcquireOwnershipAsync("d_0_0:i0", "node2", TimeSpan.FromSeconds(30)));

        var p1 = new PlayerPresenceEntry("p1", DistrictKey.Default, "d_0_0:i0", 10f, 20f, null, 1, false, 1000);
        await catalog.UpsertPlayerPresenceAsync(p1);
        await catalog.UpsertPlayerPresenceAsync(p1 with { InstanceId = "d_0_0:i1" });

        Assert.Empty(await catalog.GetInstancePresenceAsync("d_0_0:i0"));
        Assert.Single(await catalog.GetInstancePresenceAsync("d_0_0:i1"));

        await catalog.UpsertPlayerPresenceAsync(p1 with { IsInTransit = true });
        Assert.Empty(await catalog.GetInstancePresenceAsync("d_0_0:i1"));

        await catalog.RemovePlayerPresenceAsync("p1");
        Assert.Empty(await catalog.GetInstancePresenceAsync("d_0_0:i1"));
    }

    private class NoopProxy : System.Reflection.DispatchProxy
    {
        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args) =>
            throw new NotSupportedException("Redis connection must not be used in key builder tests.");
    }

    [Fact]
    public void RedisWorldCatalog_UsesNamespacedKeysAndAtomicLuaScripts()
    {
        var options = Options.Create(new WorldOptions { RedisKeyPrefix = "test:world" });
        var multiplexer = System.Reflection.DispatchProxy.Create<IConnectionMultiplexer, NoopProxy>();
        var catalog = new RedisWorldCatalog(multiplexer, options);

        Assert.Equal("test:world:instance:d_-1_0:i2", catalog.InstanceRedisKey("d_-1_0:i2").ToString());
        Assert.Equal("test:world:district:d_-1_0:instances", catalog.DistrictRedisKey(new DistrictKey(-1, 0)).ToString());
        Assert.Equal("test:world:presence:p1", catalog.PresenceRedisKey("p1").ToString());
        Assert.Equal("test:world:instance_players:d_0_0:i0", catalog.InstancePlayersRedisKey("d_0_0:i0").ToString());
        Assert.Equal("test:world:lock:d_0_0:i0", catalog.LockRedisKey("d_0_0:i0").ToString());

        Assert.Contains("redis.call('EXPIRE'", RedisWorldCatalog.HeartbeatInstanceScript);
        Assert.Contains("redis.call('SREM'", RedisWorldCatalog.UpsertPresenceScript);
        Assert.Contains("redis.call('SREM'", RedisWorldCatalog.RemovePresenceScript);
        Assert.Contains("redis.call('SREM'", RedisWorldCatalog.RemoveInstanceScript);
    }

    [Fact]
    public async Task WorldProtocolMapping_ProducesExpectedProtoMessages()
    {
        var services = new ServiceCollection();
        services.AddWorldModule(new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();
        var director = provider.GetRequiredService<IWorldDirector>();

        var assignment = (await director.JoinWorldAsync("p1")).Value!;
        var assignedProto = assignment.ToInstanceAssigned("tok");
        Assert.Equal("d_0_0:i0", assignedProto.InstanceId);
        Assert.Equal("tok", assignedProto.TransferToken);
        Assert.Equal(1UL, assignedProto.FencingSessionId);

        var ticket = (await director.BeginHandoffAsync("p1", "d_1_0", 1UL, assignment.SpawnPoint)).Value!;
        var beginProto = ticket.ToTransferBegin();
        Assert.Equal(ticket.TransferId, beginProto.TransferId);
        Assert.Equal("d_1_0:i0", beginProto.InstanceId);
        Assert.Equal(2UL, beginProto.FencingSessionId);

        var errorProto = new WorldError(ErrorCode.StaleFencingSession, "stale").ToProtocolError("req-1");
        Assert.Equal(ErrorCode.StaleFencingSession, errorProto.Code);
        Assert.True(errorProto.Fatal);
        Assert.Equal("req-1", errorProto.RequestId);
    }
}
