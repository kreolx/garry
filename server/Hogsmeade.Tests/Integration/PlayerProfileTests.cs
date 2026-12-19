using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hogsmeade.Server.Modules.Realtime;
using Hogsmeade.Tests.Realtime;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Hogsmeade.Tests.Integration;

public sealed class PlayerProfileTests
{
    [Fact]
    public async Task FirstLoginProfile_GrantsHouseLoadoutAndLocksFaculty()
    {
        using var server = new RealtimeServerFixture();
        var (cookie, _, _) = await server.LoginAsync("InitialName");
        var initial = await SendAsync(server, cookie, HttpMethod.Get, "/api/account/profile/");
        Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
        using (var json = JsonDocument.Parse(await initial.Content.ReadAsStringAsync()))
        {
            Assert.False(json.RootElement.GetProperty("profileCompleted").GetBoolean());
        }

        var saved = await SendAsync(server, cookie, HttpMethod.Put, "/api/account/profile/", new
        {
            displayName = "SlytherinHero",
            gender = "male",
            faculty = "slytherin",
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        using (var json = JsonDocument.Parse(await saved.Content.ReadAsStringAsync()))
        {
            var profile = json.RootElement.GetProperty("profile");
            Assert.Equal("SlytherinHero", profile.GetProperty("displayName").GetString());
            Assert.Equal("male", profile.GetProperty("gender").GetString());
            Assert.Equal("slytherin", profile.GetProperty("faculty").GetString());
            Assert.Equal("emerald", profile.GetProperty("robeColor").GetString());
            Assert.True(profile.GetProperty("profileCompleted").GetBoolean());
        }

        var updatedCookie = CookieFrom(saved) ?? cookie;
        var inventory = await SendAsync(server, updatedCookie, HttpMethod.Get, "/api/economy/inventory");
        using (var json = JsonDocument.Parse(await inventory.Content.ReadAsStringAsync()))
        {
            var itemIds = json.RootElement.EnumerateArray().Select(item => item.GetProperty("itemId").GetString()).ToHashSet();
            Assert.Contains("robe_emerald", itemIds);
            Assert.Contains("hat_forest", itemIds);
        }

        var session = await SendAsync(server, updatedCookie, HttpMethod.Get, "/api/auth/session");
        using (var json = JsonDocument.Parse(await session.Content.ReadAsStringAsync()))
        {
            Assert.Equal("SlytherinHero", json.RootElement.GetProperty("displayName").GetString());
        }

        var conflict = await SendAsync(server, updatedCookie, HttpMethod.Put, "/api/account/profile/", new
        {
            displayName = "SlytherinHero",
            gender = "male",
            faculty = "gryffindor",
        });
        var conflictBody = await conflict.Content.ReadAsStringAsync();
        Assert.True(conflict.StatusCode == HttpStatusCode.Conflict, conflictBody);
        var (_, _, persistedName) = await server.LoginAsync("InitialName");
        Assert.Equal("SlytherinHero", persistedName);

        await using var ws = await server.ConnectAsync(updatedCookie);
        await ws.HelloAsync();
        await ws.JoinAsync();
        Assert.NotNull(ws.Magic);
        Assert.Contains(ws.Magic.Spells, spell => spell.SpellId == "sectumsempra" && spell.Learned);
        Assert.Contains(ws.Magic.Spells, spell => spell.SpellId == "serpens_ward" && spell.Learned);
        Assert.Contains(ws.Magic.Spells, spell => spell.SpellId == "vulnera_sanentur" && spell.Learned);
        var simulation = server.Factory.Services.GetRequiredService<SimulationBackgroundService>();
        Assert.Equal("male", simulation.GetPlayer(ws.PlayerId)!.Appearance.ModelId);
    }

    private static async Task<HttpResponseMessage> SendAsync(
        RealtimeServerFixture server,
        string cookie,
        HttpMethod method,
        string path,
        object? body = null)
    {
        var client = server.Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Cookie", cookie);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await client.SendAsync(request);
    }

    private static string? CookieFrom(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var cookies)
            ? cookies.FirstOrDefault(value => value.StartsWith("hogsmeade_session=", StringComparison.Ordinal))?.Split(';')[0]
            : null;
}
