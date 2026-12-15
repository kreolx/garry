using System.Numerics;
using Hogsmeade.Contracts;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.World;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Tests.World;

public sealed class WorldDirectorTests
{
    private static WorldDirector CreateDirector(int limit = ProtocolConstants.DefaultInstancePlayerLimit, IWorldCatalog? catalog = null)
    {
        var options = Options.Create(new WorldOptions
        {
            InstancePlayerLimit = limit,
            WorldSeed = 123456L,
            GeneratorVersion = 1,
            NodeId = "test-node",
            PublicEndpointUrl = "ws://localhost:8080/ws",
        });
        return new WorldDirector(options, new InstanceRegistry(), catalog);
    }

    [Fact]
    public async Task Join_FirstFiftyPlayers_ShareInstance_AndFiftyFirstSpillsToNext()
    {
        var director = CreateDirector(limit: 50);

        for (var i = 1; i <= 50; i++)
        {
            var result = await director.JoinWorldAsync($"p{i}");
            Assert.True(result.Success);
            Assert.Equal("d_0_0:i0", result.Value!.InstanceId);
            Assert.Equal(1UL, result.Value.FencingSessionId);
            Assert.Equal(123456L, result.Value.WorldSeed);
            Assert.Equal(1u, result.Value.GeneratorVersion);
            Assert.Equal(0, result.Value.DistrictOriginChunkX);
            Assert.Equal(0, result.Value.DistrictOriginChunkY);
        }

        Assert.Equal(50, director.GetInstance("d_0_0:i0")!.PlayerCount);
        Assert.Equal(WorldInstanceStatus.Active, director.GetInstance("d_0_0:i0")!.Status);

        var fiftyFirst = await director.JoinWorldAsync("p51");
        Assert.True(fiftyFirst.Success);
        Assert.Equal("d_0_0:i1", fiftyFirst.Value!.InstanceId);
        Assert.Equal(50, director.GetInstance("d_0_0:i0")!.PlayerCount);
        Assert.Equal(1, director.GetInstance("d_0_0:i1")!.PlayerCount);
        Assert.Equal(51, director.GetDistrictInstances().Sum(i => i.PlayerCount));
    }

    [Fact]
    public async Task Join_PreferredFriendInstance_JoinsFriendWhenSpaceAvailable()
    {
        var director = CreateDirector(limit: 50);
        var friendJoin = await director.JoinWorldAsync("friend");
        Assert.Equal("d_0_0:i0", friendJoin.Value!.InstanceId);
        for (var i = 0; i < 48; i++)
        {
            await director.JoinWorldAsync($"filler{i}");
        }

        Assert.Equal(1, director.GetInstance("d_0_0:i0")!.AvailableSlots);
        var joinFriend = await director.JoinWorldAsync("late-friend", preferredInstanceId: "d_0_0:i0");

        Assert.True(joinFriend.Success, $"{joinFriend.Error.Code}: {joinFriend.Error.Message}");
        Assert.Equal("d_0_0:i0", joinFriend.Value!.InstanceId);
        Assert.Contains(director.GetInstancePlayers("d_0_0:i0"), p => p.PlayerId == "friend");
        Assert.Contains(director.GetInstancePlayers("d_0_0:i0"), p => p.PlayerId == "late-friend");
        Assert.Equal(50, director.GetInstance("d_0_0:i0")!.PlayerCount);

        var overflow = await director.JoinWorldAsync("next");
        Assert.Equal("d_0_0:i1", overflow.Value!.InstanceId);
    }

    [Fact]
    public async Task Join_PreferredFriendInstance_WhenFull_IsRejectedWithoutSpillover()
    {
        var director = CreateDirector(limit: 3);
        for (var i = 0; i < 3; i++)
        {
            await director.JoinWorldAsync($"p{i}");
        }

        var result = await director.JoinWorldAsync("friend", preferredInstanceId: "d_0_0:i0");

        Assert.False(result.Success);
        Assert.Equal(ErrorCode.InstanceFull, result.Error.Code);
        Assert.Single(director.GetDistrictInstances());
        Assert.Null(director.GetPlayer("friend"));
    }

    [Fact]
    public async Task Join_PreferredMissingInstance_ReturnsInstanceNotFound()
    {
        var director = CreateDirector();
        var result = await director.JoinWorldAsync("p1", preferredInstanceId: "d_0_0:i99");

        Assert.False(result.Success);
        Assert.Equal(ErrorCode.InstanceNotFound, result.Error.Code);
    }

    [Fact]
    public async Task Join_PreferredInstanceFromAnotherDistrict_ReturnsInstanceNotFound()
    {
        var director = CreateDirector();
        await director.JoinWorldAsync("p1", "d_1_0");

        var result = await director.JoinWorldAsync("p2", "d_0_0", "d_1_0:i0");

        Assert.False(result.Success);
        Assert.Equal(ErrorCode.InstanceNotFound, result.Error.Code);
    }

