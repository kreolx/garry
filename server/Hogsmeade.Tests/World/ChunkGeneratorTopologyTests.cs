using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.World;

namespace Hogsmeade.Tests.World;

public sealed class ChunkGeneratorTopologyTests
{
    private readonly ChunkGenerator _generator = new();

    [Fact]
    public void Roads_ContinueSeamlesslyAcrossAllChunkBoundaries()
    {
        (int X, int Y)[] origins = [(0, 0), (-1, -1), (-4, 3), (7, -8)];
        foreach (var (cx, cy) in origins)
        {
            var center = _generator.Generate(123L, 1, cx, cy);
            var east = _generator.Generate(123L, 1, cx + 1, cy);
            var west = _generator.Generate(123L, 1, cx - 1, cy);
            var south = _generator.Generate(123L, 1, cx, cy + 1);
            var north = _generator.Generate(123L, 1, cx, cy - 1);

            var (ox, oy) = WorldMath.ChunkOriginTile(cx, cy);

            var centerH = Assert.Single(center.Roads, r => r.Kind == RoadKind.Main);
            var eastH = Assert.Single(east.Roads, r => r.Kind == RoadKind.Main);
            var westH = Assert.Single(west.Roads, r => r.Kind == RoadKind.Main);
            Assert.Equal(centerH.StartTile.Y, eastH.StartTile.Y);
            Assert.Equal(centerH.EndTile.X + 1, eastH.StartTile.X);
            Assert.Equal(westH.EndTile.X + 1, centerH.StartTile.X);

            var centerV = Assert.Single(center.Roads, r => r.Kind == RoadKind.Cross);
            var southV = Assert.Single(south.Roads, r => r.Kind == RoadKind.Cross);
            var northV = Assert.Single(north.Roads, r => r.Kind == RoadKind.Cross);
            Assert.Equal(centerV.StartTile.X, southV.StartTile.X);
            Assert.Equal(centerV.EndTile.Y + 1, southV.StartTile.Y);
            Assert.Equal(northV.EndTile.Y + 1, centerV.StartTile.Y);

            Assert.True(WorldMath.IsRoadGlobalTile(cx, cy, ox + 29, oy + 32));
            Assert.True(WorldMath.IsRoadGlobalTile(cx, cy, ox + 30, oy + 32));
            Assert.True(WorldMath.IsRoadGlobalTile(cx + 1, cy, ox + 64, oy + 32));
            Assert.True(WorldMath.IsRoadGlobalTile(cx, cy + 1, ox + 32, oy + 64));
        }
    }

