using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Google.Protobuf;
using Hogsmeade.Contracts;
using Hogsmeade.Contracts.Protocol;
using Hogsmeade.Server.Modules.Duels;
using Hogsmeade.Server.Modules.Economy;
using Hogsmeade.Server.Modules.Magic;
using Hogsmeade.Server.Modules.MiniGames;
using Hogsmeade.Server.Modules.Profile;
using Hogsmeade.Server.Modules.Progression;
using Hogsmeade.Server.Modules.World;
using Microsoft.Extensions.Options;

namespace Hogsmeade.Server.Modules.Realtime;

public sealed class RealtimeCommandProcessor(
    IWorldDirector worldDirector,
    IEconomyService economy,
    IMiniGameManager miniGameManager,
    IOptions<MiniGamesOptions> miniGameOptions,
    WorldChunkCache chunkCache,
    SimulationBackgroundService simulation,
    RealtimeConnectionManager connections,
    RealtimeRateLimiters rateLimiters,
    SimulationClock clock,
    RealtimeMetrics metrics,
    TimeProvider timeProvider,
    IOptions<RealtimeOptions> options,
    IOptions<WorldOptions> worldOptions,
    ILogger<RealtimeCommandProcessor> logger,
    IAccountSettingsService? accountSettings = null,
    IShopCatalog? catalog = null,
    DuelService? duels = null,
    IPlayerProfileService? profiles = null,
    IProgressionService? progression = null)
{
    private const int MiniGameEntryLockStripes = 64;
    private const float DefaultSnowballMaxTargetDistancePx = 512f;

    private readonly RealtimeOptions _options = options.Value;
    private readonly MiniGamesOptions _miniGames = miniGameOptions.Value;
    private readonly DuelService _duels = duels ?? new DuelService();
    private readonly SemaphoreSlim[] _miniGameEntryLocks = CreateMiniGameEntryLocks();

    private static readonly HashSet<MessageType> AllowedClientMessageTypes =
    [
        MessageType.ClientHello,
        MessageType.JoinWorld,
        MessageType.InputCommand,
        MessageType.SnapshotAck,
        MessageType.EnterDoor,
        MessageType.ExitInterior,
        MessageType.InteractionRequest,
        MessageType.ThrowSnowball,
        MessageType.CastSpell,
        MessageType.ClearSnow,
        MessageType.ChunkRequest,
        MessageType.TransferComplete,
        MessageType.MiniGameJoin,
        MessageType.MiniGameCommand,
        MessageType.PurchaseRequest,
        MessageType.DuelResponse,
        MessageType.DuelLeaderboardRequest,
        MessageType.SelectProgressionSpell,
        MessageType.Ping,
        MessageType.Pong,
        MessageType.ResyncRequest,
    ];

    public async Task<bool> PreprocessAsync(RealtimeSession session, Envelope envelope, CancellationToken ct)
    {
        if (envelope.ProtocolVersion != ProtocolConstants.CurrentProtocolVersion)
        {
            SendFatalError(session, ErrorCode.ProtocolVersionMismatch, "Unsupported protocol version.", envelope.RequestId);
            return false;
        }

        if (envelope.RequestId.Length > 128)
        {
            SendFatalError(session, ErrorCode.InvalidPayload, "request_id exceeds 128 characters.", string.Empty);
            return false;
        }

        if (!rateLimiters.TryAcquireConnectionMessage(session.ConnectionId)
            || !rateLimiters.TryAcquireIpMessage(session.RemoteIp)
            || (session.HandshakeCompleted && !rateLimiters.TryAcquireAccountMessage(session.PlayerId)))
        {
            metrics.Errors.Add(1, new KeyValuePair<string, object?>("code", ErrorCode.RateLimited.ToString()));
            SendError(session, ErrorCode.RateLimited, "Message rate limit exceeded.", envelope.RequestId);
            return false;
        }

        metrics.MessagesReceived.Add(1, new KeyValuePair<string, object?>("type", envelope.Type.ToString()));

        if (!session.HandshakeCompleted)
        {
            if (envelope.Type != MessageType.ClientHello)
            {
                SendFatalError(session, ErrorCode.Unauthenticated, "ClientHello must be the first message.", envelope.RequestId);
                return false;
            }

            if (!TryParse(session, envelope, ClientHello.Parser, out var hello))
            {
                return false;
            }

            HandleClientHello(session, hello, envelope.RequestId);
            return false;
        }

        if (envelope.Type is MessageType.Ping or MessageType.Pong)
        {
            HandleHeartbeat(session, envelope);
            return false;
        }

        if (!AllowedClientMessageTypes.Contains(envelope.Type))
        {
            SendError(session, ErrorCode.InvalidPayload, $"Message type '{envelope.Type}' is not accepted from clients.", envelope.RequestId);
            return false;
        }

        return true;
    }

    public bool TryHandleFastCommand(RealtimeSession session, Envelope envelope)
    {
        switch (envelope.Type)
        {
            case MessageType.SnapshotAck:
                if (TryParse(session, envelope, SnapshotAck.Parser, out var ack)
                    && simulation.GetPlayer(session.PlayerId) is { } ackPlayer)
                {
                    using (LockOrderGuard.EnterSnapshot(ackPlayer.SnapshotGate))
                    {
                        ackPlayer.LastAckedSnapshotTick = Math.Max(ackPlayer.LastAckedSnapshotTick, ack.ServerTick);
                    }
                }

                return true;
            case MessageType.InputCommand:
                if (Volatile.Read(ref session.JoinWorldCompleted) == 0)
                {
                    return false;
                }

                if (TryParse(session, envelope, InputCommand.Parser, out var input))
                {
                    var player = simulation.GetPlayer(session.PlayerId);
                    if (player is not null)
                    {
                        HandleInputCommand(session, player, input, envelope.RequestId);
                    }
                    else
                    {
                        SendError(session, ErrorCode.Conflict, "JoinWorld is required before sending game commands.", envelope.RequestId);
                    }
                }

                return true;
            default:
                return false;
        }
    }

    public async Task ProcessSlowCommandAsync(RealtimeSession session, Envelope envelope, CancellationToken ct)
    {
        var player = simulation.GetPlayer(session.PlayerId);
        if (player is null)
        {
            if (envelope.Type != MessageType.JoinWorld)
            {
                SendError(session, ErrorCode.Conflict, "JoinWorld is required before sending game commands.", envelope.RequestId);
                return;
            }

            if (TryParse(session, envelope, JoinWorld.Parser, out var initialJoin))
            {
                await HandleJoinWorldAsync(session, initialJoin, envelope.RequestId, ct).ConfigureAwait(false);
            }

            return;
        }

        bool joined;
        bool inTransit;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            joined = player.JoinedWorld;
            inTransit = player.IsInTransit;
        }

        if (!joined)
        {
            if (envelope.Type != MessageType.JoinWorld)
            {
                SendError(session, ErrorCode.Conflict, "JoinWorld is required before sending game commands.", envelope.RequestId);
                return;
            }

            if (TryParse(session, envelope, JoinWorld.Parser, out var join))
            {
                await HandleJoinWorldAsync(session, join, envelope.RequestId, ct).ConfigureAwait(false);
            }

            return;
        }

        if (inTransit && envelope.Type is not (MessageType.TransferComplete or MessageType.ResyncRequest))
        {
            SendError(session, ErrorCode.Conflict, "District handoff is in progress.", envelope.RequestId);
            return;
        }

        switch (envelope.Type)
        {
            case MessageType.JoinWorld:
                if (TryParse(session, envelope, JoinWorld.Parser, out var rejoin))
                {
                    await HandleJoinWorldAsync(session, rejoin, envelope.RequestId, ct).ConfigureAwait(false);
                }

                break;
            case MessageType.InputCommand:
                if (TryParse(session, envelope, InputCommand.Parser, out var queuedInput))
                {
                    HandleInputCommand(session, player, queuedInput, envelope.RequestId);
                }

                break;
            case MessageType.EnterDoor:
                if (TryParse(session, envelope, EnterDoor.Parser, out var enterDoor))
                {
                    await HandleEnterDoorAsync(session, player, enterDoor, envelope.RequestId).ConfigureAwait(false);
                }

                break;
            case MessageType.ExitInterior:
                if (TryParse(session, envelope, ExitInterior.Parser, out _))
                {
                    await HandleExitInteriorAsync(session, player, envelope.RequestId).ConfigureAwait(false);
                }

                break;
            case MessageType.InteractionRequest:
                if (TryParse(session, envelope, InteractionRequest.Parser, out var interaction))
                {
                    await HandleInteractionAsync(session, player, interaction, envelope.RequestId, envelope.Sequence, ct).ConfigureAwait(false);
                }

                break;
            case MessageType.ThrowSnowball:
                if (TryParse(session, envelope, ThrowSnowball.Parser, out var throwSnowball))
                {
                    HandleThrowSnowball(session, player, throwSnowball, envelope.RequestId);
                }

                break;
            case MessageType.CastSpell:
                if (TryParse(session, envelope, CastSpell.Parser, out var castSpell))
                {
                    await HandleCastSpellAsync(session, player, castSpell, envelope.RequestId, ct).ConfigureAwait(false);
                }

                break;
            case MessageType.ClearSnow:
                if (TryParse(session, envelope, ClearSnow.Parser, out var clearSnow))
                {
                    HandleClearSnow(session, player, clearSnow, envelope.RequestId);
                }

                break;
            case MessageType.ChunkRequest:
                if (TryParse(session, envelope, ChunkRequest.Parser, out var chunkRequest))
                {
                    await HandleChunkRequestAsync(session, player, chunkRequest, envelope.RequestId, ct).ConfigureAwait(false);
                }

                break;
            case MessageType.TransferComplete:
                if (TryParse(session, envelope, TransferComplete.Parser, out var transferComplete))
                {
                    await simulation.CompleteHandoffAsync(player, transferComplete, envelope.RequestId, ct).ConfigureAwait(false);
                }

                break;
            case MessageType.ResyncRequest:
                if (TryParse(session, envelope, ResyncRequest.Parser, out _))
                {
                    using (LockOrderGuard.EnterSnapshot(player.SnapshotGate))
                    {
                        player.ForceFullSnapshot = true;
                    }

                    simulation.BroadcastFullSnapshotNow(player);
                }

                break;
            case MessageType.PurchaseRequest:
                if (TryParse(session, envelope, PurchaseRequest.Parser, out var purchase))
                {
                    await HandlePurchaseAsync(session, player, purchase, envelope.RequestId, ct).ConfigureAwait(false);
                }

                break;
            case MessageType.MiniGameJoin:
                if (TryParse(session, envelope, MiniGameJoin.Parser, out var miniJoin))
                {
                    await HandleMiniGameJoinAsync(session, player, miniJoin, envelope.RequestId, ct).ConfigureAwait(false);
                }

                break;
            case MessageType.MiniGameCommand:
                if (TryParse(session, envelope, MiniGameCommand.Parser, out var miniCommand))
                {
                    await HandleMiniGameCommandAsync(session, player, miniCommand, envelope.RequestId).ConfigureAwait(false);
                }

                break;
            case MessageType.DuelResponse:
                if (TryParse(session, envelope, DuelResponse.Parser, out var duelResponse))
                {
                    await HandleDuelResponseAsync(session, player, duelResponse, envelope.RequestId, ct).ConfigureAwait(false);
                }

                break;
            case MessageType.DuelLeaderboardRequest:
                if (TryParse(session, envelope, DuelLeaderboardRequest.Parser, out _))
                {
                    session.Enqueue(
                        MessageType.DuelLeaderboard,
                        await _duels.BuildLeaderboardAsync(player.PlayerId, player.DisplayName, ct).ConfigureAwait(false));
                }

                break;
            case MessageType.SelectProgressionSpell:
                if (TryParse(session, envelope, SelectProgressionSpell.Parser, out var selectProgressionSpell))
                {
                    await HandleSelectProgressionSpellAsync(session, player, selectProgressionSpell, envelope.RequestId, ct).ConfigureAwait(false);
                }

                break;
            default:
                SendError(session, ErrorCode.InvalidPayload, $"Unsupported command type '{envelope.Type}'.", envelope.RequestId);
                break;
        }
    }

    public void HandleDisconnect(RealtimeSession session)
    {
        connections.Detach(session);
        rateLimiters.RemoveConnection(session.ConnectionId);
        if (session.Replaced)
        {
            return;
        }

        if (simulation.GetPlayer(session.PlayerId) is { } player)
        {
            var shouldDisconnect = false;
            using (LockOrderGuard.EnterPlayer(player.Gate))
            {
                if (ReferenceEquals(player.ActiveSession, session))
                {
                    player.ActiveSession = null;
                    player.DisconnectedAtMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
                    player.PendingInput = null;
                    player.Velocity = Vector2.Zero;
                    player.Moving = false;
                    player.ActiveClearSnow = null;
                    player.PushRemainingPx = 0f;
                    shouldDisconnect = true;
                }
            }

            if (shouldDisconnect)
            {
                var miniSnapshot = miniGameManager.Disconnect(session.PlayerId);
                if (miniSnapshot is not null
                    && miniGameManager.GetMatchResult(miniSnapshot.MatchId) is { Reason: "cancelled" })
                {
                    using (LockOrderGuard.EnterPlayer(player.Gate))
                    {
                        if (string.Equals(player.ActiveMiniGameMatchId, miniSnapshot.MatchId, StringComparison.Ordinal))
                        {
                            player.ActiveMiniGameMatchId = null;
                            player.LastFinalizedMiniGameMatchId = null;
                        }
                    }
                }

                HandleDuelDisconnect(player, session);

                simulation.EnqueueIo(ct => simulation.SaveCheckpointAsync(player, ct));
                logger.LogInformation(
                    "Player {PlayerId} disconnected from instance {InstanceId}; reconnect grace started",
                    session.PlayerId,
                    player.InstanceId);
            }
        }
    }

    private void HandleClientHello(RealtimeSession session, ClientHello hello, string requestId)
    {
        if (hello.ProtocolVersion != ProtocolConstants.CurrentProtocolVersion)
        {
            SendFatalError(session, ErrorCode.ProtocolVersionMismatch, "ClientHello protocol_version mismatch.", requestId);
            return;
        }

        if (!string.IsNullOrEmpty(hello.SessionToken))
        {
            SendFatalError(session, ErrorCode.InvalidPayload, "session_token is not accepted; HttpOnly cookie authentication is required.", requestId);
            return;
        }

        if (hello.ClientBuild.Length > 64 || hello.DeviceLabel.Length > 64)
        {
            SendFatalError(session, ErrorCode.InvalidPayload, "client_build or device_label exceeds 64 characters.", requestId);
            return;
        }

        session.HandshakeCompleted = true;
        var existing = worldDirector.GetPlayer(session.PlayerId);
        session.NegotiatedFencingSessionId = existing?.FencingSessionId ?? 0UL;
        session.Enqueue(MessageType.Welcome, new Welcome
        {
            ProtocolVersion = ProtocolConstants.CurrentProtocolVersion,
            PlayerId = session.PlayerId,
            DisplayName = session.DisplayName,
            FencingSessionId = session.NegotiatedFencingSessionId,
            TickRateHz = ProtocolConstants.SimulationTickRateHz,
            SnapshotRateHz = ProtocolConstants.SnapshotRateHz,
            ServerTimeUnixMs = (ulong)timeProvider.GetUtcNow().ToUnixTimeMilliseconds(),
            MaxEnvelopeBytes = (uint)_options.MaxEnvelopeBytes,
        }, requestId);

        logger.LogInformation(
            "ClientHello accepted for player {PlayerId} connection {ConnectionId} build {ClientBuild}",
            session.PlayerId,
            session.ConnectionId,
            hello.ClientBuild);
    }

    private void HandleHeartbeat(RealtimeSession session, Envelope envelope)
    {
        if (envelope.Type == MessageType.Ping)
        {
            if (!TryParse(session, envelope, Ping.Parser, out var ping))
            {
                return;
            }

            session.Enqueue(MessageType.Pong, new Pong
            {
                Nonce = ping.Nonce,
                ServerTimeUnixMs = (ulong)timeProvider.GetUtcNow().ToUnixTimeMilliseconds(),
                ServerTick = clock.CurrentTick,
            }, envelope.RequestId);
        }
        else
        {
            TryParse(session, envelope, Pong.Parser, out _);
        }
    }

    private async Task HandleJoinWorldAsync(RealtimeSession session, JoinWorld join, string requestId, CancellationToken ct)
    {
        var requestedDistrict = DistrictKey.Default;

        if (join.PreferredInstanceId.Length > 128)
        {
            SendError(session, ErrorCode.InvalidPayload, "preferred_instance_id is too long.", requestId);
            return;
        }

        if (simulation.GetPlayer(session.PlayerId) is { } existingPlayer)
        {
            bool isLive;
            using (LockOrderGuard.EnterPlayer(existingPlayer.Gate))
            {
                isLive = existingPlayer.JoinedWorld;
            }

            if (isLive)
            {
                await ReattachPlayerAsync(session, existingPlayer, requestId, ct).ConfigureAwait(false);
                return;
            }
        }

        var worldState = worldDirector.GetPlayer(session.PlayerId);
        if (worldState is { InstanceId.Length: > 0 })
        {
            var adopted = simulation.GetOrCreatePlayerFromWorld(session, worldState);
            await ReattachPlayerAsync(session, adopted, requestId, ct).ConfigureAwait(false);
            return;
        }

        var spawn = WorldTopology.GetVillageSpawnPoint();

        var result = await worldDirector.JoinWorldAsync(
            session.PlayerId,
            requestedDistrict.ToId(),
            string.IsNullOrWhiteSpace(join.PreferredInstanceId) ? null : join.PreferredInstanceId,
            spawn,
            ct).ConfigureAwait(false);

        if (!result.Success)
        {
            if (result.Error.Code == ErrorCode.Conflict && worldDirector.GetPlayer(session.PlayerId) is { InstanceId.Length: > 0 } raced)
            {
                var adopted = simulation.GetOrCreatePlayerFromWorld(session, raced);
                await ReattachPlayerAsync(session, adopted, requestId, ct).ConfigureAwait(false);
                return;
            }

            SendError(session, result.Error.Code, result.Error.Message, requestId);
            return;
        }

        var assignment = result.Value!;
        var appearance = await ResolveAppearanceAsync(session.AccountId, ct).ConfigureAwait(false);
        var player = new PlayerRuntimeState
        {
            PlayerId = session.PlayerId,
            AccountId = session.AccountId,
            DisplayName = session.DisplayName,
            Appearance = appearance,
            District = assignment.District,
            InstanceId = assignment.InstanceId,
            Position = assignment.SpawnPoint,
            FencingSessionId = assignment.FencingSessionId,
            LastSafeDistrict = assignment.District,
            LastSafeInstanceId = assignment.InstanceId,
            LastSafePosition = assignment.SpawnPoint,
            LastSafeInteriorId = string.Empty,
            JoinedWorld = true,
            ActiveSession = session,
            ForceFullSnapshot = true,
            SeenSnowChunks = new SnowVersionTracker(_options.PlayerSnowChunkTrackingCapacity),
        };
        session.NegotiatedFencingSessionId = assignment.FencingSessionId;
        simulation.RegisterPlayer(player);
        metrics.PlayersJoined.Add(1);

        await SendJoinPayloadAsync(session, player, assignment.ToInstanceAssigned(), requestId, ct).ConfigureAwait(false);
        logger.LogInformation(
            "Player {PlayerId} joined district {DistrictId} instance {InstanceId} fencing {FencingSessionId}",
            session.PlayerId,
            assignment.District.ToId(),
            assignment.InstanceId,
            assignment.FencingSessionId);
    }

    private async Task ReattachPlayerAsync(RealtimeSession session, PlayerRuntimeState player, string requestId, CancellationToken ct)
    {
        PendingHandoffState? pending;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            pending = player.PendingHandoff;
        }

        if (pending is not null)
        {
            await simulation.AbortHandoffAndRestoreAsync(player.PlayerId, pending.TransferId, "Handoff aborted on reconnect.", ct).ConfigureAwait(false);
        }

        var worldPlayer = worldDirector.GetPlayer(session.PlayerId);
        if (worldPlayer is null || string.IsNullOrEmpty(worldPlayer.InstanceId))
        {
            SendError(session, ErrorCode.NotFound, "Player world state is no longer active.", requestId);
            return;
        }

        var appearance = await ResolveAppearanceAsync(session.AccountId, ct).ConfigureAwait(false);

        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            player.ActiveSession = session;
            player.DisconnectedAtMs = null;
            player.DisplayName = session.DisplayName;
            player.Appearance = appearance;
            player.FencingSessionId = worldPlayer.FencingSessionId;
            player.District = worldPlayer.District;
            player.InstanceId = worldPlayer.InstanceId;
            player.InteriorId = worldPlayer.InteriorId ?? string.Empty;
            player.Position = worldPlayer.Position;
            player.LastReceivedInputSeq = 0;
            player.LastProcessedInputSeq = 0;
            player.PendingInput = null;
            player.NeedsWorldSync = true;
            session.NegotiatedFencingSessionId = worldPlayer.FencingSessionId;
        }

        simulation.MarkPlayerSpaceChanged(player);
        using (LockOrderGuard.EnterSnapshot(player.SnapshotGate))
        {
            player.ForceFullSnapshot = true;
            player.KnownPlayers.Clear();
            player.LastSentPlayers.Clear();
            player.KnownSnowballs.Clear();
            player.KnownEnemies.Clear();
            player.KnownLoot.Clear();
            player.SeenSnowChunks.Clear();
        }

        var instance = worldDirector.GetInstance(worldPlayer.InstanceId);
        var origin = WorldMath.DistrictOriginChunk(worldPlayer.District);
        var assigned = new InstanceAssigned
        {
            DistrictId = worldPlayer.District.ToId(),
            InstanceId = worldPlayer.InstanceId,
            DistrictOriginChunkX = origin.ChunkX,
            DistrictOriginChunkY = origin.ChunkY,
            EndpointUrl = instance?.EndpointUrl ?? worldOptions.Value.PublicEndpointUrl,
            FencingSessionId = worldPlayer.FencingSessionId,
            WorldSeed = worldDirector.WorldSeed,
            GeneratorVersion = worldDirector.GeneratorVersion,
        };

        await SendJoinPayloadAsync(session, player, assigned, requestId, ct).ConfigureAwait(false);
        logger.LogInformation(
            "Player {PlayerId} reattached to instance {InstanceId} fencing {FencingSessionId}",
            session.PlayerId,
            worldPlayer.InstanceId,
            worldPlayer.FencingSessionId);
    }

    private async Task<PlayerAppearance> ResolveAppearanceAsync(Guid accountId, CancellationToken ct)
    {
        var appearance = PlayerAppearanceResolver.Resolve(null, catalog);
        if (accountSettings is not null && catalog is not null)
        {
            try
            {
                var result = await accountSettings.GetAsync(accountId, ct).ConfigureAwait(false);
                if (result.Success && result.Settings is not null)
                {
                    appearance = PlayerAppearanceResolver.Resolve(result.Settings.EquippedCosmetics, catalog);
                }
            }
            catch
            {
                // Fall back to defaults; do not break join.
            }
        }

        if (profiles is not null)
        {
            var profile = await profiles.GetAsync(accountId, ct).ConfigureAwait(false);
            if (profile?.ProfileCompleted == true)
            {
                appearance.ModelId = profile.Gender!;
            }
        }

        return appearance;
    }

    private async Task SendJoinPayloadAsync(RealtimeSession session, PlayerRuntimeState player, InstanceAssigned assigned, string requestId, CancellationToken ct)
    {
        session.Enqueue(MessageType.InstanceAssigned, assigned, requestId);
        Volatile.Write(ref session.JoinWorldCompleted, 1);
        ProgressionSnapshot? progressionSnapshot = null;
        if (progression is not null)
        {
            try
            {
                progressionSnapshot = await progression.GetOrCreateAsync(session.AccountId, ct).ConfigureAwait(false);
                using (LockOrderGuard.EnterPlayer(player.Gate))
                {
                    player.Level = progressionSnapshot.Level;
                    player.NeedsWorldSync = true;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to load progression for player {PlayerId}", player.PlayerId);
                progressionSnapshot = null;
            }
        }

        simulation.BroadcastFullSnapshotNow(player);
        if (progressionSnapshot is not null)
        {
            session.Enqueue(MessageType.ProgressionState, progressionSnapshot.ToProto(), requestId);
        }

        var wallet = await economy.EnsureWalletAsync(session.AccountId, session.DisplayName, ct).ConfigureAwait(false);
        session.Enqueue(MessageType.WalletBalance, wallet.ToProto(clock.CurrentTick));
        var starterItems = MagicCatalog.StarterItemIds;
        var profile = profiles is null ? null : await profiles.GetAsync(session.AccountId, ct).ConfigureAwait(false);
        if (profile is not null)
        {
            var house = PlayerProfileCatalog.GetHouse(profile.Faculty);
            if (profile.ProfileCompleted && house is not null)
            {
                starterItems = PlayerProfileCatalog.StarterItemIds(house);
            }
        }
        await economy.EnsureMagicItemsAsync(session.AccountId, starterItems, ct).ConfigureAwait(false);
        await SendMagicStateAsync(session, player, ct).ConfigureAwait(false);
        var catalog = await economy.GetCatalogAsync(ct).ConfigureAwait(false);
        session.Enqueue(MessageType.ShopCatalog, catalog.ToProto(), maxBytes: _options.ChunkMaxEnvelopeBytes);
        session.Enqueue(
            MessageType.DuelLeaderboard,
            await _duels.BuildLeaderboardAsync(player.PlayerId, player.DisplayName, ct).ConfigureAwait(false));

        var miniState = miniGameManager.Reconnect(session.PlayerId);
        if (miniState is not null)
        {
            var alreadyDeliveredEnd = false;
            using (LockOrderGuard.EnterPlayer(player.Gate))
            {
                player.ActiveMiniGameMatchId = miniState.MatchId;
                player.LastMiniGameStateSeq = miniState.StateSeq;
                alreadyDeliveredEnd = player.DeliveredMiniGameEnds.Contains(miniState.MatchId);
            }

            session.Enqueue(MessageType.MiniGameState, SimulationBackgroundService.ToProtoState(miniState, clock.CurrentTick));
            var result = miniGameManager.GetMatchResult(miniState.MatchId);
            if (result is not null
                && !alreadyDeliveredEnd
                && simulation.IsMiniGameSettled(result.MatchId)
                && miniState.StateJson.Contains("\"phase\":\"finished\"", StringComparison.Ordinal))
            {
                var settledWallet = await economy.GetWalletAsync(session.AccountId, ct).ConfigureAwait(false);
                using (LockOrderGuard.EnterPlayer(player.Gate))
                {
                    if (!player.DeliveredMiniGameEnds.Add(result.MatchId))
                    {
                        return;
                    }
                }

                session.Enqueue(MessageType.MiniGameEnd, new MiniGameEnd
                {
                    MatchId = result.MatchId,
                    GameKind = result.GameKind,
                    Reason = result.Reason,
                    ResultJson = result.ResultJson,
                    Wallet = settledWallet.ToProto(clock.CurrentTick),
                });
            }
        }
    }

    private void HandleInputCommand(RealtimeSession session, PlayerRuntimeState player, InputCommand input, string requestId)
    {
        if (!float.IsFinite(input.MoveX) || !float.IsFinite(input.MoveY) || !Enum.IsDefined(input.Facing))
        {
            SendError(session, ErrorCode.InvalidPayload, "InputCommand contains non-finite movement or invalid facing.", requestId);
            return;
        }

        if (!rateLimiters.TryAcquireInput(session.PlayerId))
        {
            SendError(session, ErrorCode.RateLimited, "InputCommand rate limit exceeded (30 Hz).", requestId);
            return;
        }

        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            // Команды неактивной (заменённой новым подключением) сессии не должны
            // двигать игрока или портить сброшенный сервером input sequence.
            if (!ReferenceEquals(player.ActiveSession, session))
            {
                return;
            }

            if (player.IsInTransit)
            {
                SendError(session, ErrorCode.Conflict, "District handoff is in progress.", requestId);
                return;
            }

            if (player.RequireInputSeqReset)
            {
                // После handoff/abort клиент начинает нумерацию с seq=1 по InstanceAssigned.
                // Запоздавшие входы со старой нумерацией (seq != 1) не должны отравлять сброс.
                if (input.InputSeq != 1)
                {
                    return;
                }

                player.RequireInputSeqReset = false;
            }

            if (input.InputSeq <= player.LastReceivedInputSeq)
            {
                return;
            }

            if (player.IsDowned)
            {
                // Лежачий игрок не двигается: подтверждаем seq, но не сохраняем input,
                // чтобы клиентская реконсиляция получила актуальный processed seq.
                player.LastReceivedInputSeq = input.InputSeq;
                player.LastProcessedInputSeq = Math.Max(player.LastProcessedInputSeq, input.InputSeq);
                player.PendingInput = null;
                player.Velocity = Vector2.Zero;
                player.Moving = false;
                return;
            }

            player.LastReceivedInputSeq = input.InputSeq;
            player.PendingInput = input.Clone();
            player.BroomActive = input.BroomActive;
            player.LastInputAtMs = nowMs;
        }
    }

    private async Task HandleEnterDoorAsync(RealtimeSession session, PlayerRuntimeState player, EnterDoor request, string requestId)
    {
        if (request.DoorId.Length is 0 or > 128)
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.InvalidPayload, "Укажите корректный идентификатор двери.");
            return;
        }

        DistrictKey district;
        Vector2 position;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            if (!string.IsNullOrEmpty(player.InteriorId))
            {
                SendActionResult(session, player, requestId, 0, false, ErrorCode.Conflict, "Сначала выйдите из помещения.");
                return;
            }

            district = player.District;
            position = player.Position;
        }

        var door = chunkCache.FindOutdoorDoor(district, request.DoorId);
        if (door is null || string.IsNullOrEmpty(door.TargetInteriorId))
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.NotFound, "Дверь не найдена в текущем районе.");
            return;
        }

        var interior = chunkCache.FindInterior(district, door.TargetInteriorId);
        if (interior is null)
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.NotFound, "Помещение за дверью не найдено.");
            return;
        }

        var doorPos = new Vector2(door.Position.X, door.Position.Y);
        var (ax, ay) = WorldMath.TileCenterToWorld(door.ApproachTile.X, door.ApproachTile.Y);
        var approachPos = new Vector2(ax, ay);
        if (Vector2.Distance(position, doorPos) > _options.DoorRangePx
            && Vector2.Distance(position, approachPos) > _options.DoorRangePx)
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.PermissionDenied, "Подойдите ближе к двери.");
            return;
        }

        simulation.ReleaseSeat(player);
        var entered = false;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            if (player.JoinedWorld && string.IsNullOrEmpty(player.InteriorId) && player.PendingHandoff is null)
            {
                player.InteriorId = interior.InteriorId;
                player.Position = new Vector2(interior.SpawnPoint.X, interior.SpawnPoint.Y);
                player.Velocity = Vector2.Zero;
                player.Moving = false;
                player.ActiveClearSnow = null;
                player.PushRemainingPx = 0f;
                player.LastSafeDistrict = player.District;
                player.LastSafeInstanceId = player.InstanceId;
                player.LastSafePosition = player.Position;
                player.LastSafeInteriorId = interior.InteriorId;
                player.CheckpointDirty = true;
                player.NeedsWorldSync = true;
                entered = true;
            }
        }

        if (!entered)
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.Conflict, "Состояние игрока изменилось до входа в дверь. Попробуйте ещё раз.");
            return;
        }

        simulation.MarkPlayerSpaceChanged(player);
        simulation.SyncWorldState(player, updateSafeState: true);
        SendActionResult(session, player, requestId, 0, true, ErrorCode.Unspecified, string.Empty);
        simulation.BroadcastFullSnapshotNow(player);
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private async Task HandleExitInteriorAsync(RealtimeSession session, PlayerRuntimeState player, string requestId)
    {
        DistrictKey district;
        string interiorId;
        Vector2 position;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            if (string.IsNullOrEmpty(player.InteriorId))
            {
                SendActionResult(session, player, requestId, 0, false, ErrorCode.Conflict, "Вы уже на улице.");
                return;
            }

            district = player.District;
            interiorId = player.InteriorId;
            position = player.Position;
        }

        var interior = chunkCache.FindInterior(district, interiorId);
        if (interior is null)
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.NotFound, "Помещение не найдено в текущем районе.");
            return;
        }

        var nearExit = interior.Exits.Any(exit =>
            Vector2.Distance(position, new Vector2(exit.Position.X, exit.Position.Y)) <= _options.DoorRangePx);
        if (!nearExit)
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.PermissionDenied, "Подойдите ближе к выходу.");
            return;
        }

        var returnPoint = new Vector2(interior.ReturnPoint.X, interior.ReturnPoint.Y);
        if (!chunkCache.IsCircleFreeOutdoor(returnPoint, _options.PlayerRadiusPx))
        {
            var colliders = new List<CollisionRect>();
            chunkCache.CollectOutdoorColliders(returnPoint, returnPoint, _options.PlayerRadiusPx, colliders);
            returnPoint = WorldCollision.DepenetrateCircle(returnPoint, _options.PlayerRadiusPx, colliders);
        }

        simulation.ReleaseSeat(player);
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            if (!string.Equals(player.InteriorId, interiorId, StringComparison.Ordinal))
            {
                SendActionResult(session, player, requestId, 0, false, ErrorCode.Conflict, "Вы уже не в этом помещении.");
                return;
            }

            player.InteriorId = string.Empty;
            player.Position = returnPoint;
            player.Velocity = Vector2.Zero;
            player.Moving = false;
            player.ActiveClearSnow = null;
            player.LastSafeDistrict = player.District;
            player.LastSafeInstanceId = player.InstanceId;
            player.LastSafePosition = returnPoint;
            player.LastSafeInteriorId = string.Empty;
            player.CheckpointDirty = true;
            player.NeedsWorldSync = true;
        }

        simulation.MarkPlayerSpaceChanged(player);
        simulation.SyncWorldState(player, updateSafeState: true);
        SendActionResult(session, player, requestId, 0, true, ErrorCode.Unspecified, string.Empty);
        simulation.BroadcastFullSnapshotNow(player);
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private async Task HandleInteractionAsync(RealtimeSession session, PlayerRuntimeState player, InteractionRequest request, string requestId, ulong sequence, CancellationToken ct)
    {
        if (!Enum.IsDefined(request.Kind)
            || request.Kind == InteractionKind.Unspecified
            || request.TargetId.Length is 0 or > 128
            || request.OptionId.Length > 128)
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.InvalidPayload, "Укажите корректные target_id (<=128), option_id (<=128) и тип взаимодействия.");
            return;
        }

        switch (request.Kind)
        {
            case InteractionKind.Talk:
                HandleTalk(session, player, request.TargetId, requestId);
                break;
            case InteractionKind.Sit:
                HandleSit(session, player, request.TargetId, requestId);
                break;
            case InteractionKind.StandUp:
                simulation.ReleaseSeat(player);
                simulation.SyncWorldState(player, updateSafeState: true);
                SendActionResult(session, player, requestId, 0, true, ErrorCode.Unspecified, string.Empty);
                break;
            case InteractionKind.BuyDrink:
                await HandleBuyDrinkAsync(session, player, request, requestId, sequence, ct).ConfigureAwait(false);
                break;
            case InteractionKind.LearnSpell:
                await HandleLearnSpellAsync(session, player, request, requestId, sequence, ct).ConfigureAwait(false);
                break;
            case InteractionKind.UseObject:
                HandleUseObject(session, player, request, requestId);
                break;
            case InteractionKind.DuelChallenge:
                HandleDuelChallenge(session, player, request, requestId);
                break;
            case InteractionKind.PickupLoot:
                await HandlePickupLootAsync(session, player, request, requestId, ct).ConfigureAwait(false);
                break;
            default:
                SendActionResult(session, player, requestId, 0, false, ErrorCode.InvalidPayload, "Неподдерживаемый тип взаимодействия.");
                break;
        }
    }

    private async Task HandlePickupLootAsync(
        RealtimeSession session,
        PlayerRuntimeState player,
        InteractionRequest request,
        string requestId,
        CancellationToken ct)
    {
        Vector2 playerPosition;
        string instanceId;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            playerPosition = player.Position;
            instanceId = player.InstanceId;
        }

        if (!simulation.TryGetInstance(instanceId, out var instance))
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.NotFound, "Добыча не найдена.");
            return;
        }

        LootRuntimeState? loot;
        using (LockOrderGuard.EnterInstance(instance.Gate))
        {
            if (!instance.Loot.TryGetValue(request.TargetId, out loot))
            {
                SendActionResult(session, player, requestId, 0, false, ErrorCode.NotFound, "Добыча не найдена.");
                return;
            }

            if (Vector2.Distance(playerPosition, loot.Position) > _options.InteractionRangePx + 16f)
            {
                SendActionResult(session, player, requestId, 0, false, ErrorCode.PermissionDenied, "Подойдите ближе к добыче.");
                return;
            }

            instance.Loot.Remove(request.TargetId);
        }

        var idempotencyKey = $"loot:{loot.LootId}";
        if (string.Equals(loot.LootKind, "galleon", StringComparison.Ordinal))
        {
            var grant = await economy.GrantAsync(
                player.AccountId,
                new GrantRequestDto(1, 0, "loot", idempotencyKey),
                ct).ConfigureAwait(false);
            if (!grant.Success)
            {
                SendActionResult(session, player, requestId, 0, false, grant.ErrorCode, grant.Message ?? "Не удалось подобрать добычу.");
                return;
            }

            session.Enqueue(MessageType.WalletBalance, grant.Wallet.ToProto(clock.CurrentTick));
            SendActionResult(session, player, requestId, 0, true, ErrorCode.Unspecified, "Добыча подобрана.");
            return;
        }

        if (string.Equals(loot.LootKind, "mana_potion", StringComparison.Ordinal))
        {
            var granted = false;
            try
            {
                granted = await economy.GrantItemAsync(player.AccountId, "mana_potion", 1, idempotencyKey, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Failed to grant loot item {LootId} to player {PlayerId}", loot.LootId, player.PlayerId);
            }

            if (!granted)
            {
                SendActionResult(session, player, requestId, 0, false, ErrorCode.Internal, "Не удалось подобрать добычу.");
                return;
            }

            SendActionResult(session, player, requestId, 0, true, ErrorCode.Unspecified, "Добыча подобрана.");
            return;
        }

        SendActionResult(session, player, requestId, 0, false, ErrorCode.Conflict, "Неизвестный вид добычи.");
    }

    private void TrySpawnLoot(InstanceSimulation instance, EnemyRuntimeState enemy, long nowMs, ulong serverTick)
    {
        var lootKind = ResolveLootDrop(Random.Shared.Next(0, 100), Random.Shared.Next(0, 100));
        if (lootKind is null)
        {
            return;
        }

        var loot = new LootRuntimeState
        {
            LootId = $"loot-{Guid.NewGuid():N}",
            LootKind = lootKind,
            Position = enemy.Position,
            SpawnedServerTick = serverTick,
            ExpiresAtMs = nowMs + SimulationBackgroundService.LootLifetimeMs,
        };
        instance.Loot[loot.LootId] = loot;
    }

    internal static string? ResolveLootDrop(int dropRoll, int kindRoll)
    {
        if (dropRoll < 0 || dropRoll >= 100)
        {
            throw new ArgumentOutOfRangeException(nameof(dropRoll));
        }

        if (dropRoll >= SimulationBackgroundService.LootDropChancePercent)
        {
            return null;
        }

        if (kindRoll < 0 || kindRoll >= 100)
        {
            throw new ArgumentOutOfRangeException(nameof(kindRoll));
        }

        return kindRoll < SimulationBackgroundService.LootPotionChancePercent ? "mana_potion" : "galleon";
    }

    private void HandleDuelChallenge(RealtimeSession session, PlayerRuntimeState player, InteractionRequest request, string requestId)
    {
        var targetId = request.TargetId;
        if (string.IsNullOrEmpty(targetId)
            || string.Equals(targetId, player.PlayerId, StringComparison.Ordinal))
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.InvalidPayload, "Нельзя вызвать на дуэль самого себя.");
            return;
        }

        var target = simulation.GetPlayer(targetId);
        if (target is null)
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.NotFound, "Игрок не найден рядом.");
            return;
        }

        Vector2 playerPosition;
        string playerInstanceId;
        string playerInteriorId;
        string playerSeatId;
        bool playerJoinedWorld;
        string playerDisplayName;
        bool playerHasFullHealth;
        bool playerHasAttackSpell;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            playerPosition = player.Position;
            playerInstanceId = player.InstanceId;
            playerInteriorId = player.InteriorId;
            playerSeatId = player.SeatId;
            playerJoinedWorld = player.JoinedWorld;
            playerDisplayName = player.DisplayName;
            playerHasFullHealth = player.HealthCurrent >= player.HealthMax;
            playerHasAttackSpell = MagicCatalog.Spells.Any(s => s.Category == MagicCatalog.CategoryDamage && player.MagicItems.Contains(s.ItemId));
        }

        Vector2 targetPosition;
        string targetInstanceId;
        string targetInteriorId;
        string targetSeatId;
        bool targetJoinedWorld;
        string targetDisplayName;
        bool targetHasFullHealth;
        bool targetHasAttackSpell;
        RealtimeSession? targetSession;
        using (LockOrderGuard.EnterPlayer(target.Gate))
        {
            targetPosition = target.Position;
            targetInstanceId = target.InstanceId;
            targetInteriorId = target.InteriorId;
            targetSeatId = target.SeatId;
            targetJoinedWorld = target.JoinedWorld;
            targetDisplayName = target.DisplayName;
            targetHasFullHealth = target.HealthCurrent >= target.HealthMax;
            targetHasAttackSpell = MagicCatalog.Spells.Any(s => s.Category == MagicCatalog.CategoryDamage && target.MagicItems.Contains(s.ItemId));
            targetSession = target.ActiveSession;
        }

        if (!playerJoinedWorld
            || !targetJoinedWorld
            || !string.Equals(playerInstanceId, targetInstanceId, StringComparison.Ordinal)
            || !string.Equals(playerInteriorId, targetInteriorId, StringComparison.Ordinal))
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.NotFound, "Игрок не найден рядом.");
            return;
        }

        if (!string.IsNullOrEmpty(playerSeatId) || !string.IsNullOrEmpty(targetSeatId))
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.PermissionDenied, "Игрок должен стоять, чтобы участвовать в дуэли.");
            return;
        }

        if (targetSession is null)
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.NotFound, "Игрок не найден рядом.");
            return;
        }

        var range = _options.InteractionRangePx;
        if (Vector2.DistanceSquared(playerPosition, targetPosition) > range * range)
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.PermissionDenied, "Подойдите ближе к игроку, чтобы начать дуэль.");
            return;
        }

        if (!targetHasFullHealth)
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.Conflict, "Нельзя вызвать на дуэль игрока с неполным здоровьем.");
            return;
        }

        if (!targetHasAttackSpell)
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.Conflict, "У игрока нет изученных атакующих заклинаний.");
            return;
        }

        if (!playerHasFullHealth)
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.Conflict, "Нельзя вызвать на дуэль игрока с неполным здоровьем.");
            return;
        }

        if (!playerHasAttackSpell)
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.Conflict, "У игрока нет изученных атакующих заклинаний.");
            return;
        }

        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        if (!_duels.TryCreateChallenge(
                player.PlayerId,
                playerDisplayName,
                target.PlayerId,
                targetDisplayName,
                playerInstanceId,
                playerInteriorId,
                nowMs,
                out var challenge,
                out var error))
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.Conflict, error);
            return;
        }

        targetSession.Enqueue(MessageType.DuelChallenge, new DuelChallenge
        {
            ChallengeId = challenge.ChallengeId,
            ChallengerPlayerId = player.PlayerId,
            ChallengerDisplayName = playerDisplayName,
            ExpiresAtUnixMs = challenge.ExpiresAtUnixMs,
        });
        SendActionResult(
            session,
            player,
            requestId,
            0,
            true,
            ErrorCode.Unspecified,
            $"Вызов на дуэль отправлен игроку {targetDisplayName}.");
    }

    private async Task HandleDuelResponseAsync(
        RealtimeSession session,
        PlayerRuntimeState player,
        DuelResponse request,
        string requestId,
        CancellationToken ct)
    {
        if (string.IsNullOrEmpty(request.ChallengeId) || request.ChallengeId.Length > 128)
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.InvalidPayload, "Укажите корректный challenge_id (<=128).");
            return;
        }

        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        var result = _duels.Respond(request.ChallengeId, player.PlayerId, request.Accept, nowMs);
        switch (result.Status)
        {
            case DuelResponseStatus.NotFound:
            case DuelResponseStatus.NotAllowed:
                SendActionResult(session, player, requestId, 0, false, ErrorCode.NotFound, "Вызов не найден или уже неактуален.");
                return;

            case DuelResponseStatus.Expired:
                if (result.Challenge is not null)
                {
                    var challengerSession = GetActiveSession(result.Challenge.ChallengerId);
                    challengerSession?.Enqueue(MessageType.DuelEvent, new DuelEvent
                    {
                        Kind = DuelEventKind.Expired,
                        DuelId = result.Challenge.ChallengeId,
                        OpponentPlayerId = player.PlayerId,
                        OpponentDisplayName = player.DisplayName,
                        Message = "Вызов на дуэль истёк.",
                    });
                }

                SendActionResult(session, player, requestId, 0, false, ErrorCode.Conflict, "Вызов на дуэль истёк.");
                return;

            case DuelResponseStatus.Declined:
                if (result.Challenge is not null)
                {
                    var challengerSession = GetActiveSession(result.Challenge.ChallengerId);
                    challengerSession?.Enqueue(MessageType.DuelEvent, new DuelEvent
                    {
                        Kind = DuelEventKind.Declined,
                        DuelId = result.Challenge.ChallengeId,
                        OpponentPlayerId = player.PlayerId,
                        OpponentDisplayName = player.DisplayName,
                        Message = $"{player.DisplayName} отклонил вызов на дуэль. Штрафов нет.",
                    });
                }

                SendActionResult(session, player, requestId, 0, true, ErrorCode.Unspecified, "Вы отклонили вызов. Штрафов нет.");
                return;

            case DuelResponseStatus.Busy:
                SendActionResult(session, player, requestId, 0, false, ErrorCode.Conflict, "Один из игроков уже участвует в дуэли.");
                return;

            case DuelResponseStatus.Accepted:
                if (result.Challenge is null || result.Duel is null)
                {
                    SendActionResult(session, player, requestId, 0, false, ErrorCode.Conflict, "Дуэль не может начаться: игрок недоступен.");
                    return;
                }

                await StartAcceptedDuelAsync(session, player, result.Challenge, result.Duel, requestId, ct).ConfigureAwait(false);
                return;

            default:
                SendActionResult(session, player, requestId, 0, false, ErrorCode.Conflict, "Вызов не найден или уже неактуален.");
                return;
        }
    }

    private async Task StartAcceptedDuelAsync(
        RealtimeSession session,
        PlayerRuntimeState responderRuntime,
        DuelChallengeState challenge,
        DuelState duel,
        string requestId,
        CancellationToken ct)
    {
        var challenger = simulation.GetPlayer(challenge.ChallengerId);
        var responder = simulation.GetPlayer(responderRuntime.PlayerId);
        if (challenger is null || responder is null || ReferenceEquals(challenger, responder))
        {
            CancelUnstartableDuel(duel, challenger, responder, challenge);
            SendActionResult(session, responderRuntime, requestId, 0, false, ErrorCode.Conflict, "Дуэль не может начаться: игрок недоступен.");
            return;
        }

        bool challengerJoined;
        string challengerInstanceId;
        string challengerInteriorId;
        RealtimeSession? challengerSession;
        string challengerName;
        using (LockOrderGuard.EnterPlayer(challenger.Gate))
        {
            challengerJoined = challenger.JoinedWorld;
            challengerInstanceId = challenger.InstanceId;
            challengerInteriorId = challenger.InteriorId;
            challengerSession = challenger.ActiveSession;
            challengerName = challenger.DisplayName;
        }

        bool responderJoined;
        string responderInstanceId;
        string responderInteriorId;
        RealtimeSession? responderSession;
        string responderName;
        using (LockOrderGuard.EnterPlayer(responder.Gate))
        {
            responderJoined = responder.JoinedWorld;
            responderInstanceId = responder.InstanceId;
            responderInteriorId = responder.InteriorId;
            responderSession = responder.ActiveSession;
            responderName = responder.DisplayName;
        }

        var valid = challengerJoined
            && responderJoined
            && challengerSession is not null
            && responderSession is not null
            && string.Equals(challengerInstanceId, responderInstanceId, StringComparison.Ordinal)
            && string.Equals(challengerInteriorId, responderInteriorId, StringComparison.Ordinal);
        if (!valid)
        {
            CancelUnstartableDuel(duel, challenger, responder, challenge);
            SendActionResult(session, responderRuntime, requestId, 0, false, ErrorCode.Conflict, "Дуэль не может начаться: игрок недоступен.");
            return;
        }

        using (LockOrderGuard.EnterPlayer(challenger.Gate))
        {
            challenger.HealthCurrent = challenger.HealthMax;
            challenger.NeedsWorldSync = true;
            challenger.CheckpointDirty = true;
        }

        using (LockOrderGuard.EnterPlayer(responder.Gate))
        {
            responder.HealthCurrent = responder.HealthMax;
            responder.NeedsWorldSync = true;
            responder.CheckpointDirty = true;
        }

        challengerSession = GetActiveSession(challenger.PlayerId);
        responderSession = GetActiveSession(responder.PlayerId);

        var challengerRating = await _duels.GetRatingAsync(challenger.PlayerId, ct).ConfigureAwait(false);
        var responderRating = await _duels.GetRatingAsync(responder.PlayerId, ct).ConfigureAwait(false);

        challengerSession?.Enqueue(MessageType.DuelEvent, new DuelEvent
        {
            Kind = DuelEventKind.Started,
            DuelId = duel.DuelId,
            OpponentPlayerId = responder.PlayerId,
            OpponentDisplayName = responderName,
            YourRating = challengerRating,
            Message = $"Дуэль началась! Соперник: {responderName}.",
        });
        responderSession?.Enqueue(MessageType.DuelEvent, new DuelEvent
        {
            Kind = DuelEventKind.Started,
            DuelId = duel.DuelId,
            OpponentPlayerId = challenger.PlayerId,
            OpponentDisplayName = challengerName,
            YourRating = responderRating,
            Message = $"Дуэль началась! Соперник: {challengerName}.",
        });
        SendActionResult(session, responder, requestId, 0, true, ErrorCode.Unspecified, "Дуэль началась!");
    }

    private void CancelUnstartableDuel(
        DuelState duel,
        PlayerRuntimeState? challenger,
        PlayerRuntimeState? responder,
        DuelChallengeState challenge)
    {
        _duels.CancelDuel(duel.DuelId);

        if (challenger is not null)
        {
            var challengerSession = GetActiveSession(challenger.PlayerId);
            challengerSession?.Enqueue(MessageType.DuelEvent, new DuelEvent
            {
                Kind = DuelEventKind.Cancelled,
                DuelId = duel.DuelId,
                OpponentPlayerId = responder?.PlayerId ?? duel.PlayerBId,
                OpponentDisplayName = responder?.DisplayName ?? challenge.TargetName,
                Message = "Дуэль отменена: игрок недоступен.",
            });
        }

        if (responder is not null)
        {
            var responderSession = GetActiveSession(responder.PlayerId);
            responderSession?.Enqueue(MessageType.DuelEvent, new DuelEvent
            {
                Kind = DuelEventKind.Cancelled,
                DuelId = duel.DuelId,
                OpponentPlayerId = challenger?.PlayerId ?? duel.PlayerAId,
                OpponentDisplayName = challenger?.DisplayName ?? challenge.ChallengerName,
                Message = "Дуэль отменена: игрок недоступен.",
            });
        }
    }

    private RealtimeSession? GetActiveSession(string playerId)
    {
        var runtime = simulation.GetPlayer(playerId);
        if (runtime is null)
        {
            return null;
        }

        using (LockOrderGuard.EnterPlayer(runtime.Gate))
        {
            return runtime.ActiveSession;
        }
    }

    private void HandleDuelDisconnect(PlayerRuntimeState disconnectedPlayer, RealtimeSession session)
    {
        var cleanup = _duels.RemovePlayer(session.PlayerId);
        if (cleanup.CancelledDuels.Count == 0 && cleanup.RemovedChallenges.Count == 0)
        {
            return;
        }

        var disconnectedName = disconnectedPlayer.DisplayName;
        using (LockOrderGuard.EnterPlayer(disconnectedPlayer.Gate))
        {
            if (!string.IsNullOrEmpty(disconnectedPlayer.DisplayName))
            {
                disconnectedName = disconnectedPlayer.DisplayName;
            }
        }

        foreach (var duel in cleanup.CancelledDuels)
        {
            var opponentId = duel.OpponentOf(session.PlayerId);
            if (!string.IsNullOrEmpty(opponentId)
                && simulation.GetPlayer(opponentId) is { } opponent)
            {
                RealtimeSession? opponentSession;
                using (LockOrderGuard.EnterPlayer(opponent.Gate))
                {
                    if (opponent.JoinedWorld)
                    {
                        opponent.HealthCurrent = opponent.HealthMax;
                        opponent.NeedsWorldSync = true;
                        opponent.CheckpointDirty = true;
                    }

                    opponentSession = opponent.ActiveSession;
                }

                opponentSession?.Enqueue(MessageType.DuelEvent, new DuelEvent
                {
                    Kind = DuelEventKind.Cancelled,
                    DuelId = duel.DuelId,
                    OpponentPlayerId = session.PlayerId,
                    OpponentDisplayName = disconnectedName,
                    Message = "Соперник покинул игру. Дуэль отменена, штрафов нет.",
                });
            }

            var self = simulation.GetPlayer(session.PlayerId);
            if (self is not null)
            {
                using (LockOrderGuard.EnterPlayer(self.Gate))
                {
                    if (self.JoinedWorld)
                    {
                        self.HealthCurrent = self.HealthMax;
                        self.NeedsWorldSync = true;
                        self.CheckpointDirty = true;
                    }
                }
            }
        }

        foreach (var challenge in cleanup.RemovedChallenges)
        {
            var otherId = string.Equals(challenge.ChallengerId, session.PlayerId, StringComparison.Ordinal)
                ? challenge.TargetId
                : challenge.ChallengerId;
            if (string.IsNullOrEmpty(otherId)
                || string.Equals(otherId, session.PlayerId, StringComparison.Ordinal))
            {
                continue;
            }

            var otherSession = GetActiveSession(otherId);
            otherSession?.Enqueue(MessageType.DuelEvent, new DuelEvent
            {
                Kind = DuelEventKind.Cancelled,
                DuelId = challenge.ChallengeId,
                OpponentPlayerId = session.PlayerId,
                OpponentDisplayName = disconnectedName,
                Message = "Вызов отменён: игрок покинул игру.",
            });
        }
    }

    private void HandleTalk(RealtimeSession session, PlayerRuntimeState player, string targetId, string requestId)
    {
        Vector2 position;
        string interiorId;
        DistrictKey district;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            position = player.Position;
            interiorId = player.InteriorId;
            district = player.District;
        }

        NpcDescriptor? npc;
        IReadOnlyList<CollisionRect> colliders;
        if (string.IsNullOrEmpty(interiorId))
        {
            npc = chunkCache.FindOutdoorNpc(position, targetId);
            var (cx, cy) = WorldMath.ChunkFromWorld(position.X, position.Y);
            colliders = chunkCache.GetChunkColliders(cx, cy);
        }
        else
        {
            var interior = chunkCache.FindInterior(district, interiorId);
            npc = interior?.Npcs.FirstOrDefault(n => n.NpcId == targetId);
            colliders = interior?.Collisions.ToArray() ?? Array.Empty<CollisionRect>();
        }

        if (npc is null)
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.NotFound, "НПС не найден рядом.");
            return;
        }

        var npcPos = new Vector2(npc.Position.X, npc.Position.Y);
        if (Vector2.Distance(position, npcPos) > _options.InteractionRangePx
            || WorldCollision.IsSegmentBlocked(position, npcPos, 4f, colliders))
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.PermissionDenied, "Подойдите ближе, чтобы поговорить.");
            return;
        }

        SendActionResult(session, player, requestId, 0, true, ErrorCode.Unspecified, string.Empty);
    }

    private void HandleSit(RealtimeSession session, PlayerRuntimeState player, string seatId, string requestId)
    {
        string interiorId;
        DistrictKey district;
        Vector2 position;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            if (string.IsNullOrEmpty(player.InteriorId))
            {
                SendActionResult(session, player, requestId, 0, false, ErrorCode.Conflict, "Садиться можно только в помещении.");
                return;
            }

            interiorId = player.InteriorId;
            district = player.District;
            position = player.Position;
        }

        var interior = chunkCache.FindInterior(district, interiorId);
        var seat = interior?.Seats.FirstOrDefault(s => s.SeatId == seatId);
        if (seat is null)
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.NotFound, "Сиденье не найдено в этом помещении.");
            return;
        }

        var seatPos = new Vector2(seat.Position.X, seat.Position.Y);
        if (Vector2.Distance(position, seatPos) > _options.InteractionRangePx)
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.PermissionDenied, "Подойдите ближе, чтобы сесть.");
            return;
        }

        if (!simulation.TryOccupySeat(player, seatId, out var errorCode, out var errorMessage))
        {
            SendActionResult(session, player, requestId, 0, false, errorCode, errorMessage);
            return;
        }

        var seated = false;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            if (player.JoinedWorld && string.Equals(player.InteriorId, interiorId, StringComparison.Ordinal) && player.PendingHandoff is null)
            {
                player.SeatId = seatId;
                player.Position = seatPos;
                player.Direction = Enum.IsDefined(seat.Facing) && seat.Facing != Direction.Unspecified ? seat.Facing : player.Direction;
                player.Velocity = Vector2.Zero;
                player.Moving = false;
                player.ActiveClearSnow = null;
                player.NeedsWorldSync = true;
                seated = true;
            }
        }

        if (!seated)
        {
            simulation.ReleaseSeat(player);
            SendActionResult(session, player, requestId, 0, false, ErrorCode.Conflict, "Состояние игрока изменилось до того, как вы сели. Попробуйте ещё раз.");
            return;
        }

        simulation.SyncWorldState(player, updateSafeState: true);
        SendActionResult(session, player, requestId, 0, true, ErrorCode.Unspecified, string.Empty);
    }

    private async Task HandleBuyDrinkAsync(RealtimeSession session, PlayerRuntimeState player, InteractionRequest request, string requestId, ulong sequence, CancellationToken ct)
    {
        if (!IsNearNpcWithRole(player, request.TargetId, "barkeeper", "shopkeeper"))
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.PermissionDenied, "Подойдите ближе к бармену или торговцу.");
            return;
        }

        var itemId = string.IsNullOrWhiteSpace(request.OptionId) ? ServerShopCatalog.ButterbeerItemId : request.OptionId;
        var key = EconomyValidation.IsValidIdempotencyKey(requestId)
            ? requestId
            : $"drink:{player.PlayerId}:{sequence}";
        var result = await economy.PurchaseAsync(player.AccountId, new PurchaseRequestDto(itemId, 1, key), ct).ConfigureAwait(false);
        RecordPurchase(result);
        SendActionResult(
            session,
            player,
            requestId,
            0,
            result.Success,
            result.ErrorCode,
            result.Success ? "Сливочное пиво куплено!" : result.Message ?? "Не удалось купить напиток.",
            result.Wallet.ToProto(clock.CurrentTick));
        if (result.Success)
        {
            await SendMagicStateAsync(session, player, ct).ConfigureAwait(false);
        }
    }

    private async Task HandleLearnSpellAsync(
        RealtimeSession session,
        PlayerRuntimeState player,
        InteractionRequest request,
        string requestId,
        ulong sequence,
        CancellationToken ct)
    {
        if (!MagicCatalog.TryGetSpell(request.OptionId, out var spell) || string.IsNullOrEmpty(spell.TeacherId))
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.NotFound, "Такому заклинанию здесь не обучают.");
            return;
        }

        if (!TryGetNearbyNpc(player, request.TargetId, out var npc)
            || npc.Role != "spell_teacher"
            || npc.DialogueId != spell.TeacherId)
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.PermissionDenied, "Найдите указанного учителя и подойдите ближе.");
            return;
        }

        var key = EconomyValidation.IsValidIdempotencyKey(requestId)
            ? requestId
            : $"learn:{player.PlayerId}:{sequence}";
        var result = await economy.LearnSpellAsync(
            player.AccountId,
            new PurchaseRequestDto(spell.ItemId, 1, key),
            ct).ConfigureAwait(false);
        RecordPurchase(result);
        if (result.Success)
        {
            using (LockOrderGuard.EnterPlayer(player.Gate))
            {
                player.MagicItems.Add(spell.ItemId);
            }

            await SendMagicStateAsync(session, player, ct).ConfigureAwait(false);
        }

        SendActionResult(
            session,
            player,
            requestId,
            0,
            result.Success,
            result.ErrorCode,
            result.Success ? $"Выучено заклинание «{spell.Name}»." : result.Message ?? "Не удалось выучить заклинание.",
            result.Wallet.ToProto(clock.CurrentTick));
    }

    private void HandleUseObject(RealtimeSession session, PlayerRuntimeState player, InteractionRequest request, string requestId)
    {
        Vector2 position;
        string interiorId;
        DistrictKey district;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            position = player.Position;
            interiorId = player.InteriorId;
            district = player.District;
        }

        string? template = null;
        Vector2 pos = default;
        if (string.IsNullOrEmpty(interiorId))
        {
            var decor = chunkCache.FindOutdoorDecor(position, request.TargetId);
            if (decor is not null)
            {
                template = decor.TemplateId;
                pos = new Vector2(decor.Position.X, decor.Position.Y);
            }
        }
        else
        {
            var interior = chunkCache.FindInterior(district, interiorId);
            var decor = interior?.Decor.FirstOrDefault(d => d.DecorId == request.TargetId);
            if (decor is not null)
            {
                template = decor.TemplateId;
                pos = new Vector2(decor.Position.X, decor.Position.Y);
            }
        }

        if (template is null)
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.NotFound, "Интерактивный объект не найден.");
            return;
        }

        if (Vector2.Distance(position, pos) > _options.InteractionRangePx + 16f)
        {
            SendActionResult(session, player, requestId, 0, false, ErrorCode.PermissionDenied, "Подойдите ближе к объекту.");
            return;
        }

        var action = template switch
        {
            "shop_counter" => "shop",
            "bar_counter" => "bar",
            "table" or "table_round" => "game_table",
            _ => $"used:{template}",
        };
        SendActionResult(session, player, requestId, 0, true, ErrorCode.Unspecified, action);
    }

    private void HandleThrowSnowball(RealtimeSession session, PlayerRuntimeState player, ThrowSnowball request, string requestId)
    {
        if (request.TargetPosition is null
            || !float.IsFinite(request.TargetPosition.X)
            || !float.IsFinite(request.TargetPosition.Y)
            || !Enum.IsDefined(request.Direction))
        {
            SendActionResult(session, player, requestId, request.InputSeq, false, ErrorCode.InvalidPayload, "Некорректная цель снежка.");
            return;
        }

        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        string instanceId;
        string interiorId;
        Vector2 spawnPos;
        Vector2 velocity;

        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            if (player.LastSnowballThrownAtMs >= 0 && nowMs - player.LastSnowballThrownAtMs < _options.SnowballCooldownMs)
            {
                SendActionResult(session, player, requestId, request.InputSeq, false, ErrorCode.RateLimited, "Снежок ещё перезаряжается (не чаще 2 раз в секунду).");
                return;
            }

            var target = new Vector2(request.TargetPosition.X, request.TargetPosition.Y);
            var toTarget = target - player.Position;
            Vector2 direction;
            if (toTarget.LengthSquared() < 1f)
            {
                direction = CardinalVector(request.Direction) ?? new Vector2(0f, 1f);
            }
            else
            {
                var maxTargetDistance = _options.SnowballMaxTargetDistancePx > 0f && float.IsFinite(_options.SnowballMaxTargetDistancePx)
                    ? _options.SnowballMaxTargetDistancePx
                    : DefaultSnowballMaxTargetDistancePx;
                if ((double)toTarget.LengthSquared() > (double)maxTargetDistance * maxTargetDistance)
                {
                    SendActionResult(session, player, requestId, request.InputSeq, false, ErrorCode.InvalidPayload, "Цель слишком далеко.");
                    return;
                }

                direction = Vector2.Normalize(toTarget);
            }

            instanceId = player.InstanceId;
            interiorId = player.InteriorId;
            spawnPos = player.Position + direction * (_options.PlayerRadiusPx + _options.SnowballRadiusPx + 2f);
            velocity = direction * _options.SnowballSpeedPxPerSecond;
        }

        if (!simulation.TryGetInstance(instanceId, out var instance))
        {
            SendActionResult(session, player, requestId, request.InputSeq, false, ErrorCode.NotFound, "Экземпляр не найден.");
            return;
        }

        using (LockOrderGuard.EnterInstance(instance.Gate))
        {
            if (instance.Snowballs.Count >= _options.MaxSnowballsPerInstance)
            {
                SendActionResult(session, player, requestId, request.InputSeq, false, ErrorCode.Conflict, "Достигнут лимит снежков для этого экземпляра.");
                return;
            }
        }

        var snowball = new SnowballRuntimeState
        {
            SnowballId = $"sb-{Guid.NewGuid():N}",
            OwnerPlayerId = player.PlayerId,
            InstanceId = instanceId,
            InteriorId = interiorId,
            Position = spawnPos,
            Velocity = velocity,
            SpawnedServerTick = clock.CurrentTick,
            ExpiresAtMs = nowMs + (long)Math.Ceiling(_options.SnowballLifetimeSeconds * 1000.0),
            Radius = _options.SnowballRadiusPx,
        };

        if (!TryAddSnowballWithPlayerAccounting(instance, player, snowball, _options.MaxSnowballsPerInstance, nowMs))
        {
            SendActionResult(session, player, requestId, request.InputSeq, false, ErrorCode.Conflict, "Достигнут лимит снежков для этого экземпляра.");
            return;
        }

        metrics.SnowballsThrown.Add(1);
        SendActionResult(session, player, requestId, request.InputSeq, true, ErrorCode.Unspecified, string.Empty);
    }

    internal static bool TryAddSnowballWithPlayerAccounting(
        InstanceSimulation instance,
        PlayerRuntimeState player,
        SnowballRuntimeState snowball,
        int maxSnowballsPerInstance,
        long nowMs)
    {
        long previousLastSnowballThrownAtMs;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            previousLastSnowballThrownAtMs = player.LastSnowballThrownAtMs;
            player.SnowballsThrown++;
            player.LastSnowballThrownAtMs = nowMs;
            player.CheckpointDirty = true;
            player.NeedsWorldSync = true;
        }

        var added = false;
        using (LockOrderGuard.EnterInstance(instance.Gate))
        {
            if (instance.Snowballs.Count < maxSnowballsPerInstance)
            {
                instance.Snowballs.Add(snowball);
                added = true;
            }
        }

        if (!added)
        {
            using (LockOrderGuard.EnterPlayer(player.Gate))
            {
                player.SnowballsThrown--;
                player.LastSnowballThrownAtMs = previousLastSnowballThrownAtMs;
            }
        }

        return added;
    }

    private async Task HandleCastSpellAsync(RealtimeSession session, PlayerRuntimeState player, CastSpell request, string requestId, CancellationToken ct)
    {
        if (!MagicCatalog.TryGetSpell(request.SpellId, out var spell)
            || request.TargetPosition is null
            || !float.IsFinite(request.TargetPosition.X)
            || !float.IsFinite(request.TargetPosition.Y)
            || !Enum.IsDefined(request.Direction))
        {
            SendActionResult(session, player, requestId, request.InputSeq, false, ErrorCode.InvalidPayload, "Некорректное заклинание или цель.");
            return;
        }

        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        string instanceId;
        string interiorId;
        float cooldownMs;
        Vector2 casterPosition;
        Vector2 target = new(request.TargetPosition.X, request.TargetPosition.Y);
        Vector2 direction;
        WandDefinition wand;
        int casterLevel;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            if (!player.MagicItems.Contains(spell.ItemId))
            {
                SendActionResult(session, player, requestId, request.InputSeq, false, ErrorCode.PermissionDenied, "Сначала выучите это заклинание у учителя.");
                return;
            }

            if (!MagicCatalog.TryGetWand(player.ActiveWandId, out wand!) || !player.MagicItems.Contains(wand.ItemId))
            {
                SendActionResult(session, player, requestId, request.InputSeq, false, ErrorCode.PermissionDenied, "Для заклинаний нужна волшебная палочка.");
                return;
            }

            cooldownMs = Math.Max(250f, spell.CooldownMs / wand.Speed);
            if (player.LastSpellCastAtMsBySpell.TryGetValue(spell.SpellId, out var lastCastAtMs) && nowMs - lastCastAtMs < cooldownMs)
            {
                SendActionResult(session, player, requestId, request.InputSeq, false, ErrorCode.RateLimited, "Палочка ещё перезаряжается.");
                return;
            }

            casterPosition = player.Position;
            casterLevel = player.Level;
            var toTarget = target - casterPosition;
            if (toTarget.LengthSquared() < 1f)
            {
                direction = CardinalVector(request.Direction) ?? new Vector2(0f, 1f);
                target = casterPosition + direction * 96f;
            }
            else
            {
                if (toTarget.LengthSquared() > MagicCatalog.MaxTargetDistancePx * MagicCatalog.MaxTargetDistancePx)
                {
                    SendActionResult(session, player, requestId, request.InputSeq, false, ErrorCode.PermissionDenied, "Цель заклинания слишком далеко.");
                    return;
                }

                direction = Vector2.Normalize(toTarget);
            }

            instanceId = player.InstanceId;
            interiorId = player.InteriorId;
        }

        if (!simulation.TryGetInstance(instanceId, out var instance))
        {
            SendActionResult(session, player, requestId, request.InputSeq, false, ErrorCode.NotFound, "Экземпляр не найден.");
            return;
        }

        if (spell.EffectKey == "snowman")
        {
            if (!string.IsNullOrEmpty(interiorId))
            {
                SendActionResult(session, player, requestId, request.InputSeq, false, ErrorCode.PermissionDenied, "Снеговика можно построить только на улице.");
                return;
            }

            target = new Vector2(
                MathF.Floor(target.X / WorldMath.TileSizePx) * WorldMath.TileSizePx + WorldMath.TileSizePx / 2f,
                MathF.Floor(target.Y / WorldMath.TileSizePx) * WorldMath.TileSizePx + WorldMath.TileSizePx / 2f);
            var (targetChunkX, targetChunkY) = WorldMath.ChunkFromWorld(target.X, target.Y);
            if (!WorldTopology.IsPlayableChunk(targetChunkX, targetChunkY) || !chunkCache.IsCircleFreeOutdoor(target, 12f))
            {
                SendActionResult(session, player, requestId, request.InputSeq, false, ErrorCode.Conflict, "На этой клетке нельзя построить снеговика.");
                return;
            }
        }
        else if (spell.EffectKey == "light")
        {
            target = casterPosition;
        }

        // Резервируем cooldown до await, чтобы параллельные касты не обходили перезарядку,
        // и откатываем резерв при отказе списания маны или исключении.
        long previousLastSpellCastAtMs = -1;
        bool hadPreviousLastCast = false;
        long reservationSeq;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            hadPreviousLastCast = player.LastSpellCastAtMsBySpell.TryGetValue(spell.SpellId, out previousLastSpellCastAtMs);
            if (hadPreviousLastCast && nowMs - previousLastSpellCastAtMs < cooldownMs)
            {
                SendActionResult(session, player, requestId, request.InputSeq, false, ErrorCode.RateLimited, "Палочка ещё перезаряжается.");
                return;
            }

            player.LastSpellCastAtMsBySpell[spell.SpellId] = nowMs;
            reservationSeq = ++player.LastSpellCastReservationSeq;
        }

        void RollbackCooldownReservation()
        {
            using (LockOrderGuard.EnterPlayer(player.Gate))
            {
                if (player.LastSpellCastReservationSeq == reservationSeq)
                {
                    if (hadPreviousLastCast)
                    {
                        player.LastSpellCastAtMsBySpell[spell.SpellId] = previousLastSpellCastAtMs;
                    }
                    else
                    {
                        player.LastSpellCastAtMsBySpell.Remove(spell.SpellId);
                    }
                }
            }
        }

        ManaSpendResultDto spend;
        if (spell.EffectKey == "meditation")
        {
            try
            {
                var currentMana = await economy.GetManaAsync(player.AccountId, ct).ConfigureAwait(false);
                spend = new ManaSpendResultDto(true, ErrorCode.Unspecified, currentMana, null);
            }
            catch (OperationCanceledException)
            {
                RollbackCooldownReservation();
                throw;
            }
            catch (Exception ex)
            {
                RollbackCooldownReservation();
                logger.LogWarning(ex, "Mana read failed for player {PlayerId} spell {SpellId}", player.PlayerId, spell.SpellId);
                SendActionResult(session, player, requestId, request.InputSeq, false, ErrorCode.Internal, "Не удалось прочитать манну. Попробуйте ещё раз.");
                return;
            }
        }
        else
        {
            try
            {
                spend = await economy.SpendManaAsync(player.AccountId, spell.SpellId, wand.ItemId, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                RollbackCooldownReservation();
                throw;
            }
            catch (Exception ex)
            {
                RollbackCooldownReservation();
                logger.LogWarning(ex, "Mana spend failed for player {PlayerId} spell {SpellId}", player.PlayerId, spell.SpellId);
                SendActionResult(session, player, requestId, request.InputSeq, false, ErrorCode.Internal, "Не удалось потратить магическую силу. Попробуйте ещё раз.");
                return;
            }
        }

        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            ApplyPlayerMana(player, spend.Mana);
        }

        if (!spend.Success)
        {
            RollbackCooldownReservation();
            SendActionResult(session, player, requestId, request.InputSeq, false, spend.ErrorCode, spend.Message ?? "Не хватает магической силы.");
            session.Enqueue(MessageType.ManaState, spend.Mana.ToProto());
            return;
        }

        session.Enqueue(MessageType.ManaState, spend.Mana.ToProto());

        var power = spell.Power * wand.Power;
        var progressionBonuses = ProgressionRules.GetBonuses(casterLevel);
        var damageMultiplier = progressionBonuses.DamageMultiplier;
        var healingMultiplier = progressionBonuses.HealingMultiplier;
        var durationMultiplier = progressionBonuses.DurationMultiplier;
        var effectDurationMs = (long)Math.Ceiling(spell.DurationSeconds * (double)wand.Duration * 1000.0 * durationMultiplier);
        var effect = new SpellEffect
        {
            EffectId = $"spell-{Guid.NewGuid():N}",
            OwnerPlayerId = player.PlayerId,
            SpellId = spell.SpellId,
            EffectKey = spell.EffectKey,
            Position = new Vec2 { X = target.X, Y = target.Y },
            Direction = new Vec2 { X = direction.X, Y = direction.Y },
            ExpiresAtUnixMs = nowMs + effectDurationMs,
            Power = power,
        };
        var recipients = new List<RealtimeSession>();
        _duels.TryGetDuelForPlayer(player.PlayerId, out var casterDuel);
        DuelState? duelVictory = null;
        PlayerRuntimeState? duelWinner = null;
        PlayerRuntimeState? duelLoser = null;
        List<(string PlayerId, string DisplayName)>? killRatingAwards = null;
        List<(PlayerRuntimeState? OnlinePlayer, string PlayerId, Guid AccountId, long Amount, string Key)>? killExperienceAwards = null;
        var killRatingDelta = 0;
        using (LockOrderGuard.EnterInstance(instance.Gate))
        {
            if (spell.EffectKey == "meditation")
            {
                using (LockOrderGuard.EnterPlayer(player.Gate))
                {
                    player.MeditationStartedAtMs = nowMs;
                    player.MeditationEndsAtMs = nowMs + effectDurationMs;
                    player.MeditationOrigin = player.Position;
                    player.MeditationHealthAtStart = player.HealthCurrent;
                    player.MeditationManaAtStart = player.ManaCurrent;
                    player.MeditationEffectId = effect.EffectId;
                    player.NeedsWorldSync = true;
                }
                effect.TargetPlayerId = player.PlayerId;
            }
            else if (spell.EffectKey == "push")
            {
                PlayerRuntimeState? pushTarget = null;
                var bestDistance = 48f * 48f;
                foreach (var candidate in instance.Members.Values)
                {
                    if (candidate.PlayerId == player.PlayerId)
                    {
                        continue;
                    }

                    using (LockOrderGuard.EnterPlayer(candidate.Gate))
                    {
                        var distance = Vector2.DistanceSquared(candidate.Position, target);
                        if (candidate.JoinedWorld
                            && candidate.InteriorId == interiorId
                            && string.IsNullOrEmpty(candidate.SeatId)
                            && distance <= bestDistance)
                        {
                            pushTarget = candidate;
                            bestDistance = distance;
                        }
                    }
                }

                if (pushTarget is not null)
                {
                    var distancePx = 56f * power;
                    using (LockOrderGuard.EnterPlayer(pushTarget.Gate))
                    {
                        pushTarget.PushDirection = direction;
                        pushTarget.PushRemainingPx = distancePx;
                        pushTarget.PushSpeedPxPerSecond = distancePx / 0.35f;
                        pushTarget.NeedsWorldSync = true;
                        pushTarget.CheckpointDirty = true;
                    }

                    effect.TargetPlayerId = pushTarget.PlayerId;
                }
            }
            else if (spell.Category == MagicCatalog.CategoryDamage)
            {
                EnemyRuntimeState? enemyTarget = null;
                var bestDistance = 96f * 96f;
                if (casterDuel is null && interiorId.Length == 0)
                {
                    foreach (var candidate in instance.Enemies.Values)
                    {
                        var distance = Vector2.DistanceSquared(candidate.Position, target);
                        if (candidate.Animation != EnemyAnimation.Death && distance <= bestDistance)
                        {
                            enemyTarget = candidate;
                            bestDistance = distance;
                        }
                    }
                }

                if (enemyTarget is not null)
                {
                    enemyTarget.DamageContributors.Add(player.PlayerId);
                    var killed = EnemySimulation.ApplyDamage(
                        enemyTarget,
                        power * damageMultiplier * EnemySimulation.PlayerDamageMultiplier,
                        nowMs,
                        clock.CurrentTick);
                    if (killed)
                    {
                        var enemyExperience = ProgressionRules.ExperienceForEnemy(enemyTarget.HealthMax);
                        TrySpawnLoot(instance, enemyTarget, nowMs, clock.CurrentTick);
                        killRatingDelta = enemyTarget.Definition.IsBoss
                            ? DuelService.BossKillRatingDelta
                            : DuelService.MobKillRatingDelta;
                        killRatingAwards = [];
                        killExperienceAwards = [];
                        if (enemyTarget.Definition.IsBoss)
                        {
                            var xpKey = $"boss:{enemyTarget.EnemyId}:{enemyTarget.DeadAtMs}";
                            foreach (var contributorId in enemyTarget.DamageContributors)
                            {
                                var hasInstanceMember = instance.Members.TryGetValue(contributorId, out var instanceMember);
                                var name = hasInstanceMember ? instanceMember!.DisplayName : string.Empty;
                                killRatingAwards.Add((contributorId, name));
                                var contributor = hasInstanceMember ? instanceMember : simulation.GetPlayer(contributorId);
                                var contributorAccountId = contributor?.AccountId
                                    ?? (Guid.TryParse(contributorId, out var parsedContributorAccountId) ? parsedContributorAccountId : Guid.Empty);
                                if (contributorAccountId != Guid.Empty)
                                {
                                    killExperienceAwards.Add((
                                        contributor,
                                        contributorId,
                                        contributorAccountId,
                                        enemyExperience,
                                        xpKey));
                                }
                            }
                        }
                        else
                        {
                            killRatingAwards.Add((player.PlayerId, player.DisplayName));
                            killExperienceAwards.Add((
                                player,
                                player.PlayerId,
                                player.AccountId,
                                enemyExperience,
                                $"mob:{enemyTarget.EnemyId}:{enemyTarget.DeadAtMs}"));
                        }
                    }
                }
                else if (casterDuel is not null)
                {
                    PlayerRuntimeState? damageTarget = null;
                    var opponentId = casterDuel.OpponentOf(player.PlayerId);
                    foreach (var candidate in instance.Members.Values)
                    {
                        if (candidate.PlayerId == player.PlayerId)
                        {
                            continue;
                        }

                        if (!string.Equals(candidate.PlayerId, opponentId, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        using (LockOrderGuard.EnterPlayer(candidate.Gate))
                        {
                            var distance = Vector2.DistanceSquared(candidate.Position, target);
                            if (candidate.JoinedWorld
                                && candidate.InteriorId == interiorId
                                && string.IsNullOrEmpty(candidate.SeatId)
                                && distance <= bestDistance)
                            {
                                damageTarget = candidate;
                                bestDistance = distance;
                            }
                        }
                    }

                    if (damageTarget is not null)
                    {
                        using (LockOrderGuard.EnterPlayer(damageTarget.Gate))
                        {
                            var amount = Math.Max(1.0, power * damageMultiplier);
                            var next = damageTarget.HealthCurrent - amount;
                            if (next <= 1.0)
                            {
                                damageTarget.HealthCurrent = 1.0;
                                duelVictory = casterDuel;
                                duelWinner = player;
                                duelLoser = damageTarget;
                            }
                            else
                            {
                                damageTarget.HealthCurrent = next;
                            }

                            damageTarget.NeedsWorldSync = true;
                            damageTarget.CheckpointDirty = true;
                        }

                        effect.TargetPlayerId = damageTarget.PlayerId;
                    }
                }
            }
            else if (spell.Category == MagicCatalog.CategoryHealing)
            {
                PlayerRuntimeState? healTarget = null;
                var bestDistance = 96f * 96f;
                foreach (var candidate in instance.Members.Values)
                {
                    if (candidate.PlayerId == player.PlayerId)
                    {
                        continue;
                    }

                    using (LockOrderGuard.EnterPlayer(candidate.Gate))
                    {
                        var distance = Vector2.DistanceSquared(candidate.Position, target);
                        if (candidate.JoinedWorld
                            && candidate.InteriorId == interiorId
                            && string.IsNullOrEmpty(candidate.SeatId)
                            && distance <= bestDistance)
                        {
                            healTarget = candidate;
                            bestDistance = distance;
                        }
                    }
                }

                healTarget ??= player;
                using (LockOrderGuard.EnterPlayer(healTarget.Gate))
                {
                    var amount = Math.Max(1.0, power * healingMultiplier);
                    healTarget.HealthCurrent = Math.Min(healTarget.HealthMax, healTarget.HealthCurrent + amount);
                    healTarget.NeedsWorldSync = true;
                    healTarget.CheckpointDirty = true;
                }

                effect.TargetPlayerId = healTarget.PlayerId;
            }
            else if (spell.Category == MagicCatalog.CategoryProtection)
            {
                using (LockOrderGuard.EnterPlayer(player.Gate))
                {
                    player.ShieldUntilMs = nowMs + effectDurationMs;
                    player.NeedsWorldSync = true;
                }

                effect.TargetPlayerId = player.PlayerId;
            }

            foreach (var member in instance.Members.Values)
            {
                using (LockOrderGuard.EnterPlayer(member.Gate))
                {
                    if (member.JoinedWorld
                        && member.InteriorId == interiorId
                        && member.ActiveSession is not null
                        && Vector2.DistanceSquared(member.Position, casterPosition) <= _options.AoiRadiusPx * _options.AoiRadiusPx)
                    {
                        recipients.Add(member.ActiveSession);
                    }
                }
            }
        }

        if (killRatingAwards is not null)
        {
            foreach (var (playerId, displayName) in killRatingAwards)
            {
                await _duels.AddRatingAsync(playerId, displayName, killRatingDelta, ct).ConfigureAwait(false);
            }
        }

        if (killExperienceAwards is not null)
        {
            foreach (var award in killExperienceAwards)
            {
                await AwardProgressionExperienceAsync(
                    award.OnlinePlayer,
                    award.PlayerId,
                    award.AccountId,
                    award.Amount,
                    award.Key,
                    ct).ConfigureAwait(false);
            }
        }

        foreach (var recipient in recipients)
        {
            recipient.Enqueue(MessageType.SpellEffect, effect);
        }

        if (duelVictory is not null && duelWinner is not null && duelLoser is not null)
        {
            await SettleDuelAsync(duelVictory, duelWinner, duelLoser, ct).ConfigureAwait(false);
        }

        SendActionResult(session, player, requestId, request.InputSeq, true, ErrorCode.Unspecified,
            spell.EffectKey == "meditation" ? "Медитация началась: не двигайтесь 30 секунд." : string.Empty);
    }

    private async Task SettleDuelAsync(DuelState duel, PlayerRuntimeState winner, PlayerRuntimeState loser, CancellationToken ct)
    {
        using (LockOrderGuard.EnterPlayer(winner.Gate))
        {
            winner.HealthCurrent = winner.HealthMax;
            winner.NeedsWorldSync = true;
            winner.CheckpointDirty = true;
        }

        using (LockOrderGuard.EnterPlayer(loser.Gate))
        {
            loser.HealthCurrent = loser.HealthMax;
            loser.NeedsWorldSync = true;
            loser.CheckpointDirty = true;
        }

        var completion = await _duels.CompleteDuelAsync(duel.DuelId, winner.PlayerId, ct).ConfigureAwait(false);
        if (completion is null)
        {
            return;
        }

        var teleportLoser = false;
        using (LockOrderGuard.EnterPlayer(loser.Gate))
        {
            if (string.IsNullOrEmpty(loser.InteriorId))
            {
                var (loserChunkX, loserChunkY) = WorldMath.ChunkFromWorld(loser.Position.X, loser.Position.Y);
                if (WorldTopology.GetChunkKind(loserChunkX, loserChunkY) != WorldChunkKind.Village)
                {
                    loser.Position = WorldTopology.GetVillageSpawnPoint();
                    loser.InteriorId = string.Empty;
                    loser.SeatId = string.Empty;
                    loser.Velocity = Vector2.Zero;
                    loser.Moving = false;
                    loser.NeedsWorldSync = true;
                    loser.CheckpointDirty = true;
                    loser.ForceFullSnapshot = true;
                    teleportLoser = true;
                }
            }
        }

        if (teleportLoser)
        {
            simulation.ReleaseSeat(loser);
            simulation.MarkPlayerSpaceChanged(loser);
            simulation.SyncWorldState(loser, updateSafeState: true);
            simulation.BroadcastFullSnapshotNow(loser);
        }

        WalletDto? wallet = null;
        try
        {
            var grant = await economy.GrantAsync(
                winner.AccountId,
                new GrantRequestDto(DuelService.DuelRewardGalleons, 0, "duel_win", $"duel:{duel.DuelId}"),
                ct).ConfigureAwait(false);
            if (grant.Success)
            {
                wallet = grant.Wallet;
            }
            else
            {
                logger.LogWarning(
                    "Duel reward grant failed for winner {PlayerId} in duel {DuelId}: {ErrorCode} {Message}",
                    winner.PlayerId,
                    duel.DuelId,
                    grant.ErrorCode,
                    grant.Message);
                wallet = await TryGetDuelWalletAsync(winner, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Duel reward grant threw for winner {PlayerId} in duel {DuelId}",
                winner.PlayerId,
                duel.DuelId);
            wallet = await TryGetDuelWalletAsync(winner, ct).ConfigureAwait(false);
        }

        RealtimeSession? winnerSession;
        string winnerName;
        using (LockOrderGuard.EnterPlayer(winner.Gate))
        {
            winnerSession = winner.ActiveSession;
            winnerName = string.IsNullOrEmpty(winner.DisplayName) ? completion.WinnerName : winner.DisplayName;
        }

        RealtimeSession? loserSession;
        string loserName;
        using (LockOrderGuard.EnterPlayer(loser.Gate))
        {
            loserSession = loser.ActiveSession;
            loserName = string.IsNullOrEmpty(loser.DisplayName) ? completion.LoserName : loser.DisplayName;
        }

        winnerSession?.Enqueue(MessageType.DuelEvent, new DuelEvent
        {
            Kind = DuelEventKind.Ended,
            DuelId = duel.DuelId,
            OpponentPlayerId = completion.LoserId,
            OpponentDisplayName = loserName,
            WinnerPlayerId = completion.WinnerId,
            WinnerDisplayName = completion.WinnerName,
            LoserPlayerId = completion.LoserId,
            LoserDisplayName = completion.LoserName,
            GalleonsReward = DuelService.DuelRewardGalleons,
            RatingDelta = completion.WinnerDelta,
            YourRating = completion.WinnerRating,
            Message = "Победа в дуэли! +5 галлеонов, рейтинг +25.",
        });

        loserSession?.Enqueue(MessageType.DuelEvent, new DuelEvent
        {
            Kind = DuelEventKind.Ended,
            DuelId = duel.DuelId,
            OpponentPlayerId = completion.WinnerId,
            OpponentDisplayName = winnerName,
            WinnerPlayerId = completion.WinnerId,
            WinnerDisplayName = completion.WinnerName,
            LoserPlayerId = completion.LoserId,
            LoserDisplayName = completion.LoserName,
            GalleonsReward = DuelService.DuelRewardGalleons,
            RatingDelta = completion.LoserDelta,
            YourRating = completion.LoserRating,
            Message = "Дуэль проиграна. Здоровье восстановлено.",
        });

        if (wallet is not null)
        {
            winnerSession?.Enqueue(MessageType.WalletBalance, wallet.ToProto(clock.CurrentTick));
        }

        var winnerLeaderboard = await _duels.BuildLeaderboardAsync(winner.PlayerId, winnerName, ct).ConfigureAwait(false);
        var loserLeaderboard = await _duels.BuildLeaderboardAsync(loser.PlayerId, loserName, ct).ConfigureAwait(false);
        winnerSession?.Enqueue(MessageType.DuelLeaderboard, winnerLeaderboard);
        loserSession?.Enqueue(MessageType.DuelLeaderboard, loserLeaderboard);

        await AwardProgressionExperienceAsync(
            winner,
            winner.PlayerId,
            winner.AccountId,
            ProgressionRules.DuelWinnerExperience,
            $"duel:{duel.DuelId}:winner",
            ct).ConfigureAwait(false);
        await AwardProgressionExperienceAsync(
            loser,
            loser.PlayerId,
            loser.AccountId,
            ProgressionRules.DuelLoserExperience,
            $"duel:{duel.DuelId}:loser",
            ct).ConfigureAwait(false);

        logger.LogInformation(
            "Duel {DuelId} ended: winner {WinnerId}, loser {LoserId}, rating delta {RatingDelta}",
            duel.DuelId,
            completion.WinnerId,
            completion.LoserId,
            completion.WinnerDelta);
    }

    private async Task<WalletDto?> TryGetDuelWalletAsync(PlayerRuntimeState player, CancellationToken ct)
    {
        try
        {
            return await economy.GetWalletAsync(player.AccountId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to load wallet for player {PlayerId} after duel", player.PlayerId);
            return null;
        }
    }

    private async Task HandleSelectProgressionSpellAsync(
        RealtimeSession session,
        PlayerRuntimeState player,
        SelectProgressionSpell request,
        string requestId,
        CancellationToken ct)
    {
        if (progression is null)
        {
            SendError(session, ErrorCode.Internal, "Progression service is unavailable.", requestId);
            return;
        }

        ProgressionSelectionResult result;
        try
        {
            result = await progression.SelectSpellAsync(session.AccountId, request.OfferId, request.SpellId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Progression spell selection failed for player {PlayerId}", player.PlayerId);
            SendError(session, ErrorCode.Internal, "Failed to select progression spell.", requestId);
            return;
        }

        if (!result.Success || result.State is null)
        {
            SendError(session, result.ErrorCode, result.Message ?? "Failed to select progression spell.", requestId);
            return;
        }

        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            player.Level = result.State.Level;
            player.NeedsWorldSync = true;
        }

        session.Enqueue(MessageType.ProgressionState, result.State.ToProto(), requestId);
        await SendMagicStateAsync(session, player, ct).ConfigureAwait(false);
    }

    private async Task AwardProgressionExperienceAsync(
        PlayerRuntimeState? onlinePlayer,
        string playerId,
        Guid accountId,
        long amount,
        string idempotencyKey,
        CancellationToken ct)
    {
        if (progression is null || amount <= 0)
        {
            return;
        }

        if (accountId == Guid.Empty)
        {
            accountId = onlinePlayer?.AccountId ?? (Guid.TryParse(playerId, out var parsedAccountId) ? parsedAccountId : Guid.Empty);
        }

        if (accountId == Guid.Empty)
        {
            logger.LogWarning(
                "Skipping progression award {IdempotencyKey}: player {PlayerId} has no account id.",
                idempotencyKey,
                playerId);
            return;
        }

        ProgressionAwardResult result;
        try
        {
            result = await progression.AwardExperienceAsync(accountId, amount, idempotencyKey, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Progression award {IdempotencyKey} failed for player {PlayerId}",
                idempotencyKey,
                playerId);
            return;
        }

        if (!result.Success || result.State is null)
        {
            logger.LogWarning(
                "Progression award {IdempotencyKey} failed for player {PlayerId}: {ErrorCode} {Message}",
                idempotencyKey,
                playerId,
                result.ErrorCode,
                result.Message);
            return;
        }

        onlinePlayer ??= simulation.GetPlayer(playerId);
        if (onlinePlayer is null && !string.IsNullOrEmpty(playerId) && accountId != Guid.Empty)
        {
            onlinePlayer = simulation.GetPlayer(accountId.ToString("D"));
        }

        if (onlinePlayer is null)
        {
            // Offline contributors are persisted and load progression on next join.
            return;
        }

        var leveledUp = false;
        RealtimeSession? activeSession;
        using (LockOrderGuard.EnterPlayer(onlinePlayer.Gate))
        {
            leveledUp = result.State.Level > onlinePlayer.Level;
            onlinePlayer.Level = result.State.Level;
            onlinePlayer.NeedsWorldSync = true;
            activeSession = onlinePlayer.ActiveSession;
        }

        activeSession?.Enqueue(MessageType.ProgressionState, result.State.ToProto());

        if (!leveledUp)
        {
            return;
        }

        try
        {
            var mana = await economy.GetManaAsync(onlinePlayer.AccountId, ct).ConfigureAwait(false);
            RealtimeSession? sessionAfterRefresh;
            using (LockOrderGuard.EnterPlayer(onlinePlayer.Gate))
            {
                ApplyPlayerMana(onlinePlayer, mana);
                sessionAfterRefresh = onlinePlayer.ActiveSession;
            }

            sessionAfterRefresh?.Enqueue(MessageType.ManaState, mana.ToProto());
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Failed to refresh mana after level up for player {PlayerId}",
                onlinePlayer.PlayerId);
        }
    }

    private async Task SendMagicStateAsync(RealtimeSession session, PlayerRuntimeState player, CancellationToken ct)
    {
        var inventory = await economy.GetInventoryAsync(player.AccountId, ct).ConfigureAwait(false);
        var mana = await economy.GetManaAsync(player.AccountId, ct).ConfigureAwait(false);
        var state = MagicCatalog.BuildMagicState(inventory, mana);
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            player.MagicItems.Clear();
            player.MagicItems.UnionWith(inventory.Where(x => x.Quantity > 0).Select(x => x.ItemId));
            player.ActiveWandId = state.ActiveWandId;
            player.Appearance.WandId = state.ActiveWandId;
            player.NeedsWorldSync = true;
            ApplyPlayerMana(player, mana);
        }

        session.Enqueue(MessageType.MagicState, state);
    }

    private static void ApplyPlayerMana(PlayerRuntimeState player, ManaStateDto mana)
    {
        player.ManaCurrent = mana.CurrentMana;
        player.ManaMax = mana.MaxMana;
        player.ManaRegenerationPercentPerMinute = mana.RegenerationPercentPerMinute;
    }

    private void HandleClearSnow(RealtimeSession session, PlayerRuntimeState player, ClearSnow request, string requestId)
    {
        var nowMs = timeProvider.GetUtcNow().ToUnixTimeMilliseconds();
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            if (!request.Active)
            {
                player.ActiveClearSnow = null;
                SendActionResult(session, player, requestId, request.InputSeq, true, ErrorCode.Unspecified, string.Empty);
                return;
            }

            if (!string.IsNullOrEmpty(player.InteriorId))
            {
                SendActionResult(session, player, requestId, request.InputSeq, false, ErrorCode.PermissionDenied, "Нельзя расчищать снег в помещении.");
                return;
            }

            if (!WorldMath.IsInsideChunkLocal(request.Tile.X, request.Tile.Y)
                || !WorldTopology.IsPlayableChunk(request.ChunkX, request.ChunkY))
            {
                SendActionResult(session, player, requestId, request.InputSeq, false, ErrorCode.InvalidPayload, "Плитка должна находиться в текущем районе.");
                return;
            }

            var chunk = chunkCache.GetBaseChunk(request.ChunkX, request.ChunkY);
            if (!SnowRules.IsSnowEligibleTile(chunk, request.Tile.X, request.Tile.Y))
            {
                SendActionResult(session, player, requestId, request.InputSeq, false, ErrorCode.InvalidPayload, "Эту плитку нельзя расчистить.");
                return;
            }

            if (chunkCache.ResolveSnowState(request.ChunkX, request.ChunkY, request.Tile.X, request.Tile.Y, nowMs) != SnowTileState.Deep)
            {
                SendActionResult(session, player, requestId, request.InputSeq, false, ErrorCode.Conflict, "Снег на этой плитке уже расчищен.");
                return;
            }

            var center = SimulationBackgroundService.GetTileCenter(request.ChunkX, request.ChunkY, request.Tile.X, request.Tile.Y);
            if (Vector2.Distance(player.Position, center) > _options.SnowClearRangePx)
            {
                SendActionResult(session, player, requestId, request.InputSeq, false, ErrorCode.PermissionDenied, "Подойдите ближе к сугробу.");
                return;
            }

            if (player.ActiveClearSnow is { } existing
                && existing.ChunkX == request.ChunkX
                && existing.ChunkY == request.ChunkY
                && existing.LocalX == request.Tile.X
                && existing.LocalY == request.Tile.Y)
            {
                SendActionResult(session, player, requestId, request.InputSeq, true, ErrorCode.Unspecified, string.Empty);
                return;
            }

            player.ActiveClearSnow = new ClearSnowHold(request.ChunkX, request.ChunkY, request.Tile.X, request.Tile.Y, nowMs, request.InputSeq);
        }

        SendActionResult(session, player, requestId, request.InputSeq, true, ErrorCode.Unspecified, string.Empty);
    }

    private async Task HandleChunkRequestAsync(RealtimeSession session, PlayerRuntimeState player, ChunkRequest request, string requestId, CancellationToken ct)
    {
        Vector2 position;
        string instanceId;
        string interiorId;
        DistrictKey district;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            position = player.Position;
            instanceId = player.InstanceId;
            interiorId = player.InteriorId;
            district = player.District;
        }

        var targetChunkX = request.ChunkX;
        var targetChunkY = request.ChunkY;
        if (!string.IsNullOrEmpty(interiorId))
        {
            if (!chunkCache.TryResolveInteriorChunkRequest(district, interiorId, request.ChunkX, request.ChunkY, out targetChunkX, out targetChunkY))
            {
                SendError(session, ErrorCode.PermissionDenied, "Only the owning building chunk can be requested from inside an interior.", requestId);
                return;
            }
        }
        else
        {
            var (playerCx, playerCy) = WorldMath.ChunkFromWorld(position.X, position.Y);
            if (Math.Abs((long)request.ChunkX - playerCx) > 8L || Math.Abs((long)request.ChunkY - playerCy) > 8L)
            {
                SendError(session, ErrorCode.PermissionDenied, "Chunk request is too far from the player.", requestId);
                return;
            }
        }

        if (!WorldTopology.IsPlayableChunk(targetChunkX, targetChunkY))
        {
            SendError(session, ErrorCode.PermissionDenied, "Chunk is outside the playable world ring.", requestId);
            return;
        }

        if (!simulation.HasOccupiedSeats(instanceId))
        {
            var cachedPayload = await chunkCache.GetChunkPayloadAsync(targetChunkX, targetChunkY, ct).ConfigureAwait(false);
            session.EnqueuePreSerialized(MessageType.ChunkDescriptor, cachedPayload, requestId, maxBytes: _options.ChunkMaxEnvelopeBytes);
            return;
        }

        var chunk = await chunkCache.GetChunkWithSnowAsync(targetChunkX, targetChunkY, ct).ConfigureAwait(false);
        if (simulation.TryGetInstance(instanceId, out var instance))
        {
            using (LockOrderGuard.EnterInstance(instance.Gate))
            {
                foreach (var interior in chunk.Interiors)
                {
                    foreach (var seat in interior.Seats)
                    {
                        if (instance.SeatOccupants.TryGetValue(seat.SeatId, out var occupant))
                        {
                            seat.OccupiedByPlayerId = occupant;
                        }
                    }
                }
            }
        }

        session.Enqueue(MessageType.ChunkDescriptor, chunk, requestId, maxBytes: _options.ChunkMaxEnvelopeBytes);
    }

    private async Task HandlePurchaseAsync(RealtimeSession session, PlayerRuntimeState player, PurchaseRequest request, string requestId, CancellationToken ct)
    {
        var key = request.IdempotencyKey;
        if (string.IsNullOrWhiteSpace(key) && EconomyValidation.IsValidIdempotencyKey(requestId))
        {
            key = requestId;
        }

        var result = await economy.PurchaseAsync(player.AccountId, new PurchaseRequestDto(request.ItemId, request.Quantity, key), ct).ConfigureAwait(false);
        RecordPurchase(result);
        session.Enqueue(MessageType.PurchaseResult, result.ToProto(clock.CurrentTick), requestId);
        session.Enqueue(MessageType.WalletBalance, result.Wallet.ToProto(clock.CurrentTick));
        if (result.Success)
        {
            await SendMagicStateAsync(session, player, ct).ConfigureAwait(false);
        }
    }

    private async Task HandleMiniGameJoinAsync(RealtimeSession session, PlayerRuntimeState player, MiniGameJoin request, string requestId, CancellationToken ct)
    {
        if (!Enum.IsDefined(request.GameKind)
            || request.GameKind == MiniGameKind.Unspecified
            || request.TableId.Length > 64
            || request.IdempotencyKey.Length > 128)
        {
            SendMiniGameError(session, MiniGameErrorCode.InvalidRequest, "Неверный вид мини-игры, table_id или idempotency_key.", requestId);
            return;
        }

        if (!_miniGames.IsEnabled(request.GameKind))
        {
            SendMiniGameError(session, MiniGameErrorCode.FeatureDisabled, "Эта мини-игра отключена.", requestId);
            return;
        }

        if (!string.IsNullOrEmpty(request.TableId)
            && miniGameManager.GetMatchResult(request.TableId) is { } finished
            && finished.Scores.ContainsKey(player.PlayerId))
        {
            var rematch = miniGameManager.Rematch(player.PlayerId, request.TableId);
            if (!rematch.Success || rematch.State is null)
            {
                SendMiniGameError(session, rematch.ErrorCode, rematch.Message ?? "Не удалось создать реванш.", requestId);
                return;
            }

            SetPlayerMiniGame(player, rematch.State.MatchId, rematch.State.StateSeq);
            session.Enqueue(MessageType.MiniGameState, SimulationBackgroundService.ToProtoState(rematch.State, clock.CurrentTick), requestId);
            BroadcastMiniGameToParticipants(rematch.State);
            return;
        }

        var (vsNpc, deckSize, puzzleId) = ParseMiniGameTableOptions(request.GameKind, request.TableId);
        var joinRequest = new MiniGameJoinRequest(
            TableId: string.IsNullOrWhiteSpace(request.TableId) ? null : request.TableId,
            IdempotencyKey: string.IsNullOrWhiteSpace(request.IdempotencyKey) ? null : request.IdempotencyKey,
            DisplayName: session.DisplayName,
            VsNpc: vsNpc,
            DeckSize: deckSize,
            PuzzleId: puzzleId);

        var fee = _miniGames.For(request.GameKind).EntryFeeGalleons;
        var spendKey = BuildEntrySpendKey(player.PlayerId, request.GameKind, request.IdempotencyKey);
        var refundKey = BuildEntryRefundKey(spendKey);

        var entryLock = _miniGameEntryLocks[GetMiniGameEntryLockStripe(player.AccountId)];
        await entryLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (fee > 0
                && await economy.GetLedgerEntryByKeyAsync(player.AccountId, refundKey, ct).ConfigureAwait(false) is not null)
            {
                SendError(session, ErrorCode.IdempotencyConflict, "Этот ключ взноса уже вернул средства за предыдущую попытку; используйте новый idempotency key.", requestId);
                return;
            }

            var active = miniGameManager.GetActiveMatch(player.PlayerId);
            if (active is not null)
            {
                var isWaiting = string.Equals(ReadPhase(active.StateJson), "waiting", StringComparison.Ordinal);
                if (active.GameKind == request.GameKind)
                {
                    var rejoin = miniGameManager.Join(player.PlayerId, request.GameKind, joinRequest);
                    if (!rejoin.Success || rejoin.State is null)
                    {
                        SendMiniGameError(session, rejoin.ErrorCode, rejoin.Message ?? "Не удалось присоединиться.", requestId);
                        return;
                    }

                    SetPlayerMiniGame(player, rejoin.State.MatchId, rejoin.State.StateSeq);
                    session.Enqueue(MessageType.MiniGameState, SimulationBackgroundService.ToProtoState(rejoin.State, clock.CurrentTick), requestId);
                    return;
                }

                if (!isWaiting)
                {
                    SendMiniGameError(session, MiniGameErrorCode.AlreadyInMatch, "Игрок уже участвует в другом активном матче.", requestId);
                    return;
                }

                var cancelled = miniGameManager.CancelWaiting(player.PlayerId, active.MatchId);
                if (cancelled is not null && miniGameManager.GetMatchResult(cancelled.MatchId) is { } cancelledCompletion)
                {
                    await RefundCancelledEntryAsync(player.AccountId, cancelledCompletion, ct).ConfigureAwait(false);
                }
            }

            SpendResultDto spend;
            if (fee > 0)
            {
                spend = await economy.SpendAsync(
                    player.AccountId,
                    new SpendRequestDto(fee, "minigame_entry", spendKey, request.GameKind.ToString()),
                    ct).ConfigureAwait(false);
                if (!spend.Success)
                {
                    metrics.MiniGameEntries.Add(1, new KeyValuePair<string, object?>("outcome", spend.ErrorCode.ToString()));
                    SendError(session, spend.ErrorCode, spend.Message ?? "Не удалось оплатить взнос за мини-игру.", requestId);
                    return;
                }

                if (spend.IsReplay
                    && await economy.GetLedgerEntryByKeyAsync(player.AccountId, refundKey, ct).ConfigureAwait(false) is not null)
                {
                    SendError(session, ErrorCode.IdempotencyConflict, "Этот ключ взноса уже вернул средства за предыдущую попытку; используйте новый idempotency key.", requestId);
                    return;
                }
            }
            else
            {
                spend = new SpendResultDto(true, ErrorCode.Unspecified, 0, await economy.GetWalletAsync(player.AccountId, ct).ConfigureAwait(false), null);
            }

            MiniGameJoinResult joined;
            try
            {
                joined = miniGameManager.Join(
                    player.PlayerId,
                    request.GameKind,
                    joinRequest with { EntrySpendKey = fee > 0 ? spendKey : null, EntryFeeGalleons = fee });
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "MiniGame Join threw for player {PlayerId} kind {GameKind}", player.PlayerId, request.GameKind);
                joined = MiniGameJoinResult.Fail(MiniGameErrorCode.InvalidRequest, "Не удалось начать мини-игру.");
            }

            if (!joined.Success || joined.State is null)
            {
                if (fee > 0)
                {
                    await RefundEntryAsync(player.AccountId, spend.GalleonsSpent > 0 ? spend.GalleonsSpent : fee, refundKey, ct).ConfigureAwait(false);
                }

                SendMiniGameError(session, joined.ErrorCode, joined.Message ?? "Не удалось начать мини-игру.", requestId);
                return;
            }

            if (joined.Entry is { Waived: true, IsRematch: false } && spend is { GalleonsSpent: > 0, IsReplay: false })
            {
                await RefundEntryAsync(player.AccountId, spend.GalleonsSpent, refundKey, ct).ConfigureAwait(false);
                spend = spend with
                {
                    GalleonsSpent = 0,
                    Wallet = await economy.GetWalletAsync(player.AccountId, ct).ConfigureAwait(false),
                };
            }

            metrics.MiniGameEntries.Add(1, new KeyValuePair<string, object?>("outcome", fee > 0 ? "charged" : "free"));
            SetPlayerMiniGame(player, joined.State.MatchId, joined.State.StateSeq);
            session.Enqueue(MessageType.MiniGameState, SimulationBackgroundService.ToProtoState(joined.State, clock.CurrentTick), requestId);
            session.Enqueue(MessageType.WalletBalance, spend.Wallet.ToProto(clock.CurrentTick));
            BroadcastMiniGameToParticipants(joined.State);
        }
        finally
        {
            entryLock.Release();
        }
    }

    private async Task HandleMiniGameCommandAsync(RealtimeSession session, PlayerRuntimeState player, MiniGameCommand request, string requestId)
    {
        if (string.IsNullOrWhiteSpace(request.MatchId)
            || request.MatchId.Length > 64
            || request.CommandSeq == 0
            || string.IsNullOrWhiteSpace(request.CommandJson)
            || request.CommandJson.Length > 16 * 1024)
        {
            SendMiniGameError(session, MiniGameErrorCode.InvalidRequest, "Неверный match_id, command_seq или command_json (максимум 16 KiB).", requestId);
            return;
        }

        if (MiniGameJson.TryParseCommand(request.CommandJson, out var commandDoc))
        {
            using (commandDoc)
            {
                if (MiniGameJson.TryGetString(commandDoc!.RootElement, "type", out var actionType)
                    && string.Equals(actionType, "rematch", StringComparison.OrdinalIgnoreCase))
                {
                    var rematch = miniGameManager.Rematch(player.PlayerId, request.MatchId);
                    if (!rematch.Success || rematch.State is null)
                    {
                        SendMiniGameError(session, rematch.ErrorCode, rematch.Message ?? "Не удалось создать реванш.", requestId);
                        return;
                    }

                    SetPlayerMiniGame(player, rematch.State.MatchId, rematch.State.StateSeq);
                    session.Enqueue(MessageType.MiniGameState, SimulationBackgroundService.ToProtoState(rematch.State, clock.CurrentTick), requestId);
                    BroadcastMiniGameToParticipants(rematch.State);
                    return;
                }
            }
        }

        var result = miniGameManager.Command(player.PlayerId, request.MatchId, request.CommandSeq, request.CommandJson);
        if (!result.Accepted)
        {
            SendMiniGameError(session, result.ErrorCode, result.Message ?? "Команда отклонена.", requestId);
            return;
        }

        if (result.Completion is { Reason: "cancelled" } cancelled)
        {
            await RefundCancelledEntryAsync(player.AccountId, cancelled, CancellationToken.None).ConfigureAwait(false);
        }

        if (result.State is not null)
        {
            SetPlayerMiniGame(player, result.State.MatchId, result.State.StateSeq);
            session.Enqueue(MessageType.MiniGameState, SimulationBackgroundService.ToProtoState(result.State, clock.CurrentTick), requestId);
            BroadcastMiniGameToParticipants(result.State, exceptPlayerId: player.PlayerId);
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    private async Task RefundCancelledEntryAsync(Guid accountId, MiniGameCompletion completion, CancellationToken ct)
    {
        if (completion.EntryRefunds is null)
        {
            return;
        }

        foreach (var refund in completion.EntryRefunds)
        {
            if (!Guid.TryParse(refund.PlayerId, out var refundAccountId) || refundAccountId != accountId)
            {
                continue;
            }

            await RefundEntryAsync(accountId, refund.AmountGalleons, BuildEntryRefundKey(refund.SpendKey), ct).ConfigureAwait(false);
        }
    }

    private async Task RefundEntryAsync(Guid accountId, long amountGalleons, string refundKey, CancellationToken ct)
    {
        if (amountGalleons <= 0)
        {
            return;
        }

        if (await economy.GetLedgerEntryByKeyAsync(accountId, refundKey, ct).ConfigureAwait(false) is not null)
        {
            return;
        }

        var refund = await economy.GrantAsync(
            accountId,
            new GrantRequestDto(amountGalleons, 0, "minigame_entry_refund", refundKey),
            ct).ConfigureAwait(false);
        if (refund.Success)
        {
            metrics.MiniGameEntries.Add(1, new KeyValuePair<string, object?>("outcome", "refunded"));
        }
        else
        {
            logger.LogWarning("MiniGame entry refund {RefundKey} for account {AccountId} failed: {ErrorCode}", refundKey, accountId, refund.ErrorCode);
        }
    }

    private static string BuildEntryRefundKey(string spendKey) => $"refund:{spendKey}";

    private static SemaphoreSlim[] CreateMiniGameEntryLocks()
    {
        var locks = new SemaphoreSlim[MiniGameEntryLockStripes];
        for (var i = 0; i < locks.Length; i++)
        {
            locks[i] = new SemaphoreSlim(1, 1);
        }

        return locks;
    }

    internal static int GetMiniGameEntryLockStripe(Guid accountId)
    {
        Span<byte> bytes = stackalloc byte[16];
        accountId.TryWriteBytes(bytes);
        // FNV-1a over the 16 GUID bytes is deterministic across processes (unlike Guid.GetHashCode)
        // and maps every account to a fixed stripe, bounding lock memory to 64 semaphores.
        uint hash = 2166136261u;
        foreach (var b in bytes)
        {
            hash ^= b;
            hash *= 16777619u;
        }

        return (int)(hash % MiniGameEntryLockStripes);
    }

    private static string? ReadPhase(string stateJson)
    {
        if (MiniGameJson.TryParseCommand(stateJson, out var doc))
        {
            using (doc)
            {
                return MiniGameJson.TryGetString(doc!.RootElement, "phase", out var phase) ? phase : null;
            }
        }

        return null;
    }

    private void BroadcastMiniGameToParticipants(MiniGameStateSnapshot state, string? exceptPlayerId = null)
    {
        foreach (var participantId in state.PlayerIds)
        {
            if (participantId == exceptPlayerId || participantId.StartsWith("npc:", StringComparison.Ordinal))
            {
                continue;
            }

            if (simulation.GetPlayer(participantId) is { } participant)
            {
                RealtimeSession? session;
                using (LockOrderGuard.EnterPlayer(participant.Gate))
                {
                    participant.ActiveMiniGameMatchId = state.MatchId;
                    participant.LastMiniGameStateSeq = state.StateSeq;
                    session = participant.ActiveSession;
                }

                if (session is null)
                {
                    continue;
                }

                var personalized = miniGameManager.GetPersonalizedState(participantId, state.MatchId);
                if (personalized is not null)
                {
                    using (LockOrderGuard.EnterPlayer(participant.Gate))
                    {
                        participant.LastMiniGameStateSeq = personalized.StateSeq;
                    }

                    session.Enqueue(MessageType.MiniGameState, SimulationBackgroundService.ToProtoState(personalized, clock.CurrentTick));
                }
            }
        }
    }

    private static void SetPlayerMiniGame(PlayerRuntimeState player, string matchId, ulong stateSeq)
    {
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            player.ActiveMiniGameMatchId = matchId;
            player.LastMiniGameStateSeq = stateSeq;
            player.LastFinalizedMiniGameMatchId = null;
        }
    }

    private bool TryGetNearbyNpc(PlayerRuntimeState player, string npcId, [NotNullWhen(true)] out NpcDescriptor? npc)
    {
        Vector2 position;
        string interiorId;
        DistrictKey district;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            position = player.Position;
            interiorId = player.InteriorId;
            district = player.District;
        }

        npc = string.IsNullOrEmpty(interiorId)
            ? chunkCache.FindOutdoorNpc(position, npcId)
            : chunkCache.FindInterior(district, interiorId)?.Npcs.FirstOrDefault(n => n.NpcId == npcId);
        return npc is not null
            && Vector2.Distance(position, new Vector2(npc.Position.X, npc.Position.Y)) <= _options.InteractionRangePx;
    }

    private bool IsNearNpcWithRole(PlayerRuntimeState player, string npcId, params string[] roles)
    {
        Vector2 position;
        string interiorId;
        DistrictKey district;
        using (LockOrderGuard.EnterPlayer(player.Gate))
        {
            position = player.Position;
            interiorId = player.InteriorId;
            district = player.District;
        }

        NpcDescriptor? npc;
        if (string.IsNullOrEmpty(interiorId))
        {
            npc = chunkCache.FindOutdoorNpc(position, npcId);
        }
        else
        {
            npc = chunkCache.FindInterior(district, interiorId)?.Npcs.FirstOrDefault(n => n.NpcId == npcId);
        }

        return npc is not null
            && roles.Contains(npc.Role, StringComparer.Ordinal)
            && Vector2.Distance(position, new Vector2(npc.Position.X, npc.Position.Y)) <= _options.InteractionRangePx;
    }

    private void RecordPurchase(PurchaseResultDto result) =>
        metrics.Purchases.Add(1, new KeyValuePair<string, object?>("outcome", result.Success ? (result.IsReplay ? "replay" : "success") : result.ErrorCode.ToString()));

    private static (bool VsNpc, int? DeckSize, string? PuzzleId) ParseMiniGameTableOptions(MiniGameKind kind, string tableId)
    {
        if (kind == MiniGameKind.ExplodingSnap)
        {
            if (string.Equals(tableId, "npc", StringComparison.OrdinalIgnoreCase))
            {
                return (true, 12, null);
            }

            if (tableId.StartsWith("npc:", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(tableId.AsSpan(4), out var deck)
                && deck is 12 or 16)
            {
                return (true, deck, null);
            }
        }

        if (kind == MiniGameKind.WizardChess
            && tableId.StartsWith("puzzle:", StringComparison.OrdinalIgnoreCase)
            && tableId.Length > "puzzle:".Length)
        {
            return (false, null, tableId["puzzle:".Length..]);
        }

        return (false, null, null);
    }

    private static string BuildEntrySpendKey(string playerId, MiniGameKind kind, string clientKey)
    {
        if (string.IsNullOrWhiteSpace(clientKey))
        {
            return $"mg-entry:{kind}:{Guid.NewGuid():N}";
        }

        var raw = $"mg-entry:{kind}:{clientKey}";
        if (raw.Length <= EconomyValidation.MaxIdempotencyKeyLength)
        {
            return raw;
        }

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(clientKey)));
        return $"mg-entry:{kind}:{hash}";
    }

    private static void SendMiniGameError(RealtimeSession session, MiniGameErrorCode code, string message, string requestId)
    {
        var mapped = code switch
        {
            MiniGameErrorCode.FeatureDisabled or MiniGameErrorCode.NotParticipant => ErrorCode.PermissionDenied,
            MiniGameErrorCode.MatchNotFound => ErrorCode.NotFound,
            MiniGameErrorCode.AlreadyInMatch
                or MiniGameErrorCode.MatchFull
                or MiniGameErrorCode.MatchNotActive
                or MiniGameErrorCode.MatchAlreadyFinished
                or MiniGameErrorCode.RematchNotAvailable
                or MiniGameErrorCode.DuplicateOrOutOfOrderSeq
                or MiniGameErrorCode.OutOfTurn => ErrorCode.Conflict,
            _ => ErrorCode.InvalidPayload,
        };
        SendError(session, mapped, message, requestId);
    }

    private static void SendError(RealtimeSession session, ErrorCode code, string message, string requestId) =>
        session.Enqueue(MessageType.Error, new Error
        {
            Code = code,
            Message = message,
            Fatal = false,
            RequestId = requestId,
        }, requestId);

    private static void SendFatalError(RealtimeSession session, ErrorCode code, string message, string requestId)
    {
        session.Enqueue(MessageType.Error, new Error
        {
            Code = code,
            Message = message,
            Fatal = true,
            RequestId = requestId,
            MinProtocolVersion = ProtocolConstants.CurrentProtocolVersion,
            MaxProtocolVersion = ProtocolConstants.CurrentProtocolVersion,
        }, requestId);
        session.InitiateClose(System.Net.WebSockets.WebSocketCloseStatus.PolicyViolation, code.ToString());
    }

    private static void SendActionResult(
        RealtimeSession session,
        PlayerRuntimeState player,
        string requestId,
        ulong inputSeq,
        bool success,
        ErrorCode errorCode,
        string message,
        WalletBalance? wallet = null) =>
        session.Enqueue(MessageType.ActionResult, new ActionResult
        {
            RequestId = requestId,
            InputSeq = inputSeq,
            Success = success,
            ErrorCode = errorCode,
            Message = message,
            Wallet = wallet,
        }, requestId);

    private static Vector2? CardinalVector(Direction direction) => direction switch
    {
        Direction.Down => new Vector2(0f, 1f),
        Direction.Up => new Vector2(0f, -1f),
        Direction.Left => new Vector2(-1f, 0f),
        Direction.Right => new Vector2(1f, 0f),
        _ => null,
    };

    private bool TryParse<T>(RealtimeSession session, Envelope envelope, MessageParser<T> parser, [NotNullWhen(true)] out T? message) where T : class, IMessage<T>
    {
        message = null;
        if (envelope.Payload.Length > _options.MaxEnvelopeBytes)
        {
            SendError(session, ErrorCode.PayloadTooLarge, "Payload exceeds maximum envelope size.", envelope.RequestId);
            return false;
        }

        try
        {
            message = parser.ParseFrom(envelope.Payload);
            return true;
        }
        catch (InvalidProtocolBufferException)
        {
            SendError(session, ErrorCode.InvalidPayload, $"Malformed protobuf payload for {envelope.Type}.", envelope.RequestId);
            return false;
        }
    }
}
