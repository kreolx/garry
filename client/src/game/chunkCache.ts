import { CHUNK_SIZE_PX, CHUNK_SIZE_TILES, MAX_CHUNK_CACHE_ENTRIES, TILE_SIZE_PX } from '../config';
import { isPlayableChunk } from './worldTopology';
import { ChunkDescriptor, CollisionRect, SnowDelta } from '../generated/game';
import {
  chunkFromWorld,
  chunkKey,
  isSnowEligibleTile,
  parseChunkKey,
  rectOrZero,
  resolveSnowDelta,
  tileOrZero,
  type Vec2Like,
} from './math';

const SPATIAL_BUCKET_PX = 256;
const PENDING_RETRY_MS = 8_000;
export const CAMERA_SNAP_DISTANCE_PX = 768;

export interface CachedChunk {
  key: string;
  descriptor: ChunkDescriptor;
  snowByTile: Map<number, SnowDelta>;
  spatialBuckets: Map<number, CollisionRect[]>;
  allColliders: CollisionRect[];
  lastUsedAt: number;
  version: number;
}

export interface VisibleChunkRequest {
  centerX: number;
  centerY: number;
  viewWidth: number;
  viewHeight: number;
  nowMs: number;
  marginChunks?: number;
  maxInFlight?: number;
  worldMapOnly?: boolean;
}

export interface ChunkCacheStats {
  cached: number;
  pending: number;
  hits: number;
  misses: number;
  evictions: number;
}

export interface SnowTileRef {
  localX: number;
  localY: number;
}

export interface SnowChunkChange {
  key: string;
  chunkX: number;
  chunkY: number;
  tiles: SnowTileRef[];
}

export interface SnowUpdateResult {
  chunkKeys: string[];
  changes: SnowChunkChange[];
}

function bucketCoord(value: number): number {
  return Math.floor(value / SPATIAL_BUCKET_PX);
}

function bucketKey(bx: number, by: number): number {
  return (bx & 0xffff) | ((by & 0xffff) << 16);
}

function tileIndex(localX: number, localY: number): number {
  return localY * CHUNK_SIZE_TILES + localX;
}

export function snowTileIndex(localX: number, localY: number): number {
  return tileIndex(localX, localY);
}

export class ChunkCache {
  private readonly entries = new Map<string, CachedChunk>();
  private readonly pending = new Map<string, { requestedAt: number }>();
  private readonly desiredKeys = new Set<string>();
  private readonly maxEntries: number;
  private readonly scratchSeenColliders = new Set<CollisionRect>();
  private hits = 0;
  private misses = 0;
  private evictions = 0;

  constructor(maxEntries = MAX_CHUNK_CACHE_ENTRIES) {
    this.maxEntries = Math.max(4, maxEntries);
  }

  get size(): number {
    return this.entries.size;
  }

  get pendingCount(): number {
    return this.pending.size;
  }

  stats(): ChunkCacheStats {
    return {
      cached: this.entries.size,
      pending: this.pending.size,
      hits: this.hits,
      misses: this.misses,
      evictions: this.evictions,
    };
  }

  has(chunkX: number, chunkY: number): boolean {
    return this.entries.has(chunkKey(chunkX, chunkY));
  }

  keys(): string[] {
    return Array.from(this.entries.keys());
  }

  get(chunkX: number, chunkY: number, nowMs = performance.now()): CachedChunk | undefined {
    const key = chunkKey(chunkX, chunkY);
    const entry = this.entries.get(key);
    if (!entry) {
      this.misses += 1;
      return undefined;
    }
    this.hits += 1;
    entry.lastUsedAt = nowMs;
    return entry;
  }

  peek(chunkX: number, chunkY: number): CachedChunk | undefined {
    return this.entries.get(chunkKey(chunkX, chunkY));
  }

  put(descriptor: ChunkDescriptor, nowMs = performance.now(), serverNowMs = Date.now()): CachedChunk {
    const key = chunkKey(descriptor.chunkX, descriptor.chunkY);
    this.pending.delete(key);
    const existing = this.entries.get(key);
    if (existing && existing.descriptor.generatorVersion === descriptor.generatorVersion
      && existing.descriptor.worldSeed === descriptor.worldSeed
      && existing.version > 0) {
      existing.descriptor = mergeChunkDescriptor(existing.descriptor, descriptor);
      existing.lastUsedAt = nowMs;
      this.reindexSnow(existing, serverNowMs);
      this.touch(key, existing);
      return existing;
    }

    const entry = buildCachedChunk(descriptor, nowMs, serverNowMs);
    this.entries.set(key, entry);
    this.touch(key, entry);
    this.evictIfNeeded();
    return entry;
  }

