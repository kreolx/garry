using System.Net.WebSockets;
using System.Numerics;
using Google.Protobuf;
using Hogsmeade.Contracts;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Realtime;
using Hogsmeade.Tests.Realtime;
using Microsoft.Extensions.DependencyInjection;

namespace Hogsmeade.Tests.Integration;

/// <summary>
/// Регрессии seq-reset при переподключении: после reload/replacement/abort handoff
/// клиент начинает нумерацию input seq с 1, а серверный PlayerRuntimeState раньше
/// переживал переподключение (LastReceivedInputSeq / LastProcessedInputSeq /
/// PendingInput), поэтому новые входы молча отбрасывались и движение зависало,
/// пока seq не перешагнул старое значение.
/// </summary>
public sealed class RealtimeReattachSequenceResetTests
{
    [Fact]
    public async Task Reattach_AfterSeqBeyondOne_ResetsServerSeq_AcceptsSeqOne_AndMovesPlayer()
    {
        using var server = new RealtimeServerFixture();
        var (cookie, _, _) = await server.LoginAsync("SeqResetWizard");
        await using var first = await server.ConnectAsync(cookie);
        await first.HelloAsync();
        await first.JoinAsync();

        for (ulong seq = 1; seq <= 5; seq++)
        {
            await first.SendAsync(MessageType.InputCommand, new InputCommand
            {
                InputSeq = seq,
                MoveX = 1f,
                MoveY = 0f,
                Facing = Direction.Right,
            });
        }

        var before = await first.WaitForAsync(
            MessageType.Snapshot,
            Snapshot.Parser,
            s => s.LastProcessedInputSeq >= 5 && s.Players.Any(p => p.PlayerId == first.PlayerId));
        Assert.True(before.Players.Single(p => p.PlayerId == first.PlayerId).Position.X > 0f);

        // Новое соединение с тем же аккаунтом заменяет старое (сценарий page.reload).
        await using var second = await server.ConnectAsync(cookie);
        await WaitForClosedAsync(first, TimeSpan.FromSeconds(6));
        Assert.Equal(WebSocketCloseStatus.NormalClosure, first.Socket.CloseStatus);
        Assert.Equal(RealtimeConnectionManager.ReplacedCloseDescription, first.Socket.CloseStatusDescription);

        await second.HelloAsync();
        var reassigned = await second.JoinAsync();
        Assert.Equal(first.Assignment!.InstanceId, reassigned.InstanceId);

        // Снапшот ack согласован: seq-поля сброшены, устаревший PendingInput не replay-ится.
        await second.SendAsync(MessageType.ResyncRequest, new ResyncRequest { Reason = "post-reattach" });
        var full = await second.WaitForAsync(
            MessageType.Snapshot,
            Snapshot.Parser,
            s => s.IsFull && s.Players.Any(p => p.PlayerId == second.PlayerId));
        Assert.Equal(0UL, full.LastProcessedInputSeq);
        var reattachPos = full.Players.Single(p => p.PlayerId == second.PlayerId).Position;
        Assert.NotNull(reattachPos);

        // Новый клиентский контекст начинает нумерацию с seq=1 — сервер обязан принять вход.
        await second.SendAsync(MessageType.InputCommand, new InputCommand
        {
            InputSeq = 1,
            MoveX = 0f,
            MoveY = 1f,
            Facing = Direction.Down,
        });

        var moved = await second.WaitForAsync(
            MessageType.Snapshot,
            Snapshot.Parser,
            s => s.LastProcessedInputSeq >= 1
                && s.Players.Any(p => p.PlayerId == second.PlayerId && p.Position.Y > reattachPos.Y + 2f),
            TimeSpan.FromSeconds(5));
        var self = moved.Players.Single(p => p.PlayerId == second.PlayerId);
        Assert.True(self.Moving, "Player must resume moving immediately after reattach with seq=1.");
        Assert.Equal(reattachPos.X, self.Position.X, 0.5f);
    }

