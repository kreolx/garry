import { describe, expect, it } from 'vitest';
import { CHUNK_SIZE_PX, CHUNK_SIZE_TILES, ROAD_START_TILE } from '../config';
import {
  ChunkDescriptor,
  CollisionRect,
  Direction,
  InteriorDescriptor,
  SeatDescriptor,
  SnowDelta,
  SnowTileState,
} from '../generated/game';
import {
  CAMERA_SNAP_DISTANCE_PX,
  ChunkCache,
  computeChunkBounds,
  resolveChunkRequestCenter,
  shouldSnapCamera,
  snowTileIndex,
} from './chunkCache';
import { chunkFromWorld, chunkKey, localTileFromWorld } from './math';
import { isPlayableChunk, WORLD_MIN_X_PX } from './worldTopology';

function makeChunk(
  cx: number,
  cy: number,
  collisions: CollisionRect[] = [],
  snow: SnowDelta[] = [],
  interiors: InteriorDescriptor[] = [],
): ChunkDescriptor {
  return {
    worldSeed: 42n,
    generatorVersion: 1,
    chunkX: cx,
    chunkY: cy,
    sizeTiles: CHUNK_SIZE_TILES,
    tileSizePx: 32,
    roads: [],
    buildings: [],
    doors: [],
    collisions,
    decor: [],
    npcs: [],
    snowDeltas: snow,
    interiors,
    biome: 'village',
  };
}

function makeInterior(interiorId: string, seats: SeatDescriptor[]): InteriorDescriptor {
  return {
    interiorId,
    buildingId: `building_${interiorId}`,
    widthTiles: 20,
    heightTiles: 14,
    spawnPoint: { x: 160, y: 160 },
    returnPoint: { x: 100, y: 100 },
    exits: [],
    collisions: [],
    decor: [],
    npcs: [],
    seats,
  };
}

describe('chunk coordinate math', () => {
  it('maps negative world coordinates with floor division', () => {
    expect(chunkFromWorld(-1, -1)).toEqual({ chunkX: -1, chunkY: -1 });
    expect(chunkFromWorld(-CHUNK_SIZE_PX, -CHUNK_SIZE_PX)).toEqual({ chunkX: -1, chunkY: -1 });
    expect(chunkFromWorld(-CHUNK_SIZE_PX - 1, 0)).toEqual({ chunkX: -2, chunkY: 0 });
    expect(localTileFromWorld(-1, -1)).toEqual({
      chunkX: -1,
      chunkY: -1,
      localX: CHUNK_SIZE_TILES - 1,
      localY: CHUNK_SIZE_TILES - 1,
    });
    expect(chunkKey(-2, 3)).toBe('-2,3');
  });
});

