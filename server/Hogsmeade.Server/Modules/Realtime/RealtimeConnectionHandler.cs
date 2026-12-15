using System.Buffers;
using System.Net.WebSockets;
using System.Security.Claims;
using Google.Protobuf;
using Hogsmeade.Contracts;
using Hogsmeade.Contracts.Protocol;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Realtime;

public sealed class RealtimeConnectionHandler(
    RealtimeConnectionManager connections,
    RealtimeCommandProcessor processor,
    RealtimeRateLimiters rateLimiters,
    SimulationClock clock,
    RealtimeMetrics metrics,
    TimeProvider timeProvider,
    IOptions<RealtimeOptions> options,
    ILogger<RealtimeConnectionHandler> logger)
{
    private static readonly string[] ForbiddenQueryKeys =
        ["session_token", "sessionToken", "token", "access_token", "auth", "authorization"];

    public async Task HandleAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsync("Binary WebSocket upgrade required.").ConfigureAwait(false);
            return;
        }

        foreach (var key in ForbiddenQueryKeys)
        {
            if (context.Request.Query.ContainsKey(key))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsync("Session tokens in URL are forbidden; use HttpOnly cookie authentication.").ConfigureAwait(false);
                return;
            }
        }

        var remoteIp = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        if (!rateLimiters.TryAcquireConnection(remoteIp))
        {
            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            await context.Response.WriteAsync("Connection rate limit exceeded.").ConfigureAwait(false);
            return;
        }

        if (context.User.Identity?.IsAuthenticated != true
            || !Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var accountId)
            || accountId == Guid.Empty)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsync("Authentication required.").ConfigureAwait(false);
            return;
        }

        var displayName = context.User.Identity.Name?.Trim();
        if (string.IsNullOrEmpty(displayName))
        {
            displayName = "Волшебник";
        }
        else if (displayName.Length > 64)
        {
            displayName = displayName[..64];
        }

        var correlationId = context.Items[CorrelationIdMiddleware.ItemKey]?.ToString() ?? Guid.NewGuid().ToString("N");
        using var scope = logger.BeginScope(new Dictionary<string, object?>
        {
            ["PlayerId"] = accountId.ToString("D"),
            ["CorrelationId"] = correlationId,
            ["RemoteIp"] = remoteIp,
        });

        var socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        var session = new RealtimeSession(
            socket,
            accountId.ToString("D"),
            accountId,
            displayName,
            remoteIp,
            correlationId,
            timeProvider,
            clock,
            options);
        session.OnOversizedMessage = description =>
            logger.LogWarning("Dropped oversized outbound message for player {PlayerId}: {Description}", session.PlayerId, description);
        connections.Attach(session);

        try
        {
            var sendTask = session.RunSendLoopAsync(metrics, logger, context.RequestAborted);
            var receiveTask = RunReceiveLoopAsync(session, context.RequestAborted);
            var commandTask = RunCommandLoopAsync(session, context.RequestAborted);
            var heartbeatTask = RunHeartbeatLoopAsync(session, context.RequestAborted);
            await Task.WhenAny(sendTask, receiveTask, commandTask, heartbeatTask).ConfigureAwait(false);
            if (session.CloseInitiated && !sendTask.IsCompleted)
            {
                await Task.WhenAny(sendTask, Task.Delay(TimeSpan.FromSeconds(1))).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (WebSocketException ex)
        {
            logger.LogDebug(ex, "WebSocket closed for player {PlayerId} connection {ConnectionId}", session.PlayerId, session.ConnectionId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Unhandled WebSocket error for player {PlayerId} connection {ConnectionId}", session.PlayerId, session.ConnectionId);
        }
        finally
        {
            processor.HandleDisconnect(session);
            await session.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task RunReceiveLoopAsync(RealtimeSession session, CancellationToken cancellationToken)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(8192);
        var assembly = new byte[options.Value.MaxEnvelopeBytes];
        var length = 0;

        try
        {
            while (session.LifetimeToken.IsCancellationRequested is false
                && session.ActiveSocketState == WebSocketState.Open
                && !cancellationToken.IsCancellationRequested)
            {
                var result = await session.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }

                session.TouchReceived();
                if (result.MessageType != WebSocketMessageType.Binary)
                {
                    session.Enqueue(MessageType.Error, new Error
                    {
                        Code = ErrorCode.InvalidPayload,
                        Message = "Only binary protobuf WebSocket frames are accepted.",
                        Fatal = true,
                    });
                    session.InitiateClose(WebSocketCloseStatus.InvalidMessageType, "Binary frames required");
                    return;
                }

                if (length + result.Count > options.Value.MaxEnvelopeBytes)
                {
                    session.Enqueue(MessageType.Error, new Error
                    {
                        Code = ErrorCode.PayloadTooLarge,
                        Message = $"Envelope exceeds {options.Value.MaxEnvelopeBytes} bytes.",
                        Fatal = true,
                        MinProtocolVersion = ProtocolConstants.CurrentProtocolVersion,
                        MaxProtocolVersion = ProtocolConstants.CurrentProtocolVersion,
                    });
                    session.InitiateClose(WebSocketCloseStatus.MessageTooBig, "Envelope too large");
                    return;
                }

                buffer.AsSpan(0, result.Count).CopyTo(assembly.AsSpan(length));
                length += result.Count;
                if (!result.EndOfMessage)
                {
                    continue;
                }

                Envelope envelope;
                try
                {
                    envelope = Envelope.Parser.ParseFrom(assembly.AsSpan(0, length));
                }
                catch (InvalidProtocolBufferException)
                {
                    session.Enqueue(MessageType.Error, new Error
                    {
                        Code = ErrorCode.InvalidPayload,
                        Message = "Malformed protocol Envelope.",
                        Fatal = false,
                    });
                    length = 0;
                    continue;
                }
                finally
                {
                    length = 0;
                }

                if (!await processor.PreprocessAsync(session, envelope, cancellationToken).ConfigureAwait(false))
                {
                    if (session.CloseInitiated)
                    {
                        return;
                    }

                    continue;
                }

                if (processor.TryHandleFastCommand(session, envelope))
                {
                    continue;
                }

                if (!session.TryEnqueueCommand(envelope))
                {
                    session.Enqueue(MessageType.Error, new Error
                    {
                        Code = ErrorCode.RateLimited,
                        Message = "Per-connection command queue is full.",
                        Fatal = true,
                        RequestId = envelope.RequestId,
                    }, envelope.RequestId);
                    session.InitiateClose(WebSocketCloseStatus.PolicyViolation, "Command queue overflow");
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (WebSocketException ex)
        {
            logger.LogDebug(ex, "WebSocket receive ended for connection {ConnectionId}", session.ConnectionId);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private async Task RunCommandLoopAsync(RealtimeSession session, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.LifetimeToken);
        try
        {
            await foreach (var envelope in session.ReadCommandsAsync(linked.Token).ConfigureAwait(false))
            {
                await processor.ProcessSlowCommandAsync(session, envelope, linked.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Command loop failed for connection {ConnectionId} player {PlayerId}", session.ConnectionId, session.PlayerId);
        }
    }

    private async Task RunHeartbeatLoopAsync(RealtimeSession session, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.LifetimeToken);
        var interval = TimeSpan.FromSeconds(Math.Max(1, options.Value.HeartbeatIntervalSeconds));
        var helloTimeout = TimeSpan.FromSeconds(Math.Max(1, options.Value.HelloTimeoutSeconds));

        try
        {
            while (!linked.IsCancellationRequested && session.ActiveSocketState == WebSocketState.Open)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), timeProvider, linked.Token).ConfigureAwait(false);
                var sinceReceived = session.SinceLastReceived();
                if (!session.HandshakeCompleted && sinceReceived > helloTimeout)
                {
                    session.Enqueue(MessageType.Error, new Error
                    {
                        Code = ErrorCode.Unauthenticated,
                        Message = "ClientHello handshake timed out.",
                        Fatal = true,
                    });
                    session.InitiateClose(WebSocketCloseStatus.PolicyViolation, "Handshake timeout");
                    return;
                }

                if (sinceReceived > session.HeartbeatTimeout)
                {
                    logger.LogInformation("Heartbeat timeout for player {PlayerId} connection {ConnectionId}", session.PlayerId, session.ConnectionId);
                    await session.CloseAsync(WebSocketCloseStatus.NormalClosure, "Heartbeat timeout").ConfigureAwait(false);
                    return;
                }

                if (session.SinceLastPing() >= interval)
                {
                    session.Enqueue(MessageType.Ping, new Ping
                    {
                        Nonce = (ulong)Random.Shared.NextInt64(1, long.MaxValue),
                        ClientTimeUnixMs = (ulong)timeProvider.GetUtcNow().ToUnixTimeMilliseconds(),
                    });
                    session.MarkPingSent();
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
