using System.Numerics;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Magic;
using Microsoft.Extensions.Logging;

namespace Hogsmeade.Server.Modules.World;

public interface IChunkGenerator
{
    ChunkDescriptor Generate(long worldSeed, uint generatorVersion, int chunkX, int chunkY);
}

public sealed class ChunkGenerator : IChunkGenerator
{
    private const float WallThickness = 8f;
    private const int BaseChunkSizeTiles = 64;
    private const int CityHorizontalRowLength = 57;
    private const int CityHorizontalMinBuildingSum = 48;
    private const int CityHorizontalMaxBuildingSum = 54;
    private const int MaxVerticalStripOverlapWidth = 18;

    private static int Scale => WorldMath.ChunkSizeTiles / BaseChunkSizeTiles;

    private static int S(int baseTile) => baseTile * Scale;

    private static readonly int[] CityHouseVariants =
    [
        0, 1, 2, 3, 4, 5, 6, 7,
        0, 1, 2, 3, 4, 5, 6, 7,
        0, 1,
    ];

    private static readonly int[] CityShopVariants =
    [
        0, 1, 2, 3,
        0, 1, 2, 3,
    ];

    private static readonly int[] CityInnVariants =
    [
        0, 1, 2, 3,
        0, 1,
    ];

    private readonly CustomWorldMap? _customWorldMap;
    private readonly ILogger<ChunkGenerator>? _logger;

    public ChunkGenerator(CustomWorldMap? customWorldMap = null, ILogger<ChunkGenerator>? logger = null)
    {
        _customWorldMap = customWorldMap;
        _logger = logger;
    }

    private static readonly (int Dx, int Dy)[] DecorOffsets =
    [
        (0, 0),
        (1, 0), (-1, 0), (0, 1), (0, -1),
        (1, 1), (-1, 1), (1, -1), (-1, -1),
        (2, 0), (-2, 0), (0, 2), (0, -2),
        (2, 2), (-2, 2), (2, -2), (-2, -2),
        (3, 0), (-3, 0), (0, 3), (0, -3),
        (3, 3), (-3, 3), (3, -3), (-3, -3),
        (4, 0), (-4, 0), (0, 4), (0, -4),
        (4, 4), (-4, 4), (4, -4), (-4, -4),
        (6, 0), (-6, 0), (0, 6), (0, -6),
        (6, 6), (-6, 6), (6, -6), (-6, -6),
    ];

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

        if (_customWorldMap?.TryGetChunk(chunkX, chunkY, out var customChunk) == true
            && WorldTopology.IsPlayableChunk(chunkX, chunkY))
        {
            GenerateCustomChunk(
                chunk,
                customChunk,
                chunkX,
                chunkY,
                originX,
                originY,
                originPxX,
                originPxY,
                teachers,
                ref stream);
            return chunk;
        }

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

        var outdoorNpcs = new List<NpcDescriptor>();
        var protectedZones = new List<Aabb>();

