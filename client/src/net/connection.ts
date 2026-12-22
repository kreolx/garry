import {
  ActionResult,
  CastSpell,
  ChunkDescriptor,
  ChunkRequest,
  ClearSnow,
  ClientHello,
  Direction,
  DuelChallenge,
  DuelEvent,
  DuelLeaderboard,
  DuelLeaderboardRequest,
  DuelResponse,
  EnterDoor,
  Error as ProtocolError,
  ErrorCode,
  ExitInterior,
  InputCommand,
  InstanceAssigned,
  InteractionKind,
  InteractionRequest,
  JoinWorld,
  MagicState,
  ManaState,
  MessageType,
  MiniGameCommand,
  MiniGameEnd,
  MiniGameJoin,
  MiniGameKind,
  MiniGameState,
  Ping,
  Pong,
  ProgressionState,
  PurchaseRequest,
  PurchaseResult,
  ResyncRequest,
  SelectProgressionSpell,
  ShopCatalog,
  Snapshot,
  SnapshotAck,
  SpellEffect,
  ThrowSnowball,
  TransferBegin,
  TransferComplete,
  Vec2,
  WalletBalance,
  Welcome,
} from '../generated/game';
import { CLIENT_BUILD, HEARTBEAT_INTERVAL_MS, HEARTBEAT_TIMEOUT_MS, PROTOCOL_VERSION } from '../config';
import { ChunkCache } from '../game/chunkCache';
import { ExplorationTracker } from '../game/exploration';
import { LocalPredictor } from '../game/prediction';
import { SnapshotInterpolator } from '../game/interpolation';
import { worldStore } from '../game/worldStore';
import { vec2OrZero } from '../game/math';
import { resolveOutdoorPosition } from '../game/worldTopology';
import { isDownedPlayerState } from '../game/survival';
import {
  createId,
  decodeEnvelope,
  encodeEnvelope,
  ProtocolDecodeError,
  toUint64,
  uint64ToSafeNumber,
} from './protocol';
import { computeReconnectDelayMs } from './backoff';

export type SessionProbeResult = 'ok' | 'unauthorized' | 'unknown';

export interface ConnectOptions {
  preferredInstanceId?: string;
  sessionToken?: string;
  endpointUrl?: string;
  sessionProbe?: () => Promise<SessionProbeResult>;
}

interface PendingPing {
  sentAt: number;
  nonce: bigint;
}

interface PendingRequest<T> {
  resolve: (value: T) => void;
  reject: (reason: Error) => void;
  timer: ReturnType<typeof setTimeout>;
}

export class RealtimeError extends Error {
  readonly code: ErrorCode;
  readonly fatal: boolean;
  readonly retryable: boolean;

  constructor(code: ErrorCode, message: string, fatal = false, retryable = false) {
    super(message);
    this.name = 'RealtimeError';
    this.code = code;
    this.fatal = fatal;
    this.retryable = retryable || code === ErrorCode.RATE_LIMITED;
  }
}

interface PendingMiniGameJoin {
  gameKind: MiniGameKind;
  tableId: string;
  createdAtMs: number;
  resolve: (state: MiniGameState) => void;
  reject: (reason: Error) => void;
  timer: ReturnType<typeof setTimeout>;
}

const REQUEST_TIMEOUT_MS = 12_000;
export const SESSION_PROBE_TIMEOUT_MS = 3_000;
export const SOCKET_HANDSHAKE_TIMEOUT_MS = 10_000;
const REPLACED_CLOSE_REASON = 'Replaced by a newer connection';

export class RealtimeClient {
  readonly chunkCache = new ChunkCache();
  readonly exploration = new ExplorationTracker();
  readonly predictor = new LocalPredictor((position, previous) => resolveOutdoorPosition(previous, position));
  readonly interpolator = new SnapshotInterpolator();

  private socket: WebSocket | null = null;
  private manuallyClosed = false;
  private fatalStopped = false;
  private hasConnected = false;
  private reconnectAttempt = 0;
  private reconnectTimer: ReturnType<typeof setTimeout> | null = null;
  private handshakeTimer: ReturnType<typeof setTimeout> | null = null;
  private heartbeatTimer: ReturnType<typeof setInterval> | null = null;
  private lastMessageAt = 0;
  private outgoingSequence = 1n;
  private nextPingNonce = 1n;
  private readonly pendingPings = new Map<bigint, PendingPing>();
  private readonly pendingRequests = new Map<string, PendingRequest<unknown>>();
  private readonly pendingMiniGameJoins = new Map<string, PendingMiniGameJoin>();
  private connectOptions: ConnectOptions = {};
  private welcomed = false;
  private worldReady = false;
  private lastSnapshotAckTick = 0n;
  private lastAppliedSnapshotTick = 0n;
  private awaitingFullSnapshot = false;
  private worldResetPending = false;
  private pendingTransferComplete: { transferId: string; fencingSessionId: bigint } | null = null;

  constructor() {
    if (typeof document !== 'undefined' && typeof document.addEventListener === 'function') {
      document.addEventListener('visibilitychange', () => {
        if (document.hidden) return;
        if (this.socket && typeof WebSocket !== 'undefined' && this.socket.readyState === WebSocket.OPEN) {
          this.sendPing();
          return;
        }
        this.handleNetworkAvailable();
      });
    }
    if (typeof window !== 'undefined' && typeof window.addEventListener === 'function') {
      window.addEventListener('online', () => this.handleNetworkAvailable());
    }
  }

  get isConnected(): boolean {
    return this.socket?.readyState === WebSocket.OPEN && this.welcomed;
  }

  // Готовность мира к вводу: true только после InstanceAssigned текущего сокета.
  // worldStore.instance недостаточен — он переживает reconnect со старой сессии,
  // а между Welcome и InstanceAssigned предиктор ещё держит sequence от прошлой
  // сессии, которая уже сброшена сервером (reattach/handoff seq reset).
  get isWorldReady(): boolean {
    return this.worldReady;
  }

  get readyState(): number {
    return this.socket?.readyState ?? WebSocket.CLOSED;
  }

  get reconnectAttempts(): number {
    return this.reconnectAttempt;
  }

