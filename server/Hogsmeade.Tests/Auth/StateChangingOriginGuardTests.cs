using System.Net;
using System.Net.Http.Json;
using Hogsmeade.Server.Modules.Auth;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.Payments;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Hogsmeade.Tests.Auth;

public sealed class StateChangingOriginGuardTests
{
    private const string LaunchAppId = "6736218";
    private const string LaunchSecret = "wvl68m4dR1UpLrVRli";

    [Fact]
    public async Task CrossSite_StateChangingRequests_Return403Json_AndDoNotReachEndpoint()
    {
        using var factory = CreateProgramFactory("Development");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var cookie = await DevLoginAsync(client, "GuardAlice");

        using var grant = await SendAsync(client, HttpMethod.Post, "/api/economy/dev/grant", cookie,
            body: new { galleons = 100, tickets = 0, idempotencyKey = "grant-1" });
        Assert.Equal(HttpStatusCode.OK, grant.StatusCode);

        using var consume = await SendAsync(client, HttpMethod.Post, "/api/economy/consume", cookie,
            new { itemId = "unknown", idempotencyKey = "consume-1", quantity = 1 },
            fetchSite: "cross-site", origin: "https://evil.example.com");
        Assert.Equal(HttpStatusCode.Forbidden, consume.StatusCode);
        Assert.Equal("application/json", consume.Content.Headers.ContentType?.MediaType);
        var error = await consume.Content.ReadFromJsonAsync<GuardErrorDto>();
        Assert.Equal("forbidden", error!.Error);
        Assert.Equal("Cross-site request blocked.", error.Message);

        using var noOriginCrossSite = await SendAsync(client, HttpMethod.Post, "/api/economy/consume", cookie,
            new { itemId = "unknown", idempotencyKey = "consume-2", quantity = 1 },
            fetchSite: "cross-site");
        Assert.Equal(HttpStatusCode.Forbidden, noOriginCrossSite.StatusCode);

        using var putSettings = await SendAsync(client, HttpMethod.Put, "/api/account/settings", cookie,
            new { quality = "low", reducedMotion = true, mute = true, volume = 0.4 },
            fetchSite: "cross-site", origin: "https://evil.example.com");
        Assert.Equal(HttpStatusCode.Forbidden, putSettings.StatusCode);

        using var uppercasePath = await SendAsync(client, HttpMethod.Put, "/API/ACCOUNT/SETTINGS", cookie,
            new { quality = "low", reducedMotion = true, mute = true, volume = 0.4 },
            fetchSite: "cross-site", origin: "https://evil.example.com");
        Assert.Equal(HttpStatusCode.Forbidden, uppercasePath.StatusCode);

        using var deleteRequest = await SendAsync(client, HttpMethod.Delete, "/api/economy/wallet", cookie,
            fetchSite: "cross-site", origin: "https://evil.example.com");
        Assert.Equal(HttpStatusCode.Forbidden, deleteRequest.StatusCode);

        // None of the blocked requests reached their handlers.
        Assert.Equal(100L, (await GetWalletAsync(client, cookie)).Galleons);
        using var settingsRequest = new HttpRequestMessage(HttpMethod.Get, "/api/account/settings");
        settingsRequest.Headers.TryAddWithoutValidation("Cookie", cookie);
        using var settingsResponse = await client.SendAsync(settingsRequest);
        var settings = await settingsResponse.Content.ReadFromJsonAsync<AccountSettingsResultDto>();
        Assert.Equal("high", settings!.Settings!.Quality);
    }

    [Fact]
    public async Task SameOrigin_AndMissingHeaders_PassGuard_AndPreserveExistingBehavior()
    {
        using var factory = CreateProgramFactory("Development");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        using var anonymousSameOrigin = await SendAsync(client, HttpMethod.Post, "/api/economy/consume", cookie: null,
            new { itemId = "unknown", idempotencyKey = "anon-1", quantity = 1 },
            fetchSite: "same-origin", origin: "http://localhost");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousSameOrigin.StatusCode);

