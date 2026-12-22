import { SNAPSHOT_INTERPOLATION_MS } from '../config';
import { PlayerState, Snapshot, SnowballState } from '../generated/game';
import { lerp, vec2OrZero } from './math';
import { uint64ToSafeNumber } from '../net/protocol';

export interface InterpolatedPlayer {
  playerId: string;
  displayName: string;
  level: number;
  x: number;
  y: number;
  velocityX: number;
  velocityY: number;
  direction: PlayerState['direction'];
  moving: boolean;
  interiorId: string;
  seatId: string;
  snowballHits: bigint;
  snowballsThrown: bigint;
  robeColor: string;
  scarfColor: string;
  hatColor: string;
  accessoryId: string;
  skinId: string;
  wandId?: string;
  modelId?: string;
  broomId?: string;
  manaCurrent: number;
  manaMax: number;
  manaRegenerationPercentPerMinute: number;
  healthCurrent: number;
  healthMax: number;
  manaUpdatedAtMs: number;
  lastGeneration?: number;
}

export interface InterpolatedSnowball {
  snowballId: string;
  ownerPlayerId: string;
  x: number;
  y: number;
  velocityX: number;
  velocityY: number;
  lastGeneration?: number;
}

interface SnapshotFrame {
  tick: bigint;
  serverMs: number;
  receivedAtMs: number;
  players: Map<string, PlayerState>;
  snowballs: Map<string, SnowballState>;
  removedPlayerIds: string[];
  removedSnowballIds: string[];
}

const MAX_FRAMES = 40;
const TELEPORT_DISTANCE_PX = 256;
const MAX_EXTRAPOLATION_MS = 90;

export class SnapshotInterpolator {
  readonly delayMs: number;
  private readonly frames: SnapshotFrame[] = [];
  private readonly knownPlayers = new Map<string, PlayerState>();
  private readonly knownSnowballs = new Map<string, SnowballState>();
  private clockOffsetMs = 0;
  private hasClockSync = false;
  private bestRttMs = Number.POSITIVE_INFINITY;
  private bestRttAtMs = 0;
  private tickAnchor: { tick: bigint; serverMs: number } | null = null;
  private lastPushedTick = -1n;
  private tickRateHz = 20;
  private sampleGeneration = 0;

  constructor(delayMs = SNAPSHOT_INTERPOLATION_MS) {
    this.delayMs = delayMs;
  }

  setTickRate(hz: number): void {
    if (Number.isFinite(hz) && hz > 0) {
      this.tickRateHz = hz;
    }
  }

  reset(): void {
    this.frames.length = 0;
    this.knownPlayers.clear();
    this.knownSnowballs.clear();
    this.lastPushedTick = -1n;
    this.tickAnchor = null;
    this.bestRttMs = Number.POSITIVE_INFINITY;
  }

  syncClock(serverUnixMs: number, serverTick: bigint, localNowMs: number, rttMs: number): void {
    if (Number.isFinite(rttMs) && rttMs >= 0) {
      if (localNowMs - this.bestRttAtMs > 10_000 || rttMs < this.bestRttMs) {
        this.bestRttMs = rttMs;
        this.bestRttAtMs = localNowMs;
        this.clockOffsetMs = serverUnixMs + rttMs * 0.5 - localNowMs;
      }
    } else {
      this.clockOffsetMs = serverUnixMs - localNowMs;
    }
    this.tickAnchor = { tick: serverTick, serverMs: serverUnixMs };
    this.hasClockSync = true;
  }

  estimateServerNow(localNowMs: number): number {
    return localNowMs + this.clockOffsetMs;
  }

  estimateServerUnixMs(localNowMs = performance.now()): number {
    return this.hasClockSync ? localNowMs + this.clockOffsetMs : Date.now();
  }

  pushSnapshot(snapshot: Snapshot, envelopeServerTick: bigint, localNowMs: number): boolean {
    const tick = envelopeServerTick > 0n ? envelopeServerTick : snapshot.baseTick;
    if (tick <= this.lastPushedTick) {
      return false;
    }
    this.lastPushedTick = tick;

    if (snapshot.isFull) {
      this.knownPlayers.clear();
      this.knownSnowballs.clear();
    }
    for (let i = 0; i < snapshot.removedPlayerIds.length; i += 1) {
      this.knownPlayers.delete(snapshot.removedPlayerIds[i]);
    }
    for (let i = 0; i < snapshot.removedSnowballIds.length; i += 1) {
      this.knownSnowballs.delete(snapshot.removedSnowballIds[i]);
    }
    for (let i = 0; i < snapshot.players.length; i += 1) {
      const player = snapshot.players[i];
      this.knownPlayers.set(player.playerId, player);
    }
    for (let i = 0; i < snapshot.snowballs.length; i += 1) {
      const snowball = snapshot.snowballs[i];
      this.knownSnowballs.set(snowball.snowballId, snowball);
    }
    const players = new Map(this.knownPlayers);
    const snowballs = new Map(this.knownSnowballs);

    const serverMs = this.tickToServerMs(tick, localNowMs);
    this.frames.push({
      tick,
      serverMs,
      receivedAtMs: localNowMs,
      players,
      snowballs,
      removedPlayerIds: snapshot.removedPlayerIds,
      removedSnowballIds: snapshot.removedSnowballIds,
    });

    if (this.frames.length > MAX_FRAMES) {
      this.frames.splice(0, this.frames.length - MAX_FRAMES);
    }
    return true;
  }

