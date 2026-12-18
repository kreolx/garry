import { describe, expect, it } from 'vitest';
import { CHUNK_SIZE_PX, PLAYER_RADIUS_PX, TILE_SIZE_PX } from '../config';
import { LocalPredictor } from './prediction';
import {
  HUB_CHUNK_X,
  HUB_CHUNK_Y,
  isHubChunk,
  isPlayableChunk,
  isTeleportChunk,
  resolveOutdoorPosition,
  VILLAGE_SPAWN,
  WORLD_CHUNK_COLUMNS,
  WORLD_CHUNK_COUNT,
  WORLD_CHUNK_MAX_X,
  WORLD_CHUNK_MAX_Y,
  WORLD_CHUNK_MIN_X,
  WORLD_CHUNK_MIN_Y,
  WORLD_CHUNK_ROWS,
  WORLD_CHUNKS,
  WORLD_HEIGHT_PX,
  WORLD_MAX_X_PX,
  WORLD_MAX_Y_PX,
  WORLD_MIN_X_PX,
  WORLD_MIN_Y_PX,
  WORLD_REGIONS,
  WORLD_WIDTH_PX,
  worldChunkDefinition,
  type WorldBiome,
  type WorldRegionId,
} from './worldTopology';

describe('world topology', () => {
  it('defines a 9x9 plus-shaped world with three biome regions (45 playable chunks)', () => {
    expect(WORLD_CHUNK_MIN_X).toBe(-4);
    expect(WORLD_CHUNK_MAX_X).toBe(4);
    expect(WORLD_CHUNK_MIN_Y).toBe(-4);
    expect(WORLD_CHUNK_MAX_Y).toBe(4);
    expect(WORLD_CHUNK_COLUMNS).toBe(9);
    expect(WORLD_CHUNK_ROWS).toBe(9);
    expect(WORLD_CHUNK_COUNT).toBe(45);
    expect(WORLD_WIDTH_PX).toBe(9 * CHUNK_SIZE_PX);
    expect(WORLD_HEIGHT_PX).toBe(9 * CHUNK_SIZE_PX);
    expect(WORLD_MIN_X_PX).toBe(-4 * CHUNK_SIZE_PX);
    expect(WORLD_MIN_Y_PX).toBe(-4 * CHUNK_SIZE_PX);
    expect(WORLD_MAX_X_PX).toBe(5 * CHUNK_SIZE_PX);
    expect(WORLD_MAX_Y_PX).toBe(5 * CHUNK_SIZE_PX);
    expect(VILLAGE_SPAWN).toEqual({
      x: 26 * TILE_SIZE_PX + TILE_SIZE_PX / 2,
      y: 32 * TILE_SIZE_PX + TILE_SIZE_PX / 2,
    });
    expect(VILLAGE_SPAWN).toEqual({ x: 848, y: 1040 });
    expect(HUB_CHUNK_X).toBe(0);
    expect(HUB_CHUNK_Y).toBe(0);

    expect(WORLD_REGIONS.map((region) => region.id)).toEqual(['village', 'forest', 'castle']);
    expect(WORLD_REGIONS.map((region) => region.biome)).toEqual(['village', 'forest', 'castle']);

    expect(WORLD_CHUNKS).toHaveLength(45);
    const expectedRegions: Record<WorldRegionId, { biome: WorldBiome; count: number }> = {
      village: { biome: 'village', count: 9 },
      forest: { biome: 'forest', count: 17 },
      castle: { biome: 'castle', count: 19 },
    };
    for (const [regionId, { biome, count }] of Object.entries(expectedRegions) as Array<[
      WorldRegionId,
      { biome: WorldBiome; count: number },
    ]>) {
      const regionChunks = WORLD_CHUNKS.filter((chunk) => chunk.regionId === regionId);
      expect(regionChunks).toHaveLength(count);
      for (const chunk of regionChunks) {
        expect(chunk.biome).toBe(biome);
        expect(worldChunkDefinition(chunk.chunkX, chunk.chunkY)).toBe(chunk);
      }
    }

    expect(WORLD_CHUNKS.filter((chunk) => chunk.isTeleportChunk)).toHaveLength(12);
    expect(WORLD_CHUNKS.filter((chunk) => chunk.isHubChunk)).toEqual([
      expect.objectContaining({ chunkX: 0, chunkY: 0, regionId: 'village', isTeleportChunk: false }),
    ]);
  });

  it('marks plus-shaped layout cells playable and rejects void or out-of-bounds coordinates', () => {
    let playableCount = 0;
    for (let chunkY = WORLD_CHUNK_MIN_Y; chunkY <= WORLD_CHUNK_MAX_Y; chunkY += 1) {
      for (let chunkX = WORLD_CHUNK_MIN_X; chunkX <= WORLD_CHUNK_MAX_X; chunkX += 1) {
        if (isPlayableChunk(chunkX, chunkY)) playableCount += 1;
      }
    }
    expect(playableCount).toBe(45);

    for (const [chunkX, chunkY] of [
      [-4, 0], [0, -4], [0, 4], [4, 0], [1, 1],
      [-1, -4], [1, 4], [-4, -1], [4, 1], [0, 0], [-2, -1], [2, 1],
    ] as const) {
      expect(isPlayableChunk(chunkX, chunkY)).toBe(true);
    }
    for (const [chunkX, chunkY] of [
      [-4, -4], [3, 3], [2, 2], [-5, 0], [0, 5],
      [2, -4], [-2, -2], [2, 4], [1.5, 0], [0, Number.NaN],
    ] as const) {
      expect(isPlayableChunk(chunkX, chunkY)).toBe(false);
    }

    expect(worldChunkDefinition(-4, -4)).toBeUndefined();
    expect(worldChunkDefinition(3, 3)).toBeUndefined();
    expect(worldChunkDefinition(5, 0)).toBeUndefined();
    expect(worldChunkDefinition(0, -5)).toBeUndefined();
  });

  it('describes biome, teleport, and hub flags for layout sample cells', () => {
    const samples: Array<[number, number, WorldRegionId, boolean, boolean]> = [
      [0, 0, 'village', false, true],
      [1, 0, 'village', false, false],
      [0, -4, 'castle', true, false],
      [-1, -4, 'castle', true, false],
      [1, 4, 'castle', true, false],
      [4, 0, 'forest', true, false],
      [-4, 0, 'forest', true, false],
      [4, 1, 'castle', true, false],
      [1, -2, 'forest', false, false],
      [-2, -1, 'forest', false, false],
      [-2, 1, 'castle', false, false],
      [2, 0, 'castle', false, false],
    ];
    for (const [chunkX, chunkY, regionId, teleport, hub] of samples) {
      expect(worldChunkDefinition(chunkX, chunkY)).toMatchObject({
        chunkX,
        chunkY,
        regionId,
        biome: regionId,
        isTeleportChunk: teleport,
        isHubChunk: hub,
      });
      expect(isTeleportChunk(chunkX, chunkY)).toBe(teleport);
      expect(isHubChunk(chunkX, chunkY)).toBe(hub);
    }
    expect(isTeleportChunk(-4, -4)).toBe(false);
    expect(isHubChunk(-4, -4)).toBe(false);
  });

  it('allows open crossings between adjacent playable chunks off-road', () => {
    const villageCrossing = { x: CHUNK_SIZE_PX + 2, y: 100 };
    expect(resolveOutdoorPosition({ x: CHUNK_SIZE_PX - 4, y: 100 }, villageCrossing)).toEqual(villageCrossing);

    const forestCrossing = { x: 2 * CHUNK_SIZE_PX + 2, y: CHUNK_SIZE_PX + 300 };
    expect(resolveOutdoorPosition({ x: 2 * CHUNK_SIZE_PX - 4, y: CHUNK_SIZE_PX + 300 }, forestCrossing)).toEqual(forestCrossing);

    const northCrossing = { x: CHUNK_SIZE_PX + 500, y: -CHUNK_SIZE_PX - 2 };
    expect(resolveOutdoorPosition({ x: CHUNK_SIZE_PX + 500, y: -CHUNK_SIZE_PX + 4 }, northCrossing)).toEqual(northCrossing);
  });

  it('clamps non-teleport chunks entering the void to source bounds with radius inset', () => {
    const inset = PLAYER_RADIUS_PX + 1;
    // (-1,-2) is a non-teleport castle chunk; (-2,-2) to its west is void.
    const westSource = { x: -CHUNK_SIZE_PX + 4, y: -CHUNK_SIZE_PX - 1000 };
    expect(resolveOutdoorPosition(westSource, { x: -CHUNK_SIZE_PX - 4, y: westSource.y })).toEqual({
      x: -CHUNK_SIZE_PX + inset,
      y: westSource.y,
    });

    // (-2,1) is a non-teleport castle chunk; (-2,2) to its south is void.
    const southSource = { x: -2 * CHUNK_SIZE_PX + 900, y: 2 * CHUNK_SIZE_PX - 4 };
    expect(resolveOutdoorPosition(southSource, { x: southSource.x, y: 2 * CHUNK_SIZE_PX + 4 })).toEqual({
      x: southSource.x,
      y: 2 * CHUNK_SIZE_PX - inset,
    });
  });

  it('teleports exits from orange edge chunks proportionally onto the hub chunk boundary', () => {
    const inset = PLAYER_RADIUS_PX + 1;
    const hubExitMax = CHUNK_SIZE_PX - inset;
    const mapLocal = (local: number): number => inset + (local / CHUNK_SIZE_PX) * (CHUNK_SIZE_PX - 2 * inset);

    // East exit from right orange chunk (4,0).
    const east = resolveOutdoorPosition(
      { x: 4 * CHUNK_SIZE_PX + 2044, y: 1040 },
      { x: 4 * CHUNK_SIZE_PX + 2052, y: 1040 },
    );
    expect(east.x).toBe(2037);
    expect(east.x).toBe(hubExitMax);
    expect(east.y).toBeCloseTo(mapLocal(1040), 5);
    expect(east.y).toBeCloseTo(1039.828125, 5);

    // North exit from top orange chunk (-1,-4).
    const northLocalX = 512;
    expect(resolveOutdoorPosition(
      { x: -CHUNK_SIZE_PX + northLocalX, y: -4 * CHUNK_SIZE_PX + 4 },
      { x: -CHUNK_SIZE_PX + northLocalX, y: -4 * CHUNK_SIZE_PX - 4 },
    )).toEqual({ x: mapLocal(northLocalX), y: inset });

    // West exit from left orange chunk (-4,-1).
    const westLocalY = 1536;
    expect(resolveOutdoorPosition(
      { x: -4 * CHUNK_SIZE_PX + 4, y: -CHUNK_SIZE_PX + westLocalY },
      { x: -4 * CHUNK_SIZE_PX - 4, y: -CHUNK_SIZE_PX + westLocalY },
    )).toEqual({ x: inset, y: mapLocal(westLocalY) });

    // South exit from bottom orange chunk (0,4).
    const southLocalX = 1536;
    expect(resolveOutdoorPosition(
      { x: southLocalX, y: 5 * CHUNK_SIZE_PX - 4 },
      { x: southLocalX, y: 5 * CHUNK_SIZE_PX + 4 },
    )).toEqual({ x: mapLocal(southLocalX), y: hubExitMax });
  });

  it('falls back to spawn when candidate is non-finite or source is outside the playable world', () => {
    const previous = { x: 100, y: 200 };
    expect(resolveOutdoorPosition(previous, { x: Number.NaN, y: 0 })).toEqual(previous);
    expect(resolveOutdoorPosition({ x: Number.NaN, y: 0 }, { x: Number.NaN, y: 0 })).toEqual(VILLAGE_SPAWN);

    const voidSource = { x: -4 * CHUNK_SIZE_PX + 10, y: -4 * CHUNK_SIZE_PX + 10 };
    expect(resolveOutdoorPosition(voidSource, { x: -4 * CHUNK_SIZE_PX - 10, y: voidSource.y })).toEqual(VILLAGE_SPAWN);
    expect(resolveOutdoorPosition({ x: Number.NaN, y: 0 }, { x: -4 * CHUNK_SIZE_PX - 10, y: 0 })).toEqual(VILLAGE_SPAWN);
  });

  it('teleports or preserves crossings during local prediction via resolveOutdoorPosition', () => {
    const predictor = new LocalPredictor((pos, prev) => resolveOutdoorPosition(prev, pos));
    const noColliders = () => [];
    predictor.speed = 100;

    // Walking east off-road from village (0,0) into village (1,0) is not clamped.
    predictor.reset(CHUNK_SIZE_PX - 4, 100);
    predictor.predictStep(1, 0, 0.1, noColliders);
    expect(predictor.predictedPosition).toEqual({ x: CHUNK_SIZE_PX + 6, y: 100 });

    // Walking east off-road from village (1,1) into forest (2,1) is not clamped.
    predictor.reset(2 * CHUNK_SIZE_PX - 4, CHUNK_SIZE_PX + 100);
    predictor.predictStep(1, 0, 0.1, noColliders);
    expect(predictor.predictedPosition).toEqual({ x: 2 * CHUNK_SIZE_PX + 6, y: CHUNK_SIZE_PX + 100 });

    // Walking east out of the right orange chunk (4,0) teleports to the hub east boundary.
    predictor.reset(4 * CHUNK_SIZE_PX + 2044, 1040);
    predictor.predictStep(1, 0, 0.1, noColliders);
    expect(predictor.predictedPosition.x).toBe(2037);
    expect(predictor.predictedPosition.y).toBeCloseTo(1039.828125, 5);

    // Walking west into void from non-teleport castle chunk (-1,-2) clamps with inset.
    predictor.reset(-CHUNK_SIZE_PX + 4, -3000);
    predictor.predictStep(-1, 0, 0.1, noColliders);
    expect(predictor.predictedPosition).toEqual({ x: -CHUNK_SIZE_PX + PLAYER_RADIUS_PX + 1, y: -3000 });
  });
});
