using System.Net;
using System.Net.Http.Json;
using Hogsmeade.Server.Modules.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Hogsmeade.Tests.Auth;

public sealed class VkMiniAppAuthTests
{
    private const string OfficialAppId = "6736218";
    private const string OfficialSecret = "wvl68m4dR1UpLrVRli";
    private const string OfficialDocQueryWithoutTs =
        "vk_user_id=494075&vk_app_id=6736218&vk_is_app_user=1&vk_are_notifications_enabled=1&vk_language=ru&vk_access_token_settings=&vk_platform=android&sign=htQFduJpLxz7ribXRZpDFUH-XEUhC9rBPTJkjUFEkRA";
    private const string OfficialParamsWithFixedTs =
        "vk_access_token_settings=&vk_app_id=6736218&vk_are_notifications_enabled=1&vk_is_app_user=1&vk_language=ru&vk_platform=android&vk_ts=1700000000&vk_user_id=494075";
    private const string ExpectedSignWithFixedTs = "GC5oJiHTXXoTRSq9-Dz2hvYcntxE90bfXFzuHx0PFXw";

    [Fact]
    public void Verify_OfficialParamsWithTs_MatchIndependentlyComputedHmac()
    {
        var verifier = new VkLaunchParamsVerifier(new FixedTimeProvider(DateTimeOffset.FromUnixTimeSeconds(1_700_000_100)));
        var result = verifier.Verify($"{OfficialParamsWithFixedTs}&sign={ExpectedSignWithFixedTs}", OfficialAppId, OfficialSecret, TimeSpan.FromHours(24));

        Assert.True(result.IsValid, result.ErrorMessage);
        Assert.Equal(494075L, result.UserId);
        Assert.Equal(6736218L, result.AppId);
        Assert.Equal("android", result.Platform);
        Assert.Equal(ExpectedSignWithFixedTs, VkLaunchParamsVerifier.ComputeSign(OfficialParamsWithFixedTs, OfficialSecret));
    }

    [Fact]
    public void Verify_SignedParamsWithoutTs_AreRejected()
    {
        var verifier = new VkLaunchParamsVerifier(TimeProvider.System);
        var result = verifier.Verify(OfficialDocQueryWithoutTs, OfficialAppId, OfficialSecret, TimeSpan.FromHours(24));

        Assert.False(result.IsValid);
        Assert.NotNull(result.ErrorMessage);
        Assert.Contains("vk_ts", result.ErrorMessage, StringComparison.Ordinal);
        Assert.True(ContainsCyrillic(result.ErrorMessage), $"Expected Russian error message, got: {result.ErrorMessage}");

        var unsignedTs = OfficialLaunchQueryWithoutSign("494075", null);
        Assert.False(verifier.Verify(unsignedTs, OfficialAppId, OfficialSecret, TimeSpan.FromHours(24)).IsValid);
    }

    [Fact]
    public void Verify_TamperedUserOrWrongAppId_IsRejected()
    {
        var verifier = new VkLaunchParamsVerifier(TimeProvider.System);
        var fresh = CreateFreshLaunchQuery();
        var tampered = fresh.Replace("vk_user_id=494075", "vk_user_id=494076", StringComparison.Ordinal);

        Assert.True(verifier.Verify(fresh, OfficialAppId, OfficialSecret, TimeSpan.FromHours(24)).IsValid);
        Assert.False(verifier.Verify(tampered, OfficialAppId, OfficialSecret, TimeSpan.FromHours(24)).IsValid);
        Assert.False(verifier.Verify(fresh, "999999", OfficialSecret, TimeSpan.FromHours(24)).IsValid);
        Assert.False(verifier.Verify(fresh, OfficialAppId, "wrong-secret", TimeSpan.FromHours(24)).IsValid);
    }

    [Fact]
    public void Verify_ExpiredFutureOrOutOfRangeTimestamp_IsRejected()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        var verifier = new VkLaunchParamsVerifier(new FixedTimeProvider(now));

        Assert.True(verifier.Verify(WithTimestamp(now.AddMinutes(-5)), OfficialAppId, OfficialSecret, TimeSpan.FromHours(1)).IsValid);
        Assert.False(verifier.Verify(WithTimestamp(now.AddHours(-3)), OfficialAppId, OfficialSecret, TimeSpan.FromHours(1)).IsValid);
        Assert.False(verifier.Verify(WithTimestamp(now.AddMinutes(10)), OfficialAppId, OfficialSecret, TimeSpan.FromHours(1)).IsValid);