    [Fact]
    public void DistrictOriginChunks_ContainCentralPlaza_AndOtherChunksDoNot()
    {
        // Village and legacy (out-of-bounds) district origins have a central plaza.
        (int X, int Y)[] plazaChunks = [(0, 0), (4, 4), (0, 4), (-4, -4), (-8, 4)];
        foreach (var (cx, cy) in plazaChunks)
        {
            Assert.True(WorldMath.IsDistrictOriginChunk(cx, cy));
            var chunk = _generator.Generate(77L, 1, cx, cy);
            var (ox, oy) = WorldMath.ChunkOriginTile(cx, cy);

            var plazaTree = Assert.Single(chunk.Decor, d => d.DecorId.EndsWith("_plaza", StringComparison.Ordinal) && d.TemplateId == "fir");
            var (treeX, treeY) = WorldMath.TileCenterToWorld(ox + 32, oy + 32);
            Assert.Equal(treeX, plazaTree.Position.X, 2);
            Assert.Equal(treeY, plazaTree.Position.Y, 2);

            Assert.True(chunk.Decor.Count(d => d.TemplateId == "bench") >= 4);
            Assert.True(chunk.Decor.Count(d => d.TemplateId == "lamp") >= 4);
            ChunkInvariantValidator.Validate(chunk);
        }

        // Playable wild district origins (4,0) forest and (8,0) castle ruins are district origins by math,
        // but wild biomes generate no village plaza or buildings.
        (int X, int Y)[] wildOriginChunks = [(4, 0), (8, 0)];
        foreach (var (cx, cy) in wildOriginChunks)
        {
            Assert.True(WorldMath.IsDistrictOriginChunk(cx, cy));
            Assert.True(WorldTopology.IsPlayableChunk(cx, cy));
            var chunk = _generator.Generate(77L, 1, cx, cy);
            Assert.NotEqual(WorldChunkKind.Village, WorldTopology.GetChunkKind(cx, cy));
            Assert.Empty(chunk.Buildings);
            Assert.DoesNotContain(chunk.Decor, d => d.DecorId.EndsWith("_plaza", StringComparison.Ordinal));
        }

        (int X, int Y)[] regularChunks = [(1, 0), (3, 3), (-1, -1), (2, -1)];
        foreach (var (cx, cy) in regularChunks)
        {
            Assert.False(WorldMath.IsDistrictOriginChunk(cx, cy));
            var chunk = _generator.Generate(77L, 1, cx, cy);
            Assert.DoesNotContain(chunk.Decor, d => d.DecorId.EndsWith("_plaza", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void AllBuildingKindsAndThreeInnVariants_AppearAcrossChunks()
    {
        var styles = new HashSet<BuildingStyle>();
        var innVariants = new HashSet<int>();
        var decorTemplates = new HashSet<string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.Ordinal);

        for (var x = -8; x < 8; x++)
        {
            for (var y = -4; y < 4; y++)
            {
                var chunk = _generator.Generate(20261214L, 1, x, y);
                foreach (var building in chunk.Buildings)
                {
                    styles.Add(building.Style);
                    if (building.Style == BuildingStyle.Inn)
                    {
                        innVariants.Add(building.TemplateVariant);
                    }

                    names.Add(building.DisplayName);
                }

                foreach (var decor in chunk.Decor)
                {
                    decorTemplates.Add(decor.TemplateId);
                }
            }
        }

        Assert.Contains(BuildingStyle.House, styles);
        Assert.Contains(BuildingStyle.Inn, styles);
        Assert.Contains(BuildingStyle.Shop, styles);
        Assert.Equal([0, 1, 2], innVariants.OrderBy(v => v).ToArray());
        Assert.True(names.Count >= 10, "Expected varied seed-dependent building names.");

        string[] requiredDecor = ["lamp", "bench", "snowdrift", "snowman", "cart", "sign", "fir"];
        foreach (var template in requiredDecor)
        {
            Assert.Contains(template, decorTemplates);
        }
    }

    [Fact]
    public void SeveralHundredChunks_SatisfyAllTopologyInteriorAndCollisionInvariants()
    {
        for (var x = -12; x <= 12; x++)
        {
            for (var y = -9; y <= 9; y++)
            {
                var chunk = _generator.Generate(555_123L, 1, x, y);
                ChunkInvariantValidator.Validate(chunk);
            }
        }

        (int X, int Y)[] farCoordinates =
        [
            (1000, -1000), (-1000, 1000), (1_000_000, 1_000_000), (-1_000_000, -1_000_000),
            (int.MinValue, 0), (int.MaxValue, 0), (0, int.MinValue), (0, int.MaxValue),
            (int.MinValue, int.MaxValue),
        ];
        foreach (var (x, y) in farCoordinates)
        {
            var chunk = _generator.Generate(555_123L, 1, x, y);
            ChunkInvariantValidator.Validate(chunk, checkFineFloatGeometry: false);
        }
    }

    [Fact]
    public void DistrictSpawnPoint_IsWalkableInDistrictPlazaChunk()
    {
        foreach (var district in new[] { DistrictKey.Default, new DistrictKey(-1, 0), new DistrictKey(2, -3) })
        {
            var (originX, originY) = WorldMath.DistrictOriginChunk(district);
            var chunk = _generator.Generate(999L, 1, originX, originY);
            var spawn = ChunkGenerator.GetDistrictSpawnPoint(district);

            Assert.True(WorldCollision.IsCircleFree(spawn, 12f, chunk.Collisions));
        }
    }
}
