using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.Magic;
using Hogsmeade.Server.Modules.World;
using Hogsmeade.Server.Persistence.Stores;

namespace Hogsmeade.Tests.Magic;

public sealed class MagicCatalogTests
{
    [Fact]
    public void Catalog_HasExpectedSpellAndTeacherCounts_AndValidCategories()
    {
        Assert.Equal(76, MagicCatalog.Spells.Count);
        Assert.Equal(15, MagicCatalog.Teachers.Count);
        Assert.Equal(5, MagicCatalog.Teachers.Select(teacher => teacher.Biome).Distinct().Count());
        Assert.All(MagicCatalog.Teachers.GroupBy(teacher => teacher.Biome), group => Assert.Equal(3, group.Count()));

        var validCategories = new[]
        {
            MagicCatalog.CategoryJoke,
            MagicCatalog.CategoryDamage,
            MagicCatalog.CategoryHealing,
            MagicCatalog.CategoryProtection,
        };
        Assert.All(MagicCatalog.Spells, spell => Assert.Contains(spell.Category, validCategories));
        Assert.Equal(52, MagicCatalog.Spells.Count(spell => spell.Category == MagicCatalog.CategoryJoke));
        Assert.Equal(12, MagicCatalog.Spells.Count(spell => spell.Category == MagicCatalog.CategoryDamage));
        Assert.Equal(8, MagicCatalog.Spells.Count(spell => spell.Category == MagicCatalog.CategoryHealing));
        Assert.Equal(4, MagicCatalog.Spells.Count(spell => spell.Category == MagicCatalog.CategoryProtection));

        Assert.True(MagicCatalog.TryGetSpell(MagicCatalog.LightSpellId, out var light));
        Assert.True(MagicCatalog.TryGetSpell(MagicCatalog.SnowmanSpellId, out var snowman));
        Assert.Equal(0, light.PriceGalleons);
        Assert.Equal(0, snowman.PriceGalleons);
        Assert.Equal(MagicCatalog.CategoryJoke, light.Category);
        Assert.Equal(MagicCatalog.CategoryJoke, snowman.Category);
        Assert.Equal(7, MagicCatalog.Spells.Count(spell => spell.TeacherId.Length == 0));
        Assert.All(MagicCatalog.Spells.Where(spell => spell.TeacherId.Length > 0), spell => Assert.True(spell.PriceGalleons > 0));

        var expectedLessonCounts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["village_charms"] = 5,
            ["village_tricks"] = 5,
            ["village_dueling"] = 4,
            ["forest_creatures"] = 5,
            ["forest_growth"] = 5,
            ["forest_combat"] = 4,
            ["lake_ice"] = 5,
            ["lake_water"] = 5,
            ["lake_dark"] = 4,
            ["mountain_wind"] = 5,
            ["mountain_echo"] = 5,
            ["mountain_healing"] = 4,
            ["castle_transfiguration"] = 5,
            ["castle_illusions"] = 5,
            ["castle_healing"] = 3,
        };
        Assert.Equal(MagicCatalog.Teachers.Count, expectedLessonCounts.Count);
        foreach (var teacher in MagicCatalog.Teachers)
        {
            Assert.True(expectedLessonCounts.TryGetValue(teacher.TeacherId, out var expectedCount), $"Unexpected teacher '{teacher.TeacherId}'.");
            var lessons = MagicCatalog.Spells.Where(spell => spell.TeacherId == teacher.TeacherId).ToArray();
            Assert.Equal(expectedCount, lessons.Length);
            Assert.All(lessons, spell =>
            {
                Assert.True(spell.PriceGalleons > 0, $"Spell '{spell.SpellId}' must have a positive price.");
                Assert.Equal(teacher.Biome, spell.Biome);
            });
        }
    }

    [Fact]
    public void Catalog_Teachers_HaveExpectedGenders()
    {
        var expectedGenders = new Dictionary<string, NpcGender>(StringComparer.Ordinal)
        {
            ["village_tricks"] = NpcGender.Female,
            ["forest_growth"] = NpcGender.Female,
            ["lake_ice"] = NpcGender.Female,
            ["mountain_echo"] = NpcGender.Female,
            ["mountain_healing"] = NpcGender.Female,
            ["castle_transfiguration"] = NpcGender.Female,
            ["castle_healing"] = NpcGender.Female,
            ["village_charms"] = NpcGender.Male,
            ["village_dueling"] = NpcGender.Male,
            ["forest_creatures"] = NpcGender.Male,
            ["forest_combat"] = NpcGender.Male,
            ["lake_water"] = NpcGender.Male,
            ["lake_dark"] = NpcGender.Male,
            ["mountain_wind"] = NpcGender.Male,
            ["castle_illusions"] = NpcGender.Male,
        };

        Assert.Equal(15, MagicCatalog.Teachers.Count);
        Assert.Equal(expectedGenders.Count, MagicCatalog.Teachers.Count);
        Assert.Equal(
            expectedGenders.Keys.OrderBy(id => id, StringComparer.Ordinal),
            MagicCatalog.Teachers.Select(t => t.TeacherId).OrderBy(id => id, StringComparer.Ordinal));
        foreach (var teacher in MagicCatalog.Teachers)
        {
            Assert.True(expectedGenders.TryGetValue(teacher.TeacherId, out var expectedGender), $"Unexpected teacher '{teacher.TeacherId}'.");
            Assert.Equal(expectedGender, teacher.Gender);
        }
    }

    [Fact]
    public void PlayableWorld_ContainsAllFifteenTeachersOnFreeTiles()
    {
        var generator = new ChunkGenerator();
        var chunks = Enumerable.Range(WorldTopology.ChunkMinY, WorldTopology.ChunkRows)
            .SelectMany(y => Enumerable.Range(WorldTopology.ChunkMinX, WorldTopology.ChunkColumns)
                .Where(x => WorldTopology.IsPlayableChunk(x, y))
                .Select(x => generator.Generate(42, 1, x, y)))
            .ToArray();
        var teacherIds = new List<string>();

        Assert.Equal(81, chunks.Length);
        Assert.Equal(WorldTopology.ChunkCount, chunks.Length);
        Assert.All(chunks, chunk =>
        {
            Assert.True(WorldTopology.IsPlayableChunk(chunk.ChunkX, chunk.ChunkY));
            Assert.False(string.IsNullOrEmpty(chunk.Biome));
            var teachers = chunk.Npcs.Where(npc => npc.Role == "spell_teacher").ToArray();
            Assert.Equal(WorldTopology.IsVillageOriginChunk(chunk.ChunkX, chunk.ChunkY) ? 15 : 0, teachers.Length);
            foreach (var teacher in teachers)
            {
                Assert.True(MagicCatalog.TryGetTeacher(teacher.DialogueId, out _));
                Assert.True(WorldCollision.IsCircleFree(
                    new System.Numerics.Vector2(teacher.Position.X, teacher.Position.Y),
                    10f,
                    chunk.Collisions));
                teacherIds.Add(teacher.DialogueId);
            }
        });

        Assert.Equal(15, teacherIds.Count);
        Assert.Equal(15, teacherIds.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(
            MagicCatalog.Teachers.Select(t => t.TeacherId).OrderBy(id => id, StringComparer.Ordinal),
            teacherIds.OrderBy(id => id, StringComparer.Ordinal));
    }

    [Fact]
    public void LegacyChunks_ContainCatalogTeacherMatchingCoordinates()
    {
        var generator = new ChunkGenerator();
        // Non-playable chunks inside and outside the 9x9 grid still generate legacy village-style content
        // with one catalog teacher per chunk; scan a wide grid and ensure all 15 catalog teachers appear.
        var chunks = Enumerable.Range(-12, 25)
            .SelectMany(x => Enumerable.Range(-12, 25).Select(y => (X: x, Y: y)))
            .Where(c => !WorldTopology.IsPlayableChunk(c.X, c.Y))
            .Select(c => generator.Generate(42, 1, c.X, c.Y))
            .ToArray();

        Assert.NotEmpty(chunks);
        Assert.All(chunks, chunk =>
        {
            Assert.False(WorldTopology.IsPlayableChunk(chunk.ChunkX, chunk.ChunkY));
            var teacher = Assert.Single(chunk.Npcs, npc => npc.Role == "spell_teacher");
            Assert.True(MagicCatalog.TryGetTeacher(teacher.DialogueId, out var definition));
            Assert.Equal(MagicCatalog.TeacherForChunk(chunk.ChunkX, chunk.ChunkY).TeacherId, teacher.DialogueId);
            Assert.Equal(chunk.Biome, definition.Biome);
        });
        Assert.Equal(
            MagicCatalog.Teachers.Select(t => t.TeacherId).OrderBy(id => id, StringComparer.Ordinal),
            chunks.Select(chunk => chunk.Npcs.Single(npc => npc.Role == "spell_teacher").DialogueId)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(id => id, StringComparer.Ordinal));
    }

    [Fact]
    public async Task StarterItems_AreGrantedOnce_AndActivateWorstWand()
    {
        var service = CreateService(out _);
        var accountId = Guid.NewGuid();

        await service.EnsureWalletAsync(accountId, "Wizard");
        await service.EnsureMagicItemsAsync(accountId, MagicCatalog.StarterItemIds);
        await service.EnsureMagicItemsAsync(accountId, MagicCatalog.StarterItemIds);
        var inventory = await service.GetInventoryAsync(accountId);
        var state = MagicCatalog.BuildMagicState(inventory);

        Assert.Equal(4, inventory.Count);
        Assert.All(inventory, item => Assert.Equal(1, item.Quantity));
        Assert.Equal(MagicCatalog.StarterWandId, state.ActiveWandId);
        Assert.Equal(3, state.Spells.Count(spell => spell.Learned));
        Assert.Contains(state.Spells, spell => spell.SpellId == MagicCatalog.LightSpellId && spell.Learned);
        Assert.Contains(state.Spells, spell => spell.SpellId == MagicCatalog.SnowmanSpellId && spell.Learned);
        Assert.Contains(state.Spells, spell => spell.SpellId == MagicCatalog.MeditationSpellId && spell.Learned);
        Assert.All(state.Spells.Where(spell => spell.TeacherId.Length > 0), spell => Assert.False(spell.Learned));
    }

    [Fact]
    public async Task LearnSpell_ChargesOnce_IsIdempotent_AndRegularShopAfterLearningIsNonChargingDuplicate()
    {
        var service = CreateService(out _);
        var accountId = Guid.NewGuid();
        await service.GrantAsync(accountId, new GrantRequestDto(100, 0, "test", "grant"));
        MagicCatalog.TryGetSpell("push", out var spell);

        var request = new PurchaseRequestDto(spell.ItemId, 1, "learn-push");
        var learned = await service.LearnSpellAsync(accountId, request);
        var replay = await service.LearnSpellAsync(accountId, request);
        var duplicate = await service.LearnSpellAsync(accountId, request with { IdempotencyKey = "learn-push-new-key" });
        var regularShop = await service.PurchaseAsync(accountId, request with { IdempotencyKey = "shop-push" });

        Assert.True(learned.Success);
        Assert.Equal(100 - spell.PriceGalleons, learned.Wallet.Galleons);
        Assert.True(replay.Success);
        Assert.True(replay.IsReplay);
        Assert.Equal(learned.Wallet.Galleons, replay.Wallet.Galleons);
        Assert.False(duplicate.Success);
        Assert.Equal(ErrorCode.Conflict, duplicate.ErrorCode);
        Assert.Equal(learned.Wallet.Galleons, duplicate.Wallet.Galleons);
        Assert.False(regularShop.Success);
        Assert.Equal(ErrorCode.Conflict, regularShop.ErrorCode);
        Assert.Equal(learned.Wallet.Galleons, regularShop.Wallet.Galleons);
        Assert.Contains(await service.GetInventoryAsync(accountId), item => item.ItemId == spell.ItemId && item.Quantity == 1);
    }

    [Fact]
    public async Task PurchaseSpell_BuysUnownedSpell_ChargesOnce_AndRejectsQuantityAboveOneWithoutMutation()
    {
        var service = CreateService(out _);
        var accountId = Guid.NewGuid();
        await service.GrantAsync(accountId, new GrantRequestDto(100, 0, "test", "grant"));
        Assert.True(MagicCatalog.TryGetSpell("stupefy", out var spell));
        Assert.True(spell.PriceGalleons > 0);

        var request = new PurchaseRequestDto(spell.ItemId, 1, "buy-stupefy");
        var purchase = await service.PurchaseAsync(accountId, request);
        var replay = await service.PurchaseAsync(accountId, request);
        var bulk = await service.PurchaseAsync(accountId, request with { IdempotencyKey = "buy-stupefy-x2", Quantity = 2 });

        Assert.True(purchase.Success);
        Assert.False(purchase.IsReplay);
        Assert.Equal(100 - spell.PriceGalleons, purchase.Wallet.Galleons);
        Assert.True(replay.Success);
        Assert.True(replay.IsReplay);
        Assert.Equal(purchase.Wallet.Galleons, replay.Wallet.Galleons);
        Assert.False(bulk.Success);
        Assert.Equal(ErrorCode.InvalidPayload, bulk.ErrorCode);
        Assert.Equal(purchase.Wallet.Galleons, bulk.Wallet.Galleons);

        var inventory = await service.GetInventoryAsync(accountId);
        Assert.Contains(inventory, item => item.ItemId == spell.ItemId && item.Quantity == 1);
        Assert.DoesNotContain(inventory, item => item.ItemId == spell.ItemId && item.Quantity > 1);
    }

    [Fact]
    public async Task BuyingBetterWand_ActivatesItWithoutChangingStarterOwnership()
    {
        var service = CreateService(out _);
        var accountId = Guid.NewGuid();
        await service.GrantAsync(accountId, new GrantRequestDto(100, 0, "test", "grant-wand"));
        await service.EnsureMagicItemsAsync(accountId, MagicCatalog.StarterItemIds);

        var purchase = await service.PurchaseAsync(accountId, new PurchaseRequestDto("wand_willow", 1, "buy-willow"));
        var state = MagicCatalog.BuildMagicState(await service.GetInventoryAsync(accountId));

        Assert.True(purchase.Success);
        Assert.Equal("wand_willow", state.ActiveWandId);
        Assert.Contains(state.Wands, wand => wand.ItemId == MagicCatalog.StarterWandId && wand.Owned);
        Assert.Contains(state.Wands, wand => wand.ItemId == "wand_willow" && wand.Owned && wand.Speed > 1f);
    }

    private static EconomyService CreateService(out InMemoryEconomyDatabase database)
    {
        database = new InMemoryEconomyDatabase();
        return new EconomyService(new InMemoryEconomyStore(database), new ServerShopCatalog());
    }
}
