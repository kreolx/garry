using System.Numerics;
using Hogsmeade.Server.Modules.World;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Tests.World;

public sealed class WorldTopologyTests
{
    [Fact]
    public void PlayableWorld_ContainsOneVillageTwoForestsAndOneCastle()
    {
        var kinds = Enumerable.Range(0, WorldTopology.ChunkCount)
            .Select(x => WorldTopology.GetChunkKind(x, 0))
            .ToArray();

        Assert.Equal([
            WorldChunkKind.Village,
            WorldChunkKind.Forest,
            WorldChunkKind.CastleRuins,
            WorldChunkKind.Forest,
        ], kinds);
        Assert.False(WorldTopology.IsPlayableChunk(-1, 0));
        Assert.False(WorldTopology.IsPlayableChunk(4, 0));
        Assert.False(WorldTopology.IsPlayableChunk(0, 1));
    }

    [Theory]
    [InlineData(8196f, 1040f, 4f)]
    [InlineData(-4f, 1040f, 8188f)]
    public void OuterRoadCrossings_WrapToOppositeSideOfRing(float x, float y, float expectedX)
    {
        var normalized = WorldTopology.NormalizeOutdoorPosition(new Vector2(x, y));
        Assert.Equal(expectedX, normalized.X, 2);
        Assert.Equal(y, normalized.Y, 2);
    }

    [Fact]
    public void OffRoadEdgesAndNorthSouthBounds_AreClosed()
    {
        var west = WorldTopology.NormalizeOutdoorPosition(new Vector2(-20f, 100f));
        var east = WorldTopology.NormalizeOutdoorPosition(new Vector2(WorldTopology.WidthPx + 20f, 100f));
        var north = WorldTopology.NormalizeOutdoorPosition(new Vector2(100f, -20f));
        var south = WorldTopology.NormalizeOutdoorPosition(new Vector2(100f, 3000f));

        Assert.True(west.X > 0f);
        Assert.True(east.X < WorldTopology.WidthPx);
        Assert.True(north.Y > 0f);
        Assert.True(south.Y < WorldMath.ChunkSizePx);
    }

    [Fact]
    public void WrappedDelta_PreservesMovementDirectionAndSpeed()
    {
        var east = WorldTopology.DeltaBetween(new Vector2(8188f, 1040f), new Vector2(4f, 1040f));
        var west = WorldTopology.DeltaBetween(new Vector2(4f, 1040f), new Vector2(8188f, 1040f));
        Assert.Equal(8f, east.X, 2);
        Assert.Equal(-8f, west.X, 2);
    }

    [Fact]
    public void GeneratedRing_HasDistinctBiomesAndWalkableRoads()
    {
        var generator = new ChunkGenerator();
        var village = generator.Generate(77L, 1, 0, 0);
        var forest = generator.Generate(77L, 1, 1, 0);
        var castle = generator.Generate(77L, 1, 2, 0);
        var returnForest = generator.Generate(77L, 1, 3, 0);

        Assert.NotEmpty(village.Buildings);
        Assert.Empty(forest.Buildings);
        Assert.Empty(castle.Buildings);
        Assert.Empty(returnForest.Buildings);
        Assert.True(forest.Decor.Count(d => d.TemplateId == "fir") >= 30);
        Assert.True(returnForest.Decor.Count(d => d.TemplateId == "fir") >= 30);
        Assert.Contains(castle.Decor, d => d.TemplateId == "castle_tower");
        Assert.Contains(castle.Decor, d => d.TemplateId == "castle_wall");
        Assert.Contains(castle.Decor, d => d.TemplateId == "rubble");
        Assert.Equal("forest", forest.Biome);
        Assert.Equal("castle", castle.Biome);

        foreach (var chunk in new[] { village, forest, castle, returnForest })
        {
            ChunkInvariantValidator.Validate(chunk);
            if (chunk == village) continue;
            var (originX, originY) = WorldMath.ChunkOriginTile(chunk.ChunkX, chunk.ChunkY);
            for (var x = 0; x < WorldMath.ChunkSizeTiles; x += 4)
            {
                var (px, py) = WorldMath.TileCenterToWorld(originX + x, originY + 32);
                Assert.True(WorldCollision.IsCircleFree(new Vector2(px, py), 10f, chunk.Collisions));
            }
        }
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
