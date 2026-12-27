using System.Net;
using System.Net.Http.Json;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Persistence.Stores;

namespace Hogsmeade.Tests.Economy;

public sealed class AccountSettingsTests
{
    private static (AccountSettingsService Settings, EconomyService Economy) CreateServices()
    {
        var db = new InMemoryEconomyDatabase();
        var catalog = new ServerShopCatalog();
        var economy = new EconomyService(new InMemoryEconomyStore(db), catalog);
        var settings = new AccountSettingsService(new InMemoryAccountSettingsStore(db), catalog);
        return (settings, economy);
    }

    private static UpdateAccountSettingsRequestDto ValidRequest(
        string quality = "low",
        bool reducedMotion = true,
        bool mute = true,
        double volume = 0.4,
        Dictionary<string, string>? equipped = null) =>
        new(quality, reducedMotion, mute, null, volume, equipped);

    [Fact]
    public async Task GetSettings_ReturnsValidatedDefaults()
    {
        var (settings, _) = CreateServices();
        var playerId = Guid.NewGuid();

        var result = await settings.GetAsync(playerId);

        Assert.True(result.Success);
        Assert.NotNull(result.Settings);
        Assert.Equal("high", result.Settings.Quality);
        Assert.False(result.Settings.ReducedMotion);
        Assert.False(result.Settings.Mute);
        Assert.Equal(0.7, result.Settings.Volume);
        Assert.Empty(result.Settings.EquippedCosmetics);
    }

    [Theory]
    [InlineData("ultra", 0.5)]
    [InlineData("high", -0.1)]
    [InlineData("low", 1.1)]
    [InlineData("low", double.NaN)]
    [InlineData("low", double.PositiveInfinity)]
    public async Task UpdateSettings_RejectsInvalidQualityAndVolume(string quality, double volume)
    {
        var (settings, _) = CreateServices();
        var result = await settings.UpdateAsync(Guid.NewGuid(), ValidRequest(quality: quality, volume: volume));

        Assert.False(result.Success);
        Assert.Equal(ErrorCode.InvalidPayload, result.ErrorCode);
    }

    [Fact]
    public async Task UpdateSettings_RejectsMissingRequiredFieldsAndConflictingMuteAliases()
    {
        var (settings, _) = CreateServices();
        var playerId = Guid.NewGuid();

        var missing = await settings.UpdateAsync(playerId, new UpdateAccountSettingsRequestDto("high", true, null, null, 0.5, null));
        var conflict = await settings.UpdateAsync(playerId, new UpdateAccountSettingsRequestDto("high", true, true, false, 0.5, null));
        var acceptedAlias = await settings.UpdateAsync(playerId, new UpdateAccountSettingsRequestDto("high", false, null, true, 0.5, null));

        Assert.Equal(ErrorCode.InvalidPayload, missing.ErrorCode);
        Assert.Equal(ErrorCode.InvalidPayload, conflict.ErrorCode);
        Assert.True(acceptedAlias.Success);
        Assert.True(acceptedAlias.Settings!.Mute);
    }

    [Fact]
    public async Task UpdateSettings_PersistsSanitizedCanonicalJson()
    {
        var (settings, economy) = CreateServices();
        var db = new InMemoryEconomyDatabase();
        var rawStore = new InMemoryAccountSettingsStore(db);
        var svc = new AccountSettingsService(rawStore, new ServerShopCatalog());
        var playerId = Guid.NewGuid();

        var result = await svc.UpdateAsync(playerId, ValidRequest());
        var snapshot = await rawStore.GetAsync(playerId);

        Assert.True(result.Success);
        Assert.DoesNotContain("<", snapshot.SettingsJson);
        Assert.True(snapshot.SettingsJson.Length <= AccountSettingsService.MaxSettingsJsonLength);
        Assert.Equal("{\"quality\":\"low\",\"reducedMotion\":true,\"mute\":true,\"volume\":0.4}", snapshot.SettingsJson);

        var reloaded = await new AccountSettingsService(rawStore, new ServerShopCatalog()).GetAsync(playerId);
        Assert.Equal(result.Settings!.Quality, reloaded.Settings!.Quality);
        Assert.Equal(result.Settings.ReducedMotion, reloaded.Settings.ReducedMotion);
        Assert.Equal(result.Settings.Mute, reloaded.Settings.Mute);
        Assert.Equal(result.Settings.Volume, reloaded.Settings.Volume);
        Assert.Equal(result.Settings.EquippedCosmetics, reloaded.Settings.EquippedCosmetics);
        _ = economy;
    }

