using System.Net;
using System.Net.Http.Json;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.Realtime;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Hogsmeade.Tests.Realtime;

public sealed class AppearanceBroadcastTests
{
    private static readonly TimeSpan SnapshotTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public void Resolve_NullOrEmptyEquipped_WithRealCatalog_ReturnsDefaults()
    {
        var catalog = new ServerShopCatalog();

        AssertDefaultAppearance(PlayerAppearanceResolver.Resolve(null, catalog));
        AssertDefaultAppearance(PlayerAppearanceResolver.Resolve(new Dictionary<string, string>(), catalog));
    }

    [Fact]
    public void Resolve_EquippedWardrobeAndAccessory_ResolvesCatalogValues()
    {
        var catalog = new ServerShopCatalog();
        var equipped = new Dictionary<string, string>
        {
            ["robe_color"] = "festive_robe",
            ["scarf_color"] = "scarf_gold",
            ["hat_color"] = "hat_burgundy",
            ["accessory_id"] = "scarf_frost_knit",
        };

        var appearance = PlayerAppearanceResolver.Resolve(equipped, catalog);

        Assert.Equal("default", appearance.SkinId);
        Assert.Equal("festive_burgundy", appearance.RobeColor);
        Assert.Equal("gold", appearance.ScarfColor);
        Assert.Equal("burgundy", appearance.HatColor);
        Assert.Equal("scarf_frost_knit", appearance.AccessoryId);
    }

    [Fact]
    public void Resolve_CrossSlotAndUnknownItems_FallBackToDefaultColors()
    {
        var catalog = new ServerShopCatalog();
        var equipped = new Dictionary<string, string>
        {
            ["robe_color"] = "scarf_gold",
            ["scarf_color"] = "robe_emerald",
            ["hat_color"] = "nonexistent",
        };

        AssertDefaultAppearance(PlayerAppearanceResolver.Resolve(equipped, catalog));
    }

    [Theory]
    [InlineData("robe_color", "scarf_gold")]
    [InlineData("robe_color", "hat_burgundy")]
    [InlineData("robe_color", "butterbeer")]
    [InlineData("robe_color", "nonexistent")]
    [InlineData("scarf_color", "robe_emerald")]
    [InlineData("scarf_color", "festive_robe")]
    [InlineData("scarf_color", "nonexistent")]
    [InlineData("hat_color", "scarf_gold")]
    [InlineData("hat_color", "robe_plum")]
    [InlineData("hat_color", "nonexistent")]
    public void Resolve_InvalidItemInColorSlot_FallsBackToDefaultOnlyForThatSlot(string slot, string itemId)
    {
        var catalog = new ServerShopCatalog();
        var equipped = new Dictionary<string, string>
        {
            ["robe_color"] = "robe_emerald",
            ["scarf_color"] = "scarf_gold",
            ["hat_color"] = "hat_burgundy",
            [slot] = itemId,
        };

        var appearance = PlayerAppearanceResolver.Resolve(equipped, catalog);

        Assert.Equal("default", appearance.SkinId);
        Assert.Equal("none", appearance.AccessoryId);
        Assert.Equal(slot == "robe_color" ? "navy" : "emerald", appearance.RobeColor);
        Assert.Equal(slot == "scarf_color" ? "ember" : "gold", appearance.ScarfColor);
        Assert.Equal(slot == "hat_color" ? "midnight" : "burgundy", appearance.HatColor);
    }

    [Fact]
    public void Resolve_NullCatalog_FallsBackToDefaultColors_ButCopiesSkinAndAccessory()
    {
        var equipped = new Dictionary<string, string>
        {
            ["skin_id"] = "skin_frost",
            ["robe_color"] = "robe_emerald",
            ["scarf_color"] = "scarf_gold",
            ["hat_color"] = "hat_burgundy",
            ["accessory_id"] = "scarf_frost_knit",
        };

        var appearance = PlayerAppearanceResolver.Resolve(equipped, null);

        Assert.Equal("skin_frost", appearance.SkinId);
        Assert.Equal("scarf_frost_knit", appearance.AccessoryId);
        Assert.Equal("navy", appearance.RobeColor);
        Assert.Equal("ember", appearance.ScarfColor);
        Assert.Equal("midnight", appearance.HatColor);
    }

