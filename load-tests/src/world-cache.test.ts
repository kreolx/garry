import assert from 'node:assert/strict';
import test from 'node:test';
import type { PartialMessage } from '@protobuf-ts/runtime';
import {
  ChunkDescriptor,
  InteriorDescriptor,
  SnowDelta,
  SnowTileState,
} from './generated/game.js';
import {
  CHUNK_SIZE_PX,
  CHUNK_SIZE_TILES,
  TILE_SIZE_PX,
  TopologyCache,
  type SnowTileRef,
} from './world-cache.js';

const DISTRICT = 'd_1_0';

function makeChunk(chunkX: number, chunkY: number, overrides: PartialMessage<ChunkDescriptor> = {}): ChunkDescriptor {
  return ChunkDescriptor.create({
    worldSeed: 20261218n,
    generatorVersion: 1,
    chunkX,
    chunkY,
    sizeTiles: CHUNK_SIZE_TILES,
    tileSizePx: TILE_SIZE_PX,
    ...overrides,
  });
}

function tileCenter(chunkX: number, chunkY: number, localX: number, localY: number): { x: number; y: number } {
  return {
    x: (chunkX * CHUNK_SIZE_TILES + localX) * TILE_SIZE_PX + TILE_SIZE_PX / 2,
    y: (chunkY * CHUNK_SIZE_TILES + localY) * TILE_SIZE_PX + TILE_SIZE_PX / 2,
  };
}

function findTile(topo: { snowEligible: SnowTileRef[] }, localX: number, localY: number): SnowTileRef | undefined {
  return topo.snowEligible.find((t) => t.localX === localX && t.localY === localY);
}

function clearDelta(chunkX: number, chunkY: number, localX: number, localY: number): SnowDelta {
  return SnowDelta.create({
    chunkX,
    chunkY,
    tile: { x: localX, y: localY },
    state: SnowTileState.CLEARED,
    clearedPermyriad: 10000,
  });
}

test('world constants match the current 128-tile / 32px / 4096px topology', () => {
  assert.equal(CHUNK_SIZE_TILES, 128);
  assert.equal(TILE_SIZE_PX, 32);
  assert.equal(CHUNK_SIZE_PX, 4096);
});

test('ingest covers tiles across the full 128x128 chunk beyond the old 64-tile boundary', () => {
  const cache = new TopologyCache();
  const chunk = makeChunk(1, -1);
  const topo = cache.ingest(DISTRICT, chunk, 512);

  const beyond64 = findTile(topo, 100, 100);
  assert.ok(beyond64, 'expected local tile (100,100) to be snow eligible');
  assert.deepEqual(beyond64, {
    chunkX: 1,
    chunkY: -1,
    localX: 100,
    localY: 100,
    ...tileCenter(1, -1, 100, 100),
  });
  assert.deepEqual({ x: beyond64.x, y: beyond64.y }, { x: 7312, y: -880 });

  assert.deepEqual(findTile(topo, 127, 0), {
    chunkX: 1,
    chunkY: -1,
    localX: 127,
    localY: 0,
    ...tileCenter(1, -1, 127, 0),
  });
  assert.deepEqual(findTile(topo, 0, 127), {
    chunkX: 1,
    chunkY: -1,
    localX: 0,
    localY: 127,
    ...tileCenter(1, -1, 0, 127),
  });

  assert.ok(topo.snowEligible.length > 0);
  assert.ok(topo.snowEligible.every((t) => t.localX >= 0 && t.localX < 128 && t.localY >= 0 && t.localY < 128));
  assert.equal(cache.uniqueChunksParsed, 1);

  const again = cache.ingest(DISTRICT, chunk, 512);
  assert.equal(again, topo);
  assert.equal(cache.uniqueChunksParsed, 1);
});

