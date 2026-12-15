import { clamp, lerp } from '../../game/math';
import { GobstonesBallDto } from './types';

export interface GobstonesFrameInput {
  serverTimeMs: number;
  receivedAtMs: number;
  ballsMoving: boolean;
  balls: readonly GobstonesBallDto[];
}

export interface InterpolatedGobstonesBall {
  id: string;
  ownerId: string;
  x: number;
  y: number;
  velocityX: number;
  velocityY: number;
  moving: boolean;
  lastGeneration?: number;
}

interface GobstonesFrame {
  serverTimeMs: number;
  receivedAtMs: number;
  ballsMoving: boolean;
  balls: Map<string, GobstonesBallDto>;
}

const DEFAULT_RENDER_DELAY_MS = 150;
const MAX_EXTRAPOLATION_MS = 100;
const MAX_CLOCK_ELAPSED_MS = 250;
const MAX_FRAMES = 40;
// A ball covering more than this per 100ms of server time between two frames is teleporting.
const TELEPORT_DISTANCE_PX_PER_100MS = 80;

export class GobstonesInterpolator {
  readonly delayMs: number;
  private readonly frames: GobstonesFrame[] = [];
  private sampleGeneration = 0;

  constructor(delayMs = DEFAULT_RENDER_DELAY_MS) {
    this.delayMs = delayMs;
  }

  get frameCount(): number {
    return this.frames.length;
  }

  reset(): void {
    this.frames.length = 0;
  }

  pushFrame(frame: GobstonesFrameInput): boolean {
    const serverTimeMs = frame.serverTimeMs;
    if (!Number.isFinite(serverTimeMs)) return false;
    const balls = cloneBalls(frame.balls);
    const latest = this.frames[this.frames.length - 1];
    if (latest) {
      // lastSeq does not advance during physics, so ordering relies on serverTimeMs alone
      if (serverTimeMs < latest.serverTimeMs) return false;
      if (serverTimeMs === latest.serverTimeMs) {
        latest.receivedAtMs = frame.receivedAtMs;
        latest.ballsMoving = frame.ballsMoving;
        latest.balls = balls;
        return true;
      }
    }
    this.frames.push({
      serverTimeMs,
      receivedAtMs: frame.receivedAtMs,
      ballsMoving: frame.ballsMoving,
      balls,
    });
    if (this.frames.length > MAX_FRAMES) {
      this.frames.splice(0, this.frames.length - MAX_FRAMES);
    }
    return true;
  }

