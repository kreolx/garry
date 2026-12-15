import { describe, expect, it } from 'vitest';
import { GobstonesBallDto } from './types';
import { GobstonesFrameInput, GobstonesInterpolator, InterpolatedGobstonesBall } from './gobstonesInterpolator';

function ball(id: string, x: number, vx = 0): GobstonesBallDto {
  return { id, ownerId: `owner-${id}`, x, y: 0, vx, vy: 0, moving: vx !== 0 };
}

function frame(serverTimeMs: number, balls: GobstonesBallDto[], ballsMoving = false, receivedAtMs = serverTimeMs): GobstonesFrameInput {
  return { serverTimeMs, receivedAtMs, ballsMoving, balls };
}

function sample(interp: GobstonesInterpolator, nowMs: number): Map<string, InterpolatedGobstonesBall> {
  const out = new Map<string, InterpolatedGobstonesBall>();
  interp.sampleBalls(nowMs, out);
  return out;
}

describe('GobstonesInterpolator', () => {
  it('renders the midpoint between two frames', () => {
    const interp = new GobstonesInterpolator(150);
    interp.pushFrame(frame(1000, [ball('b1', 0, 100)], true));
    interp.pushFrame(frame(1100, [ball('b1', 10, 100)], true));

    // now=1150 => elapsed 50 => render time 1100 + 50 - 150 = 1000 => x=0
    expect(sample(interp, 1150).get('b1')?.x).toBe(0);
    // now=1200 => render time 1050 => midpoint of [0, 10] => x=5
    expect(sample(interp, 1200).get('b1')?.x).toBeCloseTo(5, 6);
    // now=1250 => render time 1100 => x=10
    expect(sample(interp, 1250).get('b1')?.x).toBeCloseTo(10, 6);
  });

  it.each([60, 120, 144])('stays smooth at %i Hz', (hz) => {
    const interp = new GobstonesInterpolator(150);
    const samplesPerWindow = Math.round(hz / 10);
    let prevX: number | undefined;
    let prevNow = 0;
    // 10 Hz authoritative stream (local clock == server clock), ball rolling at 100 px/s,
    // 10 px per frame — below the teleport threshold
    for (let i = 0; i <= 8; i += 1) {
      interp.pushFrame(frame(1000 + i * 100, [ball('b1', i * 10, 100)], true));
      for (let k = 1; k <= samplesPerWindow; k += 1) {
        const now = 1000 + i * 100 + (k * 100) / samplesPerWindow;
        const x = sample(interp, now).get('b1')?.x ?? Number.NaN;
        expect(Number.isFinite(x)).toBe(true);
        // Never ahead of the authoritative stream beyond the extrapolation cap
        expect(x).toBeGreaterThanOrEqual(-1e-9);
        expect(x).toBeLessThanOrEqual(80 + 100 * 0.1 + 1e-6);
        if (prevX !== undefined) {
          // No jitter: per-tick delta stays within the distance covered by one render tick
          const delta = x - prevX;
          expect(delta).toBeGreaterThanOrEqual(-1e-9);
          expect(delta).toBeLessThanOrEqual(100 * ((now - prevNow) / 1000) + 1e-6);
        }
        prevX = x;
        prevNow = now;
      }
    }
  });

  it('extrapolates past the latest frame by at most 100ms and stops when balls are at rest', () => {
    const interp = new GobstonesInterpolator(150);
    interp.pushFrame(frame(1000, [ball('b1', 0, 600)], true));
    interp.pushFrame(frame(1100, [ball('b1', 60, 600)], true));

    // Stale stream: elapsed clamps at 250ms => render time 1100 + 100 => extrapolation capped at 100ms
    const moving = sample(interp, 1100 + 5000).get('b1')?.x ?? Number.NaN;
    expect(moving).toBeCloseTo(60 + 600 * 0.1, 6);
    expect(moving).toBeLessThanOrEqual(60 + 600 * 0.1 + 1e-6);

    interp.pushFrame(frame(1200, [ball('b1', 60)], false));
    const rested = sample(interp, 1200 + 5000).get('b1')?.x ?? Number.NaN;
    expect(rested).toBe(60);
  });

  it('renders resting balls exactly at their authoritative positions', () => {
    const interp = new GobstonesInterpolator(150);
    interp.pushFrame(frame(1000, [ball('b1', 33.3)], false));
    interp.pushFrame(frame(1100, [ball('b1', 44.4)], false));

    // Before the first frame, between two resting frames, and long after the stream stalls:
    // a resting ball always renders exactly at an authoritative position, never a lerp path.
    expect(sample(interp, 1000).get('b1')?.x).toBe(33.3);
    expect(sample(interp, 1200).get('b1')?.x).toBe(44.4);
    expect(sample(interp, 1500).get('b1')?.x).toBe(44.4);
    expect(sample(interp, 1100 + 5000).get('b1')?.x).toBe(44.4);
  });

  it('keeps a pocketed ball at its last authoritative position until the dropping frame, then removes it', () => {
    const interp = new GobstonesInterpolator(150);
    interp.pushFrame(frame(1000, [ball('b1', 0, 100), ball('b2', 200, 100)], true));
    interp.pushFrame(frame(1100, [ball('b1', 10, 100)], true));
    interp.pushFrame(frame(1200, [ball('b1', 20, 100)], true));
    // receivedAt == serverTime, so sample(interp, T + 150) renders server time T.
    const at = (serverT: number) => sample(interp, serverT + 150);

    // Just before the dropping frame: b2 is frozen at its last authoritative position
    // (not extrapolated toward the pocket), b1 keeps interpolating.
    const before = at(1099);
    expect(before.get('b2')?.x).toBe(200);
    expect(before.get('b1')?.x).toBeCloseTo(9.9, 6);
    // Exactly at the dropping frame's serverTimeMs the ball is gone…
    const atBoundary = at(1100);
    expect(atBoundary.has('b2')).toBe(false);
    expect(atBoundary.get('b1')?.x).toBe(10);
    // …and it stays gone afterwards.
    expect(at(1150).has('b2')).toBe(false);
  });

  it('drops every ball at once when the latest frame is empty', () => {
    const interp = new GobstonesInterpolator(150);
    interp.pushFrame(frame(1000, [ball('b1', 0, 100), ball('b2', 200, 100)], true));
    interp.pushFrame(frame(1100, [], true));

    const before = sample(interp, 1099 + 150);
    expect(before.get('b2')?.x).toBe(200);
    expect(sample(interp, 1100 + 150).size).toBe(0);
  });

  it('snaps across teleports instead of gliding through the table', () => {
    const interp = new GobstonesInterpolator(150);
    interp.pushFrame(frame(1000, [ball('b1', 0, 100)], true));
    interp.pushFrame(frame(1100, [ball('b1', 400, 100)], true));

    expect(sample(interp, 1200).get('b1')?.x).toBe(400);
  });

  it('snaps newly appeared balls to their authoritative position', () => {
    const interp = new GobstonesInterpolator(150);
    interp.pushFrame(frame(1000, [ball('b1', 0)], true));
    interp.pushFrame(frame(1100, [ball('b1', 10), ball('b2', 250)], true));

    const out = sample(interp, 1200);
    expect(out.get('b2')?.x).toBe(250);
    expect(Number.isFinite(out.get('b2')?.y ?? Number.NaN)).toBe(true);
  });

  it('handles reconnects and a single buffered frame', () => {
    const interp = new GobstonesInterpolator(150);
    interp.pushFrame(frame(1000, [ball('b1', 5, 100)], true));
    interp.pushFrame(frame(1100, [ball('b1', 15, 100)], true));
    interp.reset();
    expect(interp.frameCount).toBe(0);

    // First frame after reconnect: no pair to blend, render exactly what we have
    interp.pushFrame(frame(5000, [ball('b1', 300, 100)], true));
    const out = sample(interp, 5050);
    expect(out.get('b1')?.x).toBe(300);
    expect(Number.isFinite(out.get('b1')?.y ?? Number.NaN)).toBe(true);

    // Same frame sampled after the next push catches up to its exact position
    interp.pushFrame(frame(5100, [ball('b1', 360, 100)], true));
    expect(sample(interp, 5250).get('b1')?.x).toBeCloseTo(360, 6);
  });

  it('replaces frames with identical serverTimeMs without dividing by zero', () => {
    const interp = new GobstonesInterpolator(150);
    expect(interp.pushFrame(frame(1000, [ball('b1', 0)]))).toBe(true);
    expect(interp.pushFrame(frame(1000, [ball('b1', 7)]))).toBe(true);
    expect(interp.frameCount).toBe(1);

    const at = sample(interp, 1000).get('b1')?.x ?? Number.NaN;
    expect(at).toBe(7);
    const past = sample(interp, 1200).get('b1')?.x ?? Number.NaN;
    expect(past).toBe(7);
  });

  it('rejects outdated frames ordered by serverTimeMs', () => {
    const interp = new GobstonesInterpolator(150);
    expect(interp.pushFrame(frame(1100, [ball('b1', 50)], true))).toBe(true);
    expect(interp.pushFrame(frame(1000, [ball('b1', 999)], true))).toBe(false);
    expect(interp.frameCount).toBe(1);

    const out = sample(interp, 1100 + 5000);
    expect(out.get('b1')?.x).toBeCloseTo(50, 6);
  });

  it('bounds the snapshot buffer', () => {
    const interp = new GobstonesInterpolator(150);
    for (let i = 0; i < 100; i += 1) {
      interp.pushFrame(frame(i * 100, [ball('b1', i)], true));
    }
    expect(interp.frameCount).toBeLessThanOrEqual(40);
    const out = sample(interp, 100 * 100);
    expect(out.get('b1')?.x).toBeDefined();
  });

  it('renders an empty ball list as empty only from its own serverTimeMs onwards', () => {
    const interp = new GobstonesInterpolator(150);
    expect(sample(interp, 1000).size).toBe(0);

    interp.pushFrame(frame(1000, [ball('b1', 1), ball('b2', 2)]));
    interp.pushFrame(frame(1100, []));
    const at = (serverT: number) => sample(interp, serverT + 150);

    // Balls stay visible at their last authoritative positions until the empty frame lands…
    const before = at(1099);
    expect(before.get('b1')?.x).toBe(1);
    expect(before.get('b2')?.x).toBe(2);
    // …and disappear exactly from that frame's serverTimeMs.
    expect(at(1100).size).toBe(0);
    expect(at(1200).size).toBe(0);
  });

  it('tracks midpoint positions across uneven 70/130ms frame gaps', () => {
    const interp = new GobstonesInterpolator(150);
    interp.pushFrame(frame(0, [ball('b1', 0, 100)], true));
    interp.pushFrame(frame(70, [ball('b1', 7, 100)], true));
    interp.pushFrame(frame(200, [ball('b1', 20, 100)], true));
    interp.pushFrame(frame(270, [ball('b1', 27, 100)], true));
    // Latest frame is at serverTime 270, so the render window is [120, 370].
    const at = (serverT: number) => sample(interp, serverT + 150);

    expect(at(135).get('b1')?.x).toBeCloseTo(13.5, 6); // midpoint of the 130ms gap
    expect(at(235).get('b1')?.x).toBeCloseTo(23.5, 6); // midpoint of the 70ms gap
  });

  it('stays continuous across frame boundaries and lands exactly on frame positions', () => {
    const interp = new GobstonesInterpolator(150);
    interp.pushFrame(frame(1000, [ball('b1', 10, 100)], true));
    interp.pushFrame(frame(1100, [ball('b1', 20, 100)], true));
    interp.pushFrame(frame(1200, [ball('b1', 30, 100)], true));
    const at = (serverT: number) => sample(interp, serverT + 150);

    expect(at(1099).get('b1')?.x).toBeCloseTo(19.9, 6);
    expect(at(1100).get('b1')?.x).toBe(20);
    expect(at(1101).get('b1')?.x).toBeCloseTo(20.1, 6);

    // Moving into rest: the blend eases into the exact resting position and holds it.
    const interp2 = new GobstonesInterpolator(150);
    interp2.pushFrame(frame(1000, [ball('b1', 10, 100)], true));
    interp2.pushFrame(frame(1100, [ball('b1', 20)], false));
    interp2.pushFrame(frame(1200, [ball('b1', 20)], false));
    const at2 = (serverT: number) => sample(interp2, serverT + 150);

    expect(at2(1099).get('b1')?.x).toBeCloseTo(19.9, 6);
    expect(at2(1100).get('b1')?.x).toBe(20);
    expect(at2(1150).get('b1')?.x).toBe(20);
  });

  it('scales the teleport threshold with the frame gap so a stalled stream lerps instead of snapping', () => {
    const interp = new GobstonesInterpolator(150);
    interp.pushFrame(frame(0, [ball('b1', 0, 200)], true));
    interp.pushFrame(frame(600, [ball('b1', 120, 200)], true)); // 600ms gap, 120px travelled
    const at = (serverT: number) => sample(interp, serverT + 150);

    // Threshold here is 80px * 6 = 480px, so 120px is motion, not a teleport:
    // the blend honours the oversized gap instead of snapping (alpha = 525/600).
    expect(at(525).get('b1')?.x).toBeCloseTo(105, 6);

    // A genuinely impossible jump over the same gap still snaps.
    interp.pushFrame(frame(1200, [ball('b1', 900, 200)], true)); // 780px over 600ms
    expect(at(1050).get('b1')?.x).toBe(900);
  });

  it('catches up to a late frame after extrapolation without snapping or NaN', () => {
    const interp = new GobstonesInterpolator(150);
    interp.pushFrame(frame(1000, [ball('b1', 0, 600)], true));
    interp.pushFrame(frame(1100, [ball('b1', 60, 600)], true));

    // The stream stalls: extrapolation is capped at 100ms past the latest frame.
    expect(sample(interp, 1100 + 250 + 1000).get('b1')?.x).toBeCloseTo(120, 6);

    // A late frame arrives 600ms later; the scaled threshold (480px) keeps the 280px
    // catch-up on the lerp path, and the render clock converges to it.
    interp.pushFrame(frame(1700, [ball('b1', 340, 600)], true));
    expect(sample(interp, 1650 + 150).get('b1')?.x).toBeCloseTo(60 + 280 * (550 / 600), 6);
    expect(sample(interp, 1700 + 150).get('b1')?.x).toBeCloseTo(340, 6);
  });

  it('fast-forwards boundedly when a late frame lands and then blends smoothly', () => {
    const interp = new GobstonesInterpolator(150);
    interp.pushFrame(frame(1000, [ball('b1', 0, 600)], true));
    interp.pushFrame(frame(1100, [ball('b1', 60, 600)], true));

    // Stream stalls: the render holds 100ms of capped extrapolation past the latest frame.
    expect(sample(interp, 2350).get('b1')?.x).toBeCloseTo(120, 6);

    // The late frame arrives at local time 2350. On the same local nowMs the render target
    // jumps to the new anchor — an intentional bounded fast-forward: it never renders past
    // the freshest authoritative data (270 < 340), then converges in even blend steps.
    interp.pushFrame(frame(1700, [ball('b1', 340, 600)], true, 2350));
    const jumped = sample(interp, 2350).get('b1')?.x ?? Number.NaN;
    expect(jumped).toBeCloseTo(270, 6);
    expect(jumped).toBeLessThanOrEqual(340);

    expect(sample(interp, 2400).get('b1')?.x).toBeCloseTo(60 + 280 * (500 / 600), 6);
    expect(sample(interp, 2450).get('b1')?.x).toBeCloseTo(60 + 280 * (550 / 600), 6);
    expect(sample(interp, 2500).get('b1')?.x).toBeCloseTo(340, 6);
  });

  it('anchors rendering to receivedAtMs, so constant latency shifts the timeline without adding lag', () => {
    const instant = new GobstonesInterpolator(150);
    const delayed = new GobstonesInterpolator(150);
    for (const [serverT, x] of [[1000, 0], [1100, 10]] as const) {
      instant.pushFrame(frame(serverT, [ball('b1', x, 100)], true));
      delayed.pushFrame(frame(serverT, [ball('b1', x, 100)], true, serverT + 100)); // 100ms latency
    }

    // At now=1250 only 50ms elapsed since the delayed frame arrived, so server time 1000
    // renders — the result tracks local time since receipt, not the absolute 100ms RTT.
    expect(sample(delayed, 1250).get('b1')?.x).toBe(0);
    expect(sample(delayed, 1300).get('b1')?.x).toBeCloseTo(5, 6);
    expect(sample(delayed, 1350).get('b1')?.x).toBeCloseTo(10, 6);

    // The delayed timeline is exactly the instant timeline shifted by the latency.
    for (const now of [1250, 1300, 1350]) {
      const delayedX = sample(delayed, now).get('b1')?.x ?? Number.NaN;
      const instantX = sample(instant, now - 100).get('b1')?.x ?? Number.NaN;
      expect(delayedX).toBeCloseTo(instantX, 6);
    }
  });

  it('never emits NaN while a corrupt ball persists across frames', () => {
    const interp = new GobstonesInterpolator(150);
    const corrupt = (x: number): GobstonesBallDto => ({
      id: 'bad', ownerId: 'o', x, y: Number.NaN, vx: Number.NaN, vy: 0, moving: true,
    });
    interp.pushFrame(frame(1000, [corrupt(Number.NaN), ball('good', 0, 100)], true));
    interp.pushFrame(frame(1100, [corrupt(50), ball('good', 10, 100)], true));

    // Prev coordinates are NaN: the sample falls back to the next frame's values.
    const out = sample(interp, 1250); // render time == 1100
    const bad = out.get('bad');
    expect(bad).toBeDefined();
    expect(bad!.x).toBe(50);
    expect(Number.isFinite(bad!.y)).toBe(true);
    expect(bad!.velocityX).toBe(0); // NaN velocity is neutralised
    expect(out.get('good')?.x).toBe(10);

    // Next coordinates turn NaN: the sample falls back to 0 instead of propagating NaN.
    interp.pushFrame(frame(1200, [corrupt(Number.NaN), ball('good', 20, 100)], true));
    const healed = sample(interp, 1350); // render time == 1200
    expect(Number.isFinite(healed.get('bad')?.x ?? Number.NaN)).toBe(true);
    expect(healed.get('bad')?.x).toBe(0);
    expect(healed.get('good')?.x).toBe(20);
  });
});
