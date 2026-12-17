import { describe, expect, it } from 'vitest';
import { CHUNK_SIZE_PX, PLAYER_RADIUS_PX } from '../config';
import { LocalPredictor } from './prediction';
import {
  isPlayableChunk,
  normalizeOutdoorPosition,
  WORLD_CHUNK_COLUMNS,
  WORLD_CHUNK_COUNT,
  WORLD_CHUNK_ROWS,
  WORLD_CHUNKS,
  WORLD_HEIGHT_PX,
  WORLD_REGIONS,
  WORLD_WIDTH_PX,
  worldChunkDefinition,
  wrappedWorldDelta,
  type WorldBiome,
  type WorldRegionId,
} from './worldTopology';

describe('world topology', () => {
  it('defines four 3x3 biome blocks with nine chunks each (36 total)', () => {
    expect(WORLD_CHUNK_COLUMNS).toBe(12);
    expect(WORLD_CHUNK_ROWS).toBe(3);
    expect(WORLD_CHUNK_COUNT).toBe(36);
    expect(WORLD_WIDTH_PX).toBe(12 * CHUNK_SIZE_PX);
    expect(WORLD_HEIGHT_PX).toBe(3 * CHUNK_SIZE_PX);
    expect(WORLD_REGIONS.map((region) => region.id)).toEqual(['village', 'forest', 'castle', 'return_forest']);
    expect(WORLD_CHUNKS).toHaveLength(36);

    const expectedBlocks: Array<{ id: WorldRegionId; biome: WorldBiome; startX: number }> = [
      { id: 'village', biome: 'village', startX: 0 },
      { id: 'forest', biome: 'forest', startX: 3 },
      { id: 'castle', biome: 'castle', startX: 6 },
      { id: 'return_forest', biome: 'forest', startX: 9 },
    ];

    for (const block of expectedBlocks) {
      const region = WORLD_REGIONS.find((candidate) => candidate.id === block.id);
      expect(region).toMatchObject({
        id: block.id,
        biome: block.biome,
        startX: block.startX,
        startY: 0,
        sizeChunks: 3,
      });

      const regionChunks = WORLD_CHUNKS.filter((chunk) => chunk.regionId === block.id);
      expect(regionChunks).toHaveLength(9);
      for (let chunkY = 0; chunkY < 3; chunkY += 1) {
        for (let offsetX = 0; offsetX < 3; offsetX += 1) {
          const chunkX = block.startX + offsetX;
          expect(regionChunks).toContainEqual(expect.objectContaining({
            chunkX,
            chunkY,
            biome: block.biome,
            regionId: block.id,
          }));
          expect(worldChunkDefinition(chunkX, chunkY)).toMatchObject({
            chunkX,
            chunkY,
            biome: block.biome,
            regionId: block.id,
          });
        }
      }
    }

    expect(worldChunkDefinition(-1, 0)).toBeUndefined();
    expect(worldChunkDefinition(12, 0)).toBeUndefined();
    expect(worldChunkDefinition(0, 3)).toBeUndefined();
  });

  it('marks every chunk in the 12x3 grid playable and rejects out-of-bounds coordinates', () => {
    for (let chunkY = 0; chunkY < WORLD_CHUNK_ROWS; chunkY += 1) {
      for (let chunkX = 0; chunkX < WORLD_CHUNK_COLUMNS; chunkX += 1) {
        expect(isPlayableChunk(chunkX, chunkY)).toBe(true);
      }
    }

    for (const [chunkX, chunkY] of [[0, 0], [11, 2], [1, 1], [3, 0], [6, 2]] as const) {
      expect(isPlayableChunk(chunkX, chunkY)).toBe(true);
    }
    for (const [chunkX, chunkY] of [[-1, 0], [12, 0], [0, 3], [0, -1]] as const) {
      expect(isPlayableChunk(chunkX, chunkY)).toBe(false);
    }
  });

  it('wraps east and west road exits to opposite sides on every chunk row', () => {
    for (const row of [0, 1, 2]) {
      const roadY = row * CHUNK_SIZE_PX + 1040;
      const east = normalizeOutdoorPosition({ x: WORLD_WIDTH_PX + 4, y: roadY });
      expect(east.x).toBeCloseTo(4, 5);
      expect(east.y).toBe(roadY);

      const west = normalizeOutdoorPosition({ x: -4, y: roadY });
      expect(west.x).toBeCloseTo(WORLD_WIDTH_PX - 4, 5);
      expect(west.y).toBe(roadY);
    }
  });

  it('clamps horizontal position off-road and vertical position to world bounds', () => {
    const inset = PLAYER_RADIUS_PX + 1;
    for (const offRoadY of [100, CHUNK_SIZE_PX + 100]) {
      expect(normalizeOutdoorPosition({ x: -4, y: offRoadY })).toEqual({ x: inset, y: offRoadY });
      expect(normalizeOutdoorPosition({ x: WORLD_WIDTH_PX + 4, y: offRoadY })).toEqual({
        x: WORLD_WIDTH_PX - inset,
        y: offRoadY,
      });
    }

    expect(normalizeOutdoorPosition({ x: 1040, y: -100 })).toEqual({ x: 1040, y: inset });
    expect(normalizeOutdoorPosition({ x: 1040, y: WORLD_HEIGHT_PX + 100 })).toEqual({
      x: 1040,
      y: WORLD_HEIGHT_PX - inset,
    });
  });

  it('computes short wrapped deltas across the expanded world edges', () => {
    expect(wrappedWorldDelta({ x: WORLD_WIDTH_PX - 4, y: 1040 }, { x: 4, y: 1040 })).toEqual({ x: 8, y: 0 });
    expect(wrappedWorldDelta({ x: 4, y: 1040 }, { x: WORLD_WIDTH_PX - 4, y: 1040 })).toEqual({ x: -8, y: 0 });
  });

  it('applies road wrapping during local prediction on multiple rows', () => {
    const predictor = new LocalPredictor(normalizeOutdoorPosition);
    const noColliders = () => [];
    predictor.speed = 100;

    for (const roadY of [1040, CHUNK_SIZE_PX + 1040]) {
      predictor.reset(WORLD_WIDTH_PX - 4, roadY);
      predictor.predictStep(1, 0, 0.1, noColliders);
      expect(predictor.predictedPosition.x).toBeCloseTo(6, 3);
      expect(predictor.predictedPosition.y).toBe(roadY);

      predictor.reset(4, roadY);
      predictor.predictStep(-1, 0, 0.1, noColliders);
      expect(predictor.predictedPosition.x).toBeCloseTo(WORLD_WIDTH_PX - 6, 3);
      expect(predictor.predictedPosition.y).toBe(roadY);
    }
  });
});
