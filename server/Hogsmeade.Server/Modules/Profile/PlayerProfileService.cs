using Hogsmeade.Server.Modules.Auth;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Persistence.Entities;

namespace Hogsmeade.Server.Modules.Profile;

public sealed record PlayerProfileDto(
    string AccountId,
    string DisplayName,
    string? Gender,
    string? Faculty,
    bool ProfileCompleted,
    string? FacultyDisplayName,
    string? RobeColor,
    string? HatColor,
    IReadOnlyList<string> StarterSpellIds);

public enum PlayerProfileSaveStatus
{
    Success,
    InvalidNickname,
    InvalidGender,
    InvalidFaculty,
    NotFound,
    FacultyConflict,
}

public sealed record PlayerProfileSaveResult(
    PlayerProfileSaveStatus Status,
    PlayerProfileDto? Profile = null,
    string? Message = null);

public interface IPlayerProfileService
{
    Task<PlayerProfileDto?> GetAsync(Guid accountId, CancellationToken cancellationToken = default);
    Task<PlayerProfileSaveResult> SaveAsync(
        Guid accountId,
        string? displayName,
        string? gender,
        string? faculty,
        CancellationToken cancellationToken = default);
}

public sealed class PlayerProfileService(
    IAccountStore accounts,
    IEconomyService economy,
    NicknameModerator nicknames) : IPlayerProfileService
{
    public async Task<PlayerProfileDto?> GetAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var account = await accounts.GetAccountAsync(accountId, cancellationToken);
        return account is null ? null : ToDto(account);
    }

    public async Task<PlayerProfileSaveResult> SaveAsync(
        Guid accountId,
        string? displayName,
        string? gender,
        string? faculty,
        CancellationToken cancellationToken = default)
    {
        var nickname = nicknames.Validate(displayName);
        if (!nickname.IsValid)
        {
            return new PlayerProfileSaveResult(PlayerProfileSaveStatus.InvalidNickname, Message: nickname.Message);
        }

        if (!PlayerProfileCatalog.IsGenderValid(gender))
        {
            return new PlayerProfileSaveResult(PlayerProfileSaveStatus.InvalidGender, Message: "Выберите модель персонажа.");
        }

        var house = PlayerProfileCatalog.GetHouse(faculty);
        if (house is null)
        {
            return new PlayerProfileSaveResult(PlayerProfileSaveStatus.InvalidFaculty, Message: "Выберите факультет.");
        }

        var saved = await accounts.SaveProfileAsync(
            accountId,
            nickname.DisplayName!,
            gender!,
            house.Id,
            PlayerProfileCatalog.InitialCosmetics(house),
            cancellationToken);
        if (saved.Status == AccountProfileSaveStatus.FacultyConflict)
        {
            return new PlayerProfileSaveResult(
                PlayerProfileSaveStatus.FacultyConflict,
                Message: "Факультет уже выбран и не может быть изменён.");
        }

        if (saved.Status == AccountProfileSaveStatus.NotFound || saved.Account is null)
        {
            return new PlayerProfileSaveResult(PlayerProfileSaveStatus.NotFound);
        }

        await economy.EnsureMagicItemsAsync(accountId, PlayerProfileCatalog.StarterItemIds(house), cancellationToken);
        return new PlayerProfileSaveResult(PlayerProfileSaveStatus.Success, ToDto(saved.Account));
    }

    private static PlayerProfileDto ToDto(Account account)
    {
        var house = PlayerProfileCatalog.GetHouse(account.Faculty);
        return new PlayerProfileDto(
            account.Id.ToString("D"),
            account.DisplayName,
            account.Gender,
            account.Faculty,
            !string.IsNullOrEmpty(account.Faculty) && PlayerProfileCatalog.IsGenderValid(account.Gender),
            house?.DisplayName,
            house?.RobeColor,
            house?.HatColor,
            house is null ? [] : house.SpellItemIds.Select(item => item["spell_".Length..]).ToArray());
    }
}
