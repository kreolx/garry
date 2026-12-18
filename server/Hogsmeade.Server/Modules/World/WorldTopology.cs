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
    public const int ChunkCount = 45;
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
        "...CCC...", // y = -4
        "...FCF...", // y = -3
        "...CCF...", // y = -2
        "FCFVVVFCF", // y = -1
        "FCFVVVCFF", // y = 0
        "FFCVVVFCC", // y = 1
        "...FFF...", // y = 2
        "...CCC...", // y = 3
        "...CCC...", // y = 4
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
        if (!IsPlayableChunk(chunkX, chunkY) || IsVillageChunk(chunkX, chunkY))
        {
            return false;
        }

        var verticalEdge = (chunkY == ChunkMinY || chunkY == ChunkMaxY) && chunkX >= -1 && chunkX <= 1;
        var horizontalEdge = (chunkX == ChunkMinX || chunkX == ChunkMaxX) && chunkY >= -1 && chunkY <= 1;
        return verticalEdge || horizontalEdge;
    }

    public static bool IsHubChunk(int chunkX, int chunkY) =>
        chunkX == VillageChunkX && chunkY == ChunkY;

    public static Vector2 GetVillageSpawnPoint()
    {
        var (originX, originY) = WorldMath.ChunkOriginTile(VillageChunkX, ChunkY);
        var (x, y) = WorldMath.TileCenterToWorld(originX + 26, originY + 32);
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
        var chunkSize = WorldMath.ChunkSizePx;
        var sourceLeft = sourceX * chunkSize;
        var sourceTop = sourceY * chunkSize;
        var sourceRight = sourceLeft + chunkSize;
        var sourceBottom = sourceTop + chunkSize;

        if (IsTeleportChunk(sourceX, sourceY))
        {
            if (candidate.X < sourceLeft)
            {
                var t = Math.Clamp((candidate.Y - sourceTop) / chunkSize, 0f, 1f);
                var mappedY = inset + t * (chunkSize - 2f * inset);
                return new Vector2(inset, mappedY);
            }

            if (candidate.X >= sourceRight)
            {
                var t = Math.Clamp((candidate.Y - sourceTop) / chunkSize, 0f, 1f);
                var mappedY = inset + t * (chunkSize - 2f * inset);
                return new Vector2(chunkSize - inset, mappedY);
            }

            var tSouth = Math.Clamp((candidate.X - sourceLeft) / chunkSize, 0f, 1f);
            var mappedX = inset + tSouth * (chunkSize - 2f * inset);
            return candidate.Y < sourceTop
                ? new Vector2(mappedX, inset)
                : new Vector2(mappedX, chunkSize - inset);
        }

        var clampedX = Math.Clamp(candidate.X, sourceLeft + inset, sourceRight - inset);
        var clampedY = Math.Clamp(candidate.Y, sourceTop + inset, sourceBottom - inset);
        return new Vector2(clampedX, clampedY);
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
}
