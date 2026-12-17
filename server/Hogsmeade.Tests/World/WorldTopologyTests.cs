using System.Numerics;
using Hogsmeade.Server.Modules.Magic;
using Hogsmeade.Server.Modules.World;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Tests.World;

public sealed class WorldTopologyTests
{
    [Fact]
    public void PlayableWorld_ContainsFourThreeByThreeBiomeBlocks()
    {
        Assert.Equal(3, WorldTopology.BlockSizeChunks);
        Assert.Equal(4, WorldTopology.BlockCount);
        Assert.Equal(12, WorldTopology.ChunkColumns);
        Assert.Equal(3, WorldTopology.ChunkRows);
        Assert.Equal(36, WorldTopology.ChunkCount);
        Assert.Equal(12 * WorldMath.ChunkSizePx, WorldTopology.WidthPx);
        Assert.Equal(3 * WorldMath.ChunkSizePx, WorldTopology.HeightPx);

        WorldChunkKind[] expectedBlocks =
        [
            WorldChunkKind.Village,
            WorldChunkKind.Forest,
            WorldChunkKind.CastleRuins,
            WorldChunkKind.Forest,
        ];

        for (var y = 0; y < WorldTopology.ChunkRows; y++)
        {
            for (var x = 0; x < WorldTopology.ChunkColumns; x++)
            {
                var expected = expectedBlocks[x / WorldTopology.BlockSizeChunks];
                Assert.True(WorldTopology.IsPlayableChunk(x, y), $"Expected chunk ({x},{y}) to be playable.");
                Assert.Equal(expected, WorldTopology.GetChunkKind(x, y));
                Assert.Equal(expected == WorldChunkKind.Village, WorldTopology.IsVillageChunk(x, y));
            }
        }

        Assert.True(WorldTopology.IsPlayableChunk(11, 2));
        Assert.False(WorldTopology.IsPlayableChunk(-1, 0));
        Assert.False(WorldTopology.IsPlayableChunk(12, 0));
        Assert.False(WorldTopology.IsPlayableChunk(0, 3));
        Assert.False(WorldTopology.IsPlayableChunk(0, -1));
        Assert.Equal(WorldChunkKind.OutOfBounds, WorldTopology.GetChunkKind(-1, 0));
        Assert.Equal(WorldChunkKind.OutOfBounds, WorldTopology.GetChunkKind(12, 0));
        Assert.Equal(WorldChunkKind.OutOfBounds, WorldTopology.GetChunkKind(0, 3));
        Assert.Equal(WorldChunkKind.OutOfBounds, WorldTopology.GetChunkKind(0, -1));
    }

