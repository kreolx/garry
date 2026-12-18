using System.Numerics;
using Hogsmeade.Server.Modules.World;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Tests.World;

public sealed class HandoffSpawnResolverTests
{
    private const long Seed = 77L;
    private const uint Version = 2;

    private static WorldDirector CreateDirector()
    {
        var options = Options.Create(new WorldOptions
        {
            WorldSeed = Seed,
            GeneratorVersion = Version,
            NodeId = "node-spawn",
        });
        return new WorldDirector(options, new InstanceRegistry());
    }

    private static (float MinX, float MinY, float MaxX, float MaxY) DistrictBounds(DistrictKey district)
    {
        var (originChunkX, originChunkY) = WorldMath.DistrictOriginChunk(district);
        var minX = (float)((long)originChunkX * (long)WorldMath.ChunkSizePx);
        var minY = (float)((long)originChunkY * (long)WorldMath.ChunkSizePx);
        var size = WorldMath.DistrictSizeChunks * WorldMath.ChunkSizePx;
        return (minX, minY, minX + size, minY + size);
    }

    private static void AssertInsideDistrict(Vector2 point, DistrictKey district)
    {
        var (minX, minY, maxX, maxY) = DistrictBounds(district);
        Assert.True(point.X >= minX && point.X < maxX, $"Spawn X {point.X} is outside district {district.Id} [{minX}, {maxX}).");
        Assert.True(point.Y >= minY && point.Y < maxY, $"Spawn Y {point.Y} is outside district {district.Id} [{minY}, {maxY}).");
    }

    private static void AssertCircleFreeInGeneratedWorld(
        Vector2 point,
        float radius = WorldCollision.DefaultPlayerRadiusPx,
        long seed = Seed,
        uint version = Version)
    {
        var generator = new ChunkGenerator();
        var (minChunkX, minChunkY) = WorldMath.ChunkFromWorld(point.X - radius, point.Y - radius);
        var (maxChunkX, maxChunkY) = WorldMath.ChunkFromWorld(point.X + radius, point.Y + radius);

        for (var cx = minChunkX; cx <= maxChunkX; cx++)
        {
            for (var cy = minChunkY; cy <= maxChunkY; cy++)
            {
                var chunk = generator.Generate(seed, version, cx, cy);
                Assert.True(
                    WorldCollision.IsCircleFree(point, radius, chunk.Collisions),
                    $"Spawn {point} intersects collision in chunk ({cx}, {cy}).");
            }
        }
    }

    private static async Task<(HandoffTicket Ticket, WorldAssignment Assignment)> CrossDistrictAsync(
        WorldDirector director,
        string playerId,
        string targetDistrictId,
        Vector2 transition)
    {
        if (director.GetPlayer(playerId) is null)
        {
            var join = await director.JoinWorldAsync(playerId);
            Assert.True(join.Success);
        }

        var fencing = director.GetPlayer(playerId)!.FencingSessionId;
        var begin = await director.BeginHandoffAsync(playerId, targetDistrictId, fencing, transition);
        Assert.True(begin.Success, $"{begin.Error.Code}: {begin.Error.Message}");

        var ticket = begin.Value!;
        var complete = await director.CompleteHandoffAsync(ticket.TransferId, ticket.TransferToken, ticket.FencingSessionId);
        Assert.True(complete.Success, $"{complete.Error.Code}: {complete.Error.Message}");
        return (ticket, complete.Value!);
    }

    [Fact]
    public void Resolve_EastBoundaryCrossing_PlacesPlayerJustInsideTargetDistrictNearTransition()
    {
        var target = new DistrictKey(1, 0);
        var transition = new Vector2(16382f, 1040f);

        var spawn = WorldSpawnResolver.ResolveHandoffSpawnPoint(Seed, Version, target, transition);

        AssertInsideDistrict(spawn, target);
        Assert.InRange(spawn.X, 16384f, 16384f + 32f);
        Assert.True(Vector2.Distance(spawn, transition) < 64f);

        var plazaSpawn = ChunkGenerator.GetDistrictSpawnPoint(target);
        var (minX, minY, maxX, maxY) = DistrictBounds(target);
        var geometricCenter = new Vector2((minX + maxX) * 0.5f, (minY + maxY) * 0.5f);
        Assert.NotEqual(plazaSpawn, spawn);
        Assert.True(Vector2.Distance(spawn, transition) < Vector2.Distance(plazaSpawn, transition));
        Assert.True(Vector2.Distance(spawn, geometricCenter) > 3000f);
        AssertCircleFreeInGeneratedWorld(spawn);
    }

