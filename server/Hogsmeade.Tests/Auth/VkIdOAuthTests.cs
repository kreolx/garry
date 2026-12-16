using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hogsmeade.Server.Modules.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Tests.Auth;

public sealed class VkIdOAuthTests
{
    private const string TestClientId = "7915193";
    private const string TestServiceToken = "fake_service_token_for_tests_only";
    private const string TestRedirectUri = "https://game.example.com/api/auth/vk/callback";

    [Fact]
    public async Task ExchangeCodeAndGetUserInfo_SendsPkceAndServiceToken_ParsesProfile()
    {
        var handler = new FakeHttpMessageHandler();
        handler.EnqueueJson("""{"access_token":"fake-access","refresh_token":"fake-refresh","id_token":"fake-jwt","user_id":494075,"state":"state-123","scope":"vkid.personal_info"}""");
        handler.EnqueueJson("""{"user":{"user_id":"494075","first_name":"Harry","last_name":"Potter"}}""");

        var client = CreateClient(handler);
        var authorizeUri = client.BuildAuthorizationUri("state-123", "challenge-abc");
        Assert.Equal("https://id.vk.ru/authorize", authorizeUri.GetLeftPart(UriPartial.Path));
        Assert.Contains("code_challenge_method=S256", authorizeUri.Query);
        Assert.Contains("response_type=code", authorizeUri.Query);

        var token = await client.ExchangeCodeAsync("auth-code", "verifier-123", "device-1", "state-123", CancellationToken.None);
        var profile = await client.GetUserInfoAsync(token.AccessToken, CancellationToken.None);

        Assert.Equal(494075L, token.UserId);
        Assert.Equal(494075L, profile.UserId);
        Assert.Equal("Harry Potter", profile.DisplayName);
        Assert.Equal(2, handler.Requests.Count);

        var tokenRequest = handler.Requests[0];
        Assert.Equal("https://id.vk.ru/oauth2/auth", tokenRequest.Uri!.ToString());
        Assert.Equal("application/x-www-form-urlencoded", tokenRequest.ContentType);
        var tokenForm = ParseForm(tokenRequest.Body!);
        Assert.Equal("authorization_code", tokenForm["grant_type"]);
        Assert.Equal("auth-code", tokenForm["code"]);
        Assert.Equal("verifier-123", tokenForm["code_verifier"]);
        Assert.Equal(TestServiceToken, tokenForm["service_token"]);
        Assert.Equal(TestClientId, tokenForm["client_id"]);
        Assert.Equal("device-1", tokenForm["device_id"]);
        Assert.Equal(TestRedirectUri, tokenForm["redirect_uri"]);
        Assert.DoesNotContain("service_token", tokenRequest.Uri.Query);

        var userInfoRequest = handler.Requests[1];
        Assert.Equal("https://id.vk.ru/oauth2/user_info", userInfoRequest.Uri!.ToString());
        Assert.DoesNotContain("fake-access", userInfoRequest.Uri.Query);
        var userInfoForm = ParseForm(userInfoRequest.Body!);
        Assert.Equal("fake-access", userInfoForm["access_token"]);
        Assert.Equal(TestClientId, userInfoForm["client_id"]);
    }

    [Fact]
    public async Task ExchangeCode_StateMismatch_ThrowsWithoutReturningTokens()
    {
        var handler = new FakeHttpMessageHandler();
        handler.EnqueueJson("""{"access_token":"fake-access","user_id":494075,"state":"attacker-state"}""");
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<VkIdOAuthException>(() =>
            client.ExchangeCodeAsync("auth-code", "verifier-123", "device-1", "expected-state", CancellationToken.None));

        Assert.Equal("invalid_state", ex.SafeCode);
    }

    [Fact]
    public async Task ExchangeCode_VkError_DoesNotLeakResponseBody()
    {
        var handler = new FakeHttpMessageHandler();
        handler.EnqueueJson("""{"error":"invalid_grant","error_description":"Code is expired","access_token":"should_not_leak"}""", HttpStatusCode.BadRequest);
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<VkIdOAuthException>(() =>
            client.ExchangeCodeAsync("bad-code", "verifier-123", "device-1", "state", CancellationToken.None));

        Assert.Equal("vk_error", ex.SafeCode);
        Assert.Equal("invalid_grant:http_400", ex.DiagnosticCode);
        Assert.DoesNotContain("should_not_leak", ex.Message);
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

        var ex = await Assert.ThrowsAsync<VkIdOAuthException>(() =>
            client.ExchangeCodeAsync("bad-code", "verifier-123", "device-1", "state", CancellationToken.None));

        Assert.Equal("invalid_response", ex.SafeCode);
        Assert.Equal("non_json:http_502", ex.DiagnosticCode);
        Assert.DoesNotContain("secret-body", ex.Message);
        Assert.DoesNotContain("secret-body", ex.DiagnosticCode);
    }

