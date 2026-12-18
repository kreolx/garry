using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Magic;

namespace Hogsmeade.Server.Modules.World;

public interface IChunkGenerator
{
    ChunkDescriptor Generate(long worldSeed, uint generatorVersion, int chunkX, int chunkY);
}

public sealed class ChunkGenerator : IChunkGenerator
{
    private const float WallThickness = 8f;

    public ChunkDescriptor Generate(long worldSeed, uint generatorVersion, int chunkX, int chunkY)
    {
        var chunkHash = WorldHash.Hash(worldSeed, generatorVersion, chunkX, chunkY);
        var stream = new DeterministicStream(chunkHash);
        var (originX, originY) = WorldMath.ChunkOriginTile(chunkX, chunkY);
        var originPxX = originX * WorldMath.TileSizePx;
        var originPxY = originY * WorldMath.TileSizePx;
        var isPlazaChunk = WorldTopology.IsVillageOriginChunk(chunkX, chunkY);
        var chunkKind = WorldTopology.GetChunkKind(chunkX, chunkY);
        var teachers = TeachersForChunk(chunkX, chunkY, chunkKind);

        var chunk = new ChunkDescriptor
        {
            WorldSeed = worldSeed,
            GeneratorVersion = generatorVersion,
            ChunkX = chunkX,
            ChunkY = chunkY,
            SizeTiles = WorldMath.ChunkSizeTiles,
            TileSizePx = WorldMath.TileSizePx,
            Biome = chunkKind switch
            {
                WorldChunkKind.Village => "village",
                WorldChunkKind.Forest => "forest",
                WorldChunkKind.CastleRuins => "castle",
                _ => teachers[0].Biome,
            },
        };

        AddRoads(chunk, originX, originY);

        if (chunkKind is WorldChunkKind.Forest or WorldChunkKind.CastleRuins)
        {
            var wildProtectedZones = new List<Aabb>();
            var wildNpcs = new List<NpcDescriptor>();
            if (chunkKind == WorldChunkKind.Forest)
            {
                PlaceForest(chunk, originX, originY, originPxX, originPxY, wildProtectedZones, wildNpcs, ref stream);
            }
            else
            {
                PlaceCastleRuins(chunk, originX, originY, originPxX, originPxY, wildProtectedZones, wildNpcs, ref stream);
            }

            PlaceWildBorderDecor(
                chunk,
                chunkX,
                chunkY,
                chunkKind,
                originX,
                originY,
                originPxX,
                originPxY,
                wildProtectedZones,
                wildNpcs,
                ref stream);

            foreach (var teacher in teachers)
            {
                PlaceSpellTeacher(chunk, originX, originY, teacher, wildNpcs);
            }
            foreach (var npc in wildNpcs)
            {
                chunk.Npcs.Add(npc);
            }
            return chunk;
        }

        var occupied = PickOccupiedQuadrants(isPlazaChunk, ref stream);
        var styles = PickBuildingStyles(isPlazaChunk, occupied, ref stream);
        var outdoorNpcs = new List<NpcDescriptor>();
        var protectedZones = new List<Aabb>();
        var plots = new List<PlotInfo>();

        for (var i = 0; i < occupied.Count; i++)
        {
            var plot = BuildPlot(chunk, originX, originY, occupied[i], styles[i], isPlazaChunk, protectedZones, ref stream);
            plots.Add(plot);
        }

        if (isPlazaChunk)
        {
            BuildCentralPlaza(chunk, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, ref stream);
        }

        PlaceStreetFurniture(chunk, originX, originY, originPxX, originPxY, plots, protectedZones, outdoorNpcs, ref stream);
        PlaceYardDecor(chunk, originX, originY, originPxX, originPxY, occupied, plots, isPlazaChunk, protectedZones, outdoorNpcs, ref stream);
        foreach (var teacher in teachers)
        {
            PlaceSpellTeacher(chunk, originX, originY, teacher, outdoorNpcs);
        }

        PlaceVillageBorderDecor(
            chunk,
            chunkX,
            chunkY,
            originX,
            originY,
            originPxX,
            originPxY,
            protectedZones,
            outdoorNpcs,
            ref stream);

        foreach (var npc in outdoorNpcs)
        {
            chunk.Npcs.Add(npc);
        }

        return chunk;
    }

