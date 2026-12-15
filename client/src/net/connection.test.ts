import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { Direction, ErrorCode, InstanceAssigned, MessageType, MiniGameKind, MiniGameState, PlayerState, Snapshot, Welcome } from '../generated/game';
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
