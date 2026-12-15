import { performance } from 'node:perf_hooks';
import { extractSessionCookie, HttpClient } from './http-client.js';
import {
  ClientHello,
  Error as ProtocolError,
  ErrorCode,
  InstanceAssigned,
  JoinWorld,
  MessageType,
  Welcome,
} from './generated/game.js';
import { decodeEnvelope, encodeEnvelope, errorCodeName, PROTOCOL_VERSION } from './protocol.js';
import { BinaryWebSocket, WsUpgradeError } from './ws-client.js';

export interface CapacityCheckItem {
  name: string;
  passed: boolean;
  detail: string;
  expected?: string;
  observed?: string;
  latencyMs?: number;
}

export interface CapacityCheckReport {
  enabled: boolean;
  districtId: string;
  playerLimit: number;
  passed: boolean;
  checks: CapacityCheckItem[];
  upgradeRejections: Record<string, number>;
}

interface ProbeResult {
  instanceId?: string;
  errorCode?: ErrorCode;
  errorMessage?: string;
  latencyMs: number;
}

async function joinProbe(
  http: HttpClient,
  wsBaseUrl: string,
  displayName: string,
  districtId: string,
  preferredInstanceId: string,
  keepOpen: BinaryWebSocket[],
  timeoutMs = 10_000,
): Promise<ProbeResult> {
  const login = await http.request('POST', '/api/auth/dev-login', { json: { displayName } });
  if (login.statusCode !== 200) {
    throw new Error(`dev-login failed HTTP ${login.statusCode}`);
  }
  const cookie = extractSessionCookie(login.headers['set-cookie']);
  const started = performance.now();

  return new Promise<ProbeResult>((resolve, reject) => {
    let settled = false;
    let ws: BinaryWebSocket | null = null;
    const timer = setTimeout(() => {
      if (settled) return;
      settled = true;
      ws?.terminate();
      reject(new Error(`Timed out waiting for JoinWorld response for ${displayName}`));
    }, timeoutMs);

    const finish = (result: Omit<ProbeResult, 'latencyMs'>): void => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      if (ws) {
        keepOpen.push(ws);
      }
      resolve({ ...result, latencyMs: performance.now() - started });
    };

    ws = new BinaryWebSocket({
      url: wsBaseUrl,
      cookie,
      origin: http.origin,
      onBinary: (data) => {
        try {
          const env = decodeEnvelope(data);
          if (env.type === MessageType.WELCOME) {
            const welcome = env.payload as Welcome;
            ws?.sendBinary(encodeEnvelope(MessageType.JOIN_WORLD, JoinWorld.create({
              districtId,
              preferredInstanceId,
            }), { sequence: 2n }));
            void welcome;
          } else if (env.type === MessageType.INSTANCE_ASSIGNED) {
            const assigned = env.payload as InstanceAssigned;
            finish({ instanceId: assigned.instanceId });
          } else if (env.type === MessageType.ERROR) {
            const err = env.payload as ProtocolError;
            finish({ errorCode: err.code, errorMessage: err.message });
          }
        } catch (err) {
          if (!settled) {
            settled = true;
            clearTimeout(timer);
            reject(err);
          }
        }
      },
      onClose: (code, reason) => {
        if (!settled) {
          settled = true;
          clearTimeout(timer);
          reject(new Error(`WS closed before assignment: ${code} ${reason}`));
        }
      },
      onError: () => undefined,
    });

    ws.connect().then(() => {
      ws?.sendBinary(encodeEnvelope(MessageType.CLIENT_HELLO, ClientHello.create({
        protocolVersion: PROTOCOL_VERSION,
        sessionToken: '',
        clientBuild: 'hogsmeade-capacity-probe/1.0',
        deviceLabel: 'headless:capacity',
      }), { sequence: 1n }));
    }).catch((err) => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      if (err instanceof WsUpgradeError) {
        reject(new Error(`WS upgrade HTTP ${err.statusCode}: ${err.responseBody}`));
      } else {
        reject(err);
      }
    });
  });
}