    [Theory]
    [InlineData("robe_emerald", "robe_color", "emerald")]
    [InlineData("robe_plum", "robe_color", "plum")]
    [InlineData("scarf_gold", "scarf_color", "gold")]
    [InlineData("scarf_crimson", "scarf_color", "crimson")]
    [InlineData("scarf_frost", "scarf_color", "frost")]
    [InlineData("scarf_pine", "scarf_color", "pine")]
    [InlineData("hat_burgundy", "hat_color", "burgundy")]
    [InlineData("hat_forest", "hat_color", "forest")]
    [InlineData("hat_plum", "hat_color", "plum")]
    [InlineData("hat_snow", "hat_color", "snow")]
    public void Resolve_NewWardrobeItems_ResolveExpectedSlotValues(string itemId, string slot, string expectedValue)
    {
        var catalog = new ServerShopCatalog();
        var equipped = new Dictionary<string, string> { [slot] = itemId };

        var appearance = PlayerAppearanceResolver.Resolve(equipped, catalog);

        var actual = slot switch
        {
            "robe_color" => appearance.RobeColor,
            "scarf_color" => appearance.ScarfColor,
            "hat_color" => appearance.HatColor,
            _ => throw new ArgumentOutOfRangeException(nameof(slot), slot, "Unsupported wardrobe slot."),
        };

        Assert.Equal(expectedValue, actual);
        Assert.Equal("default", appearance.SkinId);
        Assert.Equal("none", appearance.AccessoryId);
        if (slot != "robe_color")
        {
            Assert.Equal("navy", appearance.RobeColor);
        }

        if (slot != "scarf_color")
        {
            Assert.Equal("ember", appearance.ScarfColor);
        }

        if (slot != "hat_color")
        {
            Assert.Equal("midnight", appearance.HatColor);
        }
    }

    [Fact]
    public async Task EquippedCosmetics_BroadcastToOtherPlayerInSnapshots_AndUpdateLive()
    {
        using var fixture = new RealtimeServerFixture();
        var (cookieA, _, _) = await fixture.LoginAsync("Albus");
        var (cookieB, _, _) = await fixture.LoginAsync("Severus");

        // Wardrobe cost: 45 + 25 + 25 + 50 + 30 + 40 = 215 galleons; scarf_frost_knit costs 3 tickets.
        await fixture.GrantAsync(cookieA, 300, 3);
        foreach (var itemId in new[] { "robe_emerald", "scarf_gold", "hat_burgundy", "robe_plum", "scarf_crimson", "hat_snow" })
        {
            await PurchaseAsync(fixture, cookieA, itemId);
        }

        await RedeemAsync(fixture, cookieA, "scarf_frost_knit");
        await PutEquippedCosmeticsAsync(fixture, cookieA, new Dictionary<string, string>
        {
            ["robe_color"] = "robe_emerald",
            ["scarf_color"] = "scarf_gold",
            ["hat_color"] = "hat_burgundy",
            ["accessory_id"] = "scarf_frost_knit",
        });

        // Observer joins first; player A then joins the same instance with cosmetics already equipped.
        await using var wsB = await fixture.ConnectAsync(cookieB);
        await wsB.HelloAsync();
        var assignmentB = await wsB.JoinAsync();

        await using var wsA = await fixture.ConnectAsync(cookieA);
        await wsA.HelloAsync();
        var assignmentA = await wsA.JoinAsync(assignmentB.DistrictId, assignmentB.InstanceId);
        Assert.Equal(assignmentB.InstanceId, assignmentA.InstanceId);

        // B sees A's initially equipped appearance in a snapshot.
        var initialSnapshot = await wsB.WaitForAsync(
            MessageType.Snapshot,
            Snapshot.Parser,
            s => HasPlayerAppearance(s, wsA.PlayerId, "emerald", "gold", "burgundy", "scarf_frost_knit"),
            SnapshotTimeout);

        var initialA = Assert.Single(initialSnapshot.Players, p => p.PlayerId == wsA.PlayerId);
        Assert.Equal("Albus", initialA.DisplayName);
        Assert.Equal("default", initialA.Appearance.SkinId);
        Assert.Equal("emerald", initialA.Appearance.RobeColor);
        Assert.Equal("gold", initialA.Appearance.ScarfColor);
        Assert.Equal("burgundy", initialA.Appearance.HatColor);
        Assert.Equal("scarf_frost_knit", initialA.Appearance.AccessoryId);

        // A also receives its own equipped appearance in snapshots.
        await wsA.WaitForAsync(
            MessageType.Snapshot,
            Snapshot.Parser,
            s => HasPlayerAppearance(s, wsA.PlayerId, "emerald", "gold", "burgundy", "scarf_frost_knit"),
            SnapshotTimeout);

        // Live update: A swaps all color slots and unequips the accessory without rejoining.
        await PutEquippedCosmeticsAsync(fixture, cookieA, new Dictionary<string, string>
        {
            ["robe_color"] = "robe_plum",
            ["scarf_color"] = "scarf_crimson",
            ["hat_color"] = "hat_snow",
            ["accessory_id"] = string.Empty,
        });

        var updatedSnapshot = await wsB.WaitForAsync(
            MessageType.Snapshot,
            Snapshot.Parser,
            s => HasPlayerAppearance(s, wsA.PlayerId, "plum", "crimson", "snow", "none"),
            SnapshotTimeout);

        var updatedA = Assert.Single(updatedSnapshot.Players, p => p.PlayerId == wsA.PlayerId);
        Assert.Equal("default", updatedA.Appearance.SkinId);
        Assert.Equal("plum", updatedA.Appearance.RobeColor);
        Assert.Equal("crimson", updatedA.Appearance.ScarfColor);
        Assert.Equal("snow", updatedA.Appearance.HatColor);
        Assert.Equal("none", updatedA.Appearance.AccessoryId);

        // Unequipping everything broadcasts catalog-independent defaults to B.
        await PutEquippedCosmeticsAsync(fixture, cookieA, new Dictionary<string, string>());

        var clearedSnapshot = await wsB.WaitForAsync(
            MessageType.Snapshot,
            Snapshot.Parser,
            s => HasPlayerAppearance(s, wsA.PlayerId, "navy", "ember", "midnight", "none"),
            SnapshotTimeout);

        var clearedA = Assert.Single(clearedSnapshot.Players, p => p.PlayerId == wsA.PlayerId);
        Assert.Equal("default", clearedA.Appearance.SkinId);
        Assert.Equal("navy", clearedA.Appearance.RobeColor);
        Assert.Equal("ember", clearedA.Appearance.ScarfColor);
        Assert.Equal("midnight", clearedA.Appearance.HatColor);
        Assert.Equal("none", clearedA.Appearance.AccessoryId);
    }

