using System.Numerics;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Magic;
using Hogsmeade.Server.Modules.World;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Tests.World;

public sealed class WorldTopologyTests
{
    private static readonly string[] ExpectedLayoutRows =
    [
        "FFFCCCFFF", // y = -4
        "FFFFCFFFF", // y = -3
        "FFFCCFFFF", // y = -2
        "FCFVVVFCF", // y = -1
        "FCFVVVCFF", // y = 0
        "FFCVVVFCC", // y = 1
        "FFFFFFFFF", // y = 2
        "FFFCCCFFF", // y = 3
        "FFFCCCFFF", // y = 4
    ];

    [Fact]
    public void PlayableWorld_HasSquareLayoutWithExpectedCountsAndBounds()
    {
        Assert.Equal(-4, WorldTopology.ChunkMinX);
        Assert.Equal(4, WorldTopology.ChunkMaxX);
        Assert.Equal(-4, WorldTopology.ChunkMinY);
        Assert.Equal(4, WorldTopology.ChunkMaxY);
        Assert.Equal(9, WorldTopology.ChunkColumns);
        Assert.Equal(9, WorldTopology.ChunkRows);
        Assert.Equal(81, WorldTopology.ChunkCount);
        Assert.Equal(9 * WorldMath.ChunkSizePx, WorldTopology.WidthPx);
        Assert.Equal(9 * WorldMath.ChunkSizePx, WorldTopology.HeightPx);
        Assert.Equal(36864f, WorldTopology.WidthPx);
        Assert.Equal(36864f, WorldTopology.HeightPx);
        Assert.Equal(-16384f, WorldTopology.WorldMinX);
        Assert.Equal(-16384f, WorldTopology.WorldMinY);
        Assert.Equal(20480f, WorldTopology.WorldMaxX);
        Assert.Equal(20480f, WorldTopology.WorldMaxY);

        var playable = 0;
        var village = 0;
        var forest = 0;
        var castle = 0;
        var teleport = 0;
        for (var y = WorldTopology.ChunkMinY; y <= WorldTopology.ChunkMaxY; y++)
        {
            for (var x = WorldTopology.ChunkMinX; x <= WorldTopology.ChunkMaxX; x++)
            {
                var expectedTile = ExpectedLayoutRows[y - WorldTopology.ChunkMinY][x - WorldTopology.ChunkMinX];
                var expectedKind = expectedTile switch
                {
                    'V' => WorldChunkKind.Village,
                    'F' => WorldChunkKind.Forest,
                    'C' => WorldChunkKind.CastleRuins,
                    _ => WorldChunkKind.OutOfBounds,
                };

                Assert.Equal(expectedKind == WorldChunkKind.OutOfBounds, !WorldTopology.IsPlayableChunk(x, y));
                Assert.Equal(expectedKind, WorldTopology.GetChunkKind(x, y));
                Assert.Equal(expectedKind == WorldChunkKind.Village, WorldTopology.IsVillageChunk(x, y));

                var onBorder = x is WorldTopology.ChunkMinX or WorldTopology.ChunkMaxX
                    || y is WorldTopology.ChunkMinY or WorldTopology.ChunkMaxY;
                Assert.Equal(onBorder, WorldTopology.IsTeleportChunk(x, y));

                if (expectedKind == WorldChunkKind.OutOfBounds)
                {
                    continue;
                }

                playable++;
                switch (expectedKind)
                {
                    case WorldChunkKind.Village:
                        village++;
                        break;
                    case WorldChunkKind.Forest:
                        forest++;
                        break;
                    case WorldChunkKind.CastleRuins:
                        castle++;
                        break;
                }

                if (WorldTopology.IsTeleportChunk(x, y))
                {
                    teleport++;
                }
            }
        }

        Assert.Equal(81, playable);
        Assert.Equal(9, village);
        Assert.Equal(53, forest);
        Assert.Equal(19, castle);
        Assert.Equal(32, teleport);

        // Hub chunk and 3x3 village block.
        Assert.True(WorldTopology.IsHubChunk(0, 0));
        Assert.True(WorldTopology.IsVillageOriginChunk(0, 0));
        Assert.True(WorldTopology.IsPlayableChunk(0, 0));
        Assert.Equal(WorldChunkKind.Village, WorldTopology.GetChunkKind(0, 0));
        for (var y = -1; y <= 1; y++)
        {
            for (var x = -1; x <= 1; x++)
            {
                Assert.True(WorldTopology.IsVillageChunk(x, y), $"Expected village chunk ({x},{y}).");
                Assert.Equal(x == 0 && y == 0, WorldTopology.IsVillageOriginChunk(x, y));
            }
        }

        // Asymmetric layout cells from the contract.
        Assert.Equal(WorldChunkKind.Forest, WorldTopology.GetChunkKind(1, -2));
        Assert.Equal(WorldChunkKind.CastleRuins, WorldTopology.GetChunkKind(0, -2));
        Assert.Equal(WorldChunkKind.Forest, WorldTopology.GetChunkKind(-1, -3));
        Assert.Equal(WorldChunkKind.CastleRuins, WorldTopology.GetChunkKind(0, -3));
        Assert.Equal(WorldChunkKind.Forest, WorldTopology.GetChunkKind(1, -3));
        Assert.Equal(WorldChunkKind.CastleRuins, WorldTopology.GetChunkKind(2, 0));
        Assert.Equal(WorldChunkKind.Forest, WorldTopology.GetChunkKind(3, 0));
        Assert.Equal(WorldChunkKind.Forest, WorldTopology.GetChunkKind(4, 0));
        Assert.Equal(WorldChunkKind.CastleRuins, WorldTopology.GetChunkKind(-2, 1));
        Assert.Equal(WorldChunkKind.Forest, WorldTopology.GetChunkKind(-4, 1));
        Assert.Equal(WorldChunkKind.CastleRuins, WorldTopology.GetChunkKind(4, 1));
        Assert.Equal(WorldChunkKind.CastleRuins, WorldTopology.GetChunkKind(-3, -1));
        Assert.Equal(WorldChunkKind.CastleRuins, WorldTopology.GetChunkKind(3, -1));
        Assert.Equal(WorldChunkKind.Forest, WorldTopology.GetChunkKind(-2, 0));

        // Filled corners are forest; out-of-bounds neighbours are still void.
        foreach (var (x, y) in new[] { (-4, -4), (4, -4), (-4, 4), (4, 4), (-2, -2), (2, 2), (-2, 2), (2, -2) })
        {
            Assert.True(WorldTopology.IsPlayableChunk(x, y), $"Expected chunk ({x},{y}) to be playable.");
        }

        Assert.Equal(WorldChunkKind.Forest, WorldTopology.GetChunkKind(-4, -4));
        Assert.Equal(WorldChunkKind.Forest, WorldTopology.GetChunkKind(4, -4));
        Assert.Equal(WorldChunkKind.Forest, WorldTopology.GetChunkKind(-4, 4));
        Assert.Equal(WorldChunkKind.Forest, WorldTopology.GetChunkKind(4, 4));

        Assert.False(WorldTopology.IsPlayableChunk(-5, 0));
        Assert.False(WorldTopology.IsPlayableChunk(5, 0));
        Assert.False(WorldTopology.IsPlayableChunk(0, -5));
        Assert.False(WorldTopology.IsPlayableChunk(0, 5));
        Assert.False(WorldTopology.IsPlayableChunk(5, 5));
        Assert.Equal(WorldChunkKind.OutOfBounds, WorldTopology.GetChunkKind(-5, 0));

        // Teleport chunks: all 32 border chunks (including corners).
        foreach (var (x, y) in new[]
        {
            (-1, -4), (0, -4), (1, -4),
            (-1, 4), (0, 4), (1, 4),
            (-4, -1), (-4, 0), (-4, 1),
            (4, -1), (4, 0), (4, 1),
            (-4, -4), (4, -4), (-4, 4), (4, 4),
        })
        {
            Assert.True(WorldTopology.IsTeleportChunk(x, y), $"Expected border chunk ({x},{y}) to be a teleport chunk.");
        }

        Assert.False(WorldTopology.IsTeleportChunk(0, 0));
        Assert.False(WorldTopology.IsTeleportChunk(-1, -2));
        Assert.False(WorldTopology.IsTeleportChunk(2, -1));
        Assert.False(WorldTopology.IsTeleportChunk(-3, 0));
        Assert.False(WorldTopology.IsTeleportChunk(5, 0));
    }