    private static IReadOnlyList<TeacherDefinition> TeachersForChunk(int chunkX, int chunkY, WorldChunkKind kind) => kind switch
    {
        WorldChunkKind.Village => WorldTopology.IsVillageOriginChunk(chunkX, chunkY) ? MagicCatalog.Teachers : [],
        WorldChunkKind.Forest or WorldChunkKind.CastleRuins => [],
        _ => [MagicCatalog.TeacherForChunk(chunkX, chunkY)],
    };

    private static void PlaceForest(
        ChunkDescriptor chunk,
        long originX,
        long originY,
        long originPxX,
        long originPxY,
        List<Aabb> protectedZones,
        List<NpcDescriptor> outdoorNpcs,
        ref DeterministicStream stream)
    {
        for (var i = 0; i < 128; i++)
        {
            var template = i % 11 == 0 ? "snowdrift" : "fir";
            var (width, height) = template == "fir" ? (18f, 18f) : (24f, 16f);
            TryPlaceAtTile(
                chunk,
                template,
                stream.Range(2, 62),
                stream.Range(2, 62),
                width,
                height,
                originX,
                originY,
                originPxX,
                originPxY,
                protectedZones,
                outdoorNpcs);
        }
    }

    private static void PlaceCastleRuins(
        ChunkDescriptor chunk,
        long originX,
        long originY,
        long originPxX,
        long originPxY,
        List<Aabb> protectedZones,
        List<NpcDescriptor> outdoorNpcs,
        ref DeterministicStream stream)
    {
        (int X, int Y, string Template, float Width, float Height)[] ruins =
        [
            (14, 14, "castle_tower", 42f, 42f),
            (49, 14, "castle_tower", 42f, 42f),
            (14, 49, "castle_tower", 42f, 42f),
            (49, 49, "castle_tower", 42f, 42f),
            (25, 15, "castle_wall", 64f, 20f),
            (38, 15, "castle_wall", 64f, 20f),
            (25, 48, "castle_wall", 64f, 20f),
            (38, 48, "castle_wall", 64f, 20f),
            (15, 25, "castle_wall", 20f, 64f),
            (48, 25, "castle_wall", 20f, 64f),
            (15, 38, "castle_wall", 20f, 64f),
            (48, 38, "castle_wall", 20f, 64f),
        ];
        foreach (var ruin in ruins)
        {
            TryPlaceAtTile(chunk, ruin.Template, ruin.X, ruin.Y, ruin.Width, ruin.Height,
                originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs);
        }

        for (var i = 0; i < 48; i++)
        {
            var template = i % 6 == 0 ? "fir" : "rubble";
            var (width, height) = template == "fir" ? (18f, 18f) : (20f, 14f);
            TryPlaceAtTile(chunk, template, stream.Range(2, 62), stream.Range(2, 62), width, height,
                originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs);
        }
    }

    public static System.Numerics.Vector2 GetDistrictSpawnPoint(DistrictKey district)
    {
        var (originChunkX, originChunkY) = WorldMath.DistrictOriginChunk(district);
        var (originX, originY) = WorldMath.ChunkOriginTile(originChunkX, originChunkY);
        var (x, y) = WorldMath.TileCenterToWorld(originX + 26, originY + 32);
        return new System.Numerics.Vector2(x, y);
    }

    private static void AddRoads(ChunkDescriptor chunk, long originX, long originY)
    {
        chunk.Roads.Add(new RoadSegment
        {
            StartTile = new TileCoord { X = ToInt(originX), Y = ToInt(originY + WorldMath.RoadStartTile) },
            EndTile = new TileCoord { X = ToInt(originX + WorldMath.ChunkSizeTiles - 1), Y = ToInt(originY + WorldMath.RoadStartTile) },
            WidthTiles = WorldMath.RoadWidthTiles,
            Kind = RoadKind.Main,
        });
        chunk.Roads.Add(new RoadSegment
        {
            StartTile = new TileCoord { X = ToInt(originX + WorldMath.RoadStartTile), Y = ToInt(originY) },
            EndTile = new TileCoord { X = ToInt(originX + WorldMath.RoadStartTile), Y = ToInt(originY + WorldMath.ChunkSizeTiles - 1) },
            WidthTiles = WorldMath.RoadWidthTiles,
            Kind = RoadKind.Cross,
        });
    }

