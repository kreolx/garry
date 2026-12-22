using System.Runtime.CompilerServices;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Magic;
using Hogsmeade.Server.Modules.Progression;
using Hogsmeade.Server.Persistence.Entities;

namespace Hogsmeade.Server.Persistence.Stores;

public sealed class InMemoryProgressionStore : IProgressionStore
{
    private static readonly InMemoryEconomyDatabase DefaultDatabase = new();
    private static readonly ConditionalWeakTable<InMemoryEconomyDatabase, ProgressionMemory> MemoryByDatabase = new();

    private readonly InMemoryEconomyDatabase _database;
    private readonly TimeProvider _timeProvider;

    public InMemoryProgressionStore(InMemoryEconomyDatabase? database = null, TimeProvider? timeProvider = null)
    {
        _database = database ?? DefaultDatabase;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<ProgressionSnapshot> GetOrCreateAsync(Guid playerId, CancellationToken cancellationToken = default)
    {
        using var _ = await _database.LockPlayerAsync(playerId, cancellationToken).ConfigureAwait(false);
        var memory = MemoryByDatabase.GetValue(_database, static _ => new ProgressionMemory());
        lock (memory.Sync)
        {
            var now = Now();
            EnsureAccountLocked(playerId, now);
            var progression = GetOrCreateProgressionLocked(memory, playerId, now);
            var pending = FindPendingOfferLocked(memory, playerId);
            return BuildSnapshot(progression, pending);
        }
    }

    public async Task<ProgressionAwardResult> AwardExperienceAsync(
        Guid playerId,
        long amount,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        using var _ = await _database.LockPlayerAsync(playerId, cancellationToken).ConfigureAwait(false);
        var memory = MemoryByDatabase.GetValue(_database, static _ => new ProgressionMemory());
        lock (memory.Sync)
        {
            var now = Now();
            EnsureAccountLocked(playerId, now);
            var progression = GetOrCreateProgressionLocked(memory, playerId, now);

            if (memory.AwardsByKey.TryGetValue((playerId, idempotencyKey), out var existingAward))
            {
                var pendingOffer = FindPendingOfferLocked(memory, playerId);
                var snapshot = BuildSnapshot(progression, pendingOffer);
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

            memory.AwardsByKey[(playerId, idempotencyKey)] = new AwardEntry
            {
                Id = Guid.NewGuid(),
                PlayerId = playerId,
                IdempotencyKey = idempotencyKey,
                Amount = amount,
                CreatedAtUtc = now,
            };

            var pending = FindPendingOfferLocked(memory, playerId);
            if (progression.Level > previousLevel && pending is null)
            {
                var ownedItemIds = _database.Inventory.Values
                    .Where(x => x.PlayerId == playerId && x.Quantity > 0)
                    .Select(x => x.ItemId)
                    .ToArray();
                var pickedSpellIds = ProgressionOffers.PickSpellIds(ownedItemIds);
                if (pickedSpellIds.Count > 0)
                {
                    var offer = new OfferEntry
                    {
                        Id = Guid.NewGuid(),
                        PlayerId = playerId,
                        Level = progression.Level,
                        SpellIds = pickedSpellIds.ToArray(),
                        SelectedSpellId = null,
                        CreatedAtUtc = now,
                        ConsumedAtUtc = null,
                    };
                    memory.Offers[offer.Id] = offer;
                    pending = offer;
                }
            }

            return new ProgressionAwardResult(
                true,
                false,
                ErrorCode.Unspecified,
                string.Empty,
                BuildSnapshot(progression, pending),
                previousLevel);
        }
    }

    public async Task<ProgressionSelectionResult> SelectSpellAsync(
        Guid playerId,
        string offerId,
        string spellId,
        CancellationToken cancellationToken = default)
    {
        using var _ = await _database.LockPlayerAsync(playerId, cancellationToken).ConfigureAwait(false);
        var memory = MemoryByDatabase.GetValue(_database, static _ => new ProgressionMemory());
        lock (memory.Sync)
        {
            var now = Now();
            EnsureAccountLocked(playerId, now);
            var progression = GetOrCreateProgressionLocked(memory, playerId, now);

            if (!Guid.TryParse(offerId, out var offerGuid)
                || !memory.Offers.TryGetValue(offerGuid, out var offer)
                || offer.PlayerId != playerId)
            {
                var pendingOffer = FindPendingOfferLocked(memory, playerId);
                return new ProgressionSelectionResult(
                    false,
                    false,
                    ErrorCode.NotFound,
                    "Spell choice offer not found.",
                    BuildSnapshot(progression, pendingOffer));
            }

            if (offer.ConsumedAtUtc is not null)
            {
                var pendingOffer = FindPendingOfferLocked(memory, playerId);
                var snapshot = BuildSnapshot(progression, pendingOffer);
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

            var allowed = offer.SpellIds.Contains(spellId, StringComparer.Ordinal);
            if (!allowed || !MagicCatalog.TryGetSpell(spellId, out var spell))
            {
                var pendingOffer = FindPendingOfferLocked(memory, playerId);
                return new ProgressionSelectionResult(
                    false,
                    false,
                    ErrorCode.InvalidPayload,
                    "Selected spell is not part of the pending offer.",
                    BuildSnapshot(progression, pendingOffer));
            }

            offer.SelectedSpellId = spellId;
            offer.ConsumedAtUtc = now;

            var itemId = spell.ItemId;
            var key = (playerId, itemId);
            if (_database.Inventory.TryGetValue(key, out var inventory))
            {
                if (inventory.Quantity < 1)
                {
                    inventory.Quantity = 1;
                }

                inventory.UpdatedAtUtc = now;
            }
            else
            {
                _database.Inventory[key] = new InventoryItem
                {
                    Id = Guid.NewGuid(),
                    PlayerId = playerId,
                    ItemId = itemId,
                    Quantity = 1,
                    AcquiredAtUtc = now,
                    UpdatedAtUtc = now,
                };
            }

            var remainingPending = FindPendingOfferLocked(memory, playerId);
            return new ProgressionSelectionResult(
                true,
                false,
                ErrorCode.Unspecified,
                string.Empty,
                BuildSnapshot(progression, remainingPending));
        }
    }

    private DateTimeOffset Now()
    {
        var now = _timeProvider.GetUtcNow();
        return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
    }

    private void EnsureAccountLocked(Guid playerId, DateTimeOffset now)
    {
        if (!_database.Accounts.ContainsKey(playerId))
        {
            _database.Accounts[playerId] = new Account
            {
                Id = playerId,
                Provider = "dev",
                ExternalId = playerId.ToString("D"),
                DisplayName = "DevWizard",
                CreatedAtUtc = now,
                LastLoginAtUtc = now,
            };
        }
    }

    private static PlayerProgressionEntry GetOrCreateProgressionLocked(
        ProgressionMemory memory,
        Guid playerId,
        DateTimeOffset now)
    {
        if (!memory.Progressions.TryGetValue(playerId, out var progression))
        {
            progression = new PlayerProgressionEntry
            {
                PlayerId = playerId,
                Level = 0,
                Experience = 0,
                TotalExperience = 0,
                UpdatedAtUtc = now,
            };
            memory.Progressions[playerId] = progression;
        }

        return progression;
    }

    private static OfferEntry? FindPendingOfferLocked(ProgressionMemory memory, Guid playerId)
    {
        OfferEntry? pending = null;
        foreach (var offer in memory.Offers.Values)
        {
            if (offer.PlayerId != playerId || offer.ConsumedAtUtc is not null)
            {
                continue;
            }

            if (pending is null
                || offer.CreatedAtUtc < pending.CreatedAtUtc
                || (offer.CreatedAtUtc == pending.CreatedAtUtc && offer.Id.CompareTo(pending.Id) < 0))
            {
                pending = offer;
            }
        }

        return pending;
    }

    private static ProgressionSnapshot BuildSnapshot(PlayerProgressionEntry progression, OfferEntry? pendingOffer)
    {
        var offerRecord = pendingOffer is null
            ? null
            : ProgressionOffers.BuildOfferRecord(pendingOffer.Id, pendingOffer.SpellIds);
        return ProgressionSnapshots.Create(
            progression.PlayerId,
            progression.Level,
            progression.TotalExperience,
            progression.Experience,
            offerRecord);
    }

    private sealed class ProgressionMemory
    {
        public object Sync { get; } = new();
        public Dictionary<Guid, PlayerProgressionEntry> Progressions { get; } = [];
        public Dictionary<Guid, OfferEntry> Offers { get; } = [];
        public Dictionary<(Guid PlayerId, string IdempotencyKey), AwardEntry> AwardsByKey { get; } = [];
    }

    private sealed class PlayerProgressionEntry
    {
        public Guid PlayerId { get; init; }
        public int Level { get; set; }
        public long Experience { get; set; }
        public long TotalExperience { get; set; }
        public DateTimeOffset UpdatedAtUtc { get; set; }
    }

    private sealed class OfferEntry
    {
        public Guid Id { get; init; }
        public Guid PlayerId { get; init; }
        public int Level { get; init; }
        public string[] SpellIds { get; init; } = [];
        public string? SelectedSpellId { get; set; }
        public DateTimeOffset CreatedAtUtc { get; init; }
        public DateTimeOffset? ConsumedAtUtc { get; set; }
    }

    private sealed class AwardEntry
    {
        public Guid Id { get; init; }
        public Guid PlayerId { get; init; }
        public string IdempotencyKey { get; init; } = string.Empty;
        public long Amount { get; init; }
        public DateTimeOffset CreatedAtUtc { get; init; }
    }
}
