import { describe, expect, it } from 'vitest';
import { LocalPredictor } from './prediction';
import {
  isPlayableChunk,
  normalizeOutdoorPosition,
  WORLD_CHUNKS,
  WORLD_WIDTH_PX,
  wrappedWorldDelta,
} from './worldTopology';

describe('world topology', () => {
  it('contains one village, two forests and one castle in a four-chunk ring', () => {
    expect(WORLD_CHUNKS.map((chunk) => chunk.biome)).toEqual(['village', 'forest', 'castle', 'forest']);
    expect(isPlayableChunk(0, 0)).toBe(true);
    expect(isPlayableChunk(3, 0)).toBe(true);
    expect(isPlayableChunk(4, 0)).toBe(false);
    expect(isPlayableChunk(0, 1)).toBe(false);
  });

  it('wraps east and west road exits to opposite sides', () => {
    expect(normalizeOutdoorPosition({ x: WORLD_WIDTH_PX + 4, y: 1040 }).x).toBeCloseTo(4);
    expect(normalizeOutdoorPosition({ x: -4, y: 1040 }).x).toBeCloseTo(WORLD_WIDTH_PX - 4);
    expect(normalizeOutdoorPosition({ x: -4, y: 100 }).x).toBeGreaterThan(0);
    expect(normalizeOutdoorPosition({ x: WORLD_WIDTH_PX + 4, y: 100 }).x).toBeLessThan(WORLD_WIDTH_PX);
  });

  it('computes short wrapped deltas instead of world-length velocity spikes', () => {
    expect(wrappedWorldDelta({ x: 8188, y: 1040 }, { x: 4, y: 1040 }).x).toBe(8);
    expect(wrappedWorldDelta({ x: 4, y: 1040 }, { x: 8188, y: 1040 }).x).toBe(-8);
  });

  it('applies ring wrapping during local prediction', () => {
    const predictor = new LocalPredictor(normalizeOutdoorPosition);
    const noColliders = () => [];
    predictor.speed = 100;
    predictor.reset(8188, 1040);
    predictor.predictStep(1, 0, 0.1, noColliders);
    expect(predictor.predictedPosition.x).toBeCloseTo(6, 3);
    expect(predictor.predictedPosition.y).toBe(1040);

    predictor.reset(4, 1040);
    predictor.predictStep(-1, 0, 0.1, noColliders);
    expect(predictor.predictedPosition.x).toBeCloseTo(8186, 3);
  });
});
