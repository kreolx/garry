using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Hogsmeade.Server.Modules.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Tests.Auth;

public sealed class YandexIdOAuthTests
{
    private const string TestClientId = "yandex_client_id_123";
    private const string TestClientSecret = "fake_yandex_client_secret_for_tests_only";
    private const string TestRedirectUri = "https://game.example.com/api/auth/yandex/callback";

    [Fact]
    public async Task DisabledByDefault_ConfigAndLoginAreUnavailable()
    {
        using var server = CreateServer(yandexIdEnabled: false, out _);
        using var client = server.CreateClient();

        var config = await client.GetFromJsonAsync<AuthConfigDto>("/api/auth/config");
        Assert.NotNull(config);
        Assert.False(config.YandexIdEnabled);
        Assert.False(config.VkIdEnabled);
        Assert.False(config.VkMiniAppEnabled);

        var login = await client.GetAsync("/api/auth/yandex/login");
        Assert.Equal(HttpStatusCode.NotFound, login.StatusCode);

        var callback = await client.GetAsync("/api/auth/yandex/callback?code=x&state=y");
        Assert.Equal(HttpStatusCode.NotFound, callback.StatusCode);
    }

    [Fact]
    public async Task FullLoginFlow_UsesYandexLoginAsNickname_MapsStableAccount_AndRejectsReplayAndBadState()
    {
        using var server = CreateServer(yandexIdEnabled: true, out var handler);
        EnqueueToken(handler, "fake-yandex-token-1");
        Uri? firstUserInfoUri = null;
        string? firstUserInfoAuth = null;
        handler.Enqueue((request, _) =>
        {
            firstUserInfoUri = request.RequestUri;
            firstUserInfoAuth = request.Headers.Authorization?.ToString();
            return JsonResponse("""{"id":"123456789","login":"ivan.petrov","display_name":"Иван Петров"}""");
        });
        EnqueueToken(handler, "fake-yandex-token-2");
        handler.EnqueueJson("""{"id":123456789,"login":"ivan.petrov","display_name":"Иван Петров"}""");

        using var client = server.CreateClient();

        var loginResponse = await client.GetAsync("/api/auth/yandex/login?returnTo=/world");
        Assert.Equal(HttpStatusCode.Redirect, loginResponse.StatusCode);
        var authorizeUri = loginResponse.Headers.Location!;
        Assert.Equal("https://oauth.yandex.ru", authorizeUri.GetLeftPart(UriPartial.Authority));
        Assert.Equal("/authorize", authorizeUri.AbsolutePath);
        var authorizeParams = ParseForm(authorizeUri.Query.TrimStart('?'));
        Assert.Equal("code", authorizeParams["response_type"]);
        Assert.Equal(TestClientId, authorizeParams["client_id"]);
        Assert.Equal(TestRedirectUri, authorizeParams["redirect_uri"]);
        Assert.False(authorizeParams.ContainsKey("scope"));
        Assert.True(authorizeParams["state"].Length >= 32);

        var correlationCookie = ExtractCookie(loginResponse, "hogsmeade_yandex_correlation");
        var correlationSetCookie = loginResponse.Headers.GetValues("Set-Cookie")
            .First(x => x.StartsWith("hogsmeade_yandex_correlation=", StringComparison.Ordinal));
        Assert.Contains("httponly", correlationSetCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", correlationSetCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", correlationSetCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/api/auth/yandex", correlationSetCookie, StringComparison.OrdinalIgnoreCase);

        var callbackUrl = $"/api/auth/yandex/callback?code=fake-code&state={Uri.EscapeDataString(authorizeParams["state"])}";
        using var callbackRequest = new HttpRequestMessage(HttpMethod.Get, callbackUrl);
        callbackRequest.Headers.Add("Cookie", correlationCookie);
        var callbackResponse = await client.SendAsync(callbackRequest);

        Assert.Equal(HttpStatusCode.Redirect, callbackResponse.StatusCode);
        Assert.Equal("/world", callbackResponse.Headers.Location!.ToString());
        var sessionCookie = ExtractCookie(callbackResponse, "hogsmeade_session");

        Assert.Equal(2, handler.Requests.Count);
        var tokenRequest = handler.Requests[0];
        Assert.Equal(HttpMethod.Post, tokenRequest.Method);
        Assert.Equal("https://oauth.yandex.ru/token", tokenRequest.Uri!.ToString());
        Assert.Equal("application/x-www-form-urlencoded", tokenRequest.ContentType);
        Assert.DoesNotContain(TestClientSecret, tokenRequest.Uri.Query);
        var tokenForm = ParseForm(tokenRequest.Body!);
        Assert.Equal("authorization_code", tokenForm["grant_type"]);
        Assert.Equal("fake-code", tokenForm["code"]);
        Assert.Equal(TestClientId, tokenForm["client_id"]);
        Assert.Equal(TestClientSecret, tokenForm["client_secret"]);
        Assert.Equal(4, tokenForm.Count);

        Assert.Equal(HttpMethod.Get, handler.Requests[1].Method);
        Assert.NotNull(firstUserInfoUri);
        Assert.Equal("https://login.yandex.ru", firstUserInfoUri.GetLeftPart(UriPartial.Authority));
        Assert.Equal("/info", firstUserInfoUri.AbsolutePath);
        Assert.Equal("?format=json", firstUserInfoUri.Query);
        Assert.DoesNotContain("fake-yandex-token-1", firstUserInfoUri.ToString());
        Assert.Equal("OAuth fake-yandex-token-1", firstUserInfoAuth);

        using var sessionRequest = new HttpRequestMessage(HttpMethod.Get, "/api/auth/session");
        sessionRequest.Headers.Add("Cookie", sessionCookie);
        var sessionResponse = await client.SendAsync(sessionRequest);
        Assert.Equal(HttpStatusCode.OK, sessionResponse.StatusCode);
        var session = await sessionResponse.Content.ReadFromJsonAsync<SessionDto>();
        Assert.NotNull(session);
        Assert.Equal("ivan.petrov", session.DisplayName);
        Assert.Equal("yandex", session.Provider);

        using var replayRequest = new HttpRequestMessage(HttpMethod.Get, callbackUrl);
        replayRequest.Headers.Add("Cookie", correlationCookie);
        var replayResponse = await client.SendAsync(replayRequest);
        Assert.Equal(HttpStatusCode.Redirect, replayResponse.StatusCode);
        Assert.Equal("/?authError=yandex_state", replayResponse.Headers.Location!.ToString());
        Assert.Equal(2, handler.Requests.Count);

        var secondLogin = await client.GetAsync("/api/auth/yandex/login?returnTo=https://evil.example.com/steal");
        var secondParams = ParseForm(secondLogin.Headers.Location!.Query.TrimStart('?'));
        var secondCorrelation = ExtractCookie(secondLogin, "hogsmeade_yandex_correlation");
        using var secondCallback = new HttpRequestMessage(HttpMethod.Get, $"/api/auth/yandex/callback?code=fake-code-2&state={Uri.EscapeDataString(secondParams["state"])}");
        secondCallback.Headers.Add("Cookie", secondCorrelation);
        var secondResponse = await client.SendAsync(secondCallback);
        Assert.Equal("/", secondResponse.Headers.Location!.ToString());

        using var secondSessionRequest = new HttpRequestMessage(HttpMethod.Get, "/api/auth/session");
        secondSessionRequest.Headers.Add("Cookie", ExtractCookie(secondResponse, "hogsmeade_session"));
        var secondSession = await (await client.SendAsync(secondSessionRequest)).Content.ReadFromJsonAsync<SessionDto>();
        Assert.NotNull(secondSession);
        Assert.Equal(session.AccountId, secondSession.AccountId);
        Assert.Equal("ivan.petrov", secondSession.DisplayName);

        var badStateLogin = await client.GetAsync("/api/auth/yandex/login");
        var badStateCorrelation = ExtractCookie(badStateLogin, "hogsmeade_yandex_correlation");
        using var badStateCallback = new HttpRequestMessage(HttpMethod.Get, "/api/auth/yandex/callback?code=x&state=wrong-state");
        badStateCallback.Headers.Add("Cookie", badStateCorrelation);
        var badStateResponse = await client.SendAsync(badStateCallback);
        Assert.Equal("/?authError=yandex_state", badStateResponse.Headers.Location!.ToString());
        Assert.Equal(4, handler.Requests.Count);
    }

    [Fact]
    public async Task Callback_RejectsDuplicateParametersMissingCookieAndProviderDenial()
    {
        using var server = CreateServer(yandexIdEnabled: true, out var handler);
        using var client = server.CreateClient();

        var noCookie = await client.GetAsync("/api/auth/yandex/callback?code=x&state=y");
        Assert.Equal("/?authError=yandex_state", noCookie.Headers.Location!.ToString());

        var deniedLogin = await client.GetAsync("/api/auth/yandex/login");
        var deniedState = ParseForm(deniedLogin.Headers.Location!.Query.TrimStart('?'))["state"];
        var deniedCookie = ExtractCookie(deniedLogin, "hogsmeade_yandex_correlation");
        using var deniedRequest = new HttpRequestMessage(HttpMethod.Get, $"/api/auth/yandex/callback?error=access_denied&state={Uri.EscapeDataString(deniedState)}");
        deniedRequest.Headers.Add("Cookie", deniedCookie);
        var deniedResponse = await client.SendAsync(deniedRequest);
        Assert.Equal("/?authError=yandex_denied", deniedResponse.Headers.Location!.ToString());

        var duplicateLogin = await client.GetAsync("/api/auth/yandex/login");
        var duplicateState = ParseForm(duplicateLogin.Headers.Location!.Query.TrimStart('?'))["state"];
        var duplicateCookie = ExtractCookie(duplicateLogin, "hogsmeade_yandex_correlation");
        using var duplicateRequest = new HttpRequestMessage(
            HttpMethod.Get,
            $"/api/auth/yandex/callback?code=a&code=b&state={Uri.EscapeDataString(duplicateState)}");
        duplicateRequest.Headers.Add("Cookie", duplicateCookie);
        var duplicateResponse = await client.SendAsync(duplicateRequest);
        Assert.Equal("/?authError=yandex_state", duplicateResponse.Headers.Location!.ToString());

        var duplicateStateLogin = await client.GetAsync("/api/auth/yandex/login");
        var duplicateStateValue = ParseForm(duplicateStateLogin.Headers.Location!.Query.TrimStart('?'))["state"];
        var duplicateStateCookie = ExtractCookie(duplicateStateLogin, "hogsmeade_yandex_correlation");
        using var duplicateStateRequest = new HttpRequestMessage(
            HttpMethod.Get,
            $"/api/auth/yandex/callback?code=a&state={Uri.EscapeDataString(duplicateStateValue)}&state={Uri.EscapeDataString(duplicateStateValue)}");
        duplicateStateRequest.Headers.Add("Cookie", duplicateStateCookie);
        var duplicateStateResponse = await client.SendAsync(duplicateStateRequest);
        Assert.Equal("/?authError=yandex_state", duplicateStateResponse.Headers.Location!.ToString());

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Callback_TokenExchangeError_RedirectsToYandexExchange()
    {
        using var server = CreateServer(yandexIdEnabled: true, out var handler);
        handler.EnqueueJson(
            """{"error":"invalid_grant","error_description":"Code is expired","access_token":"should_not_leak"}""",
            HttpStatusCode.BadRequest);

        using var client = server.CreateClient();
        var login = await client.GetAsync("/api/auth/yandex/login");
        var state = ParseForm(login.Headers.Location!.Query.TrimStart('?'))["state"];
        var correlation = ExtractCookie(login, "hogsmeade_yandex_correlation");

        using var callback = new HttpRequestMessage(HttpMethod.Get, $"/api/auth/yandex/callback?code=expired-code&state={Uri.EscapeDataString(state)}");
        callback.Headers.Add("Cookie", correlation);
        var response = await client.SendAsync(callback);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/?authError=yandex_exchange", response.Headers.Location!.ToString());
        Assert.DoesNotContain("should_not_leak", await response.Content.ReadAsStringAsync());
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Callback_HttpRequestException_RedirectsToYandexUnavailable()
    {
        using var server = CreateServer(yandexIdEnabled: true, out var handler);
        handler.Enqueue((_, _) => throw new HttpRequestException("simulated upstream connection failure"));

        using var client = server.CreateClient();
        var login = await client.GetAsync("/api/auth/yandex/login");
        var state = ParseForm(login.Headers.Location!.Query.TrimStart('?'))["state"];
        var correlation = ExtractCookie(login, "hogsmeade_yandex_correlation");

        using var callback = new HttpRequestMessage(HttpMethod.Get, $"/api/auth/yandex/callback?code=code&state={Uri.EscapeDataString(state)}");
        callback.Headers.Add("Cookie", correlation);
        var response = await client.SendAsync(callback);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/?authError=yandex_unavailable", response.Headers.Location!.ToString());
        Assert.Single(handler.Requests);
    }

    [Fact]
    public void BuildAuthorizationUri_IncludesScopeOnlyWhenNonEmpty()
    {
        var handler = new FakeHttpMessageHandler();
        var defaultClient = CreateClient(handler);
        var defaultUri = defaultClient.BuildAuthorizationUri("state-123");
        Assert.Equal("https://oauth.yandex.ru/authorize", defaultUri.GetLeftPart(UriPartial.Path));
        var defaultParams = ParseForm(defaultUri.Query.TrimStart('?'));
        Assert.Equal("code", defaultParams["response_type"]);
        Assert.Equal(TestClientId, defaultParams["client_id"]);
        Assert.Equal(TestRedirectUri, defaultParams["redirect_uri"]);
        Assert.Equal("state-123", defaultParams["state"]);
        Assert.False(defaultParams.ContainsKey("scope"));

        var scopedClient = CreateClient(handler, scope: "login info");
        var scopedUri = scopedClient.BuildAuthorizationUri("state-123");
        var scopedParams = ParseForm(scopedUri.Query.TrimStart('?'));
        Assert.Equal("login info", scopedParams["scope"]);
        Assert.Contains("scope=login%20info", scopedUri.Query);
    }

    [Fact]
    public async Task ExchangeCode_YandexError_DoesNotLeakResponseBodyOrTokens()
    {
        var handler = new FakeHttpMessageHandler();
        handler.EnqueueJson(
            """{"error":"invalid_grant","error_description":"Code is expired","access_token":"should_not_leak"}""",
            HttpStatusCode.BadRequest);
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<YandexIdOAuthException>(() =>
            client.ExchangeCodeAsync("bad-code", CancellationToken.None));

        Assert.Equal("yandex_error", ex.SafeCode);
        Assert.Equal("invalid_grant:http_400", ex.DiagnosticCode);
        Assert.DoesNotContain("should_not_leak", ex.Message);
        Assert.DoesNotContain("should_not_leak", ex.DiagnosticCode);
        Assert.DoesNotContain("Code is expired", ex.Message);
        Assert.DoesNotContain("Code is expired", ex.DiagnosticCode);
    }

    [Fact]
    public async Task ExchangeCode_NonJsonError_ReportsSafeDiagnosticCode()
    {
        var handler = new FakeHttpMessageHandler();
        handler.Enqueue((_, _) => new HttpResponseMessage(HttpStatusCode.BadGateway)
        {
            Content = new StringContent("<html>bad gateway secret-body</html>", Encoding.UTF8, "text/html"),
        });
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<YandexIdOAuthException>(() =>
            client.ExchangeCodeAsync("bad-code", CancellationToken.None));

        Assert.Equal("invalid_response", ex.SafeCode);
        Assert.Equal("non_json:http_502", ex.DiagnosticCode);
        Assert.DoesNotContain("secret-body", ex.Message);
        Assert.DoesNotContain("secret-body", ex.DiagnosticCode);
    }

    [Fact]
    public async Task ExchangeCode_MissingAccessToken_ThrowsSafeInvalidResponse()
    {
        var handler = new FakeHttpMessageHandler();
        handler.EnqueueJson("""{"token_type":"bearer"}""");
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<YandexIdOAuthException>(() =>
            client.ExchangeCodeAsync("code", CancellationToken.None));

        Assert.Equal("invalid_response", ex.SafeCode);
        Assert.Equal("missing_access_token", ex.DiagnosticCode);
    }

    [Fact]
    public async Task GetUserInfo_SendsOAuthHeader_ParsesNumericIdAndTrimsLogin()
    {
        var handler = new FakeHttpMessageHandler();
        string? authorization = null;
        handler.Enqueue((request, _) =>
        {
            authorization = request.Headers.Authorization?.ToString();
            return JsonResponse("""{"id":987654321,"login":"  hermione  ","display_name":"Hermione Granger"}""");
        });
        var client = CreateClient(handler);

        var profile = await client.GetUserInfoAsync("secret-access-token", CancellationToken.None);

        Assert.Equal("987654321", profile.UserId);
        Assert.Equal("hermione", profile.Login);
        Assert.Equal("Hermione Granger", profile.DisplayName);
        Assert.Equal("OAuth secret-access-token", authorization);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://login.yandex.ru/info?format=json", request.Uri!.ToString());
        Assert.DoesNotContain("secret-access-token", request.Uri.ToString());
    }

    [Fact]
    public async Task GetUserInfo_InvalidProfile_ThrowsSafeExceptionWithoutLeakingToken()
    {
        var handler = new FakeHttpMessageHandler();
        handler.EnqueueJson("""{"id":"","login":"ivan.petrov"}""");
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<YandexIdOAuthException>(() =>
            client.GetUserInfoAsync("secret-access-token", CancellationToken.None));

        Assert.Equal("invalid_profile", ex.SafeCode);
        Assert.Equal("invalid_id", ex.DiagnosticCode);
        Assert.DoesNotContain("secret-access-token", ex.Message);
        Assert.DoesNotContain("secret-access-token", ex.DiagnosticCode);
    }

    [Fact]
    public void SanitizeYandexDisplayName_PrefersLoginAndNormalizesWhitespaceAndControlChars()
    {
        Assert.Equal("ivan.petrov", AuthModule.SanitizeYandexDisplayName("  ivan.petrov  ", "Иван Петров", "1"));
        Assert.Equal("ivan.petrov", AuthModule.SanitizeYandexDisplayName("ivan\u200B.petrov\u0007\n", null, "1"));
        Assert.Equal("ivan petrov", AuthModule.SanitizeYandexDisplayName("  ivan \t  petrov ", null, "1"));
    }

    [Fact]
    public void SanitizeYandexDisplayName_TruncatesTo64CharsWithoutSplittingSurrogatePairs()
    {
        var longLogin = new string('a', 80);
        var truncated = AuthModule.SanitizeYandexDisplayName(longLogin, null, "1");
        Assert.Equal(64, truncated.Length);
        Assert.Equal(new string('a', 64), truncated);

        const string emoji = "\U0001F600";
        var exactFit = new string('b', 62) + emoji + "tail";
        var exactResult = AuthModule.SanitizeYandexDisplayName(exactFit, null, "1");
        Assert.Equal(64, exactResult.Length);
        Assert.Equal(new string('b', 62) + emoji, exactResult);
        Assert.True(char.IsHighSurrogate(exactResult[^2]));
        Assert.True(char.IsLowSurrogate(exactResult[^1]));

        var overflow = new string('c', 63) + emoji;
        var overflowResult = AuthModule.SanitizeYandexDisplayName(overflow, null, "1");
        Assert.Equal(new string('c', 63), overflowResult);
        Assert.False(char.IsHighSurrogate(overflowResult[^1]));
        Assert.False(char.IsLowSurrogate(overflowResult[^1]));

        var unpaired = AuthModule.SanitizeYandexDisplayName("ab\uD83Dcd\uDE00ef", null, "1");
        Assert.Equal("abcdef", unpaired);
    }

    [Fact]
    public void SanitizeYandexDisplayName_FallsBackToDisplayNameThenDefaultNickname()
    {
        Assert.Equal("Иван Петров", AuthModule.SanitizeYandexDisplayName("", "  Иван   Петров ", "12345"));
        Assert.Equal("Иван Петров", AuthModule.SanitizeYandexDisplayName("  \u200B ", "Иван Петров", "12345"));
        Assert.Equal("Пользователь Яндекс 12345", AuthModule.SanitizeYandexDisplayName("", "  ", "12345"));
        Assert.Equal("Пользователь Яндекс 12345", AuthModule.SanitizeYandexDisplayName(null, null, "12345"));

        var longFallback = AuthModule.SanitizeYandexDisplayName("", new string('Ж', 70), "12345");
        Assert.Equal(64, longFallback.Length);

        var longDefault = AuthModule.SanitizeYandexDisplayName("", null, new string('9', 100));
        Assert.Equal(64, longDefault.Length);
        Assert.StartsWith("Пользователь Яндекс ", longDefault);
    }

    [Fact]
    public void Options_ValidateEndpointsRedirectUrisAndTtlClamping()
    {
        Assert.Equal("https://oauth.yandex.ru", YandexIdOptions.DefaultAuthority);
        Assert.Equal("https://login.yandex.ru/info", YandexIdOptions.DefaultUserInfoUrl);
        Assert.Equal("", new YandexIdOptions().Scope);

        Assert.True(YandexIdOptions.IsValidAuthority("https://oauth.yandex.ru"));
        Assert.True(YandexIdOptions.IsValidAuthority("https://oauth.yandex.ru/"));
        Assert.False(YandexIdOptions.IsValidAuthority("http://oauth.yandex.ru"));
        Assert.False(YandexIdOptions.IsValidAuthority("https://oauth.yandex.ru/authorize"));
        Assert.False(YandexIdOptions.IsValidAuthority("https://oauth.yandex.ru?x=1"));
        Assert.False(YandexIdOptions.IsValidAuthority("https://oauth.yandex.ru#fragment"));
        Assert.False(YandexIdOptions.IsValidAuthority("https://oauth.yandex.ru.evil.example"));

        Assert.True(YandexIdOptions.IsValidUserInfoUrl("https://login.yandex.ru/info"));
        Assert.True(YandexIdOptions.IsValidUserInfoUrl("https://login.yandex.ru/info/"));
        Assert.False(YandexIdOptions.IsValidUserInfoUrl("https://login.yandex.ru/info?format=json"));
        Assert.False(YandexIdOptions.IsValidUserInfoUrl("https://login.yandex.ru/other"));
        Assert.False(YandexIdOptions.IsValidUserInfoUrl("http://login.yandex.ru/info"));

        var production = new TestHostEnvironment("Production");
        var development = new TestHostEnvironment("Development");
        Assert.True(YandexIdOptions.IsValidRedirectUri(TestRedirectUri, production));
        Assert.True(YandexIdOptions.IsValidRedirectUri("http://localhost:5173/api/auth/yandex/callback", development));
        Assert.True(YandexIdOptions.IsValidRedirectUri("http://127.0.0.1/api/auth/yandex/callback", development));
        Assert.False(YandexIdOptions.IsValidRedirectUri("http://localhost:5173/api/auth/yandex/callback", production));
        Assert.False(YandexIdOptions.IsValidRedirectUri("http://evil.example.com/callback", development));

        Assert.Equal(TimeSpan.FromSeconds(60), new YandexIdOptions { CorrelationTtlSeconds = 5 }.CorrelationTtl);
        Assert.Equal(TimeSpan.FromSeconds(300), new YandexIdOptions { CorrelationTtlSeconds = 300 }.CorrelationTtl);
        Assert.Equal(TimeSpan.FromSeconds(900), new YandexIdOptions { CorrelationTtlSeconds = 5000 }.CorrelationTtl);

        var configured = new YandexIdOptions
        {
            Enabled = true,
            ClientId = TestClientId,
            ClientSecret = TestClientSecret,
            RedirectUri = TestRedirectUri,
        };
        Assert.True(configured.IsConfigured(production));
        configured.Authority = "https://evil.example.com";
        Assert.False(configured.IsConfigured(production));
    }

    private static TestServer CreateServer(bool yandexIdEnabled, out FakeHttpMessageHandler handler)
    {
        var fakeHandler = new FakeHttpMessageHandler();
        handler = fakeHandler;
        var host = new HostBuilder()
            .UseEnvironment("Production")
            .ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Persistence:Provider"] = "InMemory",
                    ["YandexId:Enabled"] = yandexIdEnabled ? "true" : "false",
                    ["YandexId:ClientId"] = TestClientId,
                    ["YandexId:ClientSecret"] = TestClientSecret,
                    ["YandexId:RedirectUri"] = TestRedirectUri,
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
                        services.RemoveAll<YandexIdOAuthClient>();
                        services.AddSingleton(sp => new YandexIdOAuthClient(
                            new HttpClient(fakeHandler),
                            sp.GetRequiredService<IOptions<YandexIdOptions>>()));
                    })
                    .Configure(app =>
                    {
                        app.UseRouting();
                        app.UseAuthentication();
                        app.UseAuthorization();
                        app.UseEndpoints(endpoints => endpoints.MapAuthEndpoints());
                    });
            })
            .Start();