    private static bool HasPlayerAppearance(
        Snapshot snapshot,
        string playerId,
        string robeColor,
        string scarfColor,
        string hatColor,
        string accessoryId) =>
        snapshot.Players.Any(p =>
            p.PlayerId == playerId
            && p.Appearance is not null
            && p.Appearance.RobeColor == robeColor
            && p.Appearance.ScarfColor == scarfColor
            && p.Appearance.HatColor == hatColor
            && p.Appearance.AccessoryId == accessoryId);

    private static void AssertDefaultAppearance(PlayerAppearance appearance)
    {
        Assert.Equal("default", appearance.SkinId);
        Assert.Equal("navy", appearance.RobeColor);
        Assert.Equal("none", appearance.AccessoryId);
        Assert.Equal("ember", appearance.ScarfColor);
        Assert.Equal("midnight", appearance.HatColor);
        Assert.Equal("wand_rowan", appearance.WandId);
    }

    private static async Task PurchaseAsync(RealtimeServerFixture fixture, string cookie, string itemId)
    {
        using var client = fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/economy/purchase")
        {
            Content = JsonContent.Create(new { itemId, quantity = 1, idempotencyKey = Guid.NewGuid().ToString("N") }),
        };
        request.Headers.Add("Cookie", cookie);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task RedeemAsync(RealtimeServerFixture fixture, string cookie, string itemId)
    {
        using var client = fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/economy/redeem")
        {
            Content = JsonContent.Create(new { itemId, idempotencyKey = Guid.NewGuid().ToString("N") }),
        };
        request.Headers.Add("Cookie", cookie);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task PutEquippedCosmeticsAsync(
        RealtimeServerFixture fixture,
        string cookie,
        Dictionary<string, string> equippedCosmetics)
    {
        using var client = fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/account/settings")
        {
            Content = JsonContent.Create(new
            {
                quality = "high",
                reducedMotion = false,
                mute = false,
                volume = 0.7,
                equippedCosmetics,
            }),
        };
        request.Headers.Add("Cookie", cookie);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
