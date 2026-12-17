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
    public const int ChunkCount = 4;
    public const int VillageChunkX = 0;
    public const int ForestChunkX = 1;
    public const int CastleChunkX = 2;
    public const int ReturnForestChunkX = 3;
    public const int ChunkY = 0;
    public const float WidthPx = ChunkCount * WorldMath.ChunkSizePx;

    public static bool IsPlayableChunk(int chunkX, int chunkY) =>
        chunkY == ChunkY && chunkX >= 0 && chunkX < ChunkCount;

    public static WorldChunkKind GetChunkKind(int chunkX, int chunkY)
    {
        if (!IsPlayableChunk(chunkX, chunkY)) return WorldChunkKind.OutOfBounds;
        return chunkX switch
        {
            VillageChunkX => WorldChunkKind.Village,
            ForestChunkX => WorldChunkKind.Forest,
            CastleChunkX => WorldChunkKind.CastleRuins,
            ReturnForestChunkX => WorldChunkKind.Forest,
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
        var y = Math.Clamp(position.Y, inset, WorldMath.ChunkSizePx - inset);
        var canWrap = y >= WorldMath.RoadStartTile * WorldMath.TileSizePx + inset
            && y <= WorldMath.RoadEndTileExclusive * WorldMath.TileSizePx - inset;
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
