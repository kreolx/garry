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

            var roadLane = WorldMath.RoadStartTile + 2;
            Assert.True(WorldMath.IsRoadGlobalTile(cx, cy, ox + roadLane - 1, oy + roadLane));
            Assert.True(WorldMath.IsRoadGlobalTile(cx, cy, ox + roadLane, oy + roadLane));
            Assert.True(WorldMath.IsRoadGlobalTile(cx + 1, cy, ox + WorldMath.ChunkSizeTiles, oy + roadLane));
            Assert.True(WorldMath.IsRoadGlobalTile(cx, cy + 1, ox + roadLane, oy + WorldMath.ChunkSizeTiles));
        }
    }

    private static readonly string[] HubParkTemplates =
    [
        "fountain", "carousel", "ferris_wheel", "ice_rink", "christmas_tree",
        "gazebo", "market_stall", "gift_stack", "candy_cane", "snow_fort",
        "festive_lamp", "sled",
    ];

    // Festive lamps also appear in non-hub pocket parks; the rest are hub-only attractions.
    private static readonly string[] HubOnlyLandmarks =
        HubParkTemplates.Where(t => t != "festive_lamp").ToArray();

    [Fact]
    public void HubChunk_ContainsThemedParks_AndOtherChunksDoNot()
    {
        // Only the village hub (0,0) has themed park attractions.
        var hub = _generator.Generate(77L, 1, 0, 0);
        Assert.True(WorldTopology.IsVillageOriginChunk(0, 0));
        Assert.True(WorldTopology.IsPlayableChunk(0, 0));
        Assert.Equal(4, hub.Buildings.Count);

        foreach (var template in HubParkTemplates)
        {
            Assert.Contains(hub.Decor, d => d.TemplateId == template);
        }

        Assert.True(hub.Decor.Count(d => d.TemplateId == "bench") >= 4);
        Assert.True(hub.Decor.Count(d => d.TemplateId is "lamp" or "festive_lamp") >= 4);
        Assert.Contains(hub.Npcs, n => n.Role == "villager");
        Assert.DoesNotContain(hub.Decor, d => d.DecorId.EndsWith("_plaza", StringComparison.Ordinal));
        ChunkInvariantValidator.Validate(hub);

        // Playable wild chunks (including district-origin math cells) have no attractions or buildings.
        (int X, int Y)[] wildChunks = [(4, 0), (3, 0), (-4, 1), (0, -4), (2, -1)];
        foreach (var (cx, cy) in wildChunks)
        {
            Assert.False(WorldTopology.IsVillageOriginChunk(cx, cy));
            Assert.True(WorldTopology.IsPlayableChunk(cx, cy));
            var chunk = _generator.Generate(77L, 1, cx, cy);
            Assert.NotEqual(WorldChunkKind.Village, WorldTopology.GetChunkKind(cx, cy));
            Assert.Empty(chunk.Buildings);
            Assert.DoesNotContain(chunk.Decor, d => d.DecorId.EndsWith("_plaza", StringComparison.Ordinal));
            foreach (var template in HubOnlyLandmarks)
            {
                Assert.DoesNotContain(chunk.Decor, d => d.TemplateId == template);
            }
        }

        // Non-hub playable village chunks generate dense city rows without hub-only attractions.
        (int X, int Y)[] playableVillages = [(1, 0), (-1, 0), (-1, -1), (1, 1)];
        foreach (var (cx, cy) in playableVillages)
        {
            Assert.True(WorldTopology.IsPlayableChunk(cx, cy));
            Assert.Equal(WorldChunkKind.Village, WorldTopology.GetChunkKind(cx, cy));
            var chunk = _generator.Generate(77L, 1, cx, cy);
            Assert.NotEmpty(chunk.Buildings);
            Assert.DoesNotContain(chunk.Decor, d => d.DecorId.EndsWith("_plaza", StringComparison.Ordinal));
            foreach (var template in HubOnlyLandmarks)
            {
                Assert.DoesNotContain(chunk.Decor, d => d.TemplateId == template);
            }
        }

        // Out-of-bounds chunks that are not the hub still do not generate hub attractions.
        (int X, int Y)[] legacyChunks = [(5, 0), (-5, 0), (0, -5), (0, 5), (5, 5), (-6, -6)];
        foreach (var (cx, cy) in legacyChunks)
        {
            Assert.False(WorldTopology.IsPlayableChunk(cx, cy));
            Assert.False(WorldTopology.IsVillageOriginChunk(cx, cy));
            var chunk = _generator.Generate(77L, 1, cx, cy);
            if (chunk.Decor.Any(d => d.DecorId.EndsWith("_plaza", StringComparison.Ordinal)))
            {
                Assert.Fail($"Legacy chunk ({cx},{cy}) must not generate a plaza.");
            }

            foreach (var template in HubOnlyLandmarks)
            {
                Assert.DoesNotContain(chunk.Decor, d => d.TemplateId == template);
            }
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
        Assert.Equal([0, 1, 2, 3], innVariants.OrderBy(v => v).ToArray());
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
    public void GeneratedNpcs_FromNamePools_HaveConcreteAndConsistentGender()
    {
        (int X, int Y)[] villageChunks = [(0, 0), (1, 0)];
        var generated = villageChunks.Select(c => _generator.Generate(77L, 1, c.X, c.Y)).ToArray();
        var interiorNpcs = generated.SelectMany(c => c.Interiors).SelectMany(i => i.Npcs).ToArray();
        var outdoorNpcs = generated.SelectMany(c => c.Npcs).ToArray();

        var barkeepers = interiorNpcs.Where(n => n.Role == "barkeeper").ToArray();
        var shopkeepers = interiorNpcs.Where(n => n.Role == "shopkeeper").ToArray();
        var villagers = outdoorNpcs.Where(n => n.Role == "villager").ToArray();

        Assert.NotEmpty(barkeepers);
        Assert.NotEmpty(shopkeepers);
        Assert.NotEmpty(villagers);
        Assert.All(barkeepers, npc => Assert.NotEqual(NpcGender.Unspecified, npc.Gender));
        Assert.All(shopkeepers, npc => Assert.NotEqual(NpcGender.Unspecified, npc.Gender));
        Assert.All(villagers, npc => Assert.NotEqual(NpcGender.Unspecified, npc.Gender));

        var pooledNpcs = interiorNpcs
            .Where(n => n.Role is "barkeeper" or "shopkeeper" or "patron" or "resident")
            .Concat(villagers)
            .ToArray();
        Assert.All(pooledNpcs, npc => Assert.True(
            npc.Gender is NpcGender.Female or NpcGender.Male,
            $"NPC '{npc.DisplayName}' ({npc.Role}) must have a concrete gender, got {npc.Gender}."));
        Assert.All(
            pooledNpcs.GroupBy(n => n.DisplayName, StringComparer.Ordinal),
            group => Assert.Single(group.Select(n => n.Gender).Distinct()));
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
