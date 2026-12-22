import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import {
  Direction,
  Error as ProtocolError,
  ErrorCode,
  InstanceAssigned,
  JoinWorld,
  MessageType,
  MiniGameKind,
  MiniGameState,
  Ping,
  PlayerState,
  Pong,
  ProgressionState,
  ResyncRequest,
  SelectProgressionSpell,
  Snapshot,
  TransferBegin,
  TransferComplete,
  Welcome,
} from '../generated/game';
import { worldStore } from '../game/worldStore';
import { decodeEnvelope, encodeEnvelope } from './protocol';

class MockWebSocket {
  static readonly OPEN = 1;
  static readonly CLOSED = 3;
  static instances: MockWebSocket[] = [];

  readonly url: string;
  binaryType = 'arraybuffer';
  readyState = 0;
  sent: Uint8Array[] = [];
  onopen: ((ev: unknown) => void) | null = null;
  onmessage: ((ev: { data: ArrayBuffer }) => void) | null = null;
  onerror: ((ev: unknown) => void) | null = null;
  onclose: ((ev: { code: number; reason: string }) => void) | null = null;

  constructor(url: string) {
    this.url = url;
    MockWebSocket.instances.push(this);
  }

  send(data: Uint8Array): void {
    this.sent.push(data);
  }

  close(code = 1000, reason = ''): void {
    this.readyState = MockWebSocket.CLOSED;
    this.onclose?.({ code, reason });
  }

  serverOpen(): void {
    this.readyState = MockWebSocket.OPEN;
    this.onopen?.({});
  }

  serverMessage(bytes: Uint8Array): void {
    this.onmessage?.({ data: bytes.buffer as ArrayBuffer });
  }
}

