using System.Net;
using System.Net.Http.Json;
using Hogsmeade.Server.Modules.Auth;
using Hogsmeade.Server.Persistence.Stores;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Hogsmeade.Tests.Auth;

public sealed class PasswordAuthTests
{
    private const string SeedLogin = "moderator1";
    private const string SeedDisplayName = "Модератор ЮKassa";
    private const string SeedPassword = "S3cret-pass!";

    [Fact]
    public async Task Config_ExposesPasswordAuthEnabled_DefaultTrue_AndFalseWhenDisabled()
    {
        using var defaultServer = CreateTestServer();
        using var defaultClient = defaultServer.CreateClient();

        var defaultConfig = await defaultClient.GetFromJsonAsync<AuthConfigDto>("/api/auth/config");
        Assert.NotNull(defaultConfig);
        Assert.True(defaultConfig.PasswordAuthEnabled);

        using var disabledServer = CreateTestServer(new Dictionary<string, string?>
        {
            ["PasswordAuth:Enabled"] = "false",
        });
        using var disabledClient = disabledServer.CreateClient();

        var disabledConfig = await disabledClient.GetFromJsonAsync<AuthConfigDto>("/api/auth/config");
        Assert.NotNull(disabledConfig);
        Assert.False(disabledConfig.PasswordAuthEnabled);

        using var disabledLogin = await disabledClient.PostAsJsonAsync("/api/auth/password/login", new
        {
            login = SeedLogin,
            password = SeedPassword,
        });
        Assert.Equal(HttpStatusCode.NotFound, disabledLogin.StatusCode);
    }

    [Fact]
    public void PasswordHasher_HashAndVerify_RoundTrip_AndRejectsMalformed()
    {
        var hash = PasswordCredentialHasher.HashPassword(SeedPassword);

        Assert.StartsWith("pbkdf2-sha256$210000$", hash, StringComparison.Ordinal);
        Assert.True(PasswordCredentialHasher.VerifyPassword(SeedPassword, hash));
        Assert.False(PasswordCredentialHasher.VerifyPassword("Wrong-password!", hash));
        Assert.False(PasswordCredentialHasher.VerifyPassword(null, hash));
        Assert.False(PasswordCredentialHasher.VerifyPassword("", hash));

        Assert.False(PasswordCredentialHasher.VerifyPassword(SeedPassword, null));
        Assert.False(PasswordCredentialHasher.VerifyPassword(SeedPassword, ""));
        Assert.False(PasswordCredentialHasher.VerifyPassword(SeedPassword, "   "));
        Assert.False(PasswordCredentialHasher.VerifyPassword(SeedPassword, "not-a-password-hash"));
        Assert.False(PasswordCredentialHasher.VerifyPassword(SeedPassword, "pbkdf2-sha256$210000$short$short"));
        Assert.False(PasswordCredentialHasher.VerifyPassword(SeedPassword, "pbkdf2-sha256$210000$not-base64!$also-not-base64!"));
        Assert.False(PasswordCredentialHasher.VerifyPassword(SeedPassword, "pbkdf2-sha512$210000$AAAAAAAAAAAAAAA=$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA="));
        Assert.False(PasswordCredentialHasher.VerifyPassword(SeedPassword, "pbkdf2-sha256$100$AAAAAAAAAAAAAAA=$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA="));
        Assert.False(PasswordCredentialHasher.VerifyPassword(SeedPassword, "pbkdf2-sha256$2000000$AAAAAAAAAAAAAAA=$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA="));

        var secondHash = PasswordCredentialHasher.HashPassword(SeedPassword);
        Assert.NotEqual(hash, secondHash);
        Assert.True(PasswordCredentialHasher.VerifyPassword(SeedPassword, secondHash));
    }

