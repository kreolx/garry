using System.Numerics;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.World;

namespace Hogsmeade.Tests.World;

internal static class ChunkInvariantValidator
{
    public static void Validate(ChunkDescriptor chunk, bool checkFineFloatGeometry = true)
    {
        Assert.Equal(WorldMath.ChunkSizeTiles, (int)chunk.SizeTiles);
        Assert.Equal(32, (int)chunk.TileSizePx);

        var (originX, originY) = WorldMath.ChunkOriginTile(chunk.ChunkX, chunk.ChunkY);
        var originPxX = originX * 32f;
        var originPxY = originY * 32f;
        var chunkBounds = new Aabb(originPxX, originPxY, WorldMath.ChunkSizePx, WorldMath.ChunkSizePx);

        ValidateRoads(chunk, originX, originY);
        ValidateBuildings(chunk, chunkBounds);
        ValidateInteriors(chunk, checkFineFloatGeometry);
        if (checkFineFloatGeometry)
        {
            ValidateCollisions(chunk, originX, originY);
            ValidateDoorsAndReachability(chunk, originX, originY);
        }
        else
        {
            Assert.NotEmpty(chunk.Collisions);
            Assert.Equal(chunk.Buildings.Count, chunk.Doors.Count);
        }
    }

    private static void ValidateRoads(ChunkDescriptor chunk, long originX, long originY)
    {
        Assert.Equal(2, chunk.Roads.Count);
        var horizontal = Assert.Single(chunk.Roads, r => r.Kind == RoadKind.Main);
        var vertical = Assert.Single(chunk.Roads, r => r.Kind == RoadKind.Cross);

        Assert.Equal(WorldMath.RoadWidthTiles, (int)horizontal.WidthTiles);
        Assert.Equal(WorldMath.RoadWidthTiles, (int)vertical.WidthTiles);
        Assert.Equal(unchecked((int)originX), horizontal.StartTile.X);
        Assert.Equal(unchecked((int)(originX + WorldMath.ChunkSizeTiles - 1)), horizontal.EndTile.X);
        Assert.Equal(horizontal.StartTile.Y, horizontal.EndTile.Y);
        Assert.Equal(WorldMath.RoadStartTile, WorldMath.LocalTileFromGlobal(0, horizontal.StartTile.Y).LocalY);

        Assert.Equal(unchecked((int)originY), vertical.StartTile.Y);
        Assert.Equal(unchecked((int)(originY + WorldMath.ChunkSizeTiles - 1)), vertical.EndTile.Y);
        Assert.Equal(vertical.StartTile.X, vertical.EndTile.X);
        Assert.Equal(WorldMath.RoadStartTile, WorldMath.LocalTileFromGlobal(vertical.StartTile.X, 0).LocalX);

        var roadLaneA = WorldMath.RoadStartTile;
        var roadLaneB = WorldMath.RoadStartTile + 2;
        for (var i = 0; i < WorldMath.ChunkSizeTiles; i++)
        {
            Assert.True(WorldMath.IsRoadLocalTile(roadLaneA, i));
            Assert.True(WorldMath.IsRoadLocalTile(roadLaneB, i));
            Assert.True(WorldMath.IsRoadLocalTile(i, roadLaneA));
            Assert.True(WorldMath.IsRoadLocalTile(i, roadLaneB));
            Assert.True(WorldMath.IsRoadGlobalTile(chunk.ChunkX, chunk.ChunkY, originX + roadLaneA, originY + i));
            Assert.True(WorldMath.IsRoadGlobalTile(chunk.ChunkX, chunk.ChunkY, originX + i, originY + roadLaneB));
        }

        Assert.False(WorldMath.IsRoadLocalTile(WorldMath.RoadStartTile - 1, WorldMath.RoadStartTile - 1));
        Assert.False(WorldMath.IsRoadLocalTile(WorldMath.RoadEndTileExclusive, WorldMath.RoadEndTileExclusive));
        Assert.False(WorldMath.IsRoadLocalTile(WorldMath.RoadStartTile - 1, 10));
        Assert.False(WorldMath.IsRoadLocalTile(WorldMath.RoadEndTileExclusive, 10));
    }