  remove(chunkX: number, chunkY: number): boolean {
    this.pending.delete(chunkKey(chunkX, chunkY));
    return this.entries.delete(chunkKey(chunkX, chunkY));
  }

  clear(): void {
    this.entries.clear();
    this.pending.clear();
    this.desiredKeys.clear();
  }

  applySnowUpdates(
    updates: readonly SnowDelta[],
    nowUnixMs: number,
    localPlayerWorld?: { x: number; y: number },
  ): string[] {
    return this.applySnowUpdatesDetailed(updates, nowUnixMs, localPlayerWorld).chunkKeys;
  }

  applySnowUpdatesDetailed(
    updates: readonly SnowDelta[],
    nowUnixMs: number,
    localPlayerWorld?: { x: number; y: number },
  ): SnowUpdateResult {
    if (updates.length === 0) {
      return { chunkKeys: [], changes: [] };
    }
    const changesByKey = new Map<string, { change: SnowChunkChange; seenTiles: Set<number> }>();
    const recordChange = (
      key: string,
      chunkX: number,
      chunkY: number,
      localX: number,
      localY: number,
    ): void => {
      let tracked = changesByKey.get(key);
      if (!tracked) {
        tracked = {
          change: { key, chunkX, chunkY, tiles: [] },
          seenTiles: new Set<number>(),
        };
        changesByKey.set(key, tracked);
      }
      const idx = tileIndex(localX, localY);
      if (tracked.seenTiles.has(idx)) return;
      tracked.seenTiles.add(idx);
      tracked.change.tiles.push({ localX, localY });
    };
    const playerTileX = localPlayerWorld ? Math.floor(localPlayerWorld.x / TILE_SIZE_PX) : 0;
    const playerTileY = localPlayerWorld ? Math.floor(localPlayerWorld.y / TILE_SIZE_PX) : 0;
    const playerChunkX = Math.floor(playerTileX / CHUNK_SIZE_TILES);
    const playerChunkY = Math.floor(playerTileY / CHUNK_SIZE_TILES);

    for (let i = 0; i < updates.length; i += 1) {
      const update = updates[i];
      const tile = tileOrZero(update.tile);
      let targetChunkX: number;
      let targetChunkY: number;
      let lx: number;
      let ly: number;

      if (update.chunkX !== undefined || update.chunkY !== undefined) {
        targetChunkX = update.chunkX ?? 0;
        targetChunkY = update.chunkY ?? 0;
        lx = tile.x;
        ly = tile.y;
      } else if (tile.x < 0 || tile.x >= CHUNK_SIZE_TILES || tile.y < 0 || tile.y >= CHUNK_SIZE_TILES) {
        targetChunkX = Math.floor(tile.x / CHUNK_SIZE_TILES);
        targetChunkY = Math.floor(tile.y / CHUNK_SIZE_TILES);
        lx = tile.x - targetChunkX * CHUNK_SIZE_TILES;
        ly = tile.y - targetChunkY * CHUNK_SIZE_TILES;
      } else if (localPlayerWorld) {
        const offsetX = nearestChunkOffset(tile.x, playerChunkX, playerTileX);
        const offsetY = nearestChunkOffset(tile.y, playerChunkY, playerTileY);
        targetChunkX = playerChunkX + offsetX;
        targetChunkY = playerChunkY + offsetY;
        lx = tile.x;
        ly = tile.y;
      } else {
        continue;
      }

      const key = chunkKey(targetChunkX, targetChunkY);
      const entry = this.entries.get(key);
      if (!entry || !isSnowEligibleTile(entry.descriptor, lx, ly)) {
        continue;
      }

      const idx = tileIndex(lx, ly);
      if (update.restoreAfterUnixMs > 0n && BigInt(Math.floor(nowUnixMs)) >= update.restoreAfterUnixMs) {
        if (entry.snowByTile.delete(idx)) {
          recordChange(key, targetChunkX, targetChunkY, lx, ly);
          entry.version += 1;
        }
        continue;
      }
      const previous = entry.snowByTile.get(idx);
      if (!previous || previous.state !== update.state
        || previous.clearedPermyriad !== update.clearedPermyriad
        || previous.updatedServerTick !== update.updatedServerTick
        || previous.restoreAfterUnixMs !== update.restoreAfterUnixMs) {
        entry.snowByTile.set(idx, update);
        recordChange(key, targetChunkX, targetChunkY, lx, ly);
        entry.version += 1;
      }
    }
    const changes = Array.from(changesByKey.values(), (tracked) => tracked.change);
    return {
      chunkKeys: changes.map((change) => change.key),
      changes,
    };
  }

