import type {
  BuildingDescriptor,
  ChunkDescriptor,
  CollisionRect,
  DecorInstance,
  DoorDescriptor,
  InteriorDescriptor,
  NpcDescriptor,
  Rect,
  SeatDescriptor,
  SnowDelta,
} from './generated/game.js';
import { SnowTileState } from './generated/game.js';
import type { ChunkCoord } from './chunk-planner.js';
import { chunkFromWorld, clamp, isRoadLocalTile } from './protocol.js';

export interface SnowTileRef {
  chunkX: number;
  chunkY: number;
  localX: number;
  localY: number;
  x: number;
  y: number;
}

export interface ChunkTopology {
  key: string;
  chunkX: number;
  chunkY: number;
  doors: DoorDescriptor[];
  interiors: Map<string, InteriorDescriptor>;
  outdoorNpcs: NpcDescriptor[];
  outdoorDecor: DecorInstance[];
  colliders: CollisionRect[];
  buildings: BuildingDescriptor[];
  snowEligible: SnowTileRef[];
  byteSize: number;
}

export interface DistrictTopology {
  districtId: string;
  chunks: Map<string, ChunkTopology>;
  doors: DoorDescriptor[];
  interiors: Map<string, InteriorDescriptor>;
}

const EPSILON = 1e-4;

export function circleIntersectsRect(cx: number, cy: number, radius: number, rect: Rect): boolean {
  if (radius < 0 || rect.width <= 0 || rect.height <= 0) return false;
  const closestX = clamp(cx, rect.x, rect.x + rect.width);
  const closestY = clamp(cy, rect.y, rect.y + rect.height);
  const dx = cx - closestX;
  const dy = cy - closestY;
  return dx * dx + dy * dy < radius * radius - EPSILON;
}

export function isCircleFree(cx: number, cy: number, radius: number, colliders: readonly CollisionRect[]): boolean {
  for (let i = 0; i < colliders.length; i += 1) {
    const bounds = colliders[i].bounds;
    if (bounds && circleIntersectsRect(cx, cy, radius, bounds)) {
      return false;
    }
  }
  return true;
}

export function moveCircle(
  x: number,
  y: number,
  deltaX: number,
  deltaY: number,
  radius: number,
  colliders: readonly CollisionRect[],
): { x: number; y: number } {
  const lengthSq = deltaX * deltaX + deltaY * deltaY;
  if (lengthSq <= EPSILON * EPSILON) return { x, y };
  const steps = Math.max(1, Math.ceil(Math.sqrt(lengthSq) / 8));
  const stepX = deltaX / steps;
  const stepY = deltaY / steps;
  let cx = x;
  let cy = y;
  for (let i = 0; i < steps; i += 1) {
    if (stepX !== 0 && isCircleFree(cx + stepX, cy, radius, colliders)) {
      cx += stepX;
    }
    if (stepY !== 0 && isCircleFree(cx, cy + stepY, radius, colliders)) {
      cy += stepY;
    }
  }
  return { x: cx, y: cy };
}

function isSnowEligibleTile(chunk: ChunkDescriptor, localX: number, localY: number): boolean {
  if (localX < 0 || localX >= 64 || localY < 0 || localY >= 64 || isRoadLocalTile(localX, localY)) {
    return false;
  }
  const globalX = chunk.chunkX * 64 + localX;
  const globalY = chunk.chunkY * 64 + localY;
  const centerX = globalX * 32 + 16;
  const centerY = globalY * 32 + 16;

  for (const building of chunk.buildings) {
    const fp = building.footprint;
    if (fp && centerX >= fp.x && centerX < fp.x + fp.width && centerY >= fp.y && centerY < fp.y + fp.height) {
      return false;
    }
  }
  for (const door of chunk.doors) {
    const approach = door.approachTile;
    if (approach && approach.x === globalX && approach.y === globalY) {
      return false;
    }
  }
  const tileLeft = globalX * 32 + 2;
  const tileTop = globalY * 32 + 2;
  const tileRight = tileLeft + 28;
  const tileBottom = tileTop + 28;
  for (const collision of chunk.collisions) {
    const b = collision.bounds;
    if (!b || b.width <= 0 || b.height <= 0) continue;
    if (b.x < tileRight && b.x + b.width > tileLeft && b.y < tileBottom && b.y + b.height > tileTop) {
      return false;
    }
  }
  return true;
}

export class TopologyCache {
  private readonly districts = new Map<string, DistrictTopology>();
  private readonly snowStates = new Map<string, Map<number, { state: SnowTileState; restoreAfterMs: bigint }>>();
  private readonly colliderBuckets = new Map<string, Map<number, CollisionRect[]>>();
  private readonly bucketSeen = new Map<string, Map<number, Set<string>>>();
  totalChunkBytesReceived = 0;
  uniqueChunksParsed = 0;

