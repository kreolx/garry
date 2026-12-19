namespace Hogsmeade.Server.Persistence.Entities;

public sealed class Account
{
    public Guid Id { get; set; }
    public string Provider { get; set; } = string.Empty;
    public string ExternalId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? Gender { get; set; }
    public string? Faculty { get; set; }
    public string? PasswordHash { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset? LastLoginAtUtc { get; set; }
    public string SettingsJson { get; set; } = "{}";
    public string EquippedCosmeticsJson { get; set; } = "{}";

    public Wallet? Wallet { get; set; }
    public List<Session> Sessions { get; set; } = [];
}
