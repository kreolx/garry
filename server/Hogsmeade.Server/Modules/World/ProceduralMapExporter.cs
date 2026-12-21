using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hogsmeade.Contracts.Protocol;

namespace Hogsmeade.Server.Modules.World;

public sealed record ProceduralMapExportSummary(
    int ChunkCount,
    int BuildingCount,
    int DecorCount,
    int PathCount,
    int NpcCount);

public static class ProceduralMapExporter
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static CustomWorldMap Export(long worldSeed, uint generatorVersion)
    {
        var generator = new ChunkGenerator();
        var map = new CustomWorldMap
        {
            Version = 1,
            Enabled = true,
        };

        for (var chunkY = WorldTopology.ChunkMinY; chunkY <= WorldTopology.ChunkMaxY; chunkY++)
        {
            for (var chunkX = WorldTopology.ChunkMinX; chunkX <= WorldTopology.ChunkMaxX; chunkX++)
            {
                if (!WorldTopology.IsPlayableChunk(chunkX, chunkY))
                {
                    continue;
                }

                var descriptor = generator.Generate(worldSeed, generatorVersion, chunkX, chunkY);
                var customChunk = new CustomChunk();

                foreach (var building in descriptor.Buildings)
                {
                    DoorDescriptor? door = null;
                    foreach (var candidate in descriptor.Doors)
                    {
                        if (candidate.BuildingId == building.BuildingId)
                        {
                            door = candidate;
                            break;
                        }
                    }

                    customChunk.Buildings.Add(new CustomBuilding
                    {
                        Template = StyleToTemplate(building.Style),
                        Variant = building.TemplateVariant,
                        X = PxToBuildingTile(building.Footprint.X),
                        Y = PxToBuildingTile(building.Footprint.Y),
                        Facing = DirectionToFacing(door?.Facing ?? Direction.Down),
                        Name = string.IsNullOrWhiteSpace(building.DisplayName) ? null : building.DisplayName,
                    });
                }

                foreach (var decor in descriptor.Decor)
                {
                    var tileX = PxToTileFloor(decor.Position.X);
                    var tileY = PxToTileFloor(decor.Position.Y);
                    if (string.Equals(decor.TemplateId, "path", StringComparison.OrdinalIgnoreCase))
                    {
                        customChunk.Paths.Add(new CustomPath { X = tileX, Y = tileY });
                    }
                    else
                    {
                        customChunk.Decor.Add(new CustomDecor
                        {
                            Template = decor.TemplateId,
                            X = tileX,
                            Y = tileY,
                        });
                    }
                }

                foreach (var npc in descriptor.Npcs)
                {
                    if (string.Equals(npc.Role, "spell_teacher", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    customChunk.Npcs.Add(new CustomNpc
                    {
                        Role = string.IsNullOrWhiteSpace(npc.Role) ? "villager" : npc.Role.Trim().ToLowerInvariant(),
                        Name = string.IsNullOrWhiteSpace(npc.DisplayName) ? null : npc.DisplayName,
                        X = PxToTileFloor(npc.Position.X),
                        Y = PxToTileFloor(npc.Position.Y),
                        Facing = DirectionToFacing(npc.Facing),
                        Gender = GenderToJson(npc.Gender),
                    });
                }

                map.Chunks[CustomWorldMap.ResolveChunkKey(chunkX, chunkY)] = customChunk;
            }
        }

        return map;
    }

    public static string Serialize(CustomWorldMap map) =>
        JsonSerializer.Serialize(map, SerializerOptions);

    public static ProceduralMapExportSummary ExportToFile(long worldSeed, uint generatorVersion, string path)
    {
        var map = Export(worldSeed, generatorVersion);
        var json = Serialize(map);
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(fullPath, json, new UTF8Encoding(false));

        var buildingCount = 0;
        var decorCount = 0;
        var pathCount = 0;
        var npcCount = 0;
        foreach (var chunk in map.Chunks.Values)
        {
            buildingCount += chunk.Buildings.Count;
            decorCount += chunk.Decor.Count;
            pathCount += chunk.Paths.Count;
            npcCount += chunk.Npcs.Count;
        }

        return new ProceduralMapExportSummary(
            map.Chunks.Count,
            buildingCount,
            decorCount,
            pathCount,
            npcCount);
    }

    private static string StyleToTemplate(BuildingStyle style) => style switch
    {
        BuildingStyle.House => "house",
        BuildingStyle.Inn => "inn",
        BuildingStyle.Shop => "shop",
        _ => "house",
    };

    private static string DirectionToFacing(Direction facing) => facing switch
    {
        Direction.Up => "up",
        Direction.Left => "left",
        Direction.Right => "right",
        _ => "down",
    };

    private static string? GenderToJson(NpcGender gender) => gender switch
    {
        NpcGender.Female => "female",
        NpcGender.Male => "male",
        _ => null,
    };

    private static int PxToBuildingTile(float px)
    {
        var raw = px / WorldMath.TileSizePx;
        var rounded = MathF.Round(raw);
        if (MathF.Abs(raw - rounded) < 0.001f)
        {
            return (int)rounded;
        }

        return WorldMath.FloorToInt(raw);
    }

    private static int PxToTileFloor(float px) =>
        WorldMath.FloorToInt(px / (float)WorldMath.TileSizePx);
}