describe('ChunkCache', () => {
  it('deduplicates in-flight requests, prioritizes nearest chunks and indexes collisions spatially', () => {
    const cache = new ChunkCache(16);
    const requested: string[] = [];
    cache.updateVisibleRequests({
      centerX: 100,
      centerY: 100,
      viewWidth: 800,
      viewHeight: 600,
      nowMs: 1_000,
      marginChunks: 1,
      maxInFlight: 3,
    }, (cx, cy) => { requested.push(chunkKey(cx, cy)); });

    expect(requested.length).toBe(3);
    expect(requested[0]).toBe('0,0');
    expect(cache.pendingCount).toBe(3);

    const second: string[] = [];
    cache.updateVisibleRequests({
      centerX: 100,
      centerY: 100,
      viewWidth: 800,
      viewHeight: 600,
      nowMs: 1_100,
      marginChunks: 1,
      maxInFlight: 6,
    }, (cx, cy) => { second.push(chunkKey(cx, cy)); });
    expect(second).not.toContain('0,0');

    const wall: CollisionRect = { colliderId: 'w', bounds: { x: 100, y: 100, width: 32, height: 32 } };
    cache.put(makeChunk(0, 0, [wall]), 1_200);
    const out: CollisionRect[] = [];
    cache.getCollidersNear(110, 110, 10, out);
    expect(out.map((c) => c.colliderId)).toEqual(['w']);
    cache.getCollidersNear(1_500, 1_500, 10, out);
    expect(out.length).toBe(0);
  });

  it('returns colliders from every spatial bucket of a chunk without duplicates', () => {
    const cache = new ChunkCache(16);
    const right: CollisionRect = { colliderId: 'right', bounds: { x: 260, y: 100, width: 18, height: 18 } };
    const below: CollisionRect = { colliderId: 'below', bounds: { x: 200, y: 260, width: 18, height: 18 } };
    const spanning: CollisionRect = { colliderId: 'spanning', bounds: { x: 240, y: 240, width: 40, height: 40 } };
    cache.put(makeChunk(0, 0, [right, below, spanning]), 1_000);

    // The query circle starts in bucket (0, 0) and crosses into its neighbours.
    const ids = cache.getCollidersNear(250, 110, 18).map((c) => c.colliderId).sort();
    expect(ids).toEqual(['right', 'spanning']);
    const corner = cache.getCollidersNear(250, 250, 18).map((c) => c.colliderId).sort();
    expect(corner).toEqual(['below', 'right', 'spanning']);
  });

  it('requests only playable world chunks when worldMapOnly is enabled', () => {
    const viewWidth = 800;
    const viewHeight = 600;
    const marginChunks = 1;
    const collectRequested = (centerX: number, centerY: number): string[] => {
      const cache = new ChunkCache(16);
      const requested: string[] = [];
      cache.updateVisibleRequests({
        centerX,
        centerY,
        viewWidth,
        viewHeight,
        nowMs: 1_000,
        marginChunks,
        maxInFlight: 16,
        worldMapOnly: true,
      }, (cx, cy) => { requested.push(chunkKey(cx, cy)); });
      return requested;
    };
    const playableInBounds = (centerX: number, centerY: number): string[] => {
      const bounds = computeChunkBounds({ x: centerX, y: centerY }, viewWidth, viewHeight, marginChunks);
      const keys: string[] = [];
      for (let cy = bounds.minChunkY; cy <= bounds.maxChunkY; cy += 1) {
        for (let cx = bounds.minChunkX; cx <= bounds.maxChunkX; cx += 1) {
          if (isPlayableChunk(cx, cy)) keys.push(chunkKey(cx, cy));
        }
      }
      return keys;
    };

    const nearOrigin = collectRequested(100, 100);
    const expectedNearOrigin = playableInBounds(100, 100);
    expect(expectedNearOrigin).toHaveLength(16);
    expect(nearOrigin).toHaveLength(16);
    expect(nearOrigin[0]).toBe('0,0');
    expect(new Set(nearOrigin)).toEqual(new Set(expectedNearOrigin));
    expect(nearOrigin).toContain('-1,0');
    expect(nearOrigin).toContain('0,-1');
    expect(nearOrigin).toContain('1,1');
    expect(nearOrigin).toContain('-2,-2');
    for (const key of nearOrigin) {
      const [cx, cy] = key.split(',').map(Number);
      expect(isPlayableChunk(cx, cy)).toBe(true);
    }

    // Near the left world border, out-of-grid columns (-6,* and -5,*) are filtered out.
    const nearLeftEdge = collectRequested(WORLD_MIN_X_PX + 100, 100);
    const expectedNearLeftEdge = playableInBounds(WORLD_MIN_X_PX + 100, 100);
    expect(expectedNearLeftEdge.length).toBeGreaterThan(0);
    expect(nearLeftEdge[0]).toBe('-4,0');
    expect(new Set(nearLeftEdge)).toEqual(new Set(expectedNearLeftEdge));
    expect(nearLeftEdge).not.toContain('-5,0');

    // Bottom-right corner teleport chunk (4,4) is playable forest; (5,4), (4,5), (5,5) are outside the grid.
    const farCornerX = 4 * CHUNK_SIZE_PX + 100;
    const farCornerY = 4 * CHUNK_SIZE_PX + 100;
    const nearFarCorner = collectRequested(farCornerX, farCornerY);
    const expectedFarCorner = playableInBounds(farCornerX, farCornerY);
    expect(expectedFarCorner.length).toBeGreaterThan(0);
    expect(nearFarCorner[0]).toBe('4,4');
    expect(new Set(nearFarCorner)).toEqual(new Set(expectedFarCorner));
    expect(nearFarCorner).not.toContain('5,4');
    expect(nearFarCorner).not.toContain('4,5');
    expect(nearFarCorner).not.toContain('5,5');
    for (const key of nearFarCorner) {
      const [cx, cy] = key.split(',').map(Number);
      expect(isPlayableChunk(cx, cy)).toBe(true);
    }
  });

  it('evicts least-recently-used chunks outside the visible set when capacity is exceeded', () => {
    const cache = new ChunkCache(4);
    cache.put(makeChunk(0, 0), 1);
    cache.put(makeChunk(1, 0), 2);
    cache.put(makeChunk(2, 0), 3);
    cache.put(makeChunk(3, 0), 4);
    cache.get(3, 0, 5);
    cache.put(makeChunk(4, 0), 6);

    expect(cache.size).toBe(4);
    expect(cache.has(0, 0)).toBe(false);
    expect(cache.has(3, 0)).toBe(true);
    expect(cache.stats().evictions).toBe(1);
  });

  it('merges chunk snow deltas and applies live snow updates to the nearest player chunk', () => {
    const cache = new ChunkCache(16);
    const initial: SnowDelta = {
      tile: { x: 10, y: 10 },
      state: SnowTileState.TRAMPLED,
      clearedPermyriad: 4_000,
      updatedServerTick: 1n,
      restoreAfterUnixMs: 0n,
    };
    cache.put(makeChunk(0, 0, [], [initial]), 1_000);
    expect(cache.getSnowDelta(0, 0, 10, 10, Date.now())?.state).toBe(SnowTileState.TRAMPLED);

    const cleared: SnowDelta = {
      tile: { x: 10, y: 10 },
      state: SnowTileState.CLEARED,
      clearedPermyriad: 10_000,
      updatedServerTick: 2n,
      restoreAfterUnixMs: 0n,
    };
    const dirty = cache.applySnowUpdates([cleared], Date.now(), { x: 10 * 32 + 16, y: 10 * 32 + 16 });
    expect(dirty).toEqual(['0,0']);
    expect(cache.getSnowDelta(0, 0, 10, 10, Date.now())?.state).toBe(SnowTileState.CLEARED);
    expect(snowTileIndex(10, 10)).toBe(10 * CHUNK_SIZE_TILES + 10);
  });

  it('ignores snow updates on roads and expires timed restoration deltas', () => {
    const cache = new ChunkCache(16);
    cache.put(makeChunk(0, 0), 1_000);
    const roadLocal = ROAD_START_TILE + 1;
    const roadUpdate: SnowDelta = {
      tile: { x: roadLocal, y: roadLocal },
      state: SnowTileState.DEEP,
      clearedPermyriad: 0,
      updatedServerTick: 1n,
      restoreAfterUnixMs: 0n,
    };
    expect(cache.applySnowUpdates([roadUpdate], Date.now(), { x: roadLocal * 32 + 16, y: roadLocal * 32 + 16 })).toEqual([]);

    const now = Date.now();
    const temporary: SnowDelta = {
      tile: { x: 10, y: 10 },
      state: SnowTileState.CLEARED,
      clearedPermyriad: 10_000,
      updatedServerTick: 2n,
      restoreAfterUnixMs: BigInt(now + 1_000),
    };
    cache.applySnowUpdates([temporary], now, { x: 336, y: 336 });
    expect(cache.getSnowDelta(0, 0, 10, 10, now + 999)?.state).toBe(SnowTileState.CLEARED);
    expect(cache.getSnowDelta(0, 0, 10, 10, now + 1_001)).toBeUndefined();
  });

  it('routes live snow updates by explicit chunk coordinates across chunk boundaries', () => {
    const cache = new ChunkCache(16);
    cache.put(makeChunk(0, 0), 1_000);
    cache.put(makeChunk(1, 0), 1_000);
    cache.put(makeChunk(-1, 0), 1_000);
    cache.put(makeChunk(0, 0), 1_000);

    const eastUpdate: SnowDelta = {
      tile: { x: 10, y: 10 },
      state: SnowTileState.CLEARED,
      clearedPermyriad: 10_000,
      updatedServerTick: 5n,
      restoreAfterUnixMs: 0n,
      chunkX: 1,
      chunkY: 0,
    };
    const westUpdate: SnowDelta = {
      tile: { x: 10, y: 10 },
      state: SnowTileState.TRAMPLED,
      clearedPermyriad: 2_000,
      updatedServerTick: 6n,
      restoreAfterUnixMs: 0n,
      chunkX: -1,
      chunkY: 0,
    };
    const originUpdate: SnowDelta = {
      tile: { x: 10, y: 10 },
      state: SnowTileState.CLEARED,
      clearedPermyriad: 10_000,
      updatedServerTick: 7n,
      restoreAfterUnixMs: 0n,
      chunkX: 0,
      chunkY: 0,
    };

    const dirty = cache.applySnowUpdates(
      [eastUpdate, westUpdate, originUpdate],
      Date.now(),
      { x: (CHUNK_SIZE_TILES - 1) * 32 + 16, y: 10 * 32 + 16 },
    );

    expect(dirty.sort()).toEqual(['-1,0', '0,0', '1,0']);
    expect(cache.getSnowDelta(1, 0, 10, 10, Date.now())?.state).toBe(SnowTileState.CLEARED);
    expect(cache.getSnowDelta(-1, 0, 10, 10, Date.now())?.state).toBe(SnowTileState.TRAMPLED);
    expect(cache.getSnowDelta(0, 0, 10, 10, Date.now())?.state).toBe(SnowTileState.CLEARED);
  });

  it('ignores descriptor snow deltas addressed to a different chunk', () => {
    const foreign: SnowDelta = {
      tile: { x: 10, y: 10 },
      state: SnowTileState.CLEARED,
      clearedPermyriad: 10_000,
      updatedServerTick: 1n,
      restoreAfterUnixMs: 0n,
      chunkX: 2,
      chunkY: 0,
    };
    const cache = new ChunkCache(4);
    cache.put(makeChunk(0, 0, [], [foreign]), 1_000);
    expect(cache.getSnowDelta(0, 0, 10, 10, Date.now())).toBeUndefined();
  });

  it('uses server time estimate rather than skewed local wall clock for snow restoration', () => {
    const serverNow = 1_700_000_000_000;
    const restoreAt = BigInt(serverNow + 30_000);
    const delta: SnowDelta = {
      tile: { x: 10, y: 10 },
      state: SnowTileState.CLEARED,
      clearedPermyriad: 10_000,
      updatedServerTick: 1n,
      restoreAfterUnixMs: restoreAt,
      chunkX: 0,
      chunkY: 0,
    };
    const cache = new ChunkCache(4);
    cache.put(makeChunk(0, 0, [], [delta]), 1_000, serverNow);

    const skewedClientNow = serverNow + 3_600_000;
    expect(cache.getSnowDelta(0, 0, 10, 10, serverNow + 29_999)?.state).toBe(SnowTileState.CLEARED);
    expect(cache.getSnowDelta(0, 0, 10, 10, serverNow + 30_000)).toBeUndefined();
    expect(skewedClientNow).toBeGreaterThan(Number(restoreAt));
  });

  it('refreshes interior seat occupancy from a live descriptor while preserving live snow deltas and LRU touch', () => {
    const serverNow = 1_700_000_000_000;
    const cache = new ChunkCache(16);
    cache.updateVisibleRequests({
      centerX: 100,
      centerY: 100,
      viewWidth: 100,
      viewHeight: 100,
      nowMs: 900,
      marginChunks: 0,
      maxInFlight: 1,
    }, () => { /* sent */ });
    expect(cache.pendingCount).toBe(1);

    const freeInterior = makeInterior('inn_0_0', [{
      seatId: 'seat-1',
      position: { x: 96, y: 96 },
      facing: Direction.DOWN,
      occupiedByPlayerId: '',
    }]);
    cache.put(makeChunk(0, 0, [], [], [freeInterior]), 1_000, serverNow);
    expect(cache.pendingCount).toBe(0);
    expect(cache.peek(0, 0)?.descriptor.interiors[0]?.seats[0]?.occupiedByPlayerId).toBe('');

    const cleared: SnowDelta = {
      tile: { x: 10, y: 10 },
      state: SnowTileState.CLEARED,
      clearedPermyriad: 10_000,
      updatedServerTick: 2n,
      restoreAfterUnixMs: 0n,
      chunkX: 0,
      chunkY: 0,
    };
    expect(cache.applySnowUpdates([cleared], serverNow, { x: 336, y: 336 })).toEqual(['0,0']);

    const occupiedInterior = makeInterior('inn_0_0', [{
      seatId: 'seat-1',
      position: { x: 96, y: 96 },
      facing: Direction.DOWN,
      occupiedByPlayerId: 'player-2',
    }]);
    const entry = cache.put(makeChunk(0, 0, [], [cleared], [occupiedInterior]), 2_000, serverNow);

    expect(entry.descriptor.interiors[0]?.seats[0]?.occupiedByPlayerId).toBe('player-2');
    expect(cache.peek(0, 0)?.descriptor.interiors[0]?.seats[0]?.occupiedByPlayerId).toBe('player-2');
    expect(cache.getSnowDelta(0, 0, 10, 10, serverNow)?.state).toBe(SnowTileState.CLEARED);
    expect(entry.snowByTile.get(snowTileIndex(10, 10))?.state).toBe(SnowTileState.CLEARED);
    expect(entry.lastUsedAt).toBe(2_000);
    expect(cache.size).toBe(1);
  });

  it('updates interiors even when incoming snow is empty and keeps existing data on empty incoming interiors', () => {
    const serverNow = 1_700_000_000_000;
    const cache = new ChunkCache(16);
    const trampled: SnowDelta = {
      tile: { x: 12, y: 12 },
      state: SnowTileState.TRAMPLED,
      clearedPermyriad: 3_000,
      updatedServerTick: 1n,
      restoreAfterUnixMs: 0n,
      chunkX: 0,
      chunkY: 0,
    };
    const freeInterior = makeInterior('inn_0_0', [{
      seatId: 'seat-1',
      position: { x: 96, y: 96 },
      facing: Direction.DOWN,
      occupiedByPlayerId: '',
    }]);
    const occupiedInterior = makeInterior('inn_0_0', [{
      seatId: 'seat-1',
      position: { x: 96, y: 96 },
      facing: Direction.DOWN,
      occupiedByPlayerId: 'player-7',
    }]);

    cache.put(makeChunk(0, 0, [], [trampled], [freeInterior]), 1_000, serverNow);
    cache.put(makeChunk(0, 0, [], [], [occupiedInterior]), 2_000, serverNow);

    expect(cache.peek(0, 0)?.descriptor.interiors[0]?.seats[0]?.occupiedByPlayerId).toBe('player-7');
    expect(cache.getSnowDelta(0, 0, 12, 12, serverNow)?.state).toBe(SnowTileState.TRAMPLED);

    cache.put(makeChunk(0, 0), 3_000, serverNow);
    expect(cache.peek(0, 0)?.descriptor.interiors[0]?.seats[0]?.occupiedByPlayerId).toBe('player-7');
    expect(cache.getSnowDelta(0, 0, 12, 12, serverNow)?.state).toBe(SnowTileState.TRAMPLED);
  });

  it('requests chunks on both sides of a seam nearest-first, dedupes pending and respects maxInFlight', () => {
    const cache = new ChunkCache(48);
    const first: string[] = [];
    cache.updateVisibleRequests({
      centerX: CHUNK_SIZE_PX - 1,
      centerY: 100,
      viewWidth: 800,
      viewHeight: 600,
      nowMs: 1_000,
      marginChunks: 1,
      maxInFlight: 3,
    }, (cx, cy) => { first.push(chunkKey(cx, cy)); });

    expect(first).toEqual(['0,0', '0,-1', '-1,0']);
    expect(cache.pendingCount).toBe(3);

    const second: string[] = [];
    cache.updateVisibleRequests({
      centerX: CHUNK_SIZE_PX - 1,
      centerY: 100,
      viewWidth: 800,
      viewHeight: 600,
      nowMs: 1_100,
      marginChunks: 1,
      maxInFlight: 6,
    }, (cx, cy) => { second.push(chunkKey(cx, cy)); });

    expect(second[0]).toBe('1,0');
    expect(second).toEqual(['1,0', '0,1', '-1,-1']);
    expect(cache.pendingCount).toBe(6);

    const third: string[] = [];
    cache.updateVisibleRequests({
      centerX: CHUNK_SIZE_PX - 1,
      centerY: 100,
      viewWidth: 800,
      viewHeight: 600,
      nowMs: 1_200,
      marginChunks: 1,
      maxInFlight: 6,
    }, (cx, cy) => { third.push(chunkKey(cx, cy)); });
    expect(third).toEqual([]);
  });

  it('prioritizes newly missing chunks after the player crosses a chunk seam', () => {
    const cache = new ChunkCache(48);
    for (const [cx, cy] of [[0, 0], [0, -1], [-1, 0], [1, 0], [0, 1]] as const) {
      cache.put(makeChunk(cx, cy), 500);
    }

    const before: string[] = [];
    cache.updateVisibleRequests({
      centerX: CHUNK_SIZE_PX - 1,
      centerY: 100,
      viewWidth: 800,
      viewHeight: 600,
      nowMs: 1_000,
      marginChunks: 1,
      maxInFlight: 2,
    }, (cx, cy) => { before.push(chunkKey(cx, cy)); });
    expect(before).toEqual(['-1,-1', '1,-1']);

    const after: string[] = [];
    cache.updateVisibleRequests({
      centerX: CHUNK_SIZE_PX + 1,
      centerY: 100,
      viewWidth: 800,
      viewHeight: 600,
      nowMs: 1_100,
      marginChunks: 1,
      maxInFlight: 4,
    }, (cx, cy) => { after.push(chunkKey(cx, cy)); });
    expect(after).toEqual(['2,0', '1,1']);
    expect(cache.pendingCount).toBe(4);
  });

  it('prioritizes player-centered chunks across negative seams', () => {
    const cache = new ChunkCache(48);
    const nearOrigin: string[] = [];
    cache.updateVisibleRequests({
      centerX: -1,
      centerY: -1,
      viewWidth: 800,
      viewHeight: 600,
      nowMs: 1_000,
      marginChunks: 1,
      maxInFlight: 5,
    }, (cx, cy) => { nearOrigin.push(chunkKey(cx, cy)); });
    expect(nearOrigin).toEqual(['-1,-1', '-1,-2', '-2,-1', '0,-1', '-1,0']);

    const westCache = new ChunkCache(48);
    const west: string[] = [];
    westCache.updateVisibleRequests({
      centerX: -CHUNK_SIZE_PX - 1,
      centerY: 100,
      viewWidth: 800,
      viewHeight: 600,
      nowMs: 1_100,
      marginChunks: 1,
      maxInFlight: 2,
    }, (cx, cy) => { west.push(chunkKey(cx, cy)); });
    expect(west).toEqual(['-2,0', '-2,-1']);
  });

  it('does not leak in-flight slots when sendRequest returns false', () => {
    const cache = new ChunkCache(16);
    const attempts: string[] = [];
    cache.updateVisibleRequests({
      centerX: CHUNK_SIZE_PX - 1,
      centerY: 100,
      viewWidth: 800,
      viewHeight: 600,
      nowMs: 1_000,
      marginChunks: 1,
      maxInFlight: 2,
    }, (cx, cy) => {
      const key = chunkKey(cx, cy);
      attempts.push(key);
      return key !== '0,0';
    });

    expect(attempts).toEqual(['0,0', '0,-1', '-1,0']);
    expect(cache.pendingCount).toBe(2);
  });

  it('reports changed chunk keys and per-chunk tile refs across multiple chunks', () => {
    const cache = new ChunkCache(16);
    cache.put(makeChunk(0, 0), 1_000);
    cache.put(makeChunk(1, 0), 1_000);

    const firstTile: SnowDelta = {
      tile: { x: 10, y: 10 },
      state: SnowTileState.CLEARED,
      clearedPermyriad: 10_000,
      updatedServerTick: 1n,
      restoreAfterUnixMs: 0n,
      chunkX: 0,
      chunkY: 0,
    };
    const secondTile: SnowDelta = {
      tile: { x: 12, y: 14 },
      state: SnowTileState.TRAMPLED,
      clearedPermyriad: 4_000,
      updatedServerTick: 2n,
      restoreAfterUnixMs: 0n,
      chunkX: 0,
      chunkY: 0,
    };
    const eastTile: SnowDelta = {
      tile: { x: 5, y: 6 },
      state: SnowTileState.CLEARED,
      clearedPermyriad: 8_000,
      updatedServerTick: 3n,
      restoreAfterUnixMs: 0n,
      chunkX: 1,
      chunkY: 0,
    };

    const result = cache.applySnowUpdatesDetailed(
      [firstTile, secondTile, eastTile],
      Date.now(),
      { x: 336, y: 336 },
    );

    expect(result.chunkKeys).toEqual(['0,0', '1,0']);
    expect(result.changes).toEqual([
      {
        key: '0,0',
        chunkX: 0,
        chunkY: 0,
        tiles: [{ localX: 10, localY: 10 }, { localX: 12, localY: 14 }],
      },
      {
        key: '1,0',
        chunkX: 1,
        chunkY: 0,
        tiles: [{ localX: 5, localY: 6 }],
      },
    ]);
  });

  it('dedupes repeated tile updates within one batch per chunk', () => {
    const cache = new ChunkCache(16);
    cache.put(makeChunk(0, 0), 1_000);

    const first: SnowDelta = {
      tile: { x: 10, y: 10 },
      state: SnowTileState.TRAMPLED,
      clearedPermyriad: 2_000,
      updatedServerTick: 1n,
      restoreAfterUnixMs: 0n,
      chunkX: 0,
      chunkY: 0,
    };
    const second: SnowDelta = {
      tile: { x: 10, y: 10 },
      state: SnowTileState.CLEARED,
      clearedPermyriad: 10_000,
      updatedServerTick: 2n,
      restoreAfterUnixMs: 0n,
      chunkX: 0,
      chunkY: 0,
    };

    const result = cache.applySnowUpdatesDetailed([first, second], Date.now(), { x: 336, y: 336 });

    expect(result.chunkKeys).toEqual(['0,0']);
    expect(result.changes).toEqual([
      {
        key: '0,0',
        chunkX: 0,
        chunkY: 0,
        tiles: [{ localX: 10, localY: 10 }],
      },
    ]);
  });

  it('reports a tile again when an expired restoration delta is removed', () => {
    const cache = new ChunkCache(16);
    cache.put(makeChunk(0, 0), 1_000);
    const now = Date.now();
    const temporary: SnowDelta = {
      tile: { x: 10, y: 10 },
      state: SnowTileState.CLEARED,
      clearedPermyriad: 10_000,
      updatedServerTick: 2n,
      restoreAfterUnixMs: BigInt(now + 1_000),
      chunkX: 0,
      chunkY: 0,
    };
    const applied = cache.applySnowUpdatesDetailed([temporary], now, { x: 336, y: 336 });
    expect(applied.chunkKeys).toEqual(['0,0']);
    expect(applied.changes[0]?.tiles).toEqual([{ localX: 10, localY: 10 }]);

    const expired = cache.applySnowUpdatesDetailed([temporary], now + 1_000, { x: 336, y: 336 });
    expect(expired.chunkKeys).toEqual(['0,0']);
    expect(expired.changes).toEqual([
      {
        key: '0,0',
        chunkX: 0,
        chunkY: 0,
        tiles: [{ localX: 10, localY: 10 }],
      },
    ]);
    expect(cache.peek(0, 0)?.snowByTile.has(snowTileIndex(10, 10))).toBe(false);
  });

  it('does not report unchanged duplicate updates', () => {
    const cache = new ChunkCache(16);
    cache.put(makeChunk(0, 0), 1_000);
    const update: SnowDelta = {
      tile: { x: 10, y: 10 },
      state: SnowTileState.CLEARED,
      clearedPermyriad: 10_000,
      updatedServerTick: 2n,
      restoreAfterUnixMs: 0n,
      chunkX: 0,
      chunkY: 0,
    };
    const now = Date.now();
    const first = cache.applySnowUpdatesDetailed([update], now, { x: 336, y: 336 });
    expect(first.chunkKeys).toEqual(['0,0']);

    const second = cache.applySnowUpdatesDetailed([update], now, { x: 336, y: 336 });
    expect(second).toEqual({ chunkKeys: [], changes: [] });
  });

  it('clear resets entries, pending requests and desired keys', () => {
    const cache = new ChunkCache(4);
    const initial: string[] = [];
    cache.updateVisibleRequests({
      centerX: 100,
      centerY: 100,
      viewWidth: 800,
      viewHeight: 600,
      nowMs: 1_000,
      marginChunks: 1,
      maxInFlight: 2,
    }, (cx, cy) => { initial.push(chunkKey(cx, cy)); });
    cache.put(makeChunk(0, 0), 1_100);
    expect(cache.size).toBe(1);
    expect(cache.pendingCount).toBe(1);

    cache.clear();
    expect(cache.size).toBe(0);
    expect(cache.pendingCount).toBe(0);
    expect(cache.keys()).toEqual([]);

    const reRequested: string[] = [];
    cache.updateVisibleRequests({
      centerX: 100,
      centerY: 100,
      viewWidth: 800,
      viewHeight: 600,
      nowMs: 1_200,
      marginChunks: 1,
      maxInFlight: 1,
    }, (cx, cy) => { reRequested.push(chunkKey(cx, cy)); });
    expect(reRequested).toEqual(['0,0']);

    cache.clear();
    for (let cx = 0; cx < 5; cx += 1) {
      cache.put(makeChunk(cx, 0), 2_000 + cx);
    }
    expect(cache.size).toBe(4);
    expect(cache.has(0, 0)).toBe(false);
  });
});

