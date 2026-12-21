using System.Numerics;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Magic;
using Hogsmeade.Server.Modules.World;

namespace Hogsmeade.Tests.World;

public sealed class CustomWorldMapTests
{
    private const long Seed = 77L;
    private const uint Version = 1;

    [Theory]
    [InlineData("""{ "version": 1, "enabled": false, "chunks": { "-1,-1": { "buildings": [], "decor": [], "paths": [] } } }""")]
    [InlineData("""{ "version": 1 }""")]
    [InlineData("{}")]
    public void Loader_DisabledOrDefaultJson_YieldsDisabledMapAndTryGetChunkFalse(string json)
    {
        var map = CustomWorldMapLoader.Parse(json);

        Assert.False(map.Enabled);
        Assert.False(map.ContainsChunk(-1, -1));
        Assert.False(map.TryGetChunk(-1, -1, out _));
    }

    [Fact]
    public void Loader_MissingFile_ReturnsDisabledEmptyMap()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "hogsmeade-custom-map-tests", Guid.NewGuid().ToString("N"));

        var map = CustomWorldMapLoader.Load("missing-custom-map.json", baseDirectory: tempDir);

        Assert.False(map.Enabled);
        Assert.True(map.IsEmpty);
        Assert.Empty(map.Chunks);
        Assert.False(map.TryGetChunk(0, 0, out _));
        Assert.False(map.TryGetChunk(-1, -1, out _));

        Assert.False(CustomWorldMapLoader.Load(null).Enabled);
        Assert.False(CustomWorldMapLoader.Load("   ").Enabled);
    }

    [Fact]
    public void Loader_EnabledJson_NormalizesChunkKeyAndParsesEntriesCaseInsensitively()
    {
        const string json = """
            {
              "Version": 1,
              "ENABLED": true,
              "Chunks": {
                " -1, -1 ": {
                  "Buildings": [
                    { "Template": "house", "VARIANT": 4, "X": -118, "y": -108, "FACING": "down" }
                  ],
                  "DECOR": [
                    { "template": "fir", "x": -98, "y": -98 }
                  ],
                  "paths": [
                    { "X": -113, "y": -99 }
                  ]
                },
                "not-a-chunk": {
                  "buildings": []
                }
              }
            }
            """;

        var map = CustomWorldMapLoader.Parse(json);

        Assert.True(map.Enabled);
        Assert.Equal(1, map.Version);
        Assert.False(map.IsEmpty);
        Assert.Single(map.Chunks);
        Assert.True(map.ContainsChunk(-1, -1));
        Assert.True(map.TryGetChunk(-1, -1, out var customChunk));
        Assert.False(map.TryGetChunk(0, 0, out _));
        Assert.False(map.TryGetChunk(-1, 0, out _));

        var building = Assert.Single(customChunk.Buildings);
        Assert.Equal("house", building.Template);
        Assert.Equal(4, building.Variant);
        Assert.Equal(-118, building.X);
        Assert.Equal(-108, building.Y);
        Assert.Equal("down", building.Facing);

        var decor = Assert.Single(customChunk.Decor);
        Assert.Equal("fir", decor.Template);
        Assert.Equal(-98, decor.X);
        Assert.Equal(-98, decor.Y);

        var path = Assert.Single(customChunk.Paths);
        Assert.Equal(-113, path.X);
        Assert.Equal(-99, path.Y);
    }

    [Theory]
    [InlineData("{ not valid json")]
    [InlineData("null")]
    [InlineData("")]
    public void Loader_InvalidJson_ReturnsDisabledFallback(string json)
    {
        var map = CustomWorldMapLoader.Parse(json);

        Assert.False(map.Enabled);
        Assert.True(map.IsEmpty);
        Assert.False(map.TryGetChunk(-1, -1, out _));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(-1)]
    public void Loader_UnsupportedVersion_ReturnsDisabledFallback(int version)
    {
        var json = $$"""
            {
              "version": {{version}},
              "enabled": true,
              "chunks": {
                "0,0": { "buildings": [], "decor": [], "paths": [] }
              }
            }
            """;

        var map = CustomWorldMapLoader.Parse(json);

        Assert.False(map.Enabled);
        Assert.True(map.IsEmpty);
        Assert.False(map.TryGetChunk(0, 0, out _));
    }

    [Fact]
    public void Generator_EnabledCustomCityChunk_ReplacesProceduralContentAndKeepsRoadsAndInvariants()
    {
        var map = CustomWorldMapLoader.Parse(BuildCityChunkMapJson(-1, -1));
        Assert.True(map.Enabled);

        var generator = new ChunkGenerator(map);
        var chunk = generator.Generate(Seed, Version, -1, -1);
        var (originX, originY) = WorldMath.ChunkOriginTile(-1, -1);
        var template = BuildingCatalog.GetHouseTemplate(4);
        Assert.Equal(11, template.WidthTiles);
        Assert.Equal(9, template.HeightTiles);

        // Chunk metadata and procedural roads remain intact.
        Assert.Equal(-1, chunk.ChunkX);
        Assert.Equal(-1, chunk.ChunkY);
        Assert.Equal("village", chunk.Biome);
        Assert.Equal(2, chunk.Roads.Count);
        var horizontal = Assert.Single(chunk.Roads, r => r.Kind == RoadKind.Main);
        var vertical = Assert.Single(chunk.Roads, r => r.Kind == RoadKind.Cross);
        Assert.Equal(unchecked((int)originY + WorldMath.RoadStartTile), horizontal.StartTile.Y);
        Assert.Equal(unchecked((int)originX + WorldMath.RoadStartTile), vertical.StartTile.X);

        // Exactly the custom house is placed; no procedural city rows are added.
        var building = Assert.Single(chunk.Buildings);
        Assert.Equal(BuildingStyle.House, building.Style);
        Assert.Equal(4, building.TemplateVariant);
        Assert.Equal($"bld_{originX + 10}_{originY + 20}", building.BuildingId);
        Assert.Equal(unchecked((int)originX + 10) * 32f, building.Footprint.X);
        Assert.Equal(unchecked((int)originY + 20) * 32f, building.Footprint.Y);
        Assert.Equal(11 * 32f, building.Footprint.Width);
        Assert.Equal(9 * 32f, building.Footprint.Height);

        // Unique ids across buildings, doors, interiors, decor and colliders.
        Assert.Single(chunk.Buildings);
        Assert.Single(chunk.Doors);
        Assert.Single(chunk.Interiors);
        Assert.Equal(chunk.Buildings.Count, chunk.Buildings.Select(b => b.BuildingId).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(chunk.Doors.Count, chunk.Doors.Select(d => d.DoorId).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(chunk.Interiors.Count, chunk.Interiors.Select(i => i.InteriorId).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(chunk.Decor.Count, chunk.Decor.Select(d => d.DecorId).Distinct(StringComparer.Ordinal).Count());
        Assert.NotEmpty(chunk.Collisions);
        Assert.Equal(chunk.Collisions.Count, chunk.Collisions.Select(c => c.ColliderId).Distinct(StringComparer.Ordinal).Count());

        // Door and interior wiring.
        var doorId = Assert.Single(building.DoorIds);
        var door = Assert.Single(chunk.Doors);
        Assert.Equal(doorId, door.DoorId);
        Assert.Equal($"door_{originX + 10}_{originY + 20}", door.DoorId);
        Assert.Equal(building.BuildingId, door.BuildingId);
        Assert.Equal(Direction.Down, door.Facing);
        Assert.Equal(unchecked((int)originX + 15), door.ApproachTile.X);
        Assert.Equal(unchecked((int)originY + 29), door.ApproachTile.Y);
        Assert.False(WorldMath.IsRoadLocalTile(15, 29));

        var interior = Assert.Single(chunk.Interiors);
        Assert.Equal(door.TargetInteriorId, interior.InteriorId);
        Assert.Equal($"int_{originX + 10}_{originY + 20}", interior.InteriorId);
        Assert.Equal(building.BuildingId, interior.BuildingId);
        var (returnX, returnY) = WorldMath.TileCenterToWorld(door.ApproachTile.X, door.ApproachTile.Y);
        Assert.Equal(returnX, interior.ReturnPoint.X, 2);
        Assert.Equal(returnY, interior.ReturnPoint.Y, 2);
        Assert.NotEmpty(interior.Exits);
        Assert.True(interior.Collisions.Count >= 5);

        // Footprint stays inside the chunk and never overlaps road tiles.
        var footprint = Aabb.FromRect(building.Footprint);
        Assert.True(footprint.Left >= originX * 32f && footprint.Top >= originY * 32f);
        Assert.True(footprint.Right <= (originX + WorldMath.ChunkSizeTiles) * 32f);
        Assert.True(footprint.Bottom <= (originY + WorldMath.ChunkSizeTiles) * 32f);
        for (var dy = 0; dy < template.HeightTiles; dy++)
        {
            for (var dx = 0; dx < template.WidthTiles; dx++)
            {
                Assert.False(WorldMath.IsRoadLocalTile(10 + dx, 20 + dy), "Building footprint overlaps a road tile.");
            }
        }

        // Walls are present, doorway is open, and colliders avoid roads and door/approach tiles.
        Assert.Contains(chunk.Collisions, c => c.ColliderId.StartsWith($"{building.BuildingId}_wall_", StringComparison.Ordinal));
        Assert.True(WorldCollision.IsCircleFree(door.Position.X, door.Position.Y, 10f, chunk.Collisions));
        var doorTile = Aabb.FromTile(door.ApproachTile.X - WorldMath.ApproachOffset(door.Facing).Dx, door.ApproachTile.Y - WorldMath.ApproachOffset(door.Facing).Dy);
        var approachTile = Aabb.FromTile(door.ApproachTile.X, door.ApproachTile.Y);
        var roadH = new Aabb(originX * 32f, (originY + WorldMath.RoadStartTile) * 32f, WorldMath.ChunkSizePx, WorldMath.RoadWidthTiles * 32f);
        var roadV = new Aabb((originX + WorldMath.RoadStartTile) * 32f, originY * 32f, WorldMath.RoadWidthTiles * 32f, WorldMath.ChunkSizePx);
        foreach (var collision in chunk.Collisions)
        {
            var box = Aabb.FromRect(collision.Bounds);
            Assert.False(box.Intersects(roadH) || box.Intersects(roadV), $"Collider {collision.ColliderId} overlaps road.");
            Assert.False(box.Intersects(doorTile) || box.Intersects(approachTile), $"Collider {collision.ColliderId} overlaps door/approach.");
        }

        // Approach is reachable on foot straight down to the horizontal road.
        for (var y = 29; y < WorldMath.RoadStartTile; y++)
        {
            var (wx, wy) = WorldMath.TileCenterToWorld(originX + 15, originY + y);
            Assert.True(WorldCollision.IsCircleFree(wx, wy, 10f, chunk.Collisions), $"Approach corridor tile (15,{y}) is blocked.");
        }

        // Custom decor has a collider; path tiles are visual only and excluded from collisions and snow.
        var fir = Assert.Single(chunk.Decor, d => d.TemplateId == "fir");
        Assert.NotNull(fir.Collision);
        Assert.Contains(chunk.Collisions, c => c.ColliderId == fir.Collision.ColliderId);
        var (firWorldX, firWorldY) = WorldMath.TileCenterToWorld(originX + 30, originY + 30);
        Assert.Equal(firWorldX, fir.Position.X);
        Assert.Equal(firWorldY, fir.Position.Y);

        var paths = chunk.Decor.Where(d => d.TemplateId == "path").ToArray();
        Assert.Equal(3, paths.Length);
        Assert.Equal(4, chunk.Decor.Count);
        foreach (var path in paths)
        {
            Assert.Null(path.Collision);
            Assert.DoesNotContain(chunk.Collisions, c => c.ColliderId.StartsWith(path.DecorId, StringComparison.Ordinal));
            var (lx, ly) = WorldMath.LocalTileFromGlobal(
                WorldMath.FloorToInt(path.Position.X / WorldMath.TileSizePx),
                WorldMath.FloorToInt(path.Position.Y / WorldMath.TileSizePx));
            Assert.False(WorldMath.IsRoadLocalTile(lx, ly));
            Assert.False(SnowRules.IsSnowEligibleTile(chunk, lx, ly));
        }

        var (emptyWorldX, emptyWorldY) = WorldMath.TileCenterToWorld(originX + 40, originY + 40);
        Assert.True(WorldCollision.IsCircleFree(emptyWorldX, emptyWorldY, 10f, chunk.Collisions));
        Assert.True(SnowRules.IsSnowEligibleTile(chunk, 40, 40));
    }

    [Fact]
    public void Generator_CustomBuildingInteriorSpellTeacher_PlacesReachableCollisionFreeTeacherWithExactDialogueId()
    {
        var (originX, originY) = WorldMath.ChunkOriginTile(-1, -1);
        var houseX = checked((int)originX + 10);
        var houseY = checked((int)originY + 20);
        var json = $$"""
            {
              "version": 1,
              "enabled": true,
              "chunks": {
                "-1,-1": {
                  "buildings": [
                    {
                      "template": "house",
                      "variant": 4,
                      "x": {{houseX}},
                      "y": {{houseY}},
                      "facing": "down",
                      "npcs": [
                        { "role": "spell_teacher", "name": "Test Teacher", "dialogueId": "village_charms" }
                      ]
                    }
                  ],
                  "decor": [],
                  "paths": []
                }
              }
            }
            """;

        var map = CustomWorldMapLoader.Parse(json);
        Assert.True(map.Enabled);
        Assert.True(map.TryGetChunk(-1, -1, out var customChunk));
        var customBuilding = Assert.Single(customChunk.Buildings);
        var customNpc = Assert.Single(customBuilding.Npcs);
        Assert.Equal("spell_teacher", customNpc.Role);
        Assert.Equal("Test Teacher", customNpc.Name);
        Assert.Equal("village_charms", customNpc.DialogueId);

        var chunk = new ChunkGenerator(map).Generate(Seed, Version, -1, -1);

        var interior = Assert.Single(chunk.Interiors);
        var teacher = Assert.Single(interior.Npcs, n => n.Role == "spell_teacher");
        Assert.Equal("Test Teacher", teacher.DisplayName);
        Assert.Equal("village_charms", teacher.DialogueId);
        Assert.Equal(NpcGender.Male, teacher.Gender);
        Assert.Equal(Direction.Down, teacher.Facing);
        Assert.False(string.IsNullOrWhiteSpace(teacher.NpcId));
        Assert.StartsWith($"{interior.InteriorId}_custom_", teacher.NpcId, StringComparison.Ordinal);

        var interiorNpcs = chunk.Interiors.SelectMany(i => i.Npcs).ToArray();
        Assert.Equal(interiorNpcs.Length, interiorNpcs.Select(n => n.NpcId).Distinct(StringComparer.Ordinal).Count());

        AssertInteriorTeacherCollisionFreeAndReachable(interior, teacher);
    }

    [Fact]
    public void Generator_CustomOutdoorSpellTeacher_PlacesTeacherWithExactDialogueId()
    {
        var (originX, originY) = WorldMath.ChunkOriginTile(1, 0);
        var npcX = checked((int)originX + 40);
        var npcY = checked((int)originY + 40);
        var json = $$"""
            {
              "version": 1,
              "enabled": true,
              "chunks": {
                "1,0": {
                  "buildings": [],
                  "decor": [],
                  "paths": [],
                  "npcs": [
                    { "role": "spell_teacher", "name": "Outdoor Teacher", "dialogueId": "village_dueling", "x": {{npcX}}, "y": {{npcY}}, "facing": "down" }
                  ]
                }
              }
            }
            """;

        var map = CustomWorldMapLoader.Parse(json);
        Assert.True(map.Enabled);

        var chunk = new ChunkGenerator(map).Generate(Seed, Version, 1, 0);
        var teacher = Assert.Single(chunk.Npcs, n => n.Role == "spell_teacher");
        Assert.Equal("Outdoor Teacher", teacher.DisplayName);
        Assert.Equal("village_dueling", teacher.DialogueId);
        Assert.Equal(Direction.Down, teacher.Facing);
        Assert.False(string.IsNullOrWhiteSpace(teacher.NpcId));

        var (expectedX, expectedY) = WorldMath.TileCenterToWorld(npcX, npcY);
        Assert.Equal(expectedX, teacher.Position.X);
        Assert.Equal(expectedY, teacher.Position.Y);
        Assert.True(WorldCollision.IsCircleFree(
            teacher.Position.X,
            teacher.Position.Y,
            WorldCollision.DefaultPlayerRadiusPx,
            chunk.Collisions));
    }

    [Fact]
    public void Generator_CustomOutdoorSpellTeacher_ExplicitGenderOverridesTeacherGender()
    {
        var (originX, originY) = WorldMath.ChunkOriginTile(1, 0);
        var npcX = checked((int)originX + 40);
        var npcY = checked((int)originY + 40);
        var json = $$"""
            {
              "version": 1,
              "enabled": true,
              "chunks": {
                "1,0": {
                  "buildings": [],
                  "decor": [],
                  "paths": [],
                  "npcs": [
                    { "role": "spell_teacher", "name": "Explicit Gender Teacher", "dialogueId": "village_dueling", "gender": "female", "x": {{npcX}}, "y": {{npcY}}, "facing": "down" }
                  ]
                }
              }
            }
            """;

        var map = CustomWorldMapLoader.Parse(json);
        Assert.True(map.Enabled);
        Assert.True(map.TryGetChunk(1, 0, out var customChunk));
        var customNpc = Assert.Single(customChunk.Npcs);
        Assert.Equal("female", customNpc.Gender);

        var chunk = new ChunkGenerator(map).Generate(Seed, Version, 1, 0);
        var teacher = Assert.Single(chunk.Npcs, n => n.Role == "spell_teacher");
        Assert.Equal("Explicit Gender Teacher", teacher.DisplayName);
        Assert.Equal("village_dueling", teacher.DialogueId);
        Assert.Equal(NpcGender.Female, teacher.Gender);
    }

    [Fact]
    public void Generator_CustomInteriorSpellTeacher_WithoutGender_DerivesGenderFromTeacher()
    {
        var (originX, originY) = WorldMath.ChunkOriginTile(-1, -1);
        var houseX = checked((int)originX + 10);
        var houseY = checked((int)originY + 20);
        var json = $$"""
            {
              "version": 1,
              "enabled": true,
              "chunks": {
                "-1,-1": {
                  "buildings": [
                    {
                      "template": "house",
                      "variant": 4,
                      "x": {{houseX}},
                      "y": {{houseY}},
                      "facing": "down",
                      "npcs": [
                        { "role": "spell_teacher", "name": "Derived Female Teacher", "dialogueId": "village_tricks" }
                      ]
                    }
                  ],
                  "decor": [],
                  "paths": []
                }
              }
            }
            """;

        var map = CustomWorldMapLoader.Parse(json);
        Assert.True(map.Enabled);
        Assert.True(map.TryGetChunk(-1, -1, out var customChunk));
        var customBuilding = Assert.Single(customChunk.Buildings);
        var customNpc = Assert.Single(customBuilding.Npcs);
        Assert.Null(customNpc.Gender);

        var chunk = new ChunkGenerator(map).Generate(Seed, Version, -1, -1);
        var interior = Assert.Single(chunk.Interiors);
        var teacher = Assert.Single(interior.Npcs, n => n.Role == "spell_teacher");
        Assert.Equal("Derived Female Teacher", teacher.DisplayName);
        Assert.Equal("village_tricks", teacher.DialogueId);
        Assert.Equal(NpcGender.Female, teacher.Gender);

        AssertInteriorTeacherCollisionFreeAndReachable(interior, teacher);
    }

    [Fact]
    public void Generator_CustomNonTeacherNpc_WithoutGender_HasUnspecifiedGender()
    {
        var (originX, originY) = WorldMath.ChunkOriginTile(1, 0);
        var npcX = checked((int)originX + 40);
        var npcY = checked((int)originY + 40);
        var json = $$"""
            {
              "version": 1,
              "enabled": true,
              "chunks": {
                "1,0": {
                  "buildings": [],
                  "decor": [],
                  "paths": [],
                  "npcs": [
                    { "role": "villager", "name": "Custom Villager", "x": {{npcX}}, "y": {{npcY}}, "facing": "down" }
                  ]
                }
              }
            }
            """;

        var map = CustomWorldMapLoader.Parse(json);
        Assert.True(map.Enabled);

        var chunk = new ChunkGenerator(map).Generate(Seed, Version, 1, 0);
        var villager = Assert.Single(chunk.Npcs, n => n.Role == "villager");
        Assert.Equal("Custom Villager", villager.DisplayName);
        Assert.Equal(NpcGender.Unspecified, villager.Gender);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Generator_ExplicitTeacherOutsideHub_SkipsAutoHubTeacherAndKeepsFifteenAcrossMap(bool interiorTeacher)
    {
        var (originX, originY) = WorldMath.ChunkOriginTile(-1, -1);
        var teacherPlacement = interiorTeacher
            ? $$"""
                "buildings": [
                  {
                    "template": "house",
                    "variant": 4,
                    "x": {{checked((int)originX + 10)}},
                    "y": {{checked((int)originY + 20)}},
                    "facing": "down",
                    "npcs": [
                      { "role": "spell_teacher", "name": "Explicit Interior Teacher", "dialogueId": "village_charms" }
                    ]
                  }
                ],
                "decor": [],
                "paths": []
                """
            : $$"""
                "buildings": [],
                "decor": [],
                "paths": [],
                "npcs": [
                  { "role": "spell_teacher", "name": "Explicit Outdoor Teacher", "dialogueId": "village_charms", "x": {{checked((int)originX + 40)}}, "y": {{checked((int)originY + 40)}}, "facing": "down" }
                ]
                """;
        var json = $$"""
            {
              "version": 1,
              "enabled": true,
              "chunks": {
                "0,0": { "buildings": [], "decor": [], "paths": [] },
                "-1,-1": { {{teacherPlacement}} }
              }
            }
            """;

        var generator = new ChunkGenerator(CustomWorldMapLoader.Parse(json));
        var hub = generator.Generate(Seed, Version, 0, 0);
        var other = generator.Generate(Seed, Version, -1, -1);

        var hubTeachers = hub.Npcs.Where(n => n.Role == "spell_teacher").ToArray();
        Assert.Equal(14, hubTeachers.Length);
        Assert.Equal(14, hubTeachers.Select(t => t.NpcId).Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain(hubTeachers, t => t.DialogueId == "village_charms");
        Assert.Equal(
            MagicCatalog.Teachers.Select(t => t.TeacherId).Where(id => id != "village_charms").OrderBy(id => id, StringComparer.Ordinal),
            hubTeachers.Select(t => t.DialogueId).OrderBy(id => id, StringComparer.Ordinal));

        var explicitTeachers = (interiorTeacher
                ? other.Interiors.SelectMany(i => i.Npcs)
                : other.Npcs)
            .Where(n => n.Role == "spell_teacher")
            .ToArray();
        var explicitTeacher = Assert.Single(explicitTeachers);
        Assert.Equal("village_charms", explicitTeacher.DialogueId);

        var allTeachers = hubTeachers.Concat(explicitTeachers).ToArray();
        Assert.Equal(15, allTeachers.Length);
        Assert.Equal(15, allTeachers.Select(t => t.DialogueId).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(
            MagicCatalog.Teachers.Select(t => t.TeacherId).OrderBy(id => id, StringComparer.Ordinal),
            allTeachers.Select(t => t.DialogueId).OrderBy(id => id, StringComparer.Ordinal));
    }

    [Fact]
    public void Map_IsTeacherExplicitlyPlaced_DetectsInteriorAndOutdoorTeachersAndRespectsEnabledFlag()
    {
        var (originX, originY) = WorldMath.ChunkOriginTile(-1, -1);
        var (outdoorOriginX, outdoorOriginY) = WorldMath.ChunkOriginTile(1, 0);
        var json = $$"""
            {
              "version": 1,
              "enabled": true,
              "chunks": {
                "-1,-1": {
                  "buildings": [
                    {
                      "template": "house",
                      "variant": 4,
                      "x": {{checked((int)originX + 10)}},
                      "y": {{checked((int)originY + 20)}},
                      "facing": "down",
                      "npcs": [
                        { "role": "spell_teacher", "name": "Interior Teacher", "dialogueId": "village_charms" },
                        { "role": "villager", "name": "Interior Villager", "dialogueId": "village_tricks" }
                      ]
                    }
                  ],
                  "decor": [],
                  "paths": []
                },
                "1,0": {
                  "buildings": [],
                  "decor": [],
                  "paths": [],
                  "npcs": [
                    { "role": "spell_teacher", "name": "Outdoor Teacher", "dialogueId": "village_dueling", "x": {{checked((int)outdoorOriginX + 40)}}, "y": {{checked((int)outdoorOriginY + 40)}}, "facing": "down" }
                  ]
                }
              }
            }
            """;

        var map = CustomWorldMapLoader.Parse(json);
        Assert.True(map.Enabled);
        Assert.True(map.IsTeacherExplicitlyPlaced("village_charms"));
        Assert.True(map.IsTeacherExplicitlyPlaced("village_dueling"));
        Assert.True(map.IsTeacherExplicitlyPlaced("  village_charms  "));

        // A non-teacher sharing a teacher dialogueId must not count as an explicit teacher.
        Assert.False(map.IsTeacherExplicitlyPlaced("village_tricks"));
        Assert.False(map.IsTeacherExplicitlyPlaced("lake_ice"));
        Assert.False(map.IsTeacherExplicitlyPlaced("VILLAGE_CHARMS"));
        Assert.False(map.IsTeacherExplicitlyPlaced(string.Empty));
        Assert.False(map.IsTeacherExplicitlyPlaced("   "));
        Assert.False(map.IsTeacherExplicitlyPlaced(null!));

        var disabledMap = CustomWorldMapLoader.Parse(json.Replace("\"enabled\": true", "\"enabled\": false", StringComparison.Ordinal));
        Assert.False(disabledMap.Enabled);
        Assert.False(disabledMap.IsTeacherExplicitlyPlaced("village_charms"));
        Assert.False(disabledMap.IsTeacherExplicitlyPlaced("village_dueling"));

        var defaultMap = CustomWorldMapLoader.Parse("{}");
        Assert.False(defaultMap.IsTeacherExplicitlyPlaced("village_charms"));
    }

    [Fact]
    public void Generator_UnlistedChunk_KeepsProceduralCityGeneration()
    {
        var map = CustomWorldMapLoader.Parse(BuildCityChunkMapJson(-1, -1));
        Assert.True(map.TryGetChunk(-1, -1, out _));

        var customGenerator = new ChunkGenerator(map);
        var proceduralGenerator = new ChunkGenerator();

        var customChunk = customGenerator.Generate(Seed, Version, 1, 0);
        var proceduralChunk = proceduralGenerator.Generate(Seed, Version, 1, 0);

        Assert.True(customChunk.Buildings.Count > 1);
        Assert.Equal(proceduralChunk.Buildings.Select(b => b.BuildingId), customChunk.Buildings.Select(b => b.BuildingId));
        Assert.Equal(proceduralChunk.Decor.Select(d => d.DecorId), customChunk.Decor.Select(d => d.DecorId));
        Assert.Equal(proceduralChunk.Npcs.Select(n => n.NpcId), customChunk.Npcs.Select(n => n.NpcId));
    }

    [Fact]
    public void Generator_CustomEmptyHubChunk_StillSpawnsAllFifteenSpellTeachers()
    {
        const string json = """
            {
              "version": 1,
              "enabled": true,
              "chunks": {
                "0,0": { "buildings": [], "decor": [], "paths": [] }
              }
            }
            """;

        var generator = new ChunkGenerator(CustomWorldMapLoader.Parse(json));
        var chunk = generator.Generate(Seed, Version, 0, 0);

        Assert.Equal(0, chunk.ChunkX);
        Assert.Equal(0, chunk.ChunkY);
        Assert.Equal("village", chunk.Biome);
        Assert.Empty(chunk.Buildings);
        Assert.Empty(chunk.Doors);
        Assert.Empty(chunk.Interiors);
        Assert.Empty(chunk.Decor);
        Assert.Equal(2, chunk.Roads.Count);

        var teachers = chunk.Npcs.Where(n => n.Role == "spell_teacher").ToArray();
        Assert.Equal(15, chunk.Npcs.Count);
        Assert.Equal(15, teachers.Length);
        Assert.Equal(MagicCatalog.Teachers.Count, teachers.Length);
        Assert.Equal(15, teachers.Select(t => t.NpcId).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(
            MagicCatalog.Teachers.Select(t => t.TeacherId).OrderBy(id => id, StringComparer.Ordinal),
            teachers.Select(t => t.DialogueId).OrderBy(id => id, StringComparer.Ordinal));

        foreach (var teacher in teachers)
        {
            Assert.True(WorldCollision.IsCircleFree(
                teacher.Position.X,
                teacher.Position.Y,
                WorldCollision.DefaultPlayerRadiusPx,
                chunk.Collisions));
        }
    }

    [Fact]
    public void Generator_DisabledCustomMap_MatchesDefaultProceduralGenerator()
    {
        var json = BuildCityChunkMapJson(-1, -1).Replace("\"enabled\": true", "\"enabled\": false", StringComparison.Ordinal);
        var map = CustomWorldMapLoader.Parse(json);
        Assert.False(map.Enabled);

        var disabledMapGenerator = new ChunkGenerator(map);
        var defaultGenerator = new ChunkGenerator();

        var actual = disabledMapGenerator.Generate(Seed, Version, -1, -1);
        var expected = defaultGenerator.Generate(Seed, Version, -1, -1);

        Assert.True(expected.Buildings.Count > 1);
        Assert.Equal(expected.Buildings.Select(b => b.BuildingId), actual.Buildings.Select(b => b.BuildingId));
        Assert.Equal(expected.Doors.Select(d => d.DoorId), actual.Doors.Select(d => d.DoorId));
        Assert.Equal(expected.Decor.Select(d => d.DecorId), actual.Decor.Select(d => d.DecorId));
        Assert.Equal(expected.Collisions.Select(c => c.ColliderId), actual.Collisions.Select(c => c.ColliderId));
    }

    private static void AssertInteriorTeacherCollisionFreeAndReachable(InteriorDescriptor interior, NpcDescriptor teacher)
    {
        Assert.True(WorldCollision.IsCircleFree(
            teacher.Position.X,
            teacher.Position.Y,
            WorldCollision.DefaultPlayerRadiusPx,
            interior.Collisions));

        var width = checked((int)interior.WidthTiles);
        var height = checked((int)interior.HeightTiles);
        var walkable = new bool[width, height];
        for (var x = 0; x < width; x++)
        {
            for (var y = 0; y < height; y++)
            {
                walkable[x, y] = WorldCollision.IsCircleFree(
                    x * WorldMath.TileSizePx + WorldMath.TileSizePx / 2f,
                    y * WorldMath.TileSizePx + WorldMath.TileSizePx / 2f,
                    WorldCollision.DefaultPlayerRadiusPx,
                    interior.Collisions);
            }
        }

        var spawnTile = (
            X: WorldMath.FloorToInt(interior.SpawnPoint.X / WorldMath.TileSizePx),
            Y: WorldMath.FloorToInt(interior.SpawnPoint.Y / WorldMath.TileSizePx));
        var teacherTile = (
            X: WorldMath.FloorToInt(teacher.Position.X / WorldMath.TileSizePx),
            Y: WorldMath.FloorToInt(teacher.Position.Y / WorldMath.TileSizePx));

        Assert.InRange(spawnTile.X, 0, width - 1);
        Assert.InRange(spawnTile.Y, 0, height - 1);
        Assert.InRange(teacherTile.X, 0, width - 1);
        Assert.InRange(teacherTile.Y, 0, height - 1);
        Assert.True(walkable[spawnTile.X, spawnTile.Y], "Interior spawn tile is blocked.");

        var reachable = ChunkInvariantValidator.Bfs(walkable, spawnTile);
        Assert.True(reachable[teacherTile.X, teacherTile.Y], $"Interior teacher {teacher.NpcId} is unreachable from spawn.");
    }

    private static string BuildCityChunkMapJson(int chunkX, int chunkY)
    {
        var (originX, originY) = WorldMath.ChunkOriginTile(chunkX, chunkY);
        var houseX = checked((int)originX + 10);
        var houseY = checked((int)originY + 20);
        var firX = checked((int)originX + 30);
        var firY = checked((int)originY + 30);
        var pathX = checked((int)originX + 15);
        var pathStartY = checked((int)originY + 30);

        return $$"""
            {
              "version": 1,
              "enabled": true,
              "chunks": {
                "{{chunkX}},{{chunkY}}": {
                  "buildings": [
                    { "template": "House", "variant": 4, "x": {{houseX}}, "y": {{houseY}}, "facing": "DOWN" }
                  ],
                  "decor": [
                    { "template": "FIR", "x": {{firX}}, "y": {{firY}} }
                  ],
                  "paths": [
                    { "x": {{pathX}}, "y": {{pathStartY}} },
                    { "x": {{pathX}}, "y": {{pathStartY + 1}} },
                    { "x": {{pathX}}, "y": {{pathStartY + 2}} }
                  ]
                }
              }
            }
            """;
    }
}