    [Fact]
    public void VillageSpawnPoint_MatchesDefaultDistrictSpawn()
    {
        var spawn = WorldTopology.GetVillageSpawnPoint();
        Assert.Equal(1680f, spawn.X, 2);
        Assert.Equal(2064f, spawn.Y, 2);
        Assert.Equal(ChunkGenerator.GetDistrictSpawnPoint(DistrictKey.Default), spawn);
    }

    [Fact]
    public void AdjacentPlayableChunks_AreOpenAtArbitraryOffRoadCoordinates()
    {
        // Village (0,0) -> village (-1,0) across west boundary.
        var west = WorldTopology.ResolveOutdoorPosition(new Vector2(10f, 1500f), new Vector2(-10f, 1500f));
        Assert.Equal(-10f, west.X, 2);
        Assert.Equal(1500f, west.Y, 2);
        Assert.True(WorldTopology.IsPlayableChunk(WorldMath.ChunkFromWorld(west.X, west.Y).ChunkX, WorldMath.ChunkFromWorld(west.X, west.Y).ChunkY));

        // Village (0,0) -> village (1,0) across east boundary (chunk seam at 4096px).
        var east = WorldTopology.ResolveOutdoorPosition(new Vector2(4086f, 1500f), new Vector2(4106f, 1500f));
        Assert.Equal(4106f, east.X, 2);
        Assert.Equal(1500f, east.Y, 2);

        // Village (-1,-1) -> forest (-2,-1) across west boundary.
        var toForest = WorldTopology.ResolveOutdoorPosition(new Vector2(-4086f, -1500f), new Vector2(-4106f, -1500f));
        Assert.Equal(-4106f, toForest.X, 2);
        Assert.Equal(-1500f, toForest.Y, 2);
        Assert.Equal(WorldChunkKind.Forest, WorldTopology.GetChunkKind(-2, -1));

        // North/south crossing between village (0,0) and village (0,1) off-road.
        var south = WorldTopology.ResolveOutdoorPosition(new Vector2(1500f, 4086f), new Vector2(1500f, 4106f));
        Assert.Equal(4106f, south.Y, 2);
        Assert.Equal(1500f, south.X, 2);

        // Teleport border chunk crossing into its playable interior neighbour stays open.
        var fromBorder = WorldTopology.ResolveOutdoorPosition(new Vector2(-12296f, 2048f), new Vector2(-12280f, 2048f));
        Assert.Equal(-12280f, fromBorder.X, 2);
        Assert.Equal(2048f, fromBorder.Y, 2);
        Assert.Equal((-3, 0), WorldMath.ChunkFromWorld(fromBorder.X, fromBorder.Y));

        // DeltaBetween is plain end - start with no wrapping.
        var delta = WorldTopology.DeltaBetween(new Vector2(100f, 200f), new Vector2(150f, 260f));
        Assert.Equal(new Vector2(50f, 60f), delta);
        var acrossWorld = WorldTopology.DeltaBetween(new Vector2(2000f, 1040f), new Vector2(0f, 1040f));
        Assert.Equal(new Vector2(-2000f, 0f), acrossWorld);
    }