describe('RealtimeClient lifecycle', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    MockWebSocket.instances = [];
    vi.stubGlobal('WebSocket', MockWebSocket);
    worldStore.setStatus('idle', '');
    worldStore.instance = null;
    worldStore.lastError = null;
    worldStore.players.clear();
    worldStore.selfState = null;
    worldStore.serverTick = 0n;
    worldStore.preferredInstanceId = '';
    worldStore.minigame = null;
    worldStore.progression = null;
    worldStore.playerId = '';
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  it('keeps increasing reconnect backoff when socket opens but closes before InstanceAssigned', async () => {
    const { RealtimeClient } = await import('./connection');
    const client = new RealtimeClient();
    client.connect({ endpointUrl: 'ws://localhost/ws' });

    const delays: number[] = [];
    for (let attempt = 0; attempt < 3; attempt += 1) {
      const socket = MockWebSocket.instances[attempt];
      expect(socket).toBeDefined();
      socket.serverOpen();
      expect(client.reconnectAttempts).toBe(attempt);
      socket.close(1006);
      // Закрытие до Welcome сначала проверяет сессию (в node-окружении probe возвращает 'unknown').
      await vi.advanceTimersByTimeAsync(0);
      expect(client.reconnectAttempts).toBe(attempt + 1);

      let nextDelay = 0;
      for (let ms = 1; ms <= 20_000; ms += 50) {
        if (MockWebSocket.instances.length > attempt + 1) break;
        nextDelay = ms;
        vi.advanceTimersByTime(50);
      }
      delays.push(nextDelay);
    }

    expect(delays[1]).toBeGreaterThan(delays[0]);
    expect(delays[2]).toBeGreaterThan(delays[1]);
    client.disconnect();
  });

  it('resets reconnectAttempt only after InstanceAssigned', async () => {
    const { RealtimeClient } = await import('./connection');
    const client = new RealtimeClient();
    client.connect({ endpointUrl: 'ws://localhost/ws' });

    const first = MockWebSocket.instances[0];
    first.serverOpen();
    first.serverMessage(encodeEnvelope(MessageType.WELCOME, Welcome.create({
      protocolVersion: 1,
      playerId: 'p1',
      displayName: 'Wizard',
      fencingSessionId: 1n,
      tickRateHz: 20,
      snapshotRateHz: 10,
      serverTimeUnixMs: 1_700_000_000_000n,
      maxEnvelopeBytes: 65_536,
    })));
    first.close(1006);
    expect(client.reconnectAttempts).toBe(1);

    vi.advanceTimersByTime(2_000);
    const second = MockWebSocket.instances[1];
    expect(second).toBeDefined();
    second.serverOpen();
    expect(client.reconnectAttempts).toBe(1);

    second.serverMessage(encodeEnvelope(MessageType.INSTANCE_ASSIGNED, InstanceAssigned.create({
      districtId: '0,0',
      instanceId: 'inst-1',
      districtOriginChunkX: 0,
      districtOriginChunkY: 0,
      endpointUrl: '',
      transferToken: '',
      fencingSessionId: 2n,
      worldSeed: 42n,
      generatorVersion: 1,
    })));
    expect(client.reconnectAttempts).toBe(0);
    client.disconnect();
  });

  it('keeps MiniGameJoin pending until server MiniGameState or Error arrives', async () => {
    const { RealtimeClient } = await import('./connection');
    const client = new RealtimeClient();
    client.connect({ endpointUrl: 'ws://localhost/ws' });
    const socket = MockWebSocket.instances[0];
    socket.serverOpen();
    socket.serverMessage(encodeEnvelope(MessageType.WELCOME, Welcome.create({
      protocolVersion: 1,
      playerId: 'p1',
      displayName: 'Wizard',
      fencingSessionId: 1n,
      tickRateHz: 20,
      snapshotRateHz: 10,
      serverTimeUnixMs: 1_700_000_000_000n,
      maxEnvelopeBytes: 65_536,
    })));

    let settled = false;
    const promise = client.joinMiniGameAsync(MiniGameKind.GOBSTONES, 'key-1', 'table-1').then((s) => {
      settled = true;
      return s;
    });
    vi.advanceTimersByTime(3_000);
    expect(settled).toBe(false);

    const joinFrame = socket.sent.map((b) => decodeEnvelope(b)).find((env) => env.type === MessageType.MINI_GAME_JOIN)!;
    socket.serverMessage(encodeEnvelope(MessageType.MINI_GAME_STATE, MiniGameState.create({
      matchId: 'mg-1',
      gameKind: MiniGameKind.GOBSTONES,
      stateSeq: 1n,
      serverTick: 10n,
      stateJson: '{"phase":"waiting"}',
      playerIds: ['p1'],
      personalized: true,
    }), { requestId: joinFrame.requestId }));

    const state = await promise;
    expect(settled).toBe(true);
    expect(state.matchId).toBe('mg-1');

    const failing = client.joinMiniGameAsync(MiniGameKind.WIZARD_CHESS, 'key-2', '');
    const failFrame = decodeEnvelope(socket.sent[socket.sent.length - 1]);
    socket.serverMessage(encodeEnvelope(MessageType.ERROR, {
      code: ErrorCode.INSUFFICIENT_FUNDS,
      message: 'Not enough galleons',
      fatal: false,
      requestId: failFrame.requestId,
      minProtocolVersion: 0,
      maxProtocolVersion: 0,
    }));
    await expect(failing).rejects.toMatchObject({ code: ErrorCode.INSUFFICIENT_FUNDS, retryable: false });
    client.disconnect();
  });

  it('does not auto-reconnect when the server closes the socket as replaced by a newer connection', async () => {
    const { RealtimeClient } = await import('./connection');
    const client = new RealtimeClient();
    client.connect({ endpointUrl: 'ws://localhost/ws' });
    const socket = MockWebSocket.instances[0];
    socket.serverOpen();
    sendWelcome(socket);
    sendInstanceAssigned(socket);
    expect(client.reconnectAttempts).toBe(0);

    socket.close(1000, 'Replaced by a newer connection');

    expect(client.reconnectAttempts).toBe(0);
    expect(worldStore.status).toBe('error');
    expect(worldStore.statusMessage).toContain('другой вкладки');
    expect(worldStore.lastError?.message).toContain('другой вкладки');
    expect(worldStore.lastError?.fatal).toBe(true);

    vi.advanceTimersByTime(30_000);
    expect(MockWebSocket.instances.length).toBe(1);
    client.disconnect();
  });

  it('still auto-reconnects after a plain 1000 close without the replacement reason', async () => {
    const { RealtimeClient } = await import('./connection');
    const client = new RealtimeClient();
    client.connect({ endpointUrl: 'ws://localhost/ws' });
    const socket = MockWebSocket.instances[0];
    socket.serverOpen();
    sendWelcome(socket);
    sendInstanceAssigned(socket);

    socket.close(1000);

    expect(client.reconnectAttempts).toBe(1);
    expect(worldStore.status).toBe('reconnecting');
    vi.advanceTimersByTime(5_000);
    expect(MockWebSocket.instances.length).toBe(2);
    client.disconnect();
  });

  it('resets predictor sequence on every InstanceAssigned and lets the snapshot re-initialize position', async () => {
    const { RealtimeClient } = await import('./connection');
    const client = new RealtimeClient();
    client.connect({ endpointUrl: 'ws://localhost/ws' });
    const socket = MockWebSocket.instances[0];
    socket.serverOpen();
    sendWelcome(socket);
    sendInstanceAssigned(socket);

    client.predictor.recordInput(1, 0, Direction.RIGHT, 0.1, 1n);
    client.predictor.recordInput(1, 0, Direction.RIGHT, 0.1, 2n);
    expect(client.predictor.pendingCount).toBe(2);
    expect(client.predictor.lastIssuedSeq).toBe(2n);

    // Reattach/handoff: сервер сбрасывает input seq — клиент обязан сделать то же самое.
    sendInstanceAssigned(socket);
    expect(client.predictor.pendingCount).toBe(0);
    expect(client.predictor.lastIssuedSeq).toBe(0n);
    const fresh = client.predictor.recordInput(1, 0, Direction.RIGHT, 0.1, 3n);
    expect(fresh.seq).toBe(1n);

    // Позицию для нового соединения задаёт авторитетный снапшот.
    socket.serverMessage(encodeEnvelope(MessageType.SNAPSHOT, Snapshot.create({
      baseTick: 1n,
      isFull: true,
      lastProcessedInputSeq: 0n,
      players: [PlayerState.create({
        playerId: 'p1',
        position: { x: 500, y: 600 },
        interiorId: '',
        seatId: '',
      })],
    }), { serverTick: 1n }));
    expect(client.predictor.isInitialized).toBe(true);
    expect(client.predictor.predictedPosition).toEqual({ x: 500, y: 600 });
    expect(client.predictor.pendingCount).toBe(0);
    client.disconnect();
  });

  it('treats a downed self snapshot as an authoritative reset without dropping the input sequence', async () => {
    const { RealtimeClient } = await import('./connection');
    const client = new RealtimeClient();
    client.connect({ endpointUrl: 'ws://localhost/ws' });
    const socket = MockWebSocket.instances[0];
    socket.serverOpen();
    sendWelcome(socket);
    sendInstanceAssigned(socket);

    // Живой полный снапшот инициализирует предиктор на авторитетной позиции.
    sendSnapshot(socket, { tick: 10n, isFull: true, x: 100, y: 100, healthCurrent: 100, healthMax: 100 });
    expect(client.predictor.isInitialized).toBe(true);
    expect(client.predictor.pendingCount).toBe(0);
    expect(client.predictor.lastIssuedSeq).toBe(0n);

    // Локально записанное движение ещё не подтверждено сервером.
    client.predictor.recordInput(1, 0, Direction.RIGHT, 0.1, 1n);
    expect(client.predictor.pendingCount).toBe(1);
    expect(client.predictor.lastIssuedSeq).toBe(1n);

    // Снапшот с healthCurrent=0 (downed): reconcile обязан снять очередь ожидания,
    // перенести predicted/render на серверную позицию и не сбрасывать sequence.
    sendSnapshot(socket, {
      tick: 11n,
      isFull: true,
      x: 700,
      y: 700,
      healthCurrent: 0,
      healthMax: 100,
      lastProcessedInputSeq: 1n,
    });
    expect(client.predictor.pendingCount).toBe(0);
    expect(client.predictor.predictedPosition).toEqual({ x: 700, y: 700 });
    expect(client.predictor.renderPosition).toEqual({ x: 700, y: 700 });
    expect(client.predictor.lastIssuedSeq).toBe(1n);

    // После alive-снапшота обычное предсказание возобновляется: неподтверждённый
    // ввод снова проигрывается от серверной позиции, а не сбрасывает предиктор.
    sendSnapshot(socket, {
      tick: 12n,
      isFull: true,
      x: 700,
      y: 700,
      healthCurrent: 100,
      healthMax: 100,
      lastProcessedInputSeq: 1n,
    });
    client.predictor.recordInput(1, 0, Direction.RIGHT, 0.1, 2n);
    expect(client.predictor.pendingCount).toBe(1);
    // Сервер ещё не подтвердил seq=2 — reconcile обязан replay-нуть ввод от серверной позиции.
    sendSnapshot(socket, {
      tick: 13n,
      isFull: true,
      x: 700,
      y: 700,
      healthCurrent: 100,
      healthMax: 100,
      lastProcessedInputSeq: 1n,
    });
    expect(client.predictor.pendingCount).toBe(1);
    expect(client.predictor.predictedPosition.x).toBeGreaterThan(710);
    expect(client.predictor.lastIssuedSeq).toBe(2n);
    client.disconnect();
  });

  it('gates world input until InstanceAssigned on the current socket', async () => {
    const { RealtimeClient } = await import('./connection');
    const client = new RealtimeClient();
    client.connect({ endpointUrl: 'ws://localhost/ws' });
    const first = MockWebSocket.instances[0];
    first.serverOpen();
    sendWelcome(first);

    // Между Welcome и InstanceAssigned мир не готов: предиктор ещё держит sequence
    // от прошлой сессии, а сервер после reattach уже сбросил свой счётчик —
    // ранний ввод привёл бы к отбрасыванию seq=1 после InstanceAssigned.
    expect(client.isConnected).toBe(true);
    expect(client.isWorldReady).toBe(false);
    sendInstanceAssigned(first);
    expect(client.isWorldReady).toBe(true);

    // Same-page reconnect: worldStore.instance пережил старую сессию, но новый
    // сокет снова не готов до свежего InstanceAssigned.
    first.close(1006);
    expect(client.isWorldReady).toBe(false);
    vi.advanceTimersByTime(5_000);
    const second = MockWebSocket.instances[1];
    expect(second).toBeDefined();
    expect(worldStore.instance).not.toBeNull();
    second.serverOpen();
    sendWelcome(second);
    expect(client.isConnected).toBe(true);
    expect(client.isWorldReady).toBe(false);
    sendInstanceAssigned(second);
    expect(client.isWorldReady).toBe(true);
    client.disconnect();
    expect(client.isWorldReady).toBe(false);
  });

  it('pauses world input on TransferBegin and resumes with reset sequence after InstanceAssigned', async () => {
    const { RealtimeClient } = await import('./connection');
    const client = new RealtimeClient();
    client.connect({ endpointUrl: 'ws://localhost/ws' });
    const socket = MockWebSocket.instances[0];
    socket.serverOpen();
    sendWelcome(socket);
    sendInstanceAssigned(socket);
    expect(client.isWorldReady).toBe(true);

    client.predictor.recordInput(1, 0, Direction.RIGHT, 0.1, 1n);
    expect(client.predictor.lastIssuedSeq).toBe(1n);

    // Same-host handoff: сокет остаётся открытым, но ввод обязан молчать до InstanceAssigned.
    socket.serverMessage(encodeEnvelope(MessageType.TRANSFER_BEGIN, TransferBegin.create({
      transferId: 'tr-same',
      districtId: '1,0',
      instanceId: 'inst-2',
      endpointUrl: '',
      transferToken: 'tok',
      fencingSessionId: 3n,
    })));

    expect(client.isConnected).toBe(true);
    expect(client.isWorldReady).toBe(false);
    expect(worldStore.status).toBe('transferring');
    expect(socket.sent.map((b) => decodeEnvelope(b)).some((f) => f.type === MessageType.TRANSFER_COMPLETE)).toBe(true);

    socket.serverMessage(encodeEnvelope(MessageType.INSTANCE_ASSIGNED, InstanceAssigned.create({
      districtId: '1,0',
      instanceId: 'inst-2',
      districtOriginChunkX: 16,
      districtOriginChunkY: 0,
      endpointUrl: '',
      transferToken: '',
      fencingSessionId: 3n,
      worldSeed: 42n,
      generatorVersion: 1,
    })));

    expect(client.isWorldReady).toBe(true);
    expect(client.predictor.lastIssuedSeq).toBe(0n);
    expect(client.predictor.recordInput(1, 0, Direction.RIGHT, 0.1, 2n).seq).toBe(1n);
    client.disconnect();
  });

  it('keeps world input paused across cross-host handoff and restores it on abort Error + InstanceAssigned', async () => {
    const { RealtimeClient } = await import('./connection');
    const client = new RealtimeClient();
    client.connect({ endpointUrl: 'ws://localhost/ws' });
    const first = MockWebSocket.instances[0];
    first.serverOpen();
    sendWelcome(first);
    sendInstanceAssigned(first);
    expect(client.isWorldReady).toBe(true);

    client.predictor.recordInput(1, 0, Direction.RIGHT, 0.1, 1n);
    first.serverMessage(encodeEnvelope(MessageType.TRANSFER_BEGIN, TransferBegin.create({
      transferId: 'tr-cross',
      districtId: '1,0',
      instanceId: 'inst-2',
      endpointUrl: 'ws://other-host/ws',
      transferToken: 'tok',
      fencingSessionId: 7n,
    })));

    expect(client.isWorldReady).toBe(false);
    expect(MockWebSocket.instances.length).toBe(2);
    const second = MockWebSocket.instances[1];
    second.serverOpen();
    sendWelcome(second);
    expect(client.isConnected).toBe(true);
    expect(client.isWorldReady).toBe(false);

    // Abort/timeout на стороне сервера: нефатальный Error + InstanceAssigned старого инстанса.
    second.serverMessage(encodeEnvelope(MessageType.ERROR, ProtocolError.create({
      code: ErrorCode.CONFLICT,
      message: 'Handoff aborted',
      fatal: false,
    })));
    expect(client.isWorldReady).toBe(false);

    sendInstanceAssigned(second);
    expect(client.isWorldReady).toBe(true);
    expect(client.predictor.lastIssuedSeq).toBe(0n);
    expect(client.predictor.recordInput(1, 0, Direction.RIGHT, 0.1, 2n).seq).toBe(1n);
    client.disconnect();
  });

  it('requests resync on snapshot baseTick gap, ignores deltas until full snapshot, then applies matching deltas', async () => {
    const { RealtimeClient } = await import('./connection');
    const client = new RealtimeClient();
    client.connect({ endpointUrl: 'ws://localhost/ws' });
    const socket = MockWebSocket.instances[0];
    socket.serverOpen();
    sendWelcome(socket);
    sendInstanceAssigned(socket);

    sendSnapshot(socket, { tick: 10n, isFull: true, x: 100, y: 100 });
    expect(worldStore.serverTick).toBe(10n);
    expect(worldStore.selfState?.position?.x).toBe(100);
    expect(client.predictor.predictedPosition).toEqual({ x: 100, y: 100 });

    socket.sent = [];
    // Пропущен снапшот 11: baseTick=11 не совпадает с последним применённым 10.
    sendSnapshot(socket, { tick: 12n, baseTick: 11n, x: 900, y: 900 });
    expect(worldStore.serverTick).toBe(10n);
    expect(worldStore.selfState?.position?.x).toBe(100);
    expect(client.predictor.predictedPosition).toEqual({ x: 100, y: 100 });

    let sent = socket.sent.map((b) => decodeEnvelope(b));
    expect(sent.map((f) => f.type)).toEqual([MessageType.RESYNC_REQUEST]);
    expect((sent[0].payload as ResyncRequest).reason).toBe('snapshot_gap');

    // Повторные дельты до полного снапшота игнорируются без повторного RESYNC_REQUEST.
    sendSnapshot(socket, { tick: 13n, baseTick: 12n, x: 950, y: 950 });
    expect(worldStore.serverTick).toBe(10n);
    expect(worldStore.selfState?.position?.x).toBe(100);
    expect(socket.sent.length).toBe(1);

    // Полный снапшот восстанавливает состояние и снимает блокировку дельт.
    sendSnapshot(socket, { tick: 14n, isFull: true, x: 200, y: 200 });
    expect(worldStore.serverTick).toBe(14n);
    expect(worldStore.selfState?.position?.x).toBe(200);
    expect(client.predictor.predictedPosition).toEqual({ x: 200, y: 200 });

    socket.sent = [];
    sendSnapshot(socket, { tick: 15n, baseTick: 14n, x: 250, y: 250 });
    expect(worldStore.serverTick).toBe(15n);
    expect(worldStore.selfState?.position?.x).toBe(250);
    expect(client.predictor.predictedPosition).toEqual({ x: 250, y: 250 });
    expect(socket.sent.map((b) => decodeEnvelope(b)).some((f) => f.type === MessageType.RESYNC_REQUEST)).toBe(false);
    client.disconnect();
  });

  it('does not move lastAppliedSnapshotTick backwards when a stale full snapshot is processed', async () => {
    const { RealtimeClient } = await import('./connection');
    const client = new RealtimeClient();
    client.connect({ endpointUrl: 'ws://localhost/ws' });
    const socket = MockWebSocket.instances[0];
    socket.serverOpen();
    sendWelcome(socket);
    sendInstanceAssigned(socket);

    sendSnapshot(socket, { tick: 100n, isFull: true, x: 100, y: 100 });
    expect(worldStore.serverTick).toBe(100n);

    // Устаревший полный снапшот обрабатывается, но не должен откатывать базовый тик для дельт.
    sendSnapshot(socket, { tick: 50n, isFull: true, x: 80, y: 80 });
    expect(worldStore.selfState?.position?.x).toBe(80);

    socket.sent = [];
    sendSnapshot(socket, { tick: 101n, baseTick: 100n, x: 120, y: 120 });
    expect(worldStore.serverTick).toBe(101n);
    expect(worldStore.selfState?.position?.x).toBe(120);
    expect(socket.sent.some((b) => decodeEnvelope(b).type === MessageType.RESYNC_REQUEST)).toBe(false);

    // То же самое после обнаруженного разрыва: устаревший full снимает ожидание,
    // но базовый тик остаётся последним применённым (101), а не 50.
    socket.sent = [];
    sendSnapshot(socket, { tick: 103n, baseTick: 102n, x: 900, y: 900 });
    expect(socket.sent.filter((b) => decodeEnvelope(b).type === MessageType.RESYNC_REQUEST).length).toBe(1);

    sendSnapshot(socket, { tick: 50n, isFull: true, x: 80, y: 80 });
    socket.sent = [];
    sendSnapshot(socket, { tick: 102n, baseTick: 101n, x: 140, y: 140 });
    expect(worldStore.serverTick).toBe(102n);
    expect(worldStore.selfState?.position?.x).toBe(140);
    expect(socket.sent.some((b) => decodeEnvelope(b).type === MessageType.RESYNC_REQUEST)).toBe(false);
    client.disconnect();
  });

  it('ignores stale and duplicate deltas without triggering snapshot gap resync', async () => {
    const { RealtimeClient } = await import('./connection');
    const client = new RealtimeClient();
    client.connect({ endpointUrl: 'ws://localhost/ws' });
    const socket = MockWebSocket.instances[0];
    socket.serverOpen();
    sendWelcome(socket);
    sendInstanceAssigned(socket);

    sendSnapshot(socket, { tick: 10n, isFull: true, x: 100, y: 100 });
    socket.sent = [];

    sendSnapshot(socket, { tick: 9n, baseTick: 8n, x: 50, y: 50 });
    sendSnapshot(socket, { tick: 10n, baseTick: 9n, x: 60, y: 60 });
    expect(worldStore.serverTick).toBe(10n);
    expect(worldStore.selfState?.position?.x).toBe(100);
    expect(socket.sent.length).toBe(0);

    sendSnapshot(socket, { tick: 11n, baseTick: 10n, x: 120, y: 120 });
    expect(worldStore.serverTick).toBe(11n);
    expect(worldStore.selfState?.position?.x).toBe(120);
    expect(socket.sent.map((b) => decodeEnvelope(b)).some((f) => f.type === MessageType.RESYNC_REQUEST)).toBe(false);
    client.disconnect();
  });

  it('resets snapshot gap state on InstanceAssigned for reattach and world change', async () => {
    const { RealtimeClient } = await import('./connection');
    const client = new RealtimeClient();
    client.connect({ endpointUrl: 'ws://localhost/ws' });
    const socket = MockWebSocket.instances[0];
    socket.serverOpen();
    sendWelcome(socket);
    sendInstanceAssigned(socket);

    sendSnapshot(socket, { tick: 10n, isFull: true, x: 100, y: 100 });
    socket.sent = [];
    sendSnapshot(socket, { tick: 12n, baseTick: 11n, x: 900, y: 900 });
    expect(socket.sent.map((b) => decodeEnvelope(b)).filter((f) => f.type === MessageType.RESYNC_REQUEST).length).toBe(1);

    // Reattach на тот же экземпляр сбрасывает ожидание полного снапшота и базовый тик.
    sendInstanceAssigned(socket);
    socket.sent = [];
    sendSnapshot(socket, { tick: 20n, baseTick: 19n, x: 300, y: 300 });
    expect(worldStore.serverTick).toBe(20n);
    expect(worldStore.selfState?.position?.x).toBe(300);
    expect(socket.sent.some((b) => decodeEnvelope(b).type === MessageType.RESYNC_REQUEST)).toBe(false);

    socket.sent = [];
    sendSnapshot(socket, { tick: 22n, baseTick: 21n, x: 999, y: 999 });
    expect(worldStore.selfState?.position?.x).toBe(300);
    expect(socket.sent.some((b) => decodeEnvelope(b).type === MessageType.RESYNC_REQUEST)).toBe(true);

    // Смена экземпляра/сида мира также сбрасывает gap-состояние.
    socket.serverMessage(encodeEnvelope(MessageType.INSTANCE_ASSIGNED, InstanceAssigned.create({
      districtId: '0,0',
      instanceId: 'inst-2',
      districtOriginChunkX: 0,
      districtOriginChunkY: 0,
      endpointUrl: '',
      transferToken: '',
      fencingSessionId: 3n,
      worldSeed: 99n,
      generatorVersion: 1,
    })));
    socket.sent = [];
    sendSnapshot(socket, { tick: 30n, baseTick: 29n, x: 400, y: 400 });
    expect(worldStore.serverTick).toBe(30n);
    expect(worldStore.selfState?.position?.x).toBe(400);
    expect(socket.sent.some((b) => decodeEnvelope(b).type === MessageType.RESYNC_REQUEST)).toBe(false);
    client.disconnect();
  });

  it('replies to server PING with PONG echoing nonce and current server tick', async () => {
    const { RealtimeClient } = await import('./connection');
    const client = new RealtimeClient();
    client.connect({ endpointUrl: 'ws://localhost/ws' });
    const socket = MockWebSocket.instances[0];
    socket.serverOpen();
    sendWelcome(socket);
    sendInstanceAssigned(socket);
    sendSnapshot(socket, { tick: 42n, isFull: true, x: 100, y: 100 });

    socket.sent = [];
    vi.setSystemTime(1_700_000_100_000);
    socket.serverMessage(encodeEnvelope(MessageType.PING, Ping.create({
      nonce: 777n,
      clientTimeUnixMs: 1_700_000_099_000n,
    }), { serverTick: 42n }));

    expect(socket.sent.length).toBe(1);
    const pongFrame = decodeEnvelope(socket.sent[0]);
    expect(pongFrame.type).toBe(MessageType.PONG);
    const pong = pongFrame.payload as Pong;
    expect(pong.nonce).toBe(777n);
    expect(pong.serverTick).toBe(42n);
    expect(pong.serverTimeUnixMs).toBe(1_700_000_100_000n);
    client.disconnect();
  });

  it('stops reconnecting and closes socket on fatal server Error while keeping non-fatal errors non-closing', async () => {
    const { RealtimeClient } = await import('./connection');
    const client = new RealtimeClient();
    client.connect({ endpointUrl: 'ws://localhost/ws' });
    const socket = MockWebSocket.instances[0];
    socket.serverOpen();
    sendWelcome(socket);
    sendInstanceAssigned(socket);

    socket.serverMessage(encodeEnvelope(MessageType.ERROR, ProtocolError.create({
      code: ErrorCode.RATE_LIMITED,
      message: 'Too fast',
      fatal: false,
    })));
    expect(worldStore.status).toBe('connected');
    expect(socket.readyState).toBe(MockWebSocket.OPEN);
    expect(client.reconnectAttempts).toBe(0);

    const pending = client.joinMiniGameAsync(MiniGameKind.GOBSTONES, 'key-fatal', '');
    socket.serverMessage(encodeEnvelope(MessageType.ERROR, ProtocolError.create({
      code: ErrorCode.UNAUTHENTICATED,
      message: 'Handshake timed out',
      fatal: true,
    })));

    await expect(pending).rejects.toMatchObject({ code: ErrorCode.UNAUTHENTICATED, fatal: true });
    expect(worldStore.status).toBe('error');
    expect(worldStore.statusMessage).toBe('Handshake timed out');
    expect(worldStore.lastError).toMatchObject({
      code: ErrorCode.UNAUTHENTICATED,
      message: 'Handshake timed out',
      fatal: true,
    });
    expect(socket.readyState).toBe(MockWebSocket.CLOSED);
    expect(client.reconnectAttempts).toBe(0);

    vi.advanceTimersByTime(60_000);
    expect(MockWebSocket.instances.length).toBe(1);

    // Явный connect() после fatal-сбоя снова разрешает подключение.
    client.connect({ endpointUrl: 'ws://localhost/ws' });
    expect(MockWebSocket.instances.length).toBe(2);
    expect(worldStore.status).toBe('connecting');
    client.disconnect();
  });

  it('probes session before reconnecting pre-Welcome close and stops reconnect on 401 unauthorized', async () => {
    const { RealtimeClient } = await import('./connection');
    const sessionProbe = vi.fn().mockResolvedValue('unauthorized' as const);
    const client = new RealtimeClient();
    client.connect({ endpointUrl: 'ws://localhost/ws', sessionProbe });
    const socket = MockWebSocket.instances[0];
    socket.serverOpen();
    socket.close(1006);

    expect(sessionProbe).toHaveBeenCalledTimes(1);
    expect(client.reconnectAttempts).toBe(0);
    await vi.advanceTimersByTimeAsync(0);

    expect(worldStore.status).toBe('error');
    expect(worldStore.lastError).toMatchObject({ code: ErrorCode.UNAUTHENTICATED, fatal: true });
    expect(client.reconnectAttempts).toBe(0);

    vi.advanceTimersByTime(60_000);
    expect(MockWebSocket.instances.length).toBe(1);
    client.disconnect();
  });

  it('reconnects after pre-Welcome close when session probe returns ok, unknown, or fails', async () => {
    const { RealtimeClient } = await import('./connection');
    const probes: Array<() => Promise<'ok' | 'unauthorized' | 'unknown'>> = [
      async () => 'ok',
      async () => 'unknown',
      async () => { throw new Error('network down'); },
    ];

    for (const sessionProbe of probes) {
      MockWebSocket.instances = [];
      const client = new RealtimeClient();
      client.connect({ endpointUrl: 'ws://localhost/ws', sessionProbe });
      const socket = MockWebSocket.instances[0];
      socket.serverOpen();
      socket.close(1006);
      expect(client.reconnectAttempts).toBe(0);

      await vi.advanceTimersByTimeAsync(0);
      expect(client.reconnectAttempts).toBe(1);
      expect(worldStore.status).toBe('reconnecting');

      vi.advanceTimersByTime(2_000);
      expect(MockWebSocket.instances.length).toBe(2);
      client.disconnect();
    }
  });

  it('does not probe session after Welcome and ignores probe result after disconnect', async () => {
    const { RealtimeClient } = await import('./connection');
    const sessionProbe = vi.fn().mockResolvedValue('unauthorized' as const);
    const client = new RealtimeClient();
    client.connect({ endpointUrl: 'ws://localhost/ws', sessionProbe });
    const welcomed = MockWebSocket.instances[0];
    welcomed.serverOpen();
    sendWelcome(welcomed);
    welcomed.close(1006);

    expect(sessionProbe).not.toHaveBeenCalled();
    expect(client.reconnectAttempts).toBe(1);
    client.disconnect();

    let resolveProbe!: (value: 'unauthorized') => void;
    const inFlight = new Promise<'unauthorized'>((resolve) => { resolveProbe = resolve; });
    client.connect({ endpointUrl: 'ws://localhost/ws', sessionProbe: () => inFlight });
    const preWelcome = MockWebSocket.instances[1];
    preWelcome.serverOpen();
    preWelcome.close(1006);
    client.disconnect();

    resolveProbe('unauthorized');
    await vi.advanceTimersByTimeAsync(0);
    expect(worldStore.status).toBe('idle');
    expect(worldStore.lastError).toBeNull();
    vi.advanceTimersByTime(60_000);
    expect(MockWebSocket.instances.length).toBe(2);
  });

  it('default session probe avoids fetch without window and uses same-origin fetch in browser', async () => {
    const { RealtimeClient } = await import('./connection');
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);

    const nodeClient = new RealtimeClient();
    nodeClient.connect({ endpointUrl: 'ws://localhost/ws' });
    const nodeSocket = MockWebSocket.instances[0];
    nodeSocket.serverOpen();
    nodeSocket.close(1006);
    await vi.advanceTimersByTimeAsync(0);
    expect(fetchMock).not.toHaveBeenCalled();
    expect(nodeClient.reconnectAttempts).toBe(1);
    nodeClient.disconnect();

    vi.stubGlobal('window', { location: { protocol: 'http:', host: 'localhost:5173' } });
    fetchMock.mockResolvedValue({ status: 401, ok: false });
    const browserClient = new RealtimeClient();
    browserClient.connect({ endpointUrl: 'ws://localhost/ws' });
    const browserSocket = MockWebSocket.instances[1];
    browserSocket.serverOpen();
    browserSocket.close(1006);
    await vi.advanceTimersByTimeAsync(0);

    expect(fetchMock).toHaveBeenCalledWith('/api/auth/session', expect.objectContaining({
      method: 'GET',
      credentials: 'same-origin',
    }));
    expect(worldStore.status).toBe('error');
    expect(worldStore.lastError?.code).toBe(ErrorCode.UNAUTHENTICATED);
    expect(browserClient.reconnectAttempts).toBe(0);
    browserClient.disconnect();
  });

  it('default session probe aborts hanging fetch after SESSION_PROBE_TIMEOUT_MS and resolves unknown', async () => {
    const { RealtimeClient, defaultSessionProbe, SESSION_PROBE_TIMEOUT_MS } = await import('./connection');
    vi.stubGlobal('window', { location: { protocol: 'http:', host: 'localhost:5173' } });

    let capturedSignal: AbortSignal | undefined;
    const onAbort = vi.fn();
    // Даже если fetch полностью игнорирует signal и никогда не завершается, probe обязан выйти по таймауту.
    const hangingFetch = vi.fn().mockImplementation((_url: string, init?: RequestInit) => {
      capturedSignal = init?.signal ?? undefined;
      capturedSignal?.addEventListener('abort', onAbort, { once: true });
      return new Promise<Response>(() => {});
    });
    vi.stubGlobal('fetch', hangingFetch);

    let settled = false;
    const probePromise = defaultSessionProbe().then((result) => {
      settled = true;
      return result;
    });

    expect(hangingFetch).toHaveBeenCalledTimes(1);
    expect(capturedSignal).toBeDefined();
    expect(capturedSignal?.aborted).toBe(false);

    await vi.advanceTimersByTimeAsync(SESSION_PROBE_TIMEOUT_MS - 1);
    expect(settled).toBe(false);
    expect(capturedSignal?.aborted).toBe(false);

    await vi.advanceTimersByTimeAsync(1);
    expect(onAbort).toHaveBeenCalledTimes(1);
    expect(capturedSignal?.aborted).toBe(true);
    await expect(probePromise).resolves.toBe('unknown');
    expect(settled).toBe(true);
    expect(vi.getTimerCount()).toBe(0);

    // Стандартный fetch, отклоняющийся по AbortError при abort, тоже даёт 'unknown' без утечки таймеров.
    vi.stubGlobal('fetch', vi.fn().mockImplementation((_url: string, init?: RequestInit) => new Promise<Response>((_resolve, reject) => {
      init?.signal?.addEventListener('abort', () => reject(new DOMException('Aborted', 'AbortError')), { once: true });
    })));
    const abortingProbe = defaultSessionProbe();
    await vi.advanceTimersByTimeAsync(SESSION_PROBE_TIMEOUT_MS);
    await expect(abortingProbe).resolves.toBe('unknown');
    expect(vi.getTimerCount()).toBe(0);

    // Быстрый ответ очищает таймер до срабатывания abort.
    let fastSignal: AbortSignal | undefined;
    vi.stubGlobal('fetch', vi.fn().mockImplementation(async (_url: string, init?: RequestInit) => {
      fastSignal = init?.signal ?? undefined;
      return { status: 200, ok: true };
    }));
    await expect(defaultSessionProbe()).resolves.toBe('ok');
    expect(fastSignal?.aborted).toBe(false);
    expect(vi.getTimerCount()).toBe(0);

    // Сквозной сценарий: зависший /api/auth/session задерживает reconnect до таймаута, затем reconnect идёт штатно.
    vi.stubGlobal('fetch', hangingFetch);
    const client = new RealtimeClient();
    client.connect({ endpointUrl: 'ws://localhost/ws' });
    const socket = MockWebSocket.instances[0];
    socket.serverOpen();
    socket.close(1006);

    await vi.advanceTimersByTimeAsync(SESSION_PROBE_TIMEOUT_MS - 1);
    expect(client.reconnectAttempts).toBe(0);
    await vi.advanceTimersByTimeAsync(1);
    expect(client.reconnectAttempts).toBe(1);
    expect(worldStore.status).toBe('reconnecting');
    client.disconnect();
  });

  it('sends JoinWorld before TransferComplete on fresh handoff socket', async () => {
    const { RealtimeClient } = await import('./connection');
    const client = new RealtimeClient();
    client.connect({ endpointUrl: 'ws://localhost/ws' });
    const first = MockWebSocket.instances[0];
    first.serverOpen();
    sendWelcome(first);
    sendInstanceAssigned(first);

    first.serverMessage(encodeEnvelope(MessageType.TRANSFER_BEGIN, TransferBegin.create({
      transferId: 'tr-1',
      districtId: '1,0',
      instanceId: 'inst-2',
      endpointUrl: 'ws://other-host/ws',
      transferToken: 'tok',
      fencingSessionId: 7n,
    })));

    expect(MockWebSocket.instances.length).toBe(2);
    expect(first.readyState).toBe(MockWebSocket.CLOSED);
    const second = MockWebSocket.instances[1];
    expect(second.url).toBe('ws://other-host/ws');
    second.serverOpen();
    second.sent = [];
    sendWelcome(second);

    const frames = second.sent.map((b) => decodeEnvelope(b));
    expect(frames.map((f) => f.type)).toEqual([MessageType.JOIN_WORLD, MessageType.TRANSFER_COMPLETE]);
    expect((frames[0].payload as JoinWorld).preferredInstanceId).toBe('inst-2');
    expect(frames[1].payload as TransferComplete).toMatchObject({
      transferId: 'tr-1',
      fencingSessionId: 7n,
    });

    sendInstanceAssigned(second);
    client.disconnect();
  });

  it('auto-resolves MiniGameJoin fallback only when exactly one candidate matches', async () => {
    const { RealtimeClient } = await import('./connection');
    const client = new RealtimeClient();
    client.connect({ endpointUrl: 'ws://localhost/ws' });
    const socket = MockWebSocket.instances[0];
    socket.serverOpen();
    sendWelcome(socket);
    sendInstanceAssigned(socket);

    let settledA = false;
    let settledB = false;
    const joinA = client.joinMiniGameAsync(MiniGameKind.GOBSTONES, 'key-a', '').then((s) => {
      settledA = true;
      return s;
    });
    const joinB = client.joinMiniGameAsync(MiniGameKind.GOBSTONES, 'key-b', '').then((s) => {
      settledB = true;
      return s;
    });
    const joinFrames = socket.sent
      .map((b) => decodeEnvelope(b))
      .filter((f) => f.type === MessageType.MINI_GAME_JOIN);
    const requestIdB = joinFrames[1].requestId;

    const sendState = (matchId: string, requestId = ''): void => {
      socket.serverMessage(encodeEnvelope(MessageType.MINI_GAME_STATE, MiniGameState.create({
        matchId,
        gameKind: MiniGameKind.GOBSTONES,
        stateSeq: 1n,
        serverTick: 10n,
        stateJson: '{"phase":"waiting"}',
        playerIds: ['p1'],
        personalized: true,
      }), { requestId }));
    };

    sendState('mg-1');
    sendState('mg-2');
    expect(settledA).toBe(false);
    expect(settledB).toBe(false);

    // Прямое совпадение по requestId работает даже при нескольких ожидающих входах.
    sendState('mg-b', requestIdB);
    expect((await joinB).matchId).toBe('mg-b');
    expect(settledB).toBe(true);
    expect(settledA).toBe(false);

    // Остался ровно один кандидат — эвристика снова однозначна.
    sendState('mg-a');
    expect((await joinA).matchId).toBe('mg-a');
    expect(settledA).toBe(true);

    // Кандидат другого gameKind не мешает однозначному сопоставлению.
    const chess = client.joinMiniGameAsync(MiniGameKind.WIZARD_CHESS, 'key-c', '');
    const gobstones = client.joinMiniGameAsync(MiniGameKind.GOBSTONES, 'key-d', '');
    sendState('mg-d');
    expect((await gobstones).matchId).toBe('mg-d');

    client.disconnect();
    await expect(chess).rejects.toMatchObject({ code: ErrorCode.UNAUTHENTICATED });
  });

  it('closes a socket stuck in CONNECTING after SOCKET_HANDSHAKE_TIMEOUT_MS and resumes reconnect flow', async () => {
    const { RealtimeClient, SOCKET_HANDSHAKE_TIMEOUT_MS } = await import('./connection');
    const client = new RealtimeClient();
    const sessionProbe = vi.fn(async () => 'ok' as const);
    client.connect({ endpointUrl: 'ws://localhost/ws', sessionProbe });
    const socket = MockWebSocket.instances[0];
    expect(socket.readyState).toBe(0);

    vi.advanceTimersByTime(SOCKET_HANDSHAKE_TIMEOUT_MS - 1);
    expect(socket.readyState).toBe(0);

    await vi.advanceTimersByTimeAsync(1);
    expect(socket.readyState).toBe(MockWebSocket.CLOSED);
    expect(sessionProbe).toHaveBeenCalledTimes(1);
    expect(client.reconnectAttempts).toBe(1);
    client.disconnect();
  });

  it('closes an opened socket that never sends WELCOME after SOCKET_HANDSHAKE_TIMEOUT_MS', async () => {
    const { RealtimeClient, SOCKET_HANDSHAKE_TIMEOUT_MS } = await import('./connection');
    const client = new RealtimeClient();
    const sessionProbe = vi.fn(async () => 'ok' as const);
    client.connect({ endpointUrl: 'ws://localhost/ws', sessionProbe });
    const socket = MockWebSocket.instances[0];
    socket.serverOpen();
    expect(socket.readyState).toBe(MockWebSocket.OPEN);

    await vi.advanceTimersByTimeAsync(SOCKET_HANDSHAKE_TIMEOUT_MS);
    expect(socket.readyState).toBe(MockWebSocket.CLOSED);
    expect(sessionProbe).toHaveBeenCalledTimes(1);
    expect(client.reconnectAttempts).toBe(1);
    client.disconnect();
  });

  it('clears the handshake timeout after WELCOME and on disconnect', async () => {
    const { RealtimeClient, SOCKET_HANDSHAKE_TIMEOUT_MS } = await import('./connection');
    const client = new RealtimeClient();
    client.connect({ endpointUrl: 'ws://localhost/ws' });
    const socket = MockWebSocket.instances[0];
    socket.serverOpen();
    sendWelcome(socket);

    await vi.advanceTimersByTimeAsync(SOCKET_HANDSHAKE_TIMEOUT_MS + 100);
    expect(socket.readyState).toBe(MockWebSocket.OPEN);
    expect(MockWebSocket.instances.length).toBe(1);

    client.disconnect();
    expect(vi.getTimerCount()).toBe(0);
  });

  it('immediately reconnects on online/visible when closed or waiting for reconnect, and preserves ping-on-visible', async () => {
    const { RealtimeClient } = await import('./connection');
    const windowTarget = new EventTarget();
    const documentTarget = new EventTarget() as EventTarget & { hidden: boolean };
    documentTarget.hidden = false;
    vi.stubGlobal('window', windowTarget);
    vi.stubGlobal('document', documentTarget);

    const client = new RealtimeClient();
    client.connect({ endpointUrl: 'ws://localhost/ws' });
    const first = MockWebSocket.instances[0];
    first.serverOpen();
    sendWelcome(first);
    sendInstanceAssigned(first);
    first.close(1006);
    expect(client.reconnectAttempts).toBe(1);

    windowTarget.dispatchEvent(new Event('online'));
    expect(MockWebSocket.instances.length).toBe(2);
    // A pending reconnect was replaced by the immediate attempt, not duplicated.
    windowTarget.dispatchEvent(new Event('online'));
    expect(MockWebSocket.instances.length).toBe(2);

    const second = MockWebSocket.instances[1];
    second.serverOpen();
    sendWelcome(second);
    second.sent = [];
    documentTarget.hidden = false;
    documentTarget.dispatchEvent(new Event('visibilitychange'));
    expect(MockWebSocket.instances.length).toBe(2);
    expect(second.sent.map((b) => decodeEnvelope(b)).some((f) => f.type === MessageType.PING)).toBe(true);

    client.disconnect();
    windowTarget.dispatchEvent(new Event('online'));
    documentTarget.dispatchEvent(new Event('visibilitychange'));
    expect(MockWebSocket.instances.length).toBe(2);
  });

  it('sends SelectProgressionSpell and applies only own PROGRESSION_STATE to the world store', async () => {
    const { RealtimeClient } = await import('./connection');
    const client = new RealtimeClient();
    client.connect({ endpointUrl: 'ws://localhost/ws' });
    const socket = MockWebSocket.instances[0];
    socket.serverOpen();
    sendWelcome(socket);
    sendInstanceAssigned(socket);

    client.selectProgressionSpell('offer-1', 'push');
    const selectFrame = socket.sent
      .map((b) => decodeEnvelope(b))
      .find((f) => f.type === MessageType.SELECT_PROGRESSION_SPELL)!;
    expect(selectFrame.payload as SelectProgressionSpell).toEqual({ offerId: 'offer-1', spellId: 'push' });

    // Чужое состояние прогрессии игнорируется: оно принадлежит другому игроку.
    socket.serverMessage(encodeEnvelope(MessageType.PROGRESSION_STATE, ProgressionState.create({
      playerId: 'someone-else',
      level: 9,
      totalExperience: 5n,
      experience: 5n,
      experienceRequired: 100n,
    })));
    expect(worldStore.progression).toBeNull();

    // Собственное состояние принимается и попадает в worldStore целиком.
    socket.serverMessage(encodeEnvelope(MessageType.PROGRESSION_STATE, ProgressionState.create({
      playerId: 'p1',
      level: 1,
      totalExperience: 100n,
      experience: 0n,
      experienceRequired: 150n,
      offerId: 'offer-1',
      spellChoices: [
        { spellId: 'push', name: 'Толчок', description: 'Отталкивает.', iconKey: 'icon_push', category: 'joke' },
      ],
    })));
    expect(worldStore.progression?.playerId).toBe('p1');
    expect(worldStore.progression?.level).toBe(1);
    expect(worldStore.progression?.totalExperience).toBe(100n);
    expect(worldStore.progression?.experienceRequired).toBe(150n);
    expect(worldStore.progression?.offerId).toBe('offer-1');
    expect(worldStore.progression?.spellChoices).toHaveLength(1);

    // Пустой offer_id после выбора заклинания очищает окно выбора.
    socket.serverMessage(encodeEnvelope(MessageType.PROGRESSION_STATE, ProgressionState.create({
      playerId: 'p1',
      level: 1,
      totalExperience: 100n,
      experience: 0n,
      experienceRequired: 150n,
    })));
    expect(worldStore.progression?.offerId).toBe('');
    expect(worldStore.progression?.spellChoices).toEqual([]);

    client.disconnect();
  });

  it('detaches and closes previous socket when connect is called while a socket exists', async () => {
    const { RealtimeClient } = await import('./connection');
    const client = new RealtimeClient();
    client.connect({ endpointUrl: 'ws://localhost/ws' });
    const first = MockWebSocket.instances[0];
    first.serverOpen();
    sendWelcome(first);
    expect(client.isConnected).toBe(true);

    client.connect({ endpointUrl: 'ws://localhost/ws' });
    expect(MockWebSocket.instances.length).toBe(2);
    expect(first.readyState).toBe(MockWebSocket.CLOSED);
    expect(first.onopen).toBeNull();
    expect(first.onmessage).toBeNull();
    expect(first.onerror).toBeNull();
    expect(first.onclose).toBeNull();
    expect(client.isConnected).toBe(false);
    expect(worldStore.status).toBe('connecting');
    client.disconnect();
  });
});

