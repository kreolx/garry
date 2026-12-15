namespace Hogsmeade.Server.Persistence.Entities;

public sealed class PlayerCheckpoint
{
    public Guid PlayerId { get; set; }
    public string DistrictId { get; set; } = string.Empty;
    public string? InstanceId { get; set; }
    public int ChunkX { get; set; }
    public int ChunkY { get; set; }
    public double PosX { get; set; }
    public double PosY { get; set; }
    public string? InteriorId { get; set; }
    public long FencingSessionId { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }

    public Account Player { get; set; } = null!;
}
