using System.Numerics;

namespace Hogsmeade.Server.Modules.World;

public enum WorldChunkKind
{
    OutOfBounds = 0,
    Village = 1,
    Forest = 2,
    CastleRuins = 3,
}

public static class WorldTopology
{
    public const int ChunkMinX = -4;
    public const int ChunkMaxX = 4;
    public const int ChunkMinY = -4;
    public const int ChunkMaxY = 4;
    public const int ChunkColumns = ChunkMaxX - ChunkMinX + 1;
    public const int ChunkRows = ChunkMaxY - ChunkMinY + 1;
    public const int ChunkCount = 81;
    public const int VillageChunkX = 0;
    public const int ChunkY = 0;
    public const float WidthPx = ChunkColumns * WorldMath.ChunkSizePx;
    public const float HeightPx = ChunkRows * WorldMath.ChunkSizePx;
    public const float WorldMinX = ChunkMinX * WorldMath.ChunkSizePx;
    public const float WorldMinY = ChunkMinY * WorldMath.ChunkSizePx;
    public const float WorldMaxX = (ChunkMaxX + 1) * WorldMath.ChunkSizePx;
    public const float WorldMaxY = (ChunkMaxY + 1) * WorldMath.ChunkSizePx;

    private const char VoidTile = '.';
    private const char VillageTile = 'V';
    private const char ForestTile = 'F';
    private const char CastleRuinsTile = 'C';
    private const char InvalidTile = '\0';

    // Layout rows are ordered by y = ChunkMinY (top) .. ChunkMaxY (bottom),
    // each string covers x = ChunkMinX (left) .. ChunkMaxX (right).
    private static readonly string[] LayoutRows =
    [
        "FFFCCCFFF", // y = -4
        "FFFFCFFFF", // y = -3
        "FFFCCFFFF", // y = -2
        "FCFVVVFCF", // y = -1
        "FCFVVVCFF", // y = 0
        "FFCVVVFCC", // y = 1
        "FFFFFFFFF", // y = 2
        "FFFCCCFFF", // y = 3
        "FFFCCCFFF", // y = 4
    ];

    public static bool IsPlayableChunk(int chunkX, int chunkY)
    {
        var tile = GetLayoutTile(chunkX, chunkY);
        return tile != InvalidTile && tile != VoidTile;
    }

    public static bool IsVillageChunk(int chunkX, int chunkY) =>
        GetChunkKind(chunkX, chunkY) == WorldChunkKind.Village;

    public static bool IsVillageOriginChunk(int chunkX, int chunkY) =>
        chunkX == VillageChunkX && chunkY == ChunkY;

    public static WorldChunkKind GetChunkKind(int chunkX, int chunkY) => GetLayoutTile(chunkX, chunkY) switch
    {
        VillageTile => WorldChunkKind.Village,
        ForestTile => WorldChunkKind.Forest,
        CastleRuinsTile => WorldChunkKind.CastleRuins,
        _ => WorldChunkKind.OutOfBounds,
    };

    public static bool IsTeleportChunk(int chunkX, int chunkY)
    {
        if (!IsPlayableChunk(chunkX, chunkY))
        {
            return false;
        }

        return chunkX == ChunkMinX || chunkX == ChunkMaxX || chunkY == ChunkMinY || chunkY == ChunkMaxY;
    }

    public static bool IsHubChunk(int chunkX, int chunkY) =>
        chunkX == VillageChunkX && chunkY == ChunkY;

    public static Vector2 GetVillageSpawnPoint()
    {
        var (originX, originY) = WorldMath.ChunkOriginTile(VillageChunkX, ChunkY);
        var (x, y) = WorldMath.TileCenterToWorld(originX + 52, originY + 64);
        return new Vector2(x, y);
    }