function sendWelcome(socket: MockWebSocket): void {
  socket.serverMessage(encodeEnvelope(MessageType.WELCOME, Welcome.create({
    protocolVersion: 1,
    playerId: 'p1',
    displayName: 'Wizard',
    fencingSessionId: 1n,
    tickRateHz: 20,
    snapshotRateHz: 10,
    serverTimeUnixMs: 1_700_000_000_000n,
    maxEnvelopeBytes: 65_536,
  })));
}

function sendInstanceAssigned(socket: MockWebSocket): void {
  socket.serverMessage(encodeEnvelope(MessageType.INSTANCE_ASSIGNED, InstanceAssigned.create({
    districtId: '0,0',
    instanceId: 'inst-1',
    districtOriginChunkX: 0,
    districtOriginChunkY: 0,
    endpointUrl: '',
    transferToken: '',
    fencingSessionId: 2n,
    worldSeed: 42n,
    generatorVersion: 1,
  })));
}

function sendSnapshot(
  socket: MockWebSocket,
  options: {
    tick: bigint;
    baseTick?: bigint;
    isFull?: boolean;
    x?: number;
    y?: number;
    lastProcessedInputSeq?: bigint;
    healthCurrent?: number;
    healthMax?: number;
  },
): void {
  const isFull = options.isFull ?? false;
  socket.serverMessage(encodeEnvelope(MessageType.SNAPSHOT, Snapshot.create({
    baseTick: options.baseTick ?? (isFull ? 0n : options.tick - 1n),
    isFull,
    lastProcessedInputSeq: options.lastProcessedInputSeq ?? 0n,
    players: [PlayerState.create({
      playerId: 'p1',
      position: { x: options.x ?? 100, y: options.y ?? 100 },
      interiorId: '',
      seatId: '',
      healthCurrent: options.healthCurrent ?? 0,
      healthMax: options.healthMax ?? 0,
    })],
  }), { serverTick: options.tick }));
}