    private static List<int> PickOccupiedQuadrants(bool isPlazaChunk, ref DeterministicStream stream)
    {
        if (isPlazaChunk || stream.Chance(3, 5))
        {
            return [0, 1, 2, 3];
        }

        var vacant = stream.Range(0, 4);
        var result = new List<int>(3);
        for (var q = 0; q < 4; q++)
        {
            if (q != vacant)
            {
                result.Add(q);
            }
        }

        return result;
    }

    private static BuildingTemplate[] PickBuildingStyles(bool isPlazaChunk, List<int> occupied, ref DeterministicStream stream)
    {
        var styles = new BuildingTemplate[occupied.Count];
        var hasInn = false;
        for (var i = 0; i < occupied.Count; i++)
        {
            if (isPlazaChunk && occupied[i] == 0)
            {
                styles[i] = BuildingCatalog.PickInn(ref stream);
                hasInn = true;
                continue;
            }

            if (isPlazaChunk && occupied[i] == 1)
            {
                styles[i] = BuildingCatalog.PickShop(ref stream);
                continue;
            }

            var roll = stream.Range(0, 100);
            if (roll < 42)
            {
                styles[i] = BuildingCatalog.PickHouse(ref stream);
            }
            else if (roll < 76)
            {
                styles[i] = BuildingCatalog.PickInn(ref stream);
                hasInn = true;
            }
            else
            {
                styles[i] = BuildingCatalog.PickShop(ref stream);
            }
        }

        if (!hasInn)
        {
            var replaceIndex = 0;
            for (var i = 0; i < styles.Length; i++)
            {
                if (styles[i].Style == BuildingStyle.House)
                {
                    replaceIndex = i;
                    break;
                }
            }

            styles[replaceIndex] = BuildingCatalog.PickInn(ref stream);
        }

        return styles;
    }

