namespace Hogsmeade.Server.Persistence.Entities;

public sealed class PlayerProgression
{
    public Guid PlayerId { get; set; }
    public int Level { get; set; }
    public long Experience { get; set; }
    public long TotalExperience { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }

    public Account Player { get; set; } = null!;
}