  connect(options: ConnectOptions = {}): void {
    this.connectOptions = { ...options };
    this.manuallyClosed = false;
    this.fatalStopped = false;
    this.hasConnected = true;
    this.reconnectAttempt = 0;
    this.lastAppliedSnapshotTick = 0n;
    this.awaitingFullSnapshot = false;
    this.clearReconnectTimer();
    this.openSocket();
  }

  disconnect(): void {
    this.manuallyClosed = true;
    this.clearReconnectTimer();
    this.clearHandshakeTimer();
    this.stopHeartbeat();
    this.worldReady = false;
    this.lastAppliedSnapshotTick = 0n;
    this.awaitingFullSnapshot = false;
    this.rejectAllPending(new RealtimeError(ErrorCode.UNAUTHENTICATED, 'Соединение закрыто клиентом.'));
    if (this.socket) {
      try {
        this.socket.close(1000, 'client disconnect');
      } catch {
        // ignore
      }
      this.socket = null;
    }
    this.welcomed = false;
    this.chunkCache.clear();
    this.interpolator.reset();
    worldStore.enemies.clear();
    worldStore.loot.clear();
    this.resetDuelState();
    worldStore.setStatus('idle', 'Отключено');
  }

  private handleNetworkAvailable(): void {
    if (!this.hasConnected || this.manuallyClosed || this.fatalStopped) return;
    if (typeof WebSocket === 'undefined') return;
    const state = this.socket?.readyState;
    if (state === WebSocket.OPEN || state === WebSocket.CONNECTING) return;
    const socketAbsentOrClosed = this.socket === null || state === WebSocket.CLOSED;
    if (this.reconnectTimer !== null || socketAbsentOrClosed) {
      this.clearReconnectTimer();
      this.openSocket();
    }
  }

  private openSocket(): void {
    if (this.fatalStopped) return;

    const previous = this.socket;
    this.socket = null;
    this.clearHandshakeTimer();
    this.stopHeartbeat();
    if (previous) {
      previous.onopen = null;
      previous.onmessage = null;
      previous.onerror = null;
      previous.onclose = null;
      try {
        previous.close(1000, 'reopen');
      } catch {
        // ignore
      }
    }

    const url = this.resolveEndpoint(this.connectOptions.endpointUrl);
    this.welcomed = false;
    this.worldReady = false;
    this.lastAppliedSnapshotTick = 0n;
    this.awaitingFullSnapshot = false;
    this.resetDuelState();
    worldStore.setStatus(
      this.reconnectAttempt > 0 ? 'reconnecting' : 'connecting',
      this.reconnectAttempt > 0
        ? `Переподключение (попытка ${this.reconnectAttempt + 1})…`
        : `Подключение к ${url}…`,
    );

    let socket: WebSocket;
    try {
      socket = new WebSocket(url);
    } catch (error) {
      worldStore.setStatus('error', `Не удалось открыть WebSocket: ${error instanceof Error ? error.message : String(error)}`);
      this.scheduleReconnect();
      return;
    }

    socket.binaryType = 'arraybuffer';
    this.socket = socket;
    this.startHandshakeTimer(socket);

    socket.onopen = () => {
      if (this.socket !== socket) return;
      this.lastMessageAt = performance.now();
      worldStore.setStatus('authenticating', 'Рукопожатие с сервером…');
      const hello = ClientHello.create({
        protocolVersion: PROTOCOL_VERSION,
        sessionToken: this.connectOptions.sessionToken ?? '',
        clientBuild: CLIENT_BUILD,
        deviceLabel: detectDeviceLabel(),
      });
      this.send(MessageType.CLIENT_HELLO, hello);
      this.startHeartbeat();
    };

    socket.onmessage = (event: MessageEvent) => {
      if (this.socket !== socket) return;
      this.lastMessageAt = performance.now();
      if (typeof event.data === 'string') {
        this.handleProtocolError(new ProtocolDecodeError('Expected binary protobuf frame, received text.'));
        return;
      }
      const buffer = event.data instanceof ArrayBuffer
        ? event.data
        : event.data instanceof Blob
          ? null
          : event.data as ArrayBuffer;
      if (buffer) {
        this.handleBinary(buffer);
      } else if (event.data instanceof Blob) {
        void event.data.arrayBuffer().then((buf) => {
          if (this.socket === socket) this.handleBinary(buf);
        });
      }
    };

    socket.onerror = () => {
      if (this.socket !== socket) return;
      if (worldStore.status !== 'error') {
        worldStore.setStatus('reconnecting', 'Ошибка сети. Проверьте, запущен ли сервер.');
      }
    };

    socket.onclose = (event) => {
      if (this.socket !== socket) return;
      this.clearHandshakeTimer();
      const wasWelcomed = this.welcomed;
      this.stopHeartbeat();
      this.welcomed = false;
      this.worldReady = false;
      this.rejectAllPending(new RealtimeError(ErrorCode.INTERNAL, 'Соединение с сервером прервано.', false, true));
      if (this.manuallyClosed) {
        worldStore.setStatus('idle', 'Соединение закрыто.');
        return;
      }
      if (this.fatalStopped) {
        return;
      }
      if (event.code === 1000 && event.reason === REPLACED_CLOSE_REASON) {
        this.manuallyClosed = true;
        worldStore.setStatus(
          'error',
          'Этот аккаунт подключился из другой вкладки. Чтобы вернуться в игру, обновите страницу.',
        );
        this.emitFatal(ErrorCode.CONFLICT, 'Сессия заменена подключением из другой вкладки.', true);
        return;
      }
      if (event.code === 4401 || event.code === 4001) {
        this.fatalStopped = true;
        worldStore.setStatus('error', 'Сессия не авторизована. Войдите заново.');
        this.emitFatal(ErrorCode.UNAUTHENTICATED, 'Требуется повторный вход.', true);
        return;
      }
      if (!wasWelcomed) {
        void this.probeSessionBeforeReconnect(socket);
        return;
      }
      this.scheduleReconnect();
    };
  }

  private async probeSessionBeforeReconnect(socket: WebSocket): Promise<void> {
    let result: SessionProbeResult = 'unknown';
    try {
      result = await (this.connectOptions.sessionProbe ?? defaultSessionProbe)();
    } catch {
      result = 'unknown';
    }
    if (this.socket !== socket || this.manuallyClosed || this.fatalStopped) return;
    if (result === 'unauthorized') {
      this.fatalStopped = true;
      this.clearReconnectTimer();
      worldStore.setStatus('error', 'Сессия не авторизована. Войдите заново.');
      this.emitFatal(ErrorCode.UNAUTHENTICATED, 'Требуется повторный вход.', true);
      return;
    }
    this.scheduleReconnect();
  }