  samplePlayers(localNowMs: number, out: Map<string, InterpolatedPlayer>): void {
    this.sampleGeneration += 1;
    const generation = this.sampleGeneration;
    const targetMs = this.computeRenderTime(localNowMs);
    const sampled = sampleFramePair(this.frames, targetMs);
    if (!sampled) {
      out.clear();
      return;
    }

    const { prev, next, alpha, extrapolationMs } = sampled;
    for (const [id, nextPlayer] of next.players) {
      if (prev.removedPlayerIds.includes(id)) continue;
      const prevPlayer = prev.players.get(id) ?? nextPlayer;
      const nextPos = vec2OrZero(nextPlayer.position);
      const prevPos = vec2OrZero(prevPlayer.position);
      const nextVel = vec2OrZero(nextPlayer.velocity);
      const appearance = nextPlayer.appearance;
      let entity = out.get(id);
      if (!entity) {
        entity = {
          playerId: id,
          displayName: nextPlayer.displayName,
          level: nextPlayer.level ?? 0,
          x: nextPos.x,
          y: nextPos.y,
          velocityX: 0,
          velocityY: 0,
          direction: nextPlayer.direction,
          moving: nextPlayer.moving,
          interiorId: nextPlayer.interiorId,
          seatId: nextPlayer.seatId,
          snowballHits: 0n,
          snowballsThrown: 0n,
          robeColor: appearance?.robeColor ?? '',
          scarfColor: appearance?.scarfColor ?? '',
          hatColor: appearance?.hatColor ?? '',
          accessoryId: appearance?.accessoryId ?? '',
          skinId: appearance?.skinId ?? '',
          wandId: appearance?.wandId ?? 'wand_rowan',
          modelId: appearance?.modelId ?? 'female',
          broomId: appearance?.broomId ?? '',
          manaCurrent: nextPlayer.manaCurrent ?? 0,
          manaMax: nextPlayer.manaMax ?? 0,
          manaRegenerationPercentPerMinute: nextPlayer.manaRegenerationPercentPerMinute ?? 0,
          healthCurrent: nextPlayer.healthCurrent ?? 0,
          healthMax: nextPlayer.healthMax ?? 0,
          manaUpdatedAtMs: localNowMs,
          lastGeneration: generation,
        };
        out.set(id, entity);
      }

      const dx = nextPos.x - prevPos.x;
      const dy = nextPos.y - prevPos.y;
      if (Math.hypot(dx, dy) > TELEPORT_DISTANCE_PX) {
        entity.x = nextPos.x;
        entity.y = nextPos.y;
      } else {
        entity.x = lerp(prevPos.x, nextPos.x, alpha);
        entity.y = lerp(prevPos.y, nextPos.y, alpha);
        if (extrapolationMs > 0) {
          const dt = extrapolationMs / 1000;
          entity.x += nextVel.x * dt;
          entity.y += nextVel.y * dt;
        }
      }

      entity.displayName = nextPlayer.displayName;
      entity.level = nextPlayer.level ?? 0;
      entity.velocityX = nextVel.x;
      entity.velocityY = nextVel.y;
      entity.direction = nextPlayer.direction;
      entity.moving = nextPlayer.moving;
      entity.interiorId = nextPlayer.interiorId;
      entity.seatId = nextPlayer.seatId;
      entity.snowballHits = nextPlayer.snowballHits;
      entity.snowballsThrown = nextPlayer.snowballsThrown;
      entity.robeColor = appearance?.robeColor ?? '';
      entity.scarfColor = appearance?.scarfColor ?? '';
      entity.hatColor = appearance?.hatColor ?? '';
      entity.accessoryId = appearance?.accessoryId ?? '';
      entity.skinId = appearance?.skinId ?? '';
      const manaCurrent = nextPlayer.manaCurrent ?? 0;
      const manaMax = nextPlayer.manaMax ?? 0;
      const manaRegenerationPercentPerMinute = nextPlayer.manaRegenerationPercentPerMinute ?? 0;
      if (
        entity.manaCurrent !== manaCurrent
        || entity.manaMax !== manaMax
        || entity.manaRegenerationPercentPerMinute !== manaRegenerationPercentPerMinute
      ) {
        entity.manaCurrent = manaCurrent;
        entity.manaMax = manaMax;
        entity.manaRegenerationPercentPerMinute = manaRegenerationPercentPerMinute;
        entity.manaUpdatedAtMs = localNowMs;
      }
      entity.healthCurrent = nextPlayer.healthCurrent ?? 0;
      entity.healthMax = nextPlayer.healthMax ?? 0;
      entity.lastGeneration = generation;
    }

    for (const id of prev.removedPlayerIds) out.delete(id);
    for (const id of next.removedPlayerIds) out.delete(id);
    for (const [id, entity] of out) {
      if (entity.lastGeneration !== generation) out.delete(id);
    }
  }

