using Hogsmeade.Contracts.Protocol;

namespace Hogsmeade.Server.Modules.Progression;

public readonly record struct ProgressionBonuses(
    double MaxManaBonus,
    double ManaRegenerationBonusPercentPerMinute,
    double DamageMultiplier,
    double HealingMultiplier,
    double DurationMultiplier,
    double ShieldDamageReductionBonus);

public sealed record ProgressionSpellChoiceRecord(
    string SpellId, string Name, string Description, string IconKey, string Category);

public sealed record ProgressionOfferRecord(
    string OfferId, IReadOnlyList<ProgressionSpellChoiceRecord> SpellChoices);

public sealed record ProgressionSnapshot(
    Guid PlayerId, int Level, long TotalExperience, long Experience,
    long ExperienceRequired, ProgressionOfferRecord? PendingOffer)
{
    public ProgressionState ToProto()
    {
        var state = new ProgressionState
        {
            PlayerId = PlayerId.ToString("D"),
            Level = (uint)Math.Max(0, Level),
            TotalExperience = (ulong)Math.Max(0, TotalExperience),
            Experience = (ulong)Math.Max(0, Experience),
            ExperienceRequired = (ulong)Math.Max(0, ExperienceRequired),
            OfferId = PendingOffer?.OfferId ?? string.Empty,
        };

        if (PendingOffer is not null)
        {
            foreach (var choice in PendingOffer.SpellChoices)
            {
                state.SpellChoices.Add(new ProgressionSpellChoice
                {
                    SpellId = choice.SpellId,
                    Name = choice.Name,
                    Description = choice.Description,
                    IconKey = choice.IconKey,
                    Category = choice.Category,
                });
            }
        }

        return state;
    }
}

public sealed record ProgressionAwardResult(
    bool Success, bool IsReplay, ErrorCode ErrorCode,
    string Message, ProgressionSnapshot State, int PreviousLevel);

public sealed record ProgressionSelectionResult(
    bool Success, bool IsReplay, ErrorCode ErrorCode,
    string Message, ProgressionSnapshot State);

public interface IProgressionService
{
    Task<ProgressionSnapshot> GetOrCreateAsync(Guid playerId, CancellationToken cancellationToken = default);
    Task<ProgressionAwardResult> AwardExperienceAsync(Guid playerId, long amount, string idempotencyKey, CancellationToken cancellationToken = default);
    Task<ProgressionSelectionResult> SelectSpellAsync(Guid playerId, string offerId, string spellId, CancellationToken cancellationToken = default);
}

public interface IProgressionStore
{
    Task<ProgressionSnapshot> GetOrCreateAsync(Guid playerId, CancellationToken cancellationToken = default);
    Task<ProgressionAwardResult> AwardExperienceAsync(Guid playerId, long amount, string idempotencyKey, CancellationToken cancellationToken = default);
    Task<ProgressionSelectionResult> SelectSpellAsync(Guid playerId, string offerId, string spellId, CancellationToken cancellationToken = default);
}