        var cookie = await DevLoginAsync(client, "GuardBob");

        using var authenticatedSameOrigin = await SendAsync(client, HttpMethod.Post, "/api/economy/consume", cookie,
            new { itemId = "unknown", idempotencyKey = "bob-1", quantity = 1 },
            fetchSite: "same-origin", origin: "http://localhost");
        Assert.Equal(HttpStatusCode.NotFound, authenticatedSameOrigin.StatusCode);

        using var noHeadersGrant = await SendAsync(client, HttpMethod.Post, "/api/economy/dev/grant", cookie,
            new { galleons = 25, tickets = 0, idempotencyKey = "grant-no-headers" });
        Assert.Equal(HttpStatusCode.OK, noHeadersGrant.StatusCode);

        using var noHeadersSettings = await SendAsync(client, HttpMethod.Put, "/api/account/settings", cookie,
            new { quality = "low", reducedMotion = true, mute = true, volume = 0.4 });
        Assert.Equal(HttpStatusCode.OK, noHeadersSettings.StatusCode);

        using var logout = await SendAsync(client, HttpMethod.Post, "/api/auth/logout", cookie,
            fetchSite: "same-origin", origin: "http://localhost");
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
    }

    [Fact]
    public async Task PaymentCallbacks_AreExemptFromGuard_EvenWithCrossSiteHeaders()
    {
        using var factory = CreateProgramFactory("Development");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var cookie = await DevLoginAsync(client, "GuardMerchant");

        using var createOrder = await SendAsync(client, HttpMethod.Post, "/api/payments/orders", cookie,
            new { packageId = "galleons_100", idempotencyKey = "order-csrf-1" });
        Assert.Equal(HttpStatusCode.Created, createOrder.StatusCode);
        var created = (await createOrder.Content.ReadFromJsonAsync<PaymentOrderResultDto>())!;

        using var callback = await SendAsync(client, HttpMethod.Post, "/api/payments/callback/mock", cookie: null,
            new
            {
                orderId = created.Order!.OrderId,
                providerPaymentId = created.Order.ProviderPaymentId,
                amountMinorUnits = created.Order.AmountMinorUnits,
                currency = "RUB",
            },
            fetchSite: "cross-site", origin: "https://evil.example.com");
        Assert.Equal(HttpStatusCode.OK, callback.StatusCode);
        Assert.Equal(100L, (await GetWalletAsync(client, cookie)).Galleons);

        using var vkCallback = await SendAsync(client, HttpMethod.Post, "/api/payments/callback/vk_votes", cookie: null,
            new { orderId = created.Order.OrderId },
            fetchSite: "cross-site", origin: "https://evil.example.com");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, vkCallback.StatusCode);
    }

    [Fact]
    public async Task NonApiPaths_AndSafeMethods_AreNotBlockedByGuard()
    {
        using var factory = CreateProgramFactory("Development");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var cookie = await DevLoginAsync(client, "GuardSafe");

        using var getSession = await SendAsync(client, HttpMethod.Get, "/api/auth/session", cookie,
            fetchSite: "cross-site", origin: "https://evil.example.com");
        Assert.Equal(HttpStatusCode.OK, getSession.StatusCode);

        using var rootPost = await SendAsync(client, HttpMethod.Post, "/", cookie: null,
            fetchSite: "cross-site", origin: "https://evil.example.com");
        Assert.NotEqual(HttpStatusCode.Forbidden, rootPost.StatusCode);

        using var similarPrefix = await SendAsync(client, HttpMethod.Post, "/apiary/test", cookie,
            fetchSite: "cross-site", origin: "https://evil.example.com");
        Assert.Equal(HttpStatusCode.NotFound, similarPrefix.StatusCode);
    }

    [Fact]
    public async Task ProductionMiniApp_AllowsVkAndConfiguredOrigins_BlocksForeign_AndUsesForwardedSchemeAndHost()
    {
        using var factory = CreateProgramFactory("Production", new Dictionary<string, string?>
        {
            ["VkMiniApp:Enabled"] = "true",
            ["VkMiniApp:AppId"] = LaunchAppId,
            ["VkMiniApp:Secret"] = LaunchSecret,
            ["VkMiniApp:AllowedOrigins:0"] = "https://frame.example.com",
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var cookie = await MiniAppLoginAsync(client);

        foreach (var allowedOrigin in new[] { "https://vk.com", "https://web.vk.me", "https://frame.example.com", "https://hogsmeade.example.com" })
        {
            using var allowed = await SendAsync(client, HttpMethod.Put, "/api/account/settings", cookie,
                new { quality = "low", reducedMotion = true, mute = true, volume = 0.4 },
                fetchSite: "cross-site", origin: allowedOrigin, forwardedSelf: true);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        using var foreign = await SendAsync(client, HttpMethod.Put, "/api/account/settings", cookie,
            new { quality = "low", reducedMotion = true, mute = true, volume = 0.4 },
            fetchSite: "cross-site", origin: "https://evil.example.com", forwardedSelf: true);
        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        var error = await foreign.Content.ReadFromJsonAsync<GuardErrorDto>();
        Assert.Equal("forbidden", error!.Error);
        Assert.Equal("Cross-site request blocked.", error.Message);

        using var noOrigin = await SendAsync(client, HttpMethod.Put, "/api/account/settings", cookie,
            new { quality = "low", reducedMotion = true, mute = true, volume = 0.4 },
            fetchSite: "cross-site", forwardedSelf: true);
        Assert.Equal(HttpStatusCode.Forbidden, noOrigin.StatusCode);
    }

    [Fact]
    public async Task ProductionPipeline_IssuesSameSiteNoneCookie_RejectsDevLocalhostOrigin_AndAllowsVkOrigin()
    {
        using var host = new HostBuilder()
            .UseEnvironment("Production")
            .ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Persistence:Provider"] = "InMemory",
                    ["VkMiniApp:Enabled"] = "true",
                    ["VkMiniApp:AppId"] = LaunchAppId,
                    ["VkMiniApp:Secret"] = LaunchSecret,
                });
            })
            .ConfigureWebHost(webBuilder =>
            {
                webBuilder
                    .UseTestServer()
                    .ConfigureServices((context, services) =>
                    {
                        services.AddRouting();
                        services.AddHogsmeadeForwardedHeaders(context.Configuration);
                        services.AddAuthModule(context.Configuration, context.HostingEnvironment);
                        services.AddAuthorization();
                        services.AddEconomyModule(context.Configuration);
                        services.AddPaymentsModule(context.Configuration);
                    })
                    .Configure(app =>
                    {
                        app.UseHogsmeadeForwardedHeaders();
                        app.UseRouting();
                        app.UseAuthentication();
                        app.UseHogsmeadeStateChangingOriginGuard();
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
        using var client = host.GetTestServer().CreateClient();

        using var loginRequest = new HttpRequestMessage(HttpMethod.Post, "/api/auth/vk-mini-app/session")
        {
            Content = JsonContent.Create(new { launchParams = CreateLaunchParams() }),
        };
        loginRequest.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");
        loginRequest.Headers.TryAddWithoutValidation("X-Forwarded-Host", "hogsmeade.example.com");
        using var login = await client.SendAsync(loginRequest);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var setCookie = login.Headers.GetValues("Set-Cookie").First(x => x.StartsWith("hogsmeade_session=", StringComparison.Ordinal));
        Assert.Contains("samesite=none", setCookie, StringComparison.OrdinalIgnoreCase);
        var cookie = setCookie.Split(';')[0];

        using var devLocalhost = await SendAsync(client, HttpMethod.Put, "/api/account/settings", cookie,
            new { quality = "low", reducedMotion = true, mute = true, volume = 0.4 },
            fetchSite: "cross-site", origin: "http://localhost:5173", forwardedSelf: true);
        Assert.Equal(HttpStatusCode.Forbidden, devLocalhost.StatusCode);

        using var vkOrigin = await SendAsync(client, HttpMethod.Put, "/api/account/settings", cookie,
            new { quality = "low", reducedMotion = true, mute = true, volume = 0.4 },
            fetchSite: "cross-site", origin: "https://vk.com", forwardedSelf: true);
        Assert.Equal(HttpStatusCode.OK, vkOrigin.StatusCode);
    }

    [Fact]
    public async Task VkOrigin_IsRejected_WhenMiniAppIsNotConfigured()
    {
        using var factory = CreateProgramFactory("Development");
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var cookie = await DevLoginAsync(client, "GuardNoMiniApp");

        using var response = await SendAsync(client, HttpMethod.Post, "/api/economy/dev/grant", cookie,
            new { galleons = 10, tickets = 0, idempotencyKey = "vk-disabled" },
            fetchSite: "cross-site", origin: "https://vk.com");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private static WebApplicationFactory<Program> CreateProgramFactory(
        string environment,
        Dictionary<string, string?>? settings = null)
    {
        var config = new Dictionary<string, string?>
        {
            ["Persistence:Provider"] = "InMemory",
            ["DevAuth:Enabled"] = "true",
            ["DevEconomy:GrantEnabled"] = "true",
            ["MockPayments:Enabled"] = "true",
            ["RateLimiting:Enabled"] = "false",
        };
        if (settings is not null)
        {
            foreach (var (key, value) in settings)
            {
                config[key] = value;
            }
        }

        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment(environment);
                builder.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(config));
            });
    }

    private static async Task<string> DevLoginAsync(HttpClient client, string displayName)
    {
        using var response = await client.PostAsJsonAsync("/api/auth/dev-login", new { displayName });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return ExtractSessionCookie(response);
    }

    private static async Task<string> MiniAppLoginAsync(HttpClient client)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/vk-mini-app/session")
        {
            Content = JsonContent.Create(new { launchParams = CreateLaunchParams() }),
        };
        request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");
        request.Headers.TryAddWithoutValidation("X-Forwarded-Host", "hogsmeade.example.com");

        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return ExtractSessionCookie(response);
    }

    private static string CreateLaunchParams()
    {
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var canonical = $"vk_app_id={LaunchAppId}&vk_ts={ts}&vk_user_id=494075";
        return $"vk_user_id=494075&vk_app_id={LaunchAppId}&vk_ts={ts}&sign={VkLaunchParamsVerifier.ComputeSign(canonical, LaunchSecret)}";
    }

    private static string ExtractSessionCookie(HttpResponseMessage response) =>
        response.Headers.GetValues("Set-Cookie").First(x => x.StartsWith("hogsmeade_session=", StringComparison.Ordinal)).Split(';')[0];

    private static async Task<WalletDto> GetWalletAsync(HttpClient client, string cookie)
    {
        using var response = await SendAsync(client, HttpMethod.Get, "/api/economy/wallet", cookie);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<WalletDto>())!;
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string? cookie,
        object? body = null,
        string? fetchSite = null,
        string? origin = null,
        bool forwardedSelf = false)
    {
        var request = new HttpRequestMessage(method, path);
        if (cookie is not null)
        {
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        }
        if (fetchSite is not null)
        {
            request.Headers.TryAddWithoutValidation("Sec-Fetch-Site", fetchSite);
        }
        if (origin is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", origin);
        }
        if (forwardedSelf)
        {
            request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");
            request.Headers.TryAddWithoutValidation("X-Forwarded-Host", "hogsmeade.example.com");
        }
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request);
    }

    private sealed record GuardErrorDto(string Error, string Message);
}
