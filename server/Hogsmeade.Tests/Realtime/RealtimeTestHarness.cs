using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using Google.Protobuf;
using Hogsmeade.Contracts;
using Hogsmeade.Contracts.Protocol;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hogsmeade.Tests.Realtime;

public sealed class RealtimeServerFixture : IDisposable
{
    public WebApplicationFactory<Program> Factory { get; }
    public List<string> ServerLogs { get; } = new();

    public RealtimeServerFixture(Dictionary<string, string?>? overrides = null, Action<IServiceCollection>? configureServices = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Persistence:Provider"] = "InMemory",
            ["DevAuth:Enabled"] = "true",
            ["MockPayments:Enabled"] = "true",
            ["DevEconomy:GrantEnabled"] = "true",
            ["World:InstancePlayerLimit"] = "50",
            ["World:CustomMapPath"] = "",
            ["Realtime:HeartbeatIntervalSeconds"] = "10",
            ["Realtime:HeartbeatTimeoutSeconds"] = "30",
            ["Realtime:ReconnectGraceSeconds"] = "30",
            ["Realtime:PersistenceFlushIntervalSeconds"] = "1",
            ["Realtime:EnableLockOrderGuard"] = "true",
            ["Realtime:InputHoldMs"] = "5000",
        };
        if (overrides is not null)
        {
            foreach (var (key, value) in overrides)
            {
                settings[key] = value;
            }
        }

        Factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings));
                builder.ConfigureLogging(logging => logging.AddProvider(new ListLoggerProvider(ServerLogs)));
                if (configureServices is not null)
                {
                    builder.ConfigureServices(configureServices);
                }
            });
    }

    public async Task<(string Cookie, Guid AccountId, string DisplayName)> LoginAsync(string displayName)
    {
        using var client = Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var response = await client.PostAsJsonAsync("/api/auth/dev-login", new { displayName });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("Set-Cookie", out var cookies));
        var cookie = Assert.Single(cookies, c => c.StartsWith("hogsmeade_session=", StringComparison.Ordinal)).Split(';')[0];

        using var sessionRequest = new HttpRequestMessage(HttpMethod.Get, "/api/auth/session");
        sessionRequest.Headers.Add("Cookie", cookie);
        var sessionResponse = await client.SendAsync(sessionRequest);
        Assert.Equal(HttpStatusCode.OK, sessionResponse.StatusCode);
        var session = await sessionResponse.Content.ReadFromJsonAsync<SessionInfo>();
        return (cookie, Guid.Parse(session!.AccountId), session.DisplayName);
    }

    public async Task GrantAsync(string cookie, long galleons, long tickets = 0, string? key = null)
    {
        using var client = Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/economy/dev/grant")
        {
            Content = JsonContent.Create(new { galleons, tickets, idempotencyKey = key ?? Guid.NewGuid().ToString("N") }),
        };
        request.Headers.Add("Cookie", cookie);
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    public async Task<WsTestClient> ConnectAsync(string cookie, string path = "/ws")
    {
        var client = new WsTestClient(Factory, cookie, path, ServerLogs);
        await client.ConnectAsync();
        return client;
    }

    public async Task<WsTestClient> ConnectAndJoinAsync(string displayName, string districtId = "", string preferredInstanceId = "")
    {
        var (cookie, _, _) = await LoginAsync(displayName);
        var client = await ConnectAsync(cookie);
        await client.HelloAsync();
        await client.JoinAsync(districtId, preferredInstanceId);
        return client;
    }

    public void Dispose() => Factory.Dispose();

    private sealed record SessionInfo(string AccountId, string DisplayName);

    private sealed class ListLoggerProvider(List<string> sink) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new ListLogger(sink, categoryName);
        public void Dispose() { }
    }

    private sealed class ListLogger(List<string> sink, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel < LogLevel.Warning)
            {
                return;
            }

            lock (sink)
            {
                sink.Add($"[{category}] {formatter(state, exception)} {exception}");
            }
        }
    }
}

public sealed class WsTestClient : IAsyncDisposable
{
    private readonly WebApplicationFactory<Program> _factory;
    private readonly string _cookie;
    private readonly string _path;
    private readonly List<string>? _serverLogs;
    private WebSocket? _socket;
    private ulong _sequence;

    public WsTestClient(WebApplicationFactory<Program> factory, string cookie, string path = "/ws", List<string>? serverLogs = null)
    {
        _factory = factory;
        _cookie = cookie;
        _path = path;
        _serverLogs = serverLogs;
    }