    private static void ValidateBuildings(ChunkDescriptor chunk, Aabb chunkBounds)
    {
        if (WorldTopology.GetChunkKind(chunk.ChunkX, chunk.ChunkY) is WorldChunkKind.Forest or WorldChunkKind.CastleRuins)
        {
            Assert.Empty(chunk.Buildings);
            return;
        }

        Assert.InRange(chunk.Buildings.Count, 3, 4);
        Assert.Equal(chunk.Buildings.Count, chunk.Buildings.Select(b => b.BuildingId).Distinct(StringComparer.Ordinal).Count());

        var footprints = chunk.Buildings.Select(b => Aabb.FromRect(b.Footprint)).ToArray();
        for (var i = 0; i < footprints.Length; i++)
        {
            var fp = footprints[i];
            Assert.True(fp.Left >= chunkBounds.Left && fp.Top >= chunkBounds.Top && fp.Right <= chunkBounds.Right && fp.Bottom <= chunkBounds.Bottom,
                $"Building {chunk.Buildings[i].BuildingId} escapes chunk bounds.");

            var localX = (int)((fp.Left - chunkBounds.Left) / 32f);
            var localY = (int)((fp.Top - chunkBounds.Top) / 32f);
            var tilesW = (int)(fp.Width / 32f);
            var tilesH = (int)(fp.Height / 32f);
            for (var dx = 0; dx < tilesW; dx++)
            {
                for (var dy = 0; dy < tilesH; dy++)
                {
                    Assert.False(WorldMath.IsRoadLocalTile(localX + dx, localY + dy), "Building overlaps road.");
                }
            }

            for (var j = i + 1; j < footprints.Length; j++)
            {
                Assert.False(fp.Intersects(footprints[j]), "Building footprints overlap.");
            }
        }
    }

    private static void ValidateCollisions(ChunkDescriptor chunk, long originX, long originY)
    {
        Assert.NotEmpty(chunk.Collisions);
        Assert.Equal(chunk.Collisions.Count, chunk.Collisions.Select(c => c.ColliderId).Distinct(StringComparer.Ordinal).Count());

        var boxes = chunk.Collisions.Select(c => Aabb.FromRect(c.Bounds)).ToArray();
        var roadH = new Aabb(
            originX * 32f,
            (originY + WorldMath.RoadStartTile) * 32f,
            WorldMath.ChunkSizePx,
            WorldMath.RoadWidthTiles * 32f);
        var roadV = new Aabb(
            (originX + WorldMath.RoadStartTile) * 32f,
            originY * 32f,
            WorldMath.RoadWidthTiles * 32f,
            WorldMath.ChunkSizePx);
        var plazaTreeCollider = chunk.Decor
            .Where(d => d.DecorId.EndsWith("_plaza", StringComparison.Ordinal) && d.TemplateId == "fir")
            .Select(d => d.Collision?.ColliderId)
            .FirstOrDefault();
        var doorAndApproach = chunk.Doors
            .SelectMany(d => new[]
            {
                Aabb.FromTile(d.ApproachTile.X, d.ApproachTile.Y),
                Aabb.FromTile(
                    d.ApproachTile.X - WorldMath.ApproachOffset(d.Facing).Dx,
                    d.ApproachTile.Y - WorldMath.ApproachOffset(d.Facing).Dy),
            })
            .ToArray();

        for (var i = 0; i < boxes.Length; i++)
        {
            var box = boxes[i];
            Assert.True(box.Width > 0f && box.Height > 0f, $"Degenerate collider {chunk.Collisions[i].ColliderId}.");
            if (chunk.Collisions[i].ColliderId != plazaTreeCollider)
            {
                Assert.False(box.Intersects(roadH) || box.Intersects(roadV), $"Collider {chunk.Collisions[i].ColliderId} overlaps road.");
            }
            else
            {
                var (ox, oy) = (originX + WorldMath.RoadStartTile, originY + WorldMath.RoadStartTile);
                var (px1, py1) = WorldMath.TileCenterToWorld(ox, oy);
                var (px2, py2) = WorldMath.TileCenterToWorld(ox + 3, oy);
                Assert.True(WorldCollision.IsCircleFree(new Vector2(px1, py1), 10f, chunk.Collisions));
                Assert.True(WorldCollision.IsCircleFree(new Vector2(px2, py2), 10f, chunk.Collisions));
            }

            foreach (var protectedBox in doorAndApproach)
            {
                Assert.False(box.Intersects(protectedBox), $"Collider {chunk.Collisions[i].ColliderId} overlaps door/approach.");
            }

            for (var j = i + 1; j < boxes.Length; j++)
            {
                Assert.False(box.Intersects(boxes[j]), $"Colliders {chunk.Collisions[i].ColliderId} and {chunk.Collisions[j].ColliderId} overlap.");
            }
        }

        foreach (var decor in chunk.Decor.Where(d => d.Collision is not null))
        {
            Assert.Contains(chunk.Collisions, c => c.ColliderId == decor.Collision.ColliderId);
        }
    }

