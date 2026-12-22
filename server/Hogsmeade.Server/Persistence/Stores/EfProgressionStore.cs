using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Magic;
using Hogsmeade.Server.Modules.Progression;
using Hogsmeade.Server.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Hogsmeade.Server.Persistence.Stores;

public sealed class EfProgressionStore(
    IDbContextFactory<HogsmeadeDbContext> contextFactory,
    ILogger<EfProgressionStore>? logger = null) : IProgressionStore
{
    public Task<ProgressionSnapshot> GetOrCreateAsync(Guid playerId, CancellationToken cancellationToken = default)
    {
        return PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
        {
            var now = PostgresTransactionRunner.UtcNow();
            await EfEconomyStore.EnsureAccountAsync(db, playerId, null, now, ct).ConfigureAwait(false);
            var progression = await LockProgressionForUpdateAsync(db, playerId, ct).ConfigureAwait(false);
            if (progression is null)
            {
                progression = CreateProgression(playerId, now);
                db.PlayerProgressions.Add(progression);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }

            var pendingOffer = await LoadPendingOfferAsync(db, playerId, ct).ConfigureAwait(false);
            return ProgressionSnapshots.Create(
                playerId,
                progression.Level,
                progression.TotalExperience,
                progression.Experience,
                pendingOffer);
        }, logger, cancellationToken);
    }

    public Task<ProgressionAwardResult> AwardExperienceAsync(
        Guid playerId,
        long amount,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        return PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
        {
            var now = PostgresTransactionRunner.UtcNow();
            await EfEconomyStore.EnsureAccountAsync(db, playerId, null, now, ct).ConfigureAwait(false);
            var progression = await LockProgressionForUpdateAsync(db, playerId, ct).ConfigureAwait(false);
            var progressionAdded = false;
            if (progression is null)
            {
                progression = CreateProgression(playerId, now);
                db.PlayerProgressions.Add(progression);
                progressionAdded = true;
            }

            var existingAward = await db.ExperienceAwards
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.PlayerId == playerId && x.IdempotencyKey == idempotencyKey, ct)
                .ConfigureAwait(false);
            if (existingAward is not null)
            {
                if (progressionAdded)
                {
                    await db.SaveChangesAsync(ct).ConfigureAwait(false);
                }

                var pendingOffer = await LoadPendingOfferAsync(db, playerId, ct).ConfigureAwait(false);
                var snapshot = ProgressionSnapshots.Create(
                    playerId,
                    progression.Level,
                    progression.TotalExperience,
                    progression.Experience,
                    pendingOffer);
                if (existingAward.Amount == amount)
                {
                    return new ProgressionAwardResult(
                        true,
                        true,
                        ErrorCode.Unspecified,
                        string.Empty,
                        snapshot,
                        progression.Level);
                }

                return new ProgressionAwardResult(
                    false,
                    false,
                    ErrorCode.IdempotencyConflict,
                    "Idempotency key was already used with a different experience amount.",
                    snapshot,
                    progression.Level);
            }

            var previousLevel = progression.Level;
            var applied = ProgressionLeveling.ApplyAward(
                progression.Level,
                progression.Experience,
                progression.TotalExperience,
                amount);
            progression.Level = applied.Level;
            progression.Experience = applied.Experience;
            progression.TotalExperience = applied.TotalExperience;
            progression.UpdatedAtUtc = now;

            db.ExperienceAwards.Add(new ExperienceAward
            {
                Id = Guid.NewGuid(),
                PlayerId = playerId,
                IdempotencyKey = idempotencyKey,
                Amount = amount,
                CreatedAtUtc = now,
            });

            var pending = await LoadPendingOfferAsync(db, playerId, ct).ConfigureAwait(false);
            if (progression.Level > previousLevel && pending is null)
            {
                var ownedItemIds = await db.InventoryItems
                    .AsNoTracking()
                    .Where(x => x.PlayerId == playerId && x.Quantity > 0)
                    .Select(x => x.ItemId)
                    .ToArrayAsync(ct)
                    .ConfigureAwait(false);
                var pickedSpellIds = ProgressionOffers.PickSpellIds(ownedItemIds);
                if (pickedSpellIds.Count > 0)
                {
                    var offer = new SpellChoiceOffer
                    {
                        Id = Guid.NewGuid(),
                        PlayerId = playerId,
                        Level = progression.Level,
                        SpellIdsJson = ProgressionOffers.SerializeSpellIds(pickedSpellIds),
                        SelectedSpellId = null,
                        CreatedAtUtc = now,
                        ConsumedAtUtc = null,
                    };
                    db.SpellChoiceOffers.Add(offer);
                    pending = ProgressionOffers.BuildOfferRecord(offer.Id, pickedSpellIds);
                }
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            var state = ProgressionSnapshots.Create(
                playerId,
                progression.Level,
                progression.TotalExperience,
                progression.Experience,
                pending);
            return new ProgressionAwardResult(
                true,
                false,
                ErrorCode.Unspecified,
                string.Empty,
                state,
                previousLevel);
        }, logger, cancellationToken);
    }

    public Task<ProgressionSelectionResult> SelectSpellAsync(
        Guid playerId,
        string offerId,
        string spellId,
        CancellationToken cancellationToken = default)
    {
        return PostgresTransactionRunner.ExecuteAsync(contextFactory, async (db, ct) =>
        {
            var now = PostgresTransactionRunner.UtcNow();
            await EfEconomyStore.EnsureAccountAsync(db, playerId, null, now, ct).ConfigureAwait(false);
            var progression = await LockProgressionForUpdateAsync(db, playerId, ct).ConfigureAwait(false);
            if (progression is null)
            {
                progression = CreateProgression(playerId, now);
                db.PlayerProgressions.Add(progression);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }

            if (!Guid.TryParse(offerId, out var offerGuid))
            {
                var pending = await LoadPendingOfferAsync(db, playerId, ct).ConfigureAwait(false);
                return new ProgressionSelectionResult(
                    false,
                    false,
                    ErrorCode.NotFound,
                    "Spell choice offer not found.",
                    BuildSnapshot(progression, pending));
            }

            var offer = await db.SpellChoiceOffers
                .FromSqlInterpolated($"SELECT * FROM spell_choice_offers WHERE id = {offerGuid} AND player_id = {playerId} FOR UPDATE")
                .SingleOrDefaultAsync(ct)
                .ConfigureAwait(false);
            if (offer is null)
            {
                var pending = await LoadPendingOfferAsync(db, playerId, ct).ConfigureAwait(false);
                return new ProgressionSelectionResult(
                    false,
                    false,
                    ErrorCode.NotFound,
                    "Spell choice offer not found.",
                    BuildSnapshot(progression, pending));
            }

            if (offer.ConsumedAtUtc is not null)
            {
                var pending = await LoadPendingOfferAsync(db, playerId, ct).ConfigureAwait(false);
                var snapshot = BuildSnapshot(progression, pending);
                if (string.Equals(offer.SelectedSpellId, spellId, StringComparison.Ordinal))
                {
                    return new ProgressionSelectionResult(true, true, ErrorCode.Unspecified, string.Empty, snapshot);
                }

                return new ProgressionSelectionResult(
                    false,
                    false,
                    ErrorCode.Conflict,
                    "Spell choice offer was already consumed with a different spell.",
                    snapshot);
            }

            var spellIds = ProgressionOffers.DeserializeSpellIds(offer.SpellIdsJson);
            var allowed = spellIds.Contains(spellId, StringComparer.Ordinal);
            if (!allowed || !MagicCatalog.TryGetSpell(spellId, out var spell))
            {
                var pending = await LoadPendingOfferAsync(db, playerId, ct).ConfigureAwait(false);
                return new ProgressionSelectionResult(
                    false,
                    false,
                    ErrorCode.InvalidPayload,
                    "Selected spell is not part of the pending offer.",
                    BuildSnapshot(progression, pending));
            }

            offer.SelectedSpellId = spellId;
            offer.ConsumedAtUtc = now;

            var itemId = spell.ItemId;
            var inventory = await db.InventoryItems
                .SingleOrDefaultAsync(x => x.PlayerId == playerId && x.ItemId == itemId, ct)
                .ConfigureAwait(false);
            if (inventory is null)
            {
                db.InventoryItems.Add(new InventoryItem
                {
                    Id = Guid.NewGuid(),
                    PlayerId = playerId,
                    ItemId = itemId,
                    Quantity = 1,
                    AcquiredAtUtc = now,
                    UpdatedAtUtc = now,
                });
            }
            else
            {
                if (inventory.Quantity < 1)
                {
                    inventory.Quantity = 1;
                }

                inventory.UpdatedAtUtc = now;
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            var remainingPending = await LoadPendingOfferAsync(db, playerId, ct).ConfigureAwait(false);
            return new ProgressionSelectionResult(
                true,
                false,
                ErrorCode.Unspecified,
                string.Empty,
                BuildSnapshot(progression, remainingPending));
        }, logger, cancellationToken);
    }

    private static PlayerProgression CreateProgression(Guid playerId, DateTimeOffset now) => new()
    {
        PlayerId = playerId,
        Level = 0,
        Experience = 0,
        TotalExperience = 0,
        UpdatedAtUtc = now,
    };

    private static Task<PlayerProgression?> LockProgressionForUpdateAsync(
        HogsmeadeDbContext db,
        Guid playerId,
        CancellationToken cancellationToken) =>
        db.PlayerProgressions
            .FromSqlInterpolated($"SELECT * FROM player_progressions WHERE player_id = {playerId} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken);

    private static async Task<ProgressionOfferRecord?> LoadPendingOfferAsync(
        HogsmeadeDbContext db,
        Guid playerId,
        CancellationToken cancellationToken)
    {
        var offer = await db.SpellChoiceOffers
            .AsNoTracking()
            .Where(x => x.PlayerId == playerId && x.ConsumedAtUtc == null)
            .OrderBy(x => x.CreatedAtUtc)
            .ThenBy(x => x.Id)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (offer is null)
        {
            return null;
        }

        var spellIds = ProgressionOffers.DeserializeSpellIds(offer.SpellIdsJson);
        return ProgressionOffers.BuildOfferRecord(offer.Id, spellIds);
    }

    private static ProgressionSnapshot BuildSnapshot(PlayerProgression progression, ProgressionOfferRecord? pendingOffer) =>
        ProgressionSnapshots.Create(
            progression.PlayerId,
            progression.Level,
            progression.TotalExperience,
            progression.Experience,
            pendingOffer);
}
