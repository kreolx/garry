using System.Numerics;

namespace Hogsmeade.Server.Modules.Realtime;

public sealed class SpatialHashGrid(float cellSize, float queryRadius)
{
    private readonly Dictionary<(int X, int Y), HashSet<PlayerRuntimeState>> _cells = new();
    private readonly Dictionary<PlayerRuntimeState, (int X, int Y)> _playerCells = new();
    private readonly Dictionary<PlayerRuntimeState, Vector2> _positions = new();

    public bool Upsert(PlayerRuntimeState player, Vector2 position)
    {
        _positions[player] = position;
        var cell = ToCell(position);
        if (_playerCells.TryGetValue(player, out var existing))
        {
            if (existing == cell)
            {
                return false;
            }

            if (_cells.TryGetValue(existing, out var oldSet))
            {
                oldSet.Remove(player);
                if (oldSet.Count == 0)
                {
                    _cells.Remove(existing);
                }
            }
        }

        _playerCells[player] = cell;
        if (!_cells.TryGetValue(cell, out var set))
        {
            set = new HashSet<PlayerRuntimeState>();
            _cells[cell] = set;
        }

        set.Add(player);
        return true;
    }

    public bool Contains(PlayerRuntimeState player) => _playerCells.ContainsKey(player);

    public void RemoveWhere(Func<PlayerRuntimeState, bool> shouldRemove)
    {
        foreach (var player in _playerCells.Keys.Where(shouldRemove).ToArray())
        {
            Remove(player);
        }
    }

    public void Remove(PlayerRuntimeState player)
    {
        _positions.Remove(player);
        if (!_playerCells.Remove(player, out var cell))
        {
            return;
        }

        if (_cells.TryGetValue(cell, out var set))
        {
            set.Remove(player);
            if (set.Count == 0)
            {
                _cells.Remove(cell);
            }
        }
    }

    public void QueryNearby(Vector2 center, List<PlayerRuntimeState> results, float? radiusOverride = null)
    {
        var radius = radiusOverride ?? queryRadius;
        var radiusSq = radius * radius;
        var min = ToCell(new Vector2(center.X - radius, center.Y - radius));
        var max = ToCell(new Vector2(center.X + radius, center.Y + radius));

        for (var x = min.X; x <= max.X; x++)
        {
            for (var y = min.Y; y <= max.Y; y++)
            {
                if (!_cells.TryGetValue((x, y), out var set))
                {
                    continue;
                }

                foreach (var player in set)
                {
                    if (Vector2.DistanceSquared(_positions[player], center) <= radiusSq)
                    {
                        results.Add(player);
                    }
                }
            }
        }
    }

    public List<PlayerRuntimeState> QueryNearby(Vector2 center, float? radiusOverride = null)
    {
        var result = new List<PlayerRuntimeState>();
        QueryNearby(center, result, radiusOverride);
        result.Sort(static (a, b) => string.CompareOrdinal(a.PlayerId, b.PlayerId));
        return result;
    }

    private (int X, int Y) ToCell(Vector2 position) =>
        ((int)MathF.Floor(position.X / cellSize), (int)MathF.Floor(position.Y / cellSize));
}