    [Fact]
    public async Task HandoffTimeout_AbortRestores_AndAcceptsSeqOne()
    {
        using var server = new RealtimeServerFixture(new Dictionary<string, string?>
        {
            ["Realtime:HandoffTimeoutSeconds"] = "1",
        });
        var (cookie, _, _) = await server.LoginAsync("HandoffWizard");
        await using var client = await server.ConnectAsync(cookie);
        await client.HelloAsync();
        var assigned = await client.JoinAsync();

        // Подводим игрока к восточной границе района (район = 4×4 чанка = 8192px)
        // и пересекаем её: сервер начнёт district handoff (TransferBegin), который намеренно не завершаем.
        PlacePlayer(server.Factory.Services, client.PlayerId, new Vector2(8172f, 1000f));
        await Task.Delay(100);
        for (ulong seq = 1; seq <= 12; seq++)
        {
            await client.SendAsync(MessageType.InputCommand, new InputCommand
            {
                InputSeq = seq,
                MoveX = 1f,
                MoveY = 0f,
                Facing = Direction.Right,
            });
            await Task.Delay(60);
        }

        var transfer = await client.WaitForAsync(MessageType.TransferBegin, TransferBegin.Parser);
        Assert.NotEmpty(transfer.TransferId);

        // По таймауту handoff прерывается: AbortHandoffAndRestoreAsync восстанавливает
        // игрока в исходном районе и шлёт свежий InstanceAssigned той же сессии.
        // Клиент на него сбрасывает input sequence — сервер обязан сделать то же самое.
        var restored = await client.WaitForAsync(
            MessageType.InstanceAssigned,
            InstanceAssigned.Parser,
            a => a.DistrictId == assigned.DistrictId && a.InstanceId == assigned.InstanceId,
            TimeSpan.FromSeconds(6));

        var simulation = server.Factory.Services.GetRequiredService<SimulationBackgroundService>();
        var player = simulation.GetPlayer(client.PlayerId) ?? throw new InvalidOperationException("Player missing after handoff abort.");
        ulong lastReceived;
        lock (player.Gate)
        {
            lastReceived = player.LastReceivedInputSeq;
        }

        Assert.Equal(0UL, lastReceived);

        // Клиент после InstanceAssigned начинает нумерацию с seq=1 — сервер обязан принять вход.
        var full = await client.WaitForAsync(
            MessageType.Snapshot,
            Snapshot.Parser,
            s => s.IsFull && s.Players.Any(p => p.PlayerId == client.PlayerId));
        var pos = full.Players.Single(p => p.PlayerId == client.PlayerId).Position;
        await client.SendAsync(MessageType.InputCommand, new InputCommand
        {
            InputSeq = 1,
            MoveX = 0f,
            MoveY = 1f,
            Facing = Direction.Down,
        });

        var moved = await client.WaitForAsync(
            MessageType.Snapshot,
            Snapshot.Parser,
            s => s.LastProcessedInputSeq >= 1
                && s.Players.Any(p => p.PlayerId == client.PlayerId && p.Position.Y > pos.Y + 2f),
            TimeSpan.FromSeconds(5));
        Assert.True(moved.Players.Single(p => p.PlayerId == client.PlayerId).Moving);
    }

    [Fact]
    public async Task HandoffComplete_InFlightStaleHighSeqInput_DoesNotPoisonReset_AcceptsSeqOneAndMovesPlayer()
    {
        using var server = new RealtimeServerFixture();
        var (cookie, _, _) = await server.LoginAsync("HandoffSeqWizard");
        await using var client = await server.ConnectAsync(cookie);
        await client.HelloAsync();
        await client.JoinAsync();

        PlacePlayer(server.Factory.Services, client.PlayerId, new Vector2(8172f, 1000f));
        await Task.Delay(100);
        for (ulong seq = 1; seq <= 12; seq++)
        {
            await client.SendAsync(MessageType.InputCommand, new InputCommand
            {
                InputSeq = seq,
                MoveX = 1f,
                MoveY = 0f,
                Facing = Direction.Right,
            });
            await Task.Delay(60);
        }

        var transfer = await client.WaitForAsync(MessageType.TransferBegin, TransferBegin.Parser);
        await client.SendAsync(MessageType.TransferComplete, new TransferComplete
        {
            TransferId = transfer.TransferId,
            FencingSessionId = transfer.FencingSessionId,
        });

        await client.WaitForAsync(
            MessageType.InstanceAssigned,
            InstanceAssigned.Parser,
            a => a.DistrictId == "d_1_0");

        var full = await client.WaitForAsync(
            MessageType.Snapshot,
            Snapshot.Parser,
            s => s.IsFull && s.Players.Any(p => p.PlayerId == client.PlayerId));
        var pos = full.Players.Single(p => p.PlayerId == client.PlayerId).Position;

        // Запоздалый вход со старой высокой нумерацией (отправлен до InstanceAssigned,
        // но обработан fast-path уже после сброса LastReceivedInputSeq = 0) не должен
        // отравлять сброс: следующий за ним seq=1 обязан быть принят и сдвинуть игрока.
        await client.SendAsync(MessageType.InputCommand, new InputCommand
        {
            InputSeq = 100,
            MoveX = 1f,
            MoveY = 0f,
            Facing = Direction.Right,
        });
        await client.SendAsync(MessageType.InputCommand, new InputCommand
        {
            InputSeq = 1,
            MoveX = 0f,
            MoveY = 1f,
            Facing = Direction.Down,
        });

        var moved = await client.WaitForAsync(
            MessageType.Snapshot,
            Snapshot.Parser,
            s => s.LastProcessedInputSeq >= 1
                && s.Players.Any(p => p.PlayerId == client.PlayerId && p.Position.Y > pos.Y + 2f),
            TimeSpan.FromSeconds(5));
        Assert.Equal(1UL, moved.LastProcessedInputSeq);
        Assert.True(moved.Players.Single(p => p.PlayerId == client.PlayerId).Moving);

        var simulation = server.Factory.Services.GetRequiredService<SimulationBackgroundService>();
        var player = simulation.GetPlayer(client.PlayerId) ?? throw new InvalidOperationException("Player missing after handoff complete.");
        lock (player.Gate)
        {
            Assert.False(player.RequireInputSeqReset);
            Assert.Equal(1UL, player.LastReceivedInputSeq);
        }
    }

