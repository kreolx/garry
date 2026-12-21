using System.Text.Json;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.Magic;
using Hogsmeade.Server.Persistence.Stores;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Tests.Economy;

public sealed class ManaTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 16, 10, 0, 0, TimeSpan.Zero);

    private static (EconomyService Service, ManualTimeProvider Time, MutableOptionsMonitor<ManaOptions> Options) CreateService()
    {
        var time = new ManualTimeProvider(Start);
        var options = new MutableOptionsMonitor<ManaOptions>(new ManaOptions());
        var db = new InMemoryEconomyDatabase();
        var catalog = new ServerShopCatalog();
        var store = new InMemoryEconomyStore(db, catalog, options, time);
        var service = new EconomyService(store, catalog, options, time);
        return (service, time, options);
    }

    private static (EconomyService Economy, AccountSettingsService Settings, ManualTimeProvider Time, MutableOptionsMonitor<ManaOptions> Options) CreateServicesWithSettings()
    {
        var time = new ManualTimeProvider(Start);
        var options = new MutableOptionsMonitor<ManaOptions>(new ManaOptions());
        var db = new InMemoryEconomyDatabase();
        var catalog = new ServerShopCatalog();
        var store = new InMemoryEconomyStore(db, catalog, options, time);
        var service = new EconomyService(store, catalog, options, time);
        var settings = new AccountSettingsService(new InMemoryAccountSettingsStore(db), catalog);
        return (service, settings, time, options);
    }

    private static async Task GrantGalleonsAsync(EconomyService service, Guid playerId, long amount, string key) =>
        await service.GrantAsync(playerId, new GrantRequestDto(amount, 0, "test_grant", key));

    private static async Task UpdateEquippedCosmeticsAsync(AccountSettingsService settings, Guid playerId, Dictionary<string, string> equipped)
    {
        var result = await settings.UpdateAsync(playerId, new UpdateAccountSettingsRequestDto("high", false, false, null, 0.7, equipped));
        Assert.True(result.Success, result.Message);
    }

    [Fact]
    public async Task NewPlayer_StartsWithFullBaseMana()
    {
        var (service, _, _) = CreateService();
        var playerId = Guid.NewGuid();

        var mana = await service.GetManaAsync(playerId);

        Assert.Equal(100.0, mana.CurrentMana, 6);
        Assert.Equal(100.0, mana.MaxMana, 6);
        Assert.Equal(ManaOptions.DefaultRegenerationPercentPerMinute, mana.RegenerationPercentPerMinute, 6);
    }

    [Fact]
    public async Task Catalog_AssignsDistinctPositiveMaxManaBonuses_AndFoodRestoreBounds()
    {
        var (service, _, _) = CreateService();
        var catalog = await service.GetCatalogAsync();

        var purchasable = catalog.Items
            .Where(x => (x.PriceGalleons > 0 || x.PriceTickets > 0) && !x.ItemId.StartsWith("broom_", StringComparison.Ordinal))
            .ToArray();
        Assert.All(purchasable, x => Assert.True(x.MaxManaBonus > 0, x.ItemId));
        Assert.Equal(purchasable.Length, purchasable.Select(x => x.MaxManaBonus).Distinct().Count());
        Assert.All(catalog.Items.Where(x => x.ItemId.StartsWith("broom_", StringComparison.Ordinal)), x => Assert.Equal(0, x.MaxManaBonus));
        Assert.All(MagicCatalog.StarterItemIds, starterId =>
        {
            var starter = Assert.Single(catalog.Items, x => x.ItemId == starterId);
            Assert.Equal(0, starter.MaxManaBonus);
        });

        var food = catalog.Items
            .Where(x => x.Kind == ShopItemKind.Consumable && x.ItemId != ServerShopCatalog.ManaPotionItemId)
            .ToArray();
        Assert.All(food, x =>
        {
            Assert.NotNull(x.ConsumeEffect);
            Assert.InRange(x.ConsumeEffect!.ManaRestorePercent, 1, 20);
        });

        var potion = Assert.Single(catalog.Items, x => x.ItemId == ServerShopCatalog.ManaPotionItemId);
        Assert.Equal(25L, potion.PriceGalleons);
        Assert.Equal(50, potion.ConsumeEffect!.ManaRestorePercent);
        Assert.False(potion.ConsumeEffect.CosmeticOnly);
    }

    [Fact]
    public async Task MaxMana_UsesEquippedCosmeticsAndActiveWand_NotAllOwnedItems()
    {
        var (service, settings, _, _) = CreateServicesWithSettings();
        var playerId = Guid.NewGuid();
        await service.EnsureMagicItemsAsync(playerId, MagicCatalog.StarterItemIds);

        var mana = await service.GetManaAsync(playerId);
        Assert.Equal(100.0, mana.MaxMana, 6);
        Assert.Equal(100.0, mana.CurrentMana, 6);

        await GrantGalleonsAsync(service, playerId, 1000, "grant-1");
        await service.PurchaseAsync(playerId, new PurchaseRequestDto("robe_emerald", 1, "buy-robe"));
        await service.PurchaseAsync(playerId, new PurchaseRequestDto("butterbeer", 3, "buy-beer"));
        await service.LearnSpellAsync(playerId, new PurchaseRequestDto("spell_push", 1, "learn-push"));

        mana = await service.GetManaAsync(playerId);
        Assert.Equal(100.0, mana.MaxMana, 6);
        Assert.Equal(100.0, mana.CurrentMana, 6);

        await UpdateEquippedCosmeticsAsync(settings, playerId, new Dictionary<string, string> { ["robe_color"] = "robe_emerald" });
        mana = await service.GetManaAsync(playerId);
        Assert.Equal(126.0, mana.MaxMana, 6);
        Assert.Equal(100.0, mana.CurrentMana, 6);

        await service.PurchaseAsync(playerId, new PurchaseRequestDto("scarf_gold", 1, "buy-scarf"));
        await service.PurchaseAsync(playerId, new PurchaseRequestDto("hat_burgundy", 1, "buy-hat"));
        await UpdateEquippedCosmeticsAsync(settings, playerId, new Dictionary<string, string>
        {
            ["robe_color"] = "robe_emerald",
            ["scarf_color"] = "scarf_gold",
            ["hat_color"] = "hat_burgundy",
        });
        mana = await service.GetManaAsync(playerId);
        Assert.Equal(202.0, mana.MaxMana, 6);
        Assert.Equal(100.0, mana.CurrentMana, 6);

        await UpdateEquippedCosmeticsAsync(settings, playerId, new Dictionary<string, string>
        {
            ["scarf_color"] = "scarf_gold",
            ["hat_color"] = "hat_burgundy",
        });
        mana = await service.GetManaAsync(playerId);
        Assert.Equal(176.0, mana.MaxMana, 6);
        Assert.Equal(100.0, mana.CurrentMana, 6);

        await UpdateEquippedCosmeticsAsync(settings, playerId, new Dictionary<string, string>());
        mana = await service.GetManaAsync(playerId);
        Assert.Equal(100.0, mana.MaxMana, 6);
        Assert.Equal(100.0, mana.CurrentMana, 6);

        var consume = await service.ConsumeAsync(playerId, new ConsumeRequestDto("butterbeer", "drink-beer"));
        Assert.True(consume.Success);
        Assert.NotNull(consume.Mana);
        Assert.Equal(100.0, consume.Mana.MaxMana, 6);
        mana = await service.GetManaAsync(playerId);
        Assert.Equal(100.0, mana.MaxMana, 6);

        await service.PurchaseAsync(playerId, new PurchaseRequestDto("wand_willow", 1, "buy-willow"));
        mana = await service.GetManaAsync(playerId);
        Assert.Equal(160.0, mana.MaxMana, 6);
        Assert.Equal(100.0, mana.CurrentMana, 6);

        await service.PurchaseAsync(playerId, new PurchaseRequestDto("wand_holly", 1, "buy-holly"));
        mana = await service.GetManaAsync(playerId);
        Assert.Equal(163.0, mana.MaxMana, 6);
        Assert.Equal(100.0, mana.CurrentMana, 6);
    }

    [Fact]
    public void EquippedCosmeticsParser_ReturnsOnlyValidKnownUniqueItemIds()
    {
        var tooLong = new string('a', 65);
        var validJson = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["robe_color"] = "robe_emerald",
            ["scarf_color"] = "robe_emerald",
            ["hat_color"] = "  hat_burgundy  ",
            ["unknown_slot"] = "festive_robe",
            ["wand_trail"] = 123,
            ["accessory_id"] = false,
            ["skin_id"] = "",
        });

        var parsed = EquippedCosmeticsParser.ParseEquippedItemIds(validJson);

        Assert.Equal(2, parsed.Count);
        Assert.Contains("robe_emerald", parsed);
        Assert.Contains("hat_burgundy", parsed);

        var invalidValuesJson = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["robe_color"] = "",
            ["scarf_color"] = "   ",
            ["hat_color"] = tooLong,
            ["wand_trail"] = "wand_trail_\nstarlight",
            ["accessory_id"] = "ctrl\u0001item",
            ["skin_id"] = null,
        });

        Assert.Empty(EquippedCosmeticsParser.ParseEquippedItemIds(invalidValuesJson));
        Assert.Empty(EquippedCosmeticsParser.ParseEquippedItemIds(null));
        Assert.Empty(EquippedCosmeticsParser.ParseEquippedItemIds(string.Empty));
        Assert.Empty(EquippedCosmeticsParser.ParseEquippedItemIds("   "));
        Assert.Empty(EquippedCosmeticsParser.ParseEquippedItemIds("{not-json"));
        Assert.Empty(EquippedCosmeticsParser.ParseEquippedItemIds("[]"));
        Assert.Empty(EquippedCosmeticsParser.ParseEquippedItemIds("\"robe_emerald\""));
        Assert.Empty(EquippedCosmeticsParser.ParseEquippedItemIds("42"));
        Assert.Empty(EquippedCosmeticsParser.ParseEquippedItemIds("null"));
    }

    [Fact]
    public void ManaCost_UsesCeilingAndMinimumOfOne()
    {
        MagicCatalog.TryGetSpell(MagicCatalog.LightSpellId, out var light);
        MagicCatalog.TryGetSpell(MagicCatalog.SnowmanSpellId, out var snowman);
        MagicCatalog.TryGetWand(MagicCatalog.StarterWandId, out var starterWand);
        MagicCatalog.TryGetWand("wand_elder", out var elderWand);
        MagicCatalog.TryGetWand("wand_holly", out var hollyWand);

        Assert.Equal(3, ManaDomain.CalculateManaCost(light, starterWand));
        Assert.Equal(2, ManaDomain.CalculateManaCost(light, elderWand));
        Assert.Equal(7, ManaDomain.CalculateManaCost(snowman, hollyWand));

        var cheap = new SpellDefinition("test", "t", "t", "t", "t", string.Empty, "village", 0, 1, 1, 1, 1, 0, MagicCatalog.CategoryJoke);
        Assert.Equal(1, ManaDomain.CalculateManaCost(cheap, elderWand));
    }

    [Fact]
    public void SpellCatalog_HasIndividualPositiveManaCosts()
    {
        Assert.All(MagicCatalog.Spells.Where(spell => spell.SpellId != MagicCatalog.MeditationSpellId), spell => Assert.True(spell.ManaCost > 0, spell.SpellId));
        Assert.Equal(3u, MagicCatalog.Spells.Single(s => s.SpellId == MagicCatalog.LightSpellId).ManaCost);
        Assert.Equal(8u, MagicCatalog.Spells.Single(s => s.SpellId == MagicCatalog.SnowmanSpellId).ManaCost);
        Assert.Equal(MagicCatalog.Spells.Count, MagicCatalog.Spells.Select(s => s.SpellId).Distinct().Count());
    }

    [Fact]
    public async Task SpendMana_DeductsCost_AndRegeneratesFromTimestamp()
    {
        var (service, time, options) = CreateService();
        options.CurrentValue.RegenerationPercentPerMinute = 1.0;
        var playerId = Guid.NewGuid();

        var first = await service.SpendManaAsync(playerId, MagicCatalog.LightSpellId, MagicCatalog.StarterWandId);
        Assert.True(first.Success);
        Assert.Equal(97.0, first.Mana.CurrentMana, 6);
        Assert.Equal(100.0, first.Mana.MaxMana, 6);

        time.Advance(TimeSpan.FromMinutes(2));
        var mana = await service.GetManaAsync(playerId);
        Assert.Equal(99.0, mana.CurrentMana, 6);

        time.Advance(TimeSpan.FromMinutes(5));
        mana = await service.GetManaAsync(playerId);
        Assert.Equal(100.0, mana.CurrentMana, 6);
    }

    [Fact]
    public async Task Regeneration_KeepsFractionalRemainder()
    {
        var (service, time, options) = CreateService();
        options.CurrentValue.RegenerationPercentPerMinute = 1.0;
        var playerId = Guid.NewGuid();
        await service.SpendManaAsync(playerId, MagicCatalog.LightSpellId, MagicCatalog.StarterWandId);

        time.Advance(TimeSpan.FromSeconds(30));
        var mana = await service.GetManaAsync(playerId);
        Assert.Equal(97.5, mana.CurrentMana, 6);
    }

    [Fact]
    public async Task Regeneration_AppliesOfflineElapsedTime()
    {
        var (service, time, _) = CreateService();
        var playerId = Guid.NewGuid();
        await service.SpendManaAsync(playerId, MagicCatalog.LightSpellId, MagicCatalog.StarterWandId);

        time.Advance(TimeSpan.FromHours(3));
        var mana = await service.GetManaAsync(playerId);
        Assert.Equal(100.0, mana.CurrentMana, 6);
    }

    [Fact]
    public async Task Regeneration_UsesLiveOptionsValue_AndFallsBackToDefaultWhenInvalid()
    {
        var (service, time, options) = CreateService();
        var playerId = Guid.NewGuid();
        await service.SpendManaAsync(playerId, MagicCatalog.LightSpellId, MagicCatalog.StarterWandId);

        options.CurrentValue.RegenerationPercentPerMinute = 2.0;
        time.Advance(TimeSpan.FromMinutes(1));
        var mana = await service.GetManaAsync(playerId);
        Assert.Equal(2.0, mana.RegenerationPercentPerMinute, 6);
        Assert.Equal(99.0, mana.CurrentMana, 6);

        options.CurrentValue.RegenerationPercentPerMinute = -5.0;
        time.Advance(TimeSpan.FromMinutes(1));
        mana = await service.GetManaAsync(playerId);
        Assert.Equal(ManaOptions.DefaultRegenerationPercentPerMinute, mana.RegenerationPercentPerMinute, 6);
        Assert.Equal(100.0, mana.CurrentMana, 6);

        options.CurrentValue.RegenerationPercentPerMinute = double.NaN;
        time.Advance(TimeSpan.FromMinutes(10));
        mana = await service.GetManaAsync(playerId);
        Assert.Equal(ManaOptions.DefaultRegenerationPercentPerMinute, mana.RegenerationPercentPerMinute, 6);
        Assert.Equal(100.0, mana.CurrentMana, 6);
    }

    [Fact]
    public void OptionsMonitor_ReloadsRegenerationWithoutRestart()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Mana:RegenerationPercentPerMinute"] = "1",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddEconomyModule();
        using var provider = services.BuildServiceProvider();
        var monitor = provider.GetRequiredService<IOptionsMonitor<ManaOptions>>();

        Assert.Equal(1.0, monitor.CurrentValue.RegenerationPercentPerMinute);
        configuration["Mana:RegenerationPercentPerMinute"] = "2.5";
        configuration.Reload();

        Assert.Equal(2.5, monitor.CurrentValue.RegenerationPercentPerMinute);
    }

    [Fact]
    public async Task SpendMana_InsufficientMana_ReturnsErrorWithoutNegativeMana()
    {
        var (service, _, _) = CreateService();
        var playerId = Guid.NewGuid();

        for (var i = 0; i < 33; i++)
        {
            var result = await service.SpendManaAsync(playerId, MagicCatalog.LightSpellId, MagicCatalog.StarterWandId);
            Assert.True(result.Success, $"cast {i} should succeed");
        }

        var failed = await service.SpendManaAsync(playerId, MagicCatalog.LightSpellId, MagicCatalog.StarterWandId);
        Assert.False(failed.Success);
        Assert.Equal(ErrorCode.InsufficientMana, failed.ErrorCode);
        Assert.False(string.IsNullOrWhiteSpace(failed.Message));
        Assert.Contains("манн", failed.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1.0, failed.Mana.CurrentMana, 6);

        var mana = await service.GetManaAsync(playerId);
        Assert.Equal(1.0, mana.CurrentMana, 6);
        Assert.True(mana.CurrentMana >= 0);
    }

    [Fact]
    public async Task RestoreMana_AddsPercentOfMax_AndClampsToMax()
    {
        var (service, _, _) = CreateService();
        var playerId = Guid.NewGuid();

        for (var i = 0; i < 20; i++)
        {
            await service.SpendManaAsync(playerId, MagicCatalog.LightSpellId, MagicCatalog.StarterWandId);
        }

        var restored = await service.RestoreManaAsync(playerId, 50);
        Assert.Equal(90.0, restored.CurrentMana, 6);
        Assert.Equal(100.0, restored.MaxMana, 6);

        var clamped = await service.RestoreManaAsync(playerId, 50);
        Assert.Equal(100.0, clamped.CurrentMana, 6);

        var negative = await service.RestoreManaAsync(playerId, -25);
        Assert.Equal(100.0, negative.CurrentMana, 6);

        var nan = await service.RestoreManaAsync(playerId, double.NaN);
        Assert.Equal(100.0, nan.CurrentMana, 6);
    }

    [Fact]
    public async Task SpendMana_RejectsUnknownSpellOrWand()
    {
        var (service, _, _) = CreateService();
        var playerId = Guid.NewGuid();

        var unknownSpell = await service.SpendManaAsync(playerId, "avada", MagicCatalog.StarterWandId);
        var unknownWand = await service.SpendManaAsync(playerId, MagicCatalog.LightSpellId, "wand_unknown");

        Assert.False(unknownSpell.Success);
        Assert.Equal(ErrorCode.NotFound, unknownSpell.ErrorCode);
        Assert.False(unknownWand.Success);
        Assert.Equal(ErrorCode.NotFound, unknownWand.ErrorCode);
        Assert.Equal(100.0, unknownSpell.Mana.CurrentMana, 6);
    }

    [Fact]
    public async Task SpendMana_ConcurrentCasts_NeverGoNegativeOrLoseUpdates()
    {
        var (service, _, _) = CreateService();
        var playerId = Guid.NewGuid();

        var results = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(_ => Task.Run(() => service.SpendManaAsync(playerId, MagicCatalog.LightSpellId, MagicCatalog.StarterWandId))));

        Assert.All(results, x => Assert.True(x.Success));
        Assert.Equal(20, results.Select(x => x.Mana.CurrentMana).Distinct().Count());
        var mana = await service.GetManaAsync(playerId);
        Assert.Equal(40.0, mana.CurrentMana, 6);
    }

    [Fact]
    public async Task ManaPotion_RestoresHalfOfMax()
    {
        var (service, _, _) = CreateService();
        var playerId = Guid.NewGuid();
        await GrantGalleonsAsync(service, playerId, 100, "grant-1");
        await service.PurchaseAsync(playerId, new PurchaseRequestDto(ServerShopCatalog.ManaPotionItemId, 2, "buy-potion"));

        for (var i = 0; i < 17; i++)
        {
            await service.SpendManaAsync(playerId, MagicCatalog.LightSpellId, MagicCatalog.StarterWandId);
        }

        var drink = await service.ConsumeAsync(playerId, new ConsumeRequestDto(ServerShopCatalog.ManaPotionItemId, "drink-1"));
        Assert.True(drink.Success);
        Assert.NotNull(drink.Mana);
        Assert.Equal(50.0, drink.ManaRestored, 6);
        Assert.Equal(99.0, drink.Mana!.CurrentMana, 6);
        Assert.Equal(100.0, drink.Mana.MaxMana, 6);
        Assert.Equal(1, drink.RemainingQuantity);
    }

    [Fact]
    public async Task ManaRestore_ClampsToMax()
    {
        var (service, _, _) = CreateService();
        var playerId = Guid.NewGuid();
        await GrantGalleonsAsync(service, playerId, 100, "grant-1");
        await service.PurchaseAsync(playerId, new PurchaseRequestDto("butterbeer", 1, "buy-beer"));

        var atFull = await service.ConsumeAsync(playerId, new ConsumeRequestDto("butterbeer", "eat-full"));
        Assert.True(atFull.Success);
        Assert.Equal(100.0, atFull.Mana!.MaxMana, 6);
        Assert.Equal(0.0, atFull.ManaRestored, 6);
        Assert.Equal(100.0, atFull.Mana.CurrentMana, 6);
    }

    [Fact]
    public async Task Food_RestoresFixedPercentOfMax()
    {
        var (service, _, _) = CreateService();
        var playerId = Guid.NewGuid();
        await GrantGalleonsAsync(service, playerId, 100, "grant-1");
        await service.PurchaseAsync(playerId, new PurchaseRequestDto("butterbeer", 1, "buy-beer"));

        await service.SpendManaAsync(playerId, MagicCatalog.LightSpellId, MagicCatalog.StarterWandId);
        var result = await service.ConsumeAsync(playerId, new ConsumeRequestDto("butterbeer", "eat-1"));

        Assert.True(result.Success);
        Assert.NotNull(result.Mana);
        Assert.Equal(3.0, result.ManaRestored, 6);
        Assert.Equal(100.0, result.Mana!.CurrentMana, 6);
        Assert.Equal(100.0, result.Mana.MaxMana, 6);
        var current = await service.GetManaAsync(playerId);
        Assert.Equal(result.Mana.CurrentMana, current.CurrentMana, 6);
        Assert.Equal(result.Mana.MaxMana, current.MaxMana, 6);
    }

    [Fact]
    public async Task Consume_Replay_DoesNotRestoreManaTwice_AndDoesNotMutateState()
    {
        var (service, time, _) = CreateService();
        var playerId = Guid.NewGuid();
        await GrantGalleonsAsync(service, playerId, 100, "grant-1");
        await service.PurchaseAsync(playerId, new PurchaseRequestDto(ServerShopCatalog.ManaPotionItemId, 2, "buy-potion"));
        for (var i = 0; i < 17; i++)
        {
            await service.SpendManaAsync(playerId, MagicCatalog.LightSpellId, MagicCatalog.StarterWandId);
        }

        var first = await service.ConsumeAsync(playerId, new ConsumeRequestDto(ServerShopCatalog.ManaPotionItemId, "drink-1"));
        Assert.True(first.Success);
        Assert.Equal(1, first.RemainingQuantity);
        Assert.Equal(50.0, first.ManaRestored, 6);
        var stateAfterFirst = await service.GetManaAsync(playerId);
        Assert.Equal(99.0, stateAfterFirst.CurrentMana, 6);
        Assert.Equal(100.0, stateAfterFirst.MaxMana, 6);

        time.Advance(TimeSpan.FromMinutes(10));
        var replay = await service.ConsumeAsync(playerId, new ConsumeRequestDto(ServerShopCatalog.ManaPotionItemId, "drink-1"));

        Assert.True(replay.IsReplay);
        Assert.Equal(first.LedgerEntryId, replay.LedgerEntryId);
        Assert.Null(replay.Mana);
        Assert.Equal(first.ManaRestored, replay.ManaRestored);

        var current = await service.GetManaAsync(playerId);
        Assert.Equal(100.0, current.CurrentMana, 6);
        Assert.Equal(100.0, current.MaxMana, 6);
        Assert.Equal(1, (await service.GetInventoryAsync(playerId)).Single(x => x.ItemId == ServerShopCatalog.ManaPotionItemId).Quantity);
    }

    [Fact]
    public void ConsumeReceipt_WithoutMana_RoundTripsAsReplayable()
    {
        var encoded = LedgerReceipt.EncodeConsume("cosmetic_consumable", 1, 0, 10, 0, 2);

        Assert.True(LedgerReceipt.TryDecodeConsume(encoded, out var decoded));
        Assert.Equal("cosmetic_consumable", decoded.ItemId);
        Assert.Null(decoded.ManaCurrent);
        Assert.Null(decoded.ManaMax);
        Assert.Null(decoded.ManaRestored);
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