test('snow eligibility uses 128-tile road lanes and excludes buildings, approaches and colliders past tile 64', () => {
  const cache = new TopologyCache();
  // Chunk (2,0) starts at global tile (256,0); local tile (90,10) is global (346,10).
  const originTileX = 2 * CHUNK_SIZE_TILES;
  const roadLocal = 63; // center crossroad of a 128-tile chunk (62..65)
  const oldRoadLocal = 32; // was a road lane in 64-tile chunks, regular ground in 128-tile chunks

  const topo = cache.ingest(DISTRICT, makeChunk(2, 0, {
    buildings: [{
      buildingId: 'bld_346_10',
      displayName: 'Far House',
      doorIds: ['door_346_10'],
      footprint: {
        x: (originTileX + 90) * TILE_SIZE_PX,
        y: 10 * TILE_SIZE_PX,
        width: TILE_SIZE_PX,
        height: TILE_SIZE_PX,
      },
    }],
    doors: [{
      doorId: 'door_346_10',
      buildingId: 'bld_346_10',
      position: tileCenter(2, 0, 90, 11),
      approachTile: { x: originTileX + 90, y: 11 },
      targetInteriorId: 'int_346_10',
    }],
    collisions: [{
      colliderId: 'col_346_12',
      bounds: {
        x: (originTileX + 90) * TILE_SIZE_PX + 4,
        y: 12 * TILE_SIZE_PX + 4,
        width: 24,
        height: 24,
      },
    }],
  }), 768);

  assert.equal(findTile(topo, roadLocal, 10), undefined, '128-tile road lane must not be snow eligible');
  assert.equal(findTile(topo, 10, roadLocal), undefined, '128-tile road lane must not be snow eligible');
  assert.ok(findTile(topo, oldRoadLocal, 10), 'local tile 32 is regular ground in a 128-tile chunk');

  assert.equal(findTile(topo, 90, 10), undefined, 'building footprint excludes tile');
  assert.equal(findTile(topo, 90, 11), undefined, 'door approach tile excludes tile');
  assert.equal(findTile(topo, 90, 12), undefined, 'collision overlapping inset tile box excludes tile');
  assert.ok(findTile(topo, 91, 10), 'neighboring unblocked tile remains eligible');
});

test('snow deltas accept local coordinates up to 127 and reject out-of-range coordinates', () => {
  const cache = new TopologyCache();
  cache.applySnowDeltas(DISTRICT, 1, -1, [
    clearDelta(1, -1, 127, 127),
    clearDelta(1, -1, 128, 0),
    clearDelta(1, -1, 0, 128),
    clearDelta(1, -1, -1, 10),
    clearDelta(1, -1, 10, -1),
    SnowDelta.create({ state: SnowTileState.CLEARED }),
  ]);

  const at = (localX: number, localY: number): SnowTileRef => ({
    chunkX: 1,
    chunkY: -1,
    localX,
    localY,
    ...tileCenter(1, -1, localX, localY),
  });

  assert.equal(cache.isDeepSnow(DISTRICT, at(127, 127)), false);
  assert.equal(cache.isDeepSnow(DISTRICT, at(126, 127)), true);
  assert.equal(cache.isDeepSnow(DISTRICT, at(127, 126)), true);
  assert.equal(cache.isDeepSnow(DISTRICT, at(0, 0)), true, 'out-of-range 128,0 must not wrap onto 0,0');
  assert.equal(cache.isDeepSnow(DISTRICT, at(10, 0)), true, 'negative local x must be ignored');
  assert.equal(cache.isDeepSnow(DISTRICT, at(0, 10)), true, 'negative local y must be ignored');
});

test('snow state keys do not collide across 7-bit local axes or adjacent 128-tile chunks', () => {
  const cache = new TopologyCache();
  const ref = (chunkX: number, chunkY: number, localX: number, localY: number): SnowTileRef => ({
    chunkX,
    chunkY,
    localX,
    localY,
    ...tileCenter(chunkX, chunkY, localX, localY),
  });

  // (64,0) and (0,1) collided under 6-bit x packing; (0,64) in chunk 0 and (0,0) in chunk 1 collided under 12-bit chunkY shift.
  cache.applySnowDeltas(DISTRICT, 0, 0, [
    clearDelta(0, 0, 64, 0),
    clearDelta(0, 0, 0, 64),
  ]);
  assert.equal(cache.isDeepSnow(DISTRICT, ref(0, 0, 64, 0)), false);
  assert.equal(cache.isDeepSnow(DISTRICT, ref(0, 0, 0, 1)), true);
  assert.equal(cache.isDeepSnow(DISTRICT, ref(0, 0, 0, 64)), false);
  assert.equal(cache.isDeepSnow(DISTRICT, ref(0, 1, 0, 0)), true);

  // Negative chunk coordinates keep distinct states at max local coordinates.
  cache.applySnowDeltas(DISTRICT, -1, -1, [clearDelta(-1, -1, 127, 127)]);
  assert.equal(cache.isDeepSnow(DISTRICT, ref(-1, -1, 127, 127)), false);
  assert.equal(cache.isDeepSnow(DISTRICT, ref(-1, 0, 127, 127)), true);
  assert.equal(cache.isDeepSnow(DISTRICT, ref(0, -1, 127, 127)), true);
  assert.equal(cache.isDeepSnow(DISTRICT, ref(0, 0, 127, 127)), true);

  // Snapshot deltas stamped by the server route to their owning chunk, not the player's chunk argument.
  cache.applySnowDeltas(DISTRICT, 0, 0, [clearDelta(1, 0, 5, 5)]);
  assert.equal(cache.isDeepSnow(DISTRICT, ref(1, 0, 5, 5)), false);
  assert.equal(cache.isDeepSnow(DISTRICT, ref(0, 0, 5, 5)), true);

  // Expired clear deltas revert to deep snow at restoreAfterUnixMs.
  const melting = SnowDelta.create({
    chunkX: 1,
    chunkY: -1,
    tile: { x: 127, y: 0 },
    state: SnowTileState.CLEARED,
    restoreAfterUnixMs: 5000n,
  });
  cache.applySnowDeltas(DISTRICT, 1, -1, [melting]);
  assert.equal(cache.isDeepSnow(DISTRICT, ref(1, -1, 127, 0), 4999), false);
  assert.equal(cache.isDeepSnow(DISTRICT, ref(1, -1, 127, 0), 5000), true);
});

