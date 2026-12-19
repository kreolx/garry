using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Hogsmeade.Server.Modules.Realtime;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hogsmeade.Tests.Integration;

public sealed class BotHostPresenceEndpointTests
{
    private const string ControlKey = "test-bot-host-control-key";
    private const string PresencePath = "/internal/bot-host/presence";

    [Fact]
    public async Task Presence_WhenControlKeyNotConfigured_ReturnsNotFound()
    {
        using var factory = CreateFactory(controlKey: null);
        using var client = factory.CreateClient();

        using var response = await SendPresenceAsync(client, """{ "botPlayerIds": [] }""", ControlKey);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Presence_WhenKeyMissing_ReturnsUnauthorized()
    {
        using var factory = CreateFactory(ControlKey);
        using var client = factory.CreateClient();

        using var response = await SendPresenceAsync(client, """{ "botPlayerIds": [] }""", authorization: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Presence_WhenKeyWrong_ReturnsUnauthorized()
    {
        using var factory = CreateFactory(ControlKey);
        using var client = factory.CreateClient();

        using var response = await SendPresenceAsync(client, """{ "botPlayerIds": [] }""", "wrong-key");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Presence_WhenKeyCorrect_ReturnsExactEmptyCounts()
    {
        using var factory = CreateFactory(ControlKey);
        using var client = factory.CreateClient();

        using var response = await SendPresenceAsync(client, """{ "botPlayerIds": [] }""", ControlKey);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var properties = body.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt32());
        Assert.Equal(3, properties.Count);
        Assert.Equal(0, properties["activePlayers"]);
        Assert.Equal(0, properties["syntheticPlayers"]);
        Assert.Equal(0, properties["humanPlayers"]);
    }

    [Fact]
    public async Task Presence_WithActivePlayers_CountsBotsBySuppliedIds()
    {
        using var factory = CreateFactory(ControlKey, simulationEnabled: false);
        var simulation = factory.Services.GetRequiredService<SimulationBackgroundService>();
        simulation.RegisterPlayer(CreatePlayer("11111111-1111-1111-1111-111111111111"));
        simulation.RegisterPlayer(CreatePlayer("22222222-2222-2222-2222-222222222222"));
        using var client = factory.CreateClient();

        using var response = await SendPresenceAsync(
            client,
            """{ "botPlayerIds": ["11111111-1111-1111-1111-111111111111", "11111111-1111-1111-1111-111111111111", "offline-bot"] }""",
            ControlKey);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(2, body.RootElement.GetProperty("activePlayers").GetInt32());
        Assert.Equal(1, body.RootElement.GetProperty("syntheticPlayers").GetInt32());
        Assert.Equal(1, body.RootElement.GetProperty("humanPlayers").GetInt32());
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{ "botPlayerIds": "not-an-array" }""")]
    [InlineData("""{ "botPlayerIds": [123] }""")]
    [InlineData("""{ "botPlayerIds": [""] }""")]
    public async Task Presence_WithMalformedRequest_ReturnsBadRequest(string payload)
    {
        using var factory = CreateFactory(ControlKey);
        using var client = factory.CreateClient();

        using var response = await SendPresenceAsync(client, payload, ControlKey);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Presence_WithTooManyIds_ReturnsBadRequest()
    {
        using var factory = CreateFactory(ControlKey);
        using var client = factory.CreateClient();
        var ids = Enumerable.Range(0, BotHostPresenceCounter.MaxBotPlayerIds + 1)
            .Select(i => $"\"bot-{i}\"");
        var payload = $$"""{ "botPlayerIds": [{{string.Join(",", ids)}}] }""";

        using var response = await SendPresenceAsync(client, payload, ControlKey);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Presence_WithOversizedId_ReturnsBadRequest()
    {
        using var factory = CreateFactory(ControlKey);
        using var client = factory.CreateClient();
        var oversized = new string('a', BotHostPresenceCounter.MaxPlayerIdLength + 1);
        var payload = $$"""{ "botPlayerIds": ["{{oversized}}"] }""";

        using var response = await SendPresenceAsync(client, payload, ControlKey);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static PlayerRuntimeState CreatePlayer(string playerId) => new()
    {
        PlayerId = playerId,
        AccountId = Guid.Parse(playerId),
        DisplayName = $"Player {playerId}",
    };

    private static WebApplicationFactory<Program> CreateFactory(string? controlKey, bool simulationEnabled = true)
    {
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                var settings = new Dictionary<string, string?>
                {
                    ["Persistence:Provider"] = "InMemory",
                    ["DevAuth:Enabled"] = "true",
                    ["Realtime:SimulationEnabled"] = simulationEnabled ? "true" : "false",
                };
                if (controlKey is not null)
                {
                    settings[$"{BotHostPresenceOptions.SectionName}:ControlKey"] = controlKey;
                }

                config.AddInMemoryCollection(settings);
            });
        });
    }

    private static async Task<HttpResponseMessage> SendPresenceAsync(
        HttpClient client,
        string payload,
        string? authorization)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, PresencePath)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        if (authorization is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", authorization);
        }

        return await client.SendAsync(request);
    }
}