  private resolveEndpoint(endpointUrl?: string): string {
    if (endpointUrl && /^wss?:\/\//i.test(endpointUrl)) {
      return endpointUrl;
    }
    if (endpointUrl && endpointUrl.startsWith('/')) {
      const proto = window.location.protocol === 'https:' ? 'wss:' : 'ws:';
      return `${proto}//${window.location.host}${endpointUrl}`;
    }
    const proto = window.location.protocol === 'https:' ? 'wss:' : 'ws:';
    return `${proto}//${window.location.host}/ws`;
  }

  private resetDuelState(): void {
    if (worldStore.duelChallenge) worldStore.setDuelChallenge(null);
    if (worldStore.activeDuel) worldStore.setActiveDuel(null);
  }

  private handleBinary(buffer: ArrayBuffer): void {
    let decoded;
    try {
      decoded = decodeEnvelope(buffer, Math.max(1_048_576, worldStore.maxEnvelopeBytes));
    } catch (error) {
      this.handleProtocolError(error);
      return;
    }

    switch (decoded.type) {
      case MessageType.WELCOME:
        this.onWelcome(decoded.payload as Welcome, decoded.serverTick);
        break;
      case MessageType.INSTANCE_ASSIGNED:
        this.onInstanceAssigned(decoded.payload as InstanceAssigned);
        break;
      case MessageType.SNAPSHOT:
        this.onSnapshot(decoded.payload as Snapshot, decoded.serverTick);
        break;
      case MessageType.CHUNK_DESCRIPTOR: {
        const chunk = decoded.payload as ChunkDescriptor;
        for (let i = 0; i < chunk.interiors.length; i += 1) {
          worldStore.registerInterior(chunk.interiors[i]);
        }
        const entry = this.chunkCache.put(chunk, performance.now(), this.interpolator.estimateServerUnixMs());
        worldStore.emit('chunk', entry);
        break;
      }
      case MessageType.SHOP_CATALOG: {
        const catalog = decoded.payload as ShopCatalog;
        worldStore.catalog = catalog.items;
        worldStore.catalogVersion = catalog.catalogVersion;
        worldStore.emit('catalog', catalog.items);
        break;
      }
      case MessageType.MAGIC_STATE:
        worldStore.setMagic(decoded.payload as MagicState);
        break;
      case MessageType.MANA_STATE:
        worldStore.setMana(decoded.payload as ManaState);
        break;
      case MessageType.PROGRESSION_STATE:
        worldStore.setProgression(decoded.payload as ProgressionState);
        break;
      case MessageType.SPELL_EFFECT:
        worldStore.addSpellEffect(decoded.payload as SpellEffect);
        break;
      case MessageType.WALLET_BALANCE:
        worldStore.updateWallet(decoded.payload as WalletBalance);
        break;
      case MessageType.PURCHASE_RESULT:
        this.onPurchaseResult(decoded.payload as PurchaseResult, decoded.requestId);
        break;
      case MessageType.ACTION_RESULT:
        this.onActionResult(decoded.payload as ActionResult, decoded.requestId);
        break;
      case MessageType.MINI_GAME_STATE:
        this.onMiniGameState(decoded.payload as MiniGameState, decoded.requestId);
        break;
      case MessageType.MINI_GAME_END:
        this.onMiniGameEnd(decoded.payload as MiniGameEnd);
        break;
      case MessageType.TRANSFER_BEGIN:
        this.onTransferBegin(decoded.payload as TransferBegin);
        break;
      case MessageType.DUEL_CHALLENGE:
        worldStore.setDuelChallenge(decoded.payload as DuelChallenge);
        break;
      case MessageType.DUEL_EVENT:
        worldStore.applyDuelEvent(decoded.payload as DuelEvent);
        break;
      case MessageType.DUEL_LEADERBOARD:
        worldStore.setDuelLeaderboard(decoded.payload as DuelLeaderboard);
        break;
      case MessageType.PING: {
        const ping = decoded.payload as Ping;
        this.send(MessageType.PONG, Pong.create({
          nonce: ping.nonce,
          serverTimeUnixMs: toUint64(Date.now()),
          serverTick: worldStore.serverTick,
        }));
        break;
      }
      case MessageType.PONG:
        this.onPong(decoded.payload as Pong);
        break;
      case MessageType.ERROR:
        this.onServerError(decoded.payload as ProtocolError);
        break;
      case MessageType.CLIENT_HELLO:
      case MessageType.JOIN_WORLD:
      case MessageType.INPUT_COMMAND:
      case MessageType.SNAPSHOT_ACK:
      case MessageType.ENTER_DOOR:
      case MessageType.EXIT_INTERIOR:
      case MessageType.INTERACTION_REQUEST:
      case MessageType.THROW_SNOWBALL:
      case MessageType.CAST_SPELL:
      case MessageType.CLEAR_SNOW:
      case MessageType.CHUNK_REQUEST:
      case MessageType.TRANSFER_COMPLETE:
      case MessageType.MINI_GAME_JOIN:
      case MessageType.MINI_GAME_COMMAND:
      case MessageType.PURCHASE_REQUEST:
      case MessageType.RESYNC_REQUEST:
      case MessageType.SELECT_PROGRESSION_SPELL:
      case MessageType.DUEL_RESPONSE:
      case MessageType.DUEL_LEADERBOARD_REQUEST:
      default:
        break;
    }
  }