  private indexColliders(districtId: string, colliders: readonly CollisionRect[]): void {
    let grid = this.colliderBuckets.get(districtId);
    let seen = this.bucketSeen.get(districtId);
    if (!grid || !seen) {
      grid = new Map();
      seen = new Map();
      this.colliderBuckets.set(districtId, grid);
      this.bucketSeen.set(districtId, seen);
    }
    for (const col of colliders) {
      const b = col.bounds;
      if (!b || b.width <= 0 || b.height <= 0) continue;
      const bx0 = Math.floor((b.x - 16) / 256);
      const bx1 = Math.floor((b.x + b.width + 16) / 256);
      const by0 = Math.floor((b.y - 16) / 256);
      const by1 = Math.floor((b.y + b.height + 16) / 256);
      for (let by = by0; by <= by1; by += 1) {
        for (let bx = bx0; bx <= bx1; bx += 1) {
          const key = bx * 1000003 + by;
          let set = seen.get(key);
          if (!set) {
            set = new Set();
            seen.set(key, set);
          }
          if (set.has(col.colliderId)) continue;
          set.add(col.colliderId);
          let list = grid.get(key);
          if (!list) {
            list = [];
            grid.set(key, list);
          }
          list.push(col);
        }
      }
    }
  }

  collidersAt(districtId: string, x: number, y: number, radius = 64): CollisionRect[] {
    const grid = this.colliderBuckets.get(districtId);
    if (!grid) return [];
    const bx0 = Math.floor((x - radius) / 256);
    const bx1 = Math.floor((x + radius) / 256);
    const by0 = Math.floor((y - radius) / 256);
    const by1 = Math.floor((y + radius) / 256);
    if (bx0 === bx1 && by0 === by1) {
      return grid.get(bx0 * 1000003 + by0) ?? [];
    }
    const out: CollisionRect[] = [];
    for (let by = by0; by <= by1; by += 1) {
      for (let bx = bx0; bx <= bx1; bx += 1) {
        const list = grid.get(bx * 1000003 + by);
        if (list) out.push(...list);
      }
    }
    return out;
  }

  getDistrict(districtId: string): DistrictTopology {
    let entry = this.districts.get(districtId);
    if (!entry) {
      entry = { districtId, chunks: new Map(), doors: [], interiors: new Map() };
      this.districts.set(districtId, entry);
    }
    return entry;
  }

  ingest(districtId: string, chunk: ChunkDescriptor, byteSize: number): ChunkTopology {
    const district = this.getDistrict(districtId);
    const key = `${chunk.chunkX},${chunk.chunkY}`;
    const existing = district.chunks.get(key);
    if (existing) {
      this.applySnowDeltas(districtId, chunk.chunkX, chunk.chunkY, chunk.snowDeltas);
      return existing;
    }

    const snowEligible: SnowTileRef[] = [];
    for (let ly = 0; ly < 64; ly += 1) {
      for (let lx = 0; lx < 64; lx += 1) {
        if (isSnowEligibleTile(chunk, lx, ly)) {
          snowEligible.push({
            chunkX: chunk.chunkX,
            chunkY: chunk.chunkY,
            localX: lx,
            localY: ly,
            x: (chunk.chunkX * 64 + lx) * 32 + 16,
            y: (chunk.chunkY * 64 + ly) * 32 + 16,
          });
        }
      }
    }

    const interiors = new Map<string, InteriorDescriptor>();
    for (const interior of chunk.interiors) {
      interiors.set(interior.interiorId, interior);
      district.interiors.set(interior.interiorId, interior);
    }

    const topology: ChunkTopology = {
      key,
      chunkX: chunk.chunkX,
      chunkY: chunk.chunkY,
      doors: chunk.doors.filter((d) => d.targetInteriorId.length > 0),
      interiors,
      outdoorNpcs: chunk.npcs,
      outdoorDecor: chunk.decor,
      colliders: chunk.collisions,
      buildings: chunk.buildings,
      snowEligible,
      byteSize,
    };
    district.chunks.set(key, topology);
    district.doors.push(...topology.doors);
    this.indexColliders(districtId, chunk.collisions);
    this.uniqueChunksParsed += 1;
    this.applySnowDeltas(districtId, chunk.chunkX, chunk.chunkY, chunk.snowDeltas);
    return topology;
  }

