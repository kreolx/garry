using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.Magic;
using Hogsmeade.Server.Modules.World;
using Hogsmeade.Server.Persistence.Stores;

namespace Hogsmeade.Tests.Magic;

public sealed class MagicCatalogTests
{
    [Fact]
    public void Catalog_HasTwoStarterSpellsAndFiveLessonsPerTeacher()
    {
        Assert.Equal(52, MagicCatalog.Spells.Count);
        Assert.Equal(10, MagicCatalog.Teachers.Count);
        Assert.All(MagicCatalog.Teachers, teacher =>
            Assert.Equal(5, MagicCatalog.Spells.Count(spell => spell.TeacherId == teacher.TeacherId)));
        Assert.Equal(5, MagicCatalog.Teachers.Select(teacher => teacher.Biome).Distinct().Count());
        Assert.True(MagicCatalog.TryGetSpell(MagicCatalog.LightSpellId, out var light));
        Assert.True(MagicCatalog.TryGetSpell(MagicCatalog.SnowmanSpellId, out var snowman));
        Assert.Equal(0, light.PriceGalleons);
        Assert.Equal(0, snowman.PriceGalleons);
        Assert.All(MagicCatalog.Spells.Where(spell => spell.TeacherId.Length > 0), spell => Assert.True(spell.PriceGalleons > 0));
    }

    [Fact]
    public void PlayableRing_ContainsVillageForestAndCastleTeachersOnFreeTiles()
    {
        var generator = new ChunkGenerator();
        var chunks = Enumerable.Range(0, WorldTopology.ChunkCount)
            .Select(x => generator.Generate(42, 1, x, 0))
            .ToArray();

        Assert.All(chunks, chunk =>
        {
            Assert.False(string.IsNullOrEmpty(chunk.Biome));
            var teacher = Assert.Single(chunk.Npcs, npc => npc.Role == "spell_teacher");
            Assert.True(MagicCatalog.TryGetTeacher(teacher.DialogueId, out var definition));
            Assert.Equal(chunk.Biome, definition.Biome);
            Assert.True(WorldCollision.IsCircleFree(
                new System.Numerics.Vector2(teacher.Position.X, teacher.Position.Y),
                10f,
                chunk.Collisions));
        });
        var teacherIds = chunks.Select(chunk => chunk.Npcs.Single(npc => npc.Role == "spell_teacher").DialogueId).Distinct().ToArray();
        Assert.Equal(4, teacherIds.Length);
        Assert.Contains("village_charms", teacherIds);
        Assert.Contains("forest_creatures", teacherIds);
        Assert.Contains("forest_growth", teacherIds);
        Assert.Contains("castle_transfiguration", teacherIds);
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

        Assert.Equal(3, inventory.Count);
        Assert.All(inventory, item => Assert.Equal(1, item.Quantity));
        Assert.Equal(MagicCatalog.StarterWandId, state.ActiveWandId);
        Assert.Equal(2, state.Spells.Count(spell => spell.Learned));
        Assert.Contains(state.Spells, spell => spell.SpellId == MagicCatalog.LightSpellId && spell.Learned);
        Assert.Contains(state.Spells, spell => spell.SpellId == MagicCatalog.SnowmanSpellId && spell.Learned);
        Assert.All(state.Spells.Where(spell => spell.TeacherId.Length > 0), spell => Assert.False(spell.Learned));
    }

    [Fact]
    public async Task LearnSpell_ChargesOnce_IsIdempotent_AndCannotUseRegularShop()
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
        Assert.Equal(ErrorCode.PermissionDenied, regularShop.ErrorCode);
        Assert.Equal(learned.Wallet.Galleons, regularShop.Wallet.Galleons);
        Assert.Contains(await service.GetInventoryAsync(accountId), item => item.ItemId == spell.ItemId && item.Quantity == 1);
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