    private static void ValidateDoorsAndReachability(ChunkDescriptor chunk, long originX, long originY)
    {
        Assert.Equal(chunk.Buildings.Count, chunk.Doors.Count);
        foreach (var building in chunk.Buildings)
        {
            Assert.NotEmpty(building.DoorIds);
            foreach (var doorId in building.DoorIds)
            {
                var door = Assert.Single(chunk.Doors, d => d.DoorId == doorId);
                Assert.Equal(building.BuildingId, door.BuildingId);
            }
        }

        var walkable = BuildOutdoorWalkableGrid(chunk, originX, originY);
        var start = (X: 52, Y: 64);
        Assert.True(walkable[start.X, start.Y], "District spawn tile must be walkable.");
        var reachable = Bfs(walkable, start);

        foreach (var door in chunk.Doors)
        {
            var (ax, ay) = WorldMath.LocalTileFromGlobal(door.ApproachTile.X, door.ApproachTile.Y);
            Assert.True(WorldMath.IsInsideChunkLocal(ax, ay), "Approach tile outside chunk.");
            Assert.False(WorldMath.IsRoadLocalTile(ax, ay), "Approach tile sits on road.");
            Assert.True(walkable[ax, ay], "Approach tile is blocked.");
            Assert.True(reachable[ax, ay], $"Approach tile for {door.DoorId} is unreachable.");

            var (dx, dy) = WorldMath.ApproachOffset(door.Facing);
            var doorLocalX = ax - dx;
            var doorLocalY = ay - dy;
            Assert.True(walkable[doorLocalX, doorLocalY], "Doorway tile itself is blocked by collision.");
            Assert.True(reachable[doorLocalX, doorLocalY], "Doorway tile is unreachable from road.");
        }
    }

