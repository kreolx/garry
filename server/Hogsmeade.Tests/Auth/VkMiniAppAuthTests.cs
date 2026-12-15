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

    [Fact]
    public async Task MiniAppSessionEndpoint_WithDisplayName_SanitizesAndIssuesSession_AndUpdatesOnRepeatLogin()
    {
        using var server = CreateTestServer("Production");
        using var client = server.CreateClient();

        var firstLogin = await client.PostAsJsonAsync("/api/auth/vk-mini-app/session", new
        {
            launchParams = CreateFreshLaunchQuery(),
            displayName = "  Иван   Иванов  ",
        });
        Assert.Equal(HttpStatusCode.OK, firstLogin.StatusCode);
        var firstSession = await firstLogin.Content.ReadFromJsonAsync<MiniAppSessionDto>();
        Assert.NotNull(firstSession);
        Assert.NotEqual(Guid.Empty, firstSession.AccountId);
        Assert.Equal("Иван Иванов", firstSession.DisplayName);

        var firstCookie = ExtractCookie(firstLogin, "hogsmeade_session");
        var firstPrincipal = await GetSessionAsync(client, firstCookie);
        Assert.Equal(firstSession.AccountId, firstPrincipal.AccountId);
        Assert.Equal("Иван Иванов", firstPrincipal.DisplayName);
        Assert.Equal("vk_mini_app", firstPrincipal.Provider);
        Assert.True(firstPrincipal.VkMiniApp);

        var secondLogin = await client.PostAsJsonAsync("/api/auth/vk-mini-app/session", new
        {
            launchParams = CreateFreshLaunchQuery(),
            displayName = "  Пётр   Петров ",
        });
        Assert.Equal(HttpStatusCode.OK, secondLogin.StatusCode);
        var secondSession = await secondLogin.Content.ReadFromJsonAsync<MiniAppSessionDto>();
        Assert.NotNull(secondSession);
        Assert.Equal(firstSession.AccountId, secondSession.AccountId);
        Assert.Equal("Пётр Петров", secondSession.DisplayName);

        var secondCookie = ExtractCookie(secondLogin, "hogsmeade_session");
        var secondPrincipal = await GetSessionAsync(client, secondCookie);
        Assert.Equal(firstSession.AccountId, secondPrincipal.AccountId);
        Assert.Equal("Пётр Петров", secondPrincipal.DisplayName);

        var emptyNameLogin = await client.PostAsJsonAsync("/api/auth/vk-mini-app/session", new
        {
            launchParams = CreateFreshLaunchQuery(),
            displayName = "   ",
        });
        Assert.Equal(HttpStatusCode.OK, emptyNameLogin.StatusCode);
        var emptyNameSession = await emptyNameLogin.Content.ReadFromJsonAsync<MiniAppSessionDto>();
        Assert.NotNull(emptyNameSession);
        Assert.Equal(firstSession.AccountId, emptyNameSession.AccountId);
        Assert.Equal("Пётр Петров", emptyNameSession.DisplayName);
    }

    [Fact]
    public async Task MiniAppSessionEndpoint_SanitizesControlChars_AndLimitsDisplayNameTo64Chars()
    {
        using var server = CreateTestServer("Production");
        using var client = server.CreateClient();

        var controlCharsLogin = await client.PostAsJsonAsync("/api/auth/vk-mini-app/session", new
        {
            launchParams = CreateFreshLaunchQuery("494075"),
            displayName = "Иван\u0000\u0007\t\u001FИванов\n",
        });
        Assert.Equal(HttpStatusCode.OK, controlCharsLogin.StatusCode);
        var controlCharsSession = await controlCharsLogin.Content.ReadFromJsonAsync<MiniAppSessionDto>();
        Assert.NotNull(controlCharsSession);
        Assert.Equal("Иван Иванов", controlCharsSession.DisplayName);

        var onlyControlCharsLogin = await client.PostAsJsonAsync("/api/auth/vk-mini-app/session", new
        {
            launchParams = CreateFreshLaunchQuery("494076"),
            displayName = "\u0000\u0001 \t\n\u001F",
        });
        Assert.Equal(HttpStatusCode.OK, onlyControlCharsLogin.StatusCode);
        var onlyControlCharsSession = await onlyControlCharsLogin.Content.ReadFromJsonAsync<MiniAppSessionDto>();
        Assert.NotNull(onlyControlCharsSession);
        Assert.Equal("Волшебник", onlyControlCharsSession.DisplayName);

        var longCyrillicLogin = await client.PostAsJsonAsync("/api/auth/vk-mini-app/session", new
        {
            launchParams = CreateFreshLaunchQuery("494077"),
            displayName = new string('А', 80),
        });
        Assert.Equal(HttpStatusCode.OK, longCyrillicLogin.StatusCode);
        var longCyrillicSession = await longCyrillicLogin.Content.ReadFromJsonAsync<MiniAppSessionDto>();
        Assert.NotNull(longCyrillicSession);
        Assert.Equal(64, longCyrillicSession.DisplayName.Length);
        Assert.Equal(new string('А', 64), longCyrillicSession.DisplayName);
        Assert.DoesNotContain(longCyrillicSession.DisplayName, char.IsControl);

        var longCyrillicCookie = ExtractCookie(longCyrillicLogin, "hogsmeade_session");
        var longCyrillicPrincipal = await GetSessionAsync(client, longCyrillicCookie);
        Assert.Equal(longCyrillicSession.AccountId, longCyrillicPrincipal.AccountId);
        Assert.Equal(new string('А', 64), longCyrillicPrincipal.DisplayName);

        var longEmojiLogin = await client.PostAsJsonAsync("/api/auth/vk-mini-app/session", new
        {
            launchParams = CreateFreshLaunchQuery("494078"),
            displayName = string.Concat(Enumerable.Repeat("🧙", 40)),
        });
        Assert.Equal(HttpStatusCode.OK, longEmojiLogin.StatusCode);
        var longEmojiSession = await longEmojiLogin.Content.ReadFromJsonAsync<MiniAppSessionDto>();
        Assert.NotNull(longEmojiSession);
        Assert.Equal(64, longEmojiSession.DisplayName.Length);
        Assert.Equal(string.Concat(Enumerable.Repeat("🧙", 32)), longEmojiSession.DisplayName);
        Assert.DoesNotContain(longEmojiSession.DisplayName, char.IsControl);

        var splitEmojiBoundaryLogin = await client.PostAsJsonAsync("/api/auth/vk-mini-app/session", new
        {
            launchParams = CreateFreshLaunchQuery("494079"),
            displayName = new string('Б', 63) + " 🧙",
        });
        Assert.Equal(HttpStatusCode.OK, splitEmojiBoundaryLogin.StatusCode);
        var splitEmojiBoundarySession = await splitEmojiBoundaryLogin.Content.ReadFromJsonAsync<MiniAppSessionDto>();
        Assert.NotNull(splitEmojiBoundarySession);
        Assert.Equal(new string('Б', 63), splitEmojiBoundarySession.DisplayName);
    }

    [Fact]
    public async Task MiniAppSessionEndpoint_WithoutDisplayName_UsesRussianFallback()
    {
        using var server = CreateTestServer("Production");
        using var client = server.CreateClient();

        var login = await client.PostAsJsonAsync("/api/auth/vk-mini-app/session", new { launchParams = CreateFreshLaunchQuery() });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var session = await login.Content.ReadFromJsonAsync<MiniAppSessionDto>();
        Assert.NotNull(session);
        Assert.Equal("Волшебник", session.DisplayName);
        Assert.True(ContainsCyrillic(session.DisplayName), $"Expected Russian fallback name, got: {session.DisplayName}");

        var cookie = ExtractCookie(login, "hogsmeade_session");
        var principal = await GetSessionAsync(client, cookie);
        Assert.Equal(session.AccountId, principal.AccountId);
        Assert.Equal("Волшебник", principal.DisplayName);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("  \t\n ", null)]
    [InlineData("\u0000\u0007\u001F", null)]
    [InlineData("  Иван   Иванов  ", "Иван Иванов")]
    [InlineData("Иван\u0000\u0007Иванов", "ИванИванов")]
    [InlineData("Гарри\u0000 Поттер\u200D🧙🏻‍♂️", "Гарри Поттер\u200D🧙🏻‍♂️")]
    public void SanitizeVkMiniAppDisplayName_NormalizesInput(string? input, string? expected)
    {
        Assert.Equal(expected, AuthModule.SanitizeVkMiniAppDisplayName(input));
    }

    [Fact]
    public void SanitizeVkMiniAppDisplayName_DoesNotSplitSurrogatePairsAt64Chars()
    {
        Assert.Equal("abc", AuthModule.SanitizeVkMiniAppDisplayName("\uD800abc\uDC00"));
        Assert.Equal(new string('А', 64), AuthModule.SanitizeVkMiniAppDisplayName(new string('А', 65)));
        Assert.Equal(new string('А', 62) + "🧙", AuthModule.SanitizeVkMiniAppDisplayName(new string('А', 62) + "🧙"));
        Assert.Equal(new string('А', 63), AuthModule.SanitizeVkMiniAppDisplayName(new string('А', 63) + "🧙"));
        Assert.Equal(new string('А', 62), AuthModule.SanitizeVkMiniAppDisplayName(new string('А', 62) + " 🧙"));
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

    private static async Task<SessionDto> GetSessionAsync(HttpClient client, string cookie)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/session");
        request.Headers.Add("Cookie", cookie);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var session = await response.Content.ReadFromJsonAsync<SessionDto>();
        Assert.NotNull(session);
        return session;
    }

    private static string ExtractCookie(HttpResponseMessage response, string name) =>
        response.Headers.GetValues("Set-Cookie").First(x => x.StartsWith(name + "=", StringComparison.Ordinal)).Split(';')[0];

    private static bool ContainsCyrillic(string text) => text.Any(c => c is >= 'А' and <= 'я' or 'Ё' or 'ё');

    private sealed record InvalidLaunchParamsDto(string Error, string Message);
    private sealed record MiniAppSessionDto(Guid AccountId, string DisplayName);
    private sealed record SessionDto(Guid AccountId, string DisplayName, string Provider, bool VkMiniApp);

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