    [Fact]
    public void OutOfMapJump_FromNonTeleportChunk_ClampsToSourceBoundaryInset()
    {
        const float inset = WorldCollision.DefaultPlayerRadiusPx + 1f;
        // Source chunk (-1,-2) is a non-teleport chunk; the candidate jumped far outside the world.
        var previous = new Vector2(-WorldMath.ChunkSizePx + 8f, -6000f);
        var candidate = new Vector2(-50000f, -6000f);
        Assert.True(WorldTopology.IsPlayableChunk(-1, -2));
        Assert.False(WorldTopology.IsPlayableChunk(WorldMath.ChunkFromWorld(candidate.X, candidate.Y).ChunkX,
            WorldMath.ChunkFromWorld(candidate.X, candidate.Y).ChunkY));
        Assert.False(WorldTopology.IsTeleportChunk(-1, -2));

        var resolved = WorldTopology.ResolveOutdoorPosition(previous, candidate);
        Assert.Equal(-WorldMath.ChunkSizePx + inset, resolved.X, 2);
        Assert.Equal(-6000f, resolved.Y, 2);
    }

    [Fact]
    public void ResolveOutdoorPosition_WrapsToOppositeEdgeAcrossAllFourBorders()
    {
        const float inset = WorldCollision.DefaultPlayerRadiusPx + 1f;

        // East exit from right border chunk (4,0) lands just inside the left edge of chunk (-4,0).
        var east = WorldTopology.ResolveOutdoorPosition(
            new Vector2(WorldTopology.WorldMaxX - 8f, 2048f),
            new Vector2(WorldTopology.WorldMaxX + 8f, 2048f));
        Assert.Equal(WorldTopology.WorldMinX + inset, east.X, 2);
        Assert.Equal(2048f, east.Y, 2);
        Assert.Equal((-4, 0), WorldMath.ChunkFromWorld(east.X, east.Y));
        Assert.Equal(WorldChunkKind.Forest, WorldTopology.GetChunkKind(-4, 0));

        // West exit from left border chunk (-4,0) lands just inside the right edge of chunk (4,0).
        var west = WorldTopology.ResolveOutdoorPosition(
            new Vector2(WorldTopology.WorldMinX + 8f, 2048f),
            new Vector2(WorldTopology.WorldMinX - 8f, 2048f));
        Assert.Equal(WorldTopology.WorldMaxX - inset, west.X, 2);
        Assert.Equal(2048f, west.Y, 2);
        Assert.Equal((4, 0), WorldMath.ChunkFromWorld(west.X, west.Y));
        Assert.Equal(WorldChunkKind.Forest, WorldTopology.GetChunkKind(4, 0));

        // North exit from top border chunk (0,-4) lands just inside the bottom edge of chunk (0,4).
        var north = WorldTopology.ResolveOutdoorPosition(
            new Vector2(1680f, WorldTopology.WorldMinY + 8f),
            new Vector2(1680f, WorldTopology.WorldMinY - 8f));
        Assert.Equal(1680f, north.X, 2);
        Assert.Equal(WorldTopology.WorldMaxY - inset, north.Y, 2);
        Assert.Equal((0, 4), WorldMath.ChunkFromWorld(north.X, north.Y));
        Assert.Equal(WorldChunkKind.CastleRuins, WorldTopology.GetChunkKind(0, 4));

        // South exit from bottom border chunk (0,4) lands just inside the top edge of chunk (0,-4).
        var south = WorldTopology.ResolveOutdoorPosition(
            new Vector2(1680f, WorldTopology.WorldMaxY - 8f),
            new Vector2(1680f, WorldTopology.WorldMaxY + 8f));
        Assert.Equal(1680f, south.X, 2);
        Assert.Equal(WorldTopology.WorldMinY + inset, south.Y, 2);
        Assert.Equal((0, -4), WorldMath.ChunkFromWorld(south.X, south.Y));
        Assert.Equal(WorldChunkKind.CastleRuins, WorldTopology.GetChunkKind(0, -4));

        Assert.True(WorldTopology.IsTeleportChunk(4, 0));
        Assert.True(WorldTopology.IsTeleportChunk(-4, 0));
        Assert.True(WorldTopology.IsTeleportChunk(0, -4));
        Assert.True(WorldTopology.IsTeleportChunk(0, 4));
    }

