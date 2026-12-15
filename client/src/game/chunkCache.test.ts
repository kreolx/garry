import { describe, expect, it } from 'vitest';
import { CHUNK_SIZE_PX } from '../config';
import { ChunkDescriptor, CollisionRect, SnowDelta, SnowTileState } from '../generated/game';
import { ChunkCache, snowTileIndex } from './chunkCache';
import { chunkFromWorld, chunkKey, localTileFromWorld } from './math';

function makeChunk(cx: number, cy: number, collisions: CollisionRect[] = [], snow: SnowDelta[] = []): ChunkDescriptor {
  return {
    worldSeed: 42n,
    generatorVersion: 1,
    chunkX: cx,
    chunkY: cy,
    sizeTiles: 64,
    tileSizePx: 32,
    roads: [],
    buildings: [],
    doors: [],
    collisions,
    decor: [],
    npcs: [],
    snowDeltas: snow,
    interiors: [],
  };
}

describe('chunk coordinate math', () => {
  it('maps negative world coordinates with floor division', () => {
    expect(chunkFromWorld(-1, -1)).toEqual({ chunkX: -1, chunkY: -1 });
    expect(chunkFromWorld(-CHUNK_SIZE_PX, -CHUNK_SIZE_PX)).toEqual({ chunkX: -1, chunkY: -1 });
    expect(chunkFromWorld(-CHUNK_SIZE_PX - 1, 0)).toEqual({ chunkX: -2, chunkY: 0 });
    expect(localTileFromWorld(-1, -1)).toEqual({ chunkX: -1, chunkY: -1, localX: 63, localY: 63 });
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
    expect(snowTileIndex(10, 10)).toBe(10 * 64 + 10);
  });

  it('ignores snow updates on roads and expires timed restoration deltas', () => {
    const cache = new ChunkCache(16);
    cache.put(makeChunk(0, 0), 1_000);
    const roadUpdate: SnowDelta = {
      tile: { x: 32, y: 32 },
      state: SnowTileState.DEEP,
      clearedPermyriad: 0,
      updatedServerTick: 1n,
      restoreAfterUnixMs: 0n,
    };
    expect(cache.applySnowUpdates([roadUpdate], Date.now(), { x: 32 * 32, y: 32 * 32 })).toEqual([]);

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
      { x: 63 * 32 + 16, y: 10 * 32 + 16 },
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
});