    private static PlotInfo BuildPlot(
        ChunkDescriptor chunk,
        long originX,
        long originY,
        int quadrant,
        BuildingTemplate template,
        bool isPlazaChunk,
        List<Aabb> protectedZones,
        ref DeterministicStream stream)
    {
        var near = isPlazaChunk ? 24 : 27;
        var far = isPlazaChunk ? 39 : 36;
        const int low = 3;
        const int high = 60;

        int minX, maxX, minY, maxY;
        Direction facingA, facingB;
        switch (quadrant)
        {
            case 0:
                (minX, maxX, minY, maxY) = (low, near, low, near);
                (facingA, facingB) = (Direction.Down, Direction.Right);
                break;
            case 1:
                (minX, maxX, minY, maxY) = (far, high, low, near);
                (facingA, facingB) = (Direction.Down, Direction.Left);
                break;
            case 2:
                (minX, maxX, minY, maxY) = (low, near, far, high);
                (facingA, facingB) = (Direction.Up, Direction.Right);
                break;
            default:
                (minX, maxX, minY, maxY) = (far, high, far, high);
                (facingA, facingB) = (Direction.Up, Direction.Left);
                break;
        }

        var w = template.WidthTiles;
        var h = template.HeightTiles;
        var facing = stream.Chance(1, 2) ? facingA : facingB;

        int fx, fy;
        switch (facing)
        {
            case Direction.Down:
                fy = maxY - h + 1;
                fx = stream.Range(minX, maxX - w + 2);
                break;
            case Direction.Up:
                fy = minY;
                fx = stream.Range(minX, maxX - w + 2);
                break;
            case Direction.Right:
                fx = maxX - w + 1;
                fy = stream.Range(minY, maxY - h + 2);
                break;
            default:
                fx = minX;
                fy = stream.Range(minY, maxY - h + 2);
                break;
        }

        var anchorX = originX + minX;
        var anchorY = originY + minY;
        var buildingId = $"bld_{anchorX}_{anchorY}";
        var doorId = $"door_{anchorX}_{anchorY}";
        var interiorId = $"int_{anchorX}_{anchorY}";
        var name = BuildingCatalog.PickName(template, ref stream);

        var footprint = new Aabb(
            (originX + fx) * 32f,
            (originY + fy) * 32f,
            w * 32f,
            h * 32f);

        var (doorLocalX, doorLocalY, doorPos, approachLocalX, approachLocalY) = facing switch
        {
            Direction.Down => (
                fx + w / 2, fy + h - 1,
                new Vec2 { X = (originX + fx + w / 2) * 32f + 16f, Y = (originY + fy + h) * 32f },
                fx + w / 2, fy + h),
            Direction.Up => (
                fx + w / 2, fy,
                new Vec2 { X = (originX + fx + w / 2) * 32f + 16f, Y = (originY + fy) * 32f },
                fx + w / 2, fy - 1),
            Direction.Right => (
                fx + w - 1, fy + h / 2,
                new Vec2 { X = (originX + fx + w) * 32f, Y = (originY + fy + h / 2) * 32f + 16f },
                fx + w, fy + h / 2),
            _ => (
                fx, fy + h / 2,
                new Vec2 { X = (originX + fx) * 32f, Y = (originY + fy + h / 2) * 32f + 16f },
                fx - 1, fy + h / 2),
        };

        chunk.Buildings.Add(new BuildingDescriptor
        {
            BuildingId = buildingId,
            DisplayName = name,
            Style = template.Style,
            Footprint = footprint.ToRect(),
            DoorIds = { doorId },
            TemplateVariant = template.Variant,
        });

        chunk.Doors.Add(new DoorDescriptor
        {
            DoorId = doorId,
            BuildingId = buildingId,
            Position = doorPos,
            ApproachTile = new TileCoord { X = ToInt(originX + approachLocalX), Y = ToInt(originY + approachLocalY) },
            TargetInteriorId = interiorId,
            Facing = facing,
        });

        AddBuildingWalls(chunk, buildingId, footprint, doorLocalX - fx, doorLocalY - fy, facing);

        var (returnX, returnY) = WorldMath.TileCenterToWorld(originX + approachLocalX, originY + approachLocalY);
        var interior = InteriorBuilder.Build(
            template,
            buildingId,
            doorId,
            interiorId,
            new System.Numerics.Vector2(returnX, returnY),
            ref stream);
        chunk.Interiors.Add(interior);

        protectedZones.Add(footprint.Inflate(4f));
        var doorTile = Aabb.FromTile(originX + doorLocalX, originY + doorLocalY).Inflate(4f);
        var approachTile = Aabb.FromTile(originX + approachLocalX, originY + approachLocalY).Inflate(4f);
        protectedZones.Add(doorTile);
        protectedZones.Add(approachTile);

        var corridor = facing switch
        {
            Direction.Down => new Aabb((originX + approachLocalX) * 32f, (originY + approachLocalY) * 32f, 32f,
                (WorldMath.RoadStartTile - approachLocalY) * 32f),
            Direction.Up => new Aabb((originX + approachLocalX) * 32f, (originY + WorldMath.RoadEndTileExclusive) * 32f, 32f,
                (approachLocalY - WorldMath.RoadEndTileExclusive) * 32f),
            Direction.Right => new Aabb((originX + approachLocalX) * 32f, (originY + approachLocalY) * 32f,
                (WorldMath.RoadStartTile - approachLocalX) * 32f, 32f),
            _ => new Aabb((originX + WorldMath.RoadEndTileExclusive) * 32f, (originY + approachLocalY) * 32f,
                (approachLocalX - WorldMath.RoadEndTileExclusive) * 32f, 32f),
        };
        if (corridor.Width > 0f && corridor.Height > 0f)
        {
            protectedZones.Add(corridor);
        }

        return new PlotInfo(quadrant, minX, maxX, minY, maxY, fx, fy, w, h, facing, approachLocalX, approachLocalY, template.Style);
    }

