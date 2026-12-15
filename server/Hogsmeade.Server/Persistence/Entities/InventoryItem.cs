namespace Hogsmeade.Server.Persistence.Entities;

public sealed class InventoryItem
{
    public Guid Id { get; set; }
    public Guid PlayerId { get; set; }
    public string ItemId { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public DateTimeOffset AcquiredAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }

    public Account Player { get; set; } = null!;
}