  applySnowDeltas(districtId: string, chunkX: number, chunkY: number, deltas: readonly SnowDelta[]): void {
    if (deltas.length === 0) return;
    const district = this.getDistrict(districtId);
    let map = this.snowStates.get(districtId);
    if (!map) {
      map = new Map();
      this.snowStates.set(districtId, map);
    }
    const nowMs = BigInt(Date.now());
    for (const delta of deltas) {
      if (!delta.tile) continue;
      if (delta.tile.x < 0 || delta.tile.x >= 64 || delta.tile.y < 0 || delta.tile.y >= 64) continue;
      const key = ((chunkX & 0xffff) << 20) | ((chunkY & 0xffff) << 12) | (delta.tile.y << 6) | delta.tile.x;
      map.set(key, { state: delta.state, restoreAfterMs: delta.restoreAfterUnixMs });
    }
    void nowMs;
    void district;
  }

  isDeepSnow(districtId: string, tile: SnowTileRef, nowMs = Date.now()): boolean {
    const map = this.snowStates.get(districtId);
    const key = ((tile.chunkX & 0xffff) << 20) | ((tile.chunkY & 0xffff) << 12) | (tile.localY << 6) | tile.localX;
    const entry = map?.get(key);
    if (!entry) return true;
    if (entry.restoreAfterMs > 0n && BigInt(nowMs) >= entry.restoreAfterMs) return true;
    return entry.state === SnowTileState.DEEP;
  }

  nearbySnowTiles(districtId: string, x: number, y: number, radiusPx: number, limit = 8): SnowTileRef[] {
    const { chunkX, chunkY } = { chunkX: Math.floor(x / 2048), chunkY: Math.floor(y / 2048) };
    const district = this.districts.get(districtId);
    if (!district) return [];
    const result: SnowTileRef[] = [];
    const r2 = radiusPx * radiusPx;
    for (let cy = chunkY - 1; cy <= chunkY + 1; cy += 1) {
      for (let cx = chunkX - 1; cx <= chunkX + 1; cx += 1) {
        const topo = district.chunks.get(`${cx},${cy}`);
        if (!topo) continue;
        for (const tile of topo.snowEligible) {
          const dx = tile.x - x;
          const dy = tile.y - y;
          if (dx * dx + dy * dy <= r2 && this.isDeepSnow(districtId, tile)) {
            result.push(tile);
            if (result.length >= limit) return result;
          }
        }
      }
    }
    return result;
  }

  collidersNear(districtId: string, x: number, y: number): CollisionRect[] {
    const cx = Math.floor(x / 2048);
    const cy = Math.floor(y / 2048);
    const district = this.districts.get(districtId);
    if (!district) return [];
    const out: CollisionRect[] = [];
    for (let dy = -1; dy <= 1; dy += 1) {
      for (let dx = -1; dx <= 1; dx += 1) {
        const topo = district.chunks.get(`${cx + dx},${cy + dy}`);
        if (topo) out.push(...topo.colliders);
      }
    }
    return out;
  }

  findInterior(districtId: string, interiorId: string): InteriorDescriptor | undefined {
    return this.districts.get(districtId)?.interiors.get(interiorId);
  }

  resolveInteriorOwnerChunk(districtId: string, interiorId: string): ChunkCoord | null {
    const district = this.districts.get(districtId);
    const interior = district?.interiors.get(interiorId);
    if (interior?.returnPoint) {
      const fromReturn = chunkFromWorld(interior.returnPoint.x, interior.returnPoint.y);
      const ownerTopo = district?.chunks.get(`${fromReturn.chunkX},${fromReturn.chunkY}`);
      if (ownerTopo) {
        const hasBuilding = ownerTopo.buildings.some((b) => b.buildingId === interior.buildingId);
        const hasInterior = ownerTopo.interiors.has(interiorId);
        return hasBuilding && hasInterior ? fromReturn : null;
      }
      return fromReturn;
    }
    if (interiorId.startsWith('int_')) {
      const sep = interiorId.indexOf('_', 4);
      if (sep > 4) {
        const tileX = Number(interiorId.slice(4, sep));
        const tileY = Number(interiorId.slice(sep + 1));
        if (Number.isInteger(tileX) && Number.isInteger(tileY)) {
          return { chunkX: Math.floor(tileX / 64), chunkY: Math.floor(tileY / 64) };
        }
      }
    }
    return null;
  }

  nearestDoor(districtId: string, x: number, y: number): DoorDescriptor | undefined {
    const doors = this.districts.get(districtId)?.doors;
    if (!doors || doors.length === 0) return undefined;
    let best: DoorDescriptor | undefined;
    let bestDist = Number.POSITIVE_INFINITY;
    for (const door of doors) {
      if (!door.position || !door.approachTile) continue;
      const dx = door.position.x - x;
      const dy = door.position.y - y;
      const d2 = dx * dx + dy * dy;
      if (d2 < bestDist) {
        bestDist = d2;
        best = door;
      }
    }
    return best;
  }
}