    [Fact]
    public void LoginNormalizer_TrimsAndLowercasesInvariantly_AndRejectsInvalidLogins()
    {
        Assert.True(PasswordAuthService.TryNormalizeLogin("  Moderator1  ", out var normalized));
        Assert.Equal("moderator1", normalized);

        Assert.True(PasswordAuthService.TryNormalizeLogin("MODERATOR1", out var upperNormalized));
        Assert.Equal("moderator1", upperNormalized);

        Assert.False(PasswordAuthService.TryNormalizeLogin(null, out var nullNormalized));
        Assert.Equal(string.Empty, nullNormalized);
        Assert.False(PasswordAuthService.TryNormalizeLogin("", out _));
        Assert.False(PasswordAuthService.TryNormalizeLogin("   ", out _));
        Assert.False(PasswordAuthService.TryNormalizeLogin("mod erator1", out _));
        Assert.False(PasswordAuthService.TryNormalizeLogin("moderator\u0001", out _));
        Assert.False(PasswordAuthService.TryNormalizeLogin(new string('a', 129), out _));

        Assert.True(PasswordAuthService.TryNormalizeLogin(new string('A', 128), out var maxLength));
        Assert.Equal(128, maxLength.Length);
    }

    [Fact]
    public async Task PasswordLogin_ValidCredentials_IssuesSessionCookie_WithPasswordProvider_AndReusesAccount()
    {
        using var server = CreateTestServer();
        var store = Assert.IsType<InMemoryAccountStore>(server.Services.GetRequiredService<IAccountStore>());
        var seeded = store.SeedPasswordAccount(SeedLogin, SeedDisplayName, PasswordCredentialHasher.HashPassword(SeedPassword));
        using var client = server.CreateClient();

        using var loginResponse = await client.PostAsJsonAsync("/api/auth/password/login", new
        {
            login = "  Moderator1  ",
            password = SeedPassword,
        });

        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
        var cookie = ExtractSessionCookie(loginResponse);
        Assert.DoesNotContain(SeedPassword, cookie, StringComparison.Ordinal);
        Assert.DoesNotContain(SeedPassword, await loginResponse.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var account = await loginResponse.Content.ReadFromJsonAsync<AccountDto>();
        Assert.NotNull(account);
        Assert.Equal(seeded.Id, account.AccountId);
        Assert.Equal(SeedDisplayName, account.DisplayName);

        var session = await GetSessionAsync(client, cookie);
        Assert.Equal(seeded.Id, session.AccountId);
        Assert.Equal(SeedDisplayName, session.DisplayName);
        Assert.Equal(PasswordAuthConstants.ProviderName, session.Provider);
        Assert.False(session.VkMiniApp);

        using var repeatLogin = await client.PostAsJsonAsync("/api/auth/password/login", new
        {
            login = "MODERATOR1",
            password = SeedPassword,
        });
        Assert.Equal(HttpStatusCode.OK, repeatLogin.StatusCode);
        Assert.DoesNotContain(SeedPassword, await repeatLogin.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var repeatAccount = await repeatLogin.Content.ReadFromJsonAsync<AccountDto>();
        Assert.NotNull(repeatAccount);
        Assert.Equal(seeded.Id, repeatAccount.AccountId);
        Assert.Equal(SeedDisplayName, repeatAccount.DisplayName);
    }

    [Fact]
    public async Task PasswordLogin_InvalidCredentials_ReturnsGeneric401_AndDoesNotCreateAccount()
    {
        using var server = CreateTestServer();
        var store = Assert.IsType<InMemoryAccountStore>(server.Services.GetRequiredService<IAccountStore>());
        var seeded = store.SeedPasswordAccount(SeedLogin, SeedDisplayName, PasswordCredentialHasher.HashPassword(SeedPassword));
        var database = server.Services.GetRequiredService<InMemoryEconomyDatabase>();
        using var client = server.CreateClient();

        await AssertInvalidLoginAsync(client, SeedLogin, "Wrong-password!");
        await AssertInvalidLoginAsync(client, "unknown_user", SeedPassword);
        await AssertInvalidLoginAsync(client, "", SeedPassword);
        await AssertInvalidLoginAsync(client, "   ", SeedPassword);
        await AssertInvalidLoginAsync(client, null, SeedPassword);
        await AssertInvalidLoginAsync(client, SeedLogin, "");
        await AssertInvalidLoginAsync(client, SeedLogin, "   ");
        await AssertInvalidLoginAsync(client, SeedLogin, null);

        var storedAccount = Assert.Single(database.Accounts.Values);
        Assert.Equal(seeded.Id, storedAccount.Id);
        Assert.Null(seeded.LastLoginAtUtc);
        Assert.Null(await store.FindPasswordAccountAsync("unknown_user"));
    }

    [Fact]
    public async Task PasswordLogin_Success_UpdatesLastLogin_AndKeepsDisplayName()
    {
        using var server = CreateTestServer();
        var store = Assert.IsType<InMemoryAccountStore>(server.Services.GetRequiredService<IAccountStore>());
        var seeded = store.SeedPasswordAccount(SeedLogin, SeedDisplayName, PasswordCredentialHasher.HashPassword(SeedPassword));
        Assert.Null(seeded.LastLoginAtUtc);

        using var client = server.CreateClient();
        var beforeLogin = DateTimeOffset.UtcNow.AddSeconds(-1);
        using var loginResponse = await client.PostAsJsonAsync("/api/auth/password/login", new
        {
            login = SeedLogin,
            password = SeedPassword,
        });
        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);

        var record = await store.FindPasswordAccountAsync(SeedLogin);
        Assert.NotNull(record);
        Assert.Equal(seeded.Id, record.Account.Id);
        Assert.Equal(SeedDisplayName, record.Account.DisplayName);
        Assert.NotNull(record.Account.LastLoginAtUtc);
        Assert.InRange(record.Account.LastLoginAtUtc.Value, beforeLogin, DateTimeOffset.UtcNow);
    }

    private static TestServer CreateTestServer(Dictionary<string, string?>? settings = null)
    {
        var host = new HostBuilder()
            .UseEnvironment("Production")
            .ConfigureAppConfiguration((_, config) =>
            {
                var values = new Dictionary<string, string?>
                {
                    ["Persistence:Provider"] = "InMemory",
                };
                if (settings is not null)
                {
                    foreach (var (key, value) in settings)
                    {
                        values[key] = value;
                    }
                }

                config.AddInMemoryCollection(values);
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
                        app.UseEndpoints(endpoints => endpoints.MapAuthEndpoints());
                    });
            })
            .Start();