  getCollidersNear(worldX: number, worldY: number, radius: number, out: CollisionRect[] = [], interiorId = ''): CollisionRect[] {
    out.length = 0;
    if (interiorId) {
      return out;
    }
    const minBx = bucketCoord(worldX - radius);
    const maxBx = bucketCoord(worldX + radius);
    const minBy = bucketCoord(worldY - radius);
    const maxBy = bucketCoord(worldY + radius);
    // A collider spanning several buckets is indexed in each of them.
    const seen = this.scratchSeenColliders;
    seen.clear();

    for (let by = minBy; by <= maxBy; by += 1) {
      for (let bx = minBx; bx <= maxBx; bx += 1) {
        const chunkX = Math.floor((bx * SPATIAL_BUCKET_PX) / CHUNK_SIZE_PX);
        const chunkY = Math.floor((by * SPATIAL_BUCKET_PX) / CHUNK_SIZE_PX);
        const entry = this.entries.get(chunkKey(chunkX, chunkY));
        if (!entry) continue;
        const bucket = entry.spatialBuckets.get(bucketKey(bx, by));
        if (!bucket) continue;
        for (let i = 0; i < bucket.length; i += 1) {
          const collider = bucket[i];
          if (seen.has(collider)) continue;
          seen.add(collider);
          out.push(collider);
        }
      }
    }
    return out;
  }

  getSnowDelta(chunkX: number, chunkY: number, localX: number, localY: number, nowUnixMs: number): SnowDelta | undefined {
    const entry = this.entries.get(chunkKey(chunkX, chunkY));
    if (!entry) return undefined;
    const direct = entry.snowByTile.get(tileIndex(localX, localY));
    if (direct) {
      if (direct.restoreAfterUnixMs > 0n && BigInt(Math.floor(nowUnixMs)) >= direct.restoreAfterUnixMs) {
        return undefined;
      }
      return direct;
    }
    return resolveSnowDelta(entry.descriptor.snowDeltas, localX, localY, nowUnixMs, chunkX, chunkY);
  }

  updateVisibleRequests(request: VisibleChunkRequest, sendRequest: (chunkX: number, chunkY: number) => boolean | void): void {
    const bounds = computeChunkBounds(
      { x: request.centerX, y: request.centerY },
      request.viewWidth,
      request.viewHeight,
      request.marginChunks ?? 1,
    );
    const center = chunkFromWorld(request.centerX, request.centerY);

    this.desiredKeys.clear();
    const missing: Array<{ cx: number; cy: number; distSq: number }> = [];
    for (let cy = bounds.minChunkY; cy <= bounds.maxChunkY; cy += 1) {
      for (let cx = bounds.minChunkX; cx <= bounds.maxChunkX; cx += 1) {
        if (request.worldMapOnly && !isPlayableChunk(cx, cy)) continue;
        const key = chunkKey(cx, cy);
        this.desiredKeys.add(key);
        if (this.entries.has(key)) {
          const entry = this.entries.get(key)!;
          entry.lastUsedAt = request.nowMs;
          continue;
        }
        const pendingEntry = this.pending.get(key);
        if (pendingEntry && request.nowMs - pendingEntry.requestedAt < PENDING_RETRY_MS) {
          continue;
        }
        const dx = cx - center.chunkX;
        const dy = cy - center.chunkY;
        missing.push({ cx, cy, distSq: dx * dx + dy * dy });
      }
    }

    missing.sort((a, b) => a.distSq - b.distSq);
    const maxInFlight = request.maxInFlight ?? 6;
    let inFlight = 0;
    for (const key of this.pending.keys()) {
      if (this.desiredKeys.has(key)) inFlight += 1;
    }

    for (let i = 0; i < missing.length && inFlight < maxInFlight; i += 1) {
      const { cx, cy } = missing[i];
      const key = chunkKey(cx, cy);
      this.pending.set(key, { requestedAt: request.nowMs });
      const sent = sendRequest(cx, cy);
      if (sent === false) {
        this.pending.delete(key);
        continue;
      }
      inFlight += 1;
    }

    this.evictIfNeeded();
  }

