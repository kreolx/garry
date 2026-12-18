using System.Net.WebSockets;
using Google.Protobuf;
using Hogsmeade.Contracts;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Realtime;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Tests.Realtime;

public sealed class RealtimeSessionLifecycleTests
{
    [Fact]
    public async Task MarkReplaced_AfterDispose_DoesNotThrow_AndMarksSessionReplaced()
    {
        var session = CreateSession();

        await session.DisposeAsync();

        var exception = Record.Exception(() => session.MarkReplaced("replaced after dispose"));

        Assert.Null(exception);
        Assert.True(session.Replaced);
        Assert.True(session.CloseInitiated);
        Assert.False(session.Enqueue(MessageType.Ping, new Ping { Nonce = 1 }));
        Assert.False(session.EnqueuePreSerialized(MessageType.Ping, new Ping { Nonce = 2 }.ToByteString()));
        Assert.True(session.LifetimeToken.IsCancellationRequested);
    }

    [Fact]
    public async Task MarkReplaced_ConcurrentWithDispose_DoesNotThrow()
    {
        for (var i = 0; i < 64; i++)
        {
            var session = CreateSession();
            var disposeTask = Task.Run(async () => await session.DisposeAsync());
            var markTask = Task.Run(() => session.MarkReplaced("concurrent replace"));
            await Task.WhenAll(disposeTask, markTask);
            Assert.True(session.Replaced);
        }
    }

    [Fact]
    public async Task Attach_ReplacingDisposedSession_DoesNotThrow_AndKeepsNewSession()
    {
        var manager = new RealtimeConnectionManager(NullLogger<RealtimeConnectionManager>.Instance);
        var oldSession = CreateSession("player-1");
        manager.Attach(oldSession);
        await oldSession.DisposeAsync();

        var newSession = CreateSession("player-1");
        try
        {
            var previous = manager.Attach(newSession);

            Assert.Same(oldSession, previous);
            Assert.True(manager.TryGetSession("player-1", out var current));
            Assert.Same(newSession, current);
        }
        finally
        {
            await newSession.DisposeAsync();
        }
    }

    private static RealtimeSession CreateSession(string playerId = "player-1") =>
        new(
            new FakeWebSocket(),
            playerId,
            Guid.Parse("11111111-1111-1111-1111-111111111111"),
            "LifecycleWizard",
            "127.0.0.1",
            "lifecycle-tests",
            TimeProvider.System,
            new SimulationClock(),
            Options.Create(new RealtimeOptions()));

    private sealed class FakeWebSocket : WebSocket
    {
        private WebSocketState _state = WebSocketState.Open;

        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => _state;
        public override string? SubProtocol => null;

        public override void Abort() => _state = WebSocketState.Aborted;

        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            _state = WebSocketState.Closed;
            return Task.CompletedTask;
        }

        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken)
        {
            _state = WebSocketState.CloseSent;
            return Task.CompletedTask;
        }

        public override void Dispose() => _state = WebSocketState.Closed;

        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken) =>
            Task.FromResult(new WebSocketReceiveResult(0, WebSocketMessageType.Close, true));

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }
}