    public static Vector2 ResolveOutdoorPosition(
        Vector2 previous,
        Vector2 candidate,
        float radius = WorldCollision.DefaultPlayerRadiusPx)
    {
        var candidateFinite = float.IsFinite(candidate.X) && float.IsFinite(candidate.Y);
        var previousFinite = float.IsFinite(previous.X) && float.IsFinite(previous.Y);

        if (!candidateFinite)
        {
            return previousFinite ? previous : GetVillageSpawnPoint();
        }

        var (candidateChunkX, candidateChunkY) = WorldMath.ChunkFromWorld(candidate.X, candidate.Y);
        if (IsPlayableChunk(candidateChunkX, candidateChunkY))
        {
            return candidate;
        }

        if (!previousFinite)
        {
            return GetVillageSpawnPoint();
        }

        var (sourceX, sourceY) = WorldMath.ChunkFromWorld(previous.X, previous.Y);
        if (!IsPlayableChunk(sourceX, sourceY))
        {
            return GetVillageSpawnPoint();
        }

        var inset = ComputeInset(radius);

        if (IsTeleportChunk(sourceX, sourceY))
        {
            var wrappedX = WrapCoordinate(candidate.X, WorldMinX, WidthPx);
            var wrappedY = WrapCoordinate(candidate.Y, WorldMinY, HeightPx);
            var clampedX = Math.Clamp(wrappedX, WorldMinX + inset, WorldMaxX - inset);
            var clampedY = Math.Clamp(wrappedY, WorldMinY + inset, WorldMaxY - inset);
            return new Vector2(clampedX, clampedY);
        }

        var chunkSize = WorldMath.ChunkSizePx;
        var sourceLeft = sourceX * chunkSize;
        var sourceTop = sourceY * chunkSize;
        var sourceRight = sourceLeft + chunkSize;
        var sourceBottom = sourceTop + chunkSize;
        var boundedX = Math.Clamp(candidate.X, sourceLeft + inset, sourceRight - inset);
        var boundedY = Math.Clamp(candidate.Y, sourceTop + inset, sourceBottom - inset);
        return new Vector2(boundedX, boundedY);
    }

    public static Vector2 NormalizeOutdoorPosition(
        Vector2 position,
        float radius = WorldCollision.DefaultPlayerRadiusPx,
        Vector2? previous = null)
    {
        if (previous.HasValue)
        {
            return ResolveOutdoorPosition(previous.Value, position, radius);
        }

        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y))
        {
            return GetVillageSpawnPoint();
        }

        var (chunkX, chunkY) = WorldMath.ChunkFromWorld(position.X, position.Y);
        if (IsPlayableChunk(chunkX, chunkY))
        {
            return position;
        }

        var inset = ComputeInset(radius);
        var bestX = VillageChunkX;
        var bestY = ChunkY;
        var bestDistanceSquared = float.PositiveInfinity;
        for (var y = ChunkMinY; y <= ChunkMaxY; y++)
        {
            for (var x = ChunkMinX; x <= ChunkMaxX; x++)
            {
                if (!IsPlayableChunk(x, y))
                {
                    continue;
                }

                var left = x * WorldMath.ChunkSizePx;
                var top = y * WorldMath.ChunkSizePx;
                var right = left + WorldMath.ChunkSizePx;
                var bottom = top + WorldMath.ChunkSizePx;
                var dx = position.X < left ? left - position.X : position.X > right ? position.X - right : 0f;
                var dy = position.Y < top ? top - position.Y : position.Y > bottom ? position.Y - bottom : 0f;
                var distanceSquared = dx * dx + dy * dy;
                if (distanceSquared < bestDistanceSquared)
                {
                    bestDistanceSquared = distanceSquared;
                    bestX = x;
                    bestY = y;
                }
            }
        }

        var bestLeft = bestX * WorldMath.ChunkSizePx;
        var bestTop = bestY * WorldMath.ChunkSizePx;
        var clampedX = Math.Clamp(position.X, bestLeft + inset, bestLeft + WorldMath.ChunkSizePx - inset);
        var clampedY = Math.Clamp(position.Y, bestTop + inset, bestTop + WorldMath.ChunkSizePx - inset);
        return new Vector2(clampedX, clampedY);
    }

    public static Vector2 DeltaBetween(Vector2 start, Vector2 end) => end - start;

    private static char GetLayoutTile(int chunkX, int chunkY)
    {
        if (chunkX < ChunkMinX || chunkX > ChunkMaxX || chunkY < ChunkMinY || chunkY > ChunkMaxY)
        {
            return InvalidTile;
        }

        var row = LayoutRows[chunkY - ChunkMinY];
        var column = chunkX - ChunkMinX;
        return column < row.Length ? row[column] : InvalidTile;
    }

    private static float ComputeInset(float radius) =>
        Math.Clamp(
            float.IsFinite(radius) ? Math.Max(1f, radius) + 1f : 11f,
            1f,
            WorldMath.ChunkSizePx * 0.25f);

    private static float WrapCoordinate(float value, float min, float span)
    {
        var offset = ((double)value - min) % span;
        if (offset < 0d)
        {
            offset += span;
        }

        return (float)(min + offset);
    }
}
