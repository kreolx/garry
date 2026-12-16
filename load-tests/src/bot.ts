import { performance } from 'node:perf_hooks';
import { planChunkRequests } from './chunk-planner.js';
import type { LoadConfig, RangeSec } from './config.js';
import { districtIdForIndex } from './config.js';
import { extractSessionCookie, HttpClient } from './http-client.js';
import type { MetricsRegistry } from './metrics.js';
import {
  chooseGobstonesShot,
  MiniGamePairingCoordinator,
  nextWizardChessMove,
  parseMiniGameResult,
  parseMiniGameState,
  SnapMemory,
  type MiniGameStateDto,
} from './minigames.js';
import {
  ActionResult,
  ChunkDescriptor,
  ChunkRequest,
  ClearSnow,
  ClientHello,
  Direction,
  EnterDoor,
  Error as ProtocolError,
  ErrorCode,
  ExitInterior,
  InputCommand,
  InstanceAssigned,
  InteractionKind,
  InteractionRequest,
  JoinWorld,
  MessageType,
  MiniGameCommand,
  MiniGameEnd,
  MiniGameJoin,
  MiniGameKind,
  MiniGameState,
  Ping,
  Pong,
  PurchaseRequest,
  PurchaseResult,
  ResyncRequest,
  ShopCatalog,
  Snapshot,
  SnapshotAck,
  SnowTileState,
  ThrowSnowball,
  TransferBegin,
  TransferComplete,
  Vec2,
  WalletBalance,
  Welcome,
} from './generated/game.js';
import { chunkFromWorld, decodeEnvelope, encodeEnvelope, PROTOCOL_VERSION, tileCenterWorld, uuid } from './protocol.js';
import { TopologyCache, moveCircle, isCircleFree } from './world-cache.js';
import { BinaryWebSocket, WsUpgradeError } from './ws-client.js';

export type BotPhase = 'idle' | 'logging_in' | 'connecting' | 'joining' | 'active' | 'closed' | 'failed';

interface PendingRequest {
  command: string;
  sentAt: number;
  timer: ReturnType<typeof setTimeout>;
  meta?: Record<string, unknown>;
  inputSeq?: bigint;
  settled?: boolean;
}

interface PendingInput {
  seq: bigint;
  sentAt: number;
  moveX: number;
  moveY: number;
}

export interface WalletState {
  galleons: number;
  tickets: number;
  version: bigint;
}

export interface BotHooks {
  onConnectedChange: (bot: HeadlessBot, connected: boolean) => void;
  onInstanceObserved: (bot: HeadlessBot, instanceId: string, districtId: string) => void;
  onRewardKeyObserved: (bot: HeadlessBot, key: string, matchId: string) => void;
}