  sampleBalls(nowMs: number, out: Map<string, InterpolatedGobstonesBall>): void {
    this.sampleGeneration += 1;
    const generation = this.sampleGeneration;
    if (this.frames.length === 0) {
      out.clear();
      return;
    }
    const targetMs = this.computeRenderTime(nowMs);
    const { prev, next, alpha, extrapolationMs } = sampleFramePair(this.frames, targetMs);

    for (const [id, nextBall] of next.balls) {
      let entity = out.get(id);
      if (!entity) {
        entity = {
          id,
          ownerId: nextBall.ownerId,
          x: 0,
          y: 0,
          velocityX: 0,
          velocityY: 0,
          moving: nextBall.moving,
          lastGeneration: generation,
        };
        out.set(id, entity);
      }

      const nextX = finiteOr(nextBall.x, 0);
      const nextY = finiteOr(nextBall.y, 0);
      const nextVx = finiteOr(nextBall.vx, 0);
      const nextVy = finiteOr(nextBall.vy, 0);
      const prevBall = prev.balls.get(id);
      if (!prevBall) {
        // Ball appeared between frames (or the very first frame): no segment to blend, snap to authoritative.
        entity.x = nextX;
        entity.y = nextY;
      } else if (!prevBall.moving && !nextBall.moving) {
        // At rest in both frames: no motion to blend, render the authoritative position exactly.
        entity.x = nextX;
        entity.y = nextY;
      } else {
        const prevX = finiteOr(prevBall.x, nextX);
        const prevY = finiteOr(prevBall.y, nextY);
        // Scale the threshold with the actual gap so a stalled stream is not read as teleports.
        const threshold = TELEPORT_DISTANCE_PX_PER_100MS * (Math.max(0, next.serverTimeMs - prev.serverTimeMs) / 100);
        if (Math.hypot(nextX - prevX, nextY - prevY) > threshold) {
          entity.x = nextX;
          entity.y = nextY;
        } else {
          entity.x = lerp(prevX, nextX, alpha);
          entity.y = lerp(prevY, nextY, alpha);
          if (extrapolationMs > 0 && nextBall.moving) {
            const dt = extrapolationMs / 1000;
            entity.x += nextVx * dt;
            entity.y += nextVy * dt;
          }
        }
      }

      entity.ownerId = nextBall.ownerId;
      entity.velocityX = nextVx;
      entity.velocityY = nextVy;
      entity.moving = nextBall.moving;
      entity.lastGeneration = generation;
    }

    // Balls missing from the next frame were pocketed: freeze them at the last authoritative
    // position until the render clock reaches the frame that dropped them, then remove them
    // (never extrapolate them into the pocket).
    if (targetMs < next.serverTimeMs) {
      for (const [id, prevBall] of prev.balls) {
        if (next.balls.has(id)) continue;
        let entity = out.get(id);
        if (!entity) {
          entity = {
            id,
            ownerId: prevBall.ownerId,
            x: 0,
            y: 0,
            velocityX: 0,
            velocityY: 0,
            moving: prevBall.moving,
            lastGeneration: generation,
          };
          out.set(id, entity);
        }
        entity.ownerId = prevBall.ownerId;
        entity.x = finiteOr(prevBall.x, 0);
        entity.y = finiteOr(prevBall.y, 0);
        entity.velocityX = finiteOr(prevBall.vx, 0);
        entity.velocityY = finiteOr(prevBall.vy, 0);
        entity.moving = prevBall.moving;
        entity.lastGeneration = generation;
      }
    }

    for (const [id, entity] of out) {
      if (entity.lastGeneration !== generation) out.delete(id);
    }
  }

  // Render clock anchors to the latest frame's receipt: local time since receivedAtMs advances
  // the server-time target, held delayMs behind. A late frame therefore fast-forwards the
  // target — bounded by the elapsed clamp — and blending resumes from the new anchor.
  private computeRenderTime(nowMs: number): number {
    const latest = this.frames[this.frames.length - 1];
    const elapsed = clamp(finiteOr(nowMs, latest.receivedAtMs) - latest.receivedAtMs, 0, MAX_CLOCK_ELAPSED_MS);
    return latest.serverTimeMs + elapsed - this.delayMs;
  }
}

interface SampledPair {
  prev: GobstonesFrame;
  next: GobstonesFrame;
  alpha: number;
  extrapolationMs: number;
}

function sampleFramePair(frames: readonly GobstonesFrame[], targetMs: number): SampledPair {
  if (targetMs <= frames[0].serverTimeMs) {
    return { prev: frames[0], next: frames[0], alpha: 0, extrapolationMs: 0 };
  }

  const latest = frames[frames.length - 1];
  if (targetMs >= latest.serverTimeMs) {
    const extrapolationMs = latest.ballsMoving
      ? Math.min(MAX_EXTRAPOLATION_MS, targetMs - latest.serverTimeMs)
      : 0;
    return { prev: latest, next: latest, alpha: 1, extrapolationMs };
  }

  for (let i = frames.length - 2; i >= 0; i -= 1) {
    const prev = frames[i];
    const next = frames[i + 1];
    if (targetMs >= prev.serverTimeMs && targetMs <= next.serverTimeMs) {
      const span = next.serverTimeMs - prev.serverTimeMs;
      const alpha = span > 0 ? (targetMs - prev.serverTimeMs) / span : 1;
      return { prev, next, alpha: clamp(alpha, 0, 1), extrapolationMs: 0 };
    }
  }

  return { prev: latest, next: latest, alpha: 1, extrapolationMs: 0 };
}

function cloneBalls(balls: readonly GobstonesBallDto[]): Map<string, GobstonesBallDto> {
  const map = new Map<string, GobstonesBallDto>();
  for (const ball of balls) {
    map.set(ball.id, { ...ball });
  }
  return map;
}

function finiteOr(value: number, fallback: number): number {
  return Number.isFinite(value) ? value : fallback;
}
