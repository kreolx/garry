using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;
using Google.Protobuf;
using Hogsmeade.Contracts;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.MiniGames;
using Hogsmeade.Server.Modules.Realtime;
using Hogsmeade.Server.Persistence.Stores;
using Hogsmeade.Tests.Realtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Tests.Integration;

public sealed class RealtimeMiniGameAuditTests
{
    [Fact]
    public async Task WaitingLobby_LeaveAndDisconnect_CancelRefund_AndBlockReplay()
    {
        using var server = new RealtimeServerFixture();
        var accountId = Guid.NewGuid();
        var economy = server.Factory.Services.GetRequiredService<IEconomyService>();
        var manager = server.Factory.Services.GetRequiredService<IMiniGameManager>();
        await economy.GrantAsync(accountId, new GrantRequestDto(20, 0, "dev_grant", "seed"));

        using (var client = ProcessorHarness.Create(server, accountId))
        {
            await client.JoinWorldAsync();
            await client.SendMiniJoinAsync(MiniGameKind.Gobstones, "", "wait-leave-1", "join-1");
            var waiting = await client.WaitForAsync<MiniGameState>(MessageType.MiniGameState, s => s.GameKind == MiniGameKind.Gobstones);
            Assert.Equal("waiting", JsonDocument.Parse(waiting.StateJson).RootElement.GetProperty("phase").GetString());
            Assert.Equal(15L, (await client.GetWalletAsync()).Galleons);

            await client.SendMiniCommandAsync(waiting.MatchId, 1, "{\"type\":\"leave\"}", "leave-1");
            await client.WaitForAsync<MiniGameState>(MessageType.MiniGameState,
                s => s.MatchId == waiting.MatchId && s.StateJson.Contains("\"phase\":\"cancelled\"", StringComparison.Ordinal));
            await WaitUntilAsync(async () => (await client.GetWalletAsync()).Galleons == 20);

            await client.SendMiniJoinAsync(MiniGameKind.Gobstones, "", "wait-leave-1", "replay-leave");
            var conflict = await client.WaitForAsync<Error>(MessageType.Error, e => e.RequestId == "replay-leave");
            Assert.Equal(ErrorCode.IdempotencyConflict, conflict.Code);
            Assert.Null(manager.GetActiveMatch(client.PlayerId));
            Assert.Equal(20L, (await client.GetWalletAsync()).Galleons);
        }

        string disconnectedMatchId;
        using (var client = ProcessorHarness.Create(server, accountId))
        {
            await client.JoinWorldAsync();
            await client.SendMiniJoinAsync(MiniGameKind.Gobstones, "", "wait-dc-1", "join-dc");
            var waiting = await client.WaitForAsync<MiniGameState>(MessageType.MiniGameState, s => s.GameKind == MiniGameKind.Gobstones);
            disconnectedMatchId = waiting.MatchId;
            Assert.Equal(15L, (await client.GetWalletAsync()).Galleons);

            client.Disconnect();
            await WaitUntilAsync(() => manager.GetMatchResult(disconnectedMatchId) is { Reason: "cancelled" });
            await WaitUntilAsync(async () => (await client.GetWalletAsync()).Galleons == 20);
        }

        using (var reconnected = ProcessorHarness.Create(server, accountId))
        {
            await reconnected.JoinWorldAsync();
            await reconnected.AssertNoMiniGameStateAsync(TimeSpan.FromMilliseconds(300));
            Assert.Null(manager.GetActiveMatch(reconnected.PlayerId));
            Assert.Null(manager.Reconnect(reconnected.PlayerId));
            Assert.Equal("cancelled", JsonDocument.Parse(manager.GetPersonalizedState(reconnected.PlayerId, disconnectedMatchId)!.StateJson)
                .RootElement.GetProperty("phase").GetString());
        }
    }

