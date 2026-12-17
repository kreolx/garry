namespace Hogsmeade.Server.Persistence.Entities;

public sealed class DuelRating
{
    public string PlayerId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public int Rating { get; set; } = 1000;
    public int Wins { get; set; }
    public int Losses { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}
