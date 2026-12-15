using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Hogsmeade.Server.Modules.Auth;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.Payments;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Hogsmeade.Tests.Auth;

public sealed class SecurityAndRateLimitingTests
{
    private const string LaunchAppId = "6736218";
    private const string LaunchSecret = "wvl68m4dR1UpLrVRli";

    [Fact]
    public async Task DevLogin_SameSanitizedNameAfterLogout_RestoresSameAccountAndProgress()
    {
        using var server = CreateTestServer(development: true);
        using var client = server.CreateClient();

        var first = await client.PostAsJsonAsync("/api/auth/dev-login", new { displayName = "  Harry   Potter  " });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        SetSessionCookie(client, first);
        var firstSession = await client.GetFromJsonAsync<SessionDto>("/api/auth/session");
        Assert.Equal("Harry Potter", firstSession!.DisplayName);

        var grant = await client.PostAsJsonAsync("/api/economy/dev/grant", new { galleons = 50, tickets = 0, idempotencyKey = "dev-stable-1" });
        Assert.Equal(HttpStatusCode.OK, grant.StatusCode);
        await client.PostAsync("/api/auth/logout", null);
        client.DefaultRequestHeaders.Remove("Cookie");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/session")).StatusCode);

        var second = await client.PostAsJsonAsync("/api/auth/dev-login", new { displayName = "harry potter" });
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        SetSessionCookie(client, second);
        var secondSession = await client.GetFromJsonAsync<SessionDto>("/api/auth/session");
        Assert.Equal(firstSession.AccountId, secondSession!.AccountId);
        Assert.Equal(50L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);

        var third = await client.PostAsJsonAsync("/api/auth/dev-login", new { displayName = "Hermione" });
        SetSessionCookie(client, third);
        var thirdSession = await client.GetFromJsonAsync<SessionDto>("/api/auth/session");
        Assert.NotEqual(firstSession.AccountId, thirdSession!.AccountId);
        Assert.Equal(0L, (await client.GetFromJsonAsync<WalletDto>("/api/economy/wallet"))!.Galleons);
    }

    [Fact]
    public async Task Logout_CrossSiteFetchOrForeignOrigin_Returns403_AndNormalLogoutWorks()
    {
        using var server = CreateTestServer(development: true);
        using var client = server.CreateClient();
        var login = await client.PostAsJsonAsync("/api/auth/dev-login", new { displayName = "Alice" });
        SetSessionCookie(client, login);

        using var crossSite = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        crossSite.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "cross-site");
        crossSite.Headers.TryAddWithoutValidation("Origin", "https://evil.example.com");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(crossSite)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/session")).StatusCode);

        using var noOriginCrossSite = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        noOriginCrossSite.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(noOriginCrossSite)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/session")).StatusCode);