        var hugeCanonical = "vk_app_id=6736218&vk_ts=99999999999999999999&vk_user_id=494075";
        var hugeSign = VkLaunchParamsVerifier.ComputeSign(hugeCanonical, OfficialSecret);
        var hugeResult = verifier.Verify($"vk_user_id=494075&vk_app_id=6736218&vk_ts=99999999999999999999&sign={hugeSign}", OfficialAppId, OfficialSecret, TimeSpan.FromHours(24));
        Assert.False(hugeResult.IsValid);
    }

    [Fact]
    public void Verify_Rfc3986EncodingForCommasAndSpaces_MatchesOfficialRule()
    {
        var now = DateTimeOffset.UtcNow;
        var verifier = new VkLaunchParamsVerifier(new FixedTimeProvider(now));
        var canonical = $"vk_access_token_settings=friends%2Cstories&vk_app_id=6736218&vk_ref=hello%20world&vk_ts={now.ToUnixTimeSeconds()}&vk_user_id=494075";
        var sign = VkLaunchParamsVerifier.ComputeSign(canonical, OfficialSecret);
        var query = $"vk_user_id=494075&vk_app_id=6736218&vk_ts={now.ToUnixTimeSeconds()}&vk_access_token_settings=friends%2Cstories&vk_ref=hello%20world&sign={sign}";

        var result = verifier.Verify(query, OfficialAppId, OfficialSecret, TimeSpan.FromHours(24));
        Assert.True(result.IsValid, result.ErrorMessage);
    }

    [Fact]
    public async Task MiniAppSessionEndpoint_IssuesSession_AndWebSocketRejectsForeignOrigin()
    {
        using var server = CreateTestServer("Production");
        using var client = server.CreateClient();

        var disabledLogin = await client.GetAsync("/api/auth/vk/login");
        Assert.Equal(HttpStatusCode.NotFound, disabledLogin.StatusCode);

        var tampered = await client.PostAsJsonAsync("/api/auth/vk-mini-app/session", new
        {
            launchParams = CreateFreshLaunchQuery().Replace("494075", "494076", StringComparison.Ordinal),
        });
        Assert.Equal(HttpStatusCode.BadRequest, tampered.StatusCode);

        var valid = await client.PostAsJsonAsync("/api/auth/vk-mini-app/session", new { launchParams = CreateFreshLaunchQuery() });
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
        var cookie = valid.Headers.GetValues("Set-Cookie").First(x => x.StartsWith("hogsmeade_session=", StringComparison.Ordinal)).Split(';')[0];
        Assert.Contains("samesite=none", valid.Headers.GetValues("Set-Cookie").First(x => x.StartsWith("hogsmeade_session=", StringComparison.Ordinal)), StringComparison.OrdinalIgnoreCase);

        using var evilWs = new HttpRequestMessage(HttpMethod.Get, "/ws");
        evilWs.Headers.Add("Cookie", cookie);
        evilWs.Headers.Add("Origin", "https://evil.example.com");
        var evilResponse = await client.SendAsync(evilWs);
        Assert.Equal(HttpStatusCode.Unauthorized, evilResponse.StatusCode);

        using var selfWs = new HttpRequestMessage(HttpMethod.Get, "/ws");
        selfWs.Headers.Add("Cookie", cookie);
        selfWs.Headers.Add("Origin", "http://localhost");
        var selfResponse = await client.SendAsync(selfWs);
        Assert.Equal(HttpStatusCode.OK, selfResponse.StatusCode);
    }

    [Fact]
    public async Task MiniAppSessionEndpoint_InDevelopment_IssuesSameSiteNoneSecureCookie_AndAuthenticatesSession()
    {
        using var server = CreateTestServer("Development");
        using var client = server.CreateClient();

        var tampered = await client.PostAsJsonAsync("/api/auth/vk-mini-app/session", new
        {
            launchParams = CreateFreshLaunchQuery().Replace("494075", "494076", StringComparison.Ordinal),
        });
        Assert.Equal(HttpStatusCode.BadRequest, tampered.StatusCode);
        var tamperedError = await tampered.Content.ReadFromJsonAsync<InvalidLaunchParamsDto>();
        Assert.NotNull(tamperedError);
        Assert.Equal("invalid_launch_params", tamperedError.Error);
        Assert.True(ContainsCyrillic(tamperedError.Message), $"Expected Russian error message, got: {tamperedError.Message}");

        var missingTs = await client.PostAsJsonAsync("/api/auth/vk-mini-app/session", new { launchParams = OfficialDocQueryWithoutTs });
        Assert.Equal(HttpStatusCode.BadRequest, missingTs.StatusCode);
        var missingTsError = await missingTs.Content.ReadFromJsonAsync<InvalidLaunchParamsDto>();
        Assert.NotNull(missingTsError);
        Assert.Equal("invalid_launch_params", missingTsError.Error);
        Assert.Contains("vk_ts", missingTsError.Message, StringComparison.Ordinal);
        Assert.True(ContainsCyrillic(missingTsError.Message), $"Expected Russian error message, got: {missingTsError.Message}");

        var valid = await client.PostAsJsonAsync("/api/auth/vk-mini-app/session", new { launchParams = CreateFreshLaunchQuery() });
        Assert.Equal(HttpStatusCode.OK, valid.StatusCode);
        var setCookie = valid.Headers.GetValues("Set-Cookie").First(x => x.StartsWith("hogsmeade_session=", StringComparison.Ordinal));
        Assert.Contains("samesite=none", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);

        var cookie = setCookie.Split(';')[0];
        using var sessionRequest = new HttpRequestMessage(HttpMethod.Get, "/api/auth/session");
        sessionRequest.Headers.Add("Cookie", cookie);
        using var sessionResponse = await client.SendAsync(sessionRequest);
        Assert.Equal(HttpStatusCode.OK, sessionResponse.StatusCode);

        var session = await sessionResponse.Content.ReadFromJsonAsync<SessionDto>();
        Assert.NotNull(session);
        Assert.NotEqual(Guid.Empty, session.AccountId);
        Assert.Equal("vk_mini_app", session.Provider);
        Assert.True(session.VkMiniApp);
    }

    internal static string CreateFreshLaunchQuery(string userId = "494075") =>
        OfficialLaunchQueryWithoutSign(userId, DateTimeOffset.UtcNow.ToUnixTimeSeconds());

    private static string OfficialLaunchQueryWithoutSign(string userId, long? unixTs)
    {
        var tsPart = unixTs.HasValue
            ? $"&vk_ts={unixTs.Value}"
            : string.Empty;
        var canonical = $"vk_app_id={OfficialAppId}{tsPart}&vk_user_id={userId}";
        var sign = VkLaunchParamsVerifier.ComputeSign(canonical, OfficialSecret);
        return $"vk_user_id={userId}&vk_app_id={OfficialAppId}{tsPart}&sign={sign}";
    }

    private static string WithTimestamp(DateTimeOffset timestamp)
    {
        var canonical = $"vk_app_id={OfficialAppId}&vk_ts={timestamp.ToUnixTimeSeconds()}&vk_user_id=494075";
        return $"vk_user_id=494075&vk_app_id={OfficialAppId}&vk_ts={timestamp.ToUnixTimeSeconds()}&sign={VkLaunchParamsVerifier.ComputeSign(canonical, OfficialSecret)}";
    }

    private static TestServer CreateTestServer(string environment)
    {
        var host = new HostBuilder()
            .UseEnvironment(environment)
            .ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Persistence:Provider"] = "InMemory",
                    ["VkMiniApp:Enabled"] = "true",
                    ["VkMiniApp:AppId"] = OfficialAppId,
                    ["VkMiniApp:Secret"] = OfficialSecret,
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
                    })
                    .Configure(app =>
                    {
                        app.UseRouting();
                        app.UseAuthentication();
                        app.UseAuthorization();
                        app.UseEndpoints(endpoints =>
                        {
                            endpoints.MapAuthEndpoints();
                            endpoints.Map("/ws", (HttpContext ctx) =>
                                ctx.User.Identity?.IsAuthenticated == true
                                    ? Results.Ok("authenticated")
                                    : Results.Unauthorized());
                        });
                    });
            })
            .Start();

        return host.GetTestServer();
    }

    private static bool ContainsCyrillic(string text) => text.Any(c => c is >= 'А' and <= 'я' or 'Ё' or 'ё');

    private sealed record InvalidLaunchParamsDto(string Error, string Message);
    private sealed record SessionDto(Guid AccountId, string DisplayName, string Provider, bool VkMiniApp);

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