    [Fact]
    public async Task Rfc7636_AppendixB_PkceVector_Matches()
    {
        const string verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
        var challenge = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", challenge);
    }

    [Fact]
    public async Task DisabledByDefault_ConfigAndLoginAreUnavailable()
    {
        using var server = CreateServer(vkIdEnabled: false, out _);
        using var client = server.CreateClient();

        var config = await client.GetFromJsonAsync<AuthConfigDto>("/api/auth/config");
        Assert.NotNull(config);
        Assert.False(config.VkIdEnabled);
        Assert.False(config.VkMiniAppEnabled);

        var login = await client.GetAsync("/api/auth/vk/login");
        Assert.Equal(HttpStatusCode.NotFound, login.StatusCode);
    }

    [Fact]
    public async Task FullLoginFlow_MapsStableAccount_SetsSession_AndRejectsReplayAndBadState()
    {
        using var server = CreateServer(vkIdEnabled: true, out var handler);
        EnqueueMatchingToken(handler, "fake-access-1", 494075);
        handler.EnqueueJson("""{"user":{"user_id":"494075","first_name":"Harry","last_name":"Potter"}}""");
        EnqueueMatchingToken(handler, "fake-access-2", 494075);
        handler.EnqueueJson("""{"user":{"user_id":"494075","first_name":"Harry","last_name":"Potter"}}""");

        using var client = server.CreateClient();

        var loginResponse = await client.GetAsync("/api/auth/vk/login?returnTo=/world");
        Assert.Equal(HttpStatusCode.Redirect, loginResponse.StatusCode);
        var authorizeUri = loginResponse.Headers.Location!;
        Assert.Equal("https://id.vk.ru", authorizeUri.GetLeftPart(UriPartial.Authority));
        var authorizeParams = ParseForm(authorizeUri.Query.TrimStart('?'));
        Assert.Equal("S256", authorizeParams["code_challenge_method"]);
        Assert.True(authorizeParams["state"].Length >= 32);
        Assert.Equal(43, authorizeParams["code_challenge"].Length);

        var correlationCookie = ExtractCookie(loginResponse, "hogsmeade_vk_correlation");
        Assert.Contains("httponly", loginResponse.Headers.GetValues("Set-Cookie").First(x => x.StartsWith("hogsmeade_vk_correlation=", StringComparison.Ordinal)), StringComparison.OrdinalIgnoreCase);

        var callbackUrl = $"/api/auth/vk/callback?code=fake-code&state={Uri.EscapeDataString(authorizeParams["state"])}&device_id=device-42";
        using var callbackRequest = new HttpRequestMessage(HttpMethod.Get, callbackUrl);
        callbackRequest.Headers.Add("Cookie", correlationCookie);
        var callbackResponse = await client.SendAsync(callbackRequest);

        Assert.Equal(HttpStatusCode.Redirect, callbackResponse.StatusCode);
        Assert.Equal("/world", callbackResponse.Headers.Location!.ToString());
        var sessionCookie = ExtractCookie(callbackResponse, "hogsmeade_session");

        using var sessionRequest = new HttpRequestMessage(HttpMethod.Get, "/api/auth/session");
        sessionRequest.Headers.Add("Cookie", sessionCookie);
        var sessionResponse = await client.SendAsync(sessionRequest);
        var session = await sessionResponse.Content.ReadFromJsonAsync<SessionDto>();
        Assert.Equal("Harry Potter", session!.DisplayName);
        Assert.Equal("vkid", session.Provider);

        using var replayRequest = new HttpRequestMessage(HttpMethod.Get, callbackUrl);
        replayRequest.Headers.Add("Cookie", correlationCookie);
        var replayResponse = await client.SendAsync(replayRequest);
        Assert.Equal("/?authError=vk_state", replayResponse.Headers.Location!.ToString());
        Assert.Equal(2, handler.Requests.Count);

        var secondLogin = await client.GetAsync("/api/auth/vk/login?returnTo=https://evil.example.com/steal");
        var secondParams = ParseForm(secondLogin.Headers.Location!.Query.TrimStart('?'));
        var secondCorrelation = ExtractCookie(secondLogin, "hogsmeade_vk_correlation");
        using var secondCallback = new HttpRequestMessage(HttpMethod.Get, $"/api/auth/vk/callback?code=fake-code-2&state={Uri.EscapeDataString(secondParams["state"])}&device_id=device-43");
        secondCallback.Headers.Add("Cookie", secondCorrelation);
        var secondResponse = await client.SendAsync(secondCallback);
        Assert.Equal("/", secondResponse.Headers.Location!.ToString());

        using var secondSessionRequest = new HttpRequestMessage(HttpMethod.Get, "/api/auth/session");
        secondSessionRequest.Headers.Add("Cookie", ExtractCookie(secondResponse, "hogsmeade_session"));
        var secondSession = await (await client.SendAsync(secondSessionRequest)).Content.ReadFromJsonAsync<SessionDto>();
        Assert.Equal(session.AccountId, secondSession!.AccountId);

        var badStateLogin = await client.GetAsync("/api/auth/vk/login");
        var badStateCorrelation = ExtractCookie(badStateLogin, "hogsmeade_vk_correlation");
        using var badStateCallback = new HttpRequestMessage(HttpMethod.Get, "/api/auth/vk/callback?code=x&state=wrong-state&device_id=d");
        badStateCallback.Headers.Add("Cookie", badStateCorrelation);
        var badStateResponse = await client.SendAsync(badStateCallback);
        Assert.Equal("/?authError=vk_state", badStateResponse.Headers.Location!.ToString());
        Assert.Equal(4, handler.Requests.Count);
    }

