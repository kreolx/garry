using Hogsmeade.Contracts.Protocol;

namespace Hogsmeade.Server.Modules.World;

public static class SnowRules
{
    public static bool IsSnowEligibleTile(ChunkDescriptor chunk, int localTileX, int localTileY)
    {
        if (!WorldMath.IsInsideChunkLocal(localTileX, localTileY) || WorldMath.IsRoadLocalTile(localTileX, localTileY))
        {
            return false;
        }

        if (IsPathDecorTile(chunk, localTileX, localTileY))
        {
            return false;
        }

        var (originX, originY) = WorldMath.ChunkOriginTile(chunk.ChunkX, chunk.ChunkY);
        var globalX = originX + localTileX;
        var globalY = originY + localTileY;
        var (centerX, centerY) = WorldMath.TileCenterToWorld(globalX, globalY);

        foreach (var building in chunk.Buildings)
        {
            if (Aabb.FromRect(building.Footprint).Contains(centerX, centerY))
            {
                return false;
            }
        }

        foreach (var door in chunk.Doors)
        {
            if (door.ApproachTile.X == globalX && door.ApproachTile.Y == globalY)
            {
                return false;
            }
        }

        var tileBox = Aabb.FromTile(globalX, globalY).Inflate(-2f);
        foreach (var collision in chunk.Collisions)
        {
            if (Aabb.FromRect(collision.Bounds).Intersects(tileBox))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsPathDecorTile(ChunkDescriptor chunk, int localTileX, int localTileY)
    {
        if (chunk.Decor is null || chunk.Decor.Count == 0)
        {
            return false;
        }

        var originPxX = chunk.ChunkX * (double)WorldMath.ChunkSizePx;
        var originPxY = chunk.ChunkY * (double)WorldMath.ChunkSizePx;
        foreach (var decor in chunk.Decor)
        {
            if (!string.Equals(decor.TemplateId, "path", StringComparison.Ordinal))
            {
                continue;
            }

            var position = decor.Position;
            if (position is null)
            {
                continue;
            }

            var tileX = WorldMath.FloorToInt((position.X - originPxX) / WorldMath.TileSizePx);
            var tileY = WorldMath.FloorToInt((position.Y - originPxY) / WorldMath.TileSizePx);
            if (tileX == localTileX && tileY == localTileY)
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsSnowEligibleGlobalTile(ChunkDescriptor chunk, long globalTileX, long globalTileY)
    {
        var (originX, originY) = WorldMath.ChunkOriginTile(chunk.ChunkX, chunk.ChunkY);
        var localX = globalTileX - originX;
        var localY = globalTileY - originY;
        if (localX is < int.MinValue or > int.MaxValue || localY is < int.MinValue or > int.MaxValue)
        {
            return false;
        }

        return IsSnowEligibleTile(chunk, (int)localX, (int)localY);
    }

    public static SnowTileState GetBaseSnowState(ChunkDescriptor chunk, int localTileX, int localTileY) =>
        IsSnowEligibleTile(chunk, localTileX, localTileY) ? SnowTileState.Deep : SnowTileState.Cleared;

    public static SnowTileState ResolveSnowState(ChunkDescriptor chunk, int localTileX, int localTileY, long nowUnixMs)
    {
        foreach (var delta in chunk.SnowDeltas)
        {
            if (BelongsToChunk(delta, chunk.ChunkX, chunk.ChunkY)
                && delta.Tile.X == localTileX
                && delta.Tile.Y == localTileY)
            {
                if (delta.RestoreAfterUnixMs > 0 && nowUnixMs >= delta.RestoreAfterUnixMs)
                {
                    break;
                }

                return delta.State;
            }
        }

        return GetBaseSnowState(chunk, localTileX, localTileY);
    }

    public static ChunkDescriptor WithSnowDeltas(ChunkDescriptor baseChunk, IEnumerable<SnowDelta> deltas)
    {
        var merged = baseChunk.Clone();
        merged.SnowDeltas.Clear();

        var valid = deltas
            .Where(d => BelongsToChunk(d, baseChunk.ChunkX, baseChunk.ChunkY)
                        && WorldMath.IsInsideChunkLocal(d.Tile.X, d.Tile.Y) &&
                        d.ClearedPermyriad is >= 0 and <= 10000 &&
                        IsSnowEligibleTile(baseChunk, d.Tile.X, d.Tile.Y))
            .GroupBy(d => (d.Tile.X, d.Tile.Y))
            .Select(g => g.Last())
            .OrderBy(d => d.Tile.Y)
            .ThenBy(d => d.Tile.X);

        foreach (var delta in valid)
        {
            var clone = delta.Clone();
            clone.ChunkX = baseChunk.ChunkX;
            clone.ChunkY = baseChunk.ChunkY;
            merged.SnowDeltas.Add(clone);
        }

        return merged;
    }

    public static bool BelongsToChunk(SnowDelta delta, int chunkX, int chunkY) =>
        (!delta.HasChunkX || delta.ChunkX == chunkX) && (!delta.HasChunkY || delta.ChunkY == chunkY);
}