    [Fact]
    public async Task HandoffAbort_InFlightStaleHighSeqInput_DoesNotPoisonReset_AcceptsSeqOneAndMovesPlayer()
    {
        using var server = new RealtimeServerFixture(new Dictionary<string, string?>
        {
            ["Realtime:HandoffTimeoutSeconds"] = "1",
        });
        var (cookie, _, _) = await server.LoginAsync("AbortSeqWizard");
        await using var client = await server.ConnectAsync(cookie);
        await client.HelloAsync();
        var assigned = await client.JoinAsync();

        PlacePlayer(server.Factory.Services, client.PlayerId, new Vector2(8172f, 1000f));
        await Task.Delay(100);
        for (ulong seq = 1; seq <= 12; seq++)
        {
            await client.SendAsync(MessageType.InputCommand, new InputCommand
            {
                InputSeq = seq,
                MoveX = 1f,
                MoveY = 0f,
                Facing = Direction.Right,
            });
            await Task.Delay(60);
        }

        await client.WaitForAsync(MessageType.TransferBegin, TransferBegin.Parser);
        await client.WaitForAsync(
            MessageType.InstanceAssigned,
            InstanceAssigned.Parser,
            a => a.DistrictId == assigned.DistrictId && a.InstanceId == assigned.InstanceId,
            TimeSpan.FromSeconds(6));

        var full = await client.WaitForAsync(
            MessageType.Snapshot,
            Snapshot.Parser,
            s => s.IsFull && s.Players.Any(p => p.PlayerId == client.PlayerId));
        var pos = full.Players.Single(p => p.PlayerId == client.PlayerId).Position;

        // После abort-сброса запоздалый вход с seq=100 тоже игнорируется до первого seq=1.
        await client.SendAsync(MessageType.InputCommand, new InputCommand
        {
            InputSeq = 100,
            MoveX = 1f,
            MoveY = 0f,
            Facing = Direction.Right,
        });
        await client.SendAsync(MessageType.InputCommand, new InputCommand
        {
            InputSeq = 1,
            MoveX = 0f,
            MoveY = 1f,
            Facing = Direction.Down,
        });

        var moved = await client.WaitForAsync(
            MessageType.Snapshot,
            Snapshot.Parser,
            s => s.LastProcessedInputSeq >= 1
                && s.Players.Any(p => p.PlayerId == client.PlayerId && p.Position.Y > pos.Y + 2f),
            TimeSpan.FromSeconds(5));
        Assert.Equal(1UL, moved.LastProcessedInputSeq);
        Assert.True(moved.Players.Single(p => p.PlayerId == client.PlayerId).Moving);

        var simulation = server.Factory.Services.GetRequiredService<SimulationBackgroundService>();
        var player = simulation.GetPlayer(client.PlayerId) ?? throw new InvalidOperationException("Player missing after handoff abort.");
        lock (player.Gate)
        {
            Assert.False(player.RequireInputSeqReset);
            Assert.Equal(1UL, player.LastReceivedInputSeq);
        }
    }