test('nearbySnowTiles searches 4096px chunk neighborhoods across positive and negative boundaries', () => {
  const cache = new TopologyCache();
  for (const cx of [-2, -1, 0, 1]) {
    cache.ingest(DISTRICT, makeChunk(cx, 0), 256);
  }

  const rightEdgeOfChunk0 = tileCenter(0, 0, 127, 70); // (4080, 2256), inside chunk 0 (0..4095)
  const leftEdgeOfChunk1 = tileCenter(1, 0, 0, 70); // (4112, 2256), inside chunk 1 (4096..8191)
  assert.deepEqual(rightEdgeOfChunk0, { x: 4080, y: 2256 });
  assert.deepEqual(leftEdgeOfChunk1, { x: 4112, y: 2256 });

  // Standing 16px inside chunk (1,0): the 32px-away tile in chunk (0,0) is in the 3x3 neighborhood.
  const nearPositive = cache.nearbySnowTiles(DISTRICT, leftEdgeOfChunk1.x, leftEdgeOfChunk1.y, 40);
  assert.ok(nearPositive.some((t) => t.chunkX === 0 && t.localX === 127 && t.localY === 70));
  assert.ok(nearPositive.some((t) => t.chunkX === 1 && t.localX === 0 && t.localY === 70));

  const leftEdgeOfChunkMinus1 = tileCenter(-1, 0, 0, 70); // (-4080, 2256), inside chunk -1 (-4096..-1)
  const rightEdgeOfChunkMinus2 = tileCenter(-2, 0, 127, 70); // (-4112, 2256), inside chunk -2 (-8192..-4097)
  assert.deepEqual(leftEdgeOfChunkMinus1, { x: -4080, y: 2256 });
  assert.deepEqual(rightEdgeOfChunkMinus2, { x: -4112, y: 2256 });

  // Standing 16px inside chunk (-2,0): the 32px-away tile in chunk (-1,0) must be found.
  const nearNegative = cache.nearbySnowTiles(DISTRICT, rightEdgeOfChunkMinus2.x, rightEdgeOfChunkMinus2.y, 40);
  assert.ok(nearNegative.some((t) => t.chunkX === -2 && t.localX === 127 && t.localY === 70));
  assert.ok(nearNegative.some((t) => t.chunkX === -1 && t.localX === 0 && t.localY === 70));

  // Radius filtering, cleared-snow filtering and limit are preserved.
  const tight = cache.nearbySnowTiles(DISTRICT, leftEdgeOfChunk1.x, leftEdgeOfChunk1.y, 20);
  assert.deepEqual(tight.map((t) => `${t.chunkX}:${t.localX},${t.localY}`), ['1:0,70']);

  cache.applySnowDeltas(DISTRICT, 0, 0, [clearDelta(0, 0, 127, 70)]);
  const afterClear = cache.nearbySnowTiles(DISTRICT, leftEdgeOfChunk1.x, leftEdgeOfChunk1.y, 40);
  assert.ok(!afterClear.some((t) => t.chunkX === 0 && t.localX === 127 && t.localY === 70));

  const limited = cache.nearbySnowTiles(DISTRICT, 0, 2256, 5000, 3);
  assert.equal(limited.length, 3);
});

