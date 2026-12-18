using System.Numerics;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.World;

namespace Hogsmeade.Tests.World;

public sealed class WorldGeometryTests
{
    [Theory]
    [InlineData(0, 4, 0, 0)]
    [InlineData(3, 4, 0, 3)]
    [InlineData(4, 4, 1, 0)]
    [InlineData(-1, 4, -1, 3)]
    [InlineData(-4, 4, -1, 0)]
    [InlineData(-5, 4, -2, 3)]
    [InlineData(-65, 64, -2, 63)]
    [InlineData(-64, 64, -1, 0)]
    [InlineData(int.MinValue, 4, -536870912, 0)]
    [InlineData(int.MinValue, 64, -33554432, 0)]
    public void FloorDivAndMod_MatchMathematicalFloor(int value, int divisor, int expectedDiv, int expectedMod)
    {
        Assert.Equal(expectedDiv, WorldMath.FloorDiv(value, divisor));
        Assert.Equal(expectedMod, WorldMath.FloorMod(value, divisor));
    }

    [Theory]
    [InlineData(0, 0, 0, 0, 0, 0)]
    [InlineData(127, 127, 0, 0, 0, 0)]
    [InlineData(128, 128, 1, 1, 0, 0)]
    [InlineData(-1, -1, -1, -1, -1, -1)]
    [InlineData(-128, -128, -1, -1, -1, -1)]
    [InlineData(-129, -129, -2, -2, -1, -1)]
    [InlineData(-512, -512, -4, -4, -1, -1)]
    [InlineData(-513, -513, -5, -5, -2, -2)]
    public void ChunkAndDistrict_FromNegativeAndBoundaryTiles_UseFloorDivision(
        int tileX, int tileY, int chunkX, int chunkY, int districtX, int districtY)
    {
        Assert.Equal((chunkX, chunkY), WorldMath.ChunkFromTile(tileX, tileY));
        Assert.Equal(new DistrictKey(districtX, districtY), WorldMath.DistrictFromChunk(chunkX, chunkY));
    }

    [Fact]
    public void ChunkFromWorld_HandlesNegativePixelsAndChunkSeams()
    {
        var chunkSize = WorldMath.ChunkSizePx;
        Assert.Equal((-1, -1), WorldMath.ChunkFromWorld(-0.01f, -32f));
        Assert.Equal((0, 0), WorldMath.ChunkFromWorld(0f, 0f));
        Assert.Equal((0, 0), WorldMath.ChunkFromWorld(chunkSize - 0.01f, chunkSize - 0.01f));
        Assert.Equal((1, 1), WorldMath.ChunkFromWorld(chunkSize, chunkSize));
        Assert.Equal((-1, -1), WorldMath.ChunkFromWorld(-chunkSize, -chunkSize));
        Assert.Equal((-1, -2), WorldMath.ChunkFromWorld(-chunkSize, -chunkSize - 0.01f));
    }

    [Fact]
    public void DistrictKey_RoundTripsNegativeAndDefaultIds()
    {
        Assert.Equal(DistrictKey.Default, DistrictKey.Parse(null));
        Assert.Equal(DistrictKey.Default, DistrictKey.Parse(""));
        Assert.Equal(DistrictKey.Default, DistrictKey.Parse("default"));
        Assert.Equal(new DistrictKey(-3, 12), DistrictKey.Parse("d_-3_12"));
        Assert.Equal("d_-3_12", new DistrictKey(-3, 12).ToId());
        Assert.Throws<FormatException>(() => DistrictKey.Parse("not-a-district"));
        Assert.Throws<OverflowException>(() => DistrictKey.Parse("d_99999999999999999999_0"));
    }

    [Fact]
    public void RoadHelpers_IdentifyFixedBandsAcrossBoundaries()
    {
        var chunk = new ChunkGenerator().Generate(1L, 1, -3, 5);
        var (ox, oy) = WorldMath.ChunkOriginTile(-3, 5);

        for (var i = 0; i < WorldMath.ChunkSizeTiles; i++)
        {
            var expectedVertical = i >= WorldMath.RoadStartTile && i < WorldMath.RoadEndTileExclusive;
            Assert.Equal(expectedVertical, WorldMath.IsRoadGlobalTile(-3, 5, ox + i, oy + 10));
            Assert.Equal(expectedVertical, WorldMath.IsRoadGlobalTile(-3, 5, ox + i, oy + WorldMath.ChunkSizeTiles - 1));
        }

        var roadLane = WorldMath.RoadStartTile + 2;
        Assert.True(WorldMath.IsRoadTileAtWorld((ox + roadLane) * 32f + 1f, (oy - 500) * 32f));
        Assert.False(WorldMath.IsRoadTileAtWorld((ox + WorldMath.RoadStartTile - 1) * 32f + 16f, (oy + WorldMath.RoadStartTile - 1) * 32f + 16f));
    }