    [Fact]
    public void ResolveOutdoorPosition_CornerDiagonalWrapsBothAxes()
    {
        const float inset = WorldCollision.DefaultPlayerRadiusPx + 1f;

        // South-east exit from corner chunk (4,4) wraps to the north-west corner chunk (-4,-4).
        var southEast = WorldTopology.ResolveOutdoorPosition(
            new Vector2(WorldTopology.WorldMaxX - 8f, WorldTopology.WorldMaxY - 8f),
            new Vector2(WorldTopology.WorldMaxX + 8f, WorldTopology.WorldMaxY + 8f));
        Assert.Equal(WorldTopology.WorldMinX + inset, southEast.X, 2);
        Assert.Equal(WorldTopology.WorldMinY + inset, southEast.Y, 2);
        Assert.Equal((-4, -4), WorldMath.ChunkFromWorld(southEast.X, southEast.Y));
        Assert.Equal(WorldChunkKind.Forest, WorldTopology.GetChunkKind(-4, -4));

        // North-west exit from corner chunk (-4,-4) wraps to the south-east corner chunk (4,4).
        var northWest = WorldTopology.ResolveOutdoorPosition(
            new Vector2(WorldTopology.WorldMinX + 8f, WorldTopology.WorldMinY + 8f),
            new Vector2(WorldTopology.WorldMinX - 8f, WorldTopology.WorldMinY - 8f));
        Assert.Equal(WorldTopology.WorldMaxX - inset, northWest.X, 2);
        Assert.Equal(WorldTopology.WorldMaxY - inset, northWest.Y, 2);
        Assert.Equal((4, 4), WorldMath.ChunkFromWorld(northWest.X, northWest.Y));
        Assert.Equal(WorldChunkKind.Forest, WorldTopology.GetChunkKind(4, 4));

        Assert.True(WorldTopology.IsTeleportChunk(4, 4));
        Assert.True(WorldTopology.IsTeleportChunk(-4, -4));
    }