    [Fact]
    public async Task WaitingLobby_JoinOtherGame_CancelsWaitingAndRefunds()
    {
        using var server = new RealtimeServerFixture();
        var accountId = Guid.NewGuid();
        await server.Factory.Services.GetRequiredService<IEconomyService>()
            .GrantAsync(accountId, new GrantRequestDto(20, 0, "dev_grant", "seed"));

        using var client = ProcessorHarness.Create(server, accountId);
        await client.JoinWorldAsync();
        await client.SendMiniJoinAsync(MiniGameKind.Gobstones, "", "switch-gob-1", "join-gob");
        await client.WaitForAsync<MiniGameState>(MessageType.MiniGameState, s => s.GameKind == MiniGameKind.Gobstones);
        Assert.Equal(15L, (await client.GetWalletAsync()).Galleons);

        await client.SendMiniJoinAsync(MiniGameKind.WizardChess, "puzzle:back-rank-mate", "switch-chess-1", "join-chess");
        var chess = await client.WaitForAsync<MiniGameState>(MessageType.MiniGameState, s => s.GameKind == MiniGameKind.WizardChess);
        Assert.Equal("active", JsonDocument.Parse(chess.StateJson).RootElement.GetProperty("phase").GetString());
        await WaitUntilAsync(async () => (await client.GetWalletAsync()).Galleons == 18);

        await client.SendMiniJoinAsync(MiniGameKind.Gobstones, "", "switch-gob-1", "replay-gob");
        var conflict = await client.WaitForAsync<Error>(MessageType.Error, e => e.RequestId == "replay-gob");
        Assert.Equal(ErrorCode.IdempotencyConflict, conflict.Code);
        Assert.Equal(18L, (await client.GetWalletAsync()).Galleons);
    }

    [Fact]
    public async Task PvPRematch_RequiresConsent_AndGrantsZeroTickets()
    {
        using var server = new RealtimeServerFixture(new Dictionary<string, string?>
        {
            ["MiniGames:GobstonesRules:MaxTurns"] = "2",
        });
        var p1Id = Guid.NewGuid();
        var p2Id = Guid.NewGuid();
        var economy = server.Factory.Services.GetRequiredService<IEconomyService>();
        var manager = server.Factory.Services.GetRequiredService<IMiniGameManager>();
        await economy.GrantAsync(p1Id, new GrantRequestDto(10, 0, "dev_grant", "seed-p1"));
        await economy.GrantAsync(p2Id, new GrantRequestDto(10, 0, "dev_grant", "seed-p2"));

        using var p1 = ProcessorHarness.Create(server, p1Id);
        using var p2 = ProcessorHarness.Create(server, p2Id);
        await p1.JoinWorldAsync();
        await p2.JoinWorldAsync();

        await p1.SendMiniJoinAsync(MiniGameKind.Gobstones, "", "rm-g1", "j1");
        var waiting = await p1.WaitForAsync<MiniGameState>(MessageType.MiniGameState, _ => true);
        await p2.SendMiniJoinAsync(MiniGameKind.Gobstones, "", "rm-g2", "j2");
        await p2.WaitForAsync<MiniGameState>(MessageType.MiniGameState, s => s.MatchId == waiting.MatchId);

        var matchId = waiting.MatchId;
        var seqs = new Dictionary<string, ulong> { [p1.PlayerId] = 0, [p2.PlayerId] = 0 };
        for (var turn = 0; turn < 2; turn++)
        {
            var settled = await p1.WaitForAsync<MiniGameState>(MessageType.MiniGameState,
                s => s.MatchId == matchId
                     && s.StateJson.Contains("\"phase\":\"active\"", StringComparison.Ordinal)
                     && s.StateJson.Contains("\"ballsMoving\":false", StringComparison.Ordinal));
            using var doc = JsonDocument.Parse(settled.StateJson);
            var activeId = doc.RootElement.GetProperty("turn").GetProperty("playerId").GetString()!;
            var ball = doc.RootElement.GetProperty("board").GetProperty("balls").EnumerateArray()
                .First(b => b.GetProperty("ownerId").GetString() == activeId).GetProperty("id").GetString();
            var shooter = activeId == p1.PlayerId ? p1 : p2;
            seqs[activeId]++;
            await shooter.SendMiniCommandAsync(matchId, seqs[activeId],
                $"{{\"type\":\"shoot\",\"ballId\":\"{ball}\",\"angleDeg\":0,\"power\":0.15}}", $"shoot-{turn}");
        }

        await p1.WaitForAsync<MiniGameEnd>(MessageType.MiniGameEnd, e => e.MatchId == matchId);
        await p2.WaitForAsync<MiniGameEnd>(MessageType.MiniGameEnd, e => e.MatchId == matchId);
        await WaitUntilAsync(async () => (await p1.GetWalletAsync()).Tickets == 1 && (await p2.GetWalletAsync()).Tickets == 1);

        await p1.SendMiniJoinAsync(MiniGameKind.Gobstones, matchId, "rm-offer-1", "offer");
        var offer = await p1.WaitForAsync<MiniGameState>(MessageType.MiniGameState, s => s.MatchId != matchId);
        using (var offerDoc = JsonDocument.Parse(offer.StateJson))
        {
            Assert.Equal("waiting", offerDoc.RootElement.GetProperty("phase").GetString());
            Assert.True(offerDoc.RootElement.GetProperty("isRematch").GetBoolean());
            Assert.False(offerDoc.RootElement.GetProperty("rewardsEnabled").GetBoolean());
        }

        Assert.Null(manager.GetActiveMatch(p2.PlayerId));
        Assert.Equal(5L, (await p1.GetWalletAsync()).Galleons);

        await p2.SendMiniJoinAsync(MiniGameKind.Gobstones, matchId, "rm-accept-1", "accept");
        await p1.WaitForAsync<MiniGameState>(MessageType.MiniGameState,
            s => s.MatchId == offer.MatchId && s.StateJson.Contains("\"phase\":\"active\"", StringComparison.Ordinal));
        await p2.WaitForAsync<MiniGameState>(MessageType.MiniGameState,
            s => s.MatchId == offer.MatchId && s.StateJson.Contains("\"phase\":\"active\"", StringComparison.Ordinal));
        Assert.Equal(5L, (await p1.GetWalletAsync()).Galleons);
        Assert.Equal(5L, (await p2.GetWalletAsync()).Galleons);

        for (var turn = 0; turn < 2; turn++)
        {
            var settled = await p1.WaitForAsync<MiniGameState>(MessageType.MiniGameState,
                s => s.MatchId == offer.MatchId
                     && s.StateJson.Contains("\"phase\":\"active\"", StringComparison.Ordinal)
                     && s.StateJson.Contains("\"ballsMoving\":false", StringComparison.Ordinal));
            using var doc = JsonDocument.Parse(settled.StateJson);
            var activeId = doc.RootElement.GetProperty("turn").GetProperty("playerId").GetString()!;
            var ball = doc.RootElement.GetProperty("board").GetProperty("balls").EnumerateArray()
                .First(b => b.GetProperty("ownerId").GetString() == activeId).GetProperty("id").GetString();
            var shooter = activeId == p1.PlayerId ? p1 : p2;
            seqs[activeId]++;
            await shooter.SendMiniCommandAsync(offer.MatchId, seqs[activeId],
                $"{{\"type\":\"shoot\",\"ballId\":\"{ball}\",\"angleDeg\":0,\"power\":0.15}}", $"rm-shoot-{turn}");
        }

        foreach (var observer in new[] { p1, p2 })
        {
            var end = await observer.WaitForAsync<MiniGameEnd>(MessageType.MiniGameEnd, e => e.MatchId == offer.MatchId);
            using var resultDoc = JsonDocument.Parse(end.ResultJson);
            Assert.True(resultDoc.RootElement.GetProperty("isRematch").GetBoolean());
            Assert.Empty(resultDoc.RootElement.GetProperty("rewards").EnumerateArray());
        }

        Assert.Equal(1L, (await p1.GetWalletAsync()).Tickets);
        Assert.Equal(1L, (await p2.GetWalletAsync()).Tickets);
    }

