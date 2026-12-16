using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Auth;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.Magic;
using Hogsmeade.Server.Modules.Payments;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Hogsmeade.Tests.Economy;

internal static class EconomyTestHost
{
    public static TestServer CreateServer(
        string environment = "Development",
        bool devGrantEnabled = true,
        bool mockPaymentsEnabled = true)
    {
        var host = new HostBuilder()
            .UseEnvironment(environment)
            .ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["DevAuth:Enabled"] = environment == "Development" ? "true" : "false",
                    ["MockPayments:Enabled"] = mockPaymentsEnabled ? "true" : "false",
                    ["DevEconomy:GrantEnabled"] = devGrantEnabled ? "true" : "false",
                    ["Persistence:Provider"] = "InMemory",
                });
            })
            .ConfigureWebHost(webBuilder =>
            {
                webBuilder
                    .UseTestServer()
                    .ConfigureServices((context, services) =>
                    {
                        services.AddRouting();
                        services.AddAuthModule(context.Configuration, context.HostingEnvironment);
                        services.AddAuthorization();
                        services.AddEconomyModule();
                        services.AddPaymentsModule(context.Configuration);
                    })
                    .Configure(app =>
                    {
                        app.UseRouting();
                        app.UseAuthentication();
                        app.UseAuthorization();
                        app.UseEndpoints(endpoints =>
                        {
                            endpoints.MapAuthEndpoints();
                            endpoints.MapEconomyEndpoints();
                            endpoints.MapPaymentEndpoints();
                        });
                    });
            })
            .Start();

        return host.GetTestServer();
    }

    public static async Task<HttpClient> CreateAuthenticatedClientAsync(TestServer server, string displayName = "DevWizard")
    {
        var client = server.CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/dev-login", new { displayName });
        response.EnsureSuccessStatusCode();
        var cookie = response.Headers.GetValues("Set-Cookie").First(x => x.StartsWith("hogsmeade_session=", StringComparison.Ordinal)).Split(';')[0];
        client.DefaultRequestHeaders.Add("Cookie", cookie);
        return client;
    }

    public static async Task<HttpClient> CreateSignedInClientAsync(TestServer server, string displayName = "ProdWizard")
    {
        var context = new DefaultHttpContext
        {
            RequestServices = server.Services,
        };
        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString("D")),
            new Claim(ClaimTypes.Name, displayName),
        };
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
        await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);
        var cookie = context.Response.Headers.SetCookie.ToString().Split(';')[0];

        var client = server.CreateClient();
        client.DefaultRequestHeaders.Add("Cookie", cookie);
        return client;
    }
}

public sealed class EconomyEndpointsTests
{
    [Fact]
    public async Task EconomyEndpoints_RequireCookieAuthentication()
    {
        using var server = EconomyTestHost.CreateServer();
        using var client = server.CreateClient();

        var wallet = await client.GetAsync("/api/economy/wallet");
        var catalog = await client.GetAsync("/api/economy/catalog");
        var mana = await client.GetAsync("/api/economy/mana");
        var purchase = await client.PostAsJsonAsync("/api/economy/purchase", new { itemId = "butterbeer", quantity = 1, idempotencyKey = "k1" });
        var consume = await client.PostAsJsonAsync("/api/economy/consume", new { itemId = "butterbeer", idempotencyKey = "k2" });
        var grant = await client.PostAsJsonAsync("/api/economy/dev/grant", new { galleons = 100, tickets = 0, idempotencyKey = "k3" });

        Assert.Equal(HttpStatusCode.Unauthorized, wallet.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, catalog.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, mana.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, purchase.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, consume.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, grant.StatusCode);
    }

