import { describe, expect, it } from 'vitest';
import { CollisionRect, Direction } from '../generated/game';
import { LocalPredictor, ColliderProvider } from './prediction';

function rectCollider(x: number, y: number, width: number, height: number): CollisionRect {
  return { colliderId: `c-${x}-${y}`, bounds: { x, y, width, height } };
}

function fixedProvider(colliders: CollisionRect[]): ColliderProvider {
  return (_x, _y, _r, out) => {
    out.length = 0;
    out.push(...colliders);
    return out;
  };
}

describe('LocalPredictor', () => {
  it('predicts local movement immediately and normalizes diagonal speed', () => {
    const predictor = new LocalPredictor();
    const noColliders = fixedProvider([]);
    predictor.speed = 100;
    predictor.reset(0, 0);

    const input = predictor.recordInput(1, 1, Direction.RIGHT, 0.1, 1n);
    predictor.advanceLocal(input, noColliders);
    const pos = predictor.predictedPosition;
    expect(pos.x).toBeCloseTo(7.071, 2);
    expect(pos.y).toBeCloseTo(7.071, 2);
  });

  it('does not treat idle heartbeat inputs as pending movement', () => {
    const predictor = new LocalPredictor();
    const noColliders = fixedProvider([]);
    predictor.reset(0, 0);

    predictor.recordInput(0, 0, Direction.UP, 0, 1n);
    expect(predictor.pendingCount).toBe(1);
    expect(predictor.hasPendingMovement).toBe(false);

    predictor.recordInput(0, -1, Direction.UP, 0.05, 2n);
    expect(predictor.hasPendingMovement).toBe(true);

    predictor.reconcile(0, 0, 1n, false, noColliders);
    expect(predictor.pendingCount).toBe(1);
    expect(predictor.hasPendingMovement).toBe(true);

    predictor.reconcile(0, 0, 2n, false, noColliders);
    expect(predictor.pendingCount).toBe(0);
    expect(predictor.hasPendingMovement).toBe(false);
  });

  it('predictStep advances continuously frame-by-frame without adding pending inputs', () => {
    const predictor = new LocalPredictor();
    const noColliders = fixedProvider([]);
    predictor.speed = 100;
    predictor.reset(0, 0);

    const dt = 1 / 60;
    for (let step = 1; step <= 4; step += 1) {
      predictor.predictStep(1, 0, dt, noColliders);
      expect(predictor.predictedPosition.x).toBeCloseTo(step * (100 * dt), 4);
      expect(predictor.predictedPosition.y).toBe(0);
      expect(predictor.pendingCount).toBe(0);
    }

    expect(predictor.predictedPosition.x).toBeCloseTo(6.67, 2);
    const visual = predictor.updateVisual(dt);
    expect(visual.x).toBeCloseTo(6.67, 2);
    expect(visual.y).toBe(0);
    expect(predictor.pendingCount).toBe(0);
  });

  it('moves only by speed*dt on the first predictStep after idle reset (no lurch)', () => {
    const predictor = new LocalPredictor();
    const noColliders = fixedProvider([]);
    predictor.speed = 100;
    predictor.reset(100, 50);

    // Idle frames pass without movement before the first movement input arrives.
    predictor.updateVisual(2.5);
    const dt = 1 / 60;
    predictor.predictStep(1, 0, dt, noColliders);

    const pos = predictor.predictedPosition;
    expect(pos.x - 100).toBeCloseTo(100 * dt, 4);
    expect(pos.x - 100).toBeCloseTo(1.67, 2);
    expect(pos.y).toBe(50);
    expect(predictor.pendingCount).toBe(0);
  });

  it('predictStep clamps dt to [0, 0.25] and ignores uninitialized state', () => {
    const predictor = new LocalPredictor();
    const noColliders = fixedProvider([]);
    predictor.speed = 100;

    predictor.predictStep(1, 0, 1 / 60, noColliders);
    expect(predictor.predictedPosition).toEqual({ x: 0, y: 0 });

    predictor.reset(0, 0);
    predictor.predictStep(1, 0, 0, noColliders);
    predictor.predictStep(1, 0, -1, noColliders);
    expect(predictor.predictedPosition).toEqual({ x: 0, y: 0 });

    predictor.predictStep(1, 0, 2, noColliders);
    expect(predictor.predictedPosition.x).toBeCloseTo(25, 4);
  });

  it('slides along walls during prediction using server-compatible circle collision', () => {
    const predictor = new LocalPredictor();
    predictor.speed = 100;
    const wall = rectCollider(50, -100, 10, 200);
    const provider = fixedProvider([wall]);
    predictor.reset(0, 0);

    for (let step = 0; step < 4; step += 1) {
      const input = predictor.recordInput(1, 1, Direction.RIGHT, 0.25, BigInt(step + 1));
      predictor.advanceLocal(input, provider);
    }
    const pos = predictor.predictedPosition;
    expect(pos.x).toBeLessThanOrEqual(40.001);
    expect(pos.x).toBeGreaterThan(35);
    expect(pos.y).toBeCloseTo(70.711, 1);
  });

  it('reconciles acknowledged inputs and replays unacknowledged ones without drift', () => {
    const predictor = new LocalPredictor();
    predictor.speed = 100;
    const provider = fixedProvider([]);
    predictor.reset(0, 0);

    const a = predictor.recordInput(1, 0, Direction.RIGHT, 0.1, 1n);
    predictor.advanceLocal(a, provider);
    const b = predictor.recordInput(1, 0, Direction.RIGHT, 0.1, 2n);
    predictor.advanceLocal(b, provider);
    const c = predictor.recordInput(0, 1, Direction.DOWN, 0.1, 3n);
    predictor.advanceLocal(c, provider);
    predictor.updateVisual(0);

    expect(predictor.pendingCount).toBe(3);
    const result = predictor.reconcile(20, 0, a.seq, false, provider);
    expect(result.acknowledgedCount).toBe(1);
    expect(predictor.pendingCount).toBe(2);
    expect(result.replayedX).toBeCloseTo(30, 4);
    expect(result.replayedY).toBeCloseTo(10, 4);
    expect(result.snapped).toBe(false);

    // Visual position should stay near pre-reconciliation (20, 10) and converge smoothly to (30, 10).
    const firstVisual = predictor.updateVisual(1 / 60);
    expect(Math.hypot(firstVisual.x - 20, firstVisual.y - 10)).toBeLessThan(2);
    for (let i = 0; i < 120; i += 1) predictor.updateVisual(1 / 60);
    expect(predictor.renderPosition.x).toBeCloseTo(30, 2);
    expect(predictor.renderPosition.y).toBeCloseTo(10, 2);
  });

  it('snaps immediately on large discrepancies (teleport or door transition)', () => {
    const predictor = new LocalPredictor();
    const provider = fixedProvider([]);
    predictor.reset(10, 10);
    const result = predictor.reconcile(500, 500, 0n, false, provider);
    expect(result.snapped).toBe(true);
    expect(predictor.renderPosition).toEqual({ x: 500, y: 500 });
    expect(predictor.pendingCount).toBe(0);
  });

  it('disables prediction while seated and drops acknowledged queue', () => {
    const predictor = new LocalPredictor();
    const provider = fixedProvider([]);
    predictor.reset(0, 0);
    const input = predictor.recordInput(1, 0, Direction.RIGHT, 0.1, 1n);
    predictor.advanceLocal(input, provider);

    predictor.reconcile(100, 50, input.seq, true, provider);
    expect(predictor.pendingCount).toBe(0);
    expect(predictor.predictedPosition).toEqual({ x: 100, y: 50 });
  });

  it('resetSequence restarts numbering at 1 and drops pending inputs without touching position', () => {
    const predictor = new LocalPredictor();
    predictor.speed = 100;
    const provider = fixedProvider([]);
    predictor.reset(10, 20);
    const a = predictor.recordInput(1, 0, Direction.RIGHT, 0.1, 1n);
    predictor.advanceLocal(a, provider);
    predictor.updateVisual(0);
    predictor.recordInput(1, 0, Direction.RIGHT, 0.1, 2n);
    expect(predictor.pendingCount).toBe(2);
    expect(predictor.lastIssuedSeq).toBe(2n);

    // New connection (initial/reattach/handoff): sequence and queue reset,
    // position stays until the authoritative snapshot re-initializes it.
    predictor.resetSequence();
    expect(predictor.pendingCount).toBe(0);
    expect(predictor.lastIssuedSeq).toBe(0n);
    expect(predictor.isInitialized).toBe(true);
    expect(predictor.predictedPosition).toEqual({ x: 20, y: 20 });
    expect(predictor.renderPosition).toEqual({ x: 20, y: 20 });

    const fresh = predictor.recordInput(0, 1, Direction.DOWN, 0.1, 3n);
    expect(fresh.seq).toBe(1n);
    expect(predictor.lastIssuedSeq).toBe(1n);
  });

  it('reset(x, y) keeps the input sequence for interior transitions', () => {
    const predictor = new LocalPredictor();
    const provider = fixedProvider([]);
    predictor.reset(0, 0);
    const a = predictor.recordInput(1, 0, Direction.RIGHT, 0.1, 1n);
    predictor.advanceLocal(a, provider);

    predictor.reset(300, 400);
    expect(predictor.predictedPosition).toEqual({ x: 300, y: 400 });
    expect(predictor.pendingCount).toBe(0);

    const b = predictor.recordInput(0, 1, Direction.DOWN, 0.1, 2n);
    expect(b.seq).toBe(2n);
    expect(predictor.lastIssuedSeq).toBe(2n);
  });
});