    [Fact]
    public void SnowEligibleTiles_ExcludeRoadsBuildingsCollisionsAndApproaches()
    {
        var chunk = new ChunkGenerator().Generate(77L, 1, 0, 0);
        var (ox, oy) = WorldMath.ChunkOriginTile(0, 0);

        Assert.False(SnowRules.IsSnowEligibleTile(chunk, WorldMath.RoadStartTile + 2, 10));
        Assert.False(SnowRules.IsSnowEligibleTile(chunk, 10, WorldMath.RoadStartTile + 2));
        Assert.False(SnowRules.IsSnowEligibleTile(chunk, -1, 10));
        Assert.False(SnowRules.IsSnowEligibleTile(chunk, WorldMath.ChunkSizeTiles, 10));

        foreach (var building in chunk.Buildings)
        {
            var (lx, ly) = WorldMath.LocalTileFromGlobal(
                (int)(building.Footprint.X / 32f) + 1,
                (int)(building.Footprint.Y / 32f) + 1);
            Assert.False(SnowRules.IsSnowEligibleTile(chunk, lx, ly));
        }

        foreach (var door in chunk.Doors)
        {
            var (ax, ay) = WorldMath.LocalTileFromGlobal(door.ApproachTile.X, door.ApproachTile.Y);
            Assert.False(SnowRules.IsSnowEligibleTile(chunk, ax, ay));
        }

        var eligibleCount = 0;
        for (var x = 0; x < WorldMath.ChunkSizeTiles; x++)
        {
            for (var y = 0; y < WorldMath.ChunkSizeTiles; y++)
            {
                if (SnowRules.IsSnowEligibleTile(chunk, x, y))
                {
                    eligibleCount++;
                    Assert.Equal(SnowTileState.Deep, SnowRules.GetBaseSnowState(chunk, x, y));
                }
            }
        }

        Assert.True(eligibleCount > 400, "Expected plenty of clearable snow tiles in yards.");
    }

    [Fact]
    public void SnowDeltas_ApplyOnlyToEligibleTiles_AndRestoreAfterExpiry()
    {
        var generator = new ChunkGenerator();
        var baseChunk = generator.Generate(77L, 1, 1, 0);

        (int X, int Y) snowTile = default;
        for (var x = 2; x < 28 && snowTile == default; x++)
        {
            for (var y = 2; y < 28; y++)
            {
                if (SnowRules.IsSnowEligibleTile(baseChunk, x, y))
                {
                    snowTile = (x, y);
                    break;
                }
            }
        }

        Assert.NotEqual(default, snowTile);

        var deltas = new[]
        {
            new SnowDelta { Tile = new TileCoord { X = snowTile.X, Y = snowTile.Y }, State = SnowTileState.Cleared, ClearedPermyriad = 10000, RestoreAfterUnixMs = 5000 },
            new SnowDelta { Tile = new TileCoord { X = WorldMath.RoadStartTile + 2, Y = 10 }, State = SnowTileState.Cleared, ClearedPermyriad = 10000 },
            new SnowDelta { Tile = new TileCoord { X = 1, Y = 1 }, State = SnowTileState.Cleared, ClearedPermyriad = 20000 },
        };

        var withSnow = SnowRules.WithSnowDeltas(baseChunk, deltas);
        var single = Assert.Single(withSnow.SnowDeltas);
        Assert.Equal(snowTile.X, single.Tile.X);
        Assert.Equal(SnowTileState.Cleared, SnowRules.ResolveSnowState(withSnow, snowTile.X, snowTile.Y, nowUnixMs: 4999));
        Assert.Equal(SnowTileState.Deep, SnowRules.ResolveSnowState(withSnow, snowTile.X, snowTile.Y, nowUnixMs: 5000));
        Assert.Empty(baseChunk.SnowDeltas);
    }