    [Fact]
    public async Task UpdateSettings_EnforcesOwnershipAndSlotMatching()
    {
        var (settings, economy) = CreateServices();
        var playerId = Guid.NewGuid();
        await economy.GrantAsync(playerId, new GrantRequestDto(100, 10, "grant", "g1"));

        var unowned = await settings.UpdateAsync(playerId, ValidRequest(equipped: new() { ["robe_color"] = "festive_robe" }));
        Assert.False(unowned.Success);
        Assert.Equal(ErrorCode.PermissionDenied, unowned.ErrorCode);

        await economy.PurchaseAsync(playerId, new PurchaseRequestDto("festive_robe", 1, "buy-robe"));
        await economy.RedeemAsync(playerId, new RedeemRequestDto("scarf_frost_knit", "redeem-scarf"));

        var wrongSlot = await settings.UpdateAsync(playerId, ValidRequest(equipped: new() { ["accessory_id"] = "festive_robe" }));
        var unknownSlot = await settings.UpdateAsync(playerId, ValidRequest(equipped: new() { ["wings"] = "festive_robe" }));
        var unknownItem = await settings.UpdateAsync(playerId, ValidRequest(equipped: new() { ["robe_color"] = "nonexistent" }));

        Assert.Equal(ErrorCode.InvalidPayload, wrongSlot.ErrorCode);
        Assert.Equal(ErrorCode.InvalidPayload, unknownSlot.ErrorCode);
        Assert.Equal(ErrorCode.NotFound, unknownItem.ErrorCode);

        var equipped = await settings.UpdateAsync(playerId, ValidRequest(equipped: new()
        {
            ["robe_color"] = "festive_robe",
            ["accessory_id"] = "scarf_frost_knit",
        }));

        Assert.True(equipped.Success);
        Assert.Equal("festive_robe", equipped.Settings!.EquippedCosmetics["robe_color"]);
        Assert.Equal("scarf_frost_knit", equipped.Settings.EquippedCosmetics["accessory_id"]);
    }

    [Fact]
    public async Task UpdateSettings_OmittedEquipmentPreservesExisting_AndEmptyDictionaryUnequips()
    {
        var (settings, economy) = CreateServices();
        var playerId = Guid.NewGuid();
        await economy.GrantAsync(playerId, new GrantRequestDto(100, 0, "grant", "g1"));
        await economy.PurchaseAsync(playerId, new PurchaseRequestDto("festive_robe", 1, "buy-robe"));
        await settings.UpdateAsync(playerId, ValidRequest(equipped: new() { ["robe_color"] = "festive_robe" }));

        var volumeOnly = await settings.UpdateAsync(playerId, ValidRequest(volume: 0.9, equipped: null));
        Assert.Equal("festive_robe", volumeOnly.Settings!.EquippedCosmetics["robe_color"]);

        var unequip = await settings.UpdateAsync(playerId, ValidRequest(equipped: new() { ["robe_color"] = "" }));
        Assert.Empty(unequip.Settings!.EquippedCosmetics);
    }

    [Fact]
    public async Task UpdateSettings_StoresSpellBarAndTutorialMarks_AndPreservesThemWhenOmitted()
    {
        var (settings, _) = CreateServices();
        var playerId = Guid.NewGuid();
        string[] bar = ["lumos", "", "stupefy"];

        var initial = await settings.GetAsync(playerId);
        Assert.Null(initial.Settings!.SpellBar);
        Assert.False(initial.Settings.TutorialDone);

        await settings.UpdateAsync(playerId, ValidRequest() with { SpellBar = bar, TutorialDone = true, HintsSeen = true });
        await settings.UpdateAsync(playerId, ValidRequest(volume: 0.9));
        await settings.UpdateAsync(playerId, ValidRequest(volume: 0.9) with { TutorialDone = false });

        var reloaded = (await settings.GetAsync(playerId)).Settings!;
        Assert.Equal(bar, reloaded.SpellBar);
        Assert.True(reloaded.TutorialDone);
        Assert.True(reloaded.HintsSeen);
        Assert.Equal(0.9, reloaded.Volume);

        await settings.UpdateAsync(playerId, ValidRequest() with { SpellBar = [] });
        Assert.Empty((await settings.GetAsync(playerId)).Settings!.SpellBar!);
    }

