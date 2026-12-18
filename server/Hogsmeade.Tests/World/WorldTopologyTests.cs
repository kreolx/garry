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
        "...CCC...", // y = -4
        "...FCF...", // y = -3
        "...CCF...", // y = -2
        "FCFVVVFCF", // y = -1
        "FCFVVVCFF", // y = 0
        "FFCVVVFCC", // y = 1
        "...FFF...", // y = 2
        "...CCC...", // y = 3
        "...CCC...", // y = 4
    ];

    [Fact]
    public void PlayableWorld_HasPlusShapedLayoutWithExpectedCountsAndBounds()
    {
        Assert.Equal(-4, WorldTopology.ChunkMinX);
        Assert.Equal(4, WorldTopology.ChunkMaxX);
        Assert.Equal(-4, WorldTopology.ChunkMinY);
        Assert.Equal(4, WorldTopology.ChunkMaxY);
        Assert.Equal(9, WorldTopology.ChunkColumns);
        Assert.Equal(9, WorldTopology.ChunkRows);
        Assert.Equal(45, WorldTopology.ChunkCount);
        Assert.Equal(9 * WorldMath.ChunkSizePx, WorldTopology.WidthPx);
        Assert.Equal(9 * WorldMath.ChunkSizePx, WorldTopology.HeightPx);
        Assert.Equal(18432f, WorldTopology.WidthPx);
        Assert.Equal(18432f, WorldTopology.HeightPx);
        Assert.Equal(-8192f, WorldTopology.WorldMinX);
        Assert.Equal(-8192f, WorldTopology.WorldMinY);
        Assert.Equal(10240f, WorldTopology.WorldMaxX);
        Assert.Equal(10240f, WorldTopology.WorldMaxY);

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

        Assert.Equal(45, playable);
        Assert.Equal(9, village);
        Assert.Equal(17, forest);
        Assert.Equal(19, castle);
        Assert.Equal(12, teleport);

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

        // Void corners and out-of-bounds neighbours.
        foreach (var (x, y) in new[] { (-4, -4), (4, -4), (-4, 4), (4, 4), (-2, -2), (2, 2), (-2, 2), (2, -2) })
        {
            Assert.False(WorldTopology.IsPlayableChunk(x, y), $"Expected chunk ({x},{y}) to be void.");
            Assert.Equal(WorldChunkKind.OutOfBounds, WorldTopology.GetChunkKind(x, y));
        }

        Assert.False(WorldTopology.IsPlayableChunk(-5, 0));
        Assert.False(WorldTopology.IsPlayableChunk(5, 0));
        Assert.False(WorldTopology.IsPlayableChunk(0, -5));
        Assert.False(WorldTopology.IsPlayableChunk(0, 5));
        Assert.Equal(WorldChunkKind.OutOfBounds, WorldTopology.GetChunkKind(-5, 0));

        // Teleport chunks: 12 arm tips (including corner-side exits).
        Assert.True(WorldTopology.IsTeleportChunk(-1, -4));
        Assert.True(WorldTopology.IsTeleportChunk(0, -4));
        Assert.True(WorldTopology.IsTeleportChunk(1, -4));
        Assert.True(WorldTopology.IsTeleportChunk(-1, 4));
        Assert.True(WorldTopology.IsTeleportChunk(0, 4));
        Assert.True(WorldTopology.IsTeleportChunk(1, 4));
        Assert.True(WorldTopology.IsTeleportChunk(-4, -1));
        Assert.True(WorldTopology.IsTeleportChunk(-4, 0));
        Assert.True(WorldTopology.IsTeleportChunk(-4, 1));
        Assert.True(WorldTopology.IsTeleportChunk(4, -1));
        Assert.True(WorldTopology.IsTeleportChunk(4, 0));
        Assert.True(WorldTopology.IsTeleportChunk(4, 1));
        Assert.False(WorldTopology.IsTeleportChunk(0, 0));
        Assert.False(WorldTopology.IsTeleportChunk(-1, -2));
        Assert.False(WorldTopology.IsTeleportChunk(2, -1));
        Assert.False(WorldTopology.IsTeleportChunk(-3, 0));
    }

    [Fact]
    public void VillageSpawnPoint_MatchesDefaultDistrictSpawn()
    {
        var spawn = WorldTopology.GetVillageSpawnPoint();
        Assert.Equal(848f, spawn.X, 2);
        Assert.Equal(1040f, spawn.Y, 2);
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

        // Village (0,0) -> village (1,0) across east boundary.
        var east = WorldTopology.ResolveOutdoorPosition(new Vector2(2040f, 1500f), new Vector2(2060f, 1500f));
        Assert.Equal(2060f, east.X, 2);
        Assert.Equal(1500f, east.Y, 2);

        // Village (-1,-1) -> forest (-2,-1) across west boundary.
        var toForest = WorldTopology.ResolveOutdoorPosition(new Vector2(-2040f, -1500f), new Vector2(-2060f, -1500f));
        Assert.Equal(-2060f, toForest.X, 2);
        Assert.Equal(-1500f, toForest.Y, 2);
        Assert.Equal(WorldChunkKind.Forest, WorldTopology.GetChunkKind(-2, -1));

        // North/south crossing between village (0,0) and village (0,1) off-road.
        var south = WorldTopology.ResolveOutdoorPosition(new Vector2(1500f, 2040f), new Vector2(1500f, 2060f));
        Assert.Equal(2060f, south.Y, 2);
        Assert.Equal(1500f, south.X, 2);

        // DeltaBetween is plain end - start with no wrapping.
        var delta = WorldTopology.DeltaBetween(new Vector2(100f, 200f), new Vector2(150f, 260f));
        Assert.Equal(new Vector2(50f, 60f), delta);
        var acrossWorld = WorldTopology.DeltaBetween(new Vector2(2000f, 1040f), new Vector2(0f, 1040f));
        Assert.Equal(new Vector2(-2000f, 0f), acrossWorld);
    }

    [Fact]
    public void VoidExit_FromNonTeleportWhiteChunk_ClampsToSourceBoundaryInset()
    {
        const float inset = WorldCollision.DefaultPlayerRadiusPx + 1f;
        // Source chunk (-1,-2) is a non-teleport castle chunk; (-2,-2) is void.
        var previous = new Vector2(-2048f + 8f, -3000f);
        var candidate = new Vector2(-2048f - 12f, -3000f);
        Assert.True(WorldTopology.IsPlayableChunk(-1, -2));
        Assert.False(WorldTopology.IsPlayableChunk(-2, -2));
        Assert.False(WorldTopology.IsTeleportChunk(-1, -2));

        var resolved = WorldTopology.ResolveOutdoorPosition(previous, candidate);
        Assert.Equal(-2048f + inset, resolved.X, 2);
        Assert.Equal(-3000f, resolved.Y, 2);
    }

    [Fact]
    public void TeleportChunks_FromAllFourArmTips_LandInsideHubMatchingSide()
    {
        const float inset = WorldCollision.DefaultPlayerRadiusPx + 1f;
        const float chunkSize = WorldMath.ChunkSizePx;
        var localY = 1040f;
        var expectedMappedY = inset + (localY / chunkSize) * (chunkSize - 2f * inset);
        var localX = 1040f;
        var expectedMappedX = inset + (localX / chunkSize) * (chunkSize - 2f * inset);
        var hub = new ChunkGenerator().Generate(77L, 1, 0, 0);

        // East tip (4,0) east exit -> hub east boundary.
        var eastPrevious = new Vector2(WorldTopology.WorldMaxX - 8f, localY);
        var east = WorldTopology.ResolveOutdoorPosition(eastPrevious, new Vector2(WorldTopology.WorldMaxX + 8f, localY));
        Assert.Equal(chunkSize - inset, east.X, 2);
        Assert.Equal(expectedMappedY, east.Y, 2);

        // West tip (-4,0) west exit -> hub west boundary.
        var westPrevious = new Vector2(WorldTopology.WorldMinX + 8f, localY);
        var west = WorldTopology.ResolveOutdoorPosition(westPrevious, new Vector2(WorldTopology.WorldMinX - 8f, localY));
        Assert.Equal(inset, west.X, 2);
        Assert.Equal(expectedMappedY, west.Y, 2);

        // North tip (0,-4) north exit -> hub north boundary.
        var northPrevious = new Vector2(localX, WorldTopology.WorldMinY + 8f);
        var north = WorldTopology.ResolveOutdoorPosition(northPrevious, new Vector2(localX, WorldTopology.WorldMinY - 8f));
        Assert.Equal(expectedMappedX, north.X, 2);
        Assert.Equal(inset, north.Y, 2);

        // South tip (0,4) south exit -> hub south boundary.
        var southPrevious = new Vector2(localX, WorldTopology.WorldMaxY - 8f);
        var south = WorldTopology.ResolveOutdoorPosition(southPrevious, new Vector2(localX, WorldTopology.WorldMaxY + 8f));
        Assert.Equal(expectedMappedX, south.X, 2);
        Assert.Equal(chunkSize - inset, south.Y, 2);

        Assert.True(WorldTopology.IsTeleportChunk(4, 0));
        Assert.True(WorldTopology.IsTeleportChunk(-4, 0));
        Assert.True(WorldTopology.IsTeleportChunk(0, -4));
        Assert.True(WorldTopology.IsTeleportChunk(0, 4));

        foreach (var landing in new[] { east, west, north, south })
        {
            var chunk = WorldMath.ChunkFromWorld(landing.X, landing.Y);
            Assert.Equal((0, 0), chunk);
            Assert.True(WorldTopology.IsHubChunk(chunk.ChunkX, chunk.ChunkY));
            Assert.Equal(WorldChunkKind.Village, WorldTopology.GetChunkKind(chunk.ChunkX, chunk.ChunkY));
            Assert.True(WorldCollision.IsCircleFree(landing, WorldCollision.DefaultPlayerRadiusPx, hub.Collisions));
        }

        // Corner-side void exit from teleport chunk (4,-1) north into void chunk (4,-2).
        var cornerPrevious = new Vector2(9000f, -2048f + 8f);
        var cornerCandidate = new Vector2(9000f, -2048f - 12f);
        Assert.True(WorldTopology.IsTeleportChunk(4, -1));
        Assert.False(WorldTopology.IsPlayableChunk(4, -2));
        var corner = WorldTopology.ResolveOutdoorPosition(cornerPrevious, cornerCandidate);
        var expectedCornerX = inset + ((9000f - 4f * chunkSize) / chunkSize) * (chunkSize - 2f * inset);
        Assert.Equal(inset, corner.Y, 2);
        Assert.Equal(expectedCornerX, corner.X, 2);
        Assert.Equal((0, 0), WorldMath.ChunkFromWorld(corner.X, corner.Y));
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

            // Roads exist in every chunk: main road at local Y = 32, cross road at local X = 32.
            // Only the hub (0,0) has a central fir at the exact crossroads (32,32),
            // so lane 31 provides the walkable bypass around the tree.
            var (originX, originY) = WorldMath.ChunkOriginTile(chunk.ChunkX, chunk.ChunkY);
            var isPlazaChunk = WorldTopology.IsVillageOriginChunk(chunk.ChunkX, chunk.ChunkY);
            for (var x = 0; x < WorldMath.ChunkSizeTiles; x += 4)
            {
                if (!isPlazaChunk || x != 32)
                {
                    var (px, py) = WorldMath.TileCenterToWorld(originX + x, originY + 32);
                    Assert.True(WorldCollision.IsCircleFree(new Vector2(px, py), WorldCollision.DefaultPlayerRadiusPx, chunk.Collisions));
                }

                var (bypassX, bypassY) = WorldMath.TileCenterToWorld(originX + x, originY + 31);
                Assert.True(WorldCollision.IsCircleFree(new Vector2(bypassX, bypassY), WorldCollision.DefaultPlayerRadiusPx, chunk.Collisions));
            }

            for (var y = 0; y < WorldMath.ChunkSizeTiles; y += 8)
            {
                if (!isPlazaChunk || y != 32)
                {
                    var (px, py) = WorldMath.TileCenterToWorld(originX + 32, originY + y);
                    Assert.True(WorldCollision.IsCircleFree(new Vector2(px, py), WorldCollision.DefaultPlayerRadiusPx, chunk.Collisions));
                }

                var (bypassX, bypassY) = WorldMath.TileCenterToWorld(originX + 31, originY + y);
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