    [Fact]
    public async Task PayloadCallbackFormat_IsAccepted()
    {
        using var server = CreateServer(vkIdEnabled: true, out var handler);
        EnqueueMatchingToken(handler, "fake-access", 494075);
        handler.EnqueueJson("""{"user":{"user_id":"494075","first_name":"Hermione","last_name":"Granger"}}""");

        using var client = server.CreateClient();
        var login = await client.GetAsync("/api/auth/vk/login");
        var state = ParseForm(login.Headers.Location!.Query.TrimStart('?'))["state"];
        var correlation = ExtractCookie(login, "hogsmeade_vk_correlation");

        var payload = JsonSerializer.Serialize(new { code = "c1", state, type = "code_v2", device_id = "dev-1" });
        using var callback = new HttpRequestMessage(HttpMethod.Get, $"/api/auth/vk/callback?payload={Uri.EscapeDataString(payload)}");
        callback.Headers.Add("Cookie", correlation);
        var response = await client.SendAsync(callback);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/", response.Headers.Location!.ToString());
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), x => x.StartsWith("hogsmeade_session=", StringComparison.Ordinal));
    }

    private static TestServer CreateServer(bool vkIdEnabled, out FakeHttpMessageHandler handler)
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
                    ["VkId:Enabled"] = vkIdEnabled ? "true" : "false",
                    ["VkId:ClientId"] = TestClientId,
                    ["VkId:ServiceToken"] = TestServiceToken,
                    ["VkId:RedirectUri"] = TestRedirectUri,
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
                        services.RemoveAll<VkIdOAuthClient>();
                        services.AddSingleton(sp => new VkIdOAuthClient(
                            new HttpClient(fakeHandler),
                            sp.GetRequiredService<IOptions<VkIdOptions>>()));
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

    private static void EnqueueMatchingToken(FakeHttpMessageHandler handler, string accessToken, long userId) =>
        handler.Enqueue((_, body) =>
        {
            var form = ParseForm(body!);
            var json = JsonSerializer.Serialize(new
            {
                access_token = accessToken,
                user_id = userId,
                state = form["state"],
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        });

    private static VkIdOAuthClient CreateClient(FakeHttpMessageHandler handler) =>
        new(new HttpClient(handler), Options.Create(new VkIdOptions
        {
            Enabled = true,
            ClientId = TestClientId,
            ServiceToken = TestServiceToken,
            RedirectUri = TestRedirectUri,
        }));

    private static Dictionary<string, string> ParseForm(string body) =>
        body.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(x => x.Split('=', 2))
            .ToDictionary(x => Uri.UnescapeDataString(x[0].Replace('+', ' ')), x => Uri.UnescapeDataString(x.Length > 1 ? x[1].Replace('+', ' ') : string.Empty));

    private static string ExtractCookie(HttpResponseMessage response, string name)
    {
        var header = response.Headers.GetValues("Set-Cookie").First(x => x.StartsWith(name + "=", StringComparison.Ordinal));
        return header.Split(';')[0];
    }

    private sealed record AuthConfigDto(bool VkIdEnabled, bool VkMiniAppEnabled, bool DevAuthEnabled);
    private sealed record SessionDto(Guid AccountId, string DisplayName, string? Provider);
}