    private static void AddBuildingWalls(ChunkDescriptor chunk, string buildingId, Aabb fp, int doorRelX, int doorRelY, Direction facing)
    {
        var t = WallThickness;
        var right = fp.Right;
        var bottom = fp.Bottom;

        if (facing == Direction.Up)
        {
            AddWall(chunk, $"{buildingId}_wall_n1", fp.X, fp.Y, doorRelX * 32f, t);
            AddWall(chunk, $"{buildingId}_wall_n2", fp.X + (doorRelX + 1) * 32f, fp.Y, fp.Width - (doorRelX + 1) * 32f, t);
        }
        else
        {
            AddWall(chunk, $"{buildingId}_wall_n", fp.X, fp.Y, fp.Width, t);
        }

        if (facing == Direction.Down)
        {
            AddWall(chunk, $"{buildingId}_wall_s1", fp.X, bottom - t, doorRelX * 32f, t);
            AddWall(chunk, $"{buildingId}_wall_s2", fp.X + (doorRelX + 1) * 32f, bottom - t, fp.Width - (doorRelX + 1) * 32f, t);
        }
        else
        {
            AddWall(chunk, $"{buildingId}_wall_s", fp.X, bottom - t, fp.Width, t);
        }

        var sideTop = fp.Y + t;
        var sideHeight = fp.Height - t * 2f;

        if (facing == Direction.Left)
        {
            AddWall(chunk, $"{buildingId}_wall_w1", fp.X, sideTop, t, doorRelY * 32f - t);
            AddWall(chunk, $"{buildingId}_wall_w2", fp.X, sideTop + (doorRelY + 1) * 32f - t, t, sideHeight - (doorRelY + 1) * 32f + t);
        }
        else
        {
            AddWall(chunk, $"{buildingId}_wall_w", fp.X, sideTop, t, sideHeight);
        }

        if (facing == Direction.Right)
        {
            AddWall(chunk, $"{buildingId}_wall_e1", right - t, sideTop, t, doorRelY * 32f - t);
            AddWall(chunk, $"{buildingId}_wall_e2", right - t, sideTop + (doorRelY + 1) * 32f - t, t, sideHeight - (doorRelY + 1) * 32f + t);
        }
        else
        {
            AddWall(chunk, $"{buildingId}_wall_e", right - t, sideTop, t, sideHeight);
        }
    }

    private static void BuildCentralPlaza(
        ChunkDescriptor chunk,
        long originX,
        long originY,
        long originPxX,
        long originPxY,
        List<Aabb> protectedZones,
        List<NpcDescriptor> outdoorNpcs,
        ref DeterministicStream stream)
    {
        var treeCenterX = originPxX + 32 * 32f + 16f;
        var treeCenterY = originPxY + 32 * 32f + 16f;
        var treeBox = new Aabb(treeCenterX - 11f, treeCenterY - 11f, 22f, 22f);
        if (!protectedZones.Any(z => z.Intersects(treeBox)))
        {
            AddDecor(chunk, "fir", treeCenterX, treeCenterY, treeBox, originX, originY, 32, 32, "plaza");
            protectedZones.Add(treeBox.Inflate(4f));
        }

        (int X, int Y, Direction Facing)[] benches =
        [
            (28, 27, Direction.Down),
            (35, 27, Direction.Down),
            (28, 36, Direction.Up),
            (35, 36, Direction.Up),
        ];
        foreach (var (bx, by, _) in benches)
        {
            TryPlaceAtTile(chunk, "bench", bx, by, 28f, 14f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs);
        }

        (int X, int Y)[] lamps = [(26, 26), (37, 26), (26, 37), (37, 37)];
        foreach (var (lx, ly) in lamps)
        {
            TryPlaceAtTile(chunk, "lamp", lx, ly, 10f, 10f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs);
        }

        TryPlaceAtTile(chunk, "snowman", 26, 33, 18f, 16f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs);
        TryPlaceAtTile(chunk, "snowdrift", 37, 30, 24f, 16f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs);

        var villagerName = BuildingCatalog.PickHouseholder(ref stream);
        var (vx, vy) = WorldMath.TileCenterToWorld(originX + 26, originY + 29);
        outdoorNpcs.Add(new NpcDescriptor
        {
            NpcId = $"npc_{originX + 26}_{originY + 29}_plaza",
            DisplayName = villagerName,
            Role = "villager",
            Position = new Vec2 { X = vx, Y = vy },
            Facing = Direction.Right,
            DialogueId = $"dlg_{originX + 26}_{originY + 29}_plaza",
        });
    }

