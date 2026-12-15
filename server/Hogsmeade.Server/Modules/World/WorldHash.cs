namespace Hogsmeade.Server.Modules.World;

public static class WorldHash
{
    public static ulong Hash(long seed, uint version, int x, int y, ulong salt = 0)
    {
        var h = (ulong)seed ^ 0x9E3779B97F4A7C15UL;
        h = Mix(h ^ ((ulong)version * 0xD6E8FEB86659FD93UL));
        h = Mix(h ^ ((ulong)(long)x * 0xA5A3564E27F8862BUL));
        h = Mix(h ^ ((ulong)(long)y * 0x9E3779B185EBCA87UL));
        return Mix(h ^ salt);
    }

    public static ulong Mix(ulong z)
    {
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    public static int Range(ulong hash, int minInclusive, int maxExclusive)
    {
        if (maxExclusive <= minInclusive)
        {
            return minInclusive;
        }

        var span = (ulong)((long)maxExclusive - minInclusive);
        return (int)(minInclusive + (long)(hash % span));
    }

    public static bool Chance(ulong hash, int numerator, int denominator) =>
        denominator > 0 && hash % (ulong)denominator < (ulong)numerator;
}

public struct DeterministicStream
{
    private ulong _state;

    public DeterministicStream(ulong seed)
    {
        _state = seed;
    }

    public ulong NextUInt64()
    {
        _state += 0x9E3779B97F4A7C15UL;
        return WorldHash.Mix(_state);
    }

    public uint NextUInt32() => (uint)(NextUInt64() >> 32);

    public int Range(int minInclusive, int maxExclusive) => WorldHash.Range(NextUInt64(), minInclusive, maxExclusive);

    public bool Chance(int numerator, int denominator) => WorldHash.Chance(NextUInt64(), numerator, denominator);

    public float NextFloat01() => (NextUInt64() >> 40) * (1f / (1 << 24));
}
