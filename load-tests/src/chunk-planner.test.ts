import assert from 'node:assert/strict';
import test from 'node:test';
import { planChunkRequests, type ChunkCoord } from './chunk-planner.js';
import { ChunkDescriptor, InteriorDescriptor } from './generated/game.js';
import { CHUNK_SIZE_PX, CHUNK_SIZE_TILES, TILE_SIZE_PX } from './protocol.js';
import { TopologyCache } from './world-cache.js';

function key(c: ChunkCoord): string {
  return `${c.chunkX},${c.chunkY}`;
}

const NO_OWNER = (): ChunkCoord | null => null;

test('outdoor: requests 3x3 around street server position and skips loaded/in-flight chunks', () => {
  const loaded = new Set(['4,0', '3,0']);
  const inFlight = new Set(['5,0']);
  const plan = planChunkRequests({
    districtId: 'd_1_0',
    interiorId: '',
    // Chunk (4,0) on the horizontal road (local road center y = 63 in a 128-tile chunk).
    serverX: 4 * CHUNK_SIZE_PX + 848,
    serverY: 63 * TILE_SIZE_PX + 16,
    hasServerPosition: true,
    isLoaded: (cx, cy) => loaded.has(`${cx},${cy}`),
    isInFlight: (cx, cy) => inFlight.has(`${cx},${cy}`),
    interiorVisitKey: '',
    satisfiedInteriorVisitKey: '',
    resolveInteriorOwner: NO_OWNER,
  });
  assert.equal(plan.requests.length, 6);
  assert.ok(plan.requests.every((c) => Math.abs(c.chunkX - 4) <= 1 && Math.abs(c.chunkY) <= 1));
  assert.ok(!plan.requests.some((c) => c.chunkX === 0 && c.chunkY === 0));
});

test('outdoor: waits for first server position', () => {
  const plan = planChunkRequests({
    districtId: 'd_1_0',
    interiorId: '',
    serverX: 0,
    serverY: 0,
    hasServerPosition: false,
    isLoaded: () => false,
    isInFlight: () => false,
    interiorVisitKey: '',
    satisfiedInteriorVisitKey: '',
    resolveInteriorOwner: NO_OWNER,
  });
  assert.deepEqual(plan.requests, []);
});

test('interior: uses already-loaded owning building chunk and sends zero requests', () => {
  const loaded = new Set(['4,0']);
  const plan = planChunkRequests({
    districtId: 'd_1_0',
    interiorId: 'int_515_3',
    serverX: 272,
    serverY: 208,
    hasServerPosition: true,
    isLoaded: (cx, cy) => loaded.has(`${cx},${cy}`),
    isInFlight: () => false,
    interiorVisitKey: 'int_515_3#1',
    satisfiedInteriorVisitKey: '',
    resolveInteriorOwner: () => ({ chunkX: 4, chunkY: 0 }),
  });
  assert.deepEqual(plan.requests, []);
  assert.equal(plan.satisfiedInteriorVisitKey, 'int_515_3#1');
});

test('interior: requests only the owning chunk once when not loaded, never 3x3 neighbors', () => {
  const input = {
    districtId: 'd_1_0',
    interiorId: 'int_515_3',
    serverX: 272,
    serverY: 208,
    hasServerPosition: true,
    isLoaded: () => false,
    isInFlight: () => false,
    interiorVisitKey: 'int_515_3#1',
    satisfiedInteriorVisitKey: '',
    resolveInteriorOwner: () => ({ chunkX: 4, chunkY: 0 }),
  };
  const first = planChunkRequests(input);
  assert.deepEqual(first.requests, [{ chunkX: 4, chunkY: 0 }]);

  const second = planChunkRequests({ ...input, satisfiedInteriorVisitKey: first.satisfiedInteriorVisitKey });
  assert.deepEqual(second.requests, []);
});