    [Fact]
    public void WithSnowDeltas_StampsOwningChunk_AndIgnoresForeignChunkDeltas()
    {
        var generator = new ChunkGenerator();
        var baseChunk = generator.Generate(77L, 1, 1, 0);
        var snowTile = Enumerable.Range(2, 24)
            .SelectMany(x => Enumerable.Range(2, 24).Select(y => (X: x, Y: y)))
            .First(p => SnowRules.IsSnowEligibleTile(baseChunk, p.X, p.Y));

        var foreign = new SnowDelta
        {
            Tile = new TileCoord { X = snowTile.X, Y = snowTile.Y },
            State = SnowTileState.Cleared,
            ClearedPermyriad = 10000,
            ChunkX = 2,
            ChunkY = 0,
        };
        var local = new SnowDelta
        {
            Tile = new TileCoord { X = snowTile.X, Y = snowTile.Y },
            State = SnowTileState.Trampled,
            ClearedPermyriad = 3000,
        };

        var merged = SnowRules.WithSnowDeltas(baseChunk, [foreign, local]);
        var stamped = Assert.Single(merged.SnowDeltas);
        Assert.True(stamped.HasChunkX);
        Assert.True(stamped.HasChunkY);
        Assert.Equal(1, stamped.ChunkX);
        Assert.Equal(0, stamped.ChunkY);
        Assert.Equal(SnowTileState.Trampled, SnowRules.ResolveSnowState(merged, snowTile.X, snowTile.Y, 1000));
        Assert.False(SnowRules.BelongsToChunk(foreign, 1, 0));
    }

    [Fact]
    public void CircleIntersectsAabb_HandlesEdgesCornersAndSeparation()
    {
        var box = new Aabb(100f, 100f, 50f, 50f);

        Assert.True(WorldCollision.CircleIntersectsAabb(120f, 120f, 10f, box));
        Assert.True(WorldCollision.CircleIntersectsAabb(90f, 125f, 10.5f, box));
        Assert.False(WorldCollision.CircleIntersectsAabb(89f, 125f, 10f, box));
        Assert.True(WorldCollision.CircleIntersectsAabb(93f, 93f, 10f, box));
        Assert.False(WorldCollision.CircleIntersectsAabb(92f, 92f, 10f, box));
        Assert.False(WorldCollision.CircleIntersectsAabb(80f, 80f, 10f, box));
        Assert.False(WorldCollision.CircleIntersectsAabb(90f, 125f, 0f, box));
    }

    [Fact]
    public void MoveCircle_SlidesAlongWall_AndDoesNotTunnelAtHighSpeed()
    {
        var wall = new CollisionRect { ColliderId = "wall", Bounds = new Rect { X = 100f, Y = 0f, Width = 16f, Height = 200f } };
        var colliders = new[] { wall };

        var start = new Vector2(60f, 50f);
        var moved = WorldCollision.MoveCircle(start, new Vector2(200f, 60f), 10f, colliders);

        Assert.True(moved.X <= 90.01f, $"Circle tunneled through wall: {moved}");
        Assert.True(moved.Y > 50f, "Circle should slide along the wall on Y.");
        Assert.True(WorldCollision.IsCircleFree(moved, 10f, colliders));
    }

    [Fact]
    public void MoveCircle_PassesThroughDoorwayGapInGeneratedBuilding()
    {
        var chunk = new ChunkGenerator().Generate(42L, 1, 0, 0);
        var door = chunk.Doors[0];
        var (dx, dy) = WorldMath.ApproachOffset(door.Facing);
        var (ax, ay) = WorldMath.TileCenterToWorld(door.ApproachTile.X, door.ApproachTile.Y);
        var start = new Vector2(ax, ay);
        var toDoorway = WorldCollision.MoveCircle(start, new Vector2(-dx * 32f, -dy * 32f), 8f, chunk.Collisions);
        var (doorCenterX, doorCenterY) = WorldMath.TileCenterToWorld(door.ApproachTile.X - dx, door.ApproachTile.Y - dy);

        Assert.Equal(doorCenterX, toDoorway.X, 1);
        Assert.Equal(doorCenterY, toDoorway.Y, 1);

        var inside = WorldCollision.MoveCircle(toDoorway, new Vector2(-dx * 32f, -dy * 32f), 8f, chunk.Collisions);
        var (insideX, insideY) = WorldMath.TileCenterToWorld(door.ApproachTile.X - dx * 2, door.ApproachTile.Y - dy * 2);
        Assert.Equal(insideX, inside.X, 1);
        Assert.Equal(insideY, inside.Y, 1);
    }

    [Fact]
    public void DepenetrateCircle_PushesOverlappingCircleOutOfCollider()
    {
        var collider = new CollisionRect { ColliderId = "c", Bounds = new Rect { X = 100f, Y = 100f, Width = 32f, Height = 32f } };
        var resolved = WorldCollision.DepenetrateCircle(new Vector2(104f, 116f), 10f, new[] { collider });

        Assert.True(WorldCollision.IsCircleFree(resolved, 10f, new[] { collider }));
    }
}
