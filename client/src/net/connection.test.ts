import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ErrorCode, InstanceAssigned, MessageType, MiniGameKind, MiniGameState, Welcome } from '../generated/game';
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
  onclose: ((ev: { code: number }) => void) | null = null;

  constructor(url: string) {
    this.url = url;
    MockWebSocket.instances.push(this);
  }

  send(data: Uint8Array): void {
    this.sent.push(data);
  }

  close(code = 1000): void {
    this.readyState = MockWebSocket.CLOSED;
    this.onclose?.({ code });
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
});