    [Fact]
    public async Task InputCommand_FromReplacedSession_IsIgnored_AndCannotPoisonResetSeq()
    {
        using var server = new RealtimeServerFixture();
        var (cookie, _, _) = await server.LoginAsync("StaleWizard");
        await using var first = await server.ConnectAsync(cookie);
        await first.HelloAsync();
        await first.JoinAsync();

        // Захватываем объект сессии первого сокета до replacement.
        var connections = server.Factory.Services.GetRequiredService<RealtimeConnectionManager>();
        var staleSession = connections.GetAllSessions().Single(s => s.PlayerId == first.PlayerId);

        for (ulong seq = 1; seq <= 3; seq++)
        {
            await first.SendAsync(MessageType.InputCommand, new InputCommand
            {
                InputSeq = seq,
                MoveX = 1f,
                MoveY = 0f,
                Facing = Direction.Right,
            });
        }

        await first.WaitForAsync(MessageType.Snapshot, Snapshot.Parser, s => s.LastProcessedInputSeq >= 3);

        // Новое соединение заменяет первое; reattach сбрасывает server-side sequence.
        await using var second = await server.ConnectAsync(cookie);
        await WaitForClosedAsync(first, TimeSpan.FromSeconds(6));
        await second.HelloAsync();
        await second.JoinAsync();

        // Устаревшая (заменённая) сессия доставляет вход с seq=100 — он обязан быть
        // проигнорирован и не должен поднимать LastReceivedInputSeq, иначе настоящий
        // seq=1 новой сессии снова начал бы молча отбрасываться.
        var processor = server.Factory.Services.GetRequiredService<RealtimeCommandProcessor>();
        var staleInput = new InputCommand
        {
            InputSeq = 100,
            MoveX = 1f,
            MoveY = 0f,
            Facing = Direction.Right,
        };
        Assert.True(processor.TryHandleFastCommand(staleSession, new Envelope
        {
            ProtocolVersion = ProtocolConstants.CurrentProtocolVersion,
            Type = MessageType.InputCommand,
            Payload = staleInput.ToByteString(),
        }));

        var simulation = server.Factory.Services.GetRequiredService<SimulationBackgroundService>();
        var player = simulation.GetPlayer(second.PlayerId) ?? throw new InvalidOperationException("Player missing after reattach.");
        ulong lastReceived;
        Vector2 position;
        lock (player.Gate)
        {
            lastReceived = player.LastReceivedInputSeq;
            position = player.Position;
        }

        Assert.Equal(0UL, lastReceived);

        // Настоящий вход новой сессии с seq=1 принимается и двигает игрока.
        await second.SendAsync(MessageType.InputCommand, new InputCommand
        {
            InputSeq = 1,
            MoveX = 0f,
            MoveY = 1f,
            Facing = Direction.Down,
        });

        var moved = await second.WaitForAsync(
            MessageType.Snapshot,
            Snapshot.Parser,
            s => s.LastProcessedInputSeq >= 1
                && s.Players.Any(p => p.PlayerId == second.PlayerId && p.Position.Y > position.Y + 2f),
            TimeSpan.FromSeconds(5));
        Assert.True(moved.Players.Single(p => p.PlayerId == second.PlayerId).Moving);
    }

    private static async Task WaitForClosedAsync(WsTestClient client, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        // ReceiveAsync возвращает null и по таймауту чтения, и по факту закрытия,
        // поэтому крутим цикл до терминального состояния сокета с общим дедлайном,
        // а не выходим по одному таймауту чтения.
        while (client.Socket.State is not (WebSocketState.Closed or WebSocketState.Aborted or WebSocketState.CloseReceived)
               && DateTime.UtcNow < deadline)
        {
            _ = await client.ReceiveAsync(TimeSpan.FromMilliseconds(500));
        }

        Assert.True(
            client.Socket.State is WebSocketState.Closed or WebSocketState.Aborted or WebSocketState.CloseReceived,
            $"Socket must reach a terminal closed state within {timeout}.");
    }

    private static void PlacePlayer(IServiceProvider services, string playerId, Vector2 position)
    {
        var simulation = services.GetRequiredService<SimulationBackgroundService>();
        var player = simulation.GetPlayer(playerId) ?? throw new InvalidOperationException($"Player {playerId} not found.");
        lock (player.Gate)
        {
            player.Position = position;
            player.Velocity = Vector2.Zero;
            player.Moving = false;
            player.PendingInput = null;
            player.LastSafePosition = position;
            player.LastSafeInteriorId = string.Empty;
            simulation.SyncWorldState(player, updateSafeState: true);
        }
    }
}
