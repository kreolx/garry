namespace Hogsmeade.Server.Persistence.Entities;

public sealed class Wallet
{
    public Guid PlayerId { get; set; }
    public long Galleons { get; set; }
    public long Tickets { get; set; }
    public long Version { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public double CurrentMana { get; set; }
    public DateTimeOffset ManaUpdatedAtUtc { get; set; }

    public Account Player { get; set; } = null!;
}
