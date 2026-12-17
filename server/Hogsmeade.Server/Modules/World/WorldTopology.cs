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
    public const int BlockSizeChunks = 3;
    public const int BlockCount = 4;
    public const int ChunkColumns = BlockCount * BlockSizeChunks;
    public const int ChunkRows = BlockSizeChunks;
    public const int ChunkCount = ChunkColumns * ChunkRows;
    public const int VillageChunkX = 0;
    public const int ChunkY = 0;
    public const float WidthPx = ChunkColumns * WorldMath.ChunkSizePx;
    public const float HeightPx = ChunkRows * WorldMath.ChunkSizePx;

    public static bool IsPlayableChunk(int chunkX, int chunkY) =>
        (uint)chunkX < ChunkColumns && (uint)chunkY < ChunkRows;

    public static int GetBlockIndex(int chunkX) =>
        WorldMath.FloorDiv(chunkX, BlockSizeChunks);

    public static bool IsVillageChunk(int chunkX, int chunkY) =>
        IsPlayableChunk(chunkX, chunkY) && GetBlockIndex(chunkX) == 0;

    public static bool IsVillageOriginChunk(int chunkX, int chunkY) =>
        chunkX == VillageChunkX && chunkY == ChunkY;

    public static WorldChunkKind GetChunkKind(int chunkX, int chunkY)
    {
        if (!IsPlayableChunk(chunkX, chunkY)) return WorldChunkKind.OutOfBounds;
        return GetBlockIndex(chunkX) switch
        {
            0 => WorldChunkKind.Village,
            1 => WorldChunkKind.Forest,
            2 => WorldChunkKind.CastleRuins,
            3 => WorldChunkKind.Forest,
            _ => WorldChunkKind.OutOfBounds,
        };
    }

    public static Vector2 GetVillageSpawnPoint()
    {
        var (originX, originY) = WorldMath.ChunkOriginTile(VillageChunkX, ChunkY);
        var (x, y) = WorldMath.TileCenterToWorld(originX + 26, originY + 32);
        return new Vector2(x, y);
    }

    public static Vector2 NormalizeOutdoorPosition(
        Vector2 position,
        float radius = WorldCollision.DefaultPlayerRadiusPx)
    {
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y))
        {
            return GetVillageSpawnPoint();
        }

        var inset = Math.Clamp(float.IsFinite(radius) ? Math.Max(1f, radius) + 1f : 11f, 1f, WorldMath.ChunkSizePx * 0.25f);
        var y = Math.Clamp(position.Y, inset, HeightPx - inset);
        var localY = y - MathF.Floor(y / WorldMath.ChunkSizePx) * WorldMath.ChunkSizePx;
        var canWrap = localY >= WorldMath.RoadStartTile * WorldMath.TileSizePx + inset
            && localY <= WorldMath.RoadEndTileExclusive * WorldMath.TileSizePx - inset;
        var x = position.X;

        if (canWrap)
        {
            if (x < 0f || x >= WidthPx)
            {
                x %= WidthPx;
                if (x < 0f) x += WidthPx;
                if (x >= WidthPx) x = 0f;
            }
        }
        else
        {
            x = Math.Clamp(x, inset, WidthPx - inset);
        }

        return new Vector2(x, y);
    }

    public static Vector2 DeltaBetween(Vector2 start, Vector2 end)
    {
        var dx = end.X - start.X;
        if (dx > WidthPx * 0.5f) dx -= WidthPx;
        else if (dx < -WidthPx * 0.5f) dx += WidthPx;
        return new Vector2(dx, end.Y - start.Y);
    }
}