  private touch(key: string, entry: CachedChunk): void {
    this.entries.delete(key);
    this.entries.set(key, entry);
  }

  private evictIfNeeded(): void {
    if (this.entries.size <= this.maxEntries) {
      return;
    }
    for (const [key] of this.entries) {
      if (this.entries.size <= this.maxEntries) break;
      if (this.desiredKeys.has(key)) continue;
      this.entries.delete(key);
      this.evictions += 1;
    }
    if (this.entries.size > this.maxEntries) {
      const byAge = Array.from(this.entries.values()).sort((a, b) => a.lastUsedAt - b.lastUsedAt);
      for (let i = 0; i < byAge.length && this.entries.size > this.maxEntries; i += 1) {
        if (this.desiredKeys.has(byAge[i].key)) continue;
        this.entries.delete(byAge[i].key);
        this.evictions += 1;
      }
    }
  }

  private reindexSnow(entry: CachedChunk, serverNowMs = Date.now()): void {
    entry.snowByTile.clear();
    const deltas = entry.descriptor.snowDeltas;
    for (let i = 0; i < deltas.length; i += 1) {
      const delta = deltas[i];
      if (!belongsToChunk(delta, entry.descriptor.chunkX, entry.descriptor.chunkY)) continue;
      const tile = tileOrZero(delta.tile);
      if (!isSnowEligibleTile(entry.descriptor, tile.x, tile.y)) continue;
      if (delta.restoreAfterUnixMs > 0n && BigInt(Math.floor(serverNowMs)) >= delta.restoreAfterUnixMs) continue;
      entry.snowByTile.set(tileIndex(tile.x, tile.y), delta);
    }
  }
}

function buildCachedChunk(descriptor: ChunkDescriptor, nowMs: number, serverNowMs = Date.now()): CachedChunk {
  const entry: CachedChunk = {
    key: chunkKey(descriptor.chunkX, descriptor.chunkY),
    descriptor,
    snowByTile: new Map(),
    spatialBuckets: new Map(),
    allColliders: descriptor.collisions.slice(),
    lastUsedAt: nowMs,
    version: 1,
  };

  for (let i = 0; i < descriptor.snowDeltas.length; i += 1) {
    const delta = descriptor.snowDeltas[i];
    if (!belongsToChunk(delta, descriptor.chunkX, descriptor.chunkY)) continue;
    const tile = tileOrZero(delta.tile);
    if (!isSnowEligibleTile(descriptor, tile.x, tile.y)) continue;
    if (delta.restoreAfterUnixMs > 0n && BigInt(Math.floor(serverNowMs)) >= delta.restoreAfterUnixMs) continue;
    entry.snowByTile.set(tileIndex(tile.x, tile.y), delta);
  }

  for (let i = 0; i < descriptor.collisions.length; i += 1) {
    const collider = descriptor.collisions[i];
    const b = rectOrZero(collider.bounds);
    if (b.width <= 0 || b.height <= 0) continue;
    const minBx = bucketCoord(b.x);
    const maxBx = bucketCoord(b.x + b.width);
    const minBy = bucketCoord(b.y);
    const maxBy = bucketCoord(b.y + b.height);
    for (let by = minBy; by <= maxBy; by += 1) {
      for (let bx = minBx; bx <= maxBx; bx += 1) {
        const bk = bucketKey(bx, by);
        let list = entry.spatialBuckets.get(bk);
        if (!list) {
          list = [];
          entry.spatialBuckets.set(bk, list);
        }
        list.push(collider);
      }
    }
  }

  return entry;
}

