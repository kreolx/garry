using System.Net;
using System.Net.WebSockets;
using Hogsmeade.Contracts;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Tests.Realtime;

namespace Hogsmeade.Tests.Integration;

public sealed class RealtimeTransportTests
{
    [Fact]
    public async Task Upgrade_RequiresCookieAuth_AndRejectsSessionTokenInUrl()
    {
        using var server = new RealtimeServerFixture();
        var (cookie, _, _) = await server.LoginAsync("AuthWizard");

        var unauthorized = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            var unauthenticated = new WsTestClient(server.Factory, cookie: string.Empty);
            await unauthenticated.ConnectAsync();
        });
        Assert.Contains("401", unauthorized.Message);

        var badRequest = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            var tokenInUrl = new WsTestClient(server.Factory, cookie, "/ws?session_token=secret");
            await tokenInUrl.ConnectAsync();
        });
        Assert.Contains("400", badRequest.Message);
    }

    [Fact]
    public async Task Handshake_RejectsNonHelloFirst_WrongVersion_TokenInHello_AndServerOnlyType()
    {
        using var server = new RealtimeServerFixture();
        var (cookie, _, _) = await server.LoginAsync("ProtoWizard");

        await using (var client = await server.ConnectAsync(cookie))
        {
            await client.SendAsync(MessageType.JoinWorld, new JoinWorld());
            var error = await client.WaitForAsync(MessageType.Error, Error.Parser);
            Assert.Equal(ErrorCode.Unauthenticated, error.Code);
            Assert.True(error.Fatal);
        }

        await using (var client = await server.ConnectAsync(cookie))
        {
            await client.SendAsync(MessageType.ClientHello, new ClientHello { ProtocolVersion = 99 });
            var error = await client.WaitForAsync(MessageType.Error, Error.Parser);
            Assert.Equal(ErrorCode.ProtocolVersionMismatch, error.Code);
            Assert.Equal(ProtocolConstants.CurrentProtocolVersion, error.MinProtocolVersion);
            Assert.Equal(ProtocolConstants.CurrentProtocolVersion, error.MaxProtocolVersion);
        }

        await using (var client = await server.ConnectAsync(cookie))
        {
            await client.SendAsync(MessageType.ClientHello, new ClientHello
            {
                ProtocolVersion = ProtocolConstants.CurrentProtocolVersion,
                SessionToken = "forbidden-token",
            });
            var error = await client.WaitForAsync(MessageType.Error, Error.Parser);
            Assert.Equal(ErrorCode.InvalidPayload, error.Code);
        }

        await using (var client = await server.ConnectAsync(cookie))
        {
            await client.HelloAsync();
            await client.SendAsync(MessageType.Welcome, new Welcome());
            var error = await client.WaitForAsync(MessageType.Error, Error.Parser);
            Assert.Equal(ErrorCode.InvalidPayload, error.Code);
            Assert.Contains("not accepted from clients", error.Message);
        }
    }

    [Fact]
    public async Task Envelope_RejectsMalformedPayload_AndOversizedFrame()
    {
        using var server = new RealtimeServerFixture();
        var (cookie, _, _) = await server.LoginAsync("SizeWizard");

        await using (var client = await server.ConnectAsync(cookie))
        {
            await client.SendRawAsync(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF });
            var error = await client.WaitForAsync(MessageType.Error, Error.Parser);
            Assert.Equal(ErrorCode.InvalidPayload, error.Code);
        }

        await using (var client = await server.ConnectAsync(cookie))
        {
            await client.SendRawAsync(new byte[17 * 1024]);
            var error = await client.WaitForAsync(MessageType.Error, Error.Parser);
            Assert.Equal(ErrorCode.PayloadTooLarge, error.Code);
            Assert.True(error.Fatal);
        }
    }

    [Fact]
    public async Task Heartbeat_PingPong_Works_AndIdleConnectionTimesOut()
    {
        using (var server = new RealtimeServerFixture())
        {
            var (cookie, _, _) = await server.LoginAsync("PingWizard");
            await using var client = await server.ConnectAsync(cookie);
            await client.HelloAsync();
            await client.SendAsync(MessageType.Ping, new Ping { Nonce = 777 });
            var pong = await client.WaitForAsync(MessageType.Pong, Pong.Parser);
            Assert.Equal(777UL, pong.Nonce);
            Assert.True(pong.ServerTimeUnixMs > 0);
        }

        using (var server = new RealtimeServerFixture(new Dictionary<string, string?>
        {
            ["Realtime:HeartbeatIntervalSeconds"] = "1",
            ["Realtime:HeartbeatTimeoutSeconds"] = "2",
        }))
        {
            var (cookie, _, _) = await server.LoginAsync("IdleWizard");
            await using var client = await server.ConnectAsync(cookie);
            await client.HelloAsync();
            await client.JoinAsync();

            var closed = false;
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(6);
            while (DateTime.UtcNow < deadline)
            {
                var envelope = await client.ReceiveAsync(TimeSpan.FromSeconds(1));
                if (envelope is null || client.Socket.State is WebSocketState.Closed or WebSocketState.Aborted)
                {
                    closed = true;
                    break;
                }
            }

            Assert.True(closed, "Server should close an idle connection after heartbeat timeout.");
        }
    }

    [Fact]
    public async Task RateLimit_Flood_ReturnsRateLimitedError()
    {
        using var server = new RealtimeServerFixture();
        var (cookie, _, _) = await server.LoginAsync("FloodWizard");
        await using var client = await server.ConnectAsync(cookie);
        await client.HelloAsync();

        for (var i = 0; i < 220; i++)
        {
            await client.SendAsync(MessageType.Ping, new Ping { Nonce = (ulong)i });
        }

        var rateLimited = await client.WaitForAsync(MessageType.Error, Error.Parser, e => e.Code == ErrorCode.RateLimited);
        Assert.False(rateLimited.Fatal);
        Assert.Equal(WebSocketState.Open, client.Socket.State);

        // Message rate limiting is non-fatal: once the token buckets refill, the same
        // connection must still accept and answer commands.
        await Task.Delay(TimeSpan.FromSeconds(1.2));
        await client.SendAsync(MessageType.Ping, new Ping { Nonce = 99999 });
        var pong = await client.WaitForAsync(MessageType.Pong, Pong.Parser, p => p.Nonce == 99999);
        Assert.Equal(99999UL, pong.Nonce);
    }

    [Fact]
    public async Task PrometheusMetrics_AndCorrelationId_AreExposed()
    {
        using var server = new RealtimeServerFixture();
        var client = await server.ConnectAndJoinAsync("MetricsWizard");
        await using var _ = client;
        await server.GrantAsync((await server.LoginAsync("MetricsWizard2")).Cookie, 10);

        using var http = server.Factory.CreateClient();
        using var healthRequest = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        healthRequest.Headers.Add("X-Correlation-Id", "corr-test-123");
        var health = await http.SendAsync(healthRequest);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Equal("corr-test-123", Assert.Single(health.Headers.GetValues("X-Correlation-Id")));

        await Task.Delay(150);
        var metricsText = await http.GetStringAsync("/metrics");
        Assert.Contains("hogsmeade_players_joined_total", metricsText);
        Assert.Contains("hogsmeade_messages_received_total", metricsText);
        Assert.Contains("hogsmeade_messages_sent_total", metricsText);
        Assert.Contains("hogsmeade_simulation_tick_duration_milliseconds", metricsText);
    }

    [Fact]
    public async Task RapidSequentialReconnects_WithSameAccount_AllReceiveWelcome()
    {
        using var server = new RealtimeServerFixture();
        var (cookie, _, _) = await server.LoginAsync("RapidReconnectWizard");

        const int iterations = 30;
        for (var i = 0; i < iterations; i++)
        {
            await using var client = await server.ConnectAsync(cookie);
            var welcome = await client.HelloAsync();
            Assert.Equal(client.PlayerId, welcome.PlayerId);
        }

        Assert.DoesNotContain(server.ServerLogs, log => log.Contains("ObjectDisposedException", StringComparison.Ordinal));
        Assert.DoesNotContain(server.ServerLogs, log => log.Contains("Unhandled WebSocket error", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ResyncRequest_ReturnsFullSnapshot()
    {
        using var server = new RealtimeServerFixture();
        var client = await server.ConnectAndJoinAsync("ResyncWizard");
        await using var _ = client;

        await client.WaitForAsync(MessageType.Snapshot, Snapshot.Parser, s => !s.IsFull);
        await client.SendAsync(MessageType.ResyncRequest, new ResyncRequest
        {
            LastKnownServerTick = 0,
            Reason = "test-resync",
        });
        var full = await client.WaitForAsync(MessageType.Snapshot, Snapshot.Parser, s => s.IsFull);
        Assert.Equal(0UL, full.BaseTick);
        Assert.Single(full.Players, p => p.PlayerId == client.PlayerId);
    }
}