    [Fact]
    public void ResolveOutdoorPosition_NonFiniteOrOutsideSource_FallsBackToSpawn()
    {
        var spawn = WorldTopology.GetVillageSpawnPoint();
        Assert.Equal(new Vector2(1680f, 2064f), spawn);

        var bothNonFinite = WorldTopology.ResolveOutdoorPosition(
            new Vector2(float.NaN, float.NaN),
            new Vector2(float.PositiveInfinity, float.NaN));
        Assert.Equal(spawn, bothNonFinite);

        var candidateNonFinite = WorldTopology.ResolveOutdoorPosition(
            spawn,
            new Vector2(float.NaN, float.PositiveInfinity));
        Assert.Equal(spawn, candidateNonFinite);

        var sourceOutside = WorldTopology.ResolveOutdoorPosition(
            new Vector2(50000f, 50000f),
            new Vector2(50010f, 50010f));
        Assert.Equal(spawn, sourceOutside);
    }

    [Fact]
    public void GeneratedPlayableWorld_HasExpectedBiomesTeachersAndWalkableRoads()
    {
        var generator = new ChunkGenerator();
        var chunks = new Dictionary<(int X, int Y), ChunkDescriptor>();
        for (var y = WorldTopology.ChunkMinY; y <= WorldTopology.ChunkMaxY; y++)
        {
            for (var x = WorldTopology.ChunkMinX; x <= WorldTopology.ChunkMaxX; x++)
            {
                if (!WorldTopology.IsPlayableChunk(x, y))
                {
                    continue;
                }

                chunks[(x, y)] = generator.Generate(77L, 1, x, y);
            }
        }

        Assert.Equal(WorldTopology.ChunkCount, chunks.Count);
        var teacherIds = new List<string>();

        foreach (var chunk in chunks.Values)
        {
            ChunkInvariantValidator.Validate(chunk);

            var kind = WorldTopology.GetChunkKind(chunk.ChunkX, chunk.ChunkY);
            Assert.NotEqual(WorldChunkKind.OutOfBounds, kind);
            var teachers = chunk.Npcs.Where(npc => npc.Role == "spell_teacher").ToArray();
            switch (kind)
            {
                case WorldChunkKind.Village:
                    Assert.Equal("village", chunk.Biome);
                    Assert.NotEmpty(chunk.Buildings);
                    Assert.NotEmpty(chunk.Doors);
                    if (WorldTopology.IsVillageOriginChunk(chunk.ChunkX, chunk.ChunkY))
                    {
                        Assert.Equal(4, chunk.Buildings.Count);
                        foreach (var template in new[]
                        {
                            "fountain", "carousel", "ferris_wheel", "ice_rink", "christmas_tree",
                            "gazebo", "market_stall", "gift_stack", "candy_cane", "snow_fort",
                            "festive_lamp", "sled",
                        })
                        {
                            Assert.Contains(chunk.Decor, d => d.TemplateId == template);
                        }
                    }
                    else
                    {
                        Assert.InRange(chunk.Buildings.Count, 16, 40);
                    }
                    break;
                case WorldChunkKind.Forest:
                    Assert.Equal("forest", chunk.Biome);
                    Assert.Empty(chunk.Buildings);
                    Assert.True(
                        chunk.Decor.Count(d => d.TemplateId == "fir") >= 30,
                        $"Forest chunk ({chunk.ChunkX},{chunk.ChunkY}) must contain at least 30 firs.");
                    break;
                case WorldChunkKind.CastleRuins:
                    Assert.Equal("castle", chunk.Biome);
                    Assert.Empty(chunk.Buildings);
                    Assert.Contains(chunk.Decor, d => d.TemplateId == "castle_tower");
                    Assert.Contains(chunk.Decor, d => d.TemplateId == "castle_wall");
                    Assert.Contains(chunk.Decor, d => d.TemplateId == "rubble");
                    break;
                default:
                    Assert.Fail($"Unexpected chunk kind {kind} for playable chunk ({chunk.ChunkX},{chunk.ChunkY}).");
                    break;
            }

            if (WorldTopology.IsVillageOriginChunk(chunk.ChunkX, chunk.ChunkY))
            {
                Assert.Equal(15, teachers.Length);
                teacherIds.AddRange(teachers.Select(t => t.DialogueId));
                foreach (var teacher in teachers)
                {
                    Assert.True(MagicCatalog.TryGetTeacher(teacher.DialogueId, out _));
                    Assert.True(WorldCollision.IsCircleFree(
                        new Vector2(teacher.Position.X, teacher.Position.Y),
                        WorldCollision.DefaultPlayerRadiusPx,
                        chunk.Collisions));
                }
            }
            else
            {
                Assert.Empty(teachers);
            }

            // Roads exist in every chunk: main road at local Y = RoadStartTile+2, cross road at local X = RoadStartTile+2.
            // All road lanes are clear of blockers in every chunk, including the hub.
            var (originX, originY) = WorldMath.ChunkOriginTile(chunk.ChunkX, chunk.ChunkY);
            var centerLane = WorldMath.RoadStartTile + 2;
            var bypassLane = WorldMath.RoadStartTile + 1;
            for (var x = 0; x < WorldMath.ChunkSizeTiles; x += 4)
            {
                var (px, py) = WorldMath.TileCenterToWorld(originX + x, originY + centerLane);
                Assert.True(WorldCollision.IsCircleFree(new Vector2(px, py), WorldCollision.DefaultPlayerRadiusPx, chunk.Collisions));

                var (bypassX, bypassY) = WorldMath.TileCenterToWorld(originX + x, originY + bypassLane);
                Assert.True(WorldCollision.IsCircleFree(new Vector2(bypassX, bypassY), WorldCollision.DefaultPlayerRadiusPx, chunk.Collisions));
            }

            for (var y = 0; y < WorldMath.ChunkSizeTiles; y += 8)
            {
                var (px, py) = WorldMath.TileCenterToWorld(originX + centerLane, originY + y);
                Assert.True(WorldCollision.IsCircleFree(new Vector2(px, py), WorldCollision.DefaultPlayerRadiusPx, chunk.Collisions));

                var (bypassX, bypassY) = WorldMath.TileCenterToWorld(originX + bypassLane, originY + y);
                Assert.True(WorldCollision.IsCircleFree(new Vector2(bypassX, bypassY), WorldCollision.DefaultPlayerRadiusPx, chunk.Collisions));
            }
        }

        // Transition decor: village (-1,-1) borders forest (-2,-1) west and castle (-1,-2) north.
        Assert.Equal(WorldChunkKind.Forest, WorldTopology.GetChunkKind(-2, -1));
        Assert.Equal(WorldChunkKind.CastleRuins, WorldTopology.GetChunkKind(-1, -2));
        var villageBorder = chunks[(-1, -1)];
        AssertTransitionDecorNear(villageBorder, BorderSide.West);
        AssertTransitionDecorNear(villageBorder, BorderSide.North);

        // Wild chunks adjacent to city place transition decor near the shared boundary.
        Assert.Equal(WorldChunkKind.Village, WorldTopology.GetChunkKind(1, -1));
        var forestChunk = chunks[(2, -1)];
        Assert.True(NearBorder(forestChunk, BorderSide.West, d => d.TemplateId == "fir"),
            "Forest chunk adjacent to village must have firs near the shared boundary.");

        Assert.Equal(WorldChunkKind.Village, WorldTopology.GetChunkKind(-1, -1));
        var castleChunk = chunks[(-1, -2)];
        Assert.True(NearBorder(castleChunk, BorderSide.South, d => d.TemplateId is "rubble" or "castle_tower" or "castle_wall" or "fir"),
            "Castle chunk adjacent to village must have ruins/firs near the shared boundary.");

        Assert.Equal(
            MagicCatalog.Teachers.Select(t => t.TeacherId).OrderBy(id => id, StringComparer.Ordinal),
            teacherIds.OrderBy(id => id, StringComparer.Ordinal));
    }