function mulberry32(seed: number): () => number {
  let a = seed >>> 0;
  return () => {
    a = (a + 0x6d2b79f5) >>> 0;
    let t = a;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

function randRange(rand: () => number, range: RangeSec): number {
  return range.min + rand() * Math.max(0, range.max - range.min);
}

function directionFromDelta(dx: number, dy: number, fallback: Direction): Direction {
  if (Math.abs(dx) < 0.01 && Math.abs(dy) < 0.01) return fallback;
  if (Math.abs(dx) >= Math.abs(dy)) return dx > 0 ? Direction.RIGHT : Direction.LEFT;
  return dy > 0 ? Direction.DOWN : Direction.UP;
}

export class HeadlessBot {
  readonly index: number;
  readonly districtId: string;
  readonly displayName: string;
  readonly rand: () => number;

  phase: BotPhase = 'idle';
  cookie = '';
  accountId = '';
  playerId = '';
  welcomed = false;
  joined = false;
  everJoined = false;
  closed = false;

  ws: BinaryWebSocket | null = null;
  private outSeq = 1n;
  private inputSeq = 0n;
  private lastAckedInputSeq = 0n;
  private readonly pendingInputs: PendingInput[] = [];
  private readonly pendingRequests = new Map<string, PendingRequest>();
  private readonly pendingPings = new Map<bigint, number>();
  private nextPingNonce = 1n;

  serverTick = 0n;
  tickRateHz = 20;
  snapshotRateHz = 10;
  maxEnvelopeBytes = 16 * 1024;
  fencingSessionId = 0n;
  instanceId = '';
  originChunkX = 0;
  originChunkY = 0;
  private pendingHandoff: { transferId: string; instanceId: string; fencingSessionId: bigint; endpointUrl: string; transferToken: string } | null = null;

  x = 0;
  y = 0;
  serverX = 0;
  serverY = 0;
  private hasServerPosition = false;
  private nextReconcileAt = 0;
  interiorId = '';
  seatId = '';
  facing: Direction = Direction.DOWN;
  moveX = 0;
  moveY = 0;
  private navTarget: { x: number; y: number } | null = null;
  private roamChunk: { cx: number; cy: number } | null = null;

  private lastSnapshotTick = 0n;
  private lastSnapshotAckTick = 0n;
  private readonly nearbyPlayers = new Map<string, { x: number; y: number; interiorId: string }>();
  private readonly clearedSnowTiles = new Set<string>();
  private activeClearTile: { chunkX: number; chunkY: number; localX: number; localY: number; inputSeq: bigint; releaseAt: number } | null = null;
  private pendingSnowTile: import('./world-cache.js').SnowTileRef | null = null;

  wallet: WalletState = { galleons: 0, tickets: 0, version: 0n };
  private expectedGalleons: number | null = null;
  private expectedTickets: number | null = null;
  catalogItems: ShopCatalog['items'] = [];

  activeMatchId = '';
  activeGameKind = MiniGameKind.UNSPECIFIED;
  private miniState: MiniGameStateDto | null = null;
  private readonly snapMemory = new SnapMemory();
  private miniMoveReadyAt = 0;
  private miniLastHandledSeq = -1;
  private gobstonesWaitingMatchId = '';

  private nextInputAt = 0;
  private nextPingAt = 0;
  private nextChunkCheckAt = 0;
  private readonly inFlightChunks = new Set<string>();
  private interiorVisitSeq = 0;
  private interiorVisitKey = '';
  private satisfiedInteriorVisitKey = '';
  private nextSnowballAt = 0;
  private nextClearSnowAt = 0;
  private nextDoorAt = 0;
  private nextIndoorTickAt = 0;
  private nextDoorArrivalCheckAt = 0;
  private nextPurchaseAt = 0;
  private nextMiniGameAt = 0;
  private nextReconnectAt = 0;
  private nextHandoffAt = 0;
  private lastSnowballSentAt = 0;

  readonly isReconnectSample: boolean;
  readonly isMockPaymentSample: boolean;
  readonly isHandoffSample: boolean;
  private intentionalDisconnect = false;
  private reconnectInProgress = false;

  constructor(
    index: number,
    private readonly config: LoadConfig,
    private readonly http: HttpClient,
    private readonly topology: TopologyCache,
    private readonly metrics: MetricsRegistry,
    private readonly pairing: MiniGamePairingCoordinator,
    private readonly hooks: BotHooks,
    private readonly baseWsUrl: string,
  ) {
    this.index = index;
    this.districtId = districtIdForIndex(config, Math.floor(index / Math.max(1, config.playersPerDistrict)));
    const localIdx = config.playersPerDistrict > 0 ? index % config.playersPerDistrict : index;
    this.displayName = `Load_${shortRunTag(config.runId)}_${this.districtId}_${String(localIdx).padStart(3, '0')}`;
    this.rand = mulberry32((config.seed ^ Math.imul(index + 1, 0x9e3779b1)) >>> 0);
    this.isReconnectSample = config.enableReconnect && this.rand() < config.reconnectSampleRate;
    this.isMockPaymentSample = config.enableEconomy && this.rand() < config.mockPaymentSampleRate;
    this.isHandoffSample = config.enableMovement && this.rand() < config.handoffSampleRate;

    const now = performance.now();
    const inputPeriod = 1000 / config.inputHz;
    this.nextInputAt = now + this.rand() * inputPeriod;
    this.nextPingAt = now + 2000 + this.rand() * 3000;
    this.nextChunkCheckAt = now + this.rand() * 1500;
    this.nextSnowballAt = now + randRange(this.rand, config.snowballIntervalSec) * 1000;
    this.nextClearSnowAt = now + randRange(this.rand, config.clearSnowIntervalSec) * 1000;
    this.nextDoorAt = now + randRange(this.rand, config.doorIntervalSec) * 1000;
    this.nextPurchaseAt = now + randRange(this.rand, config.purchaseIntervalSec) * 1000;
    this.nextMiniGameAt = now + randRange(this.rand, config.miniGameIntervalSec) * 1000;
    this.nextHandoffAt = now + (45 + this.rand() * 60) * 1000;
    if (this.isReconnectSample) {
      this.nextReconnectAt = now + (12 + this.rand() * 25) * 1000;
    }
  }

  get isConnected(): boolean {
    return this.ws?.isOpen === true && this.welcomed;
  }

  get isActive(): boolean {
    return this.phase === 'active' && this.joined && this.isConnected;
  }

  async start(): Promise<void> {
    const config = this.config;
    if (this.closed) return;
    this.phase = 'logging_in';
    try {
      await this.loginAndGrant(config);
      if (this.closed) return;
      if (this.isMockPaymentSample) {
        await this.runMockPaymentFlow(config);
      }
      await this.connectAndJoin(config, '');
    } catch (err) {
      this.fail(`start: ${err instanceof Error ? err.message : String(err)}`);
    }
  }

  private async loginAndGrant(config: LoadConfig): Promise<void> {
    const loginStart = performance.now();
    const login = await this.http.request<{ displayName?: string }>('POST', '/api/auth/dev-login', {
      json: { displayName: this.displayName },
      timeoutMs: config.handshakeTimeoutMs,
    });
    this.metrics.recordHttpStatus('dev-login', login.statusCode);
    if (login.statusCode !== 200) {
      throw new Error(`dev-login HTTP ${login.statusCode}: ${login.rawBody.slice(0, 120)}`);
    }
    const cookie = extractSessionCookie(login.headers['set-cookie']);
    if (!cookie) {
      throw new Error('dev-login did not return hogsmeade_session HttpOnly cookie');
    }
    this.cookie = cookie;
    this.metrics.recordLatency('http.dev_login', performance.now() - loginStart);

    const sessionStart = performance.now();
    const session = await this.http.request<{ accountId?: string; displayName?: string }>('GET', '/api/auth/session', {
      cookie: this.cookie,
      timeoutMs: config.handshakeTimeoutMs,
    });
    this.metrics.recordHttpStatus('session', session.statusCode);
    if (session.statusCode !== 200 || !session.body?.accountId) {
      throw new Error(`auth/session HTTP ${session.statusCode}`);
    }
    this.accountId = session.body.accountId;
    this.metrics.recordLatency('http.session', performance.now() - sessionStart);

    const initialWallet = await this.http.request<{ playerId: string; galleons: number; tickets: number; version: number }>(
      'GET', '/api/economy/wallet', { cookie: this.cookie, timeoutMs: config.handshakeTimeoutMs },
    );
    this.metrics.recordHttpStatus('wallet-initial', initialWallet.statusCode);
    if (initialWallet.statusCode !== 200 || !initialWallet.body) {
      throw new Error(`initial wallet HTTP ${initialWallet.statusCode}`);
    }
    if (initialWallet.body.playerId !== this.accountId) {
      throw new Error(`initial wallet playerId ${initialWallet.body.playerId} != session accountId ${this.accountId}`);
    }
    const baseGalleons = Number(initialWallet.body.galleons);
    const baseTickets = Number(initialWallet.body.tickets);

    const grantKey = `load-grant:${uuid()}`;
    const grantStart = performance.now();
    const grant = await this.http.request<{ success?: boolean; wallet?: { playerId: string; galleons: number; tickets: number; version: number } }>(
      'POST',
      '/api/economy/dev/grant',
      {
        cookie: this.cookie,
        json: { galleons: 500, tickets: 0, idempotencyKey: grantKey },
        idempotencyKey: grantKey,
        timeoutMs: config.handshakeTimeoutMs,
      },
    );
    this.metrics.recordHttpStatus('dev-grant', grant.statusCode);
    if (grant.statusCode !== 200 || grant.body?.success !== true || !grant.body.wallet) {
      throw new Error(`dev/grant HTTP ${grant.statusCode}: ${grant.rawBody.slice(0, 160)}`);
    }
    if (grant.body.wallet.playerId !== this.accountId
      || Number(grant.body.wallet.galleons) !== baseGalleons + 500
      || Number(grant.body.wallet.tickets) !== baseTickets) {
      this.metrics.inc('balance_mismatches');
      this.metrics.addErrorSample({
        atMs: Date.now() - this.metrics.startedAtMs,
        botIndex: this.index,
        playerId: this.accountId,
        source: 'http.dev_grant',
        code: 'BALANCE_MISMATCH',
        message: `Expected (${baseGalleons + 500}, ${baseTickets}) for ${this.accountId} after +500 grant, got (${grant.body.wallet.galleons}, ${grant.body.wallet.tickets}) for ${grant.body.wallet.playerId}`,
      });
    }
    this.wallet = {
      galleons: Number(grant.body.wallet.galleons),
      tickets: Number(grant.body.wallet.tickets),
      version: BigInt(grant.body.wallet.version ?? 0),
    };
    this.expectedGalleons = this.wallet.galleons;
    this.expectedTickets = this.wallet.tickets;
    this.metrics.recordLatency('http.dev_grant', performance.now() - grantStart);

    const replay = await this.http.request<{ success?: boolean; isReplay?: boolean; wallet?: { galleons: number; tickets: number } }>(
      'POST',
      '/api/economy/dev/grant',
      {
        cookie: this.cookie,
        json: { galleons: 500, tickets: 0, idempotencyKey: grantKey },
        idempotencyKey: grantKey,
        timeoutMs: config.handshakeTimeoutMs,
      },
    );
    this.metrics.recordHttpStatus('dev-grant-replay', replay.statusCode);
    if (replay.statusCode !== 200 || replay.body?.success !== true || !replay.body.wallet
      || Number(replay.body.wallet.galleons) !== baseGalleons + 500
      || Number(replay.body.wallet.tickets) !== baseTickets) {
      this.metrics.inc('duplicate_payment_credits');
      this.metrics.addErrorSample({
        atMs: Date.now() - this.metrics.startedAtMs,
        botIndex: this.index,
        playerId: this.accountId,
        source: 'http.dev_grant_replay',
        code: 'GRANT_REPLAY_MISMATCH',
        message: `Replayed grant changed wallet: HTTP ${replay.statusCode} ${replay.rawBody.slice(0, 160)}`,
      });
    } else {
      this.metrics.inc('dev_grant_replay_verified');
    }
    this.metrics.inc('auth_login_success');
  }

  private async runMockPaymentFlow(config: LoadConfig): Promise<void> {
    try {
      const pkgStart = performance.now();
      const packages = await this.http.request<Array<{ packageId: string; galleonsAmount: number }>>(
        'GET', '/api/payments/packages', { cookie: this.cookie, timeoutMs: config.handshakeTimeoutMs },
      );
      this.metrics.recordHttpStatus('payments-packages', packages.statusCode);
      if (packages.statusCode !== 200 || !Array.isArray(packages.body) || packages.body.length === 0) {
        throw new Error(`packages HTTP ${packages.statusCode}`);
      }
      this.metrics.recordLatency('http.payment_packages', performance.now() - pkgStart);
      const pkg = packages.body[0];

      const orderKey = `load-pay:${uuid()}`;
      const orderStart = performance.now();
      const order = await this.http.request<{ success: boolean; order?: { orderId: string; providerPaymentId?: string } }>(
        'POST', '/api/payments/orders',
        {
          cookie: this.cookie,
          json: { packageId: pkg.packageId, idempotencyKey: orderKey, provider: 'mock' },
          idempotencyKey: orderKey,
          timeoutMs: config.handshakeTimeoutMs,
        },
      );
      this.metrics.recordHttpStatus('payments-orders', order.statusCode);
      if ((order.statusCode !== 200 && order.statusCode !== 201) || !order.body?.success || !order.body.order) {
        throw new Error(`create order HTTP ${order.statusCode}: ${order.rawBody.slice(0, 120)}`);
      }
      this.metrics.recordLatency('http.payment_create_order', performance.now() - orderStart);
      const orderId = order.body.order.orderId;
      const beforeGalleons = this.wallet.galleons;

      const cbStart = performance.now();
      const callback = await this.http.request<{ success: boolean; wallet?: { galleons: number; tickets: number; version: number } }>(
        'POST', `/api/payments/orders/${orderId}/mock-callback`,
        { cookie: this.cookie, json: {}, timeoutMs: config.handshakeTimeoutMs },
      );
      this.metrics.recordHttpStatus('payments-mock-callback', callback.statusCode);
      if (callback.statusCode !== 200 || !callback.body?.success || !callback.body.wallet) {
        throw new Error(`mock-callback HTTP ${callback.statusCode}: ${callback.rawBody.slice(0, 120)}`);
      }
      const afterGalleons = Number(callback.body.wallet.galleons);
      if (afterGalleons !== beforeGalleons + Number(pkg.galleonsAmount)) {
        this.metrics.inc('balance_mismatches');
        this.metrics.addErrorSample({
          atMs: Date.now() - this.metrics.startedAtMs,
          botIndex: this.index,
          playerId: this.accountId,
          source: 'http.payment_mock_callback',
          code: 'BALANCE_MISMATCH',
          message: `Expected ${beforeGalleons + Number(pkg.galleonsAmount)} after +${pkg.galleonsAmount} package, got ${afterGalleons}`,
        });
      }
      this.wallet = {
        galleons: afterGalleons,
        tickets: Number(callback.body.wallet.tickets),
        version: BigInt(callback.body.wallet.version ?? 0),
      };
      this.expectedGalleons = afterGalleons;
      this.expectedTickets = this.wallet.tickets;
      this.metrics.recordLatency('http.payment_mock_callback', performance.now() - cbStart);
      this.metrics.inc('mock_payments_completed');

      const replay = await this.http.request<{ success: boolean; wallet?: { galleons: number } }>(
        'POST', `/api/payments/orders/${orderId}/mock-callback`,
        { cookie: this.cookie, json: {}, timeoutMs: config.handshakeTimeoutMs },
      );
      this.metrics.recordHttpStatus('payments-mock-callback-replay', replay.statusCode);
      if (replay.statusCode === 200 && replay.body?.wallet && Number(replay.body.wallet.galleons) !== afterGalleons) {
        this.metrics.inc('duplicate_payment_credits');
        this.metrics.addErrorSample({
          atMs: Date.now() - this.metrics.startedAtMs,
          botIndex: this.index,
          playerId: this.accountId,
          source: 'http.payment_mock_callback_replay',
          code: 'DUPLICATE_CREDIT',
          message: `Replayed mock callback changed galleons from ${afterGalleons} to ${replay.body.wallet.galleons}`,
        });
      }
    } catch (err) {
      this.metrics.inc('mock_payment_failures');
      this.metrics.addErrorSample({
        atMs: Date.now() - this.metrics.startedAtMs,
        botIndex: this.index,
        playerId: this.accountId,
        source: 'http.mock_payment_flow',
        code: 'FLOW_FAILED',
        message: err instanceof Error ? err.message : String(err),
      });
    }
  }

  private async connectAndJoin(config: LoadConfig, preferredInstanceId: string): Promise<void> {
    if (this.closed) return;
    this.phase = 'connecting';
    this.welcomed = false;
    this.joined = false;

    const ws = new BinaryWebSocket({
      url: this.baseWsUrl,
      cookie: this.cookie,
      origin: this.http.origin,
      maxMessageBytes: Math.max(1_048_576, this.maxEnvelopeBytes),
      handshakeTimeoutMs: config.handshakeTimeoutMs,
      onBinary: (data, receivedAt) => this.onBinary(data, receivedAt),
      onClose: (code, reason, wasClean) => this.onWsClose(code, reason, wasClean),
      onError: (err) => {
        if (!(err instanceof WsUpgradeError)) {
          this.metrics.inc('ws_transport_errors');
        }
      },
    });
    this.ws = ws;

    try {
      await ws.connect();
    } catch (err) {
      if (this.closed) return;
      if (err instanceof WsUpgradeError) {
        this.metrics.recordHttpStatus('ws-upgrade', err.statusCode);
        this.metrics.addErrorSample({
          atMs: Date.now() - this.metrics.startedAtMs,
          botIndex: this.index,
          playerId: this.accountId,
          source: 'ws.upgrade',
          code: `HTTP_${err.statusCode}`,
          message: err.responseBody.slice(0, 200),
        });
      } else {
        this.metrics.inc('ws_upgrade_network_errors');
        this.metrics.addErrorSample({
          atMs: Date.now() - this.metrics.startedAtMs,
          botIndex: this.index,
          playerId: this.accountId,
          source: 'ws.upgrade',
          code: 'NETWORK_ERROR',
          message: err instanceof Error ? err.message : String(err),
        });
      }
      throw err;
    }

    if (this.closed) {
      ws.terminate();
      return;
    }

    this.phase = 'joining';
    this.hooks.onConnectedChange(this, true);
    this.metrics.inc('ws_connected_total');

    this.send(MessageType.CLIENT_HELLO, ClientHello.create({
      protocolVersion: PROTOCOL_VERSION,
      sessionToken: '',
      clientBuild: 'hogsmeade-load-bot/1.0',
      deviceLabel: 'headless:node22',
    }), undefined, 'ws.hello');

    const inputPeriod = 1000 / config.inputHz;
    this.nextInputAt = performance.now() + inputPeriod;
    void preferredInstanceId;
  }

  sendJoinWorld(preferredInstanceId = ''): void {
    const joinStart = performance.now();
    this.send(MessageType.JOIN_WORLD, JoinWorld.create({
      districtId: this.districtId,
      preferredInstanceId,
    }), undefined, 'ws.join');
    void joinStart;
  }

  private send<T>(
    type: MessageType,
    payload: T,
    requestId?: string,
    trackedCommand?: string,
    meta?: Record<string, unknown>,
  ): string {
    const ws = this.ws;
    if (!ws || !ws.isOpen) return '';
    const rid = requestId ?? (trackedCommand ? uuid() : '');
    let bytes: Uint8Array;
    try {
      bytes = encodeEnvelope(type, payload, {
        sequence: this.outSeq++,
        requestId: rid,
        serverTick: this.serverTick,
      });
    } catch (err) {
      this.metrics.inc('encode_errors');
      this.metrics.addErrorSample({
        atMs: Date.now() - this.metrics.startedAtMs,
        botIndex: this.index,
        playerId: this.playerId,
        source: 'encode',
        code: 'ENCODE_ERROR',
        message: String(err),
      });
      return '';
    }

    if (bytes.byteLength > this.maxEnvelopeBytes) {
      this.metrics.inc('outbound_envelope_too_large');
      return '';
    }

    const sent = ws.sendBinary(bytes);
    if (!sent) {
      this.metrics.inc('ws_send_dropped');
      return '';
    }
    this.metrics.recordOutbound(type, bytes.byteLength, bytes.byteLength + (bytes.byteLength <= 125 ? 6 : bytes.byteLength <= 65535 ? 8 : 14));

    if (trackedCommand && rid) {
      const timeoutMs = this.config.requestTimeoutMs;
      const inputSeq = meta?.inputSeq as bigint | undefined;
      const timer = setTimeout(() => {
        const req = this.pendingRequests.get(rid);
        this.pendingRequests.delete(rid);
        if (req) this.settlePending(req);
        if (req?.inputSeq !== undefined) this.pendingByInputSeq.delete(req.inputSeq);
        this.metrics.recordTimeout(trackedCommand, this.index, this.playerId || this.accountId, `No response for ${trackedCommand}`, rid);
      }, timeoutMs);
      this.pendingRequests.set(rid, { command: trackedCommand, sentAt: performance.now(), timer, meta, inputSeq });
      if (inputSeq !== undefined) {
        this.pendingByInputSeq.set(inputSeq, rid);
      }
    }
    return rid;
  }

  private readonly pendingByInputSeq = new Map<bigint, string>();
  private readonly recentClearHolds = new Map<bigint, number>();

  private resolvePending(requestId: string, command: string, receivedAt: number): PendingRequest | undefined {
    if (!requestId) return undefined;
    const pending = this.pendingRequests.get(requestId);
    if (!pending) return undefined;
    clearTimeout(pending.timer);
    this.pendingRequests.delete(requestId);
    this.settlePending(pending);
    if (pending.inputSeq !== undefined) this.pendingByInputSeq.delete(pending.inputSeq);
    this.metrics.recordLatency(command, receivedAt - pending.sentAt);
    return pending;
  }

  private failPending(requestId: string, code: number, message: string, receivedAt: number): boolean {
    if (!requestId) return false;
    const pending = this.pendingRequests.get(requestId);
    if (!pending) return false;
    clearTimeout(pending.timer);
    this.pendingRequests.delete(requestId);
    this.settlePending(pending);
    if (pending.inputSeq !== undefined) this.pendingByInputSeq.delete(pending.inputSeq);
    this.metrics.recordLatency(pending.command, receivedAt - pending.sentAt);
    this.metrics.recordCommandFailure(pending.command, code, message, this.index, this.playerId, requestId);
    if (pending.meta?.onFailure) {
      (pending.meta.onFailure as (code: ErrorCode) => void)(code);
    }
    return true;
  }

  private onBinary(data: Buffer, receivedAt: number): void {
    if (this.closed) return;
    let decoded;
    try {
      decoded = decodeEnvelope(data, Math.max(1_048_576, this.maxEnvelopeBytes));
    } catch (err) {
      this.metrics.inc('decode_errors');
      this.metrics.addErrorSample({
        atMs: Date.now() - this.metrics.startedAtMs,
        botIndex: this.index,
        playerId: this.playerId,
        source: 'decode',
        code: 'DECODE_ERROR',
        message: err instanceof Error ? err.message : String(err),
      });
      return;
    }

    this.serverTick = decoded.serverTick;
    this.metrics.recordInbound(decoded.type, data.byteLength, data.byteLength + (data.byteLength <= 125 ? 2 : data.byteLength <= 65535 ? 4 : 10));

    switch (decoded.type) {
      case MessageType.WELCOME:
        this.onWelcome(decoded.payload as Welcome);
        break;
      case MessageType.INSTANCE_ASSIGNED:
        this.onInstanceAssigned(decoded.payload as InstanceAssigned, receivedAt);
        break;
      case MessageType.SNAPSHOT:
        this.onSnapshot(decoded.payload as Snapshot, decoded.serverTick, receivedAt);
        break;
      case MessageType.CHUNK_DESCRIPTOR:
        this.onChunkDescriptor(decoded.payload as ChunkDescriptor, decoded.requestId, receivedAt, data.byteLength);
        break;
      case MessageType.WALLET_BALANCE:
        this.onWalletBalance(decoded.payload as WalletBalance, 'ws.WalletBalance');
        break;
      case MessageType.SHOP_CATALOG:
        this.catalogItems = (decoded.payload as ShopCatalog).items;
        break;
      case MessageType.MAGIC_STATE:
      case MessageType.SPELL_EFFECT:
        break;
      case MessageType.PURCHASE_RESULT:
        this.onPurchaseResult(decoded.payload as PurchaseResult, decoded.requestId, receivedAt);
        break;
      case MessageType.ACTION_RESULT:
        this.onActionResult(decoded.payload as ActionResult, decoded.requestId, receivedAt);
        break;
      case MessageType.MINI_GAME_STATE:
        this.onMiniGameState(decoded.payload as MiniGameState, decoded.requestId, receivedAt);
        break;
      case MessageType.MINI_GAME_END:
        this.onMiniGameEnd(decoded.payload as MiniGameEnd, receivedAt);
        break;
      case MessageType.TRANSFER_BEGIN:
        this.onTransferBegin(decoded.payload as TransferBegin);
        break;
      case MessageType.PING: {
        const ping = decoded.payload as Ping;
        this.send(MessageType.PONG, Pong.create({
          nonce: ping.nonce,
          serverTimeUnixMs: BigInt(Date.now()),
          serverTick: this.serverTick,
        }));
        break;
      }
      case MessageType.PONG:
        this.onPong(decoded.payload as Pong, receivedAt);
        break;
      case MessageType.ERROR: {
        const err = decoded.payload as ProtocolError;
        this.metrics.recordProtocolError(this.index, this.playerId || this.accountId, err.code, err.message, err.fatal, decoded.requestId || err.requestId);
        this.failPending(decoded.requestId || err.requestId, err.code, err.message, receivedAt);
        if (err.code === ErrorCode.RESYNC_REQUIRED || err.code === ErrorCode.STALE_FENCING_SESSION) {
          this.send(MessageType.RESYNC_REQUEST, ResyncRequest.create({
            lastKnownServerTick: this.serverTick,
            reason: 'load_bot_error_recovery',
          }));
        }
        break;
      }
      default:
        this.metrics.inc(`unexpected_inbound:${decoded.type}`);
        break;
    }
  }

  private onWelcome(welcome: Welcome): void {
    this.resolvePendingByCommand('ws.hello', performance.now());
    if (welcome.protocolVersion !== PROTOCOL_VERSION) {
      this.metrics.inc('protocol_version_mismatches');
      this.ws?.close(1002, 'protocol version mismatch');
      return;
    }
    this.welcomed = true;
    this.playerId = welcome.playerId;
    this.fencingSessionId = welcome.fencingSessionId;
    this.tickRateHz = welcome.tickRateHz || 20;
    this.snapshotRateHz = welcome.snapshotRateHz || 10;
    this.maxEnvelopeBytes = welcome.maxEnvelopeBytes || 16 * 1024;
    if (this.pendingHandoff) {
      this.send(MessageType.TRANSFER_COMPLETE, TransferComplete.create({
        transferId: this.pendingHandoff.transferId,
        fencingSessionId: this.pendingHandoff.fencingSessionId,
      }));
    }
    this.sendJoinWorld(this.pendingHandoff?.instanceId ?? '');
  }

  private onInstanceAssigned(assigned: InstanceAssigned, receivedAt: number): void {
    const wasRejoin = this.everJoined;
    this.resolvePendingByCommand('ws.join', receivedAt);
    this.instanceId = assigned.instanceId;
    this.originChunkX = assigned.districtOriginChunkX;
    this.originChunkY = assigned.districtOriginChunkY;
    this.fencingSessionId = assigned.fencingSessionId;
    this.pendingHandoff = null;
    this.joined = true;
    this.phase = 'active';
    this.lastSnapshotTick = 0n;
    this.pendingInputs.length = 0;
    this.roamChunk = null;
    this.navTarget = null;
    this.doorRoute = null;
    this.doorArrived = false;
    this.hasServerPosition = false;
    this.interiorId = '';
    this.interiorVisitKey = '';
    this.satisfiedInteriorVisitKey = '';
    this.inFlightChunks.clear();
    this.nextChunkCheckAt = performance.now() + 100;
    this.nearbyPlayers.clear();
    this.hooks.onInstanceObserved(this, assigned.instanceId, assigned.districtId);
    this.hooks.onConnectedChange(this, true);

    if (!wasRejoin) {
      this.everJoined = true;
      this.metrics.inc('world_joined_total');
    } else {
      this.metrics.inc('world_reattached_total');
    }

    const targetUrl = assigned.endpointUrl;
    if (targetUrl && assigned.transferToken) {
      const normalizedTarget = normalizeWs(targetUrl, this.http.origin);
      if (normalizedTarget !== normalizeWs(this.baseWsUrl, this.http.origin)) {
        void this.handoffReconnect(normalizedTarget, assigned.transferToken, assigned.fencingSessionId);
        return;
      }
    }

    if (this.isReconnectSample && this.nextReconnectAt === 0) {
      this.nextReconnectAt = performance.now() + (15 + this.rand() * 20) * 1000;
    }
  }

  private onSnapshot(snapshot: Snapshot, envelopeTick: bigint, receivedAt: number): void {
    const tick = envelopeTick > 0n ? envelopeTick : snapshot.baseTick;
    const expectedStep = BigInt(Math.max(1, Math.round(this.tickRateHz / Math.max(1, this.snapshotRateHz))));

    if (this.lastSnapshotTick > 0n) {
      const diff = tick - this.lastSnapshotTick;
      if (diff === 0n) {
        this.metrics.inc('snapshot_duplicates');
      } else if (diff < 0n) {
        this.metrics.inc('snapshot_out_of_order');
      } else if (diff > expectedStep) {
        const missed = Number(diff / expectedStep) - 1;
        if (missed > 0) {
          this.metrics.inc('snapshot_gap_events');
          this.metrics.inc('snapshot_missed_ticks_observed', missed);
        } else {
          this.metrics.inc('snapshot_irregular_tick_steps');
        }
      }
    }
    this.lastSnapshotTick = tick;

    if (snapshot.isFull) {
      this.metrics.inc('snapshots_full');
      this.nearbyPlayers.clear();
    } else {
      this.metrics.inc('snapshots_delta');
    }

    for (const removedId of snapshot.removedPlayerIds) {
      this.nearbyPlayers.delete(removedId);
    }

    let selfSeen = false;
    for (const p of snapshot.players) {
      const px = p.position?.x ?? 0;
      const py = p.position?.y ?? 0;
      const existing = this.nearbyPlayers.get(p.playerId);
      if (existing) {
        existing.x = px;
        existing.y = py;
        existing.interiorId = p.interiorId;
      } else {
        this.nearbyPlayers.set(p.playerId, { x: px, y: py, interiorId: p.interiorId });
      }
      if (p.playerId === this.playerId) {
        selfSeen = true;
        this.serverX = px;
        this.serverY = py;
        const interiorChanged = this.interiorId !== p.interiorId;
        this.interiorId = p.interiorId;
        this.seatId = p.seatId;
        if (!this.hasServerPosition || interiorChanged) {
          this.x = px;
          this.y = py;
          this.hasServerPosition = true;
        } else if (this.seatId.length === 0 && receivedAt >= this.nextReconcileAt) {
          this.nextReconcileAt = receivedAt + 200;
          const dt = 1 / this.config.inputHz;
          const colliders = this.interiorId
            ? this.topology.findInterior(this.districtId, this.interiorId)?.collisions ?? []
            : this.topology.collidersAt(this.districtId, px, py);
          let rx = px;
          let ry = py;
          for (const pendingInput of this.pendingInputs) {
            if (pendingInput.moveX === 0 && pendingInput.moveY === 0) continue;
            const next = moveCircle(rx, ry, pendingInput.moveX * 170 * dt, pendingInput.moveY * 170 * dt, 10, colliders);
            rx = next.x;
            ry = next.y;
          }
          const errorDist = Math.hypot(rx - this.x, ry - this.y);
          if (errorDist > 48) {
            this.x = rx;
            this.y = ry;
          } else if (errorDist > 1) {
            this.x += (rx - this.x) * 0.5;
            this.y += (ry - this.y) * 0.5;
          }
        }
        if (interiorChanged) {
          this.navTarget = null;
          this.doorRoute = null;
          if (p.interiorId.length > 0) {
            this.interiorVisitSeq += 1;
            this.interiorVisitKey = `${p.interiorId}#${this.interiorVisitSeq}`;
            this.satisfiedInteriorVisitKey = '';
            this.metrics.inc('interior_visits_total');
          } else {
            this.satisfiedInteriorVisitKey = '';
          }
          this.nextChunkCheckAt = receivedAt + 50;
        }
      }
    }

    if (!selfSeen) {
      this.metrics.inc('self_missing_in_snapshot');
    }

    const ack = snapshot.lastProcessedInputSeq;
    if (ack < this.lastAckedInputSeq) {
      this.metrics.inc('input_ack_regressions');
    } else {
      this.lastAckedInputSeq = ack;
    }
    while (this.pendingInputs.length > 0 && this.pendingInputs[0].seq <= ack) {
      const input = this.pendingInputs.shift()!;
      this.metrics.recordLatency('ws.input_ack', receivedAt - input.sentAt);
    }
    if (this.pendingInputs.length > 200) {
      const dropped = this.pendingInputs.splice(0, this.pendingInputs.length - 200);
      for (let i = 0; i < dropped.length; i += 1) {
        this.metrics.histogram('ws.input_ack').recordTimeout();
      }
      this.metrics.inc('input_ack_timeouts', dropped.length);
    }

    if (snapshot.snowUpdates.length > 0) {
      const { chunkX, chunkY } = chunkFromWorld(this.x, this.y);
      this.topology.applySnowDeltas(this.districtId, chunkX, chunkY, snapshot.snowUpdates);
    }

    if (snapshot.isFull || tick - this.lastSnapshotAckTick >= expectedStep * BigInt(Math.max(1, Math.floor(this.snapshotRateHz / 2)))) {
      this.lastSnapshotAckTick = tick;
      this.send(MessageType.SNAPSHOT_ACK, SnapshotAck.create({ serverTick: tick }));
    }
  }

  private onChunkDescriptor(chunk: ChunkDescriptor, requestId: string, receivedAt: number, byteLength: number): void {
    this.resolvePending(requestId, 'ws.chunk', receivedAt);
    this.inFlightChunks.delete(`${chunk.chunkX},${chunk.chunkY}`);
    this.metrics.inc('chunks_received');
    this.topology.totalChunkBytesReceived += byteLength;
    this.topology.ingest(this.districtId, chunk, byteLength);
  }

  private pendingEconomyOps = 0;
  private pendingGalleonDelta = 0;
  private pendingTicketDelta = 0;
  private pendingAsyncRewardTickets = 0;

  get expectedFinalTickets(): number {
    return (this.expectedTickets ?? this.wallet.tickets) + this.pendingAsyncRewardTickets;
  }

  get unconfirmedRewardTickets(): number {
    return this.pendingAsyncRewardTickets;
  }

  private beginEconomyOp(deltaG: number, deltaT = 0): void {
    this.pendingEconomyOps += 1;
    this.pendingGalleonDelta += deltaG;
    this.pendingTicketDelta += deltaT;
    this.expectedGalleons = (this.expectedGalleons ?? this.wallet.galleons) + deltaG;
    if (deltaT !== 0) {
      this.expectedTickets = (this.expectedTickets ?? this.wallet.tickets) + deltaT;
    }
  }

  private settlePending(pending: PendingRequest): void {
    if (pending.settled) return;
    pending.settled = true;
    if (pending.meta?.isEconomy === true) {
      this.pendingEconomyOps = Math.max(0, this.pendingEconomyOps - 1);
      this.pendingGalleonDelta -= Number(pending.meta.deltaG ?? 0);
      this.pendingTicketDelta -= Number(pending.meta.deltaT ?? 0);
    }
    if (pending.meta?.onSettled) {
      (pending.meta.onSettled as () => void)();
    }
  }

  private resyncExpectedOnNextWallet = false;

  private updateWalletFromServer(galleons: number, tickets: number, version: bigint, source: string, allowPreRewardSnapshot = false): void {
    if (version < this.wallet.version) {
      this.metrics.inc('stale_wallet_versions_ignored');
      return;
    }
    this.wallet = { galleons, tickets, version };
    if (this.resyncExpectedOnNextWallet) {
      this.resyncExpectedOnNextWallet = false;
      this.expectedGalleons = galleons + this.pendingGalleonDelta;
      this.expectedTickets = tickets + this.pendingTicketDelta;
      return;
    }

    const settledG = (this.expectedGalleons ?? galleons) - this.pendingGalleonDelta;
    const settledT = (this.expectedTickets ?? tickets) - this.pendingTicketDelta;

    if (this.pendingAsyncRewardTickets > 0 && tickets >= settledT + this.pendingAsyncRewardTickets) {
      this.expectedTickets = settledT + this.pendingAsyncRewardTickets + this.pendingTicketDelta;
      this.pendingAsyncRewardTickets = 0;
      this.metrics.inc('minigame_async_rewards_confirmed');
    } else if (this.pendingAsyncRewardTickets > 0 && tickets >= settledT && galleons === settledG) {
      this.metrics.inc('minigame_reward_pending_async');
      return;
    }

    if (allowPreRewardSnapshot && tickets < settledT && galleons === settledG) {
      this.metrics.inc('minigame_end_pre_reward_wallet');
      return;
    }

    if (galleons !== settledG) {
      this.metrics.inc('balance_mismatches');
      this.metrics.addErrorSample({
        atMs: Date.now() - this.metrics.startedAtMs,
        botIndex: this.index,
        playerId: this.playerId,
        source,
        code: 'GALLEONS_MISMATCH',
        message: `Expected settled galleons=${settledG} (inFlightDelta=${this.pendingGalleonDelta}), got ${galleons} (tickets=${tickets}, v=${version})`,
      });
      this.expectedGalleons = galleons + this.pendingGalleonDelta;
    }
    if (tickets !== settledT) {
      this.metrics.inc('balance_mismatches');
      this.metrics.addErrorSample({
        atMs: Date.now() - this.metrics.startedAtMs,
        botIndex: this.index,
        playerId: this.playerId,
        source,
        code: 'TICKETS_MISMATCH',
        message: `Expected settled tickets=${settledT} (inFlightDelta=${this.pendingTicketDelta}), got ${tickets} (galleons=${galleons}, v=${version})`,
      });
      this.expectedTickets = tickets + this.pendingTicketDelta;
    }
  }

  private onWalletBalance(balance: WalletBalance, source: string): void {
    this.updateWalletFromServer(Number(balance.galleons), Number(balance.tickets), balance.version, source);
  }

  private onPurchaseResult(result: PurchaseResult, requestId: string, receivedAt: number): void {
    const pending = this.resolvePending(requestId, 'ws.purchase', receivedAt);
    if (!result.success) {
      if (pending?.meta?.onFailure) {
        (pending.meta.onFailure as () => void)();
      }
      this.metrics.recordCommandFailure('ws.purchase', result.errorCode, `Purchase failed for ${result.itemId}`, this.index, this.playerId, requestId);
      return;
    }
    this.metrics.inc('purchases_succeeded');
    if (result.wallet) {
      this.updateWalletFromServer(Number(result.wallet.galleons), Number(result.wallet.tickets), result.wallet.version, 'ws.PurchaseResult');
    }
  }

  private onActionResult(result: ActionResult, envelopeRequestId: string, receivedAt: number): void {
    const key = result.requestId || envelopeRequestId;
    let pending: PendingRequest | undefined;
    let command = 'ws.action_untracked';
    let resolvedKey = key;

    if (key) {
      command = this.pendingRequests.get(key)?.command ?? command;
      pending = this.resolvePending(key, command, receivedAt);
    }

    if (result.inputSeq > 0n && result.message.startsWith('Снег расчищен')) {
      const holdSentAt = this.recentClearHolds.get(result.inputSeq);
      this.recentClearHolds.delete(result.inputSeq);
      command = 'ws.clear_snow_complete';
      this.metrics.recordLatency(command, holdSentAt !== undefined ? receivedAt - holdSentAt : 0);
      this.metrics.inc('snow_clear_completed');
      pending = { command, sentAt: holdSentAt ?? receivedAt, timer: setTimeout(() => undefined, 0), settled: true };
      resolvedKey = `clear:${result.inputSeq}`;
      if (result.success && result.wallet && result.message.includes('+1 билет')) {
        const prevT = this.expectedTickets ?? this.wallet.tickets;
        if (Number(result.wallet.tickets) !== prevT + 1) {
          this.metrics.inc('balance_mismatches');
          this.metrics.addErrorSample({
            atMs: Date.now() - this.metrics.startedAtMs,
            botIndex: this.index,
            playerId: this.playerId,
            source: 'ws.clear_snow_complete',
            code: 'TICKET_REWARD_MISMATCH',
            message: `Expected ${prevT + 1} tickets after +1 snow clear reward, got ${result.wallet.tickets}`,
          });
        }
        this.expectedTickets = Number(result.wallet.tickets);
      }
    } else if (!pending && result.inputSeq > 0n) {
      const byInput = this.pendingByInputSeq.get(result.inputSeq);
      if (byInput) {
        const original = this.pendingRequests.get(byInput);
        if (original && original.command !== 'ws.clear_snow_start') {
          command = original.command;
          pending = this.resolvePending(byInput, command, receivedAt);
          resolvedKey = byInput;
        }
      }
    }

    if (result.wallet) {
      this.updateWalletFromServer(Number(result.wallet.galleons), Number(result.wallet.tickets), result.wallet.version, `ws.ActionResult(${command})`);
    }

    if (!result.success) {
      const snowballCapped = command === 'ws.throw_snowball' && result.message.includes('лимит снежков');
      if (snowballCapped) {
        this.nextSnowballAt = performance.now() + 6000 + this.rand() * 6000;
        this.metrics.inc('snowball_instance_cap_backoffs');
      }
      const snowballCooldown = command === 'ws.throw_snowball' && result.errorCode === ErrorCode.RATE_LIMITED;
      const expectedConflict = (result.errorCode === ErrorCode.CONFLICT
        && (result.message.includes('уже расчищен') || result.message.includes('уже занято') || result.message.includes('прервана') || snowballCapped))
        || snowballCooldown;
      if (resolvedKey) {
        this.metrics.recordCommandFailure(command, result.errorCode, result.message, this.index, this.playerId, resolvedKey, expectedConflict);
      } else if (!expectedConflict) {
        this.metrics.inc(`action_failure_untracked:${result.errorCode}`);
      } else {
        this.metrics.inc('business_rejections_total');
      }
      if (pending?.meta?.onFailure) {
        (pending.meta.onFailure as (code: ErrorCode) => void)(result.errorCode);
      }
      return;
    }

    if (resolvedKey) {
      this.metrics.inc(`${command}_succeeded`);
    }
    if (pending?.meta?.onSuccess) {
      (pending.meta.onSuccess as () => void)();
    }
  }

  private onMiniGameState(state: MiniGameState, requestId: string, receivedAt: number): void {
    const parsed = parseMiniGameState(state.stateJson);
    if (!parsed) {
      this.metrics.inc('minigame_state_parse_errors');
      this.metrics.addErrorSample({
        atMs: Date.now() - this.metrics.startedAtMs,
        botIndex: this.index,
        playerId: this.playerId,
        source: 'ws.MiniGameState',
        code: 'INVALID_JSON',
        message: `Cannot parse state_json for match ${state.matchId}`,
      });
      return;
    }

    const isNewMatch = this.activeMatchId !== state.matchId;
    this.activeMatchId = state.matchId;
    this.activeGameKind = state.gameKind;
    this.miniState = parsed;

    if (requestId) {
      const pending = this.pendingRequests.get(requestId);
      if (pending) {
        this.resolvePending(requestId, pending.command, receivedAt);
      }
    }

    if (isNewMatch) {
      this.miniLastHandledSeq = -1;
      this.snapMemory.observe(parsed.board);
      this.metrics.inc(`minigame_started:${miniGameKey(state.gameKind)}`);
      if (parsed.phase === 'waiting' && state.gameKind === MiniGameKind.GOBSTONES) {
        this.gobstonesWaitingMatchId = state.matchId;
        this.pairing.registerWaitingGobstones(this.index, state.matchId);
      }
    }

    if (parsed.phase === 'active' && parsed.turn?.playerId === this.playerId && parsed.lastSeq !== this.miniLastHandledSeq) {
      this.miniMoveReadyAt = performance.now() + 150 + this.rand() * 500;
    }
  }

  private readonly processedRewardMatches = new Set<string>();

  private onMiniGameEnd(end: MiniGameEnd, receivedAt: number): void {
    const result = parseMiniGameResult(end.resultJson);
    const isDuplicateEnd = this.processedRewardMatches.has(end.matchId);
    if (isDuplicateEnd) {
      this.metrics.inc('minigame_end_redeliveries');
    } else {
      this.processedRewardMatches.add(end.matchId);
      this.metrics.inc(`minigame_ended:${miniGameKey(end.gameKind)}`);
      if (end.reason === 'puzzle_solved') {
        this.metrics.inc('chess_puzzles_solved');
      }
    }
    if (result) {
      this.hooks.onRewardKeyObserved(this, result.rewardIdempotencyKey, end.matchId);
      const myReward = result.rewards.find((r) => r.playerId === this.playerId);
      if (!isDuplicateEnd && myReward && myReward.tickets > 0) {
        const base = this.expectedTickets ?? this.wallet.tickets;
        if (end.wallet && Number(end.wallet.tickets) >= base + myReward.tickets) {
          this.expectedTickets = base + myReward.tickets;
        } else {
          this.pendingAsyncRewardTickets += myReward.tickets;
          this.metrics.inc('minigame_async_rewards_pending');
        }
      }
      if (result.scores && !(this.playerId in result.scores)) {
        this.metrics.inc('minigame_result_missing_player');
      }
    } else {
      this.metrics.inc('minigame_result_parse_errors');
    }
    if (end.wallet) {
      this.updateWalletFromServer(Number(end.wallet.galleons), Number(end.wallet.tickets), end.wallet.version, 'ws.MiniGameEnd', true);
    }
    if (this.activeMatchId === end.matchId) {
      this.activeMatchId = '';
      this.miniState = null;
      this.miniLastHandledSeq = -1;
    }
    void receivedAt;
  }

  private onTransferBegin(transfer: TransferBegin): void {
    this.metrics.inc('handoffs_started');
    this.pendingHandoff = {
      transferId: transfer.transferId,
      instanceId: transfer.instanceId,
      fencingSessionId: transfer.fencingSessionId,
      endpointUrl: transfer.endpointUrl,
      transferToken: transfer.transferToken,
    };
    this.fencingSessionId = transfer.fencingSessionId;
    this.send(MessageType.TRANSFER_COMPLETE, TransferComplete.create({
      transferId: transfer.transferId,
      fencingSessionId: transfer.fencingSessionId,
    }));
    const target = normalizeWs(transfer.endpointUrl, this.http.origin);
    if (target && target !== normalizeWs(this.baseWsUrl, this.http.origin)) {
      void this.handoffReconnect(target, transfer.transferToken, transfer.fencingSessionId);
    }
  }

  private async handoffReconnect(targetUrl: string, _token: string, fencing: bigint): Promise<void> {
    this.metrics.inc('handoff_reconnects');
    const old = this.ws;
    this.ws = null;
    this.welcomed = false;
    this.joined = false;
    if (old) {
      old.terminate();
    }
    const ws = new BinaryWebSocket({
      url: targetUrl,
      cookie: this.cookie,
      origin: this.http.origin,
      maxMessageBytes: Math.max(1_048_576, this.maxEnvelopeBytes),
      onBinary: (data, receivedAt) => this.onBinary(data, receivedAt),
      onClose: (code, reason, wasClean) => this.onWsClose(code, reason, wasClean),
      onError: () => undefined,
    });
    this.ws = ws;
    try {
      await ws.connect();
      this.hooks.onConnectedChange(this, true);
      this.send(MessageType.CLIENT_HELLO, ClientHello.create({
        protocolVersion: PROTOCOL_VERSION,
        sessionToken: '',
        clientBuild: 'hogsmeade-load-bot/1.0',
        deviceLabel: 'headless:node22',
      }), undefined, 'ws.hello');
      void fencing;
    } catch {
      this.scheduleReconnect(500);
    }
  }

  private onPong(pong: Pong, receivedAt: number): void {
    const sentAt = this.pendingPings.get(pong.nonce);
    if (sentAt !== undefined) {
      this.pendingPings.delete(pong.nonce);
      this.metrics.recordLatency('ws.ping_pong', receivedAt - sentAt);
    }
  }

  private onWsClose(code: number, reason: string, wasClean: boolean): void {
    this.welcomed = false;
    this.joined = false;
    for (const pending of this.pendingRequests.values()) {
      clearTimeout(pending.timer);
      this.settlePending(pending);
    }
    this.pendingRequests.clear();
    this.pendingByInputSeq.clear();
    this.recentClearHolds.clear();
    this.pendingPings.clear();
    this.inFlightChunks.clear();
    this.resyncExpectedOnNextWallet = true;
    this.doorArrived = false;
    this.pendingDoorTarget = null;
    this.nearbyPlayers.clear();
    this.hooks.onConnectedChange(this, false);

    if (this.closed) {
      this.phase = 'closed';
      return;
    }

    if (this.intentionalDisconnect) {
      this.intentionalDisconnect = false;
      this.metrics.inc('intentional_reconnect_disconnects');
    } else if (wasClean && code === 1000) {
      this.metrics.inc('clean_server_closes');
    } else {
      this.metrics.inc('unexpected_disconnects');
      this.metrics.addErrorSample({
        atMs: Date.now() - this.metrics.startedAtMs,
        botIndex: this.index,
        playerId: this.playerId || this.accountId,
        source: 'ws.close',
        code: `WS_${code}`,
        message: reason || 'unexpected close',
      });
    }

    if (!this.reconnectInProgress) {
      const delay = 400 + this.rand() * 1200;
      this.scheduleReconnect(delay);
    }
  }

  private scheduleReconnect(delayMs: number): void {
    if (this.closed || this.reconnectInProgress) return;
    this.reconnectInProgress = true;
    this.phase = 'connecting';
    const timer = setTimeout(() => {
      this.reconnectInProgress = false;
      if (this.closed) return;
      this.metrics.inc('reconnect_attempts');
      void this.connectAndJoin(this.config, '').then(() => {
        if (!this.closed) this.metrics.inc('reconnect_successes');
      }).catch(() => {
        if (!this.closed) this.scheduleReconnect(Math.min(10_000, delayMs * 2));
      });
    }, delayMs);
    timer.unref();
  }

  private fail(message: string): void {
    if (this.phase === 'failed') return;
    this.phase = 'failed';
    this.metrics.inc('bot_start_failures');
    this.metrics.addErrorSample({
      atMs: Date.now() - this.metrics.startedAtMs,
      botIndex: this.index,
      playerId: this.accountId,
      source: 'bot.start',
      code: 'START_FAILED',
      message,
    });
  }

  tick(now: number, config: LoadConfig): void {
    if (this.closed || this.phase === 'failed' || this.phase === 'idle') return;

    if (this.pendingHandoff) {
      return;
    }

    if (this.isActive) {
      if (config.enableMovement && now >= this.nextInputAt && !this.activeClearTile) {
        this.tickMovement(now, config);
      }
      if (config.enableChunks && now >= this.nextChunkCheckAt) {
        this.tickChunks(now, config);
      }
      if (this.activeClearTile && now >= this.activeClearTile.releaseAt) {
        const hold = this.activeClearTile;
        this.activeClearTile = null;
        this.send(MessageType.CLEAR_SNOW, ClearSnow.create({
          inputSeq: this.nextInputSeq(),
          chunkX: hold.chunkX,
          chunkY: hold.chunkY,
          tile: { x: hold.localX, y: hold.localY },
          active: false,
        }), undefined, 'ws.clear_snow_cancel');
        this.navTarget = null;
      }
      if (this.activeMatchId && this.miniState && now >= this.miniMoveReadyAt) {
        this.tickMiniGameMove(now);
      }
      if (now >= this.nextSnowballAt && config.enableSnowballs) {
        this.nextSnowballAt = now + randRange(this.rand, config.snowballIntervalSec) * 1000;
        this.doThrowSnowball();
      }
      if (now >= this.nextClearSnowAt && config.enableClearSnow && !this.activeClearTile) {
        this.nextClearSnowAt = now + randRange(this.rand, config.clearSnowIntervalSec) * 1000;
        this.doClearSnow();
      }
      if (this.doorArrived && this.pendingDoorTarget && now >= this.nextDoorArrivalCheckAt) {
        this.nextDoorArrivalCheckAt = now + 120;
        if (Math.hypot(this.pendingDoorTarget.x - this.serverX, this.pendingDoorTarget.y - this.serverY) <= 48) {
          this.tryEnterPendingDoor();
        }
      }
      if (now >= this.nextDoorAt && config.enableDoors && !this.interiorId) {
        this.nextDoorAt = now + randRange(this.rand, config.doorIntervalSec) * 1000;
        this.doDoorOrInteraction(config);
      }
      if (this.interiorId && config.enableDoors && now >= this.nextIndoorTickAt) {
        this.nextIndoorTickAt = now + 450 + this.rand() * 250;
        this.doDoorOrInteraction(config);
      }
      if (now >= this.nextPurchaseAt && config.enableEconomy) {
        this.nextPurchaseAt = now + randRange(this.rand, config.purchaseIntervalSec) * 1000;
        this.doPurchaseOrConsume(config);
      }
      if (now >= this.nextMiniGameAt && config.enableMiniGames && !this.activeMatchId) {
        this.nextMiniGameAt = now + randRange(this.rand, config.miniGameIntervalSec) * 1000;
        this.doJoinMiniGame(config);
      }
      if (this.isHandoffSample && config.handoffSampleRate > 0 && now >= this.nextHandoffAt) {
        this.nextHandoffAt = now + (60 + this.rand() * 60) * 1000;
        this.doDistrictHandoff();
      }
      if (this.isReconnectSample && this.nextReconnectAt > 0 && now >= this.nextReconnectAt) {
        this.nextReconnectAt = now + (30 + this.rand() * 30) * 1000;
        this.intentionalDisconnect = true;
        this.ws?.terminate();
      }
    }

    if (this.isConnected && now >= this.nextPingAt) {
      this.nextPingAt = now + 5000 + this.rand() * 500;
      const nonce = this.nextPingNonce++;
      this.pendingPings.set(nonce, now);
      if (this.pendingPings.size > 4) {
        const oldest = this.pendingPings.keys().next().value;
        if (oldest !== undefined) this.pendingPings.delete(oldest);
      }
      this.send(MessageType.PING, Ping.create({
        nonce,
        clientTimeUnixMs: BigInt(Date.now()),
      }));
    }

    if (this.ws && this.ws.bufferedAmount > 65_536) {
      this.metrics.inc('bot_ws_backpressure_events');
    }
  }

  private nextInputSeq(): bigint {
    this.inputSeq += 1n;
    return this.inputSeq;
  }

  private tickMovement(now: number, config: LoadConfig): void {
    const period = 1000 / config.inputHz;
    this.nextInputAt = now + period;

    if (this.seatId) {
      this.sendInteraction(this.seatId, InteractionKind.STAND_UP);
      this.moveX = 0;
      this.moveY = 0;
    }

    if (this.activity !== 'none' && now > this.activityUntil) {
      this.activity = 'none';
      this.doorRoute = null;
      this.pendingDoorId = '';
      this.navTarget = null;
    }

    if (this.doorRoute && this.doorRoute.length > 0 && !this.interiorId) {
      while (this.doorRoute.length > 0 && Math.hypot(this.doorRoute[0].x - this.x, this.doorRoute[0].y - this.y) <= 22) {
        this.doorRoute.shift();
      }
      if (this.doorRoute.length === 0) {
        this.doorRoute = null;
        this.navTarget = null;
        this.doorArrived = true;
        return;
      }
      this.navTarget = this.doorRoute[0];
    } else if (this.doorArrived && !this.interiorId) {
      this.moveX = 0;
      this.moveY = 0;
    } else if (!this.navTarget) {
      this.pickRoamTarget(config);
    }

    let dx = 0;
    let dy = 0;
    if (this.navTarget) {
      const tx = this.navTarget.x - this.x;
      const ty = this.navTarget.y - this.y;
      const dist = Math.hypot(tx, ty);
      if (dist < 18) {
        this.navTarget = null;
      } else {
        dx = tx / dist;
        dy = ty / dist;
      }
    }

    this.moveX = dx;
    this.moveY = dy;
    if (dx !== 0 || dy !== 0) {
      this.facing = directionFromDelta(dx, dy, this.facing);
      if (!this.interiorId) {
        const colliders = this.topology.collidersAt(this.districtId, this.x, this.y);
        const dt = 1 / config.inputHz;
        const next = moveCircle(this.x, this.y, dx * 170 * dt, dy * 170 * dt, 10, colliders);
        this.x = next.x;
        this.y = next.y;
      } else {
        const interior = this.topology.findInterior(this.districtId, this.interiorId);
        const dt = 1 / config.inputHz;
        const next = moveCircle(this.x, this.y, dx * 170 * dt, dy * 170 * dt, 10, interior?.collisions ?? []);
        this.x = next.x;
        this.y = next.y;
      }
    }

    const seq = this.nextInputSeq();
    this.pendingInputs.push({ seq, sentAt: now, moveX: this.moveX, moveY: this.moveY });
    this.send(MessageType.INPUT_COMMAND, InputCommand.create({
      inputSeq: seq,
      moveX: this.moveX,
      moveY: this.moveY,
      facing: this.facing,
      interactPressed: false,
      clientTick: this.serverTick,
    }));
  }

  private pickRoamTarget(config: LoadConfig): void {
    if (this.interiorId) {
      const interior = this.topology.findInterior(this.districtId, this.interiorId);
      if (!interior) return;
      const exit = interior.exits[0];
      if (exit?.position) {
        this.navTarget = { x: exit.position.x, y: exit.position.y - 40 };
        return;
      }
      this.navTarget = { x: interior.spawnPoint?.x ?? this.x, y: interior.spawnPoint?.y ?? this.y };
      return;
    }

    if (!this.roamChunk || this.rand() < 0.35) {
      const cur = chunkFromWorld(this.x, this.y);
      const minCx = Math.max(this.originChunkX, cur.chunkX - 1);
      const maxCx = Math.min(this.originChunkX + 3, cur.chunkX + 1);
      const minCy = Math.max(this.originChunkY, cur.chunkY - 1);
      const maxCy = Math.min(this.originChunkY + 3, cur.chunkY + 1);
      this.roamChunk = {
        cx: minCx + Math.floor(this.rand() * (maxCx - minCx + 1)),
        cy: minCy + Math.floor(this.rand() * (maxCy - minCy + 1)),
      };
    }

    const { cx, cy } = this.roamChunk;
    const currentChunk = chunkFromWorld(this.x, this.y);
    const localX = 30 + Math.floor(this.rand() * 4);
    const localY = 30 + Math.floor(this.rand() * 4);
    let targetLocalX = localX;
    let targetLocalY = localY;
    if (this.rand() < 0.5) {
      targetLocalX = currentChunk.chunkX === cx ? 30 + Math.floor(this.rand() * 4) : (this.x < (cx * 64 + 32) * 32 ? 31 : 32);
    } else {
      targetLocalY = currentChunk.chunkY === cy ? 30 + Math.floor(this.rand() * 4) : (this.y < (cy * 64 + 32) * 32 ? 31 : 32);
    }
    const target = tileCenterWorld(cx, cy, targetLocalX, targetLocalY);
    void config;
    this.navTarget = target;
  }

  private tickChunks(now: number, config: LoadConfig): void {
    if (!this.hasServerPosition) {
      this.nextChunkCheckAt = now + 500;
      return;
    }
    this.nextChunkCheckAt = now + (this.interiorId ? 2000 : config.chunkRefreshSec * 1000);
    const district = this.topology.getDistrict(this.districtId);
    const plan = planChunkRequests({
      districtId: this.districtId,
      interiorId: this.interiorId,
      serverX: this.serverX,
      serverY: this.serverY,
      hasServerPosition: this.hasServerPosition,
      isLoaded: (cx, cy) => district.chunks.has(`${cx},${cy}`),
      isInFlight: (cx, cy) => this.inFlightChunks.has(`${cx},${cy}`),
      interiorVisitKey: this.interiorVisitKey,
      satisfiedInteriorVisitKey: this.satisfiedInteriorVisitKey,
      resolveInteriorOwner: (districtId, interiorId) => this.topology.resolveInteriorOwnerChunk(districtId, interiorId),
    });
    this.satisfiedInteriorVisitKey = plan.satisfiedInteriorVisitKey;

    for (const req of plan.requests) {
      const key = `${req.chunkX},${req.chunkY}`;
      this.inFlightChunks.add(key);
      const rid = this.send(MessageType.CHUNK_REQUEST, ChunkRequest.create({
        chunkX: req.chunkX,
        chunkY: req.chunkY,
      }), undefined, 'ws.chunk', {
        chunkKey: key,
        onSettled: () => this.inFlightChunks.delete(key),
      });
      if (!rid) {
        this.inFlightChunks.delete(key);
      } else {
        this.metrics.inc(this.interiorId ? 'interior_chunk_requests_total' : 'outdoor_chunk_requests_total');
      }
    }
  }

  private doThrowSnowball(): void {
    if (this.activeClearTile || !this.isActive || !this.hasServerPosition) return;
    const now = performance.now();
    if (now - this.lastSnowballSentAt < 550) return;
    this.lastSnowballSentAt = now;

    const angle = this.rand() * Math.PI * 2;
    let tx = this.serverX + Math.cos(angle) * 200;
    let ty = this.serverY + Math.sin(angle) * 200;
    const candidates: Array<{ x: number; y: number }> = [];
    for (const [id, p] of this.nearbyPlayers) {
      if (id === this.playerId || p.interiorId !== this.interiorId) continue;
      const d2 = (p.x - this.serverX) ** 2 + (p.y - this.serverY) ** 2;
      if (d2 > 100 && d2 < 420 * 420) candidates.push(p);
    }
    if (candidates.length > 0) {
      const target = candidates[Math.floor(this.rand() * candidates.length)];
      tx = target.x;
      ty = target.y;
    }
    const tdx = tx - this.serverX;
    const tdy = ty - this.serverY;
    const tdist = Math.hypot(tdx, tdy);
    if (tdist > 400) {
      tx = this.serverX + (tdx / tdist) * 400;
      ty = this.serverY + (tdy / tdist) * 400;
    }

    const seq = this.nextInputSeq();
    this.send(MessageType.THROW_SNOWBALL, ThrowSnowball.create({
      inputSeq: seq,
      targetPosition: Vec2.create({ x: tx, y: ty }),
      direction: this.facing,
    }), undefined, 'ws.throw_snowball', { inputSeq: seq });
  }

  private doClearSnow(): void {
    if (this.interiorId || this.activeClearTile || !this.isActive) return;
    const now = performance.now();
    if (this.activity === 'door' && now < this.activityUntil) return;
    if (this.activity === 'snow' && now < this.activityUntil && !this.pendingSnowTile) {
      // already walking to a snow tile; keep going
    }
    const tiles = this.topology.nearbySnowTiles(this.districtId, this.serverX, this.serverY, 96, 12)
      .filter((t) => !this.clearedSnowTiles.has(`${t.chunkX},${t.chunkY},${t.localX},${t.localY}`));
    if (tiles.length === 0) {
      if (!this.navTarget && this.activity === 'none') {
        const { chunkX, chunkY } = chunkFromWorld(this.x, this.y);
        this.navTarget = tileCenterWorld(chunkX, chunkY, 24 + Math.floor(this.rand() * 5), 24 + Math.floor(this.rand() * 5));
      }
      return;
    }
    const tile = this.pendingSnowTile ?? tiles[Math.floor(this.rand() * tiles.length)];
    const dist = Math.hypot(tile.x - this.serverX, tile.y - this.serverY);
    if (dist > 40) {
      this.pendingSnowTile = tile;
      this.activity = 'snow';
      this.activityUntil = now + 8000;
      this.navTarget = { x: tile.x, y: tile.y };
      return;
    }
    this.pendingSnowTile = null;
    this.activity = 'none';
    this.navTarget = null;
    this.doorRoute = null;
    this.moveX = 0;
    this.moveY = 0;
    const seq = this.nextInputSeq();
    this.clearedSnowTiles.add(`${tile.chunkX},${tile.chunkY},${tile.localX},${tile.localY}`);
    this.recentClearHolds.set(seq, performance.now());
    this.activeClearTile = {
      chunkX: tile.chunkX,
      chunkY: tile.chunkY,
      localX: tile.localX,
      localY: tile.localY,
      inputSeq: seq,
      releaseAt: performance.now() + 750,
    };
    this.send(MessageType.CLEAR_SNOW, ClearSnow.create({
      inputSeq: seq,
      chunkX: tile.chunkX,
      chunkY: tile.chunkY,
      tile: { x: tile.localX, y: tile.localY },
      active: true,
    }), undefined, 'ws.clear_snow_start', {
      inputSeq: seq,
      onFailure: () => {
        this.activeClearTile = null;
      },
    });
  }

  private doDoorOrInteraction(config: LoadConfig): void {
    if (!this.isActive || this.activeClearTile) return;
    if (this.activity === 'snow' && performance.now() < this.activityUntil) return;

    if (this.interiorId) {
      const interior = this.topology.findInterior(this.districtId, this.interiorId);
      if (!interior) return;
      if (this.indoorVisitInterior !== this.interiorId) {
        this.indoorVisitInterior = this.interiorId;
        this.indoorStage = 0;
        this.indoorStageUntil = performance.now() + 400 + this.rand() * 800;
      }
      const now = performance.now();
      if (now < this.indoorStageUntil) return;

      if (this.indoorStage === 0) {
        if (this.seatId) {
          this.sendInteraction(this.seatId, InteractionKind.STAND_UP);
          this.indoorStage = 1;
          this.indoorStageUntil = now + 1200;
          return;
        }
        const roll = this.rand();
        const npc = interior.npcs[0];
        const seat = interior.seats.find((s) => !s.occupiedByPlayerId);
        if (roll < 0.45 && npc?.position) {
          if (this.walkToward(npc.position.x, npc.position.y, interior.collisions, 68)) {
            const kind = npc.role === 'barkeeper' || npc.role === 'shopkeeper' ? InteractionKind.BUY_DRINK : InteractionKind.TALK;
            this.sendInteraction(npc.npcId, kind, kind === InteractionKind.BUY_DRINK ? 'butterbeer' : '');
            this.indoorStage = 1;
            this.indoorStageUntil = now + 1500 + this.rand() * 1500;
          } else {
            this.indoorStageUntil = now + 700;
          }
          return;
        }
        if (roll < 0.75 && seat?.position) {
          if (this.walkToward(seat.position.x, seat.position.y, interior.collisions, 68)) {
            this.sendInteraction(seat.seatId, InteractionKind.SIT);
            this.indoorStage = 1;
            this.indoorStageUntil = now + 1800 + this.rand() * 1500;
          } else {
            this.indoorStageUntil = now + 700;
          }
          return;
        }
        this.indoorStage = 1;
        this.indoorStageUntil = now + 300;
        return;
      }

      if (this.seatId) {
        this.sendInteraction(this.seatId, InteractionKind.STAND_UP);
        this.indoorStageUntil = now + 600;
        return;
      }
      const exit = interior.exits[0];
      if (exit?.position) {
        if (this.walkToward(exit.position.x, exit.position.y - 16, interior.collisions, 36)) {
          this.send(MessageType.EXIT_INTERIOR, ExitInterior.create({}), undefined, 'ws.exit_interior');
          this.indoorStageUntil = now + 2000;
          this.indoorVisitInterior = '';
        } else {
          this.indoorStageUntil = now + 600;
        }
      }
      return;
    }

    const districtDoors = this.topology.getDistrict(this.districtId).doors;
    for (const candidate of districtDoors) {
      if (!candidate.position || !candidate.approachTile) continue;
      const dChunkX = Math.floor(candidate.approachTile.x / 64);
      const dChunkY = Math.floor(candidate.approachTile.y / 64);
      const ap = tileCenterWorld(dChunkX, dChunkY, ((candidate.approachTile.x % 64) + 64) % 64, ((candidate.approachTile.y % 64) + 64) % 64);
      const dDoor = Math.hypot(candidate.position.x - this.serverX, candidate.position.y - this.serverY);
      const dAp = Math.hypot(ap.x - this.serverX, ap.y - this.serverY);
      if (Math.min(dDoor, dAp) <= 48) {
        this.pendingDoorId = candidate.doorId;
        this.tryEnterPendingDoor();
        return;
      }
    }

    if (this.doorRoute && this.doorRoute.length > 0) {
      return;
    }

    const currentChunk = chunkFromWorld(this.x, this.y);
    const door = this.pickDoorForCurrentChunk(currentChunk.chunkX, currentChunk.chunkY);
    if (!door?.position || !door.approachTile) return;
    const doorChunkX = Math.floor(door.approachTile.x / 64);
    const doorChunkY = Math.floor(door.approachTile.y / 64);
    const approach = tileCenterWorld(
      doorChunkX,
      doorChunkY,
      ((door.approachTile.x % 64) + 64) % 64,
      ((door.approachTile.y % 64) + 64) % 64,
    );

    const route: Array<{ x: number; y: number }> = [];
    const curRoad = tileCenterWorld(currentChunk.chunkX, currentChunk.chunkY, 31, 31);
    const doorRoad = tileCenterWorld(doorChunkX, doorChunkY, 31, 31);
    const tileX = Math.floor(this.x / 32);
    const tileY = Math.floor(this.y / 32);
    const lx = ((tileX % 64) + 64) % 64;
    const ly = ((tileY % 64) + 64) % 64;
    const onVerticalRoad = lx >= 30 && lx < 34;
    const onHorizontalRoad = ly >= 30 && ly < 34;

    if (onVerticalRoad) {
      route.push({ x: curRoad.x, y: curRoad.y });
    } else if (onHorizontalRoad) {
      route.push({ x: curRoad.x, y: this.y });
      route.push(curRoad);
    } else {
      route.push(curRoad);
    }

    if (doorChunkX !== currentChunk.chunkX || doorChunkY !== currentChunk.chunkY) {
      route.push({ x: doorRoad.x, y: curRoad.y });
      route.push(doorRoad);
    }

    if (door.facing === Direction.DOWN || door.facing === Direction.UP) {
      route.push({ x: approach.x, y: doorRoad.y });
    } else {
      route.push({ x: doorRoad.x, y: approach.y });
    }
    route.push(approach);

    this.pendingDoorId = door.doorId;
    this.pendingDoorTarget = approach;
    this.doorArrived = false;
    this.doorRoute = route;
    this.navTarget = route[0];
    this.activity = 'door';
    this.activityUntil = performance.now() + 18_000;
    void config;
  }

  private doorRoute: Array<{ x: number; y: number }> | null = null;
  private pendingDoorId = '';
  private activity: 'none' | 'door' | 'snow' = 'none';
  private activityUntil = 0;
  private indoorVisitInterior = '';
  private indoorStage = 0;
  private indoorStageUntil = 0;

  private doorArrived = false;
  private pendingDoorTarget: { x: number; y: number } | null = null;

  private tryEnterPendingDoor(): void {
    if (!this.pendingDoorId || this.interiorId || !this.isActive) return;
    const doorId = this.pendingDoorId;
    this.pendingDoorId = '';
    this.pendingDoorTarget = null;
    this.doorArrived = false;
    this.navTarget = null;
    this.doorRoute = null;
    this.activity = 'none';
    this.send(MessageType.ENTER_DOOR, EnterDoor.create({ doorId }), undefined, 'ws.enter_door', {
      onSuccess: () => {
        this.navTarget = null;
        this.doorRoute = null;
        this.activity = 'none';
      },
      onFailure: () => {
        this.activity = 'none';
        this.nextDoorAt = performance.now() + 3000 + this.rand() * 4000;
      },
    });
  }

  private pickDoorForCurrentChunk(cx: number, cy: number): import('./generated/game.js').DoorDescriptor | undefined {
    const sameChunk = this.topology.getDistrict(this.districtId).doors.filter((d) => {
      if (!d.position) return false;
      const c = chunkFromWorld(d.position.x, d.position.y);
      return c.chunkX === cx && c.chunkY === cy;
    });
    if (sameChunk.length > 0) {
      return sameChunk[Math.floor(this.rand() * sameChunk.length)];
    }
    return this.topology.nearestDoor(this.districtId, this.x, this.y);
  }

  private walkToward(tx: number, ty: number, colliders: readonly { bounds?: import('./generated/game.js').Rect }[], stopDist: number): boolean {
    const dist = Math.hypot(tx - this.serverX, ty - this.serverY);
    if (dist <= stopDist) {
      this.navTarget = null;
      return true;
    }
    if (!this.navTarget || Math.hypot(this.navTarget.x - tx, this.navTarget.y - ty) > 24) {
      const cast = colliders as import('./generated/game.js').CollisionRect[];
      const test = moveCircle(this.x, this.y, (tx - this.x) / dist * 10, (ty - this.y) / dist * 10, 10, cast);
      if (Math.hypot(test.x - this.x, test.y - this.y) < 1) {
        this.navTarget = { x: this.x + (this.rand() - 0.5) * 120, y: this.y + (this.rand() - 0.5) * 120 };
      } else {
        this.navTarget = { x: tx, y: ty };
      }
    }
    return false;
  }

  private sendInteraction(targetId: string, kind: InteractionKind, optionId = ''): void {
    if (kind === InteractionKind.BUY_DRINK && ((this.expectedGalleons ?? this.wallet.galleons) < 5 || this.pendingEconomyOps > 0)) {
      kind = InteractionKind.TALK;
      optionId = '';
    }
    const isDrink = kind === InteractionKind.BUY_DRINK;
    if (isDrink) this.beginEconomyOp(-5);
    this.send(MessageType.INTERACTION_REQUEST, InteractionRequest.create({
      targetId,
      kind,
      optionId,
    }), undefined, isDrink ? 'ws.buy_drink' : 'ws.interaction', {
      isEconomy: isDrink,
      deltaG: isDrink ? -5 : 0,
      rollbackOnFailure: isDrink ? () => { this.expectedGalleons = (this.expectedGalleons ?? 0) + 5; } : undefined,
      onFailure: () => {
        if (isDrink) this.expectedGalleons = (this.expectedGalleons ?? 0) + 5;
      },
    });
  }

  private doPurchaseOrConsume(config: LoadConfig): void {
    if (!this.isActive || this.pendingEconomyOps > 0) return;
    const consumables = this.catalogItems.filter((i) => i.kind === 1 && i.priceGalleons > 0n);
    if (consumables.length === 0) return;
    const item = consumables[Math.floor(this.rand() * consumables.length)];
    const price = Number(item.priceGalleons);
    if ((this.expectedGalleons ?? this.wallet.galleons) < price) {
      return;
    }
    this.beginEconomyOp(-price);
    this.send(MessageType.PURCHASE_REQUEST, PurchaseRequest.create({
      itemId: item.itemId,
      quantity: 1,
      idempotencyKey: `load-buy:${uuid()}`,
    }), undefined, 'ws.purchase', {
      isEconomy: true,
      deltaG: -price,
      onFailure: () => { this.expectedGalleons = (this.expectedGalleons ?? 0) + price; },
    });

    if (this.rand() < 0.35) {
      void this.consumeViaHttp(config, item.itemId);
    }
  }

  private async consumeViaHttp(config: LoadConfig, itemId: string): Promise<void> {
    const start = performance.now();
    try {
      const res = await this.http.request<{ success: boolean; errorCode?: number; remainingQuantity?: number }>(
        'POST', '/api/economy/consume',
        {
          cookie: this.cookie,
          json: { itemId, quantity: 1, idempotencyKey: `load-consume:${uuid()}` },
          timeoutMs: config.requestTimeoutMs,
        },
      );
      this.metrics.recordHttpStatus('economy-consume', res.statusCode);
      if (res.statusCode === 200 && res.body?.success) {
        this.metrics.recordLatency('http.economy_consume', performance.now() - start);
        this.metrics.inc('http_consume_succeeded');
      } else if (res.statusCode === 402 || res.statusCode === 404 || res.statusCode === 409) {
        this.metrics.inc('http_consume_business_rejected');
      } else {
        this.metrics.inc('http_consume_unexpected_failure');
      }
    } catch (err) {
      this.metrics.inc('http_consume_network_errors');
      this.metrics.addErrorSample({
        atMs: Date.now() - this.metrics.startedAtMs,
        botIndex: this.index,
        playerId: this.playerId,
        source: 'http.economy_consume',
        code: 'NETWORK_ERROR',
        message: String(err),
      });
    }
  }

  private doJoinMiniGame(config: LoadConfig): void {
    if (!this.isActive || this.activeMatchId || this.pendingEconomyOps > 0) return;
    const roll = this.rand();
    let kind: MiniGameKind;
    let tableId = '';
    let command = 'ws.minigame_join';

    if (roll < 0.4) {
      kind = MiniGameKind.WIZARD_CHESS;
    } else if (roll < 0.75) {
      kind = MiniGameKind.EXPLODING_SNAP;
      tableId = 'npc';
      command = 'ws.minigame_join_snap_npc';
    } else {
      kind = MiniGameKind.GOBSTONES;
      command = 'ws.minigame_join_gobstones';
      const paired = this.pairing.claimGobstones(this.index);
      if (paired) {
        tableId = paired;
      }
    }

    const fee = kind === MiniGameKind.GOBSTONES ? 5 : kind === MiniGameKind.EXPLODING_SNAP ? 3 : 2;
    if ((this.expectedGalleons ?? this.wallet.galleons) < fee) return;
    this.beginEconomyOp(-fee);
    const rid = this.send(MessageType.MINI_GAME_JOIN, MiniGameJoin.create({
      gameKind: kind,
      tableId,
      idempotencyKey: `load-mg:${uuid()}`,
    }), undefined, command, {
      isEconomy: true,
      deltaG: -fee,
      gameKind: kind,
      tableId,
      onFailure: () => {
        this.expectedGalleons = (this.expectedGalleons ?? 0) + fee;
        if (tableId.startsWith('mg-')) {
          this.pairing.releaseGobstones(tableId, this.index);
        }
      },
    });
    if (!rid) {
      if (tableId.startsWith('mg-')) this.pairing.releaseGobstones(tableId, this.index);
    }
    void config;
  }

  private tickMiniGameMove(now: number): void {
    const state = this.miniState;
    if (!state || state.phase !== 'active' || state.turn?.playerId !== this.playerId) return;
    if (state.lastSeq === this.miniLastHandledSeq) return;

    let commandJson: string | null = null;
    let commandLabel = 'ws.minigame_command';

    if (state.game === 'wizardChess') {
      if (state.board.status !== 'awaiting_move') return;
      const uci = nextWizardChessMove(state.board);
      if (!uci) return;
      commandJson = JSON.stringify({ type: 'move', uci });
      commandLabel = 'ws.minigame_command_chess';
    } else if (state.game === 'explodingSnap') {
      const flipped = Array.isArray(state.board.flippedIds) ? state.board.flippedIds.length : 0;
      if (flipped >= 2) return;
      this.snapMemory.observe(state.board);
      const cardId = this.snapMemory.chooseFlip(state.board);
      if (!cardId) return;
      commandJson = JSON.stringify({ type: 'flip', cardId });
      commandLabel = 'ws.minigame_command_snap';
    } else if (state.game === 'gobstones') {
      if (state.board.ballsMoving === true) return;
      const shot = chooseGobstonesShot(state.board, this.playerId);
      if (!shot) return;
      commandJson = JSON.stringify(shot);
      commandLabel = 'ws.minigame_command_gobstones';
    }

    if (!commandJson) return;
    this.miniLastHandledSeq = state.lastSeq;
    this.miniMoveReadyAt = now + 5000;
    this.send(MessageType.MINI_GAME_COMMAND, MiniGameCommand.create({
      matchId: state.matchId,
      commandSeq: BigInt(state.lastSeq + 1),
      commandJson,
    }), undefined, commandLabel);
  }

  private doDistrictHandoff(): void {
    if (!this.isActive || this.interiorId || this.activeMatchId) return;
    const currentDistrictX = Math.floor(chunkFromWorld(this.x, this.y).chunkX / 4);
    const targetX = this.x < (currentDistrictX * 4 + 2) * 2048 ? (currentDistrictX + 1) * 4 * 2048 + 128 : currentDistrictX * 4 * 2048 - 128;
    this.roamChunk = null;
    this.navTarget = { x: targetX, y: this.originChunkY * 2048 + 1040 };
    this.metrics.inc('handoff_walk_triggered');
  }

  private resolvePendingByCommand(command: string, receivedAt: number): void {
    for (const [rid, pending] of this.pendingRequests) {
      if (pending.command === command) {
        this.resolvePending(rid, command, receivedAt);
        return;
      }
    }
  }

  async dispose(): Promise<void> {
    this.closed = true;
    this.phase = 'closed';
    for (const pending of this.pendingRequests.values()) {
      clearTimeout(pending.timer);
      this.settlePending(pending);
    }
    this.pendingRequests.clear();
    this.pendingByInputSeq.clear();
    this.recentClearHolds.clear();
    this.pendingPings.clear();
    this.inFlightChunks.clear();
    if (this.ws) {
      this.ws.close(1000, 'load test finished');
      this.ws = null;
    }
    this.hooks.onConnectedChange(this, false);
  }
}

function normalizeWs(endpoint: string, origin: string): string {
  if (!endpoint) return '';
  if (/^wss?:\/\//i.test(endpoint)) return endpoint.replace(/\/$/, '').toLowerCase();
  if (endpoint.startsWith('/')) {
    const u = new URL(origin);
    return `ws://${u.host}${endpoint}`.replace(/\/$/, '').toLowerCase();
  }
  return endpoint;
}

function shortRunTag(runId: string): string {
  let h = 0x811c9dc5;
  for (let i = 0; i < runId.length; i += 1) {
    h ^= runId.charCodeAt(i);
    h = Math.imul(h, 0x01000193);
  }
  return (h >>> 0).toString(36).padStart(6, '0').slice(-6);
}

function isRoadTileAt(x: number, y: number): boolean {
  const lx = ((Math.floor(x / 32) % 64) + 64) % 64;
  const ly = ((Math.floor(y / 32) % 64) + 64) % 64;
  return (lx >= 30 && lx < 34) || (ly >= 30 && ly < 34);
}

function miniGameKey(kind: MiniGameKind): string {
  switch (kind) {
    case MiniGameKind.GOBSTONES: return 'gobstones';
    case MiniGameKind.WIZARD_CHESS: return 'wizardChess';
    case MiniGameKind.EXPLODING_SNAP: return 'explodingSnap';
    default: return 'unspecified';
  }
}