  private onWelcome(welcome: Welcome, serverTick: bigint): void {
    if (welcome.protocolVersion !== PROTOCOL_VERSION) {
      this.emitFatal(
        ErrorCode.PROTOCOL_VERSION_MISMATCH,
        `Сервер использует протокол v${welcome.protocolVersion}, клиент — v${PROTOCOL_VERSION}.`,
        true,
      );
      this.disconnect();
      return;
    }

    this.clearHandshakeTimer();
    this.welcomed = true;
    const previousPlayerId = worldStore.playerId;
    worldStore.playerId = welcome.playerId;
    if (previousPlayerId && previousPlayerId !== welcome.playerId) {
      worldStore.selfState = null;
      worldStore.resetProgression();
    } else if (
      worldStore.progression
      && worldStore.progression.playerId
      && worldStore.progression.playerId !== welcome.playerId
    ) {
      worldStore.resetProgression();
    }
    worldStore.displayName = welcome.displayName;
    worldStore.fencingSessionId = welcome.fencingSessionId;
    worldStore.tickRateHz = welcome.tickRateHz || 20;
    worldStore.snapshotRateHz = welcome.snapshotRateHz || 10;
    worldStore.maxEnvelopeBytes = welcome.maxEnvelopeBytes || 65_536;
    this.interpolator.setTickRate(worldStore.tickRateHz);
    this.interpolator.syncClock(
      uint64ToSafeNumber(welcome.serverTimeUnixMs, 'serverTimeUnixMs'),
      serverTick,
      performance.now(),
      0,
    );

    worldStore.emit('welcome', { playerId: welcome.playerId, displayName: welcome.displayName });
    worldStore.setStatus('joining', 'Вход в зимний район…');

    // Свежий сокет обязан сначала войти в мир: сервер отклоняет любые команды до JoinWorld.
    const preferred = this.connectOptions.preferredInstanceId ?? worldStore.preferredInstanceId;
    this.sendJoinWorld(preferred);

    if (this.pendingTransferComplete) {
      this.send(MessageType.TRANSFER_COMPLETE, TransferComplete.create({
        transferId: this.pendingTransferComplete.transferId,
        fencingSessionId: this.pendingTransferComplete.fencingSessionId,
      }));
    }
  }

  private sendJoinWorld(preferredInstanceId: string): void {
    const join = JoinWorld.create({
      districtId: '',
      preferredInstanceId,
    });
    this.send(MessageType.JOIN_WORLD, join);
  }

  private onInstanceAssigned(assigned: InstanceAssigned): void {
    const info = {
      districtId: assigned.districtId,
      instanceId: assigned.instanceId,
      originChunkX: assigned.districtOriginChunkX,
      originChunkY: assigned.districtOriginChunkY,
      worldSeed: assigned.worldSeed,
      generatorVersion: assigned.generatorVersion,
    };

    const previous = worldStore.instance;
    const instanceChanged = previous !== null && previous.instanceId !== info.instanceId;
    const seedChanged = previous !== null && (previous.worldSeed !== info.worldSeed || previous.generatorVersion !== info.generatorVersion);
    if (instanceChanged || seedChanged) {
      this.chunkCache.clear();
      this.interpolator.reset();
      worldStore.players.clear();
      worldStore.snowballs.clear();
      worldStore.enemies.clear();
      worldStore.loot.clear();
      worldStore.spellEffects.clear();
    }

    // Любое InstanceAssigned (первый вход, reattach после reload, district handoff) —
    // новое соединение с сервером: сервер сбрасывает input sequence, поэтому клиент
    // обязан начать нумерацию заново. Позицию заново задаёт авторитетный снапшот.
    this.predictor.resetSequence();
    this.worldResetPending = true;
    this.lastAppliedSnapshotTick = 0n;
    this.awaitingFullSnapshot = false;

    worldStore.setInstance(info);
    this.exploration.configure(worldStore.playerId, info.worldSeed);
    this.worldReady = true;
    this.reconnectAttempt = 0;
    this.pendingTransferComplete = null;
    this.connectOptions.preferredInstanceId = '';
    this.connectOptions.sessionToken = '';
    worldStore.setStatus('connected', `Экземпляр ${info.instanceId}`);
  }