    [Fact]
    public async Task Restart_RefundedEntryReplayRejected_CrashSpendRecoveredWithoutSecondCharge()
    {
        var sharedLedger = new InMemoryEconomyDatabase();
        var accountId = Guid.NewGuid();
        var playerId = accountId.ToString("D");

        using (var server1 = CreateSharedServer(sharedLedger))
        {
            var economy = server1.Factory.Services.GetRequiredService<IEconomyService>();
            await economy.EnsureWalletAsync(accountId, "Restarter");
            await economy.GrantAsync(accountId, new GrantRequestDto(20, 0, "dev_grant", "seed-funds"));

            using var harness1 = ProcessorHarness.Create(server1, accountId);
            await harness1.JoinWorldAsync();

            await harness1.SendMiniJoinAsync(MiniGameKind.WizardChess, "puzzle:does-not-exist", "restart-refund", "fail-join");
            var error = await harness1.WaitForAsync<Error>(MessageType.Error, e => e.RequestId == "fail-join");
            Assert.Equal(ErrorCode.InvalidPayload, error.Code);
            Assert.Equal(20L, (await economy.GetWalletAsync(accountId)).Galleons);
            Assert.NotNull(await economy.GetLedgerEntryByKeyAsync(accountId, "refund:mg-entry:WizardChess:restart-refund"));
        }

        using (var server2 = CreateSharedServer(sharedLedger))
        {
            var economy = server2.Factory.Services.GetRequiredService<IEconomyService>();
            using var harness2 = ProcessorHarness.Create(server2, accountId);
            await harness2.JoinWorldAsync();

            await harness2.SendMiniJoinAsync(MiniGameKind.WizardChess, "puzzle:back-rank-mate", "restart-refund", "replay-refunded");
            var conflict = await harness2.WaitForAsync<Error>(MessageType.Error, e => e.RequestId == "replay-refunded");
            Assert.Equal(ErrorCode.IdempotencyConflict, conflict.Code);
            Assert.Null(server2.Factory.Services.GetRequiredService<IMiniGameManager>().GetActiveMatch(playerId));
            Assert.Equal(20L, (await economy.GetWalletAsync(accountId)).Galleons);

            var spend = await economy.SpendAsync(accountId, new SpendRequestDto(5, "minigame_entry", "mg-entry:Gobstones:crash-recover", "Gobstones"));
            Assert.True(spend.Success);
            Assert.Equal(15L, spend.Wallet.Galleons);
        }

        using (var server3 = CreateSharedServer(sharedLedger))
        {
            var economy = server3.Factory.Services.GetRequiredService<IEconomyService>();
            var manager3 = server3.Factory.Services.GetRequiredService<IMiniGameManager>();
            using var harness3 = ProcessorHarness.Create(server3, accountId);
            await harness3.JoinWorldAsync();

            await harness3.SendMiniJoinAsync(MiniGameKind.Gobstones, "", "crash-recover", "recover-join");
            var waiting = await harness3.WaitForAsync<MiniGameState>(MessageType.MiniGameState, s => s.GameKind == MiniGameKind.Gobstones);
            Assert.Equal("waiting", JsonDocument.Parse(waiting.StateJson).RootElement.GetProperty("phase").GetString());
            Assert.Equal(15L, (await economy.GetWalletAsync(accountId)).Galleons);

            await harness3.SendMiniCommandAsync(waiting.MatchId, 1, "{\"type\":\"leave\"}", "leave-recovered");
            await harness3.WaitForAsync<MiniGameState>(MessageType.MiniGameState,
                s => s.MatchId == waiting.MatchId && s.StateJson.Contains("\"cancelled\"", StringComparison.Ordinal));
            await WaitUntilAsync(async () => (await economy.GetWalletAsync(accountId)).Galleons == 20);
            Assert.Null(manager3.GetActiveMatch(playerId));
        }

        using (var server4 = CreateSharedServer(sharedLedger))
        {
            var economy = server4.Factory.Services.GetRequiredService<IEconomyService>();
            using var harness4 = ProcessorHarness.Create(server4, accountId);
            await harness4.JoinWorldAsync();

            await harness4.SendMiniJoinAsync(MiniGameKind.Gobstones, "", "crash-recover", "replay-after-cancel");
            var conflict = await harness4.WaitForAsync<Error>(MessageType.Error, e => e.RequestId == "replay-after-cancel");
            Assert.Equal(ErrorCode.IdempotencyConflict, conflict.Code);
            Assert.Null(server4.Factory.Services.GetRequiredService<IMiniGameManager>().GetActiveMatch(playerId));
            Assert.Equal(20L, (await economy.GetWalletAsync(accountId)).Galleons);
        }
    }

