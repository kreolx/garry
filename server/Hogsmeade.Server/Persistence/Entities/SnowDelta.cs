namespace Hogsmeade.Server.Persistence.Entities;

public enum SnowCoverState
{
    Deep = 0,
    Trampled = 1,
    Cleared = 2,
}

public sealed class SnowDelta
{
    public Guid Id { get; set; }
    public long WorldSeed { get; set; }
    public int GeneratorVersion { get; set; }
    public int ChunkX { get; set; }
    public int ChunkY { get; set; }
    public int TileX { get; set; }
    public int TileY { get; set; }
    public SnowCoverState State { get; set; }
    public int ClearedPermyriad { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public DateTimeOffset? RestoreAtUtc { get; set; }
}