    [Theory]
    [InlineData("d_1_0", 16382f, 1040f)]
    [InlineData("d_-1_0", 2f, 1040f)]
    [InlineData("d_0_1", 1040f, 16382f)]
    [InlineData("d_0_-1", 1040f, 2f)]
    [InlineData("d_1_1", 16382f, 16382f)]
    [InlineData("d_-1_-1", 2f, 2f)]
    [InlineData("d_1_-1", 16382f, -2f)]
    [InlineData("d_-1_1", -2f, 16382f)]
    public void Resolve_AllCardinalAndCornerCrossings_StayCloseToTransitionAndWalkable(
        string targetDistrictId,
        float transitionX,
        float transitionY)
    {
        var target = DistrictKey.Parse(targetDistrictId);
        var transition = new Vector2(transitionX, transitionY);
        var center = ChunkGenerator.GetDistrictSpawnPoint(target);

        var spawn = WorldSpawnResolver.ResolveHandoffSpawnPoint(Seed, Version, target, transition);

        AssertInsideDistrict(spawn, target);
        Assert.True(Vector2.Distance(spawn, transition) < 96f, $"Spawn {spawn} too far from transition {transition}.");
        Assert.NotEqual(center, spawn);
        Assert.True(
            Vector2.Distance(spawn, transition) < Vector2.Distance(center, transition),
            "Boundary handoff must be closer to the crossing than the district plaza spawn.");
        var (minX, minY, maxX, maxY) = DistrictBounds(target);
        var geometricCenter = new Vector2((minX + maxX) * 0.5f, (minY + maxY) * 0.5f);
        Assert.True(Vector2.Distance(spawn, geometricCenter) > 3000f);
        AssertCircleFreeInGeneratedWorld(spawn);
    }

    [Theory]
    [InlineData(-1, 0, -16360f, 6000f)]
    [InlineData(-2, -3, -32760f, -40000f)]
    [InlineData(-3, -2, -40000f, -32760f)]
    [InlineData(-5, -7, -66000f, -114680f)]
    public void Resolve_NegativeDistricts_HandleNegativeWorldCoordinates(
        int districtX,
        int districtY,
        float transitionX,
        float transitionY)
    {
        var target = new DistrictKey(districtX, districtY);
        var transition = new Vector2(transitionX, transitionY);

        var spawn = WorldSpawnResolver.ResolveHandoffSpawnPoint(Seed, Version, target, transition);

        AssertInsideDistrict(spawn, target);
        Assert.True(Vector2.Distance(spawn, transition) < 128f);
        AssertCircleFreeInGeneratedWorld(spawn);
    }

    [Fact]
    public void Resolve_BlockedTransitionOnSolidCollider_SearchesOutwardForNearestWalkableTileCenter()
    {
        var target = new DistrictKey(1, 0);
        var (originChunkX, originChunkY) = WorldMath.DistrictOriginChunk(target);
        var plazaChunk = new ChunkGenerator().Generate(Seed, Version, originChunkX, originChunkY);
        var solid = plazaChunk.Collisions.First(c =>
            c.Bounds.Width >= 10f &&
            c.Bounds.Height >= 10f &&
            c.Bounds.X > 16384f + 128f &&
            c.Bounds.Y > 128f);
        var blocked = new Vector2(
            solid.Bounds.X + solid.Bounds.Width * 0.5f,
            solid.Bounds.Y + solid.Bounds.Height * 0.5f);

        Assert.False(WorldCollision.IsCircleFree(blocked, WorldCollision.DefaultPlayerRadiusPx, plazaChunk.Collisions));

        var spawn = WorldSpawnResolver.ResolveHandoffSpawnPoint(Seed, Version, target, blocked);

        AssertInsideDistrict(spawn, target);
        Assert.NotEqual(blocked, spawn);
        Assert.Equal(0f, (spawn.X - 16f) % WorldMath.TileSizePx);
        Assert.Equal(0f, (spawn.Y - 16f) % WorldMath.TileSizePx);
        Assert.True(Vector2.Distance(spawn, blocked) < 512f);
        AssertCircleFreeInGeneratedWorld(spawn);
    }