    [Fact]
    public async Task UpdateSettings_RejectsInvalidSpellBar()
    {
        var (settings, _) = CreateServices();
        string[][] invalid = [["a", "b", "c", "d", "e", "f", "g"], ["<script>"], [new string('x', 65)], [null!]];

        foreach (var bar in invalid)
        {
            var result = await settings.UpdateAsync(Guid.NewGuid(), ValidRequest() with { SpellBar = bar });
            Assert.Equal(ErrorCode.InvalidPayload, result.ErrorCode);
        }
    }

    [Fact]
    public async Task SettingsEndpoints_RequireAuth_AndSupportGetPut_AndRedeemEndpointWorks()
    {
        using var server = EconomyTestHost.CreateServer();
        using var anonymous = server.CreateClient();

        var getAnon = await anonymous.GetAsync("/api/account/settings");
        var putAnon = await anonymous.PutAsJsonAsync("/api/account/settings", new { quality = "high", reducedMotion = false, mute = false, volume = 0.7 });
        var redeemAnon = await anonymous.PostAsJsonAsync("/api/economy/redeem", new { itemId = "scarf_frost_knit", idempotencyKey = "r1" });

        Assert.Equal(HttpStatusCode.Unauthorized, getAnon.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, putAnon.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, redeemAnon.StatusCode);

        using var client = await EconomyTestHost.CreateAuthenticatedClientAsync(server);
        var initial = await client.GetFromJsonAsync<AccountSettingsResultDto>("/api/account/settings");
        Assert.True(initial!.Success);
        Assert.Equal("high", initial.Settings!.Quality);

        var put = await client.PutAsJsonAsync("/api/account/settings", new
        {
            quality = "low",
            reducedMotion = true,
            mute = true,
            volume = 0.25,
            equippedCosmetics = new Dictionary<string, string>(),
        });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        var invalidPut = await client.PutAsJsonAsync("/api/account/settings", new { quality = "ultra", reducedMotion = false, mute = false, volume = 0.5 });
        Assert.Equal(HttpStatusCode.BadRequest, invalidPut.StatusCode);

        await client.PostAsJsonAsync("/api/economy/dev/grant", new { galleons = 0, tickets = 5, idempotencyKey = "g1" });
        var redeem = await client.PostAsJsonAsync("/api/economy/redeem", new { itemId = "scarf_frost_knit", idempotencyKey = "r1" });
        Assert.Equal(HttpStatusCode.OK, redeem.StatusCode);
        var redeemed = (await redeem.Content.ReadFromJsonAsync<RedeemResultDto>())!;
        Assert.True(redeemed.Success);
        Assert.Equal(2L, redeemed.Wallet.Tickets);

        var equip = await client.PutAsJsonAsync("/api/account/settings", new
        {
            quality = "low",
            reducedMotion = true,
            mute = true,
            volume = 0.25,
            equippedCosmetics = new Dictionary<string, string> { ["accessory_id"] = "scarf_frost_knit" },
        });
        Assert.Equal(HttpStatusCode.OK, equip.StatusCode);
        var equipped = (await equip.Content.ReadFromJsonAsync<AccountSettingsResultDto>())!;
        Assert.Equal("scarf_frost_knit", equipped.Settings!.EquippedCosmetics["accessory_id"]);

        var reloaded = await client.GetFromJsonAsync<AccountSettingsResultDto>("/api/account/settings");
        Assert.Equal("low", reloaded!.Settings!.Quality);
        Assert.Equal(0.25, reloaded.Settings.Volume);
    }
}
