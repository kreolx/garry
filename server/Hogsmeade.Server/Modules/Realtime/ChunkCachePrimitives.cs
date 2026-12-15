namespace Hogsmeade.Server.Modules.Realtime;

public sealed class BoundedLruCache<TKey, TValue> where TKey : notnull
{
    private readonly int _capacity;
    private readonly Action<TKey, TValue>? _onEvicted;
    private readonly object _gate = new();
    private readonly Dictionary<TKey, LinkedListNode<KeyValuePair<TKey, TValue>>> _map;
    private readonly LinkedList<KeyValuePair<TKey, TValue>> _lru = new();

    public BoundedLruCache(int capacity, IEqualityComparer<TKey>? comparer = null, Action<TKey, TValue>? onEvicted = null)
    {
        _capacity = Math.Max(1, capacity);
        _onEvicted = onEvicted;
        _map = new Dictionary<TKey, LinkedListNode<KeyValuePair<TKey, TValue>>>(comparer);
    }

    public int Capacity => _capacity;

    public int Count
    {
        get { lock (_gate) return _map.Count; }
    }

    public bool TryGet(TKey key, out TValue value)
    {
        lock (_gate)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _lru.Remove(node);
                _lru.AddLast(node);
                value = node.Value.Value;
                return true;
            }

            value = default!;
            return false;
        }
    }

    public TValue GetOrAdd(TKey key, Func<TKey, TValue> factory)
    {
        List<KeyValuePair<TKey, TValue>>? evicted = null;
        TValue result;
        lock (_gate)
        {
            if (_map.TryGetValue(key, out var existing))
            {
                _lru.Remove(existing);
                _lru.AddLast(existing);
                return existing.Value.Value;
            }

            result = factory(key);
            var node = new LinkedListNode<KeyValuePair<TKey, TValue>>(new KeyValuePair<TKey, TValue>(key, result));
            _lru.AddLast(node);
            _map[key] = node;

            while (_map.Count > _capacity && _lru.First is { } oldest)
            {
                _lru.RemoveFirst();
                _map.Remove(oldest.Value.Key);
                evicted ??= new List<KeyValuePair<TKey, TValue>>();
                evicted.Add(oldest.Value);
            }
        }

        if (evicted is not null && _onEvicted is not null)
        {
            foreach (var pair in evicted)
            {
                _onEvicted(pair.Key, pair.Value);
            }
        }

        return result;
    }

    public bool TryRemove(TKey key, out TValue value)
    {
        lock (_gate)
        {
            if (_map.Remove(key, out var node))
            {
                _lru.Remove(node);
                value = node.Value.Value;
                return true;
            }

            value = default!;
            return false;
        }
    }

    public bool RemoveIfMatches(TKey key, TValue value)
    {
        lock (_gate)
        {
            if (!_map.TryGetValue(key, out var node) || !EqualityComparer<TValue>.Default.Equals(node.Value.Value, value))
            {
                return false;
            }

            _map.Remove(key);
            _lru.Remove(node);
            return true;
        }
    }

    public void Set(TKey key, TValue value)
    {
        List<KeyValuePair<TKey, TValue>>? evicted = null;
        lock (_gate)
        {
            if (_map.TryGetValue(key, out var existing))
            {
                if (EqualityComparer<TValue>.Default.Equals(existing.Value.Value, value))
                {
                    _lru.Remove(existing);
                    _lru.AddLast(existing);
                    return;
                }

                _lru.Remove(existing);
                _map.Remove(key);
                evicted = new List<KeyValuePair<TKey, TValue>> { existing.Value };
            }

            var node = new LinkedListNode<KeyValuePair<TKey, TValue>>(new KeyValuePair<TKey, TValue>(key, value));
            _lru.AddLast(node);
            _map[key] = node;

            while (_map.Count > _capacity && _lru.First is { } oldest)
            {
                _lru.RemoveFirst();
                _map.Remove(oldest.Value.Key);
                evicted ??= new List<KeyValuePair<TKey, TValue>>();
                evicted.Add(oldest.Value);
            }
        }

        if (evicted is not null && _onEvicted is not null)
        {
            foreach (var pair in evicted)
            {
                _onEvicted(pair.Key, pair.Value);
            }
        }
    }

    public List<TKey> GetLRUKeys()
    {
        lock (_gate)
        {
            return _lru.Select(node => node.Key).ToList();
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _map.Clear();
            _lru.Clear();
        }
    }
}

public sealed class SnowVersionTracker(int capacity)
{
    private readonly BoundedLruCache<(int ChunkX, int ChunkY), ulong> _versions = new(Math.Max(4, capacity));

    public int Capacity => _versions.Capacity;

    public int Count => _versions.Count;

    public ulong GetBaseline(int chunkX, int chunkY) =>
        _versions.TryGet((chunkX, chunkY), out var version) ? version : 0UL;

    public void Set(int chunkX, int chunkY, ulong version) =>
        _versions.GetOrAdd((chunkX, chunkY), _ => version);

    public void SetAndUpdate(int chunkX, int chunkY, ulong version)
    {
        _versions.TryRemove((chunkX, chunkY), out _);
        _versions.GetOrAdd((chunkX, chunkY), _ => version);
    }

    public void Clear() => _versions.Clear();
}