    public WebSocket Socket => _socket ?? throw new InvalidOperationException("Not connected.");
    public List<Envelope> Skipped { get; } = new();
    public string PlayerId { get; private set; } = string.Empty;
    public Welcome? Welcome { get; private set; }
    public InstanceAssigned? Assignment { get; private set; }
    public WalletBalance? Wallet { get; private set; }
    public ShopCatalog? Catalog { get; private set; }
    public MagicState? Magic { get; private set; }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        var wsClient = _factory.Server.CreateWebSocketClient();
        wsClient.ConfigureRequest = request => request.Headers["Cookie"] = _cookie;
        _socket = await wsClient.ConnectAsync(new Uri("http://localhost" + _path), ct);
    }

    public async Task SendRawAsync(byte[] bytes, WebSocketMessageType type = WebSocketMessageType.Binary, CancellationToken ct = default)
    {
        await Socket.SendAsync(bytes, type, true, ct);
    }

    public async Task SendAsync<T>(MessageType type, T payload, string? requestId = null, uint version = ProtocolConstants.CurrentProtocolVersion, CancellationToken ct = default)
        where T : IMessage
    {
        var envelope = new Envelope
        {
            ProtocolVersion = version,
            Type = type,
            Sequence = ++_sequence,
            RequestId = requestId ?? string.Empty,
            Payload = payload.ToByteString(),
        };
        await SendRawAsync(envelope.ToByteArray(), WebSocketMessageType.Binary, ct);
    }

    public async Task<Envelope?> ReceiveAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        var buffer = new byte[64 * 1024];
        var stream = new MemoryStream();
        try
        {
            while (true)
            {
                var result = await Socket.ReceiveAsync(buffer, cts.Token);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return null;
                }

                stream.Write(buffer, 0, result.Count);
                if (result.EndOfMessage)
                {
                    return Envelope.Parser.ParseFrom(stream.ToArray());
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    public async Task<Envelope> WaitForEnvelopeAsync(MessageType type, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (DateTime.UtcNow < deadline)
        {
            var remaining = deadline - DateTime.UtcNow;
            var envelope = await ReceiveAsync(remaining, ct);
            if (envelope is null)
            {
                break;
            }

            if (envelope.Type == type)
            {
                return envelope;
            }

            Skipped.Add(envelope);
        }

        string logs;
        lock (_serverLogs ?? new List<string>())
        {
            logs = _serverLogs is null ? string.Empty : string.Join(" || ", _serverLogs.TakeLast(5));
        }

        throw new TimeoutException($"Did not receive {type} within {timeout ?? TimeSpan.FromSeconds(5)}. Skipped: {string.Join(", ", Skipped.Select(s => s.Type))}. ServerLogs: {logs}");
    }

    public async Task<T> WaitForAsync<T>(MessageType type, MessageParser<T> parser, Func<T, bool>? predicate = null, TimeSpan? timeout = null, CancellationToken ct = default)
        where T : class, IMessage<T>
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (DateTime.UtcNow < deadline)
        {
            var envelope = await WaitForEnvelopeAsync(type, deadline - DateTime.UtcNow, ct);
            var parsed = parser.ParseFrom(envelope.Payload);
            if (predicate is null || predicate(parsed))
            {
                return parsed;
            }

            Skipped.Add(envelope);
        }

        throw new TimeoutException($"Did not receive matching {type}.");
    }

    public async Task<Welcome> HelloAsync(string? sessionToken = null, uint version = ProtocolConstants.CurrentProtocolVersion)
    {
        await SendAsync(MessageType.ClientHello, new ClientHello
        {
            ProtocolVersion = version,
            SessionToken = sessionToken ?? string.Empty,
            ClientBuild = "integration-tests",
            DeviceLabel = "test-runner",
        });
        var welcome = await WaitForAsync(MessageType.Welcome, Welcome.Parser);
        Welcome = welcome;
        PlayerId = welcome.PlayerId;
        return welcome;
    }

    public async Task<InstanceAssigned> JoinAsync(string districtId = "", string preferredInstanceId = "")
    {
        await SendAsync(MessageType.JoinWorld, new JoinWorld
        {
            DistrictId = districtId,
            PreferredInstanceId = preferredInstanceId,
        });
        var assigned = await WaitForAsync(MessageType.InstanceAssigned, InstanceAssigned.Parser);
        Assignment = assigned;
        await WaitForAsync(MessageType.Snapshot, Snapshot.Parser, s => s.IsFull);
        Wallet = await WaitForAsync(MessageType.WalletBalance, WalletBalance.Parser);
        Magic = await WaitForAsync(MessageType.MagicState, MagicState.Parser);
        Catalog = await WaitForAsync(MessageType.ShopCatalog, ShopCatalog.Parser);
        return assigned;
    }

    public async ValueTask DisposeAsync()
    {
        if (_socket is not null)
        {
            if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
                    await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "test done", cts.Token);
                }
                catch
                {
                }
            }

            _socket.Dispose();
        }
    }
}