test('interior: falls back to alias (0,0) at most once per visit when owner is unknown', () => {
  const input = {
    districtId: 'd_2_1',
    interiorId: 'int_1176_556',
    serverX: 150,
    serverY: 190,
    hasServerPosition: true,
    isLoaded: () => false,
    isInFlight: () => false,
    interiorVisitKey: 'int_1176_556#7',
    satisfiedInteriorVisitKey: '',
    resolveInteriorOwner: NO_OWNER,
  };
  const first = planChunkRequests(input);
  assert.deepEqual(first.requests, [{ chunkX: 0, chunkY: 0 }]);
  const second = planChunkRequests({ ...input, satisfiedInteriorVisitKey: first.satisfiedInteriorVisitKey });
  assert.deepEqual(second.requests, []);
});

test('interior: re-entering another building starts a new visit; exiting resumes outdoor 3x3 on street position', () => {
  const loaded = new Set(['4,0', '4,1']);
  const secondVisit = planChunkRequests({
    districtId: 'd_1_0',
    interiorId: 'int_643_35',
    serverX: 240,
    serverY: 210,
    hasServerPosition: true,
    isLoaded: (cx, cy) => loaded.has(`${cx},${cy}`),
    isInFlight: () => false,
    interiorVisitKey: 'int_643_35#2',
    satisfiedInteriorVisitKey: '',
    resolveInteriorOwner: () => ({ chunkX: 5, chunkY: 0 }),
  });
  assert.deepEqual(secondVisit.requests, [{ chunkX: 5, chunkY: 0 }]);

  const exited = planChunkRequests({
    districtId: 'd_1_0',
    interiorId: '',
    serverX: 4 * CHUNK_SIZE_PX + 848,
    serverY: 63 * TILE_SIZE_PX + 16,
    hasServerPosition: true,
    isLoaded: (cx, cy) => loaded.has(`${cx},${cy}`),
    isInFlight: () => false,
    interiorVisitKey: 'int_643_35#2',
    satisfiedInteriorVisitKey: '',
    resolveInteriorOwner: NO_OWNER,
  });
  assert.equal(exited.satisfiedInteriorVisitKey, '');
  assert.equal(exited.requests.length, 7);
  assert.ok(exited.requests.every((c) => Math.abs(c.chunkX - 4) <= 1 && Math.abs(c.chunkY) <= 1));
});

test('TopologyCache.resolveInteriorOwnerChunk maps returnPoint/building descriptor and anchored id fallback', () => {
  const cache = new TopologyCache();
  // Anchor tile (515,3) = chunk (4,0) local (3,3) with 128-tile chunks.
  const interior = InteriorDescriptor.create({
    interiorId: 'int_515_3',
    buildingId: 'bld_515_3',
    widthTiles: 12,
    heightTiles: 8,
    spawnPoint: { x: 176, y: 208 },
    returnPoint: { x: 515 * TILE_SIZE_PX + 16, y: 4 * TILE_SIZE_PX + 16 },
  });
  cache.ingest('d_1_0', ChunkDescriptor.create({
    worldSeed: 20261214n,
    generatorVersion: 1,
    chunkX: 4,
    chunkY: 0,
    sizeTiles: CHUNK_SIZE_TILES,
    tileSizePx: TILE_SIZE_PX,
    buildings: [{
      buildingId: 'bld_515_3',
      displayName: 'Test House',
      doorIds: ['door_515_3'],
      footprint: { x: 515 * TILE_SIZE_PX, y: 0, width: 256, height: 160 },
    }],
    doors: [{
      doorId: 'door_515_3',
      buildingId: 'bld_515_3',
      position: { x: 515 * TILE_SIZE_PX + 16, y: 128 },
      approachTile: { x: 515, y: 4 },
      targetInteriorId: 'int_515_3',
    }],
    interiors: [interior],
  }), 1024);

  assert.deepEqual(cache.resolveInteriorOwnerChunk('d_1_0', 'int_515_3'), { chunkX: 4, chunkY: 0 });

  const emptyCache = new TopologyCache();
  assert.deepEqual(emptyCache.resolveInteriorOwnerChunk('d_1_0', 'int_515_3'), { chunkX: 4, chunkY: 0 });
  assert.deepEqual(emptyCache.resolveInteriorOwnerChunk('d_1_0', 'int_-3_130'), { chunkX: -1, chunkY: 1 });
  assert.equal(emptyCache.resolveInteriorOwnerChunk('d_1_0', 'unknown'), null);
});
