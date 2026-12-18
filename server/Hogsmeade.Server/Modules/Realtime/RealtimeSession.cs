using System.Buffers;
using System.Net.WebSockets;
using System.Threading.Channels;
using Google.Protobuf;
using Hogsmeade.Contracts;
using Hogsmeade.Contracts.Protocol;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Realtime;

public readonly struct OutboundFrame(
    MessageType type,
    byte[] buffer,
    int length,
    ulong snapshotTick,
    bool isDeltaSnapshot)
{
    public MessageType Type { get; } = type;
    public byte[] Buffer { get; } = buffer;
    public int Length { get; } = length;
    public ulong SnapshotTick { get; } = snapshotTick;
    public bool IsDeltaSnapshot { get; } = isDeltaSnapshot;

    public void Return() => ArrayPool<byte>.Shared.Return(Buffer);
}

public sealed class RealtimeSession : IAsyncDisposable
{
    private readonly WebSocket _socket;
    private readonly Channel<OutboundFrame> _outbound;
    private readonly Channel<Envelope> _inboundCommands;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly CancellationToken _lifetimeToken;
    private readonly TaskCompletionSource _socketCloseCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TimeProvider _timeProvider;
    private readonly SimulationClock _clock;
    private long _outboundSequence;
    private int _closed;
    private int _socketClosed;
    private int _replaced;
    private int _lifetimeDisposed;
    private int _disposed;
    private WebSocketCloseStatus _closeStatus = WebSocketCloseStatus.NormalClosure;
    private string _closeDescription = "Closed";
    private long _lastReceivedTimestamp;
    private long _lastPingSentTimestamp;