export async function runCapacityChecks(
  http: HttpClient,
  wsBaseUrl: string,
  playerLimit: number,
  districtId = `d_${900 + (Math.floor(Date.now() / 1000) % 90)}_900`,
  runId = 'run',
): Promise<CapacityCheckReport> {
  const checks: CapacityCheckItem[] = [];
  const upgradeRejections: Record<string, number> = {};
  const openProbes: BinaryWebSocket[] = [];
  const socketsNote = 'All probes authenticate via HttpOnly dev-login cookie and binary WebSocket';

  const safeJoin = async (idx: number, preferred: string): Promise<ProbeResult> => {
    try {
      return await joinProbe(http, wsBaseUrl, `Cap_${runId.slice(-6)}_${idx}`, districtId, preferred, openProbes);
    } catch (err) {
      const msg = err instanceof Error ? err.message : String(err);
      const m = /HTTP (\d+)/.exec(msg);
      if (m) upgradeRejections[m[1]] = (upgradeRejections[m[1]] ?? 0) + 1;
      return { errorMessage: msg, latencyMs: 0 };
    }
  };

  const initialCount = Math.max(1, playerLimit - 1);
  const batchSize = 10;
  const instances = new Set<string>();
  let joinErrors = 0;

  for (let base = 0; base < initialCount; base += batchSize) {
    const batch: Array<Promise<ProbeResult>> = [];
    for (let i = base; i < Math.min(initialCount, base + batchSize); i += 1) {
      batch.push(safeJoin(i, ''));
    }
    const results = await Promise.all(batch);
    for (const r of results) {
      if (r.instanceId) instances.add(r.instanceId);
      else joinErrors += 1;
    }
  }

  const primaryInstance = [...instances][0] ?? `${districtId}:i0`;
  checks.push({
    name: `Fill ${initialCount}/${playerLimit} players via matchmaking`,
    passed: joinErrors === 0 && instances.size === 1,
    expected: `${initialCount} players in 1 instance`,
    observed: `${initialCount - joinErrors} joined, instances=${[...instances].join(',') || 'none'}`,
    detail: socketsNote,
  });

  const friendAvailable = await safeJoin(playerLimit, primaryInstance);
  checks.push({
    name: 'Friend join available instance (reaches player limit)',
    passed: friendAvailable.instanceId === primaryInstance,
    expected: `InstanceAssigned(${primaryInstance})`,
    observed: friendAvailable.instanceId ?? `${errorCodeName(friendAvailable.errorCode ?? 0)}: ${friendAvailable.errorMessage ?? ''}`,
    latencyMs: friendAvailable.latencyMs,
    detail: '50th player joins by preferred_instance_id with 1 free slot',
  });

  const friendFull = await safeJoin(playerLimit + 1, primaryInstance);
  checks.push({
    name: `${playerLimit + 1}th player rejected on full preferred instance`,
    passed: friendFull.errorCode === ErrorCode.INSTANCE_FULL,
    expected: 'ERROR_CODE_INSTANCE_FULL (8)',
    observed: friendFull.instanceId
      ? `UNEXPECTED InstanceAssigned(${friendFull.instanceId})`
      : `${errorCodeName(friendFull.errorCode ?? 0)}: ${friendFull.errorMessage ?? ''}`,
    latencyMs: friendFull.latencyMs,
    detail: 'JoinWorld with preferred_instance_id of a 50/50 instance must return INSTANCE_FULL',
  });

  const overflow = await safeJoin(playerLimit + 2, '');
  const expectedNewInstance = `${districtId}:i1`;
  checks.push({
    name: `${playerLimit + 1}th matchmaking player creates new instance`,
    passed: !!overflow.instanceId && overflow.instanceId !== primaryInstance && overflow.instanceId.startsWith(`${districtId}:`),
    expected: `${expectedNewInstance} (different from ${primaryInstance})`,
    observed: overflow.instanceId ?? `${errorCodeName(overflow.errorCode ?? 0)}: ${overflow.errorMessage ?? ''}`,
    latencyMs: overflow.latencyMs,
    detail: 'JoinWorld without preferred_instance_id spills over into a new instance when district instance is full',
  });

  const missing = await safeJoin(playerLimit + 3, `${districtId}:i999`);
  checks.push({
    name: 'Friend join non-existent instance returns INSTANCE_NOT_FOUND',
    passed: missing.errorCode === ErrorCode.INSTANCE_NOT_FOUND,
    expected: 'ERROR_CODE_INSTANCE_NOT_FOUND (9)',
    observed: missing.instanceId
      ? `UNEXPECTED InstanceAssigned(${missing.instanceId})`
      : `${errorCodeName(missing.errorCode ?? 0)}: ${missing.errorMessage ?? ''}`,
    latencyMs: missing.latencyMs,
    detail: 'JoinWorld with unknown preferred_instance_id must not silently fall back to matchmaking',
  });

  await new Promise((r) => setTimeout(r, 350));
  for (const ws of openProbes) {
    ws.close(1000, 'capacity checks complete');
  }

  return {
    enabled: true,
    districtId,
    playerLimit,
    passed: checks.every((c) => c.passed),
    checks,
    upgradeRejections,
  };
}
