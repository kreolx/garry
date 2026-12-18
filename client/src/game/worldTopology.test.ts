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
  it('defines a full 9x9 square world with three biome regions (81 playable chunks)', () => {
    expect(WORLD_CHUNK_MIN_X).toBe(-4);
    expect(WORLD_CHUNK_MAX_X).toBe(4);
    expect(WORLD_CHUNK_MIN_Y).toBe(-4);
    expect(WORLD_CHUNK_MAX_Y).toBe(4);
    expect(WORLD_CHUNK_COLUMNS).toBe(9);
    expect(WORLD_CHUNK_ROWS).toBe(9);
    expect(WORLD_CHUNK_COUNT).toBe(81);
    expect(WORLD_WIDTH_PX).toBe(9 * CHUNK_SIZE_PX);
    expect(WORLD_HEIGHT_PX).toBe(9 * CHUNK_SIZE_PX);
    expect(WORLD_WIDTH_PX).toBe(36_864);
    expect(WORLD_HEIGHT_PX).toBe(36_864);
    expect(WORLD_MIN_X_PX).toBe(-4 * CHUNK_SIZE_PX);
    expect(WORLD_MIN_Y_PX).toBe(-4 * CHUNK_SIZE_PX);
    expect(WORLD_MAX_X_PX).toBe(5 * CHUNK_SIZE_PX);
    expect(WORLD_MAX_Y_PX).toBe(5 * CHUNK_SIZE_PX);
    expect(WORLD_MIN_X_PX).toBe(-16_384);
    expect(WORLD_MIN_Y_PX).toBe(-16_384);
    expect(WORLD_MAX_X_PX).toBe(20_480);
    expect(WORLD_MAX_Y_PX).toBe(20_480);
    expect(VILLAGE_SPAWN).toEqual({
      x: 52 * TILE_SIZE_PX + TILE_SIZE_PX / 2,
      y: 64 * TILE_SIZE_PX + TILE_SIZE_PX / 2,
    });
    expect(VILLAGE_SPAWN).toEqual({ x: 1680, y: 2064 });
    expect(HUB_CHUNK_X).toBe(0);
    expect(HUB_CHUNK_Y).toBe(0);

    expect(WORLD_REGIONS.map((region) => region.id)).toEqual(['village', 'forest', 'castle']);
    expect(WORLD_REGIONS.map((region) => region.biome)).toEqual(['village', 'forest', 'castle']);

    expect(WORLD_CHUNKS).toHaveLength(81);
    const expectedRegions: Record<WorldRegionId, { biome: WorldBiome; count: number }> = {
      village: { biome: 'village', count: 9 },
      forest: { biome: 'forest', count: 53 },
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

    const teleportChunks = WORLD_CHUNKS.filter((chunk) => chunk.isTeleportChunk);
    expect(teleportChunks).toHaveLength(32);
    for (const chunk of WORLD_CHUNKS) {
      const onBorder = chunk.chunkX === WORLD_CHUNK_MIN_X
        || chunk.chunkX === WORLD_CHUNK_MAX_X
        || chunk.chunkY === WORLD_CHUNK_MIN_Y
        || chunk.chunkY === WORLD_CHUNK_MAX_Y;
      expect(chunk.isTeleportChunk).toBe(onBorder);
    }
    expect(WORLD_CHUNKS.filter((chunk) => chunk.isHubChunk)).toEqual([
      expect.objectContaining({ chunkX: 0, chunkY: 0, regionId: 'village', isTeleportChunk: false }),
    ]);
  });

  it('marks every in-grid square cell playable and rejects out-of-bounds coordinates', () => {
    let playableCount = 0;
    for (let chunkY = WORLD_CHUNK_MIN_Y; chunkY <= WORLD_CHUNK_MAX_Y; chunkY += 1) {
      for (let chunkX = WORLD_CHUNK_MIN_X; chunkX <= WORLD_CHUNK_MAX_X; chunkX += 1) {
        expect(isPlayableChunk(chunkX, chunkY)).toBe(true);
        expect(worldChunkDefinition(chunkX, chunkY)).toBeDefined();
        playableCount += 1;
      }
    }
    expect(playableCount).toBe(81);

    for (const [chunkX, chunkY] of [
      [-4, -4], [4, 4], [-4, 4], [4, -4], [0, -4], [-4, 0],
      [3, 3], [1, 1], [-2, 2], [0, 0],
    ] as const) {
      expect(isPlayableChunk(chunkX, chunkY)).toBe(true);
    }
    for (const [chunkX, chunkY] of [
      [-5, 0], [0, 5], [5, 5], [-5, -5], [5, 0], [0, -5],
      [4, 5], [-5, 4], [1.5, 0], [0, Number.NaN], [Number.POSITIVE_INFINITY, 0],
    ] as const) {
      expect(isPlayableChunk(chunkX, chunkY)).toBe(false);
      expect(worldChunkDefinition(chunkX, chunkY)).toBeUndefined();
      expect(isTeleportChunk(chunkX, chunkY)).toBe(false);
    }
  });

  it('describes biome, teleport, and hub flags for layout sample cells', () => {
    const samples: Array<[number, number, WorldRegionId, boolean, boolean]> = [
      [-4, -4, 'forest', true, false],
      [4, 4, 'forest', true, false],
      [0, -4, 'castle', true, false],
      [-4, 0, 'forest', true, false],
      [-1, -4, 'castle', true, false],
      [0, 4, 'castle', true, false],
      [-1, -3, 'forest', false, false],
      [-1, -2, 'castle', false, false],
      [-2, -1, 'forest', false, false],
      [0, 0, 'village', false, true],
      [1, 0, 'village', false, false],
      [3, 0, 'forest', false, false],
      [3, 3, 'forest', false, false],
      [0, 3, 'castle', false, false],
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
    for (const [chunkX, chunkY] of [[0, 0], [1, -1], [-2, 2]] as const) {
      expect(isTeleportChunk(chunkX, chunkY)).toBe(false);
      expect(isHubChunk(chunkX, chunkY)).toBe(chunkX === 0 && chunkY === 0);
    }
  });

  it('allows open crossings between adjacent playable chunks anywhere off-road', () => {
    const eastCandidate = { x: CHUNK_SIZE_PX + 4, y: 1000 };
    expect(resolveOutdoorPosition({ x: CHUNK_SIZE_PX - 4, y: 1000 }, eastCandidate)).toEqual(eastCandidate);

    const westCandidate = { x: -4, y: 1000 };
    expect(resolveOutdoorPosition({ x: 4, y: 1000 }, westCandidate)).toEqual(westCandidate);

    const northCandidate = { x: CHUNK_SIZE_PX + 1000, y: -4 };
    expect(resolveOutdoorPosition({ x: CHUNK_SIZE_PX + 1000, y: 4 }, northCandidate)).toEqual(northCandidate);

    const southCandidate = { x: 2 * CHUNK_SIZE_PX + 500, y: 2 * CHUNK_SIZE_PX + 4 };
    expect(resolveOutdoorPosition({ x: 2 * CHUNK_SIZE_PX + 500, y: 2 * CHUNK_SIZE_PX - 4 }, southCandidate))
      .toEqual(southCandidate);

    // Internal seam between two border teleport chunks is still an ordinary crossing.
    const borderSeamCandidate = { x: 4, y: -4 * CHUNK_SIZE_PX + 1000 };
    expect(resolveOutdoorPosition({ x: -4, y: -4 * CHUNK_SIZE_PX + 1000 }, borderSeamCandidate))
      .toEqual(borderSeamCandidate);

    // Crossing into a corner chunk from an adjacent border chunk does not wrap.
    const cornerEntryCandidate = { x: -4 * CHUNK_SIZE_PX + 100, y: -4 * CHUNK_SIZE_PX + 500 };
    expect(resolveOutdoorPosition({ x: -3 * CHUNK_SIZE_PX - 4, y: -4 * CHUNK_SIZE_PX + 500 }, cornerEntryCandidate))
      .toEqual(cornerEntryCandidate);
  });

  it('wraps exits from border teleport chunks onto the opposite world edge with radius inset', () => {
    const inset = PLAYER_RADIUS_PX + 1;
    expect(inset).toBe(11);

    // East exit from right border chunk (4,0) lands just inside the left edge.
    expect(resolveOutdoorPosition(
      { x: 4 * CHUNK_SIZE_PX + CHUNK_SIZE_PX - 4, y: 1040 },
      { x: 4 * CHUNK_SIZE_PX + CHUNK_SIZE_PX + 4, y: 1040 },
    )).toEqual({ x: WORLD_MIN_X_PX + inset, y: 1040 });
    expect(WORLD_MIN_X_PX + inset).toBe(-16_373);

    // West exit from left border chunk (-4,1) lands just inside the right edge.
    expect(resolveOutdoorPosition(
      { x: WORLD_MIN_X_PX + 4, y: CHUNK_SIZE_PX + 1000 },
      { x: WORLD_MIN_X_PX - 4, y: CHUNK_SIZE_PX + 1000 },
    )).toEqual({ x: WORLD_MAX_X_PX - inset, y: CHUNK_SIZE_PX + 1000 });
    expect(WORLD_MAX_X_PX - inset).toBe(20_469);

    // North exit from top border chunk (0,-4) lands just inside the bottom edge.
    expect(resolveOutdoorPosition(
      { x: 1000, y: WORLD_MIN_Y_PX + 4 },
      { x: 1000, y: WORLD_MIN_Y_PX - 4 },
    )).toEqual({ x: 1000, y: WORLD_MAX_Y_PX - inset });

    // South exit from bottom border chunk (1,4) lands just inside the top edge.
    expect(resolveOutdoorPosition(
      { x: CHUNK_SIZE_PX + 1000, y: WORLD_MAX_Y_PX - 4 },
      { x: CHUNK_SIZE_PX + 1000, y: WORLD_MAX_Y_PX + 4 },
    )).toEqual({ x: CHUNK_SIZE_PX + 1000, y: WORLD_MIN_Y_PX + inset });
  });

  it('wraps diagonal corner exits across both axes', () => {
    const inset = PLAYER_RADIUS_PX + 1;

    // North-east exit from top-right corner (4,-4) wraps east->west and north->south.
    expect(resolveOutdoorPosition(
      { x: WORLD_MAX_X_PX - 4, y: WORLD_MIN_Y_PX + 4 },
      { x: WORLD_MAX_X_PX + 8, y: WORLD_MIN_Y_PX - 8 },
    )).toEqual({ x: WORLD_MIN_X_PX + inset, y: WORLD_MAX_Y_PX - inset });

    // South-west exit from bottom-left corner (-4,4) wraps west->east and south->north.
    expect(resolveOutdoorPosition(
      { x: WORLD_MIN_X_PX + 4, y: WORLD_MAX_Y_PX - 4 },
      { x: WORLD_MIN_X_PX - 8, y: WORLD_MAX_Y_PX + 8 },
    )).toEqual({ x: WORLD_MAX_X_PX - inset, y: WORLD_MIN_Y_PX + inset });
  });

  it('falls back to spawn when candidate is non-finite or source is outside the playable world', () => {
    const previous = { x: 100, y: 200 };
    expect(resolveOutdoorPosition(previous, { x: Number.NaN, y: 0 })).toEqual(previous);
    expect(resolveOutdoorPosition({ x: Number.NaN, y: 0 }, { x: Number.NaN, y: 0 })).toEqual({ x: 1680, y: 2064 });
    expect(resolveOutdoorPosition({ x: Number.NaN, y: 0 }, { x: Number.NaN, y: 0 })).toEqual(VILLAGE_SPAWN);

    const outsideEastSource = { x: WORLD_MAX_X_PX + 100, y: 1000 };
    expect(resolveOutdoorPosition(outsideEastSource, { x: WORLD_MAX_X_PX + 200, y: 1000 })).toEqual(VILLAGE_SPAWN);

    const outsideCornerSource = { x: WORLD_MIN_X_PX - 100, y: WORLD_MIN_Y_PX - 100 };
    expect(resolveOutdoorPosition(outsideCornerSource, { x: WORLD_MIN_X_PX - 200, y: WORLD_MIN_Y_PX - 200 }))
      .toEqual(VILLAGE_SPAWN);

    expect(resolveOutdoorPosition({ x: Number.NaN, y: 0 }, { x: WORLD_MIN_X_PX - 10, y: 0 })).toEqual(VILLAGE_SPAWN);
  });

  it('preserves internal crossings and wraps border exits during local prediction via resolveOutdoorPosition', () => {
    const predictor = new LocalPredictor((pos, prev) => resolveOutdoorPosition(prev, pos));
    const noColliders = () => [];
    predictor.speed = 100;

    // Walking east off-road across x = CHUNK_SIZE_PX at y = 1000 is not clamped.
    predictor.reset(CHUNK_SIZE_PX - 4, 1000);
    predictor.predictStep(1, 0, 0.1, noColliders);
    expect(predictor.predictedPosition).toEqual({ x: CHUNK_SIZE_PX + 6, y: 1000 });

    // Walking west off-road from village (0,0) into forest (-1,0) is not clamped.
    predictor.reset(4, 1000);
    predictor.predictStep(-1, 0, 0.1, noColliders);
    expect(predictor.predictedPosition).toEqual({ x: -6, y: 1000 });

    // Walking east out of the right border chunk (4,0) wraps just inside the left edge.
    predictor.reset(4 * CHUNK_SIZE_PX + CHUNK_SIZE_PX - 4, 1040);
    predictor.predictStep(1, 0, 0.1, noColliders);
    expect(predictor.predictedPosition).toEqual({ x: WORLD_MIN_X_PX + PLAYER_RADIUS_PX + 1, y: 1040 });
    expect(predictor.predictedPosition).toEqual({ x: -16_373, y: 1040 });

    // Walking north out of the top border chunk (0,-4) wraps just inside the bottom edge.
    predictor.reset(1000, WORLD_MIN_Y_PX + 4);
    predictor.predictStep(0, -1, 0.1, noColliders);
    expect(predictor.predictedPosition).toEqual({ x: 1000, y: WORLD_MAX_Y_PX - PLAYER_RADIUS_PX - 1 });

    // Walking diagonally out of the top-right corner (4,-4) wraps both axes.
    predictor.reset(WORLD_MAX_X_PX - 4, WORLD_MIN_Y_PX + 4);
    predictor.predictStep(1, -1, 0.1, noColliders);
    expect(predictor.predictedPosition).toEqual({
      x: WORLD_MIN_X_PX + PLAYER_RADIUS_PX + 1,
      y: WORLD_MAX_Y_PX - PLAYER_RADIUS_PX - 1,
    });
  });
});
