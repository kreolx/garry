using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace Hogsmeade.Server.Modules.World;

public sealed class CustomWorldMap
{
    public int Version { get; set; } = 1;
    public bool Enabled { get; set; }
    public Dictionary<string, CustomChunk> Chunks { get; set; } = new();

    [JsonIgnore]
    public bool IsEmpty => Chunks.Count == 0;

    public static string ResolveChunkKey(int chunkX, int chunkY) => $"{chunkX},{chunkY}";

    public bool ContainsChunk(int chunkX, int chunkY) =>
        Enabled && Chunks.ContainsKey(ResolveChunkKey(chunkX, chunkY));

    public bool TryGetChunk(int chunkX, int chunkY, out CustomChunk chunk)
    {
        chunk = null!;
        if (!Enabled)
        {
            return false;
        }

        if (!Chunks.TryGetValue(ResolveChunkKey(chunkX, chunkY), out var found) || found is null)
        {
            return false;
        }

        chunk = found;
        return true;
    }

    public bool IsTeacherExplicitlyPlaced(string teacherId)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(teacherId) || Chunks is null)
        {
            return false;
        }

        var target = teacherId.Trim();
        foreach (var chunk in Chunks.Values)
        {
            if (chunk is null)
            {
                continue;
            }

            if (chunk.Npcs is not null)
            {
                foreach (var npc in chunk.Npcs)
                {
                    if (npc is null)
                    {
                        continue;
                    }

                    if (MatchesExplicitTeacher(npc.Role, npc.DialogueId, target))
                    {
                        return true;
                    }
                }
            }

            if (chunk.Buildings is null)
            {
                continue;
            }

            foreach (var building in chunk.Buildings)
            {
                if (building?.Npcs is null)
                {
                    continue;
                }

                foreach (var npc in building.Npcs)
                {
                    if (npc is null)
                    {
                        continue;
                    }

                    if (MatchesExplicitTeacher(npc.Role, npc.DialogueId, target))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool MatchesExplicitTeacher(string? role, string? dialogueId, string targetTeacherId)
    {
        if (!string.Equals(role?.Trim(), "spell_teacher", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var id = dialogueId?.Trim();
        return !string.IsNullOrEmpty(id) && string.Equals(id, targetTeacherId, StringComparison.Ordinal);
    }

    internal static CustomWorldMap Empty() => new()
    {
        Version = 1,
        Enabled = false,
        Chunks = new Dictionary<string, CustomChunk>(),
    };
}

public sealed class CustomChunk
{
    public List<CustomBuilding> Buildings { get; set; } = new();
    public List<CustomDecor> Decor { get; set; } = new();
    public List<CustomPath> Paths { get; set; } = new();
    public List<CustomNpc> Npcs { get; set; } = new();
}

public sealed class CustomBuilding
{
    public string Template { get; set; } = string.Empty;
    public int Variant { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public string Facing { get; set; } = string.Empty;
    public string? Name { get; set; }
    public List<CustomInteriorNpc> Npcs { get; set; } = new();
}

public sealed class CustomInteriorNpc
{
    public string Role { get; set; } = "spell_teacher";
    public string? Name { get; set; }
    public string? DialogueId { get; set; }
    public string? Gender { get; set; }
}

public sealed class CustomDecor
{
    public string Template { get; set; } = string.Empty;
    public int X { get; set; }
    public int Y { get; set; }
}

public sealed class CustomPath
{
    public int X { get; set; }
    public int Y { get; set; }
}

public sealed class CustomNpc
{
    public string Role { get; set; } = "villager";
    public string? Name { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public string? Facing { get; set; }
    public string? DialogueId { get; set; }
    public string? Gender { get; set; }
}

public static class CustomWorldMapLoader
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static CustomWorldMap Load(string? configuredPath, ILogger? logger = null, string? baseDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            return CustomWorldMap.Empty();
        }

        string fullPath;
        try
        {
            var baseDir = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
            fullPath = Path.IsPathRooted(configuredPath)
                ? configuredPath
                : Path.GetFullPath(Path.Combine(baseDir, configuredPath));
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Failed to resolve custom world map path '{Path}'; using procedural generation.", configuredPath);
            return CustomWorldMap.Empty();
        }

        if (!File.Exists(fullPath))
        {
            logger?.LogWarning("Custom world map file not found at '{Path}'; using procedural generation.", fullPath);
            return CustomWorldMap.Empty();
        }

        try
        {
            var json = File.ReadAllText(fullPath);
            var map = Parse(json, logger);
            if (map.Enabled)
            {
                logger?.LogInformation(
                    "Loaded custom world map '{Path}' with {ChunkCount} chunk override(s).",
                    fullPath,
                    map.Chunks.Count);
            }

            return map;
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Failed to read custom world map '{Path}'; using procedural generation.", fullPath);
            return CustomWorldMap.Empty();
        }
    }

    public static CustomWorldMap Parse(string json, ILogger? logger = null)
    {
        CustomWorldMap? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<CustomWorldMap>(json, SerializerOptions);
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Failed to parse custom world map; using procedural generation.");
            return CustomWorldMap.Empty();
        }

        if (parsed is null)
        {
            logger?.LogError("Custom world map JSON produced an empty document; using procedural generation.");
            return CustomWorldMap.Empty();
        }

        if (parsed.Version != 1)
        {
            logger?.LogError(
                "Unsupported custom world map version {Version}; expected version 1. Using procedural generation.",
                parsed.Version);
            return CustomWorldMap.Empty();
        }

        var normalizedChunks = new Dictionary<string, CustomChunk>();
        if (parsed.Chunks is not null)
        {
            foreach (var (rawKey, rawChunk) in parsed.Chunks)
            {
                if (!TryParseChunkKey(rawKey, out var chunkX, out var chunkY))
                {
                    logger?.LogWarning("Ignoring custom map chunk with invalid key '{Key}'.", rawKey);
                    continue;
                }

                if (rawChunk is null)
                {
                    continue;
                }

                NormalizeChunk(rawChunk);
                var canonicalKey = CustomWorldMap.ResolveChunkKey(chunkX, chunkY);
                if (normalizedChunks.ContainsKey(canonicalKey))
                {
                    logger?.LogWarning("Duplicate custom map chunk key '{Key}'; using the last entry.", canonicalKey);
                }

                normalizedChunks[canonicalKey] = rawChunk;
            }
        }

        parsed.Chunks = normalizedChunks;
        if (!parsed.Enabled)
        {
            logger?.LogWarning("Custom world map is disabled; using procedural generation.");
        }

        return parsed;
    }

    private static void NormalizeChunk(CustomChunk chunk)
    {
        if (chunk.Buildings is null)
        {
            chunk.Buildings = new List<CustomBuilding>();
        }
        else
        {
            chunk.Buildings.RemoveAll(building => building is null);
            foreach (var building in chunk.Buildings)
            {
                if (building is null)
                {
                    continue;
                }

                if (building.Npcs is null)
                {
                    building.Npcs = new List<CustomInteriorNpc>();
                }
                else
                {
                    building.Npcs.RemoveAll(npc => npc is null);
                }
            }
        }

        if (chunk.Decor is null)
        {
            chunk.Decor = new List<CustomDecor>();
        }
        else
        {
            chunk.Decor.RemoveAll(decor => decor is null);
        }

        if (chunk.Paths is null)
        {
            chunk.Paths = new List<CustomPath>();
        }
        else
        {
            chunk.Paths.RemoveAll(path => path is null);
        }

        if (chunk.Npcs is null)
        {
            chunk.Npcs = new List<CustomNpc>();
        }
        else
        {
            chunk.Npcs.RemoveAll(npc => npc is null);
        }
    }

    private static bool TryParseChunkKey(string? key, out int chunkX, out int chunkY)
    {
        chunkX = 0;
        chunkY = 0;
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        var parts = key.Split(',');
        if (parts.Length != 2)
        {
            return false;
        }

        return int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out chunkX)
               && int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out chunkY);
    }
}
