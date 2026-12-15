using Hogsmeade.Contracts;
using Hogsmeade.Contracts.Protocol;

namespace Hogsmeade.Server.Modules.World;

public static class WorldMath
{
    public const int ChunkSizeTiles = ProtocolConstants.ChunkSizeTiles;
    public const int TileSizePx = ProtocolConstants.TileSizePixels;
    public const int DistrictSizeChunks = ProtocolConstants.DistrictSizeChunks;
    public const int RoadWidthTiles = 4;
    public const int RoadStartTile = (ChunkSizeTiles - RoadWidthTiles) / 2;
    public const int RoadEndTileExclusive = RoadStartTile + RoadWidthTiles;
    public const float ChunkSizePx = ChunkSizeTiles * TileSizePx;
    public const float RoadCenterPx = ChunkSizePx / 2f;

    public static int FloorDiv(int value, int divisor)
    {
        if (divisor <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(divisor), "Divisor must be positive.");
        }

        var quotient = value / divisor;
        return value % divisor < 0 ? quotient - 1 : quotient;
    }

    public static int FloorMod(int value, int divisor)
    {
        if (divisor <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(divisor), "Divisor must be positive.");
        }

        var remainder = value % divisor;
        return remainder < 0 ? remainder + divisor : remainder;
    }

    public static int FloorToInt(double value)
    {
        var floored = Math.Floor(value);
        if (floored <= int.MinValue)
        {
            return int.MinValue;
        }

        if (floored >= int.MaxValue)
        {
            return int.MaxValue;
        }

        return (int)floored;
    }

    public static (int ChunkX, int ChunkY) ChunkFromTile(int tileX, int tileY) =>
        (FloorDiv(tileX, ChunkSizeTiles), FloorDiv(tileY, ChunkSizeTiles));

    public static (int ChunkX, int ChunkY) ChunkFromWorld(float worldX, float worldY) =>
        ChunkFromTile(FloorToInt(worldX / TileSizePx), FloorToInt(worldY / TileSizePx));

    public static (int LocalX, int LocalY) LocalTileFromGlobal(int globalTileX, int globalTileY) =>
        (FloorMod(globalTileX, ChunkSizeTiles), FloorMod(globalTileY, ChunkSizeTiles));

    public static (long OriginTileX, long OriginTileY) ChunkOriginTile(int chunkX, int chunkY) =>
        ((long)chunkX * ChunkSizeTiles, (long)chunkY * ChunkSizeTiles);

    public static (float X, float Y) TileCenterToWorld(long globalTileX, long globalTileY) =>
        (globalTileX * TileSizePx + TileSizePx / 2f, globalTileY * TileSizePx + TileSizePx / 2f);

    public static DistrictKey DistrictFromChunk(int chunkX, int chunkY) =>
        new(FloorDiv(chunkX, DistrictSizeChunks), FloorDiv(chunkY, DistrictSizeChunks));

    public static DistrictKey DistrictFromWorld(float worldX, float worldY)
    {
        var (chunkX, chunkY) = ChunkFromWorld(worldX, worldY);
        return DistrictFromChunk(chunkX, chunkY);
    }

    public static (int ChunkX, int ChunkY) DistrictOriginChunk(DistrictKey district) =>
        (unchecked(district.X * DistrictSizeChunks), unchecked(district.Y * DistrictSizeChunks));

    public static bool IsDistrictOriginChunk(int chunkX, int chunkY) =>
        FloorMod(chunkX, DistrictSizeChunks) == 0 && FloorMod(chunkY, DistrictSizeChunks) == 0;

    public static bool IsInsideChunkLocal(int localX, int localY) =>
        (uint)localX < ChunkSizeTiles && (uint)localY < ChunkSizeTiles;

    public static bool IsRoadAxisTile(int localCoordinate) =>
        localCoordinate >= RoadStartTile && localCoordinate < RoadEndTileExclusive;

    public static bool IsRoadLocalTile(int localX, int localY) =>
        IsRoadAxisTile(localX) || IsRoadAxisTile(localY);

    public static bool IsRoadGlobalTile(int chunkX, int chunkY, long globalTileX, long globalTileY)
    {
        var (originX, originY) = ChunkOriginTile(chunkX, chunkY);
        var localX = globalTileX - originX;
        var localY = globalTileY - originY;
        return (localX >= RoadStartTile && localX < RoadEndTileExclusive) ||
               (localY >= RoadStartTile && localY < RoadEndTileExclusive);
    }

    public static bool IsRoadTileAtWorld(float worldX, float worldY)
    {
        var tileX = FloorToInt(worldX / TileSizePx);
        var tileY = FloorToInt(worldY / TileSizePx);
        var (chunkX, chunkY) = ChunkFromTile(tileX, tileY);
        return IsRoadGlobalTile(chunkX, chunkY, tileX, tileY);
    }

    public static (int Dx, int Dy) ApproachOffset(Direction facing) => facing switch
    {
        Direction.Down => (0, 1),
        Direction.Up => (0, -1),
        Direction.Left => (-1, 0),
        Direction.Right => (1, 0),
        _ => throw new ArgumentOutOfRangeException(nameof(facing), facing, "A concrete cardinal direction is required."),
    };

    public static Direction Opposite(Direction facing) => facing switch
    {
        Direction.Down => Direction.Up,
        Direction.Up => Direction.Down,
        Direction.Left => Direction.Right,
        Direction.Right => Direction.Left,
        _ => Direction.Unspecified,
    };
}
