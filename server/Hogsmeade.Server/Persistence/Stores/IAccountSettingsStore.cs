namespace Hogsmeade.Server.Persistence.Stores;

public sealed record AccountSettingsSnapshot(
    Guid PlayerId,
    string SettingsJson,
    string EquippedCosmeticsJson,
    DateTimeOffset UpdatedAtUtc);

public sealed record AccountSettingsWriteResult(
    bool Success,
    AccountSettingsSnapshot? Snapshot,
    string? UnownedItemId = null);

public interface IAccountSettingsStore
{
    Task<AccountSettingsSnapshot> GetAsync(Guid playerId, CancellationToken cancellationToken = default);

    Task<AccountSettingsWriteResult> UpdateAsync(
        Guid playerId,
        string settingsJson,
        string equippedCosmeticsJson,
        IReadOnlyCollection<string> requiredOwnedItemIds,
        CancellationToken cancellationToken = default);
}