    private static void PlaceStreetFurniture(
        ChunkDescriptor chunk,
        long originX,
        long originY,
        long originPxX,
        long originPxY,
        List<PlotInfo> plots,
        List<Aabb> protectedZones,
        List<NpcDescriptor> outdoorNpcs,
        ref DeterministicStream stream)
    {
        foreach (var plot in plots)
        {
            if (plot.Style is BuildingStyle.Inn or BuildingStyle.Shop)
            {
                var (sx, sy) = plot.Facing switch
                {
                    Direction.Down or Direction.Up => (plot.ApproachLocalX + 1, plot.ApproachLocalY),
                    _ => (plot.ApproachLocalX, plot.ApproachLocalY + 1),
                };
                TryPlaceAtTile(chunk, "sign", sx, sy, 10f, 10f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs);
            }
        }

        (int X, int Y)[] lampSpots = [(28, 14), (35, 50), (14, 35), (50, 28)];
        foreach (var (lx, ly) in lampSpots)
        {
            var jitter = stream.Range(-3, 4);
            var x = lx == 28 || lx == 35 ? lx : Math.Clamp(lx + jitter, 2, 61);
            var y = ly == 28 || ly == 35 ? ly : Math.Clamp(ly + jitter, 2, 61);
            TryPlaceAtTile(chunk, "lamp", x, y, 10f, 10f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs);
        }

        if (!WorldTopology.IsVillageOriginChunk(chunk.ChunkX, chunk.ChunkY))
        {
            TryPlaceAtTile(chunk, "bench", 28, 22, 28f, 14f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs);
            TryPlaceAtTile(chunk, "bench", 41, 28, 14f, 28f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs);
        }
    }

    private static void PlaceYardDecor(
        ChunkDescriptor chunk,
        long originX,
        long originY,
        long originPxX,
        long originPxY,
        List<int> occupied,
        List<PlotInfo> plots,
        bool isPlazaChunk,
        List<Aabb> protectedZones,
        List<NpcDescriptor> outdoorNpcs,
        ref DeterministicStream stream)
    {
        string[] yardTemplates = ["fir", "snowdrift", "snowman", "cart", "fir", "snowdrift"];

        for (var q = 0; q < 4; q++)
        {
            var isPark = !occupied.Contains(q);
            var near = isPlazaChunk ? 24 : 27;
            var far = isPlazaChunk ? 39 : 36;
            var (minX, maxX, minY, maxY) = q switch
            {
                0 => (2, near, 2, near),
                1 => (far, 61, 2, near),
                2 => (2, near, far, 61),
                _ => (far, 61, far, 61),
            };

            var attempts = isPark ? 16 : 8;
            for (var i = 0; i < attempts; i++)
            {
                var tx = stream.Range(minX, maxX + 1);
                var ty = stream.Range(minY, maxY + 1);
                var template = isPark && i % 5 == 4
                    ? "bench"
                    : yardTemplates[stream.Range(0, yardTemplates.Length)];

                var (w, h) = template switch
                {
                    "fir" => (18f, 18f),
                    "cart" => (26f, 18f),
                    "snowman" => (18f, 16f),
                    "bench" => (26f, 14f),
                    _ => (24f, 16f),
                };

                TryPlaceAtTile(chunk, template, tx, ty, w, h, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs);
            }
        }
    }

    private static void PlaceVillageBorderDecor(
        ChunkDescriptor chunk,
        int chunkX,
        int chunkY,
        long originX,
        long originY,
        long originPxX,
        long originPxY,
        List<Aabb> protectedZones,
        List<NpcDescriptor> outdoorNpcs,
        ref DeterministicStream stream)
    {
        foreach (var side in BorderSides)
        {
            var (dx, dy) = BorderSideOffset(side);
            var neighborKind = WorldTopology.GetChunkKind(chunkX + dx, chunkY + dy);
            if (neighborKind is not (WorldChunkKind.Forest or WorldChunkKind.CastleRuins))
            {
                continue;
            }

            const int attempts = 30;
            for (var i = 0; i < attempts; i++)
            {
                var along = StratifiedAlong(i, attempts, ref stream);
                var depth = stream.Range(2, 8);
                var roll = stream.Range(0, 100);
                string template;
                if (neighborKind == WorldChunkKind.Forest)
                {
                    template = roll < 60 ? "fir" : roll < 85 ? "snowdrift" : "rubble";
                }
                else
                {
                    template = roll < 55 ? "rubble" : roll < 80 ? "fir" : "snowdrift";
                }

                var (width, height) = template switch
                {
                    "fir" => (18f, 18f),
                    "rubble" => (20f, 14f),
                    _ => (24f, 16f),
                };
                var (tx, ty) = BorderTile(side, along, depth);
                TryPlaceAtTile(chunk, template, tx, ty, width, height,
                    originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs);
            }
        }
    }