  private onSnapshot(snapshot: Snapshot, envelopeServerTick: bigint): void {
    const now = performance.now();
    const tick = envelopeServerTick > 0n ? envelopeServerTick : snapshot.baseTick;

    if (!snapshot.isFull) {
      // Пока не получен полный снапшот после разрыва, дельты не применяем:
      // они построены поверх состояния, которого у клиента нет.
      if (this.awaitingFullSnapshot) {
        return;
      }
      // Устаревшие/дублирующиеся дельты игнорируем до проверки baseTick,
      // чтобы их старый baseTick не воспринимался как пропуск снапшота.
      if (tick > 0n && tick <= this.lastAppliedSnapshotTick) {
        return;
      }
      if (
        snapshot.baseTick !== 0n
        && this.lastAppliedSnapshotTick !== 0n
        && snapshot.baseTick !== this.lastAppliedSnapshotTick
      ) {
        this.awaitingFullSnapshot = true;
        this.requestResync('snapshot_gap');
        return;
      }
    }

    worldStore.serverTick = tick;
    worldStore.lastSnapshotAt = now;

    const accepted = this.interpolator.pushSnapshot(snapshot, envelopeServerTick, now);
    if (!accepted && !snapshot.isFull) {
      return;
    }

    // Полный снапшот может прийти с устаревшим тиком — базовый тик для дельт
    // должен только возрастать, иначе следующая дельта даст ложный snapshot_gap.
    if (tick > this.lastAppliedSnapshotTick) {
      this.lastAppliedSnapshotTick = tick;
    }
    if (snapshot.isFull) {
      this.awaitingFullSnapshot = false;
    }

    let self: import('../generated/game').PlayerState | undefined;
    for (let i = 0; i < snapshot.players.length; i += 1) {
      const player = snapshot.players[i];
      const previousHits = worldStore.players.get(player.playerId)?.snowballHits ?? player.snowballHits;
      if (player.snowballHits > previousHits) {
        worldStore.emit('hit', {
          playerId: player.playerId,
          hits: uint64ToSafeNumber(player.snowballHits),
          previousHits: uint64ToSafeNumber(previousHits),
        });
      }
      if (player.playerId === worldStore.playerId) {
        self = player;
      }
    }

    if (snapshot.isFull) {
      const present = new Set(snapshot.players.map((p) => p.playerId));
      for (const id of worldStore.players.keys()) {
        if (!present.has(id)) worldStore.players.delete(id);
      }
    }
    for (const id of snapshot.removedPlayerIds) {
      worldStore.players.delete(id);
    }
    if (snapshot.isFull) {
      const present = new Set(snapshot.enemies.map((enemy) => enemy.enemyId));
      for (const id of worldStore.enemies.keys()) {
        if (!present.has(id)) worldStore.enemies.delete(id);
      }
    }
    for (const enemy of snapshot.enemies) {
      worldStore.enemies.set(enemy.enemyId, enemy);
    }
    for (const id of snapshot.removedEnemyIds) {
      worldStore.enemies.delete(id);
    }
    if (snapshot.isFull) {
      const present = new Set(snapshot.loot.map((loot) => loot.lootId));
      for (const id of worldStore.loot.keys()) {
        if (!present.has(id)) worldStore.loot.delete(id);
      }
    }
    for (const loot of snapshot.loot) {
      worldStore.loot.set(loot.lootId, loot);
    }
    for (const id of snapshot.removedLootIds) {
      worldStore.loot.delete(id);
    }
    for (const id of snapshot.removedSnowballIds) {
      worldStore.snowballs.delete(id);
    }
    worldStore.connectedPlayers = snapshot.isFull
      ? snapshot.players.length
      : Math.max(worldStore.connectedPlayers, worldStore.players.size);

    if (self) {
      const previousInterior = worldStore.interiorId;
      const selfPos = vec2OrZero(self.position);
      worldStore.selfState = self;
      worldStore.seatId = self.seatId;
      this.exploration.updatePlayer(selfPos, self.interiorId);
      if (self.interiorId !== previousInterior) {
        worldStore.setInterior(self.interiorId);
        this.predictor.reset(selfPos.x, selfPos.y);
      } else if (this.worldResetPending || !this.predictor.isInitialized) {
        this.predictor.reset(selfPos.x, selfPos.y);
        this.worldResetPending = false;
      } else {
        const seated = self.seatId.length > 0;
        const resetToAuthoritative = seated || isDownedPlayerState(self);
        this.predictor.reconcile(
          selfPos.x,
          selfPos.y,
          snapshot.lastProcessedInputSeq,
          resetToAuthoritative,
          (x, y, r, out) => this.getActiveColliders(x, y, r, out),
        );
      }
    }

    if (snapshot.snowUpdates.length > 0) {
      const pos = self ? vec2OrZero(self.position) : undefined;
      const snowResult = this.chunkCache.applySnowUpdatesDetailed(snapshot.snowUpdates, this.interpolator.estimateServerUnixMs(now), pos);
      if (snowResult.chunkKeys.length > 0) {
        worldStore.emit('snow', { chunkKeys: snowResult.chunkKeys, changes: snowResult.changes });
      }
    }

    worldStore.emit('snapshot', { serverTick: tick, isFull: snapshot.isFull });

    if (snapshot.isFull || tick - this.lastSnapshotAckTick >= BigInt(Math.max(1, worldStore.snapshotRateHz / 2))) {
      this.lastSnapshotAckTick = tick;
      this.send(MessageType.SNAPSHOT_ACK, SnapshotAck.create({ serverTick: tick }));
    }
  }

  private onPurchaseResult(result: PurchaseResult, requestId: string): void {
    if (result.wallet) {
      worldStore.updateWallet(result.wallet);
    }
    worldStore.emit('purchase', result);
    if (requestId) {
      const pending = this.pendingRequests.get(requestId);
      if (pending) {
        clearTimeout(pending.timer);
        this.pendingRequests.delete(requestId);
        pending.resolve(result);
      }
    }
  }

  private onActionResult(result: ActionResult, requestId: string): void {
    if (result.wallet) {
      worldStore.updateWallet(result.wallet);
    }
    worldStore.emit('action', result);
    const key = result.requestId || requestId;
    if (key) {
      const pending = this.pendingRequests.get(key);
      if (pending) {
        clearTimeout(pending.timer);
        this.pendingRequests.delete(key);
        pending.resolve(result);
      }
    }
  }

  private onMiniGameState(state: MiniGameState, requestId = ''): void {
    this.resolveMiniGameJoin(state, requestId);
    if (!worldStore.minigame || worldStore.minigame.matchId !== state.matchId) {
      worldStore.minigame = {
        matchId: state.matchId,
        gameKind: state.gameKind,
        state,
        end: null,
        updatedAt: performance.now(),
      };
      try {
        sessionStorage.setItem('hogsmeade.activeMatch', JSON.stringify({
          matchId: state.matchId,
          gameKind: state.gameKind,
        }));
      } catch {
        // ignore storage errors
      }
    } else {
      worldStore.minigame.state = state;
      worldStore.minigame.updatedAt = performance.now();
    }
    worldStore.emit('minigame-state', worldStore.minigame);
  }

  private onMiniGameEnd(end: MiniGameEnd): void {
    if (end.wallet) {
      worldStore.updateWallet(end.wallet);
    }
    try {
      sessionStorage.removeItem('hogsmeade.activeMatch');
    } catch {
      // ignore storage errors
    }
    const session = worldStore.minigame && worldStore.minigame.matchId === end.matchId
      ? worldStore.minigame
      : {
          matchId: end.matchId,
          gameKind: end.gameKind,
          state: null,
          end: null,
          updatedAt: performance.now(),
        };
    session.end = end;
    session.updatedAt = performance.now();
    if (session.state && !session.state.stateJson.includes('"phase":"finished"')) {
      try {
        const parsed = JSON.parse(session.state.stateJson) as Record<string, unknown>;
        parsed.phase = 'finished';
        parsed.result = end.resultJson ? JSON.parse(end.resultJson) : null;
        session.state = { ...session.state, stateJson: JSON.stringify(parsed) };
      } catch {
        // Keep the original state if result_json is not valid JSON.
      }
    }
    worldStore.minigame = session;
    worldStore.emit('minigame-end', session);
  }

  private onTransferBegin(transfer: TransferBegin): void {
    // Приостанавливаем игровой ввод с момента TransferBegin до следующего InstanceAssigned
    // (завершение handoff или откат после abort): сервер сбросит input sequence новой сессии.
    this.worldReady = false;
    worldStore.setStatus('transferring', `Переход в район ${transfer.districtId}…`);
    this.pendingTransferComplete = {
      transferId: transfer.transferId,
      fencingSessionId: transfer.fencingSessionId,
    };
    this.send(MessageType.TRANSFER_COMPLETE, TransferComplete.create({
      transferId: transfer.transferId,
      fencingSessionId: transfer.fencingSessionId,
    }));

    const targetUrl = transfer.endpointUrl ? this.resolveEndpoint(transfer.endpointUrl) : '';
    const currentUrl = this.socket?.url ?? '';
    if (targetUrl && this.socket && isDifferentWsHost(targetUrl, currentUrl)) {
      this.reconnectForHandoff(targetUrl, transfer.instanceId, transfer.fencingSessionId);
    }
  }