function mergeChunkDescriptor(current: ChunkDescriptor, incoming: ChunkDescriptor): ChunkDescriptor {
  const hasSnow = incoming.snowDeltas.length > 0;
  const hasInteriors = incoming.interiors.length > 0;
  if (!hasSnow && !hasInteriors) {
    return current;
  }

  const merged: ChunkDescriptor = { ...current };
  if (hasInteriors) {
    const interiors = current.interiors.slice();
    for (const interior of incoming.interiors) {
      const idx = interiors.findIndex((existing) => existing.interiorId === interior.interiorId);
      if (idx >= 0) interiors[idx] = interior;
      else interiors.push(interior);
    }
    merged.interiors = interiors;
  }

  if (hasSnow) {
    const snowDeltas = current.snowDeltas.slice();
    for (const delta of incoming.snowDeltas) {
      if (!belongsToChunk(delta, incoming.chunkX, incoming.chunkY)) continue;
      const tile = tileOrZero(delta.tile);
      const idx = snowDeltas.findIndex((d) => {
        const dt = tileOrZero(d.tile);
        return dt.x === tile.x && dt.y === tile.y;
      });
      if (idx >= 0) snowDeltas[idx] = delta;
      else snowDeltas.push(delta);
    }
    merged.snowDeltas = snowDeltas;
  }

  return merged;
}

function belongsToChunk(delta: SnowDelta, chunkX: number, chunkY: number): boolean {
  return (delta.chunkX === undefined || delta.chunkX === chunkX)
    && (delta.chunkY === undefined || delta.chunkY === chunkY);
}

function nearestChunkOffset(localTile: number, centerChunk: number, playerTile: number): number {
  let bestOffset = 0;
  let bestDistance = Number.POSITIVE_INFINITY;
  for (let offset = -1; offset <= 1; offset += 1) {
    const globalCandidate = (centerChunk + offset) * CHUNK_SIZE_TILES + localTile;
    const distance = Math.abs(globalCandidate - playerTile);
    if (distance < bestDistance) {
      bestDistance = distance;
      bestOffset = offset;
    }
  }
  return bestOffset;
}

export interface ChunkBounds {
  minChunkX: number;
  minChunkY: number;
  maxChunkX: number;
  maxChunkY: number;
}

export function computeChunkBounds(
  center: Vec2Like,
  viewWidth: number,
  viewHeight: number,
  marginChunks = 1,
): ChunkBounds {
  const halfW = viewWidth / 2;
  const halfH = viewHeight / 2;
  const topLeft = chunkFromWorld(center.x - halfW, center.y - halfH);
  const bottomRight = chunkFromWorld(center.x + halfW, center.y + halfH);
  return {
    minChunkX: topLeft.chunkX - marginChunks,
    minChunkY: topLeft.chunkY - marginChunks,
    maxChunkX: bottomRight.chunkX + marginChunks,
    maxChunkY: bottomRight.chunkY + marginChunks,
  };
}

export function resolveChunkRequestCenter(
  playerPosition: Vec2Like | null | undefined,
  cameraCenter: Vec2Like,
  predictorInitialized: boolean,
): Vec2Like {
  if (predictorInitialized && playerPosition
    && Number.isFinite(playerPosition.x) && Number.isFinite(playerPosition.y)) {
    return { x: playerPosition.x, y: playerPosition.y };
  }
  return { x: cameraCenter.x, y: cameraCenter.y };
}

export function shouldSnapCamera(
  cameraCenter: Vec2Like,
  target: Vec2Like,
  thresholdPx = CAMERA_SNAP_DISTANCE_PX,
): boolean {
  if (!Number.isFinite(cameraCenter.x) || !Number.isFinite(cameraCenter.y)
    || !Number.isFinite(target.x) || !Number.isFinite(target.y)) {
    return false;
  }
  const dx = target.x - cameraCenter.x;
  const dy = target.y - cameraCenter.y;
  return dx * dx + dy * dy > thresholdPx * thresholdPx;
}

export function chunkCenterWorld(chunkX: number, chunkY: number): { x: number; y: number } {
  return {
    x: chunkX * CHUNK_SIZE_PX + CHUNK_SIZE_PX / 2,
    y: chunkY * CHUNK_SIZE_PX + CHUNK_SIZE_PX / 2,
  };
}

export function worldToChunkAndLocal(worldX: number, worldY: number): { chunkX: number; chunkY: number; localX: number; localY: number } {
  const tileX = Math.floor(worldX / TILE_SIZE_PX);
  const tileY = Math.floor(worldY / TILE_SIZE_PX);
  const { chunkX, chunkY } = chunkFromWorld(worldX, worldY);
  const parsed = parseChunkKey(chunkKey(chunkX, chunkY));
  return {
    chunkX: parsed.chunkX,
    chunkY: parsed.chunkY,
    localX: tileX - chunkX * CHUNK_SIZE_TILES,
    localY: tileY - chunkY * CHUNK_SIZE_TILES,
  };
}