    [Fact]
    public async Task WalletAfterDevLogin_StartsAtZero_AndPurchaseConsumeFlowWorks()
    {
        using var server = EconomyTestHost.CreateServer();
        using var client = await EconomyTestHost.CreateAuthenticatedClientAsync(server);

        var initial = await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet");
        Assert.NotNull(initial);
        Assert.Equal(0L, initial.Galleons);
        Assert.Equal(0L, initial.Tickets);
        var initialMana = await client.GetFromJsonAsync<ManaStateDto>("/api/economy/mana");
        Assert.NotNull(initialMana);
        Assert.Equal(ManaDomain.BaseMaxMana, initialMana.CurrentMana);
        Assert.Equal(ManaDomain.BaseMaxMana, initialMana.MaxMana);
        Assert.Equal(ManaOptions.DefaultRegenerationPercentPerMinute, initialMana.RegenerationPercentPerMinute);

        var poor = await client.PostAsJsonAsync("/api/economy/purchase", new { itemId = "butterbeer", quantity = 1, idempotencyKey = "buy-poor" });
        Assert.Equal(HttpStatusCode.PaymentRequired, poor.StatusCode);

        var grant = await client.PostAsJsonAsync("/api/economy/dev/grant", new { galleons = 15, tickets = 0, idempotencyKey = "grant-1" });
        Assert.Equal(HttpStatusCode.OK, grant.StatusCode);
        var grantReplay = await client.PostAsJsonAsync("/api/economy/dev/grant", new { galleons = 15, tickets = 0, idempotencyKey = "grant-1" });
        Assert.Equal(HttpStatusCode.OK, grantReplay.StatusCode);
        Assert.Equal(15L, (await grantReplay.Content.ReadFromJsonAsync<AwardTicketsResultDto>())!.Wallet.Galleons);

        var purchase = await client.PostAsJsonAsync("/api/economy/purchase", new { itemId = "butterbeer", quantity = 1, idempotencyKey = "buy-1" });
        Assert.Equal(HttpStatusCode.OK, purchase.StatusCode);
        var bought = (await purchase.Content.ReadFromJsonAsync<PurchaseResultDto>())!;
        Assert.True(bought.Success);
        Assert.Equal(10L, bought.Wallet.Galleons);

        var replay = await client.PostAsJsonAsync("/api/economy/purchase", new { itemId = "butterbeer", quantity = 1, idempotencyKey = "buy-1" });
        var replayed = (await replay.Content.ReadFromJsonAsync<PurchaseResultDto>())!;
        Assert.Equal(bought.LedgerEntryId, replayed.LedgerEntryId);
        Assert.Equal(10L, replayed.Wallet.Galleons);

        var conflict = await client.PostAsJsonAsync("/api/economy/purchase", new { itemId = "butterbeer", quantity = 2, idempotencyKey = "buy-1" });
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

        var invalid = await client.PostAsJsonAsync("/api/economy/purchase", new { itemId = "butterbeer", quantity = 0, idempotencyKey = "buy-invalid" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        var consume = await client.PostAsJsonAsync("/api/economy/consume", new { itemId = "butterbeer", idempotencyKey = "consume-1" });
        Assert.Equal(HttpStatusCode.OK, consume.StatusCode);
        var consumed = (await consume.Content.ReadFromJsonAsync<ConsumeResultDto>())!;
        Assert.True(consumed.Success);
        Assert.True(consumed.Effect!.CosmeticOnly);
        Assert.NotNull(consumed.Mana);
        Assert.Equal(ManaDomain.BaseMaxMana, consumed.Mana.MaxMana);
        Assert.Equal(0, consumed.RemainingQuantity);

        var inventory = await client.GetFromJsonAsync<List<InventoryItemDto>>("/api/economy/inventory");
        Assert.NotNull(inventory);
        Assert.Empty(inventory);
    }

    [Fact]
    public async Task InventoryEndpoint_ExcludesSpellsAndConsumedItems_AndKeepsOwnedItems()
    {
        using var server = EconomyTestHost.CreateServer();
        using var client = await EconomyTestHost.CreateAuthenticatedClientAsync(server);

        var session = await client.GetFromJsonAsync<SessionDto>("/api/auth/session");
        Assert.NotNull(session);
        var accountId = Guid.Parse(session.AccountId);

        var economy = server.Services.GetRequiredService<IEconomyService>();
        await economy.EnsureMagicItemsAsync(accountId, MagicCatalog.StarterItemIds);

        var grant = await client.PostAsJsonAsync("/api/economy/dev/grant", new { galleons = 100, tickets = 0, idempotencyKey = "grant-1" });
        Assert.Equal(HttpStatusCode.OK, grant.StatusCode);

        var buyBeer = await client.PostAsJsonAsync("/api/economy/purchase", new { itemId = "butterbeer", quantity = 1, idempotencyKey = "buy-beer" });
        Assert.Equal(HttpStatusCode.OK, buyBeer.StatusCode);
        var buyRobe = await client.PostAsJsonAsync("/api/economy/purchase", new { itemId = "robe_emerald", quantity = 1, idempotencyKey = "buy-robe" });
        Assert.Equal(HttpStatusCode.OK, buyRobe.StatusCode);

        var consume = await client.PostAsJsonAsync("/api/economy/consume", new { itemId = "butterbeer", idempotencyKey = "consume-beer" });
        Assert.Equal(HttpStatusCode.OK, consume.StatusCode);

        var inventory = await client.GetFromJsonAsync<List<InventoryItemDto>>("/api/economy/inventory");
        Assert.NotNull(inventory);
        Assert.NotEmpty(inventory);
        Assert.All(inventory, item => Assert.True(item.Quantity > 0, item.ItemId));
        Assert.Contains(inventory, item => item.ItemId == MagicCatalog.StarterWandId && item.Quantity > 0);
        Assert.Contains(inventory, item => item.ItemId == "robe_emerald" && item.Quantity > 0);
        Assert.DoesNotContain(inventory, item => item.ItemId.StartsWith("spell_", StringComparison.Ordinal));
        Assert.DoesNotContain(inventory, item => item.ItemId == "butterbeer");

        var internalInventory = await economy.GetInventoryAsync(accountId);
        Assert.Contains(internalInventory, item => item.ItemId == $"spell_{MagicCatalog.LightSpellId}" && item.Quantity > 0);
        Assert.Contains(internalInventory, item => item.ItemId == $"spell_{MagicCatalog.SnowmanSpellId}" && item.Quantity > 0);
        Assert.DoesNotContain(internalInventory, item => item.ItemId == "butterbeer");
    }

    private sealed record SessionDto(string AccountId, string DisplayName, string? Provider, bool VkMiniApp);

    [Fact]
    public async Task DevGrant_IsHiddenOutsideDevelopmentOrWhenFlagDisabled()
    {
        using var prodServer = EconomyTestHost.CreateServer(environment: "Production");
        using var prodClient = await EconomyTestHost.CreateSignedInClientAsync(prodServer);
        var prodResponse = await prodClient.PostAsJsonAsync("/api/economy/dev/grant", new { galleons = 100, tickets = 0, idempotencyKey = "g1" });
        Assert.Equal(HttpStatusCode.NotFound, prodResponse.StatusCode);

        using var flagOffServer = EconomyTestHost.CreateServer(environment: "Development", devGrantEnabled: false);
        using var flagOffClient = await EconomyTestHost.CreateAuthenticatedClientAsync(flagOffServer);
        var flagOffResponse = await flagOffClient.PostAsJsonAsync("/api/economy/dev/grant", new { galleons = 100, tickets = 0, idempotencyKey = "g1" });
        Assert.Equal(HttpStatusCode.NotFound, flagOffResponse.StatusCode);
    }
}