    private static void PlaceWildBorderDecor(
        ChunkDescriptor chunk,
        int chunkX,
        int chunkY,
        WorldChunkKind chunkKind,
        long originX,
        long originY,
        long originPxX,
        long originPxY,
        List<Aabb> protectedZones,
        List<NpcDescriptor> outdoorNpcs,
        ref DeterministicStream stream)
    {
        foreach (var side in BorderSides)
        {
            var (dx, dy) = BorderSideOffset(side);
            if (WorldTopology.GetChunkKind(chunkX + dx, chunkY + dy) != WorldChunkKind.Village)
            {
                continue;
            }

            const int attempts = 80;
            for (var i = 0; i < attempts; i++)
            {
                var along = StratifiedAlong(i, attempts, ref stream);
                var depth = stream.Range(2, 11);
                var roll = stream.Range(0, 100);
                string template;
                float width;
                float height;
                if (chunkKind == WorldChunkKind.Forest)
                {
                    if (roll < 70)
                    {
                        template = "fir";
                        (width, height) = (18f, 18f);
                    }
                    else if (roll < 88)
                    {
                        template = "snowdrift";
                        (width, height) = (24f, 16f);
                    }
                    else
                    {
                        template = "rubble";
                        (width, height) = (20f, 14f);
                    }
                }
                else if (roll < 30)
                {
                    template = "rubble";
                    (width, height) = (20f, 14f);
                }
                else if (roll < 48)
                {
                    template = "fir";
                    (width, height) = (18f, 18f);
                }
                else if (roll < 62)
                {
                    template = "castle_tower";
                    (width, height) = (42f, 42f);
                }
                else
                {
                    template = "castle_wall";
                    (width, height) = side is BorderSide.North or BorderSide.South ? (64f, 20f) : (20f, 64f);
                }

                var (tx, ty) = BorderTile(side, along, depth);
                TryPlaceAtTile(chunk, template, tx, ty, width, height,
                    originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs);
            }
        }
    }

    private static readonly BorderSide[] BorderSides =
    [
        BorderSide.North,
        BorderSide.South,
        BorderSide.West,
        BorderSide.East,
    ];

    private enum BorderSide
    {
        North,
        South,
        West,
        East,
    }

    private static (int Dx, int Dy) BorderSideOffset(BorderSide side) => side switch
    {
        BorderSide.North => (0, -1),
        BorderSide.South => (0, 1),
        BorderSide.West => (-1, 0),
        _ => (1, 0),
    };

    private static (int X, int Y) BorderTile(BorderSide side, int along, int depth) => side switch
    {
        BorderSide.North => (along, depth),
        BorderSide.South => (along, WorldMath.ChunkSizeTiles - 1 - depth),
        BorderSide.West => (depth, along),
        _ => (WorldMath.ChunkSizeTiles - 1 - depth, along),
    };

    private static int StratifiedAlong(int index, int attempts, ref DeterministicStream stream)
    {
        const int firstTile = 2;
        const int lastTile = WorldMath.ChunkSizeTiles - 3;
        var span = lastTile - firstTile;
        var baseTile = firstTile + (int)((long)index * span / attempts);
        return Math.Clamp(baseTile + stream.Range(-2, 3), firstTile, lastTile);
    }

    private static void PlaceSpellTeacher(
        ChunkDescriptor chunk,
        long originX,
        long originY,
        TeacherDefinition teacher,
        List<NpcDescriptor> outdoorNpcs)
    {
        (int X, int Y)[] preferred = [(28, 28), (35, 28), (28, 35), (35, 35), (24, 28), (39, 35)];
        var fallback = Enumerable.Range(4, 56)
            .Where(value => value % 2 == 0)
            .SelectMany(x => Enumerable.Range(4, 56).Where(value => value % 2 == 0).Select(y => (X: x, Y: y)));
        foreach (var candidate in preferred.Concat(fallback))
        {
            var (x, y) = WorldMath.TileCenterToWorld(originX + candidate.X, originY + candidate.Y);
            var position = new System.Numerics.Vector2(x, y);
            if (!WorldCollision.IsCircleFree(position, 12f, chunk.Collisions)
                || outdoorNpcs.Any(npc => System.Numerics.Vector2.Distance(position, new System.Numerics.Vector2(npc.Position.X, npc.Position.Y)) < 48f))
            {
                continue;
            }

            outdoorNpcs.Add(new NpcDescriptor
            {
                NpcId = $"npc_teacher_{teacher.TeacherId}_{chunk.ChunkX}_{chunk.ChunkY}",
                DisplayName = teacher.Name,
                Role = "spell_teacher",
                Position = new Vec2 { X = x, Y = y },
                Facing = Direction.Down,
                DialogueId = teacher.TeacherId,
            });
            return;
        }
    }