    [Fact]
    public void Resolve_BlockedClampedBoundaryCandidate_SearchesOutwardToWalkableTileInsideDistrict()
    {
        var target = new DistrictKey(1, 0);
        var transition = new Vector2(16382f, 400f);
        const float radius = 80f;
        var clampedCandidate = new Vector2(16384f + radius + 1f, transition.Y);
        var generator = new ChunkGenerator();

        // Generated colliders stay at least 32px inside every chunk rim, so the default player
        // radius always has a clear clamped candidate on a district seam. A larger radius reaches
        // into the chunk interior where deterministic yard decor / buildings can block the candidate.
        var blockedSeed = Enumerable.Range(1, 256)
            .Select(seed => (long)seed)
            .FirstOrDefault(seed =>
            {
                var (cx, cy) = WorldMath.ChunkFromWorld(clampedCandidate.X, clampedCandidate.Y);
                var chunk = generator.Generate(seed, 1u, cx, cy);
                return !WorldCollision.IsCircleFree(clampedCandidate, radius, chunk.Collisions);
            });

        Assert.True(blockedSeed != 0, "Expected a deterministic seed where the clamped boundary candidate is blocked.");

        var spawn = WorldSpawnResolver.ResolveHandoffSpawnPoint(blockedSeed, 1u, target, transition, radius);

        AssertInsideDistrict(spawn, target);
        Assert.NotEqual(clampedCandidate, spawn);
        Assert.Equal(0f, (spawn.X - 16f) % WorldMath.TileSizePx);
        Assert.Equal(0f, (spawn.Y - 16f) % WorldMath.TileSizePx);
        Assert.True(Vector2.Distance(spawn, transition) < 512f);
        Assert.True(Vector2.Distance(spawn, transition) < Vector2.Distance(ChunkGenerator.GetDistrictSpawnPoint(target), transition));
        AssertCircleFreeInGeneratedWorld(spawn, radius, blockedSeed, 1u);
    }

    [Fact]
    public void Resolve_IsDeterministicAcrossRepeatedCalls()
    {
        var target = new DistrictKey(-2, 3);
        var (minX, minY, maxX, maxY) = DistrictBounds(target);
        var transitions = new[]
        {
            new Vector2(minX - 10f, minY + 1500f),
            new Vector2(maxX + 25f, maxY + 25f),
            new Vector2((minX + maxX) * 0.5f, (minY + maxY) * 0.5f),
        };

        foreach (var transition in transitions)
        {
            var first = WorldSpawnResolver.ResolveHandoffSpawnPoint(Seed, Version, target, transition);
            for (var i = 0; i < 5; i++)
            {
                var next = WorldSpawnResolver.ResolveHandoffSpawnPoint(Seed, Version, target, transition);
                Assert.Equal(first, next);
            }
        }
    }

    [Fact]
    public void Resolve_LargerPlayerRadius_KeepsCircleInsideDistrictAndFree()
    {
        const float radius = 28f;
        var target = new DistrictKey(2, -1);
        var transition = new Vector2(32768f - 2f, -2f);

        var spawn = WorldSpawnResolver.ResolveHandoffSpawnPoint(Seed, Version, target, transition, radius);

        var (minX, minY, maxX, maxY) = DistrictBounds(target);
        Assert.InRange(spawn.X, minX + radius, maxX - radius);
        Assert.InRange(spawn.Y, minY + radius, maxY - radius);
        AssertCircleFreeInGeneratedWorld(spawn, radius);
    }

    [Fact]
    public void Resolve_ExtremeNegativeDistrictCoordinates_DoNotOverflowOrThrow()
    {
        var target = new DistrictKey(-4096, -2048);
        var (minX, minY, maxX, maxY) = DistrictBounds(target);
        var transition = new Vector2(maxX + 50f, minY - 50f);

        var spawn = WorldSpawnResolver.ResolveHandoffSpawnPoint(Seed, Version, target, transition);

        Assert.True(spawn.X >= minX && spawn.X < maxX);
        Assert.True(spawn.Y >= minY && spawn.Y < maxY);
        Assert.True(float.IsFinite(spawn.X) && float.IsFinite(spawn.Y));
    }

    [Fact]
    public async Task Handoff_EastBoundaryCrossing_CompletesAtResolvedSpawnNearBoundary_NotCenter()
    {
        var director = CreateDirector();
        var transition = new Vector2(16382f, 1040f);

        var (ticket, assignment) = await CrossDistrictAsync(director, "p1", "d_1_0", transition);

        Assert.Equal(ticket.SpawnPoint, assignment.SpawnPoint);
        AssertInsideDistrict(assignment.SpawnPoint, new DistrictKey(1, 0));
        Assert.True(Vector2.Distance(assignment.SpawnPoint, transition) < 256f);

        var center = ChunkGenerator.GetDistrictSpawnPoint(new DistrictKey(1, 0));
        Assert.NotEqual(center, assignment.SpawnPoint);
        Assert.True(Vector2.Distance(assignment.SpawnPoint, transition) < Vector2.Distance(center, transition));
        Assert.True(Vector2.Distance(assignment.SpawnPoint, new Vector2(24576f, 8192f)) > 4000f);
        AssertCircleFreeInGeneratedWorld(assignment.SpawnPoint);

        var player = director.GetPlayer("p1")!;
        Assert.Equal(assignment.SpawnPoint, player.Position);
        Assert.Equal(assignment.SpawnPoint, player.LastSafePosition);
        Assert.False(player.IsInTransit);
    }