        using var sameOrigin = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        sameOrigin.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "same-origin");
        sameOrigin.Headers.TryAddWithoutValidation("Origin", "http://localhost");
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(sameOrigin)).StatusCode);
        client.DefaultRequestHeaders.Remove("Cookie");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/session")).StatusCode);

        var relogin = await client.PostAsJsonAsync("/api/auth/dev-login", new { displayName = "Alice" });
        SetSessionCookie(client, relogin);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/auth/logout", null)).StatusCode);
    }

    private static void SetSessionCookie(HttpClient client, HttpResponseMessage response)
    {
        var cookie = response.Headers.GetValues("Set-Cookie").First(x => x.StartsWith("hogsmeade_session=", StringComparison.Ordinal)).Split(';')[0];
        client.DefaultRequestHeaders.Remove("Cookie");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Cookie", cookie);
    }

    [Fact]
    public async Task ForwardedHeaders_TrustedProxyChain_RestoresHttpsHostAndOrigin_ForWss()
    {
        using var factory = CreateProgramFactory(new Dictionary<string, string?>
        {
            ["ForwardedHeaders:KnownNetworks:0"] = "172.16.0.0/12",
            ["ForwardedHeaders:ForwardLimit"] = "2",
            ["RateLimiting:Enabled"] = "false",
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

        var cookie = await LoginMiniAppViaProxyAsync(client, "172.18.0.5", "203.0.113.10, 172.18.0.4");

        Assert.True(await TryConnectWsAsync(factory, cookie, "172.18.0.5", "203.0.113.10, 172.18.0.4", "https", "hogsmeade.example.com", "https://hogsmeade.example.com") is null);
        Assert.Equal(HttpStatusCode.Unauthorized, await TryConnectWsAsync(factory, cookie, "172.18.0.5", "203.0.113.10, 172.18.0.4", "https", "hogsmeade.example.com", "https://evil.example.com"));
        Assert.Equal(HttpStatusCode.Unauthorized, await TryConnectWsAsync(factory, cookie, "198.51.100.99", "1.1.1.1", "https", "hogsmeade.example.com", "https://hogsmeade.example.com"));
    }

    [Fact]
    public async Task ForwardedHeaders_IpRateLimits_UseRealClientIpOnlyFromTrustedChain()
    {
        using var factory = CreateProgramFactory(new Dictionary<string, string?>
        {
            ["ForwardedHeaders:KnownNetworks:0"] = "172.16.0.0/12",
            ["ForwardedHeaders:ForwardLimit"] = "2",
            ["Realtime:IpConnectionsPerMinute"] = "2",
            ["RateLimiting:Enabled"] = "false",
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        var cookie = await LoginMiniAppViaProxyAsync(client, "172.18.0.5", "203.0.113.10, 172.18.0.4");

        Assert.Null(await TryConnectWsAsync(factory, cookie, "172.18.0.5", "203.0.113.10, 172.18.0.4", "https", "hogsmeade.example.com", null));
        Assert.Null(await TryConnectWsAsync(factory, cookie, "172.18.0.5", "203.0.113.10, 172.18.0.4", "https", "hogsmeade.example.com", null));
        Assert.Equal(HttpStatusCode.TooManyRequests, await TryConnectWsAsync(factory, cookie, "172.18.0.5", "203.0.113.10, 172.18.0.4", "https", "hogsmeade.example.com", null));

        Assert.Null(await TryConnectWsAsync(factory, cookie, "172.18.0.5", "203.0.113.11, 172.18.0.4", "https", "hogsmeade.example.com", null));

        Assert.Null(await TryConnectWsAsync(factory, cookie, "172.18.0.5", "1.1.1.1, 198.51.100.99", "https", "hogsmeade.example.com", null));
        Assert.Null(await TryConnectWsAsync(factory, cookie, "172.18.0.5", "1.1.1.1, 198.51.100.99", "https", "hogsmeade.example.com", null));
        Assert.Equal(HttpStatusCode.TooManyRequests, await TryConnectWsAsync(factory, cookie, "172.18.0.5", "9.9.9.9, 198.51.100.99", "https", "hogsmeade.example.com", null));

        Assert.Null(await TryConnectWsAsync(factory, cookie, "198.51.100.77", "203.0.113.200", "https", "hogsmeade.example.com", null));
        Assert.Null(await TryConnectWsAsync(factory, cookie, "198.51.100.77", "203.0.113.201", "https", "hogsmeade.example.com", null));
        Assert.Equal(HttpStatusCode.TooManyRequests, await TryConnectWsAsync(factory, cookie, "198.51.100.77", "203.0.113.202", "https", "hogsmeade.example.com", null));
    }

    [Fact]
    public async Task HttpRateLimiting_EnforcesAuthPerIp_ApiPerAccountAndIp_AndSeparateCallbackLimit()
    {
        using var factory = CreateProgramFactory(new Dictionary<string, string?>
        {
            ["ForwardedHeaders:KnownNetworks:0"] = "203.0.113.0/24",
            ["RateLimiting:Enabled"] = "true",
            ["RateLimiting:WindowSeconds"] = "60",
            ["RateLimiting:AuthPermitLimit"] = "5",
            ["RateLimiting:ApiPermitLimit"] = "4",
            ["RateLimiting:PaymentCallbackPermitLimit"] = "2",
            ["RateLimiting:IpCeilingMultiplier"] = "3",
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

        for (var i = 0; i < 5; i++)
        {
            using var ok = await SendWithSocketIpAsync(client, HttpMethod.Get, "/api/auth/config", "203.0.113.50");
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }
        using var authLimited = await SendWithSocketIpAsync(client, HttpMethod.Get, "/api/auth/config", "203.0.113.50");
        Assert.Equal(HttpStatusCode.TooManyRequests, authLimited.StatusCode);
        Assert.NotNull(authLimited.Headers.RetryAfter);
        var errorBody = await authLimited.Content.ReadFromJsonAsync<RateLimitErrorDto>();
        Assert.Equal("rate_limited", errorBody!.Error);

        using var otherIp = await SendWithSocketIpAsync(client, HttpMethod.Get, "/api/auth/config", "203.0.113.51");
        Assert.Equal(HttpStatusCode.OK, otherIp.StatusCode);

        var aliceCookie = await LoginMiniAppViaProxyAsync(client, "203.0.113.51", "203.0.113.51", userId: "494075");
        var bobCookie = await LoginMiniAppViaProxyAsync(client, "203.0.113.51", "203.0.113.51", userId: "494076");
        Assert.NotEqual(aliceCookie, bobCookie);

        using var aliceSession = await SendWithSocketIpAsync(client, HttpMethod.Get, "/api/auth/session", "203.0.113.51", aliceCookie);
        Assert.Equal(HttpStatusCode.OK, aliceSession.StatusCode);
        using var bobSession = await SendWithSocketIpAsync(client, HttpMethod.Get, "/api/auth/session", "203.0.113.51", bobCookie);
        Assert.Equal(HttpStatusCode.OK, bobSession.StatusCode);
        var aliceId = (await aliceSession.Content.ReadFromJsonAsync<SessionDto>())!.AccountId;
        var bobId = (await bobSession.Content.ReadFromJsonAsync<SessionDto>())!.AccountId;
        Assert.NotEqual(aliceId, bobId);

        for (var i = 0; i < 4; i++)
        {
            using var ok = await SendWithSocketIpAsync(client, HttpMethod.Get, "/api/economy/wallet", "203.0.113.51", aliceCookie);
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }
        using var aliceLimited = await SendWithSocketIpAsync(client, HttpMethod.Get, "/api/economy/wallet", "203.0.113.51", aliceCookie);
        Assert.Equal(HttpStatusCode.TooManyRequests, aliceLimited.StatusCode);

        for (var i = 0; i < 4; i++)
        {
            using var ok = await SendWithSocketIpAsync(client, HttpMethod.Get, "/api/economy/wallet", "203.0.113.51", bobCookie);
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        for (var i = 0; i < 2; i++)
        {
            using var callback = await SendWithSocketIpAsync(client, HttpMethod.Post, "/api/payments/callback/vk_votes", "203.0.113.51", null, "a=1");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, callback.StatusCode);
        }
        using var callbackLimited = await SendWithSocketIpAsync(client, HttpMethod.Post, "/api/payments/callback/vk_votes", "203.0.113.51", null, "a=1");
        Assert.Equal(HttpStatusCode.TooManyRequests, callbackLimited.StatusCode);
    }

    [Fact]
    public async Task HttpRateLimiting_SingleIpLoadProfile_RelaxesLimitsUnlessExplicitlyEnabled()
    {
        using var relaxedFactory = CreateProgramFactory(new Dictionary<string, string?>
        {
            ["HOGSMEADE_LOAD_SERVER_PROFILE"] = "single-ip-load-profile",
        });
        using var relaxedClient = relaxedFactory.CreateClient();
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await relaxedClient.GetAsync("/api/auth/config")).StatusCode);
        }

        using var forcedFactory = CreateProgramFactory(new Dictionary<string, string?>
        {
            ["HOGSMEADE_LOAD_SERVER_PROFILE"] = "single-ip-load-profile",
            ["RateLimiting:Enabled"] = "true",
            ["RateLimiting:AuthPermitLimit"] = "3",
        });
        using var forcedClient = forcedFactory.CreateClient();
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await forcedClient.GetAsync("/api/auth/config")).StatusCode);
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, (await forcedClient.GetAsync("/api/auth/config")).StatusCode);
    }

    private static TestServer CreateTestServer(bool development)
    {
        var host = new HostBuilder()
            .UseEnvironment(development ? "Development" : "Production")
            .ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Persistence:Provider"] = "InMemory",
                    ["DevAuth:Enabled"] = development ? "true" : "false",
                    ["DevEconomy:GrantEnabled"] = development ? "true" : "false",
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
                        services.AddEconomyModule();
                        services.AddPaymentsModule(context.Configuration);
                    })
                    .Configure(app =>
                    {
                        app.UseHogsmeadeForwardedHeaders();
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

    private static WebApplicationFactory<Program> CreateProgramFactory(Dictionary<string, string?> settings)
    {
        var config = new Dictionary<string, string?>
        {
            ["Persistence:Provider"] = "InMemory",
            ["DevAuth:Enabled"] = "true",
            ["DevEconomy:GrantEnabled"] = "true",
            ["VkMiniApp:Enabled"] = "true",
            ["VkMiniApp:AppId"] = LaunchAppId,
            ["VkMiniApp:Secret"] = LaunchSecret,
        };
        foreach (var (key, value) in settings)
        {
            config[key] = value;
        }

        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Production");
                builder.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(config));
                builder.ConfigureServices(services => services.AddSingleton<IStartupFilter, SocketIpStartupFilter>());
            });
    }

    private static async Task<string> LoginMiniAppViaProxyAsync(HttpClient client, string socketIp, string forwardedFor, string userId = "494075")
    {
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var canonical = $"vk_app_id={LaunchAppId}&vk_ts={ts}&vk_user_id={userId}";
        var launchParams = $"vk_user_id={userId}&vk_app_id={LaunchAppId}&vk_ts={ts}&sign={VkLaunchParamsVerifier.ComputeSign(canonical, LaunchSecret)}";

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/vk-mini-app/session")
        {
            Content = JsonContent.Create(new { launchParams }),
        };
        request.Headers.TryAddWithoutValidation("Host", "hogsmeade.example.com");
        request.Headers.TryAddWithoutValidation("X-Test-Socket-Ip", socketIp);
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", forwardedFor);
        request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");
        request.Headers.TryAddWithoutValidation("X-Forwarded-Host", "hogsmeade.example.com");

        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return response.Headers.GetValues("Set-Cookie").First(x => x.StartsWith("hogsmeade_session=", StringComparison.Ordinal)).Split(';')[0];
    }

    private static async Task<HttpResponseMessage> SendWithSocketIpAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string socketIp,
        string? cookie = null,
        string? formBody = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation("X-Test-Socket-Ip", socketIp);
        request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");
        if (cookie is not null)
        {
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        }
        if (formBody is not null)
        {
            request.Content = new StringContent(formBody, System.Text.Encoding.UTF8, "application/x-www-form-urlencoded");
        }

        return await client.SendAsync(request);
    }

    private static async Task<HttpStatusCode?> TryConnectWsAsync(
        WebApplicationFactory<Program> factory,
        string cookie,
        string socketIp,
        string? forwardedFor,
        string? forwardedProto,
        string? forwardedHost,
        string? origin)
    {
        var wsClient = factory.Server.CreateWebSocketClient();
        wsClient.ConfigureRequest = request =>
        {
            request.Headers.Host = "hogsmeade.example.com";
            request.Headers["Cookie"] = cookie;
            request.Headers["X-Test-Socket-Ip"] = socketIp;
            if (forwardedFor is not null)
            {
                request.Headers["X-Forwarded-For"] = forwardedFor;
            }
            if (forwardedProto is not null)
            {
                request.Headers["X-Forwarded-Proto"] = forwardedProto;
            }
            if (forwardedHost is not null)
            {
                request.Headers["X-Forwarded-Host"] = forwardedHost;
            }
            if (origin is not null)
            {
                request.Headers["Origin"] = origin;
            }
        };

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            using var socket = await wsClient.ConnectAsync(new Uri("http://hogsmeade.example.com/ws"), cts.Token);
            return null;
        }
        catch (HttpRequestException ex) when (ex.StatusCode is { } statusCode)
        {
            return statusCode;
        }
        catch (Exception ex) when (TryParseStatusCode(ex.Message, out var statusCode))
        {
            return statusCode;
        }
    }

    private static bool TryParseStatusCode(string message, out HttpStatusCode statusCode)
    {
        foreach (var candidate in new[] { "401", "429", "400", "403", "500" })
        {
            if (message.Contains(candidate, StringComparison.Ordinal))
            {
                statusCode = (HttpStatusCode)int.Parse(candidate, System.Globalization.CultureInfo.InvariantCulture);
                return true;
            }
        }

        statusCode = default;
        return false;
    }

    private sealed class SocketIpStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) =>
            app =>
            {
                app.Use(async (context, nextMiddleware) =>
                {
                    if (context.Request.Headers.TryGetValue("X-Test-Socket-Ip", out var value)
                        && IPAddress.TryParse(value.FirstOrDefault(), out var socketIp))
                    {
                        context.Connection.RemoteIpAddress = socketIp;
                    }

                    await nextMiddleware();
                });
                next(app);
            };
    }

    private sealed record SessionDto(Guid AccountId, string DisplayName);
    private sealed record RateLimitErrorDto(string Error, string Message);
}