    private static bool TryPlaceAtTile(
        ChunkDescriptor chunk,
        string templateId,
        int localX,
        int localY,
        float colliderWidth,
        float colliderHeight,
        long originX,
        long originY,
        long originPxX,
        long originPxY,
        List<Aabb> protectedZones,
        List<NpcDescriptor> outdoorNpcs)
    {
        if (!WorldMath.IsInsideChunkLocal(localX, localY))
        {
            return false;
        }

        var (cx, cy) = WorldMath.TileCenterToWorld(originX + localX, originY + localY);
        var box = new Aabb(cx - colliderWidth / 2f, cy - colliderHeight / 2f, colliderWidth, colliderHeight);
        if (!CanPlace(chunk, box, protectedZones, outdoorNpcs, originPxX, originPxY))
        {
            return false;
        }

        AddDecor(chunk, templateId, cx, cy, box, originX, originY, localX, localY, null);
        protectedZones.Add(box.Inflate(4f));
        return true;
    }

    private static bool CanPlace(
        ChunkDescriptor chunk,
        Aabb box,
        List<Aabb> protectedZones,
        List<NpcDescriptor> outdoorNpcs,
        long originPxX,
        long originPxY)
    {
        var chunkInner = new Aabb(originPxX + 32f, originPxY + 32f, WorldMath.ChunkSizePx - 64f, WorldMath.ChunkSizePx - 64f);
        if (box.Left < chunkInner.Left || box.Top < chunkInner.Top || box.Right > chunkInner.Right || box.Bottom > chunkInner.Bottom)
        {
            return false;
        }

        var horizontalRoad = new Aabb(originPxX, originPxY + WorldMath.RoadStartTile * 32f, WorldMath.ChunkSizePx, WorldMath.RoadWidthTiles * 32f);
        var verticalRoad = new Aabb(originPxX + WorldMath.RoadStartTile * 32f, originPxY, WorldMath.RoadWidthTiles * 32f, WorldMath.ChunkSizePx);
        if (box.Intersects(horizontalRoad) || box.Intersects(verticalRoad))
        {
            return false;
        }

        foreach (var zone in protectedZones)
        {
            if (box.Intersects(zone))
            {
                return false;
            }
        }

        foreach (var npc in outdoorNpcs)
        {
            if (box.Inflate(12f).Contains(npc.Position.X, npc.Position.Y))
            {
                return false;
            }
        }

        return true;
    }

    private static void AddDecor(
        ChunkDescriptor chunk,
        string templateId,
        float cx,
        float cy,
        Aabb box,
        long originX,
        long originY,
        int localX,
        int localY,
        string? suffix)
    {
        var id = suffix is null
            ? $"dec_{originX + localX}_{originY + localY}_{chunk.Decor.Count}"
            : $"dec_{originX + localX}_{originY + localY}_{suffix}";

        var collision = new CollisionRect { ColliderId = $"{id}_col", Bounds = box.ToRect() };
        chunk.Decor.Add(new DecorInstance
        {
            DecorId = id,
            TemplateId = templateId,
            Position = new Vec2 { X = cx, Y = cy },
            FlipX = WorldHash.Chance(
                WorldHash.Hash(chunk.WorldSeed, chunk.GeneratorVersion, chunk.ChunkX * 64 + localX, chunk.ChunkY * 64 + localY, (ulong)chunk.Decor.Count),
                1,
                2),
            Collision = collision.Clone(),
        });
        chunk.Collisions.Add(collision);
    }

    private static void AddWall(ChunkDescriptor chunk, string id, float x, float y, float width, float height)
    {
        if (width <= 0f || height <= 0f)
        {
            return;
        }

        chunk.Collisions.Add(new CollisionRect
        {
            ColliderId = id,
            Bounds = new Rect { X = x, Y = y, Width = width, Height = height },
        });
    }

    private static int ToInt(long value) => unchecked((int)value);

    private sealed record PlotInfo(
        int Quadrant,
        int MinX,
        int MaxX,
        int MinY,
        int MaxY,
        int FootprintX,
        int FootprintY,
        int Width,
        int Height,
        Direction Facing,
        int ApproachLocalX,
        int ApproachLocalY,
        BuildingStyle Style);
}