    [Fact]
    public async Task Instances_DoNotSharePlayersOrState()
    {
        var director = CreateDirector(limit: 2);
        await director.JoinWorldAsync("a1");
        await director.JoinWorldAsync("a2");
        await director.JoinWorldAsync("b1");
        await director.JoinWorldAsync("c1", "d_1_0");

        var inst0 = director.GetInstancePlayers("d_0_0:i0").Select(p => p.PlayerId).ToArray();
        var inst1 = director.GetInstancePlayers("d_0_0:i1").Select(p => p.PlayerId).ToArray();
        var otherDistrict = director.GetInstancePlayers("d_1_0:i0").Select(p => p.PlayerId).ToArray();

        Assert.Equal(["a1", "a2"], inst0);
        Assert.Equal(["b1"], inst1);
        Assert.Equal(["c1"], otherDistrict);

        var update = director.UpdatePlayerState("a1", 1UL, new Vector2(500f, 600f), null);
        Assert.True(update.Success);

        Assert.Equal(new Vector2(500f, 600f), director.GetPlayer("a1")!.Position);
        Assert.DoesNotContain(director.GetInstancePlayers("d_0_0:i1"), p => p.PlayerId == "a1");
        Assert.DoesNotContain(director.GetInstancePlayers("d_1_0:i0"), p => p.PlayerId == "a1");
    }

    [Fact]
    public async Task EmptyInstance_Sleeps_AndWakesOnPreferredJoin()
    {
        var director = CreateDirector(limit: 2);
        await director.JoinWorldAsync("p1");
        await director.JoinWorldAsync("p2");
        var third = await director.JoinWorldAsync("p3");

        Assert.Equal("d_0_0:i1", third.Value!.InstanceId);
        var left = await director.LeaveWorldAsync("p3", 1UL);
        Assert.True(left.Success);
        Assert.True(left.Value!.WentToSleep);
        Assert.Equal(WorldInstanceStatus.Sleeping, director.GetInstance("d_0_0:i1")!.Status);
        Assert.Equal(WorldInstanceStatus.Active, director.GetInstance("d_0_0:i0")!.Status);

        var rejoin = await director.JoinWorldAsync("p4", preferredInstanceId: "d_0_0:i1");
        Assert.True(rejoin.Success);
        Assert.Equal(WorldInstanceStatus.Active, director.GetInstance("d_0_0:i1")!.Status);
        Assert.Equal(1, director.GetInstance("d_0_0:i1")!.PlayerCount);
    }

    [Fact]
    public async Task Leave_WithStaleFencing_IsRejected_AndDuplicateJoinRejected()
    {
        var director = CreateDirector();
        await director.JoinWorldAsync("p1");
        director.UpdatePlayerState("p1", 1UL, new Vector2(100f, 100f), null);

        var staleLeave = await director.LeaveWorldAsync("p1", 0UL);
        Assert.False(staleLeave.Success);
        Assert.Equal(ErrorCode.StaleFencingSession, staleLeave.Error.Code);

        var duplicate = await director.JoinWorldAsync("p1");
        Assert.False(duplicate.Success);
        Assert.Equal(ErrorCode.Conflict, duplicate.Error.Code);

        var reconnect = director.BuildReconnectAssignment("p1", 1UL);
        Assert.True(reconnect.Success);
        Assert.Equal(new Vector2(100f, 100f), reconnect.Value!.SpawnPoint);
    }

    [Fact]
    public async Task Join_InvalidDistrictId_ReturnsInvalidPayload()
    {
        var director = CreateDirector();
        var result = await director.JoinWorldAsync("p1", "bad-district");
        Assert.False(result.Success);
        Assert.Equal(ErrorCode.InvalidPayload, result.Error.Code);
    }

    [Fact]
    public async Task ConcurrentJoins_RespectCapacityAndNeverDuplicatePlayers()
    {
        var director = CreateDirector(limit: 50);
        var tasks = Enumerable.Range(0, 205)
            .Select(i => Task.Run(() => director.JoinWorldAsync($"p{i}")))
            .ToArray();

        var results = await Task.WhenAll(tasks);

        Assert.All(results, r => Assert.True(r.Success));
        var instances = director.GetDistrictInstances();
        Assert.Equal(5, instances.Count);
        Assert.Equal([50, 50, 50, 50, 5], instances.Select(i => i.PlayerCount).ToArray());
        Assert.Equal(205, director.ActivePlayerCount);

        var allPlayerIds = instances.SelectMany(i => director.GetInstancePlayers(i.InstanceId)).Select(p => p.PlayerId).ToArray();
        Assert.Equal(205, allPlayerIds.Distinct(StringComparer.Ordinal).Count());
    }
}
