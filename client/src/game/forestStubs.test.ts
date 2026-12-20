import { describe, expect, it } from 'vitest';
import { CHUNK_SIZE_PX } from '../config';
import { chunkOriginPx } from './math';
import {
  FOREST_STUB_RING_CHUNKS,
  forestStubDecor,
  isForestStubChunk,
} from './forestStubs';
import {
  WORLD_CHUNK_MAX_X,
  WORLD_CHUNK_MAX_Y,
  WORLD_CHUNK_MIN_X,
  WORLD_CHUNK_MIN_Y,
} from './worldTopology';

describe('forest stubs', () => {
  it('marks only the ring outside the playable grid as stub chunks', () => {
    for (let chunkY = WORLD_CHUNK_MIN_Y; chunkY <= WORLD_CHUNK_MAX_Y; chunkY += 1) {
      for (let chunkX = WORLD_CHUNK_MIN_X; chunkX <= WORLD_CHUNK_MAX_X; chunkX += 1) {
        expect(isForestStubChunk(chunkX, chunkY)).toBe(false);
      }
    }

    for (const [chunkX, chunkY] of [
      [WORLD_CHUNK_MIN_X - 1, 0],
      [WORLD_CHUNK_MAX_X + 1, 0],
      [0, WORLD_CHUNK_MIN_Y - 1],
      [0, WORLD_CHUNK_MAX_Y + 1],
      [WORLD_CHUNK_MAX_X + FOREST_STUB_RING_CHUNKS, WORLD_CHUNK_MAX_Y + FOREST_STUB_RING_CHUNKS],
      [WORLD_CHUNK_MIN_X - FOREST_STUB_RING_CHUNKS, WORLD_CHUNK_MIN_Y - FOREST_STUB_RING_CHUNKS],
    ] as const) {
      expect(isForestStubChunk(chunkX, chunkY)).toBe(true);
    }

    for (const [chunkX, chunkY] of [
      [WORLD_CHUNK_MIN_X - FOREST_STUB_RING_CHUNKS - 1, 0],
      [WORLD_CHUNK_MAX_X + FOREST_STUB_RING_CHUNKS + 1, 0],
      [0, WORLD_CHUNK_MIN_Y - FOREST_STUB_RING_CHUNKS - 1],
      [0, WORLD_CHUNK_MAX_Y + FOREST_STUB_RING_CHUNKS + 1],
      [1.5, 5],
      [Number.NaN, 5],
      [Number.POSITIVE_INFINITY, 0],
    ] as const) {
      expect(isForestStubChunk(chunkX, chunkY)).toBe(false);
    }
  });

  it('generates deterministic decor inside the chunk pixel bounds', () => {
    let firCount = 0;
    let snowdriftCount = 0;

    for (const [chunkX, chunkY] of [[5, 0], [-5, 5], [0, -6], [6, -6], [-6, 6]] as const) {
      const first = forestStubDecor(chunkX, chunkY);
      const second = forestStubDecor(chunkX, chunkY);
      expect(first).toEqual(second);
      expect(first.length).toBeGreaterThan(0);

      const origin = chunkOriginPx(chunkX, chunkY);
      for (const placement of first) {
        expect(Number.isFinite(placement.x)).toBe(true);
        expect(Number.isFinite(placement.y)).toBe(true);
        expect(placement.x).toBeGreaterThanOrEqual(origin.x);
        expect(placement.x).toBeLessThan(origin.x + CHUNK_SIZE_PX);
        expect(placement.y).toBeGreaterThanOrEqual(origin.y);
        expect(placement.y).toBeLessThan(origin.y + CHUNK_SIZE_PX);
        expect(typeof placement.flipX).toBe('boolean');
        if (placement.kind === 'fir') firCount += 1;
        else snowdriftCount += 1;
      }
    }

    expect(firCount).toBeGreaterThan(snowdriftCount);
    expect(snowdriftCount).toBeGreaterThan(0);
  });
});
