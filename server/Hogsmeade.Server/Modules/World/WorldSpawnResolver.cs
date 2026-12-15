using System.Numerics;
using Hogsmeade.Contracts.Protocol;

namespace Hogsmeade.Server.Modules.World;

public static class WorldSpawnResolver
{
    private const int MaxSearchRingRadiusTiles = 96;

    public static Vector2 ResolveHandoffSpawnPoint(
        long worldSeed,
        uint generatorVersion,
        DistrictKey targetDistrict,
        Vector2 transitionPosition,
        float playerRadius = WorldCollision.DefaultPlayerRadiusPx)
    {
        var radius = float.IsFinite(playerRadius) ? Math.Max(0f, playerRadius) : WorldCollision.DefaultPlayerRadiusPx;
        var (originChunkX, originChunkY) = WorldMath.DistrictOriginChunk(targetDistrict);
        var districtSizePx = WorldMath.DistrictSizeChunks * WorldMath.ChunkSizePx;
        var minX = (float)((long)originChunkX * (long)WorldMath.ChunkSizePx);
        var minY = (float)((long)originChunkY * (long)WorldMath.ChunkSizePx);
        var maxX = minX + districtSizePx;
        var maxY = minY + districtSizePx;

        var inset = Math.Min(Math.Max(radius, 1f) + 1f, districtSizePx * 0.5f);
        var candidateX = Math.Clamp(transitionPosition.X, minX + inset, maxX - inset);
        var candidateY = Math.Clamp(transitionPosition.Y, minY + inset, maxY - inset);
        if (float.IsNaN(candidateX))
        {
            candidateX = (minX + maxX) * 0.5f;
        }

        if (float.IsNaN(candidateY))
        {
            candidateY = (minY + maxY) * 0.5f;
        }

        var referenceX = float.IsFinite(transitionPosition.X) ? transitionPosition.X : candidateX;
        var referenceY = float.IsFinite(transitionPosition.Y) ? transitionPosition.Y : candidateY;

        var generator = new ChunkGenerator();
        var chunkCache = new Dictionary<(int ChunkX, int ChunkY), ChunkDescriptor>();
        var candidate = new Vector2(candidateX, candidateY);

        if (IsCircleFree(candidate, radius, worldSeed, generatorVersion, generator, chunkCache))
        {
            return candidate;
        }

        var originTileX = (long)originChunkX * WorldMath.ChunkSizeTiles;
        var originTileY = (long)originChunkY * WorldMath.ChunkSizeTiles;
        const int districtTiles = WorldMath.DistrictSizeChunks * WorldMath.ChunkSizeTiles;
        var maxTileX = originTileX + districtTiles - 1;
        var maxTileY = originTileY + districtTiles - 1;

        var centerTileX = (long)Math.Floor(candidateX / WorldMath.TileSizePx);
        var centerTileY = (long)Math.Floor(candidateY / WorldMath.TileSizePx);

        var found = false;
        var bestDistSq = double.MaxValue;
        long bestTileX = 0;
        long bestTileY = 0;

        for (var ring = 0; ring <= MaxSearchRingRadiusTiles; ring++)
        {
            for (var dy = -ring; dy <= ring; dy++)
            {
                for (var dx = -ring; dx <= ring; dx++)
                {
                    if (ring > 0 && Math.Max(Math.Abs(dx), Math.Abs(dy)) != ring)
                    {
                        continue;
                    }

                    var tileX = centerTileX + dx;
                    var tileY = centerTileY + dy;
                    if (tileX < originTileX || tileX > maxTileX || tileY < originTileY || tileY > maxTileY)
                    {
                        continue;
                    }

                    var (centerX, centerY) = WorldMath.TileCenterToWorld(tileX, tileY);
                    if (centerX < minX || centerX >= maxX || centerY < minY || centerY >= maxY)
                    {
                        continue;
                    }

                    var tileCenter = new Vector2(centerX, centerY);
                    if (!IsCircleFree(tileCenter, radius, worldSeed, generatorVersion, generator, chunkCache))
                    {
                        continue;
                    }

                    var distX = (double)centerX - referenceX;
                    var distY = (double)centerY - referenceY;
                    var distSq = distX * distX + distY * distY;

                    if (!found ||
                        distSq < bestDistSq ||
                        (distSq == bestDistSq && (tileY < bestTileY || (tileY == bestTileY && tileX < bestTileX))))
                    {
                        found = true;
                        bestDistSq = distSq;
                        bestTileX = tileX;
                        bestTileY = tileY;
                    }
                }
            }
        }

        if (found)
        {
            var (spawnX, spawnY) = WorldMath.TileCenterToWorld(bestTileX, bestTileY);
            return new Vector2(spawnX, spawnY);
        }

        var fallback = ChunkGenerator.GetDistrictSpawnPoint(targetDistrict);
        return new Vector2(
            Math.Clamp(fallback.X, minX + inset, maxX - inset),
            Math.Clamp(fallback.Y, minY + inset, maxY - inset));
    }

    private static bool IsCircleFree(
        Vector2 position,
        float radius,
        long worldSeed,
        uint generatorVersion,
        ChunkGenerator generator,
        Dictionary<(int ChunkX, int ChunkY), ChunkDescriptor> chunkCache)
    {
        var (minChunkX, minChunkY) = WorldMath.ChunkFromWorld(position.X - radius, position.Y - radius);
        var (maxChunkX, maxChunkY) = WorldMath.ChunkFromWorld(position.X + radius, position.Y + radius);

        for (var chunkX = minChunkX; chunkX <= maxChunkX; chunkX++)
        {
            for (var chunkY = minChunkY; chunkY <= maxChunkY; chunkY++)
            {
                if (!chunkCache.TryGetValue((chunkX, chunkY), out var chunk))
                {
                    chunk = generator.Generate(worldSeed, generatorVersion, chunkX, chunkY);
                    chunkCache[(chunkX, chunkY)] = chunk;
                }

                if (!WorldCollision.IsCircleFree(position, radius, chunk.Collisions))
                {
                    return false;
                }
            }
        }

        return true;
    }
}
