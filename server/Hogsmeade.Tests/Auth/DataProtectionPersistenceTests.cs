using System.Net;
using System.Net.Http.Json;
using Hogsmeade.Server.Modules.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Hogsmeade.Tests.Auth;

public sealed class DataProtectionPersistenceTests
{
    [Fact]
    public async Task DataProtection_WithKeysPath_PreservesSessionCookieAcrossServerRestart()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "hogsmeade-dp-tests");
        var root = Path.Combine(tempRoot, Guid.NewGuid().ToString("N"));
        var keysPath = Path.Combine(root, "keys");
        var settings = new Dictionary<string, string?>
        {
            ["DevAuth:Enabled"] = "true",
            ["DataProtection:KeysPath"] = keysPath,
        };

        TestServer? server1 = null;
        HttpClient? client1 = null;
        TestServer? server2 = null;
        HttpClient? client2 = null;

        try
        {
            server1 = CreateTestServer("Development", settings);
            client1 = server1.CreateClient();

            using var loginResponse = await client1.PostAsJsonAsync("/api/auth/dev-login", new
            {
                displayName = "PersistUser",
            });
            Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);

            var cookie = ExtractSessionCookie(loginResponse);
            var account = await loginResponse.Content.ReadFromJsonAsync<AccountDto>();
            Assert.NotNull(account);

            var initialSession = await GetSessionAsync(client1, cookie);
            Assert.Equal(account.AccountId, initialSession.AccountId);
            Assert.Equal("PersistUser", initialSession.DisplayName);
            Assert.Equal("dev", initialSession.Provider);
            Assert.False(initialSession.VkMiniApp);

            client1.Dispose();
            client1 = null;
            server1.Dispose();
            server1 = null;

            Assert.True(Directory.Exists(keysPath));
            Assert.NotEmpty(Directory.GetFiles(keysPath));

            server2 = CreateTestServer("Development", settings);
            client2 = server2.CreateClient();

            var restartedSession = await GetSessionAsync(client2, cookie);
            Assert.Equal(account.AccountId, restartedSession.AccountId);
            Assert.Equal("PersistUser", restartedSession.DisplayName);
            Assert.Equal("dev", restartedSession.Provider);
            Assert.False(restartedSession.VkMiniApp);
        }
        finally
        {
            client2?.Dispose();
            server2?.Dispose();
            client1?.Dispose();
            server1?.Dispose();

            try
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }

                if (Directory.Exists(tempRoot) && !Directory.EnumerateFileSystemEntries(tempRoot).Any())
                {
                    Directory.Delete(tempRoot);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best-effort cleanup of temporary key ring files.
            }
        }
    }

    private static TestServer CreateTestServer(string environment, Dictionary<string, string?> settings)
    {
        var host = new HostBuilder()
            .UseEnvironment(environment)
            .ConfigureAppConfiguration((_, config) =>
            {
                var values = new Dictionary<string, string?>
                {
                    ["Persistence:Provider"] = "InMemory",
                };
                foreach (var (key, value) in settings)
                {
                    values[key] = value;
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

    private sealed record AccountDto(Guid AccountId, string DisplayName);
    private sealed record SessionDto(Guid AccountId, string DisplayName, string? Provider, bool VkMiniApp);
}
