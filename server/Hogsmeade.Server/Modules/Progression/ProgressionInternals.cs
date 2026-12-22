using System.Text.Json;
using Hogsmeade.Server.Modules.Magic;

namespace Hogsmeade.Server.Modules.Progression;

internal static class ProgressionValidation
{
    public const int MaxIdempotencyKeyLength = 128;

    public static bool IsValidIdempotencyKey(string? key) =>
        !string.IsNullOrWhiteSpace(key)
        && key.Length <= MaxIdempotencyKeyLength
        && key == key.Trim()
        && !key.Any(char.IsControl);
}

internal static class ProgressionLeveling
{
    public static (int Level, long Experience, long TotalExperience, int PreviousLevel) ApplyAward(
        int level,
        long experience,
        long totalExperience,
        long amount)
    {
        var previousLevel = Math.Max(0, level);
        var currentLevel = previousLevel;
        var currentExperience = Math.Max(0, experience);
        var currentTotal = Math.Max(0, totalExperience);
        var carry = Math.Max(0, amount);

        var newTotal = carry > long.MaxValue - currentTotal ? long.MaxValue : currentTotal + carry;
        var remaining = carry > long.MaxValue - currentExperience ? long.MaxValue : currentExperience + carry;

        while (currentLevel < int.MaxValue)
        {
            var required = ProgressionRules.ExperienceRequiredForLevel(currentLevel);
            if (remaining < required)
            {
                break;
            }

            remaining -= required;
            currentLevel++;
        }

        return (currentLevel, remaining, newTotal, previousLevel);
    }
}

internal static class ProgressionOffers
{
    public const int MaxChoices = 3;

    public static IReadOnlyList<string> PickSpellIds(IEnumerable<string> ownedItemIds, Random? random = null)
    {
        var owned = new HashSet<string>(ownedItemIds, StringComparer.Ordinal);
        var eligible = new List<string>();
        foreach (var spell in MagicCatalog.Spells)
        {
            if (!owned.Contains(spell.ItemId))
            {
                eligible.Add(spell.SpellId);
            }
        }

        if (eligible.Count == 0)
        {
            return [];
        }

        var rng = random ?? Random.Shared;
        var take = Math.Min(MaxChoices, eligible.Count);
        for (var i = 0; i < take; i++)
        {
            var swapIndex = rng.Next(i, eligible.Count);
            (eligible[i], eligible[swapIndex]) = (eligible[swapIndex], eligible[i]);
        }

        var picked = new string[take];
        for (var i = 0; i < take; i++)
        {
            picked[i] = eligible[i];
        }

        return picked;
    }

    public static string SerializeSpellIds(IEnumerable<string> spellIds) =>
        JsonSerializer.Serialize(spellIds.ToArray());

    public static IReadOnlyList<string> DeserializeSpellIds(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<string[]>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static IReadOnlyList<ProgressionSpellChoiceRecord> ResolveChoices(IEnumerable<string> spellIds)
    {
        var choices = new List<ProgressionSpellChoiceRecord>();
        foreach (var spellId in spellIds)
        {
            if (MagicCatalog.TryGetSpell(spellId, out var spell))
            {
                choices.Add(new ProgressionSpellChoiceRecord(
                    spell.SpellId,
                    spell.Name,
                    spell.Description,
                    spell.IconKey,
                    spell.Category));
            }
        }

        return choices;
    }

    public static ProgressionOfferRecord? BuildOfferRecord(Guid offerId, IEnumerable<string> spellIds)
    {
        var choices = ResolveChoices(spellIds);
        return choices.Count == 0 ? null : new ProgressionOfferRecord(offerId.ToString("D"), choices);
    }
}

internal static class ProgressionSnapshots
{
    public static ProgressionSnapshot Create(
        Guid playerId,
        int level,
        long totalExperience,
        long experience,
        ProgressionOfferRecord? pendingOffer)
    {
        var clampedLevel = Math.Max(0, level);
        return new ProgressionSnapshot(
            playerId,
            clampedLevel,
            Math.Max(0, totalExperience),
            Math.Max(0, experience),
            ProgressionRules.ExperienceRequiredForLevel(clampedLevel),
            pendingOffer);
    }
}
