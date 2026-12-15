import { describe, expect, it } from 'vitest';
import {
  WORLD_DEPTH_MAX_OFFSET,
  WORLD_FLAKE_DEPTH,
  WORLD_GROUND_DEPTH,
  WORLD_OVERLAY_DEPTH,
  WORLD_Y_BOUND,
  worldDepth,
} from './renderDepth';

describe('renderDepth', () => {
  it('matches the server world bounds and orders layers ground < world < overlay < flakes', () => {
    expect(WORLD_Y_BOUND).toBe(1_000_000);
    expect(WORLD_GROUND_DEPTH).toBeLessThan(-WORLD_Y_BOUND - WORLD_DEPTH_MAX_OFFSET);
    expect(WORLD_Y_BOUND + WORLD_DEPTH_MAX_OFFSET).toBeLessThan(WORLD_OVERLAY_DEPTH - 1);
    expect(WORLD_OVERLAY_DEPTH - 1).toBeLessThan(WORLD_OVERLAY_DEPTH);
    expect(WORLD_OVERLAY_DEPTH).toBeLessThan(WORLD_FLAKE_DEPTH);
  });

  it('keeps every possible world y and offset strictly above ground and below overlays', () => {
    const sampleYs = [-WORLD_Y_BOUND, -1_507, -1_000, -1, 0, 1, 9_000, WORLD_Y_BOUND];
    for (let y = -WORLD_Y_BOUND; y <= WORLD_Y_BOUND; y += 10_007) {
      sampleYs.push(y);
    }
    const offsets = [-WORLD_DEPTH_MAX_OFFSET, -20, -6, 0, 1, 2, 3, 4, 16, 200, 300, 500, WORLD_DEPTH_MAX_OFFSET];

    for (const y of sampleYs) {
      for (const offset of offsets) {
        const depth = worldDepth(y, offset);
        expect(depth).toBeGreaterThan(WORLD_GROUND_DEPTH);
        expect(depth).toBeLessThan(WORLD_OVERLAY_DEPTH - 1);
      }
    }
  });

  it('preserves relative y-sorting for entities, snowballs and particles', () => {
    expect(worldDepth(-1_507)).toBeGreaterThan(worldDepth(-1_508));
    expect(worldDepth(100, 200)).toBeGreaterThan(worldDepth(100));
    expect(worldDepth(100, 500)).toBeGreaterThan(worldDepth(100, 200));
    expect(worldDepth(0)).toBe(0);
    expect(worldDepth(-50)).toBe(-50);
  });
});