test('collidersNear uses 4096px chunk neighborhoods while collidersAt keeps 256px buckets', () => {
  const cache = new TopologyCache();
  const collider = (colliderId: string, x: number) => ({
    colliderId,
    bounds: { x, y: 2240, width: 16, height: 32 },
  });
  cache.ingest(DISTRICT, makeChunk(0, 0, { collisions: [collider('c0', 4080)] }), 256);
  cache.ingest(DISTRICT, makeChunk(1, 0, { collisions: [collider('c1', 4112)] }), 256);
  cache.ingest(DISTRICT, makeChunk(3, 0, { collisions: [collider('c3', 12320)] }), 256);
  cache.ingest(DISTRICT, makeChunk(-1, 0, { collisions: [collider('cn1', -4080)] }), 256);
  cache.ingest(DISTRICT, makeChunk(-2, 0, { collisions: [collider('cn2', -4128)] }), 256);
  cache.ingest(DISTRICT, makeChunk(-4, 0, { collisions: [collider('cn4', -12336)] }), 256);

  const ids = (list: { colliderId: string }[]): string[] => list.map((c) => c.colliderId).sort();

  assert.deepEqual(ids(cache.collidersNear(DISTRICT, 4112, 2256)), ['c0', 'c1']);
  assert.deepEqual(ids(cache.collidersNear(DISTRICT, -4112, 2256)), ['cn1', 'cn2']);
  assert.deepEqual(ids(cache.collidersAt(DISTRICT, 4080, 2256, 8)), ['c0']);
  assert.deepEqual(ids(cache.collidersAt(DISTRICT, -4112, 2256, 8)), ['cn2']);
  // Multi-bucket queries keep returning raw bucket entries without cross-bucket deduplication.
  assert.ok(ids(cache.collidersAt(DISTRICT, 4088, 2256, 32)).includes('c0'));
});

test('resolveInteriorOwnerChunk maps current-scheme interior ids and returnPoint descriptors', () => {
  const emptyCache = new TopologyCache();
  assert.deepEqual(emptyCache.resolveInteriorOwnerChunk(DISTRICT, 'int_140_12'), { chunkX: 1, chunkY: 0 });
  assert.deepEqual(emptyCache.resolveInteriorOwnerChunk(DISTRICT, 'int_255_127'), { chunkX: 1, chunkY: 0 });
  assert.deepEqual(emptyCache.resolveInteriorOwnerChunk(DISTRICT, 'int_-3_130'), { chunkX: -1, chunkY: 1 });
  assert.deepEqual(emptyCache.resolveInteriorOwnerChunk(DISTRICT, 'int_-128_-128'), { chunkX: -1, chunkY: -1 });
  assert.deepEqual(emptyCache.resolveInteriorOwnerChunk(DISTRICT, 'int_-115_-129'), { chunkX: -1, chunkY: -2 });
  assert.equal(emptyCache.resolveInteriorOwnerChunk(DISTRICT, 'unknown'), null);
  assert.equal(emptyCache.resolveInteriorOwnerChunk(DISTRICT, 'int_12_abc'), null);

  const cache = new TopologyCache();
  const interior = InteriorDescriptor.create({
    interiorId: 'int_140_12',
    buildingId: 'bld_140_12',
    widthTiles: 8,
    heightTiles: 6,
    spawnPoint: { x: 128, y: 96 },
    returnPoint: tileCenter(1, 0, 12, 12), // global tile (140, 12) -> chunk (1, 0)
  });
  cache.ingest(DISTRICT, makeChunk(1, 0, {
    buildings: [{
      buildingId: 'bld_140_12',
      displayName: 'Far House',
      doorIds: ['door_140_12'],
      footprint: { x: 140 * TILE_SIZE_PX, y: 6 * TILE_SIZE_PX, width: 256, height: 192 },
    }],
    interiors: [interior],
  }), 512);

  assert.deepEqual(cache.resolveInteriorOwnerChunk(DISTRICT, 'int_140_12'), { chunkX: 1, chunkY: 0 });
  assert.equal(cache.findInterior(DISTRICT, 'int_140_12')?.buildingId, 'bld_140_12');

  // A loaded returnPoint chunk that does not own the building/interior still returns null.
  const mismatched = new TopologyCache();
  mismatched.ingest(DISTRICT, makeChunk(1, 0, { interiors: [interior] }), 256);
  assert.equal(mismatched.resolveInteriorOwnerChunk(DISTRICT, 'int_140_12'), null);
});