        return host.GetTestServer();
    }

    private static void EnqueueToken(FakeHttpMessageHandler handler, string accessToken) =>
        handler.EnqueueJson(JsonSerializer.Serialize(new
        {
            access_token = accessToken,
            token_type = "bearer",
            expires_in = 3600,
        }));

    private static YandexIdOAuthClient CreateClient(FakeHttpMessageHandler handler, string scope = "") =>
        new(new HttpClient(handler), Options.Create(new YandexIdOptions
        {
            Enabled = true,
            ClientId = TestClientId,
            ClientSecret = TestClientSecret,
            RedirectUri = TestRedirectUri,
            Scope = scope,
        }));

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    private static Dictionary<string, string> ParseForm(string body) =>
        body.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Split('=', 2))
            .ToDictionary(x => Uri.UnescapeDataString(x[0].Replace('+', ' ')), x => Uri.UnescapeDataString(x.Length > 1 ? x[1].Replace('+', ' ') : string.Empty));

    private static string ExtractCookie(HttpResponseMessage response, string name)
    {
        var header = response.Headers.GetValues("Set-Cookie").First(x => x.StartsWith(name + "=", StringComparison.Ordinal));
        return header.Split(';')[0];
    }

    private sealed record AuthConfigDto(bool VkIdEnabled, bool YandexIdEnabled, bool VkMiniAppEnabled, bool DevAuthEnabled);
    private sealed record SessionDto(Guid AccountId, string DisplayName, string? Provider);

    private sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "Hogsmeade.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
