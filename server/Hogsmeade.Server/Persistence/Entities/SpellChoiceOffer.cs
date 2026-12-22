namespace Hogsmeade.Server.Persistence.Entities;

public sealed class SpellChoiceOffer
{
    public Guid Id { get; set; }
    public Guid PlayerId { get; set; }
    public int Level { get; set; }
    public string SpellIdsJson { get; set; } = "[]";
    public string? SelectedSpellId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset? ConsumedAtUtc { get; set; }

    public Account Player { get; set; } = null!;
}