  private reconnectForHandoff(
    targetUrl: string,
    instanceId: string,
    fencingSessionId: bigint,
  ): void {
    worldStore.fencingSessionId = fencingSessionId;
    worldStore.preferredInstanceId = instanceId;
    this.connectOptions = {
      endpointUrl: targetUrl,
      preferredInstanceId: instanceId,
      sessionProbe: this.connectOptions.sessionProbe,
    };
    const old = this.socket;
    this.socket = null;
    this.clearHandshakeTimer();
    this.stopHeartbeat();
    if (old) {
      old.onopen = null;
      old.onmessage = null;
      old.onerror = null;
      old.onclose = null;
      try { old.close(1000, 'handoff'); } catch { /* ignore */ }
    }
    this.openSocket();
  }

  private onPong(pong: Pong): void {
    const pending = this.pendingPings.get(pong.nonce);
    const now = performance.now();
    let rtt = 0;
    if (pending) {
      rtt = Math.max(0, now - pending.sentAt);
      this.pendingPings.delete(pong.nonce);
      worldStore.latencyMs = Math.round(rtt);
    }
    this.interpolator.syncClock(
      uint64ToSafeNumber(pong.serverTimeUnixMs, 'serverTimeUnixMs'),
      pong.serverTick,
      now,
      rtt,
    );
  }

  private onServerError(error: ProtocolError): void {
    const info = {
      code: error.code,
      message: error.message,
      fatal: error.fatal,
      at: performance.now(),
    };
    worldStore.lastError = info;
    worldStore.emit('error', info);

    if (error.code === ErrorCode.RESYNC_REQUIRED) {
      this.requestResync('server_requested');
    } else if (error.code === ErrorCode.INSTANCE_FULL || error.code === ErrorCode.INSTANCE_NOT_FOUND) {
      const requested = worldStore.preferredInstanceId;
      worldStore.instanceNotice = error.code === ErrorCode.INSTANCE_FULL
        ? `Экземпляр друга${requested ? ` (${requested})` : ''} заполнен. Вы можете войти в свободный экземпляр района или попробовать позже.`
        : `Экземпляр друга${requested ? ` (${requested})` : ''} не найден или уже закрыт. Проверьте ID экземпляра или войдите без него.`;
    } else if (error.code === ErrorCode.STALE_FENCING_SESSION) {
      this.requestResync('stale_fencing');
    }

    for (const [id, pending] of this.pendingRequests) {
      if (error.requestId && error.requestId !== id) continue;
      clearTimeout(pending.timer);
      this.pendingRequests.delete(id);
      pending.reject(new RealtimeError(error.code, error.message, error.fatal));
    }
    for (const [id, pending] of this.pendingMiniGameJoins) {
      if (error.requestId && error.requestId !== id) continue;
      clearTimeout(pending.timer);
      this.pendingMiniGameJoins.delete(id);
      pending.reject(new RealtimeError(error.code, error.message, error.fatal));
    }

    if (error.fatal) {
      this.fatalStopped = true;
      this.clearReconnectTimer();
      this.clearHandshakeTimer();
      this.stopHeartbeat();
      worldStore.setStatus('error', error.message);
      const socket = this.socket;
      if (socket) {
        try {
          socket.close(1000, 'fatal server error');
        } catch {
          // ignore
        }
      }
    }
  }

  private resolveMiniGameJoin(state: MiniGameState, requestId: string): void {
    let matchedId = requestId && this.pendingMiniGameJoins.has(requestId) ? requestId : '';
    if (!matchedId) {
      const now = performance.now();
      let candidateId = '';
      let candidateCount = 0;
      for (const [id, pending] of this.pendingMiniGameJoins) {
        if (pending.gameKind !== state.gameKind) continue;
        if (now - pending.createdAtMs > REQUEST_TIMEOUT_MS) continue;
        if (!pending.tableId || pending.tableId === state.matchId || state.stateJson.includes(pending.tableId)) {
          candidateId = id;
          candidateCount += 1;
          if (candidateCount > 1) break;
        }
      }
      // Эвристика без requestId безопасна только при единственном подходящем ожидающем входе.
      if (candidateCount === 1) {
        matchedId = candidateId;
      }
    }
    if (!matchedId) return;
    const pending = this.pendingMiniGameJoins.get(matchedId)!;
    clearTimeout(pending.timer);
    this.pendingMiniGameJoins.delete(matchedId);
    pending.resolve(state);
  }

  private handleProtocolError(error: unknown): void {
    const message = error instanceof Error ? error.message : String(error);
    worldStore.setStatus('error', `Ошибка протокола: ${message}`);
    this.emitFatal(ErrorCode.INVALID_PAYLOAD, message, false);
  }

  private emitFatal(code: ErrorCode, message: string, fatal: boolean): void {
    const info = { code, message, fatal, at: performance.now() };
    worldStore.lastError = info;
    worldStore.emit('error', info);
  }

  private startHandshakeTimer(socket: WebSocket): void {
    this.clearHandshakeTimer();
    this.handshakeTimer = setTimeout(() => {
      this.handshakeTimer = null;
      if (this.socket !== socket) return;
      worldStore.setStatus('reconnecting', 'Сервер не ответил при подключении. Переподключение…');
      try {
        socket.close(4000, 'handshake timeout');
      } catch {
        if (this.socket !== socket) return;
        this.socket = null;
        this.stopHeartbeat();
        this.welcomed = false;
        this.worldReady = false;
        this.rejectAllPending(new RealtimeError(ErrorCode.INTERNAL, 'Соединение с сервером прервано.', false, true));
        if (!this.manuallyClosed && !this.fatalStopped) {
          this.scheduleReconnect();
        }
      }
    }, SOCKET_HANDSHAKE_TIMEOUT_MS);
  }