    public RealtimeSession(
        WebSocket socket,
        string playerId,
        Guid accountId,
        string displayName,
        string remoteIp,
        string correlationId,
        TimeProvider timeProvider,
        SimulationClock clock,
        IOptions<RealtimeOptions> options)
    {
        _socket = socket;
        _lifetimeToken = _lifetimeCts.Token;
        _timeProvider = timeProvider;
        _clock = clock;
        PlayerId = playerId;
        AccountId = accountId;
        DisplayName = displayName;
        RemoteIp = remoteIp;
        CorrelationId = correlationId;
        Options = options.Value;
        _outbound = Channel.CreateBounded<OutboundFrame>(new BoundedChannelOptions(Math.Max(16, Options.MaxOutboundQueueMessages))
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
        });
        _inboundCommands = Channel.CreateBounded<Envelope>(new BoundedChannelOptions(Math.Max(8, Options.MaxInboundCommandQueue))
        {
            SingleReader = true,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait,
        });
        _lastReceivedTimestamp = timeProvider.GetTimestamp();
        _lastPingSentTimestamp = _lastReceivedTimestamp;
    }

    public string ConnectionId { get; } = Guid.NewGuid().ToString("N");
    public string PlayerId { get; }
    public Guid AccountId { get; }
    public string DisplayName { get; }
    public string RemoteIp { get; }
    public string CorrelationId { get; }
    public RealtimeOptions Options { get; }
    public bool HandshakeCompleted { get; set; }
    public int JoinWorldCompleted;
    public bool CloseInitiated => Volatile.Read(ref _closed) != 0;
    public bool Replaced => Volatile.Read(ref _replaced) != 0;
    public ulong NegotiatedFencingSessionId { get; set; }
    public CancellationToken LifetimeToken => _lifetimeToken;
    public TimeSpan HeartbeatTimeout => TimeSpan.FromSeconds(Math.Max(1, Options.HeartbeatTimeoutSeconds));
    public WebSocketState ActiveSocketState
    {
        get
        {
            try
            {
                return _socket.State;
            }
            catch (ObjectDisposedException)
            {
                return WebSocketState.Closed;
            }
        }
    }
    public int OutboundQueueDepth => _outbound.Reader.Count;

    public ValueTask<ValueWebSocketReceiveResult> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken) =>
        _socket.ReceiveAsync(buffer, cancellationToken);

    public void MarkReplaced(string closeDescription)
    {
        Interlocked.Exchange(ref _replaced, 1);
        InitiateClose(WebSocketCloseStatus.NormalClosure, closeDescription);
        CancelLifetime();
    }

    private void CancelLifetime()
    {
        if (Volatile.Read(ref _lifetimeDisposed) != 0)
        {
            return;
        }

        try
        {
            _lifetimeCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (AggregateException)
        {
        }
    }

    public void TouchReceived() => Interlocked.Exchange(ref _lastReceivedTimestamp, _timeProvider.GetTimestamp());

    public TimeSpan SinceLastReceived() => _timeProvider.GetElapsedTime(Interlocked.Read(ref _lastReceivedTimestamp), _timeProvider.GetTimestamp());

    public TimeSpan SinceLastPing()
    {
        var last = Interlocked.Read(ref _lastPingSentTimestamp);
        return _timeProvider.GetElapsedTime(last, _timeProvider.GetTimestamp());
    }

    public void MarkPingSent() => Interlocked.Exchange(ref _lastPingSentTimestamp, _timeProvider.GetTimestamp());

    public bool TryEnqueueCommand(Envelope envelope) => _inboundCommands.Writer.TryWrite(envelope);

    public IAsyncEnumerable<Envelope> ReadCommandsAsync(CancellationToken cancellationToken) =>
        _inboundCommands.Reader.ReadAllAsync(cancellationToken);

    public Action<string>? OnOversizedMessage { get; set; }

    public bool Enqueue<T>(
        MessageType type,
        T payload,
        string? requestId = null,
        bool critical = true,
        ulong snapshotTick = 0,
        bool isDeltaSnapshot = false,
        int? maxBytes = null)
        where T : IMessage
    {
        if (CloseInitiated || _lifetimeToken.IsCancellationRequested)
        {
            return false;
        }

        var envelope = new Envelope
        {
            ProtocolVersion = ProtocolConstants.CurrentProtocolVersion,
            Type = type,
            Sequence = (ulong)Interlocked.Increment(ref _outboundSequence),
            RequestId = requestId ?? string.Empty,
            ServerTick = _clock.CurrentTick,
            Payload = payload.ToByteString(),
        };

        return WriteEnvelope(type, envelope, critical, snapshotTick, isDeltaSnapshot, maxBytes);
    }

    public bool EnqueuePreSerialized(MessageType type, ByteString payload, string? requestId = null, bool critical = true, int? maxBytes = null)
    {
        if (CloseInitiated || _lifetimeToken.IsCancellationRequested)
        {
            return false;
        }

        var envelope = new Envelope
        {
            ProtocolVersion = ProtocolConstants.CurrentProtocolVersion,
            Type = type,
            Sequence = (ulong)Interlocked.Increment(ref _outboundSequence),
            RequestId = requestId ?? string.Empty,
            ServerTick = _clock.CurrentTick,
            Payload = payload,
        };

        return WriteEnvelope(type, envelope, critical, 0, false, maxBytes);
    }

    private bool WriteEnvelope(MessageType type, Envelope envelope, bool critical, ulong snapshotTick, bool isDeltaSnapshot, int? maxBytes = null)
    {
        var effectiveMaxBytes = maxBytes is > 0 ? maxBytes.Value : Options.MaxEnvelopeBytes;
        var size = envelope.CalculateSize();
        if (size > effectiveMaxBytes)
        {
            OnOversizedMessage?.Invoke($"{type} ({size} bytes, requestId={envelope.RequestId})");
            if (type != MessageType.Error)
            {
                var errorEnvelope = new Envelope
                {
                    ProtocolVersion = ProtocolConstants.CurrentProtocolVersion,
                    Type = MessageType.Error,
                    Sequence = (ulong)Interlocked.Increment(ref _outboundSequence),
                    RequestId = envelope.RequestId,
                    ServerTick = _clock.CurrentTick,
                    Payload = new Error
                    {
                        Code = ErrorCode.PayloadTooLarge,
                        Message = $"Outgoing {type} exceeds {effectiveMaxBytes} byte envelope limit.",
                        Fatal = false,
                        RequestId = envelope.RequestId,
                    }.ToByteString(),
                };
                var errorSize = errorEnvelope.CalculateSize();
                var errorBuffer = ArrayPool<byte>.Shared.Rent(Math.Max(1, errorSize));
                errorEnvelope.WriteTo(errorBuffer.AsSpan(0, errorSize));
                var errorFrame = new OutboundFrame(MessageType.Error, errorBuffer, errorSize, 0, false);
                if (!_outbound.Writer.TryWrite(errorFrame))
                {
                    errorFrame.Return();
                }
            }

            return false;
        }

        var buffer = ArrayPool<byte>.Shared.Rent(Math.Max(1, size));
        envelope.WriteTo(buffer.AsSpan(0, size));
        var frame = new OutboundFrame(type, buffer, size, snapshotTick, isDeltaSnapshot);
        if (_outbound.Writer.TryWrite(frame))
        {
            return true;
        }

        frame.Return();
        if (!critical && type == MessageType.Snapshot)
        {
            return false;
        }

        _ = CloseAsync(WebSocketCloseStatus.PolicyViolation, "Outbound queue overflow");
        return false;
    }

    public async Task RunSendLoopAsync(RealtimeMetrics metrics, ILogger logger, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetimeToken);
        try
        {
            while (await _outbound.Reader.WaitToReadAsync(linked.Token).ConfigureAwait(false))
            {
                while (_outbound.Reader.TryRead(out var frame))
                {
                    // Deltas are not cumulative: never drop a delta in favor of another delta.
                    // A full snapshot supersedes all prior state, so skipping a delta that is
                    // immediately followed by a full snapshot is safe.
                    if (frame.IsDeltaSnapshot
                        && _outbound.Reader.TryPeek(out var next)
                        && next.Type == MessageType.Snapshot
                        && !next.IsDeltaSnapshot)
                    {
                        frame.Return();
                        continue;
                    }

                    try
                    {
                        if (_socket.State != WebSocketState.Open)
                        {
                            return;
                        }

                        await _socket.SendAsync(frame.Buffer.AsMemory(0, frame.Length), WebSocketMessageType.Binary, true, linked.Token).ConfigureAwait(false);
                        metrics.MessagesSent.Add(1, new KeyValuePair<string, object?>("type", frame.Type.ToString()));
                    }
                    finally
                    {
                        frame.Return();
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (WebSocketException ex)
        {
            logger.LogDebug(ex, "WebSocket send loop ended for connection {ConnectionId} player {PlayerId}", ConnectionId, PlayerId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Unexpected WebSocket send failure for connection {ConnectionId} player {PlayerId}", ConnectionId, PlayerId);
        }
        finally
        {
            DrainOutbound();
            if (CloseInitiated)
            {
                await CloseSocketAsync().ConfigureAwait(false);
            }
        }
    }

    private void DrainOutbound()
    {
        while (_outbound.Reader.TryRead(out var frame))
        {
            frame.Return();
        }
    }

    public void InitiateClose(WebSocketCloseStatus status, string description)
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0)
        {
            _closeStatus = status;
            _closeDescription = description;
            _outbound.Writer.TryComplete();
            _inboundCommands.Writer.TryComplete();
        }
    }

    public async Task CloseAsync(WebSocketCloseStatus status, string description)
    {
        InitiateClose(status, description);
        await CloseSocketAsync().ConfigureAwait(false);
    }

    private async Task CloseSocketAsync()
    {
        if (Interlocked.Exchange(ref _socketClosed, 1) != 0)
        {
            return;
        }

        try
        {
            if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _socket.CloseAsync(_closeStatus, _closeDescription, cts.Token).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
        }
        finally
        {
            CancelLifetime();
            _socketCloseCompletion.TrySetResult();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        InitiateClose(WebSocketCloseStatus.NormalClosure, "Session disposed");
        if (Volatile.Read(ref _socketClosed) == 0)
        {
            _ = CloseSocketAsync();
        }

        await Task.WhenAny(_socketCloseCompletion.Task, Task.Delay(TimeSpan.FromSeconds(2))).ConfigureAwait(false);
        DrainOutbound();
        Interlocked.Exchange(ref _lifetimeDisposed, 1);
        _lifetimeCts.Dispose();
        _socket.Dispose();
    }
}