        if (chunkKind == WorldChunkKind.Village)
        {
            if (isPlazaChunk)
            {
                GenerateHubCity(
                    chunk,
                    originX,
                    originY,
                    originPxX,
                    originPxY,
                    protectedZones,
                    outdoorNpcs,
                    ref stream);
            }
            else
            {
                GenerateCityChunk(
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
            }
        }
        else
        {
            // Legacy OutOfBounds generation keeps the original sparse village layout.
            BuildLegacyVillageContent(
                chunk,
                false,
                originX,
                originY,
                originPxX,
                originPxY,
                protectedZones,
                outdoorNpcs,
                ref stream);
        }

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

    private void GenerateCustomChunk(
        ChunkDescriptor chunk,
        CustomChunk customChunk,
        int chunkX,
        int chunkY,
        long originX,
        long originY,
        long originPxX,
        long originPxY,
        IReadOnlyList<TeacherDefinition> teachers,
        ref DeterministicStream stream)
    {
        var protectedZones = new List<Aabb>();
        var outdoorNpcs = new List<NpcDescriptor>();

        foreach (var building in customChunk.Buildings)
        {
            if (!TryResolveCustomBuilding(building, chunkX, chunkY, out var template, out var facing))
            {
                continue;
            }

            var dx = (long)building.X - originX;
            var dy = (long)building.Y - originY;
            var w = template.WidthTiles;
            var h = template.HeightTiles;
            if (dx < 0 || dy < 0 || dx + w > WorldMath.ChunkSizeTiles || dy + h > WorldMath.ChunkSizeTiles)
            {
                _logger?.LogWarning(
                    "Skipping custom building '{Template}' at ({X},{Y}) in chunk ({ChunkX},{ChunkY}): footprint is outside the chunk.",
                    building.Template,
                    building.X,
                    building.Y,
                    chunkX,
                    chunkY);
                continue;
            }

            var fx = checked((int)dx);
            var fy = checked((int)dy);
            var touchesRoad = false;
            for (var ty = fy; ty < fy + h && !touchesRoad; ty++)
            {
                for (var tx = fx; tx < fx + w; tx++)
                {
                    if (WorldMath.IsRoadLocalTile(tx, ty))
                    {
                        touchesRoad = true;
                        break;
                    }
                }
            }

            if (touchesRoad)
            {
                _logger?.LogWarning(
                    "Skipping custom building '{Template}' at ({X},{Y}) in chunk ({ChunkX},{ChunkY}): footprint overlaps a road.",
                    building.Template,
                    building.X,
                    building.Y,
                    chunkX,
                    chunkY);
                continue;
            }

            var footprint = new Aabb(
                (originX + fx) * WorldMath.TileSizePx,
                (originY + fy) * WorldMath.TileSizePx,
                w * WorldMath.TileSizePx,
                h * WorldMath.TileSizePx);
            if (protectedZones.Any(zone => footprint.Intersects(zone)))
            {
                _logger?.LogWarning(
                    "Skipping custom building '{Template}' at ({X},{Y}) in chunk ({ChunkX},{ChunkY}): footprint overlaps existing content.",
                    building.Template,
                    building.X,
                    building.Y,
                    chunkX,
                    chunkY);
                continue;
            }

            var (approachLocalX, approachLocalY) = facing switch
            {
                Direction.Down => (fx + w / 2, fy + h),
                Direction.Up => (fx + w / 2, fy - 1),
                Direction.Right => (fx + w, fy + h / 2),
                _ => (fx - 1, fy + h / 2),
            };
            if (!WorldMath.IsInsideChunkLocal(approachLocalX, approachLocalY)
                || WorldMath.IsRoadLocalTile(approachLocalX, approachLocalY))
            {
                _logger?.LogWarning(
                    "Skipping custom building '{Template}' at ({X},{Y}) in chunk ({ChunkX},{ChunkY}): approach tile is outside the chunk or on a road.",
                    building.Template,
                    building.X,
                    building.Y,
                    chunkX,
                    chunkY);
                continue;
            }

            var approachBox = Aabb.FromTile(originX + approachLocalX, originY + approachLocalY);
            if (protectedZones.Any(zone => approachBox.Intersects(zone)))
            {
                _logger?.LogWarning(
                    "Skipping custom building '{Template}' at ({X},{Y}) in chunk ({ChunkX},{ChunkY}): approach tile overlaps existing content.",
                    building.Template,
                    building.X,
                    building.Y,
                    chunkX,
                    chunkY);
                continue;
            }

            var interior = PlaceBuildingAt(
                chunk,
                originX,
                originY,
                template,
                fx,
                fy,
                facing,
                protectedZones,
                ref stream,
                includeRoadCorridor: false,
                forcedName: building.Name);
            PlaceCustomInteriorNpcs(interior, building.Npcs, chunk, _logger);
        }

        var pathTiles = new HashSet<(int X, int Y)>();
        foreach (var path in customChunk.Paths)
        {
            if (!TryGetCustomLocalTile(path.X, path.Y, originX, originY, out var lx, out var ly)
                || WorldMath.IsRoadLocalTile(lx, ly))
            {
                continue;
            }

            if (!pathTiles.Add((path.X, path.Y)))
            {
                continue;
            }

            var (cx, cy) = WorldMath.TileCenterToWorld(path.X, path.Y);
            chunk.Decor.Add(new DecorInstance
            {
                DecorId = $"path_{path.X}_{path.Y}_{chunk.Decor.Count}",
                TemplateId = "path",
                Position = new Vec2 { X = cx, Y = cy },
                FlipX = false,
                Collision = null,
            });
        }

        foreach (var decor in customChunk.Decor)
        {
            var templateId = decor.Template?.Trim().ToLowerInvariant() ?? string.Empty;
            if (!DecorCatalog.TryGetSize(templateId, out var width, out var height))
            {
                _logger?.LogWarning(
                    "Skipping custom decor '{Template}' at ({X},{Y}) in chunk ({ChunkX},{ChunkY}): unknown decor template.",
                    decor.Template,
                    decor.X,
                    decor.Y,
                    chunkX,
                    chunkY);
                continue;
            }

            if (!TryGetCustomLocalTile(decor.X, decor.Y, originX, originY, out var lx, out var ly))
            {
                _logger?.LogWarning(
                    "Skipping custom decor '{Template}' at ({X},{Y}) in chunk ({ChunkX},{ChunkY}): tile is outside the chunk.",
                    decor.Template,
                    decor.X,
                    decor.Y,
                    chunkX,
                    chunkY);
                continue;
            }

            if (!TryPlaceAtTile(
                    chunk,
                    templateId,
                    lx,
                    ly,
                    width,
                    height,
                    originX,
                    originY,
                    originPxX,
                    originPxY,
                    protectedZones,
                    outdoorNpcs))
            {
                _logger?.LogWarning(
                    "Skipping custom decor '{Template}' at ({X},{Y}) in chunk ({ChunkX},{ChunkY}): placement rejected.",
                    decor.Template,
                    decor.X,
                    decor.Y,
                    chunkX,
                    chunkY);
            }
        }

        foreach (var customNpc in customChunk.Npcs)
        {
            var role = string.IsNullOrWhiteSpace(customNpc.Role)
                ? "villager"
                : customNpc.Role.Trim().ToLowerInvariant();
            var displayName = string.IsNullOrWhiteSpace(customNpc.Name)
                ? "Житель"
                : customNpc.Name.Trim();
            var facing = ParseCustomNpcFacing(customNpc.Facing);

            if (!TryGetCustomLocalTile(customNpc.X, customNpc.Y, originX, originY, out _, out _))
            {
                _logger?.LogWarning(
                    "Skipping custom NPC '{Name}' at ({X},{Y}) in chunk ({ChunkX},{ChunkY}): tile is outside the chunk.",
                    displayName,
                    customNpc.X,
                    customNpc.Y,
                    chunkX,
                    chunkY);
                continue;
            }

            var (npcX, npcY) = WorldMath.TileCenterToWorld(customNpc.X, customNpc.Y);
            var npcPosition = new Vector2(npcX, npcY);
            if (!WorldCollision.IsCircleFree(npcPosition, WorldCollision.DefaultPlayerRadiusPx, chunk.Collisions))
            {
                _logger?.LogWarning(
                    "Skipping custom NPC '{Name}' at ({X},{Y}) in chunk ({ChunkX},{ChunkY}): position is blocked.",
                    displayName,
                    customNpc.X,
                    customNpc.Y,
                    chunkX,
                    chunkY);
                continue;
            }

            var tooClose = false;
            foreach (var existing in outdoorNpcs)
            {
                var dx = existing.Position.X - npcX;
                var dy = existing.Position.Y - npcY;
                if (dx * dx + dy * dy < 32f * 32f)
                {
                    tooClose = true;
                    break;
                }
            }

            if (tooClose)
            {
                _logger?.LogWarning(
                    "Skipping custom NPC '{Name}' at ({X},{Y}) in chunk ({ChunkX},{ChunkY}): another NPC is too close.",
                    displayName,
                    customNpc.X,
                    customNpc.Y,
                    chunkX,
                    chunkY);
                continue;
            }

            if (role == "spell_teacher" && string.IsNullOrWhiteSpace(customNpc.DialogueId))
            {
                _logger?.LogWarning(
                    "Skipping custom NPC '{Name}' at ({X},{Y}) in chunk ({ChunkX},{ChunkY}): spell_teacher requires a dialogueId.",
                    displayName,
                    customNpc.X,
                    customNpc.Y,
                    chunkX,
                    chunkY);
                continue;
            }

            var npcIndex = outdoorNpcs.Count;
            var dialogueId = string.IsNullOrWhiteSpace(customNpc.DialogueId)
                ? $"dlg_{customNpc.X}_{customNpc.Y}_{npcIndex}"
                : customNpc.DialogueId.Trim();
            outdoorNpcs.Add(new NpcDescriptor
            {
                NpcId = $"npc_{customNpc.X}_{customNpc.Y}_{npcIndex}",
                DisplayName = displayName,
                Role = role,
                Position = new Vec2 { X = npcX, Y = npcY },
                Facing = facing,
                DialogueId = dialogueId,
                Gender = ResolveNpcGender(role, dialogueId, customNpc.Gender),
            });
        }

        var expectedAutoTeachers = 0;
        foreach (var teacher in teachers)
        {
            if (_customWorldMap?.IsTeacherExplicitlyPlaced(teacher.TeacherId) == true)
            {
                continue;
            }

            expectedAutoTeachers++;
            PlaceSpellTeacher(chunk, originX, originY, teacher, outdoorNpcs);
        }

        var placedTeachers = outdoorNpcs.Count(npc => npc.Role == "spell_teacher");
        if (placedTeachers < expectedAutoTeachers)
        {
            _logger?.LogWarning(
                "Custom map chunk ({ChunkX},{ChunkY}) placed {PlacedTeachers} of {ExpectedTeachers} spell teachers.",
                chunkX,
                chunkY,
                placedTeachers,
                expectedAutoTeachers);
        }

        foreach (var npc in outdoorNpcs)
        {
            chunk.Npcs.Add(npc);
        }
    }

    private const float CustomInteriorNpcSpacingPx = 36f;

    private static void PlaceCustomInteriorNpcs(
        InteriorDescriptor interior,
        IReadOnlyList<CustomInteriorNpc>? customNpcs,
        ChunkDescriptor chunk,
        ILogger? logger)
    {
        if (customNpcs is null || customNpcs.Count == 0)
        {
            return;
        }

        var width = checked((int)interior.WidthTiles);
        var height = checked((int)interior.HeightTiles);
        if (width <= 0 || height <= 0)
        {
            logger?.LogWarning(
                "Skipping custom interior NPCs for '{InteriorId}' in chunk ({ChunkX},{ChunkY}): interior has invalid dimensions.",
                interior.InteriorId,
                chunk.ChunkX,
                chunk.ChunkY);
            return;
        }

        var spawnPoint = interior.SpawnPoint;
        var spawnPxX = spawnPoint?.X ?? 0f;
        var spawnPxY = spawnPoint?.Y ?? 0f;
        var spawnCenter = new Vector2(spawnPxX, spawnPxY);
        var spawnTileX = Math.Clamp(WorldMath.FloorToInt(spawnPxX / WorldMath.TileSizePx), 0, width - 1);
        var spawnTileY = Math.Clamp(WorldMath.FloorToInt(spawnPxY / WorldMath.TileSizePx), 0, height - 1);

        var walkable = new bool[width, height];
        for (var x = 0; x < width; x++)
        {
            for (var y = 0; y < height; y++)
            {
                var center = new Vector2(x * WorldMath.TileSizePx + WorldMath.TileSizePx / 2f,
                    y * WorldMath.TileSizePx + WorldMath.TileSizePx / 2f);
                walkable[x, y] = WorldCollision.IsCircleFree(center, WorldCollision.DefaultPlayerRadiusPx, interior.Collisions);
            }
        }

        var seedX = spawnTileX;
        var seedY = spawnTileY;
        if (!walkable[seedX, seedY])
        {
            var bestSeedDistance = float.MaxValue;
            var foundSeed = false;
            for (var x = 0; x < width; x++)
            {
                for (var y = 0; y < height; y++)
                {
                    if (!walkable[x, y])
                    {
                        continue;
                    }

                    var dx = x - spawnTileX;
                    var dy = y - spawnTileY;
                    var distance = dx * dx + dy * dy;
                    if (distance < bestSeedDistance)
                    {
                        bestSeedDistance = distance;
                        seedX = x;
                        seedY = y;
                        foundSeed = true;
                    }
                }
            }

            if (!foundSeed)
            {
                logger?.LogWarning(
                    "Skipping custom interior NPCs for '{InteriorId}' in chunk ({ChunkX},{ChunkY}): no walkable interior tile exists.",
                    interior.InteriorId,
                    chunk.ChunkX,
                    chunk.ChunkY);
                return;
            }
        }

        var reachable = new bool[width, height];
        var queue = new Queue<(int X, int Y)>();
        reachable[seedX, seedY] = true;
        queue.Enqueue((seedX, seedY));
        while (queue.Count > 0)
        {
            var (cx, cy) = queue.Dequeue();
            TryEnqueue(cx + 1, cy);
            TryEnqueue(cx - 1, cy);
            TryEnqueue(cx, cy + 1);
            TryEnqueue(cx, cy - 1);
        }

        void TryEnqueue(int nx, int ny)
        {
            if (nx < 0 || ny < 0 || nx >= width || ny >= height || reachable[nx, ny] || !walkable[nx, ny])
            {
                return;
            }

            reachable[nx, ny] = true;
            queue.Enqueue((nx, ny));
        }

        for (var i = 0; i < customNpcs.Count; i++)
        {
            var entry = customNpcs[i];
            if (entry is null)
            {
                continue;
            }

            var role = string.IsNullOrWhiteSpace(entry.Role)
                ? "villager"
                : entry.Role.Trim().ToLowerInvariant();
            var dialogueId = entry.DialogueId?.Trim() ?? string.Empty;
            if (role == "spell_teacher" && string.IsNullOrEmpty(dialogueId))
            {
                logger?.LogWarning(
                    "Skipping custom interior NPC {Index} in '{InteriorId}' ({ChunkX},{ChunkY}): spell_teacher requires a dialogueId.",
                    i,
                    interior.InteriorId,
                    chunk.ChunkX,
                    chunk.ChunkY);
                continue;
            }

            var displayName = !string.IsNullOrWhiteSpace(entry.Name)
                ? entry.Name.Trim()
                : role == "spell_teacher" ? "Учитель" : "Житель";

            if (!TrySelectCustomInteriorNpcTile(
                    interior,
                    reachable,
                    width,
                    height,
                    spawnCenter,
                    CustomInteriorNpcSpacingPx,
                    CustomInteriorNpcSpacingPx,
                    out var tileX,
                    out var tileY)
                && !TrySelectCustomInteriorNpcTile(
                    interior,
                    reachable,
                    width,
                    height,
                    spawnCenter,
                    CustomInteriorNpcSpacingPx,
                    0f,
                    out tileX,
                    out tileY)
                && !TrySelectCustomInteriorNpcTile(
                    interior,
                    reachable,
                    width,
                    height,
                    spawnCenter,
                    16f,
                    0f,
                    out tileX,
                    out tileY)
                && !TrySelectCustomInteriorNpcTile(
                    interior,
                    reachable,
                    width,
                    height,
                    spawnCenter,
                    1f,
                    0f,
                    out tileX,
                    out tileY))
            {
                logger?.LogWarning(
                    "Skipping custom interior NPC '{Name}' ({Role}) in '{InteriorId}' ({ChunkX},{ChunkY}): no free reachable tile.",
                    displayName,
                    role,
                    interior.InteriorId,
                    chunk.ChunkX,
                    chunk.ChunkY);
                continue;
            }

            if (string.IsNullOrEmpty(dialogueId))
            {
                dialogueId = $"dlg_{interior.InteriorId}_custom_{i}";
            }

            var npcId = $"{interior.InteriorId}_custom_{i}";
            var suffix = 1;
            while (interior.Npcs.Any(existing => string.Equals(existing?.NpcId, npcId, StringComparison.Ordinal)))
            {
                npcId = $"{interior.InteriorId}_custom_{i}_{suffix++}";
            }

            interior.Npcs.Add(new NpcDescriptor
            {
                NpcId = npcId,
                DisplayName = displayName,
                Role = role,
                Position = new Vec2
                {
                    X = tileX * WorldMath.TileSizePx + WorldMath.TileSizePx / 2f,
                    Y = tileY * WorldMath.TileSizePx + WorldMath.TileSizePx / 2f,
                },
                Facing = Direction.Down,
                DialogueId = dialogueId,
                Gender = ResolveNpcGender(role, dialogueId, entry.Gender),
            });
        }
    }

    private static bool TrySelectCustomInteriorNpcTile(
        InteriorDescriptor interior,
        bool[,] reachable,
        int width,
        int height,
        Vector2 spawnCenter,
        float minNpcDistance,
        float minSpawnDistance,
        out int bestX,
        out int bestY)
    {
        bestX = -1;
        bestY = -1;
        var bestScore = float.PositiveInfinity;
        var minNpcDistanceSq = minNpcDistance * minNpcDistance;
        var minSpawnDistanceSq = minSpawnDistance * minSpawnDistance;
        var centerX = width * WorldMath.TileSizePx / 2f;
        var centerY = height * WorldMath.TileSizePx / 2f;

        for (var x = 0; x < width; x++)
        {
            for (var y = 0; y < height; y++)
            {
                if (!reachable[x, y])
                {
                    continue;
                }

                var cx = x * WorldMath.TileSizePx + WorldMath.TileSizePx / 2f;
                var cy = y * WorldMath.TileSizePx + WorldMath.TileSizePx / 2f;
                var spawnDx = cx - spawnCenter.X;
                var spawnDy = cy - spawnCenter.Y;
                var spawnDistanceSq = spawnDx * spawnDx + spawnDy * spawnDy;
                if (minSpawnDistance > 0f && spawnDistanceSq < minSpawnDistanceSq)
                {
                    continue;
                }

                var tooClose = false;
                if (minNpcDistance > 0f)
                {
                    foreach (var npc in interior.Npcs)
                    {
                        if (npc?.Position is null)
                        {
                            continue;
                        }

                        var dx = npc.Position.X - cx;
                        var dy = npc.Position.Y - cy;
                        if (dx * dx + dy * dy < minNpcDistanceSq)
                        {
                            tooClose = true;
                            break;
                        }
                    }

                    if (!tooClose)
                    {
                        foreach (var seat in interior.Seats)
                        {
                            if (seat?.Position is null)
                            {
                                continue;
                            }

                            var dx = seat.Position.X - cx;
                            var dy = seat.Position.Y - cy;
                            if (dx * dx + dy * dy < minNpcDistanceSq)
                            {
                                tooClose = true;
                                break;
                            }
                        }
                    }
                }

                if (tooClose)
                {
                    continue;
                }

                var centerDx = cx - centerX;
                var centerDy = cy - centerY;
                var centerDistanceSq = centerDx * centerDx + centerDy * centerDy;
                if (centerDistanceSq < bestScore)
                {
                    bestScore = centerDistanceSq;
                    bestX = x;
                    bestY = y;
                }
            }
        }

        return bestX >= 0;
    }

    private bool TryResolveCustomBuilding(
        CustomBuilding building,
        int chunkX,
        int chunkY,
        out BuildingTemplate template,
        out Direction facing)
    {
        template = null!;
        facing = Direction.Unspecified;

        var templateId = building.Template?.Trim().ToLowerInvariant();
        var validVariant = templateId switch
        {
            "house" => building.Variant >= 0 && building.Variant < BuildingCatalog.HouseVariantCount,
            "inn" => building.Variant >= 0 && building.Variant < BuildingCatalog.InnVariantCount,
            "shop" => building.Variant >= 0 && building.Variant < BuildingCatalog.ShopVariantCount,
            _ => false,
        };

        if (templateId is not ("house" or "inn" or "shop"))
        {
            _logger?.LogWarning(
                "Skipping custom building with unknown template '{Template}' in chunk ({ChunkX},{ChunkY}).",
                building.Template,
                chunkX,
                chunkY);
            return false;
        }

        if (!validVariant)
        {
            _logger?.LogWarning(
                "Skipping custom building '{Template}' variant {Variant} in chunk ({ChunkX},{ChunkY}): variant is out of range.",
                building.Template,
                building.Variant,
                chunkX,
                chunkY);
            return false;
        }

        template = templateId switch
        {
            "house" => BuildingCatalog.GetHouseTemplate(building.Variant),
            "inn" => BuildingCatalog.GetInnTemplate(building.Variant),
            _ => BuildingCatalog.GetShopTemplate(building.Variant),
        };

        var facingId = building.Facing?.Trim().ToLowerInvariant();
        switch (facingId)
        {
            case "down":
                facing = Direction.Down;
                break;
            case "up":
                facing = Direction.Up;
                break;
            case "left":
                facing = Direction.Left;
                break;
            case "right":
                facing = Direction.Right;
                break;
            default:
                _logger?.LogWarning(
                    "Skipping custom building '{Template}' at ({X},{Y}) in chunk ({ChunkX},{ChunkY}): invalid facing '{Facing}'.",
                    building.Template,
                    building.X,
                    building.Y,
                    chunkX,
                    chunkY,
                    building.Facing);
                return false;
        }

        return true;
    }

    private static NpcGender ResolveNpcGender(string role, string? dialogueId, string? explicitGender)
    {
        if (TryParseGender(explicitGender, out var explicitResult))
        {
            return explicitResult;
        }

        if (role == "spell_teacher"
            && !string.IsNullOrEmpty(dialogueId)
            && MagicCatalog.TryGetTeacher(dialogueId, out var teacher))
        {
            return teacher.Gender;
        }

        return NpcGender.Unspecified;
    }

    private static bool TryParseGender(string? value, out NpcGender gender)
    {
        if (string.Equals(value?.Trim(), "female", StringComparison.OrdinalIgnoreCase))
        {
            gender = NpcGender.Female;
            return true;
        }

        if (string.Equals(value?.Trim(), "male", StringComparison.OrdinalIgnoreCase))
        {
            gender = NpcGender.Male;
            return true;
        }

        gender = NpcGender.Unspecified;
        return false;
    }

    private static Direction ParseCustomNpcFacing(string? facing) =>
        facing?.Trim().ToLowerInvariant() switch
        {
            "up" => Direction.Up,
            "left" => Direction.Left,
            "right" => Direction.Right,
            _ => Direction.Down,
        };

    private static bool TryGetCustomLocalTile(
        int globalX,
        int globalY,
        long originX,
        long originY,
        out int localX,
        out int localY)
    {
        var dx = (long)globalX - originX;
        var dy = (long)globalY - originY;
        if (dx < 0 || dy < 0 || dx >= WorldMath.ChunkSizeTiles || dy >= WorldMath.ChunkSizeTiles)
        {
            localX = 0;
            localY = 0;
            return false;
        }

        localX = checked((int)dx);
        localY = checked((int)dy);
        return true;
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
        var attempts = 128 * Scale * Scale;
        for (var i = 0; i < attempts; i++)
        {
            var template = i % 11 == 0 ? "snowdrift" : "fir";
            var (width, height) = template == "fir" ? (18f, 18f) : (24f, 16f);
            TryPlaceAtTile(
                chunk,
                template,
                stream.Range(S(2), S(62)),
                stream.Range(S(2), S(62)),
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
            (S(14), S(14), "castle_tower", 42f, 42f),
            (S(49), S(14), "castle_tower", 42f, 42f),
            (S(14), S(49), "castle_tower", 42f, 42f),
            (S(49), S(49), "castle_tower", 42f, 42f),
            (S(25), S(15), "castle_wall", 64f, 20f),
            (S(38), S(15), "castle_wall", 64f, 20f),
            (S(25), S(48), "castle_wall", 64f, 20f),
            (S(38), S(48), "castle_wall", 64f, 20f),
            (S(15), S(25), "castle_wall", 20f, 64f),
            (S(48), S(25), "castle_wall", 20f, 64f),
            (S(15), S(38), "castle_wall", 20f, 64f),
            (S(48), S(38), "castle_wall", 20f, 64f),
            (S(10), S(15), "castle_wall", 64f, 20f),
            (S(53), S(15), "castle_wall", 64f, 20f),
            (S(10), S(48), "castle_wall", 64f, 20f),
            (S(53), S(48), "castle_wall", 64f, 20f),
            (S(15), S(10), "castle_wall", 20f, 64f),
            (S(48), S(10), "castle_wall", 20f, 64f),
            (S(15), S(53), "castle_wall", 20f, 64f),
            (S(48), S(53), "castle_wall", 20f, 64f),
        ];
        foreach (var ruin in ruins)
        {
            TryPlaceAtTile(chunk, ruin.Template, ruin.X, ruin.Y, ruin.Width, ruin.Height,
                originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs);
        }

        var rubbleAttempts = 48 * Scale * Scale;
        for (var i = 0; i < rubbleAttempts; i++)
        {
            var template = i % 6 == 0 ? "fir" : "rubble";
            var (width, height) = template == "fir" ? (18f, 18f) : (20f, 14f);
            TryPlaceAtTile(chunk, template, stream.Range(S(2), S(62)), stream.Range(S(2), S(62)), width, height,
                originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs);
        }
    }

    public static System.Numerics.Vector2 GetDistrictSpawnPoint(DistrictKey district)
    {
        var (originChunkX, originChunkY) = WorldMath.DistrictOriginChunk(district);
        var (originX, originY) = WorldMath.ChunkOriginTile(originChunkX, originChunkY);
        var (x, y) = WorldMath.TileCenterToWorld(originX + 52, originY + 64);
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

    // ---------------------------------------------------------------------
    // Dense city generation
    // ---------------------------------------------------------------------

    private static void GenerateCityChunk(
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
        var horizontalPlans = new CityRowPlan[4];
        var verticalPlans = new CityRowPlan[4];
        var verticalLengths = new int[4];
        var planned = false;

        for (var attempt = 0; attempt < 1024 && !planned; attempt++)
        {
            var houses = new List<BuildingTemplate>(CityHouseVariants.Length);
            foreach (var variant in CityHouseVariants)
            {
                houses.Add(BuildingCatalog.GetHouseTemplate(variant));
            }

            var shops = new List<BuildingTemplate>(CityShopVariants.Length);
            foreach (var variant in CityShopVariants)
            {
                shops.Add(BuildingCatalog.GetShopTemplate(variant));
            }

            var inns = new List<BuildingTemplate>(CityInnVariants.Length);
            foreach (var variant in CityInnVariants)
            {
                inns.Add(BuildingCatalog.GetInnTemplate(variant));
            }

            var rowPlans = new CityRowPlan[4];
            var ok = true;
            for (var q = 0; q < 4; q++)
            {
                if (!TryPlanHorizontalRow(houses, shops, inns, q, ref stream, out var plan))
                {
                    ok = false;
                    break;
                }

                rowPlans[q] = plan;
            }

            if (!ok)
            {
                continue;
            }

            var rowLengths = new int[4];
            for (var q = 0; q < 4; q++)
            {
                ComputeHorizontalRowMetrics(q, rowPlans[q], out _, out rowLengths[q]);
            }

            var verticalInnA = WorldMath.FloorMod(chunkX + 2 * chunkY, 4);
            var verticalInnB = WorldMath.FloorMod(verticalInnA + 1, 4);
            var verticalRowPlans = new CityRowPlan[4];
            for (var q = 0; q < 4; q++)
            {
                var hasInn = q == verticalInnA || q == verticalInnB;
                if (!TryPlanVerticalRow(houses, shops, inns, rowLengths[q], hasInn, ref stream, out var plan))
                {
                    ok = false;
                    break;
                }

                verticalRowPlans[q] = plan;
            }

            if (!ok)
            {
                continue;
            }

            for (var q = 0; q < 4; q++)
            {
                horizontalPlans[q] = rowPlans[q];
                verticalPlans[q] = verticalRowPlans[q];
                verticalLengths[q] = rowLengths[q];
            }

            planned = true;
        }

        if (!planned)
        {
            BuildLegacyVillageContent(
                chunk,
                false,
                originX,
                originY,
                originPxX,
                originPxY,
                protectedZones,
                outdoorNpcs,
                ref stream);
            return;
        }

        for (var q = 0; q < 4; q++)
        {
            PlaceHorizontalRow(chunk, q, horizontalPlans[q], originX, originY, protectedZones, ref stream);
        }

        for (var q = 0; q < 4; q++)
        {
            PlaceVerticalRow(chunk, q, verticalPlans[q], verticalLengths[q], originX, originY, protectedZones, ref stream);
        }

        for (var q = 0; q < 4; q++)
        {
            AddQuadrantPassageProtectedZone(q, verticalLengths[q], originX, originY, protectedZones);
        }

        PlacePocketParks(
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
    }

    private static bool TryPlanHorizontalRow(
        List<BuildingTemplate> houses,
        List<BuildingTemplate> shops,
        List<BuildingTemplate> inns,
        int quadrant,
        ref DeterministicStream stream,
        out CityRowPlan plan)
    {
        plan = null!;
        if (houses.Count < 2 || shops.Count < 1 || inns.Count < 1)
        {
            return false;
        }

        for (var tries = 0; tries < 192; tries++)
        {
            var h1Index = stream.Range(0, houses.Count);
            var h2Index = stream.Range(0, houses.Count);
            if (h1Index == h2Index)
            {
                continue;
            }

            var shopIndex = stream.Range(0, shops.Count);
            var innIndex = stream.Range(0, inns.Count);

            var houseA = houses[h1Index];
            var houseB = houses[h2Index];
            var shop = shops[shopIndex];
            var inn = inns[innIndex];

            var sumWidths = houseA.WidthTiles + houseB.WidthTiles + shop.WidthTiles + inn.WidthTiles;
            if (sumWidths < CityHorizontalMinBuildingSum || sumWidths > CityHorizontalMaxBuildingSum)
            {
                continue;
            }

            var gaps = DistributeGaps(3, CityHorizontalRowLength - sumWidths, ref stream);
            var others = new List<BuildingTemplate> { houseA, houseB, shop };
            Shuffle(others, ref stream);

            var ordered = new BuildingTemplate[4];
            if (quadrant % 2 == 0)
            {
                // West quadrants: the corner building nearest the vertical road is the last one.
                ordered[0] = others[0];
                ordered[1] = others[1];
                ordered[2] = others[2];
                ordered[3] = inn;
            }
            else
            {
                // East quadrants: the corner building nearest the vertical road is the first one.
                ordered[0] = inn;
                ordered[1] = others[0];
                ordered[2] = others[1];
                ordered[3] = others[2];
            }

            RemoveAtSorted(houses, h1Index, h2Index);
            RemoveAtSorted(shops, shopIndex);
            RemoveAtSorted(inns, innIndex);

            plan = new CityRowPlan(ordered, gaps, sumWidths, CityHorizontalRowLength);
            return true;
        }

        return false;
    }

    private static bool TryPlanVerticalRow(
        List<BuildingTemplate> houses,
        List<BuildingTemplate> shops,
        List<BuildingTemplate> inns,
        int rowLength,
        bool hasInn,
        ref DeterministicStream stream,
        out CityRowPlan plan)
    {
        plan = null!;
        var houseCount = hasInn ? 2 : 3;
        if (houses.Count < houseCount || shops.Count < 1 || (hasInn && inns.Count < 1))
        {
            return false;
        }

        var minSum = rowLength - 9;
        var maxSum = rowLength - 3;

        for (var tries = 0; tries < 192; tries++)
        {
            var houseIndexes = PickDistinctIndexes(houses.Count, houseCount, ref stream);
            var shopIndex = stream.Range(0, shops.Count);
            var innIndex = hasInn ? stream.Range(0, inns.Count) : -1;

            var selected = new List<BuildingTemplate>(4);
            foreach (var index in houseIndexes)
            {
                selected.Add(houses[index]);
            }

            selected.Add(shops[shopIndex]);
            if (hasInn)
            {
                selected.Add(inns[innIndex]);
            }

            var sumHeight = 0;
            foreach (var template in selected)
            {
                sumHeight += template.HeightTiles;
            }

            if (sumHeight < minSum || sumHeight > maxSum)
            {
                continue;
            }

            var gaps = DistributeGaps(3, rowLength - sumHeight, ref stream);
            Shuffle(selected, ref stream);

            RemoveAtSorted(houses, houseIndexes);
            RemoveAtSorted(shops, shopIndex);
            if (hasInn)
            {
                RemoveAtSorted(inns, innIndex);
            }

            plan = new CityRowPlan(selected.ToArray(), gaps, sumHeight, rowLength);
            return true;
        }

        return false;
    }

    private static void ComputeHorizontalRowMetrics(
        int quadrant,
        CityRowPlan plan,
        out int maxOverlapHeight,
        out int verticalLength)
    {
        var west = quadrant % 2 == 0;
        var startX = west ? 4 : 67;
        var stripStart = west ? 61 - MaxVerticalStripOverlapWidth : 67;
        var stripEnd = west ? 60 : 67 + MaxVerticalStripOverlapWidth - 1;

        var cursor = startX;
        var maxHeight = 0;
        for (var i = 0; i < plan.Templates.Length; i++)
        {
            var template = plan.Templates[i];
            var fx = cursor;
            if (fx <= stripEnd && fx + template.WidthTiles - 1 >= stripStart)
            {
                maxHeight = Math.Max(maxHeight, template.HeightTiles);
            }

            cursor += template.WidthTiles;
            if (i < plan.Gaps.Length)
            {
                cursor += plan.Gaps[i];
            }
        }

        if (maxHeight <= 0)
        {
            maxHeight = 7;
        }

        maxOverlapHeight = maxHeight;
        verticalLength = 55 - maxHeight;
    }

    private static void PlaceHorizontalRow(
        ChunkDescriptor chunk,
        int quadrant,
        CityRowPlan plan,
        long originX,
        long originY,
        List<Aabb> protectedZones,
        ref DeterministicStream stream)
    {
        var startX = quadrant % 2 == 0 ? 4 : 67;
        var facing = quadrant < 2 ? Direction.Down : Direction.Up;
        var counts = plan.Templates.Length;
        var locations = new (int Fx, int Fy, int W, int H)[counts];

        var cursor = startX;
        for (var i = 0; i < counts; i++)
        {
            var template = plan.Templates[i];
            var w = template.WidthTiles;
            var h = template.HeightTiles;
            var fx = cursor;
            var fy = facing == Direction.Down ? 61 - h : 67;
            locations[i] = (fx, fy, w, h);

            PlaceBuildingAt(chunk, originX, originY, template, fx, fy, facing, protectedZones, ref stream);

            cursor += w;
            if (i < plan.Gaps.Length)
            {
                cursor += plan.Gaps[i];
            }
        }

        if (counts < 2)
        {
            return;
        }

        var minY = locations.Min(l => l.Fy);
        var maxBottom = locations.Max(l => l.Fy + l.H - 1);
        for (var i = 0; i < plan.Gaps.Length && i < counts - 1; i++)
        {
            var gapStartX = locations[i].Fx + locations[i].W;
            AddProtectedRect(protectedZones, originX, originY, gapStartX, minY, plan.Gaps[i], maxBottom - minY + 1);
        }
    }

    private static void PlaceVerticalRow(
        ChunkDescriptor chunk,
        int quadrant,
        CityRowPlan plan,
        int rowLength,
        long originX,
        long originY,
        List<Aabb> protectedZones,
        ref DeterministicStream stream)
    {
        var west = quadrant % 2 == 0;
        var facing = west ? Direction.Right : Direction.Left;
        var yStart = quadrant < 2 ? 4 : 124 - rowLength;
        var counts = plan.Templates.Length;
        var locations = new (int Fx, int Fy, int W, int H)[counts];

        var cursor = yStart;
        for (var i = 0; i < counts; i++)
        {
            var template = plan.Templates[i];
            var w = template.WidthTiles;
            var h = template.HeightTiles;
            var fx = facing == Direction.Right ? 61 - w : 67;
            var fy = cursor;
            locations[i] = (fx, fy, w, h);

            PlaceBuildingAt(chunk, originX, originY, template, fx, fy, facing, protectedZones, ref stream);

            cursor += h;
            if (i < plan.Gaps.Length)
            {
                cursor += plan.Gaps[i];
            }
        }

        if (counts < 2)
        {
            return;
        }

        var minFx = locations.Min(l => l.Fx);
        var maxRight = locations.Max(l => l.Fx + l.W - 1);
        for (var i = 0; i < plan.Gaps.Length && i < counts - 1; i++)
        {
            var gapStartY = locations[i].Fy + locations[i].H;
            AddProtectedRect(protectedZones, originX, originY, minFx, gapStartY, maxRight - minFx + 1, plan.Gaps[i]);
        }
    }

    private static void AddQuadrantPassageProtectedZone(
        int quadrant,
        int verticalLength,
        long originX,
        long originY,
        List<Aabb> protectedZones)
    {
        var west = quadrant % 2 == 0;
        var north = quadrant < 2;
        var stripStart = west ? 61 - MaxVerticalStripOverlapWidth : 67;
        var passageY = north ? 4 + verticalLength : 124 - verticalLength - 2;
        AddProtectedRect(protectedZones, originX, originY, stripStart, passageY, MaxVerticalStripOverlapWidth, 2);
    }

    private static void PlacePocketParks(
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
        (int X, int Y)[] centers = [(24, 26), (103, 26), (24, 102), (103, 102)];
        var cityIndex = (chunkY + 1) * 3 + (chunkX + 1);

        for (var q = 0; q < 4; q++)
        {
            var centerX = centers[q].X;
            var centerY = centers[q].Y;
            var seed = cityIndex + q;

            var firCount = 2 + seed % 3;
            for (var i = 0; i < firCount; i++)
            {
                TryPlaceNear(
                    chunk,
                    "fir",
                    centerX,
                    centerY,
                    18f,
                    18f,
                    originX,
                    originY,
                    originPxX,
                    originPxY,
                    protectedZones,
                    outdoorNpcs,
                    8,
                    14,
                    ref stream);
            }

            TryPlaceNear(
                chunk,
                "bench",
                centerX,
                centerY,
                28f,
                14f,
                originX,
                originY,
                originPxX,
                originPxY,
                protectedZones,
                outdoorNpcs,
                8,
                14,
                ref stream);

            var snowdriftCount = 1 + seed % 2;
            for (var i = 0; i < snowdriftCount; i++)
            {
                TryPlaceNear(
                    chunk,
                    "snowdrift",
                    centerX,
                    centerY,
                    24f,
                    16f,
                    originX,
                    originY,
                    originPxX,
                    originPxY,
                    protectedZones,
                    outdoorNpcs,
                    8,
                    12,
                    ref stream);
            }

            var lampTemplate = seed % 2 == 0 ? "lamp" : "festive_lamp";
            var lampSize = lampTemplate == "lamp" ? 10f : 12f;
            TryPlaceNear(
                chunk,
                lampTemplate,
                centerX,
                centerY,
                lampSize,
                lampSize,
                originX,
                originY,
                originPxX,
                originPxY,
                protectedZones,
                outdoorNpcs,
                8,
                12,
                ref stream);

            if (seed % 4 == 0)
            {
                TryPlaceNear(
                    chunk,
                    "cart",
                    centerX,
                    centerY,
                    26f,
                    18f,
                    originX,
                    originY,
                    originPxX,
                    originPxY,
                    protectedZones,
                    outdoorNpcs,
                    8,
                    16,
                    ref stream);
            }
            else if (seed % 4 == 1)
            {
                TryPlaceNear(
                    chunk,
                    "snowman",
                    centerX,
                    centerY,
                    18f,
                    16f,
                    originX,
                    originY,
                    originPxX,
                    originPxY,
                    protectedZones,
                    outdoorNpcs,
                    8,
                    16,
                    ref stream);
            }
        }
    }

    // ---------------------------------------------------------------------
    // Hub park chunk (0, 0)
    // ---------------------------------------------------------------------

    private static void GenerateHubCity(
        ChunkDescriptor chunk,
        long originX,
        long originY,
        long originPxX,
        long originPxY,
        List<Aabb> protectedZones,
        List<NpcDescriptor> outdoorNpcs,
        ref DeterministicStream stream)
    {
        var inn = BuildingCatalog.PickInn(ref stream);
        var shop = BuildingCatalog.PickShop(ref stream);
        var house1Story = BuildingCatalog.GetHouseTemplate(stream.Range(0, 4));
        var house2Story = BuildingCatalog.GetHouseTemplate(stream.Range(4, 8));

        PlaceBuildingAt(chunk, originX, originY, inn, 6, 61 - inn.HeightTiles, Direction.Down, protectedZones, ref stream);
        PlaceBuildingAt(chunk, originX, originY, shop, 123 - shop.WidthTiles + 1, 61 - shop.HeightTiles, Direction.Down, protectedZones, ref stream);
        PlaceBuildingAt(chunk, originX, originY, house1Story, 6, 67, Direction.Up, protectedZones, ref stream);
        PlaceBuildingAt(chunk, originX, originY, house2Story, 123 - house2Story.WidthTiles + 1, 67, Direction.Up, protectedZones, ref stream);

        PlaceHubThemedParks(chunk, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, ref stream);
        PlaceHubScatter(chunk, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, ref stream);
        PlaceHubVillagers(chunk, originX, originY, protectedZones, outdoorNpcs, ref stream);
    }

    private static void PlaceHubThemedParks(
        ChunkDescriptor chunk,
        long originX,
        long originY,
        long originPxX,
        long originPxY,
        List<Aabb> protectedZones,
        List<NpcDescriptor> outdoorNpcs,
        ref DeterministicStream stream)
    {
        // q0: Fountain Park around (25, 25).
        TryPlaceNear(chunk, "fountain", 25, 25, 72f, 72f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 1, 0, ref stream);
        foreach (var (x, y) in new[] { (20, 25), (30, 25), (25, 20), (25, 30) })
        {
            TryPlaceNear(chunk, "bench", x, y, 28f, 14f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 2, 2, ref stream);
        }
        foreach (var (x, y) in new[] { (19, 19), (31, 19), (19, 31), (31, 31) })
        {
            TryPlaceNear(chunk, "festive_lamp", x, y, 12f, 12f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 2, 2, ref stream);
        }
        foreach (var (x, y) in new[] { (23, 22), (27, 22), (23, 28), (27, 28) })
        {
            TryPlaceNear(chunk, "candy_cane", x, y, 12f, 12f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 2, 2, ref stream);
        }
        TryPlaceNear(chunk, "snowman", 33, 25, 18f, 16f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 2, 3, ref stream);
        TryPlaceNear(chunk, "gift_stack", 17, 27, 30f, 22f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 2, 3, ref stream);
        TryPlaceNear(chunk, "snowdrift", 28, 33, 24f, 16f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 3, 4, ref stream);
        TryPlaceNear(chunk, "fir", 18, 17, 18f, 18f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 2, 3, ref stream);
        TryPlaceNear(chunk, "fir", 34, 17, 18f, 18f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 2, 3, ref stream);

        // q1: Fairground around (104, 20) and (104, 38).
        TryPlaceNear(chunk, "carousel", 104, 20, 84f, 84f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 1, 0, ref stream);
        TryPlaceNear(chunk, "ferris_wheel", 104, 38, 84f, 56f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 1, 0, ref stream);
        TryPlaceNear(chunk, "market_stall", 94, 30, 60f, 42f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 1, 0, ref stream);
        foreach (var (x, y) in new[] { (94, 14), (114, 14), (113, 32), (96, 42) })
        {
            TryPlaceNear(chunk, "festive_lamp", x, y, 12f, 12f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 2, 2, ref stream);
        }
        foreach (var (x, y) in new[] { (112, 18), (114, 27), (95, 36), (112, 42) })
        {
            TryPlaceNear(chunk, "bench", x, y, 28f, 14f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 2, 2, ref stream);
        }
        foreach (var (x, y) in new[] { (88, 10), (120, 10), (87, 25), (121, 34) })
        {
            TryPlaceNear(chunk, "fir", x, y, 18f, 18f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 2, 3, ref stream);
        }
        foreach (var (x, y) in new[] { (99, 12), (110, 12), (89, 34), (112, 35) })
        {
            TryPlaceNear(chunk, "candy_cane", x, y, 12f, 12f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 2, 2, ref stream);
        }
        foreach (var (x, y) in new[] { (117, 30), (91, 20), (108, 45) })
        {
            TryPlaceNear(chunk, "gift_stack", x, y, 30f, 22f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 2, 3, ref stream);
        }

        // q2: Ice Rink Park around (25, 101).
        TryPlaceNear(chunk, "ice_rink", 25, 101, 150f, 84f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 1, 0, ref stream);
        TryPlaceNear(chunk, "snow_fort", 40, 100, 60f, 40f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 2, 3, ref stream);
        TryPlaceNear(chunk, "sled", 25, 93, 28f, 16f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 2, 3, ref stream);
        TryPlaceNear(chunk, "snowman", 17, 96, 18f, 16f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 2, 3, ref stream);
        foreach (var (x, y) in new[] { (25, 88), (16, 104), (34, 104), (38, 94) })
        {
            TryPlaceNear(chunk, "bench", x, y, 28f, 14f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 2, 2, ref stream);
        }
        foreach (var (x, y) in new[] { (12, 92), (40, 92), (13, 110), (40, 110), (30, 96) })
        {
            TryPlaceNear(chunk, "festive_lamp", x, y, 12f, 12f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 2, 2, ref stream);
        }
        foreach (var (x, y) in new[] { (10, 112), (44, 112), (46, 104), (12, 90), (34, 116) })
        {
            TryPlaceNear(chunk, "fir", x, y, 18f, 18f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 2, 3, ref stream);
        }
        foreach (var (x, y) in new[] { (32, 95), (19, 110), (44, 97) })
        {
            TryPlaceNear(chunk, "snowdrift", x, y, 24f, 16f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 2, 3, ref stream);
        }

        // q3: Christmas Tree Park around (104, 108) and (104, 86).
        TryPlaceNear(chunk, "christmas_tree", 104, 108, 46f, 34f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 1, 0, ref stream);
        TryPlaceNear(chunk, "gazebo", 104, 86, 76f, 64f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 1, 0, ref stream);
        foreach (var (x, y) in new[] { (96, 108), (112, 108), (104, 101), (90, 86), (118, 86) })
        {
            TryPlaceNear(chunk, "gift_stack", x, y, 30f, 22f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 2, 3, ref stream);
        }
        foreach (var (x, y) in new[] { (95, 104), (113, 104), (95, 112), (113, 112), (104, 115) })
        {
            TryPlaceNear(chunk, "candy_cane", x, y, 12f, 12f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 2, 2, ref stream);
        }
        foreach (var (x, y) in new[] { (90, 94), (118, 94), (88, 108), (120, 108), (92, 118), (116, 118) })
        {
            TryPlaceNear(chunk, "fir", x, y, 18f, 18f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 2, 3, ref stream);
        }
        foreach (var (x, y) in new[] { (94, 80), (114, 80), (92, 104), (116, 104) })
        {
            TryPlaceNear(chunk, "festive_lamp", x, y, 12f, 12f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 2, 2, ref stream);
        }
        foreach (var (x, y) in new[] { (98, 93), (110, 93), (96, 116), (112, 116) })
        {
            TryPlaceNear(chunk, "bench", x, y, 28f, 14f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 2, 2, ref stream);
        }
        TryPlaceNear(chunk, "snowman", 87, 101, 18f, 16f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 2, 3, ref stream);
        TryPlaceNear(chunk, "sled", 104, 119, 28f, 16f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 2, 3, ref stream);
    }

    private static void PlaceHubScatter(
        ChunkDescriptor chunk,
        long originX,
        long originY,
        long originPxX,
        long originPxY,
        List<Aabb> protectedZones,
        List<NpcDescriptor> outdoorNpcs,
        ref DeterministicStream stream)
    {
        (int X, int Y)[] firs =
        [
            (12, 12), (36, 12), (12, 40), (36, 40),
            (88, 8), (122, 10), (88, 46), (120, 46),
            (8, 88), (46, 88), (8, 118), (48, 118),
            (88, 118), (122, 118), (88, 76), (96, 120), (118, 120),
        ];
        foreach (var (x, y) in firs)
        {
            TryPlaceNear(chunk, "fir", x, y, 18f, 18f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 3, 5, ref stream);
        }

        (int X, int Y)[] benches =
        [
            (30, 38), (19, 38),
            (90, 20), (116, 44),
            (18, 118), (40, 118),
            (100, 120), (112, 120),
        ];
        foreach (var (x, y) in benches)
        {
            TryPlaceNear(chunk, "bench", x, y, 28f, 14f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 3, 5, ref stream);
        }

        (int X, int Y)[] lamps =
        [
            (38, 28), (12, 28),
            (86, 30), (120, 28),
            (8, 108), (46, 116),
            (86, 90), (122, 94),
        ];
        foreach (var (x, y) in lamps)
        {
            TryPlaceNear(chunk, "festive_lamp", x, y, 12f, 12f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 3, 5, ref stream);
        }

        (int X, int Y)[] regularLamps = [(38, 36), (88, 36), (38, 92), (88, 92)];
        foreach (var (x, y) in regularLamps)
        {
            TryPlaceNear(chunk, "lamp", x, y, 10f, 10f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 3, 5, ref stream);
        }

        (int X, int Y)[] snowdrifts =
        [
            (34, 14), (14, 34),
            (90, 32), (118, 16),
            (36, 90), (12, 98),
            (120, 78), (88, 88),
        ];
        foreach (var (x, y) in snowdrifts)
        {
            TryPlaceNear(chunk, "snowdrift", x, y, 24f, 16f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs, 3, 5, ref stream);
        }
    }

    private static void PlaceHubVillagers(
        ChunkDescriptor chunk,
        long originX,
        long originY,
        List<Aabb> protectedZones,
        List<NpcDescriptor> outdoorNpcs,
        ref DeterministicStream stream)
    {
        (int X, int Y)[][] preferredSpots =
        [
            // q0 fountain park
            [(30, 31), (21, 33), (32, 21), (18, 20), (34, 28), (17, 29), (28, 17), (20, 15)],
            // q1 fairground
            [(98, 17), (111, 22), (99, 33), (108, 29), (117, 20), (88, 40), (112, 35), (86, 18)],
            // q2 ice rink park
            [(27, 94), (19, 104), (33, 106), (17, 92), (41, 108), (29, 112), (44, 98), (12, 98)],
            // q3 Christmas tree park
            [(97, 100), (111, 100), (104, 116), (92, 114), (118, 112), (86, 96), (121, 100), (100, 90)],
        ];

        var target = 5;
        var placed = 0;
        var maxCandidates = preferredSpots.Max(list => list.Length);
        for (var round = 0; round < maxCandidates && placed < target; round++)
        {
            for (var q = 0; q < preferredSpots.Length && placed < target; q++)
            {
                if (round >= preferredSpots[q].Length)
                {
                    continue;
                }

                var spot = preferredSpots[q][round];
                TryPlaceHubVillager(
                    chunk,
                    originX,
                    originY,
                    spot.X,
                    spot.Y,
                    protectedZones,
                    outdoorNpcs,
                    ref stream,
                    ref placed);
            }
        }

        if (placed >= 3)
        {
            return;
        }

        (int MinX, int MaxX, int MinY, int MaxY)[] quadrants =
        [
            (4, 58, 4, 58),
            (69, 123, 4, 58),
            (4, 58, 69, 123),
            (69, 123, 69, 123),
        ];

        foreach (var (minX, maxX, minY, maxY) in quadrants)
        {
            for (var y = minY; y <= maxY && placed < 3; y += 2)
            {
                for (var x = minX; x <= maxX && placed < 3; x += 2)
                {
                    TryPlaceHubVillager(
                        chunk,
                        originX,
                        originY,
                        x,
                        y,
                        protectedZones,
                        outdoorNpcs,
                        ref stream,
                        ref placed);
                }
            }
        }
    }

    private static void TryPlaceHubVillager(
        ChunkDescriptor chunk,
        long originX,
        long originY,
        int tileX,
        int tileY,
        List<Aabb> protectedZones,
        List<NpcDescriptor> outdoorNpcs,
        ref DeterministicStream stream,
        ref int placed)
    {
        if (!WorldMath.IsInsideChunkLocal(tileX, tileY) || WorldMath.IsRoadLocalTile(tileX, tileY))
        {
            return;
        }

        var (x, y) = WorldMath.TileCenterToWorld(originX + tileX, originY + tileY);
        var position = new Vector2(x, y);
        if (!IsParkNpcSpotFree(position, chunk, protectedZones, outdoorNpcs))
        {
            return;
        }

        var index = placed;
        var facingPool = new[] { Direction.Down, Direction.Left, Direction.Right, Direction.Up };
        var facing = facingPool[stream.Range(0, facingPool.Length)];
        var name = BuildingCatalog.PickHouseholder(ref stream);
        var globalX = originX + tileX;
        var globalY = originY + tileY;

        outdoorNpcs.Add(new NpcDescriptor
        {
            NpcId = $"npc_{globalX}_{globalY}_park_{index}",
            DisplayName = name.Value,
            Role = "villager",
            Position = new Vec2 { X = x, Y = y },
            Facing = facing,
            DialogueId = $"dlg_{globalX}_{globalY}_park_{index}",
            Gender = name.Gender,
        });
        placed++;
    }

    private static bool IsParkNpcSpotFree(
        Vector2 position,
        ChunkDescriptor chunk,
        List<Aabb> protectedZones,
        List<NpcDescriptor> outdoorNpcs)
    {
        const float clearance = 36f;
        if (!WorldCollision.IsCircleFree(position, 10f, chunk.Collisions))
        {
            return false;
        }

        foreach (var zone in protectedZones)
        {
            if (WorldCollision.CircleIntersectsAabb(position, 12f, zone))
            {
                return false;
            }
        }

        foreach (var npc in outdoorNpcs)
        {
            var dx = npc.Position.X - position.X;
            var dy = npc.Position.Y - position.Y;
            if (dx * dx + dy * dy < clearance * clearance)
            {
                return false;
            }
        }

        foreach (var decor in chunk.Decor)
        {
            if (decor.Collision is null)
            {
                continue;
            }

            if (DistanceToAabb(position.X, position.Y, Aabb.FromRect(decor.Collision.Bounds)) < clearance)
            {
                return false;
            }
        }

        return true;
    }

    private static float DistanceToAabb(float px, float py, Aabb box)
    {
        var dx = px < box.Left ? box.Left - px : px > box.Right ? px - box.Right : 0f;
        var dy = py < box.Top ? box.Top - py : py > box.Bottom ? py - box.Bottom : 0f;
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    // ---------------------------------------------------------------------
    // Shared building placement helper
    // ---------------------------------------------------------------------

    private static InteriorDescriptor PlaceBuildingAt(
        ChunkDescriptor chunk,
        long originX,
        long originY,
        BuildingTemplate template,
        int fx,
        int fy,
        Direction facing,
        List<Aabb> protectedZones,
        ref DeterministicStream stream,
        bool includeRoadCorridor = true,
        string? forcedName = null)
    {
        var originPxX = originX * WorldMath.TileSizePx;
        var originPxY = originY * WorldMath.TileSizePx;
        var w = template.WidthTiles;
        var h = template.HeightTiles;
        var anchorX = originX + fx;
        var anchorY = originY + fy;
        var buildingId = $"bld_{anchorX}_{anchorY}";
        var doorId = $"door_{anchorX}_{anchorY}";
        var interiorId = $"int_{anchorX}_{anchorY}";
        var name = string.IsNullOrWhiteSpace(forcedName)
            ? BuildingCatalog.PickName(template, ref stream)
            : forcedName.Trim();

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
            new Vector2(returnX, returnY),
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
        if (includeRoadCorridor && corridor.Width > 0f && corridor.Height > 0f)
        {
            protectedZones.Add(corridor);
        }

        if (template.Style is BuildingStyle.Inn or BuildingStyle.Shop)
        {
            var signTile = facing is Direction.Down or Direction.Up
                ? (X: approachLocalX + 1, Y: approachLocalY)
                : (X: approachLocalX, Y: approachLocalY + 1);
            if (!TryPlaceAtTile(chunk, "sign", signTile.X, signTile.Y, 10f, 10f, originX, originY, originPxX, originPxY, protectedZones, new List<NpcDescriptor>()))
            {
                var altTile = facing is Direction.Down or Direction.Up
                    ? (X: approachLocalX - 1, Y: approachLocalY)
                    : (X: approachLocalX, Y: approachLocalY - 1);
                TryPlaceAtTile(chunk, "sign", altTile.X, altTile.Y, 10f, 10f, originX, originY, originPxX, originPxY, protectedZones, new List<NpcDescriptor>());
            }
        }

        return interior;
    }

    // ---------------------------------------------------------------------
    // Row-planning utilities
    // ---------------------------------------------------------------------

    private static int[] DistributeGaps(int gapCount, int gapTotal, ref DeterministicStream stream)
    {
        var gaps = new int[gapCount];
        for (var i = 0; i < gapCount; i++)
        {
            gaps[i] = 1;
        }

        var remaining = gapTotal - gapCount;
        while (remaining > 0)
        {
            var candidates = new List<int>(gapCount);
            for (var i = 0; i < gapCount; i++)
            {
                if (gaps[i] < 3)
                {
                    candidates.Add(i);
                }
            }

            if (candidates.Count == 0)
            {
                break;
            }

            var chosen = candidates[stream.Range(0, candidates.Count)];
            gaps[chosen]++;
            remaining--;
        }

        return gaps;
    }

    private static void Shuffle<T>(List<T> items, ref DeterministicStream stream)
    {
        for (var i = items.Count - 1; i > 0; i--)
        {
            var j = stream.Range(0, i + 1);
            (items[i], items[j]) = (items[j], items[i]);
        }
    }

    private static int[] PickDistinctIndexes(int poolCount, int count, ref DeterministicStream stream)
    {
        var result = new int[count];
        var taken = 0;
        while (taken < count)
        {
            var candidate = stream.Range(0, poolCount);
            var duplicate = false;
            for (var i = 0; i < taken; i++)
            {
                if (result[i] == candidate)
                {
                    duplicate = true;
                    break;
                }
            }

            if (!duplicate)
            {
                result[taken++] = candidate;
            }
        }

        return result;
    }

    private static void RemoveAtSorted<T>(List<T> list, params int[] indexes)
    {
        var distinct = indexes.Distinct().OrderByDescending(i => i).ToArray();
        foreach (var index in distinct)
        {
            list.RemoveAt(index);
        }
    }

    private static void AddProtectedRect(
        List<Aabb> protectedZones,
        long originX,
        long originY,
        int localX,
        int localY,
        int widthTiles,
        int heightTiles)
    {
        if (widthTiles <= 0 || heightTiles <= 0)
        {
            return;
        }

        protectedZones.Add(new Aabb(
            (originX + localX) * 32f,
            (originY + localY) * 32f,
            widthTiles * 32f,
            heightTiles * 32f));
    }

    // ---------------------------------------------------------------------
    // Legacy (OutOfBounds) village generation
    // ---------------------------------------------------------------------

    private static void BuildLegacyVillageContent(
        ChunkDescriptor chunk,
        bool isPlazaChunk,
        long originX,
        long originY,
        long originPxX,
        long originPxY,
        List<Aabb> protectedZones,
        List<NpcDescriptor> outdoorNpcs,
        ref DeterministicStream stream)
    {
        var occupied = PickOccupiedQuadrants(isPlazaChunk, ref stream);
        var styles = PickBuildingStyles(isPlazaChunk, occupied, ref stream);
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
        var near = S(isPlazaChunk ? 24 : 27);
        var far = S(isPlazaChunk ? 39 : 36);
        var low = S(3);
        var high = S(60);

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
            new Vector2(returnX, returnY),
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
        var treeTile = S(32);
        var treeCenterX = originPxX + treeTile * 32f + 16f;
        var treeCenterY = originPxY + treeTile * 32f + 16f;
        var treeBox = new Aabb(treeCenterX - 11f, treeCenterY - 11f, 22f, 22f);
        if (!protectedZones.Any(z => z.Intersects(treeBox)))
        {
            AddDecor(chunk, "fir", treeCenterX, treeCenterY, treeBox, originX, originY, treeTile, treeTile, "plaza");
            protectedZones.Add(treeBox.Inflate(4f));
        }

        (int X, int Y, Direction Facing)[] benches =
        [
            (S(28), S(27), Direction.Down),
            (S(35), S(27), Direction.Down),
            (S(28), S(36), Direction.Up),
            (S(35), S(36), Direction.Up),
        ];
        foreach (var (bx, by, _) in benches)
        {
            TryPlaceAtTile(chunk, "bench", bx, by, 28f, 14f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs);
        }

        (int X, int Y)[] lamps = [(S(26), S(26)), (S(37), S(26)), (S(26), S(37)), (S(37), S(37))];
        foreach (var (lx, ly) in lamps)
        {
            TryPlaceAtTile(chunk, "lamp", lx, ly, 10f, 10f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs);
        }

        TryPlaceAtTile(chunk, "snowman", S(26), S(33), 18f, 16f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs);
        TryPlaceAtTile(chunk, "snowdrift", S(37), S(30), 24f, 16f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs);

        var villagerName = BuildingCatalog.PickHouseholder(ref stream);
        var villagerLocalX = S(26);
        var villagerLocalY = S(29);
        var (vx, vy) = WorldMath.TileCenterToWorld(originX + villagerLocalX, originY + villagerLocalY);
        outdoorNpcs.Add(new NpcDescriptor
        {
            NpcId = $"npc_{originX + villagerLocalX}_{originY + villagerLocalY}_plaza",
            DisplayName = villagerName.Value,
            Role = "villager",
            Position = new Vec2 { X = vx, Y = vy },
            Facing = Direction.Right,
            DialogueId = $"dlg_{originX + villagerLocalX}_{originY + villagerLocalY}_plaza",
            Gender = villagerName.Gender,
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

        (int X, int Y)[] lampSpots = [(56, 28), (70, 100), (28, 70), (100, 56)];
        foreach (var (lx, ly) in lampSpots)
        {
            var jitter = stream.Range(-S(3), S(4));
            var x = lx == 56 || lx == 70 ? lx : Math.Clamp(lx + jitter, 2, WorldMath.ChunkSizeTiles - 3);
            var y = ly == 56 || ly == 70 ? ly : Math.Clamp(ly + jitter, 2, WorldMath.ChunkSizeTiles - 3);
            TryPlaceAtTile(chunk, "lamp", x, y, 10f, 10f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs);
        }

        if (!WorldTopology.IsVillageOriginChunk(chunk.ChunkX, chunk.ChunkY))
        {
            TryPlaceAtTile(chunk, "bench", S(28), S(22), 28f, 14f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs);
            TryPlaceAtTile(chunk, "bench", S(41), S(28), 14f, 28f, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs);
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
            var near = S(isPlazaChunk ? 24 : 27);
            var far = S(isPlazaChunk ? 39 : 36);
            var outer = S(61);
            var (minX, maxX, minY, maxY) = q switch
            {
                0 => (2, near, 2, near),
                1 => (far, outer, 2, near),
                2 => (2, near, far, outer),
                _ => (far, outer, far, outer),
            };

            var attempts = (isPark ? 16 : 8) * Scale * Scale;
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
                    "bench" => (28f, 14f),
                    _ => (24f, 16f),
                };

                TryPlaceAtTile(chunk, template, tx, ty, w, h, originX, originY, originPxX, originPxY, protectedZones, outdoorNpcs);
            }
        }
    }

    // ---------------------------------------------------------------------
    // Border decor
    // ---------------------------------------------------------------------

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

            var attempts = 30 * Scale;
            for (var i = 0; i < attempts; i++)
            {
                var along = StratifiedAlong(i, attempts, ref stream);
                var depth = stream.Range(S(2), S(8));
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

            var attempts = 80 * Scale;
            for (var i = 0; i < attempts; i++)
            {
                var along = StratifiedAlong(i, attempts, ref stream);
                var depth = stream.Range(S(2), S(11));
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
        (int X, int Y)[] preferred =
        [
            (58, 58), (69, 58), (58, 69), (69, 69),
            (32, 25), (25, 33), (18, 26), (25, 18),
            (92, 20), (116, 20), (92, 38), (116, 38), (96, 30), (112, 30),
            (25, 92), (34, 101), (25, 110), (15, 101),
            (88, 96), (120, 96), (88, 108), (120, 108), (104, 100), (104, 116),
        ];
        var fallbackStart = S(4);
        var fallbackCount = S(56);
        var fallback = Enumerable.Range(fallbackStart, fallbackCount)
            .Where(value => value % 2 == 0)
            .SelectMany(x => Enumerable.Range(fallbackStart, fallbackCount).Where(value => value % 2 == 0).Select(y => (X: x, Y: y)));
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
                Gender = teacher.Gender,
            });
            return;
        }
    }

    // ---------------------------------------------------------------------
    // Decor helpers
    // ---------------------------------------------------------------------

    private static bool TryPlaceNear(
        ChunkDescriptor chunk,
        string templateId,
        int tileX,
        int tileY,
        float colliderWidth,
        float colliderHeight,
        long originX,
        long originY,
        long originPxX,
        long originPxY,
        List<Aabb> protectedZones,
        List<NpcDescriptor> outdoorNpcs,
        int maxOffset,
        int randomAttempts,
        ref DeterministicStream stream)
    {
        foreach (var (dx, dy) in DecorOffsets)
        {
            if (Math.Abs(dx) > maxOffset || Math.Abs(dy) > maxOffset)
            {
                continue;
            }

            if (TryPlaceAtTile(
                    chunk,
                    templateId,
                    tileX + dx,
                    tileY + dy,
                    colliderWidth,
                    colliderHeight,
                    originX,
                    originY,
                    originPxX,
                    originPxY,
                    protectedZones,
                    outdoorNpcs))
            {
                return true;
            }
        }

        for (var i = 0; i < randomAttempts; i++)
        {
            var dx = stream.Range(-maxOffset, maxOffset + 1);
            var dy = stream.Range(-maxOffset, maxOffset + 1);
            if (TryPlaceAtTile(
                    chunk,
                    templateId,
                    tileX + dx,
                    tileY + dy,
                    colliderWidth,
                    colliderHeight,
                    originX,
                    originY,
                    originPxX,
                    originPxY,
                    protectedZones,
                    outdoorNpcs))
            {
                return true;
            }
        }

        return false;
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
                WorldHash.Hash(chunk.WorldSeed, chunk.GeneratorVersion, chunk.ChunkX * WorldMath.ChunkSizeTiles + localX, chunk.ChunkY * WorldMath.ChunkSizeTiles + localY, (ulong)chunk.Decor.Count),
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

    private sealed record CityRowPlan(BuildingTemplate[] Templates, int[] Gaps, int SumAlong, int Length);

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