  sampleSnowballs(localNowMs: number, out: Map<string, InterpolatedSnowball>): void {
    this.sampleGeneration += 1;
    const generation = this.sampleGeneration;
    const targetMs = this.computeRenderTime(localNowMs);
    const sampled = sampleFramePair(this.frames, targetMs);
    if (!sampled) {
      out.clear();
      return;
    }

    const { prev, next, alpha, extrapolationMs } = sampled;
    for (const [id, nextBall] of next.snowballs) {
      if (prev.removedSnowballIds.includes(id)) continue;
      const prevBall = prev.snowballs.get(id) ?? nextBall;
      const nextPos = vec2OrZero(nextBall.position);
      const prevPos = vec2OrZero(prevBall.position);
      const nextVel = vec2OrZero(nextBall.velocity);
      let entity = out.get(id);
      if (!entity) {
        entity = {
          snowballId: id,
          ownerPlayerId: nextBall.ownerPlayerId,
          x: nextPos.x,
          y: nextPos.y,
          velocityX: 0,
          velocityY: 0,
          lastGeneration: generation,
        };
        out.set(id, entity);
      }
      const dx = nextPos.x - prevPos.x;
      const dy = nextPos.y - prevPos.y;
      if (Math.hypot(dx, dy) > TELEPORT_DISTANCE_PX) {
        entity.x = nextPos.x;
        entity.y = nextPos.y;
      } else {
        entity.x = lerp(prevPos.x, nextPos.x, alpha) + nextVel.x * (extrapolationMs / 1000);
        entity.y = lerp(prevPos.y, nextPos.y, alpha) + nextVel.y * (extrapolationMs / 1000);
      }
      entity.ownerPlayerId = nextBall.ownerPlayerId;
      entity.velocityX = nextVel.x;
      entity.velocityY = nextVel.y;
      entity.lastGeneration = generation;
    }

    for (const id of next.removedSnowballIds) {
      out.delete(id);
    }
    for (const [id, entity] of out) {
      if (entity.lastGeneration !== generation) out.delete(id);
    }
  }

  latestSnapshot(localNowMs: number): SnapshotFrame | undefined {
    if (this.frames.length === 0) return undefined;
    const targetMs = this.computeRenderTime(localNowMs);
    for (let i = this.frames.length - 1; i >= 0; i -= 1) {
      if (this.frames[i].serverMs <= targetMs) return this.frames[i];
    }
    return this.frames[0];
  }

  private computeRenderTime(localNowMs: number): number {
    if (this.frames.length === 0) return 0;
    const latest = this.frames[this.frames.length - 1];
    const elapsed = Math.max(0, Math.min(250, localNowMs - latest.receivedAtMs));
    return latest.serverMs + elapsed - this.delayMs;
  }

  private tickToServerMs(tick: bigint, localNowMs: number): number {
    if (this.tickAnchor) {
      const tickDelta = Number(tick - this.tickAnchor.tick);
      return this.tickAnchor.serverMs + (tickDelta * 1000) / this.tickRateHz;
    }
    return localNowMs + this.clockOffsetMs;
  }
}

interface SampledPair {
  prev: SnapshotFrame;
  next: SnapshotFrame;
  alpha: number;
  extrapolationMs: number;
}

function sampleFramePair(frames: readonly SnapshotFrame[], targetMs: number): SampledPair | null {
  if (frames.length === 0) return null;
  if (frames.length === 1 || targetMs <= frames[0].serverMs) {
    return { prev: frames[0], next: frames[0], alpha: 0, extrapolationMs: 0 };
  }

  const latest = frames[frames.length - 1];
  if (targetMs >= latest.serverMs) {
    const extrapolationMs = Math.min(MAX_EXTRAPOLATION_MS, targetMs - latest.serverMs);
    return { prev: latest, next: latest, alpha: 1, extrapolationMs };
  }

  for (let i = frames.length - 2; i >= 0; i -= 1) {
    const prev = frames[i];
    const next = frames[i + 1];
    if (targetMs >= prev.serverMs && targetMs <= next.serverMs) {
      const span = next.serverMs - prev.serverMs;
      const alpha = span > 0 ? (targetMs - prev.serverMs) / span : 1;
      return { prev, next, alpha: Math.max(0, Math.min(1, alpha)), extrapolationMs: 0 };
    }
  }

  return { prev: latest, next: latest, alpha: 1, extrapolationMs: 0 };
}

export function snowballAgeSeconds(spawnedServerTick: bigint, currentServerTick: bigint, tickRateHz: number): number {
  if (currentServerTick <= spawnedServerTick) return 0;
  return uint64ToSafeNumber(currentServerTick - spawnedServerTick) / Math.max(1, tickRateHz);
}
