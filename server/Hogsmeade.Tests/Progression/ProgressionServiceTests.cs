using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.Magic;
using Hogsmeade.Server.Modules.Progression;
using Hogsmeade.Server.Persistence.Stores;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Tests.Progression;

public sealed class ProgressionServiceTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    private static (ProgressionService Service, InMemoryEconomyDatabase Database, InMemoryEconomyStore EconomyStore) CreateService(
        InMemoryEconomyDatabase? database = null)
    {
        var db = database ?? new InMemoryEconomyDatabase();
        var store = new InMemoryProgressionStore(db);
        return (new ProgressionService(store), db, new InMemoryEconomyStore(db));
    }

    [Fact]
    public async Task NewPlayer_StartsAtLevelZeroWithNoExperience()
    {
        var (service, _, _) = CreateService();
        var playerId = Guid.NewGuid();

        var state = await service.GetOrCreateAsync(playerId);

        Assert.Equal(playerId, state.PlayerId);
        Assert.Equal(0, state.Level);
        Assert.Equal(0L, state.Experience);
        Assert.Equal(0L, state.TotalExperience);
        Assert.Equal(100L, state.ExperienceRequired);
        Assert.Null(state.PendingOffer);
    }

    [Fact]
    public async Task Award_260ExperienceAtLevelZero_ReachesLevelTwoWithCarryOver()
    {
        var (service, _, _) = CreateService();
        var playerId = Guid.NewGuid();

        var result = await service.AwardExperienceAsync(playerId, 260, "award-260");

        Assert.True(result.Success);
        Assert.False(result.IsReplay);
        Assert.Equal(0, result.PreviousLevel);
        Assert.Equal(2, result.State.Level);
        // 260 - 100 (level 0) - 150 (level 1) = 10 carry-over.
        Assert.Equal(10L, result.State.Experience);
        Assert.Equal(260L, result.State.TotalExperience);
        Assert.Equal(200L, result.State.ExperienceRequired);
    }

    [Fact]
    public async Task Award_SequentialReplay_DoesNotDuplicateExperience()
    {
        var (service, _, _) = CreateService();
        var playerId = Guid.NewGuid();

        var first = await service.AwardExperienceAsync(playerId, 40, "shared-key");
        Assert.True(first.Success);
        Assert.False(first.IsReplay);

        var replay = await service.AwardExperienceAsync(playerId, 40, "shared-key");
        Assert.True(replay.Success);
        Assert.True(replay.IsReplay);
        Assert.Equal(40L, replay.State.Experience);
        Assert.Equal(40L, replay.State.TotalExperience);
        Assert.Equal(0, replay.State.Level);
    }

    [Fact]
    public async Task Award_SameKeyDifferentAmount_ConflictsWithoutMutation()
    {
        var (service, _, _) = CreateService();
        var playerId = Guid.NewGuid();

        var first = await service.AwardExperienceAsync(playerId, 40, "shared-key");
        Assert.True(first.Success);

        var conflict = await service.AwardExperienceAsync(playerId, 41, "shared-key");
        Assert.False(conflict.Success);
        Assert.False(conflict.IsReplay);
        Assert.Equal(ErrorCode.IdempotencyConflict, conflict.ErrorCode);
        Assert.False(string.IsNullOrWhiteSpace(conflict.Message));

        var state = await service.GetOrCreateAsync(playerId);
        Assert.Equal(40L, state.Experience);
        Assert.Equal(40L, state.TotalExperience);
        Assert.Equal(0, state.Level);
    }

    [Fact]
    public async Task Award_ConcurrentDuplicates_AreAppliedExactlyOnce()
    {
        var (service, _, _) = CreateService();
        var playerId = Guid.NewGuid();

        var results = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() => service.AwardExperienceAsync(playerId, 25, "concurrent-key"))));

        Assert.Equal(8, results.Length);
        Assert.Single(results, r => r is { Success: true, IsReplay: false });
        Assert.All(results, r => Assert.True(r.Success));
        Assert.Equal(7, results.Count(r => r.IsReplay));

        var state = await service.GetOrCreateAsync(playerId);
        Assert.Equal(25L, state.Experience);
        Assert.Equal(25L, state.TotalExperience);
        Assert.Equal(0, state.Level);
    }

    [Fact]
    public async Task Award_RejectsNonPositiveAmount_AndInvalidKey()
    {
        var (service, _, _) = CreateService();
        var playerId = Guid.NewGuid();

        var zero = await service.AwardExperienceAsync(playerId, 0, "key-1");
        Assert.False(zero.Success);
        Assert.Equal(ErrorCode.InvalidPayload, zero.ErrorCode);

        var negative = await service.AwardExperienceAsync(playerId, -10, "key-2");
        Assert.False(negative.Success);
        Assert.Equal(ErrorCode.InvalidPayload, negative.ErrorCode);

        var blankKey = await service.AwardExperienceAsync(playerId, 10, "   ");
        Assert.False(blankKey.Success);
        Assert.Equal(ErrorCode.InvalidPayload, blankKey.ErrorCode);

        var controlKey = await service.AwardExperienceAsync(playerId, 10, "bad\u0001key");
        Assert.False(controlKey.Success);
        Assert.Equal(ErrorCode.InvalidPayload, controlKey.ErrorCode);

        var state = await service.GetOrCreateAsync(playerId);
        Assert.Equal(0L, state.TotalExperience);
    }

    [Fact]
    public async Task LevelUp_CreatesOfferWithThreeDistinctUnownedChoices()
    {
        var (service, db, economyStore) = CreateService();
        var playerId = Guid.NewGuid();
        await economyStore.EnsureItemsAsync(playerId, MagicCatalog.StarterItemIds);

        var result = await service.AwardExperienceAsync(playerId, 100, "level-up-1");

        Assert.True(result.Success);
        Assert.Equal(1, result.State.Level);
        Assert.NotNull(result.State.PendingOffer);
        var offer = result.State.PendingOffer!;
        Assert.False(string.IsNullOrWhiteSpace(offer.OfferId));
        Assert.Equal(3, offer.SpellChoices.Count);
        Assert.Equal(3, offer.SpellChoices.Select(c => c.SpellId).Distinct().Count());

        var owned = MagicCatalog.StarterItemIds.ToHashSet(StringComparer.Ordinal);
        Assert.All(offer.SpellChoices, choice =>
        {
            Assert.False(owned.Contains($"spell_{choice.SpellId}"), $"Offered already-owned spell {choice.SpellId}.");
            Assert.True(MagicCatalog.TryGetSpell(choice.SpellId, out _));
            Assert.False(string.IsNullOrWhiteSpace(choice.Name));
            Assert.False(string.IsNullOrWhiteSpace(choice.Category));
        });
    }

    [Fact]
    public async Task Offer_SurvivesNewStoreOverSharedDatabase_WithoutReroll()
    {
        var (service, db, economyStore) = CreateService();
        var playerId = Guid.NewGuid();
        await economyStore.EnsureItemsAsync(playerId, MagicCatalog.StarterItemIds);

        var award = await service.AwardExperienceAsync(playerId, 100, "level-up-1");
        var originalOffer = award.State.PendingOffer!;
        var originalChoices = originalOffer.SpellChoices.Select(c => c.SpellId).ToArray();

        // A brand-new store over the same database must see the identical pending offer.
        var reloaded = new ProgressionService(new InMemoryProgressionStore(db));
        var state = await reloaded.GetOrCreateAsync(playerId);
        Assert.NotNull(state.PendingOffer);
        var persistedOffer = state.PendingOffer!;
        Assert.Equal(originalOffer.OfferId, persistedOffer.OfferId);
        Assert.Equal(originalChoices, persistedOffer.SpellChoices.Select(c => c.SpellId).ToArray());

        // A later level-up must not reroll or replace the pending offer.
        var second = await reloaded.AwardExperienceAsync(playerId, 160, "level-up-2");
        Assert.True(second.Success);
        Assert.Equal(2, second.State.Level);
        Assert.Equal(10L, second.State.Experience);
        Assert.NotNull(second.State.PendingOffer);
        var preserved = second.State.PendingOffer!;
        Assert.Equal(originalOffer.OfferId, preserved.OfferId);
        Assert.Equal(originalChoices, preserved.SpellChoices.Select(c => c.SpellId).ToArray());
    }

    [Fact]
    public async Task SelectSpell_ConsumesOfferAndGrantsInventoryItem()
    {
        var (service, db, economyStore) = CreateService();
        var playerId = Guid.NewGuid();
        await economyStore.EnsureItemsAsync(playerId, MagicCatalog.StarterItemIds);

        var award = await service.AwardExperienceAsync(playerId, 100, "level-up-1");
        var offer = award.State.PendingOffer!;
        var choice = offer.SpellChoices[0];

        var selection = await service.SelectSpellAsync(playerId, offer.OfferId, choice.SpellId);

        Assert.True(selection.Success);
        Assert.False(selection.IsReplay);
        Assert.Equal(1, selection.State.Level);
        Assert.Null(selection.State.PendingOffer);

        var inventory = await economyStore.GetInventoryAsync(playerId);
        var item = Assert.Single(inventory, x => x.ItemId == $"spell_{choice.SpellId}");
        Assert.Equal(1, item.Quantity);
    }

    [Fact]
    public async Task SelectSpell_Replay_DoesNotDuplicateInventory()
    {
        var (service, db, economyStore) = CreateService();
        var playerId = Guid.NewGuid();
        await economyStore.EnsureItemsAsync(playerId, MagicCatalog.StarterItemIds);

        var award = await service.AwardExperienceAsync(playerId, 100, "level-up-1");
        var offer = award.State.PendingOffer!;
        var choice = offer.SpellChoices[0];

        var first = await service.SelectSpellAsync(playerId, offer.OfferId, choice.SpellId);
        Assert.True(first is { Success: true, IsReplay: false });

        var replay = await service.SelectSpellAsync(playerId, offer.OfferId, choice.SpellId);
        Assert.True(replay.Success);
        Assert.True(replay.IsReplay);

        var inventory = await economyStore.GetInventoryAsync(playerId);
        var item = Assert.Single(inventory, x => x.ItemId == $"spell_{choice.SpellId}");
        Assert.Equal(1, item.Quantity);
    }

    [Fact]
    public async Task SelectSpell_ConsumedOfferWithDifferentSpell_ConflictsWithoutMutation()
    {
        var (service, db, economyStore) = CreateService();
        var playerId = Guid.NewGuid();
        await economyStore.EnsureItemsAsync(playerId, MagicCatalog.StarterItemIds);

        var award = await service.AwardExperienceAsync(playerId, 100, "level-up-1");
        var offer = award.State.PendingOffer!;
        var firstChoice = offer.SpellChoices[0];
        var otherChoice = offer.SpellChoices[1];

        Assert.True((await service.SelectSpellAsync(playerId, offer.OfferId, firstChoice.SpellId)).Success);

        var conflict = await service.SelectSpellAsync(playerId, offer.OfferId, otherChoice.SpellId);
        Assert.False(conflict.Success);
        Assert.False(conflict.IsReplay);
        Assert.Equal(ErrorCode.Conflict, conflict.ErrorCode);

        var inventory = await economyStore.GetInventoryAsync(playerId);
        Assert.DoesNotContain(inventory, x => x.ItemId == $"spell_{otherChoice.SpellId}");
        Assert.Single(inventory, x => x.ItemId == $"spell_{firstChoice.SpellId}");
    }

    [Fact]
    public async Task SelectSpell_UnknownOrForeignOffer_ReturnsNotFoundAndKeepsPendingOffer()
    {
        var (service, db, economyStore) = CreateService();
        var playerId = Guid.NewGuid();
        var otherPlayerId = Guid.NewGuid();
        await economyStore.EnsureItemsAsync(playerId, MagicCatalog.StarterItemIds);
        await economyStore.EnsureItemsAsync(otherPlayerId, MagicCatalog.StarterItemIds);

        var award = await service.AwardExperienceAsync(playerId, 100, "level-up-1");
        var offer = award.State.PendingOffer!;

        var unknown = await service.SelectSpellAsync(playerId, Guid.NewGuid().ToString("D"), offer.SpellChoices[0].SpellId);
        Assert.False(unknown.Success);
        Assert.Equal(ErrorCode.NotFound, unknown.ErrorCode);

        var foreign = await service.SelectSpellAsync(otherPlayerId, offer.OfferId, offer.SpellChoices[0].SpellId);
        Assert.False(foreign.Success);
        Assert.Equal(ErrorCode.NotFound, foreign.ErrorCode);

        var invalidGuid = await service.SelectSpellAsync(playerId, "not-a-guid", offer.SpellChoices[0].SpellId);
        Assert.False(invalidGuid.Success);
        Assert.Equal(ErrorCode.NotFound, invalidGuid.ErrorCode);

        // The pending offer must remain intact after all failed attempts.
        var state = await service.GetOrCreateAsync(playerId);
        Assert.NotNull(state.PendingOffer);
        var pending = state.PendingOffer!;
        Assert.Equal(offer.OfferId, pending.OfferId);
    }

    [Fact]
    public async Task SelectSpell_NonOfferedSpell_ReturnsInvalidPayloadAndKeepsPendingOffer()
    {
        var (service, db, economyStore) = CreateService();
        var playerId = Guid.NewGuid();
        await economyStore.EnsureItemsAsync(playerId, MagicCatalog.StarterItemIds);

        var award = await service.AwardExperienceAsync(playerId, 100, "level-up-1");
        var offer = award.State.PendingOffer!;

        // A known spell that is not part of the pending offer.
        var outsider = MagicCatalog.Spells.First(s => offer.SpellChoices.All(c => c.SpellId != s.SpellId));
        var result = await service.SelectSpellAsync(playerId, offer.OfferId, outsider.SpellId);

        Assert.False(result.Success);
        Assert.False(result.IsReplay);
        Assert.Equal(ErrorCode.InvalidPayload, result.ErrorCode);

        var state = await service.GetOrCreateAsync(playerId);
        Assert.NotNull(state.PendingOffer);
        var pending = state.PendingOffer!;
        Assert.Equal(offer.OfferId, pending.OfferId);

        // Blank identifiers are rejected by the service before touching the store.
        var blank = await service.SelectSpellAsync(playerId, "  ", outsider.SpellId);
        Assert.False(blank.Success);
        Assert.Equal(ErrorCode.InvalidPayload, blank.ErrorCode);
    }

    [Fact]
    public async Task SelectSpell_ConcurrentSameChoice_IsIdempotent()
    {
        var (service, db, economyStore) = CreateService();
        var playerId = Guid.NewGuid();
        await economyStore.EnsureItemsAsync(playerId, MagicCatalog.StarterItemIds);

        var award = await service.AwardExperienceAsync(playerId, 100, "level-up-1");
        var offer = award.State.PendingOffer!;
        var choice = offer.SpellChoices[0].SpellId;

        var results = await Task.WhenAll(Enumerable.Range(0, 6)
            .Select(_ => Task.Run(() => service.SelectSpellAsync(playerId, offer.OfferId, choice))));

        Assert.All(results, r => Assert.True(r.Success));
        Assert.Single(results, r => r is { Success: true, IsReplay: false });
        Assert.Equal(5, results.Count(r => r.IsReplay));

        var inventory = await economyStore.GetInventoryAsync(playerId);
        var item = Assert.Single(inventory, x => x.ItemId == $"spell_{choice}");
        Assert.Equal(1, item.Quantity);
    }

    [Fact]
    public async Task LevelTwo_AppliesManaBonusesThroughEconomyService()
    {
        var db = new InMemoryEconomyDatabase();
        var time = new ManualTimeProvider(Start);
        var options = new MutableOptionsMonitor<ManaOptions>(new ManaOptions());
        var catalog = new ServerShopCatalog();
        var economyStore = new InMemoryEconomyStore(db, catalog, options, time);
        var progression = new ProgressionService(new InMemoryProgressionStore(db, time));
        var economy = new EconomyService(economyStore, catalog, options, time, progression: progression);
        var playerId = Guid.NewGuid();

        await economy.EnsureMagicItemsAsync(playerId, MagicCatalog.StarterItemIds);

        var baseMana = await economy.GetManaAsync(playerId);
        Assert.Equal(100.0, baseMana.MaxMana, 6);
        Assert.Equal(ManaOptions.DefaultRegenerationPercentPerMinute, baseMana.RegenerationPercentPerMinute, 6);

        var award = await progression.AwardExperienceAsync(playerId, 260, "level-up-260");
        Assert.True(award.Success);
        Assert.Equal(2, award.State.Level);

        var leveled = await economy.GetManaAsync(playerId);
        Assert.Equal(110.0, leveled.MaxMana, 6);
        Assert.Equal(ManaOptions.DefaultRegenerationPercentPerMinute + 1.0, leveled.RegenerationPercentPerMinute, 6);

        // Level 2 raises the cap to 110 but does not top up current mana: 100 - 3 (light with starter wand).
        var spent = await economy.SpendManaAsync(playerId, MagicCatalog.LightSpellId, MagicCatalog.StarterWandId);
        Assert.True(spent.Success);
        Assert.Equal(97.0, spent.Mana.CurrentMana, 6);
        Assert.Equal(110.0, spent.Mana.MaxMana, 6);

        // Restoring 50% adds 55 and clamps at 110, not at the old base of 100.
        var restored = await economy.RestoreManaAsync(playerId, 50);
        Assert.Equal(110.0, restored.CurrentMana, 6);
        Assert.Equal(110.0, restored.MaxMana, 6);
    }

    private sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public void Advance(TimeSpan delta) => _now += delta;

        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class MutableOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue { get; set; } = value;

        public T Get(string? name) => CurrentValue;

        public IDisposable OnChange(Action<T, string?> listener) => EmptyDisposable.Instance;

        private sealed class EmptyDisposable : IDisposable
        {
            public static readonly EmptyDisposable Instance = new();
            public void Dispose() { }
        }
    }
}