describe('chunk request center and camera snap helpers', () => {
  it('uses the predicted player position for requests once initialized, falling back to the camera', () => {
    const camera = { x: 320, y: 240 };
    const player = { x: CHUNK_SIZE_PX * 4 + 17, y: 100 };

    expect(resolveChunkRequestCenter(player, camera, false)).toEqual(camera);
    expect(resolveChunkRequestCenter(player, camera, true)).toEqual(player);
    expect(resolveChunkRequestCenter(null, camera, true)).toEqual(camera);
    expect(resolveChunkRequestCenter({ x: Number.NaN, y: 100 }, camera, true)).toEqual(camera);
  });

  it('snaps the camera only when the target is beyond the teleport threshold', () => {
    const camera = { x: 0, y: 0 };
    expect(shouldSnapCamera(camera, { x: 120, y: -80 })).toBe(false);
    expect(shouldSnapCamera(camera, { x: CAMERA_SNAP_DISTANCE_PX, y: 0 })).toBe(false);
    expect(shouldSnapCamera(camera, { x: CAMERA_SNAP_DISTANCE_PX + 1, y: 0 })).toBe(true);
    expect(shouldSnapCamera(camera, { x: 600, y: 600 })).toBe(true);
    expect(shouldSnapCamera(camera, { x: 200, y: 0 }, 160)).toBe(true);
    expect(shouldSnapCamera({ x: Number.NaN, y: 0 }, { x: 5_000, y: 0 })).toBe(false);
  });

  it('computes player-centered render bounds even while the camera center is stale after a snap', () => {
    const staleCamera = { x: 100, y: 100 };
    const player = { x: CHUNK_SIZE_PX * 4 + 17, y: 100 };

    expect(computeChunkBounds(staleCamera, 800, 600, 1)).toEqual({
      minChunkX: -2,
      minChunkY: -2,
      maxChunkX: 1,
      maxChunkY: 1,
    });

    const snapCenter = resolveChunkRequestCenter(player, staleCamera, true);
    const snapBounds = computeChunkBounds(snapCenter, 800, 600, 1);
    expect(snapBounds).toEqual({
      minChunkX: 2,
      minChunkY: -2,
      maxChunkX: 5,
      maxChunkY: 1,
    });

    // Desired keys cover the player's new chunks immediately, without waiting
    // for preRender to update cam.worldView or for the next 250ms sync.
    const cache = new ChunkCache(16);
    cache.put(makeChunk(2, 0), 1_000);
    cache.put(makeChunk(5, 0), 1_000);
    cache.put(makeChunk(6, 0), 1_000);
    cache.get(2, 0, 1_100);
    cache.get(5, 0, 1_100);
    cache.get(6, 0, 1_100);
    cache.updateVisibleRequests({
      centerX: snapCenter.x,
      centerY: snapCenter.y,
      viewWidth: 800,
      viewHeight: 600,
      nowMs: 2_000,
      marginChunks: 1,
      maxInFlight: 6,
    }, () => { /* sent */ });

    expect(cache.peek(2, 0)?.lastUsedAt).toBe(2_000);
    expect(cache.peek(5, 0)?.lastUsedAt).toBe(2_000);
    expect(cache.peek(6, 0)?.lastUsedAt).toBe(1_100);

    // Without an initialized predictor, bounds still fall back to the camera.
    const fallbackBounds = computeChunkBounds(resolveChunkRequestCenter(player, staleCamera, false), 800, 600, 1);
    expect(fallbackBounds).toEqual(computeChunkBounds(staleCamera, 800, 600, 1));
  });

  it('computes chunk bounds across seams and negative coordinates with configurable margin', () => {
    expect(computeChunkBounds({ x: CHUNK_SIZE_PX - 1, y: 100 }, 800, 600, 1)).toEqual({
      minChunkX: -1,
      minChunkY: -2,
      maxChunkX: 2,
      maxChunkY: 1,
    });
    expect(computeChunkBounds({ x: -1, y: -1 }, 800, 600, 1)).toEqual({
      minChunkX: -2,
      minChunkY: -2,
      maxChunkX: 1,
      maxChunkY: 1,
    });
    expect(computeChunkBounds({ x: -1, y: -1 }, 800, 600, 0)).toEqual({
      minChunkX: -1,
      minChunkY: -1,
      maxChunkX: 0,
      maxChunkY: 0,
    });
  });
});