    [Fact]
    public void VillageSpawnPoint_MatchesDefaultDistrictSpawn()
    {
        var spawn = WorldTopology.GetVillageSpawnPoint();
        Assert.Equal(848f, spawn.X, 2);
        Assert.Equal(1040f, spawn.Y, 2);
        Assert.Equal(ChunkGenerator.GetDistrictSpawnPoint(DistrictKey.Default), spawn);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void OuterRoadCrossings_WrapToOppositeSideOfWorld(int chunkRow)
    {
        var roadY = chunkRow * WorldMath.ChunkSizePx + 1040f;

        var east = WorldTopology.NormalizeOutdoorPosition(new Vector2(WorldTopology.WidthPx + 4f, roadY));
        var west = WorldTopology.NormalizeOutdoorPosition(new Vector2(-4f, roadY));
        var exactEastEdge = WorldTopology.NormalizeOutdoorPosition(new Vector2(WorldTopology.WidthPx, roadY));

        Assert.Equal(4f, east.X, 2);
        Assert.Equal(roadY, east.Y, 2);
        Assert.Equal(WorldTopology.WidthPx - 4f, west.X, 2);
        Assert.Equal(roadY, west.Y, 2);
        Assert.Equal(0f, exactEastEdge.X, 2);
        Assert.Equal(roadY, exactEastEdge.Y, 2);
    }

    [Fact]
    public void OffRoadEdgesAndNorthSouthBounds_AreClosed()
    {
        const float inset = WorldCollision.DefaultPlayerRadiusPx + 1f;

        for (var chunkRow = 0; chunkRow < WorldTopology.ChunkRows; chunkRow++)
        {
            var rowOriginY = chunkRow * WorldMath.ChunkSizePx;
            float[] offRoadLocalY =
            [
                100f,
                WorldMath.RoadStartTile * WorldMath.TileSizePx - 1f,
                WorldMath.RoadEndTileExclusive * WorldMath.TileSizePx + 1f,
                1900f,
            ];

            foreach (var localY in offRoadLocalY)
            {
                var y = rowOriginY + localY;
                var west = WorldTopology.NormalizeOutdoorPosition(new Vector2(-20f, y));
                var east = WorldTopology.NormalizeOutdoorPosition(new Vector2(WorldTopology.WidthPx + 20f, y));

                Assert.Equal(inset, west.X, 2);
                Assert.Equal(y, west.Y, 2);
                Assert.Equal(WorldTopology.WidthPx - inset, east.X, 2);
                Assert.Equal(y, east.Y, 2);
            }
        }

        var north = WorldTopology.NormalizeOutdoorPosition(new Vector2(100f, -20f));
        var south = WorldTopology.NormalizeOutdoorPosition(new Vector2(100f, WorldTopology.HeightPx + 20f));
        var northEast = WorldTopology.NormalizeOutdoorPosition(new Vector2(WorldTopology.WidthPx + 20f, -20f));
        var southWest = WorldTopology.NormalizeOutdoorPosition(new Vector2(-20f, WorldTopology.HeightPx + 20f));

        Assert.Equal(100f, north.X, 2);
        Assert.Equal(inset, north.Y, 2);
        Assert.Equal(100f, south.X, 2);
        Assert.Equal(WorldTopology.HeightPx - inset, south.Y, 2);
        Assert.Equal(WorldTopology.WidthPx - inset, northEast.X, 2);
        Assert.Equal(inset, northEast.Y, 2);
        Assert.Equal(inset, southWest.X, 2);
        Assert.Equal(WorldTopology.HeightPx - inset, southWest.Y, 2);
    }

    [Fact]
    public void WrappedDelta_PreservesMovementDirectionAndSpeed()
    {
        var east = WorldTopology.DeltaBetween(
            new Vector2(WorldTopology.WidthPx - 4f, 1040f),
            new Vector2(4f, 1040f));
        var west = WorldTopology.DeltaBetween(
            new Vector2(4f, 3088f),
            new Vector2(WorldTopology.WidthPx - 4f, 3088f));
        Assert.Equal(8f, east.X, 2);
        Assert.Equal(0f, east.Y, 2);
        Assert.Equal(-8f, west.X, 2);
        Assert.Equal(0f, west.Y, 2);

        var step = new Vector2(6f, 0f);
        var start = new Vector2(WorldTopology.WidthPx - 2f, 5104f);
        var end = WorldTopology.NormalizeOutdoorPosition(start + step);
        var wrappedDelta = WorldTopology.DeltaBetween(start, end);
        Assert.Equal(4f, end.X, 2);
        Assert.Equal(5104f, end.Y, 2);
        Assert.Equal(step.X, wrappedDelta.X, 2);
        Assert.Equal(step.Y, wrappedDelta.Y, 2);
        Assert.Equal(step.Length(), wrappedDelta.Length(), 2);

        var interior = WorldTopology.DeltaBetween(
            new Vector2(WorldTopology.WidthPx * 0.5f - 4f, 1040f),
            new Vector2(WorldTopology.WidthPx * 0.5f + 4f, 1040f));
        Assert.Equal(8f, interior.X, 2);

        var shorterWest = WorldTopology.DeltaBetween(
            new Vector2(100f, 1040f),
            new Vector2(WorldTopology.WidthPx - 100f, 1040f));
        Assert.Equal(-200f, shorterWest.X, 2);
    }

    [Fact]
    public void GeneratedPlayableWorld_HasExpectedBiomesTeachersAndWalkableRoads()
    {
        var generator = new ChunkGenerator();
        var chunks = Enumerable.Range(0, WorldTopology.ChunkColumns)
            .SelectMany(x => Enumerable.Range(0, WorldTopology.ChunkRows)
                .Select(y => generator.Generate(77L, 1, x, y)))
            .ToArray();

        Assert.Equal(WorldTopology.ChunkCount, chunks.Length);
        var teacherIds = new List<string>();

        foreach (var chunk in chunks)
        {
            ChunkInvariantValidator.Validate(chunk);

            var kind = WorldTopology.GetChunkKind(chunk.ChunkX, chunk.ChunkY);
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

            // Roads on every row (y = 0..2): main road at local Y = 32, cross road at local X = 32.
            // Plaza district origins (0,0), (4,0), (8,0) have a central fir at the exact crossroads (32,32),
            // so lane 31 provides the walkable bypass around the tree.
            var (originX, originY) = WorldMath.ChunkOriginTile(chunk.ChunkX, chunk.ChunkY);
            var isPlazaChunk = WorldMath.IsDistrictOriginChunk(chunk.ChunkX, chunk.ChunkY);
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
}