  private clearHandshakeTimer(): void {
    if (this.handshakeTimer !== null) {
      clearTimeout(this.handshakeTimer);
      this.handshakeTimer = null;
    }
  }

  private startHeartbeat(): void {
    this.stopHeartbeat();
    this.heartbeatTimer = setInterval(() => {
      if (!this.isConnected && !this.welcomed) return;
      const now = performance.now();
      if (now - this.lastMessageAt > HEARTBEAT_TIMEOUT_MS) {
        worldStore.setStatus('reconnecting', 'Сервер не отвечает. Переподключение…');
        this.socket?.close(4000, 'heartbeat timeout');
        return;
      }
      this.sendPing();
    }, HEARTBEAT_INTERVAL_MS);
  }

  private stopHeartbeat(): void {
    if (this.heartbeatTimer !== null) {
      clearInterval(this.heartbeatTimer);
      this.heartbeatTimer = null;
    }
    this.pendingPings.clear();
  }

  private sendPing(): void {
    if (!this.socket || this.socket.readyState !== WebSocket.OPEN) return;
    const nonce = this.nextPingNonce;
    this.nextPingNonce += 1n;
    this.pendingPings.set(nonce, { sentAt: performance.now(), nonce });
    if (this.pendingPings.size > 8) {
      const oldest = this.pendingPings.keys().next().value;
      if (oldest !== undefined) this.pendingPings.delete(oldest);
    }
    this.send(MessageType.PING, Ping.create({
      nonce,
      clientTimeUnixMs: toUint64(Date.now()),
    }));
  }

  private scheduleReconnect(): void {
    if (this.manuallyClosed || this.fatalStopped) return;
    this.clearReconnectTimer();
    const attempt = this.reconnectAttempt;
    this.reconnectAttempt += 1;
    const delay = computeReconnectDelayMs(attempt);
    worldStore.setStatus('reconnecting', `Соединение потеряно. Повтор через ${(delay / 1000).toFixed(1)} с…`);
    this.reconnectTimer = setTimeout(() => {
      this.reconnectTimer = null;
      if (!this.manuallyClosed && !this.fatalStopped) this.openSocket();
    }, delay);
  }

  private clearReconnectTimer(): void {
    if (this.reconnectTimer !== null) {
      clearTimeout(this.reconnectTimer);
      this.reconnectTimer = null;
    }
  }

  private rejectAllPending(error: Error): void {
    for (const pending of this.pendingRequests.values()) {
      clearTimeout(pending.timer);
      pending.reject(error);
    }
    this.pendingRequests.clear();
    for (const pending of this.pendingMiniGameJoins.values()) {
      clearTimeout(pending.timer);
      pending.reject(error);
    }
    this.pendingMiniGameJoins.clear();
  }

  send<T>(type: MessageType, message: T, requestId = ''): boolean {
    if (!this.socket || this.socket.readyState !== WebSocket.OPEN) {
      return false;
    }
    try {
      const bytes = encodeEnvelope(type, message, {
        sequence: this.outgoingSequence,
        requestId,
        serverTick: worldStore.serverTick,
      });
      if (bytes.byteLength > worldStore.maxEnvelopeBytes && type !== MessageType.CHUNK_REQUEST) {
        worldStore.emit('notice', { message: 'Слишком большой пакет для отправки.', tone: 'error' });
        return false;
      }
      this.outgoingSequence += 1n;
      this.socket.send(bytes);
      return true;
    } catch (error) {
      console.error('[realtime] send failed', error);
      return false;
    }
  }

  sendInput(
    moveX: number,
    moveY: number,
    facing: Direction,
    interactPressed: boolean,
    clientTick: bigint,
    broomActive: boolean,
  ): bigint {
    const seq = this.predictor.lastIssuedSeq;
    this.send(MessageType.INPUT_COMMAND, InputCommand.create({
      inputSeq: seq,
      moveX,
      moveY,
      facing,
      interactPressed,
      clientTick,
      broomActive,
    }));
    return seq;
  }

  getActiveColliders(x: number, y: number, radius: number, out: import('../generated/game').CollisionRect[]): readonly import('../generated/game').CollisionRect[] {
    if (worldStore.interiorId) {
      const interior = worldStore.currentInterior;
      return interior ? interior.collisions : out;
    }
    return this.chunkCache.getCollidersNear(x, y, radius, out);
  }

  sendChunkRequest(chunkX: number, chunkY: number): boolean {
    const request = ChunkRequest.create({ chunkX, chunkY });
    return this.send(MessageType.CHUNK_REQUEST, request);
  }

  sendEnterDoor(doorId: string): void {
    this.send(MessageType.ENTER_DOOR, EnterDoor.create({ doorId }));
  }

  sendExitInterior(): void {
    this.send(MessageType.EXIT_INTERIOR, ExitInterior.create({}));
  }

  sendInteraction(targetId: string, kind: InteractionKind, optionId = ''): void {
    this.send(MessageType.INTERACTION_REQUEST, InteractionRequest.create({
      targetId,
      kind,
      optionId,
    }), createId());
  }

  sendThrowSnowball(inputSeq: bigint, targetPosition: Vec2, direction: Direction): void {
    this.send(MessageType.THROW_SNOWBALL, ThrowSnowball.create({
      inputSeq,
      targetPosition,
      direction,
    }));
  }

  sendCastSpell(inputSeq: bigint, spellId: string, targetPosition: Vec2, direction: Direction): void {
    this.send(MessageType.CAST_SPELL, CastSpell.create({
      inputSeq,
      spellId,
      targetPosition,
      direction,
    }), createId());
  }

  sendClearSnow(inputSeq: bigint, chunkX: number, chunkY: number, tileX: number, tileY: number, active: boolean): void {
    this.send(MessageType.CLEAR_SNOW, ClearSnow.create({
      inputSeq,
      chunkX,
      chunkY,
      tile: { x: tileX, y: tileY },
      active,
    }));
  }

  requestResync(reason: string): void {
    this.send(MessageType.RESYNC_REQUEST, ResyncRequest.create({
      lastKnownServerTick: worldStore.serverTick,
      reason,
    }));
  }

