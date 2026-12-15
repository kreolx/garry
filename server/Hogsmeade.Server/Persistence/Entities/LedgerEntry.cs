namespace Hogsmeade.Server.Persistence.Entities;

public sealed class LedgerEntry
{
    public Guid Id { get; set; }
    public Guid PlayerId { get; set; }
    public string IdempotencyKey { get; set; } = string.Empty;
    public long GalleonsDelta { get; set; }
    public long TicketsDelta { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string? ReferenceId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }

    public Account Player { get; set; } = null!;
}