    private static void ValidateInteriors(ChunkDescriptor chunk, bool checkFineFloatGeometry)
    {
        Assert.Equal(chunk.Buildings.Count, chunk.Interiors.Count);
        foreach (var building in chunk.Buildings)
        {
            var door = Assert.Single(chunk.Doors, d => d.BuildingId == building.BuildingId);
            var interior = Assert.Single(chunk.Interiors, i => i.InteriorId == door.TargetInteriorId);
            Assert.Equal(building.BuildingId, interior.BuildingId);
            Assert.InRange(interior.WidthTiles, 8u, 20u);
            Assert.InRange(interior.HeightTiles, 8u, 16u);

            if (!checkFineFloatGeometry)
            {
                Assert.True(interior.Exits.Count >= 1);
                Assert.True(interior.Collisions.Count >= 5);
                continue;
            }

            var (expectedReturnX, expectedReturnY) = WorldMath.TileCenterToWorld(door.ApproachTile.X, door.ApproachTile.Y);
            Assert.Equal(expectedReturnX, interior.ReturnPoint.X, 2);
            Assert.Equal(expectedReturnY, interior.ReturnPoint.Y, 2);
            Assert.True(WorldCollision.IsCircleFree(
                new Vector2(interior.ReturnPoint.X, interior.ReturnPoint.Y),
                10f,
                chunk.Collisions));

            Assert.True(interior.Exits.Count >= 1);
            Assert.Contains(interior.Exits, e => string.IsNullOrEmpty(e.TargetInteriorId));
            Assert.True(interior.Collisions.Count >= 5, "Interior must have perimeter walls and furniture.");
            Assert.True(interior.Decor.Count >= 3, "Interior must be furnished.");

            var w = (int)interior.WidthTiles;
            var h = (int)interior.HeightTiles;
            var walkable = new bool[w, h];
            for (var x = 1; x < w - 1; x++)
            {
                for (var y = 1; y < h - 1; y++)
                {
                    var (cx, cy) = (x * 32f + 16f, y * 32f + 16f);
                    walkable[x, y] = WorldCollision.IsCircleFree(cx, cy, 9f, interior.Collisions);
                }
            }

            var exitDoor = Assert.Single(interior.Exits);
            for (var x = 0; x < w; x++)
            {
                Assert.True(IsWallBlocked(interior, x * 32f + 16f, 4f), $"Missing north wall at tile {x}.");
                if (x != exitDoor.ApproachTile.X)
                {
                    Assert.True(IsWallBlocked(interior, x * 32f + 16f, h * 32f - 4f), $"Missing south wall at tile {x}.");
                }
            }

            for (var y = 0; y < h; y++)
            {
                Assert.True(IsWallBlocked(interior, 4f, y * 32f + 16f), $"Missing west wall at tile {y}.");
                Assert.True(IsWallBlocked(interior, w * 32f - 4f, y * 32f + 16f), $"Missing east wall at tile {y}.");
            }

            var spawnTile = (X: (int)(interior.SpawnPoint.X / 32f), Y: (int)(interior.SpawnPoint.Y / 32f));
            Assert.True(spawnTile.X >= 0 && spawnTile.X < w && spawnTile.Y >= 0 && spawnTile.Y < h);
            Assert.True(walkable[spawnTile.X, spawnTile.Y], "Interior spawn is blocked.");
            var reachable = Bfs(walkable, spawnTile);

            foreach (var exit in interior.Exits)
            {
                Assert.True(walkable[exit.ApproachTile.X, exit.ApproachTile.Y]);
                Assert.True(reachable[exit.ApproachTile.X, exit.ApproachTile.Y], "Interior exit is unreachable from spawn.");
            }

            foreach (var seat in interior.Seats)
            {
                var tile = ((int)(seat.Position.X / 32f), (int)(seat.Position.Y / 32f));
                Assert.True(walkable[tile.Item1, tile.Item2], $"Seat {seat.SeatId} is inside collision.");
                Assert.True(reachable[tile.Item1, tile.Item2], $"Seat {seat.SeatId} is unreachable.");
            }

            foreach (var npc in interior.Npcs)
            {
                var tile = ((int)(npc.Position.X / 32f), (int)(npc.Position.Y / 32f));
                Assert.True(walkable[tile.Item1, tile.Item2], $"NPC {npc.NpcId} is inside collision.");
                Assert.True(reachable[tile.Item1, tile.Item2], $"NPC {npc.NpcId} is unreachable.");
            }

            if (building.Style == BuildingStyle.Inn)
            {
                Assert.InRange(building.TemplateVariant, 0, 2);
                Assert.Contains(interior.Npcs, n => n.Role == "barkeeper");
                Assert.True(interior.Seats.Count >= 4, "Inn must have seats for patrons.");
            }
            else if (building.Style == BuildingStyle.Shop)
            {
                Assert.Contains(interior.Npcs, n => n.Role == "shopkeeper");
            }
        }
    }

    private static bool IsWallBlocked(InteriorDescriptor interior, float x, float y) =>
        interior.Collisions.Any(c => Aabb.FromRect(c.Bounds).Contains(x, y));

    private static bool[,] BuildOutdoorWalkableGrid(ChunkDescriptor chunk, long originX, long originY)
    {
        var size = WorldMath.ChunkSizeTiles;
        var grid = new bool[size, size];
        for (var x = 0; x < size; x++)
        {
            for (var y = 0; y < size; y++)
            {
                var (cx, cy) = WorldMath.TileCenterToWorld(originX + x, originY + y);
                grid[x, y] = WorldCollision.IsCircleFree(cx, cy, 10f, chunk.Collisions);
            }
        }

        return grid;
    }

    public static bool[,] Bfs(bool[,] walkable, (int X, int Y) start)
    {
        var width = walkable.GetLength(0);
        var height = walkable.GetLength(1);
        var visited = new bool[width, height];
        if (!walkable[start.X, start.Y])
        {
            return visited;
        }

        var queue = new Queue<(int X, int Y)>();
        queue.Enqueue(start);
        visited[start.X, start.Y] = true;
        ReadOnlySpan<(int Dx, int Dy)> dirs = [(1, 0), (-1, 0), (0, 1), (0, -1)];

        while (queue.Count > 0)
        {
            var (x, y) = queue.Dequeue();
            foreach (var (dx, dy) in dirs)
            {
                var nx = x + dx;
                var ny = y + dy;
                if (nx >= 0 && nx < width && ny >= 0 && ny < height && walkable[nx, ny] && !visited[nx, ny])
                {
                    visited[nx, ny] = true;
                    queue.Enqueue((nx, ny));
                }
            }
        }

        return visited;
    }
}