        return host.GetTestServer();
    }

    private static async Task AssertInvalidLoginAsync(HttpClient client, string? login, string? password)
    {
        using var response = await client.PostAsJsonAsync("/api/auth/password/login", new { login, password });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<ErrorDto>();
        Assert.NotNull(body);
        Assert.Equal(PasswordAuthConstants.InvalidCredentialsError, body.Error);
        Assert.Equal(PasswordAuthConstants.InvalidCredentialsMessage, body.Message);
        Assert.False(HasSessionCookie(response));
    }

    private static async Task<SessionDto> GetSessionAsync(HttpClient client, string cookie)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/session");
        request.Headers.TryAddWithoutValidation("Cookie", cookie);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var session = await response.Content.ReadFromJsonAsync<SessionDto>();
        Assert.NotNull(session);
        return session;
    }

    private static string ExtractSessionCookie(HttpResponseMessage response)
    {
        var header = response.Headers.GetValues("Set-Cookie")
            .First(x => x.StartsWith(AuthModule.SessionCookieName + "=", StringComparison.Ordinal));
        Assert.Contains("httponly", header, StringComparison.OrdinalIgnoreCase);
        return header.Split(';')[0];
    }

    private static bool HasSessionCookie(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var cookies)
        && cookies.Any(x => x.StartsWith(AuthModule.SessionCookieName + "=", StringComparison.Ordinal));

    private sealed record AuthConfigDto(bool PasswordAuthEnabled);
    private sealed record AccountDto(Guid AccountId, string DisplayName);
    private sealed record SessionDto(Guid AccountId, string DisplayName, string? Provider, bool VkMiniApp);
    private sealed record ErrorDto(string Error, string Message);
}