    [Theory]
    [InlineData("d_-1_0", 4f, 1040f)]
    [InlineData("d_0_1", 1040f, 16380f)]
    [InlineData("d_0_-1", 1040f, 4f)]
    [InlineData("d_1_1", 16380f, 16380f)]
    [InlineData("d_-1_-1", -2f, -2f)]
    public async Task Handoff_WestSouthNorthAndCornerCrossings_CompleteNearTransition(
        string targetDistrictId,
        float transitionX,
        float transitionY)
    {
        var director = CreateDirector();
        var target = DistrictKey.Parse(targetDistrictId);
        var transition = new Vector2(transitionX, transitionY);

        var (ticket, assignment) = await CrossDistrictAsync(director, "p1", targetDistrictId, transition);

        Assert.Equal(ticket.SpawnPoint, assignment.SpawnPoint);
        AssertInsideDistrict(assignment.SpawnPoint, target);
        Assert.True(Vector2.Distance(assignment.SpawnPoint, transition) < 256f);
        Assert.NotEqual(ChunkGenerator.GetDistrictSpawnPoint(target), assignment.SpawnPoint);
        AssertCircleFreeInGeneratedWorld(assignment.SpawnPoint);
    }

    [Fact]
    public async Task Handoff_ChainedCrossingsThroughNegativeDistricts_AlwaysSpawnInsideCurrentTarget()
    {
        var director = CreateDirector();
        await director.JoinWorldAsync("p1");

        var crossings = new[]
        {
            ("d_-1_0", new Vector2(2f, 1040f)),
            ("d_-1_-1", new Vector2(-3000f, 2f)),
            ("d_-2_-1", new Vector2(-16382f, -3000f)),
            ("d_-2_-2", new Vector2(-20000f, -16382f)),
        };

        foreach (var (targetId, transition) in crossings)
        {
            var (_, assignment) = await CrossDistrictAsync(director, "p1", targetId, transition);
            AssertInsideDistrict(assignment.SpawnPoint, DistrictKey.Parse(targetId));
            Assert.True(Vector2.Distance(assignment.SpawnPoint, transition) < 256f);
            AssertCircleFreeInGeneratedWorld(assignment.SpawnPoint);
        }
    }

    [Fact]
    public void Registry_CompleteHandoff_PrefersExplicitOverride_ThenPersistedSpawn_ThenDistrictCenter()
    {
        var registry = new InstanceRegistry();
        var now = DateTimeOffset.UtcNow;
        var target = new DistrictKey(1, 0);
        var persisted = new Vector2(8203f, 1040f);
        var explicitOverride = new Vector2(8256f, 1072f);

        Assert.True(registry.Join("p1", DistrictKey.Default, null, Vector2.Zero, "node", "ws://node", 50, 10).Success);
        var first = registry.BeginHandoff(
            "p1", target, 1UL, new Vector2(8190f, 1040f), "node", "ws://node", 50, 10, TimeSpan.FromSeconds(30), now, persisted);
        Assert.True(first.Success);
        Assert.Equal(persisted, first.Value!.Ticket.SpawnPoint);

        var completed = registry.CompleteHandoff(first.Value.Ticket.TransferId, first.Value.Ticket.TransferToken, 2UL, now);
        Assert.True(completed.Success);
        Assert.Equal(persisted, completed.Value!.Player.Position);

        Assert.True(registry.Join("p2", DistrictKey.Default, null, Vector2.Zero, "node", "ws://node", 50, 10).Success);
        var second = registry.BeginHandoff(
            "p2", target, 1UL, new Vector2(8190f, 1040f), "node", "ws://node", 50, 10, TimeSpan.FromSeconds(30), now, persisted);
        Assert.True(second.Success);
        var overridden = registry.CompleteHandoff(
            second.Value!.Ticket.TransferId, second.Value.Ticket.TransferToken, 2UL, now, explicitOverride);
        Assert.True(overridden.Success);
        Assert.Equal(explicitOverride, overridden.Value!.Player.Position);

        Assert.True(registry.Join("p3", DistrictKey.Default, null, Vector2.Zero, "node", "ws://node", 50, 10).Success);
        var third = registry.BeginHandoff(
            "p3", target, 1UL, new Vector2(8190f, 1040f), "node", "ws://node", 50, 10, TimeSpan.FromSeconds(30), now);
        Assert.True(third.Success);
        var fallback = registry.CompleteHandoff(third.Value!.Ticket.TransferId, third.Value.Ticket.TransferToken, 2UL, now);
        Assert.True(fallback.Success);
        Assert.Equal(ChunkGenerator.GetDistrictSpawnPoint(target), fallback.Value!.Player.Position);
    }
}
