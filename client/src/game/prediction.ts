import { PLAYER_RADIUS_PX, PLAYER_SPEED_PX_PER_SEC } from '../config';
import { CollisionRect, Direction } from '../generated/game';
import { moveCircle, Vec2Like } from './math';

export type ColliderProvider = (x: number, y: number, radius: number, out: CollisionRect[]) => readonly CollisionRect[];

export interface PendingInput {
  seq: bigint;
  moveX: number;
  moveY: number;
  facing: Direction;
  dtSeconds: number;
  clientTick: bigint;
}

export interface ReconcileResult {
  acknowledgedCount: number;
  errorDistance: number;
  snapped: boolean;
  replayedX: number;
  replayedY: number;
}

const SNAP_DISTANCE_PX = 160;
const CORRECTION_DECAY_PER_SEC = 10;

export class LocalPredictor {
  readonly radius = PLAYER_RADIUS_PX;
  speed = PLAYER_SPEED_PX_PER_SEC;

  private nextSeq = 1n;
  private readonly pending: PendingInput[] = [];
  private readonly scratchColliders: CollisionRect[] = [];
  private readonly normalizePosition: (position: Vec2Like, previous: Vec2Like) => Vec2Like;

  constructor(normalizePosition: (position: Vec2Like, previous: Vec2Like) => Vec2Like = (position) => ({ ...position })) {
    this.normalizePosition = normalizePosition;
  }

  private predictedX = 0;
  private predictedY = 0;
  private correctionX = 0;
  private correctionY = 0;
  private renderX = 0;
  private renderY = 0;
  private initialized = false;

  get pendingCount(): number {
    return this.pending.length;
  }

  get hasPendingMovement(): boolean {
    return this.pending.some((input) => Math.hypot(input.moveX, input.moveY) > 0.01);
  }

  get lastIssuedSeq(): bigint {
    return this.nextSeq - 1n;
  }

  get isInitialized(): boolean {
    return this.initialized;
  }

  reset(x: number, y: number): void {
    this.pending.length = 0;
    this.predictedX = x;
    this.predictedY = y;
    this.renderX = x;
    this.renderY = y;
    this.correctionX = 0;
    this.correctionY = 0;
    this.initialized = true;
  }

  resetSequence(): void {
    this.nextSeq = 1n;
    this.pending.length = 0;
  }

  recordInput(moveX: number, moveY: number, facing: Direction, dtSeconds: number, clientTick: bigint): PendingInput {
    const input: PendingInput = {
      seq: this.nextSeq,
      moveX: clampAxis(moveX),
      moveY: clampAxis(moveY),
      facing,
      dtSeconds: Math.min(0.25, Math.max(0, dtSeconds)),
      clientTick,
    };
    this.nextSeq += 1n;
    this.pending.push(input);
    return input;
  }

  simulate(predictedX: number, predictedY: number, moveX: number, moveY: number, dtSeconds: number, colliders: ColliderProvider): Vec2Like {
    const len = Math.hypot(moveX, moveY);
    if (len < 1e-5 || dtSeconds <= 0) {
      return { x: predictedX, y: predictedY };
    }
    const scale = len > 1 ? 1 / len : 1;
    const distance = this.speed * dtSeconds;
    const deltaX = moveX * scale * distance;
    const deltaY = moveY * scale * distance;
    const nearby = colliders(predictedX + deltaX * 0.5, predictedY + deltaY * 0.5, this.radius + Math.max(Math.abs(deltaX), Math.abs(deltaY)) + 8, this.scratchColliders);
    return this.normalizePosition(
      moveCircle({ x: predictedX, y: predictedY }, { x: deltaX, y: deltaY }, this.radius, nearby),
      { x: predictedX, y: predictedY },
    );
  }

  predictStep(moveX: number, moveY: number, dtSeconds: number, colliders: ColliderProvider): void {
    if (!this.initialized) return;
    const dt = Math.min(0.25, Math.max(0, dtSeconds));
    if (!(dt > 0)) return;
    const next = this.simulate(this.predictedX, this.predictedY, moveX, moveY, dt, colliders);
    this.predictedX = next.x;
    this.predictedY = next.y;
  }

  advanceLocal(input: PendingInput, colliders: ColliderProvider): void {
    this.predictStep(input.moveX, input.moveY, input.dtSeconds, colliders);
  }

  reconcile(
    serverX: number,
    serverY: number,
    lastProcessedInputSeq: bigint,
    seated: boolean,
    colliders: ColliderProvider,
  ): ReconcileResult {
    let acknowledgedCount = 0;
    while (this.pending.length > 0 && this.pending[0].seq <= lastProcessedInputSeq) {
      this.pending.shift();
      acknowledgedCount += 1;
    }

    if (!this.initialized || seated) {
      const error = Math.hypot(this.predictedX - serverX, this.predictedY - serverY);
      this.reset(serverX, serverY);
      return { acknowledgedCount, errorDistance: error, snapped: true, replayedX: serverX, replayedY: serverY };
    }

    let replayX = serverX;
    let replayY = serverY;
    for (let i = 0; i < this.pending.length; i += 1) {
      const input = this.pending[i];
      const next = this.simulate(replayX, replayY, input.moveX, input.moveY, input.dtSeconds, colliders);
      replayX = next.x;
      replayY = next.y;
    }

    const errorX = replayX - this.predictedX;
    const errorY = replayY - this.predictedY;
    const errorDistance = Math.hypot(errorX, errorY);
    const previousRenderX = this.renderX;
    const previousRenderY = this.renderY;
    const snapped = errorDistance > SNAP_DISTANCE_PX;

    this.predictedX = replayX;
    this.predictedY = replayY;

    if (snapped) {
      this.correctionX = 0;
      this.correctionY = 0;
      this.renderX = replayX;
      this.renderY = replayY;
    } else {
      this.correctionX = previousRenderX - replayX;
      this.correctionY = previousRenderY - replayY;
    }

    return { acknowledgedCount, errorDistance, snapped, replayedX: replayX, replayedY: replayY };
  }

  updateVisual(dtSeconds: number): Vec2Like {
    if (!this.initialized) {
      return { x: this.renderX, y: this.renderY };
    }
    const decay = Math.exp(-CORRECTION_DECAY_PER_SEC * Math.max(0, dtSeconds));
    this.correctionX *= decay;
    this.correctionY *= decay;
    if (Math.abs(this.correctionX) < 0.01) this.correctionX = 0;
    if (Math.abs(this.correctionY) < 0.01) this.correctionY = 0;
    this.renderX = this.predictedX + this.correctionX;
    this.renderY = this.predictedY + this.correctionY;
    return { x: this.renderX, y: this.renderY };
  }

  get predictedPosition(): Vec2Like {
    return { x: this.predictedX, y: this.predictedY };
  }

  get renderPosition(): Vec2Like {
    return { x: this.renderX, y: this.renderY };
  }
}

function clampAxis(value: number): number {
  if (!Number.isFinite(value)) return 0;
  return Math.max(-1, Math.min(1, value));
}