    private static RealtimeServerFixture CreateSharedServer(InMemoryEconomyDatabase sharedLedger) =>
        new(configureServices: services =>
        {
            services.RemoveAll<InMemoryEconomyDatabase>();
            services.AddSingleton(sharedLedger);
        });

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(50);
        }

        Assert.True(await condition(), "Condition was not met in time.");
    }

    private static async Task WaitUntilAsync(Func<bool> condition) =>
        await WaitUntilAsync(() => Task.FromResult(condition()));

    private sealed class ProcessorHarness : IDisposable
    {
        private readonly RealtimeCommandProcessor _processor;
        private readonly RealtimeSession _session;
        private readonly IEconomyService _economy;
        private readonly Guid _accountId;
        private readonly CancellationTokenSource _cts = new();
        private readonly Channel<Envelope> _received = Channel.CreateUnbounded<Envelope>();
        private ulong _seq;

        public string PlayerId => _session.PlayerId;

        private ProcessorHarness(RealtimeCommandProcessor processor, RealtimeSession session, IEconomyService economy, Guid accountId)
        {
            _processor = processor;
            _session = session;
            _economy = economy;
            _accountId = accountId;
        }

        public static ProcessorHarness Create(RealtimeServerFixture server, Guid accountId)
        {
            var services = server.Factory.Services;
            var socket = new RecordingWebSocket();
            var session = new RealtimeSession(
                socket,
                accountId.ToString("D"),
                accountId,
                "AuditWizard",
                "127.0.0.1",
                "audit-test",
                services.GetRequiredService<TimeProvider>(),
                services.GetRequiredService<SimulationClock>(),
                services.GetRequiredService<IOptions<RealtimeOptions>>());
            var processor = services.GetRequiredService<RealtimeCommandProcessor>();
            var economy = services.GetRequiredService<IEconomyService>();
            var harness = new ProcessorHarness(processor, session, economy, accountId);
            _ = session.RunSendLoopAsync(
                services.GetRequiredService<RealtimeMetrics>(),
                services.GetRequiredService<ILogger<RealtimeCommandProcessor>>(),
                harness._cts.Token);
            _ = Task.Run(async () =>
            {
                await foreach (var frame in socket.Frames.Reader.ReadAllAsync(harness._cts.Token))
                {
                    await harness._received.Writer.WriteAsync(Envelope.Parser.ParseFrom(frame), harness._cts.Token);
                }
            });
            return harness;
        }

        public Task<WalletDto> GetWalletAsync() => _economy.GetWalletAsync(_accountId);

        public void Disconnect() => _processor.HandleDisconnect(_session);

        public async Task JoinWorldAsync()
        {
            await SendAsync(MessageType.JoinWorld, new JoinWorld());
            await WaitForAsync<InstanceAssigned>(MessageType.InstanceAssigned, _ => true);
        }

        public Task SendMiniJoinAsync(MiniGameKind kind, string tableId, string idempotencyKey, string requestId) =>
            SendAsync(MessageType.MiniGameJoin, new MiniGameJoin
            {
                GameKind = kind,
                TableId = tableId,
                IdempotencyKey = idempotencyKey,
            }, requestId);

        public Task SendMiniCommandAsync(string matchId, ulong seq, string json, string requestId) =>
            SendAsync(MessageType.MiniGameCommand, new MiniGameCommand
            {
                MatchId = matchId,
                CommandSeq = seq,
                CommandJson = json,
            }, requestId);

        private async Task SendAsync<T>(MessageType type, T payload, string requestId = "") where T : IMessage
        {
            var envelope = new Envelope
            {
                ProtocolVersion = ProtocolConstants.CurrentProtocolVersion,
                Type = type,
                Sequence = ++_seq,
                RequestId = requestId,
                Payload = payload.ToByteString(),
            };
            await _processor.ProcessSlowCommandAsync(_session, envelope, _cts.Token);
        }

        public async Task<T> WaitForAsync<T>(MessageType type, Func<T, bool> predicate) where T : class, IMessage<T>
        {
            var parser = GetParser<T>();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            // Allow extra time under heavy load on slow CI runners.
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            await foreach (var envelope in _received.Reader.ReadAllAsync(cts.Token))
            {
                if (envelope.Type != type)
                {
                    continue;
                }

                var parsed = parser.ParseFrom(envelope.Payload);
                if (predicate(parsed))
                {
                    return parsed;
                }
            }

            throw new TimeoutException($"Did not receive {type}.");
        }

        public async Task AssertNoMiniGameStateAsync(TimeSpan duration)
        {
            using var cts = new CancellationTokenSource(duration);
            try
            {
                await foreach (var envelope in _received.Reader.ReadAllAsync(cts.Token))
                {
                    Assert.False(envelope.Type == MessageType.MiniGameState,
                        envelope.Type == MessageType.MiniGameState ? MiniGameState.Parser.ParseFrom(envelope.Payload).StateJson : envelope.Type.ToString());
                }
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
            }
        }

        private static MessageParser<T> GetParser<T>() where T : class, IMessage<T>
        {
            if (typeof(T) == typeof(Error)) return (MessageParser<T>)(object)Error.Parser;
            if (typeof(T) == typeof(InstanceAssigned)) return (MessageParser<T>)(object)InstanceAssigned.Parser;
            if (typeof(T) == typeof(MiniGameState)) return (MessageParser<T>)(object)MiniGameState.Parser;
            if (typeof(T) == typeof(MiniGameEnd)) return (MessageParser<T>)(object)MiniGameEnd.Parser;
            throw new NotSupportedException(typeof(T).Name);
        }

        public void Dispose()
        {
            _cts.Cancel();
            _session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            _cts.Dispose();
        }
    }

    private sealed class RecordingWebSocket : WebSocket
    {
        public Channel<byte[]> Frames { get; } = Channel.CreateUnbounded<byte[]>();

        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => WebSocketState.Open;
        public override string? SubProtocol => null;

        public override void Abort()
        {
        }

        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public override void Dispose()
        {
        }

        public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken) =>
            Task.FromResult(new WebSocketReceiveResult(0, WebSocketMessageType.Close, true));

        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken) =>
            SendAsync(buffer.AsMemory(), messageType, endOfMessage, cancellationToken).AsTask();

        public override ValueTask SendAsync(ReadOnlyMemory<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            Frames.Writer.TryWrite(buffer.ToArray());
            return ValueTask.CompletedTask;
        }
    }
}