    [Fact]
    public async Task UnlimitedWorld_KeepsAllPlayersInOneVillageInstance()
    {
        var director = new WorldDirector(
            Options.Create(new WorldOptions
            {
                InstancePlayerLimit = 0,
                NodeId = "test-node",
                PublicEndpointUrl = "ws://localhost:8080/ws",
            }),
            new InstanceRegistry());

        for (var i = 0; i < 120; i++)
        {
            var result = await director.JoinWorldAsync($"p{i}");
            Assert.True(result.Success);
            Assert.Equal("d_0_0:i0", result.Value!.InstanceId);
            Assert.Equal(ChunkGenerator.GetDistrictSpawnPoint(DistrictKey.Default), result.Value.SpawnPoint);
        }

        var instance = director.GetInstance("d_0_0:i0")!;
        Assert.Equal(120, instance.PlayerCount);
        Assert.Equal(0, instance.PlayerLimit);
        Assert.False(instance.IsFull);
        Assert.Single(director.GetDistrictInstances());
    }

    private enum BorderSide
    {
        North,
        South,
        West,
        East,
    }

    private static void AssertTransitionDecorNear(ChunkDescriptor chunk, BorderSide side)
    {
        Assert.True(
            NearBorder(chunk, side, d => d.TemplateId is "fir" or "snowdrift" or "rubble"),
            $"Village chunk ({chunk.ChunkX},{chunk.ChunkY}) is missing transition decor near its {side} wild boundary.");
    }

    private static bool NearBorder(ChunkDescriptor chunk, BorderSide side, Func<DecorInstance, bool> predicate)
    {
        var left = chunk.ChunkX * WorldMath.ChunkSizePx;
        var top = chunk.ChunkY * WorldMath.ChunkSizePx;
        const float depth = 12f * WorldMath.TileSizePx;
        return chunk.Decor.Any(d =>
        {
            var matchesSide = side switch
            {
                BorderSide.North => d.Position.Y - top <= depth,
                BorderSide.South => top + WorldMath.ChunkSizePx - d.Position.Y <= depth,
                BorderSide.West => d.Position.X - left <= depth,
                _ => left + WorldMath.ChunkSizePx - d.Position.X <= depth,
            };
            return matchesSide && predicate(d);
        });
    }
}
