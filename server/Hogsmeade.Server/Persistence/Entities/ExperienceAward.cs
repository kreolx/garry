namespace Hogsmeade.Server.Persistence.Entities;

public sealed class ExperienceAward
{
    public Guid Id { get; set; }
    public Guid PlayerId { get; set; }
    public string IdempotencyKey { get; set; } = string.Empty;
    public long Amount { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }

    public Account Player { get; set; } = null!;
}