  requestPurchase(itemId: string, quantity: number, idempotencyKey: string): Promise<PurchaseResult> {
    return this.sendTrackedRequest<PurchaseResult>(
      MessageType.PURCHASE_REQUEST,
      PurchaseRequest.create({ itemId, quantity, idempotencyKey }),
      'purchase',
    );
  }

  requestInteraction(targetId: string, kind: InteractionKind, optionId = ''): Promise<ActionResult> {
    return this.sendTrackedRequest<ActionResult>(
      MessageType.INTERACTION_REQUEST,
      InteractionRequest.create({ targetId, kind, optionId }),
      'action',
    );
  }

  joinMiniGame(gameKind: MiniGameKind, idempotencyKey: string, tableId = ''): boolean {
    return this.send(MessageType.MINI_GAME_JOIN, MiniGameJoin.create({
      gameKind,
      tableId,
      idempotencyKey,
    }), createId());
  }

  joinMiniGameAsync(gameKind: MiniGameKind, idempotencyKey: string, tableId = ''): Promise<MiniGameState> {
    if (!this.isConnected) {
      return Promise.reject(new RealtimeError(ErrorCode.UNAUTHENTICATED, 'Нет соединения с сервером.', false, true));
    }
    const requestId = createId();
    return new Promise<MiniGameState>((resolve, reject) => {
      const timer = setTimeout(() => {
        this.pendingMiniGameJoins.delete(requestId);
        reject(new RealtimeError(ErrorCode.INTERNAL, 'Сервер не подтвердил вход в мини-игру вовремя. Повторите с тем же ключом.', false, true));
      }, REQUEST_TIMEOUT_MS);
      this.pendingMiniGameJoins.set(requestId, {
        gameKind,
        tableId,
        createdAtMs: performance.now(),
        resolve,
        reject,
        timer,
      });
      if (!this.send(MessageType.MINI_GAME_JOIN, MiniGameJoin.create({
        gameKind,
        tableId,
        idempotencyKey,
      }), requestId)) {
        clearTimeout(timer);
        this.pendingMiniGameJoins.delete(requestId);
        reject(new RealtimeError(ErrorCode.INTERNAL, 'Не удалось отправить запрос входа в мини-игру.', false, true));
      }
    });
  }

  sendMiniGameCommand(matchId: string, commandSeq: bigint, commandJson: string): boolean {
    return this.send(MessageType.MINI_GAME_COMMAND, MiniGameCommand.create({
      matchId,
      commandSeq,
      commandJson,
    }), createId());
  }

  sendDuelResponse(challengeId: string, accept: boolean): void {
    this.send(MessageType.DUEL_RESPONSE, DuelResponse.create({ challengeId, accept }));
  }

  selectProgressionSpell(offerId: string, spellId: string): void {
    this.send(MessageType.SELECT_PROGRESSION_SPELL, SelectProgressionSpell.create({ offerId, spellId }));
  }

  requestDuelLeaderboard(): void {
    this.send(MessageType.DUEL_LEADERBOARD_REQUEST, DuelLeaderboardRequest.create());
  }

  private sendTrackedRequest<T>(type: MessageType, payload: unknown, expectedEvent: 'purchase' | 'action'): Promise<T> {
    if (!this.isConnected) {
      return Promise.reject(new RealtimeError(ErrorCode.UNAUTHENTICATED, 'Нет соединения с сервером.', false, true));
    }
    const requestId = createId();
    return new Promise<T>((resolve, reject) => {
      const timer = setTimeout(() => {
        this.pendingRequests.delete(requestId);
        reject(new RealtimeError(ErrorCode.INTERNAL, 'Сервер не ответил вовремя. Повторите операцию с тем же ключом.', false, true));
      }, REQUEST_TIMEOUT_MS);
      this.pendingRequests.set(requestId, {
        resolve: resolve as (value: unknown) => void,
        reject,
        timer,
      });
      if (!this.send(type, payload, requestId)) {
        clearTimeout(timer);
        this.pendingRequests.delete(requestId);
        reject(new RealtimeError(ErrorCode.INTERNAL, `Не удалось отправить запрос (${expectedEvent}).`, false, true));
      }
    });
  }
}

function detectDeviceLabel(): string {
  if (typeof navigator === 'undefined') return 'unknown';
  const hasWindow = typeof window !== 'undefined';
  const touch = (hasWindow && 'ontouchstart' in window) || (navigator.maxTouchPoints ?? 0) > 0;
  // Server rejects ClientHello device_label longer than 64 characters.
  return `${touch ? 'touch' : 'desktop'}:${navigator.userAgent}`.slice(0, 64);
}

function isDifferentWsHost(targetUrl: string, currentUrl: string): boolean {
  try {
    const target = new URL(targetUrl);
    const current = new URL(currentUrl);
    return target.protocol !== current.protocol
      || target.hostname !== current.hostname
      || target.pathname !== current.pathname;
  } catch {
    return targetUrl.toLowerCase() !== currentUrl.toLowerCase();
  }
}

export async function defaultSessionProbe(): Promise<SessionProbeResult> {
  if (typeof fetch !== 'function' || typeof window === 'undefined') {
    return 'unknown';
  }
  const controller = new AbortController();
  let onAbort: (() => void) | undefined;
  // Гонка с abort гарантирует возврат 'unknown' по таймауту, даже если fetch проигнорирует signal.
  const aborted = new Promise<SessionProbeResult>((resolve) => {
    onAbort = () => resolve('unknown');
    controller.signal.addEventListener('abort', onAbort, { once: true });
  });
  const timer = setTimeout(() => controller.abort(), SESSION_PROBE_TIMEOUT_MS);
  try {
    const request = fetch('/api/auth/session', {
      method: 'GET',
      credentials: 'same-origin',
      headers: { Accept: 'application/json' },
      signal: controller.signal,
    }).then((response): SessionProbeResult => {
      if (response.status === 401) return 'unauthorized';
      return response.ok ? 'ok' : 'unknown';
    });
    // Если таймаут уже выиграл гонку, поздний reject fetch не должен становиться unhandled rejection.
    request.catch(() => undefined);
    return await Promise.race([request, aborted]);
  } catch {
    return 'unknown';
  } finally {
    clearTimeout(timer);
    if (onAbort) {
      controller.signal.removeEventListener('abort', onAbort);
    }
  }
}

export const realtimeClient = new RealtimeClient();
