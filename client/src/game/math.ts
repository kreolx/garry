import {
  CHUNK_SIZE_PX,
  CHUNK_SIZE_TILES,
  ROAD_END_TILE_EXCLUSIVE,
  ROAD_START_TILE,
  TILE_SIZE_PX,
} from '../config';
import {
  ChunkDescriptor,
  CollisionRect,
  Direction,
  Rect,
  SnowDelta,
  SnowTileState,
  TileCoord,
  Vec2,
} from '../generated/game';

export interface Vec2Like {
  x: number;
  y: number;
}

export interface AabbLike {
  x: number;
  y: number;
  width: number;
  height: number;
}

const EPSILON = 1e-4;
const ZERO_VEC2: Vec2 = { x: 0, y: 0 };
const ZERO_RECT: Rect = { x: 0, y: 0, width: 0, height: 0 };
const ZERO_TILE: TileCoord = { x: 0, y: 0 };

export function vec2OrZero(value?: Vec2): Vec2 {
  return value ?? ZERO_VEC2;
}

export function rectOrZero(value?: Rect): Rect {
  return value ?? ZERO_RECT;
}

export function tileOrZero(value?: TileCoord): TileCoord {
  return value ?? ZERO_TILE;
}

export function floorDiv(value: number, divisor: number): number {
  const quotient = Math.trunc(value / divisor);
  return value % divisor < 0 ? quotient - 1 : quotient;
}

export function floorMod(value: number, divisor: number): number {
  const remainder = value % divisor;
  return remainder < 0 ? remainder + divisor : remainder;
}

export function clamp(value: number, min: number, max: number): number {
  return value < min ? min : value > max ? max : value;
}

export function lerp(a: number, b: number, t: number): number {
  return a + (b - a) * t;
}

export function chunkKey(chunkX: number, chunkY: number): string {
  return `${chunkX},${chunkY}`;
}

export function parseChunkKey(key: string): { chunkX: number; chunkY: number } {
  const comma = key.indexOf(',');
  return {
    chunkX: Number(key.slice(0, comma)),
    chunkY: Number(key.slice(comma + 1)),
  };
}

export function chunkFromTile(tileX: number, tileY: number): { chunkX: number; chunkY: number } {
  return {
    chunkX: floorDiv(tileX, CHUNK_SIZE_TILES),
    chunkY: floorDiv(tileY, CHUNK_SIZE_TILES),
  };
}

export function chunkFromWorld(worldX: number, worldY: number): { chunkX: number; chunkY: number } {
  return chunkFromTile(Math.floor(worldX / TILE_SIZE_PX), Math.floor(worldY / TILE_SIZE_PX));
}

export function chunkOriginTile(chunkX: number, chunkY: number): { tileX: number; tileY: number } {
  return { tileX: chunkX * CHUNK_SIZE_TILES, tileY: chunkY * CHUNK_SIZE_TILES };
}

export function chunkOriginPx(chunkX: number, chunkY: number): { x: number; y: number } {
  return { x: chunkX * CHUNK_SIZE_PX, y: chunkY * CHUNK_SIZE_PX };
}

export function localTileFromGlobal(globalTileX: number, globalTileY: number): { localX: number; localY: number } {
  return {
    localX: floorMod(globalTileX, CHUNK_SIZE_TILES),
    localY: floorMod(globalTileY, CHUNK_SIZE_TILES),
  };
}

export function localTileFromWorld(worldX: number, worldY: number): { chunkX: number; chunkY: number; localX: number; localY: number } {
  const globalTileX = Math.floor(worldX / TILE_SIZE_PX);
  const globalTileY = Math.floor(worldY / TILE_SIZE_PX);
  const { chunkX, chunkY } = chunkFromTile(globalTileX, globalTileY);
  return {
    chunkX,
    chunkY,
    localX: floorMod(globalTileX, CHUNK_SIZE_TILES),
    localY: floorMod(globalTileY, CHUNK_SIZE_TILES),
  };
}

export function tileCenterToWorld(globalTileX: number, globalTileY: number): Vec2Like {
  return {
    x: globalTileX * TILE_SIZE_PX + TILE_SIZE_PX / 2,
    y: globalTileY * TILE_SIZE_PX + TILE_SIZE_PX / 2,
  };
}

export function isRoadAxisTile(localCoordinate: number): boolean {
  return localCoordinate >= ROAD_START_TILE && localCoordinate < ROAD_END_TILE_EXCLUSIVE;
}

export function isRoadLocalTile(localX: number, localY: number): boolean {
  return isRoadAxisTile(localX) || isRoadAxisTile(localY);
}

export function isInsideChunkLocal(localX: number, localY: number): boolean {
  return localX >= 0 && localX < CHUNK_SIZE_TILES && localY >= 0 && localY < CHUNK_SIZE_TILES;
}

export function aabbIntersects(a: AabbLike, b: AabbLike): boolean {
  return a.width > 0 && a.height > 0 && b.width > 0 && b.height > 0
    && a.x < b.x + b.width
    && a.x + a.width > b.x
    && a.y < b.y + b.height
    && a.y + a.height > b.y;
}

export function circleIntersectsRect(cx: number, cy: number, radius: number, rect: Rect): boolean {
  if (radius < 0 || rect.width <= 0 || rect.height <= 0) {
    return false;
  }
  const closestX = clamp(cx, rect.x, rect.x + rect.width);
  const closestY = clamp(cy, rect.y, rect.y + rect.height);
  const dx = cx - closestX;
  const dy = cy - closestY;
  return dx * dx + dy * dy < radius * radius - EPSILON;
}

export function isCircleFree(cx: number, cy: number, radius: number, colliders: readonly CollisionRect[]): boolean {
  for (let i = 0; i < colliders.length; i += 1) {
    if (circleIntersectsRect(cx, cy, radius, rectOrZero(colliders[i].bounds))) {
      return false;
    }
  }
  return true;
}

export function moveCircle(
  position: Vec2Like,
  delta: Vec2Like,
  radius: number,
  colliders: readonly CollisionRect[],
  maxSubstepPx = 8,
): Vec2Like {
  const lengthSq = delta.x * delta.x + delta.y * delta.y;
  if (lengthSq <= EPSILON * EPSILON) {
    return { x: position.x, y: position.y };
  }

  const maxStep = Math.max(1, maxSubstepPx);
  const steps = Math.max(1, Math.ceil(Math.sqrt(lengthSq) / maxStep));
  const stepX = delta.x / steps;
  const stepY = delta.y / steps;
  let currentX = position.x;
  let currentY = position.y;

  for (let i = 0; i < steps; i += 1) {
    if (stepX !== 0) {
      const candidateX = currentX + stepX;
      if (isCircleFree(candidateX, currentY, radius, colliders)) {
        currentX = candidateX;
      }
    }
    if (stepY !== 0) {
      const candidateY = currentY + stepY;
      if (isCircleFree(currentX, candidateY, radius, colliders)) {
        currentY = candidateY;
      }
    }
  }

  return { x: currentX, y: currentY };
}

export function depenetrateCircle(position: Vec2Like, radius: number, colliders: readonly CollisionRect[]): Vec2Like {
  let currentX = position.x;
  let currentY = position.y;
  for (let iteration = 0; iteration < 8; iteration += 1) {
    let moved = false;
    for (let i = 0; i < colliders.length; i += 1) {
      const box = rectOrZero(colliders[i].bounds);
      if (box.width <= 0 || box.height <= 0 || !circleIntersectsRect(currentX, currentY, radius, box)) {
        continue;
      }
      const closestX = clamp(currentX, box.x, box.x + box.width);
      const closestY = clamp(currentY, box.y, box.y + box.height);
      const dx = currentX - closestX;
      const dy = currentY - closestY;
      const distSq = dx * dx + dy * dy;
      if (distSq > EPSILON * EPSILON) {
        const dist = Math.sqrt(distSq);
        const push = radius - dist + EPSILON;
        currentX += (dx / dist) * push;
        currentY += (dy / dist) * push;
      } else {
        const pushLeft = currentX - (box.x - radius);
        const pushRight = box.x + box.width + radius - currentX;
        const pushUp = currentY - (box.y - radius);
        const pushDown = box.y + box.height + radius - currentY;
        const minPush = Math.min(pushLeft, pushRight, pushUp, pushDown);
        if (minPush === pushLeft) currentX = box.x - radius - EPSILON;
        else if (minPush === pushRight) currentX = box.x + box.width + radius + EPSILON;
        else if (minPush === pushUp) currentY = box.y - radius - EPSILON;
        else currentY = box.y + box.height + radius + EPSILON;
      }
      moved = true;
    }
    if (!moved) break;
  }
  return { x: currentX, y: currentY };
}

export function isSnowEligibleTile(chunk: ChunkDescriptor, localTileX: number, localTileY: number): boolean {
  if (!isInsideChunkLocal(localTileX, localTileY) || isRoadLocalTile(localTileX, localTileY)) {
    return false;
  }
  for (let i = 0; i < chunk.decor.length; i += 1) {
    const decor = chunk.decor[i];
    if (decor.templateId !== 'path' || !decor.position) continue;
    const pathTileX = Math.floor(decor.position.x / TILE_SIZE_PX) - chunk.chunkX * CHUNK_SIZE_TILES;
    const pathTileY = Math.floor(decor.position.y / TILE_SIZE_PX) - chunk.chunkY * CHUNK_SIZE_TILES;
    if (pathTileX === localTileX && pathTileY === localTileY) {
      return false;
    }
  }
  const originTileX = chunk.chunkX * CHUNK_SIZE_TILES;
  const originTileY = chunk.chunkY * CHUNK_SIZE_TILES;
  const globalX = originTileX + localTileX;
  const globalY = originTileY + localTileY;
  const centerX = globalX * TILE_SIZE_PX + TILE_SIZE_PX / 2;
  const centerY = globalY * TILE_SIZE_PX + TILE_SIZE_PX / 2;

  for (let i = 0; i < chunk.buildings.length; i += 1) {
    const fp = rectOrZero(chunk.buildings[i].footprint);
    if (centerX >= fp.x && centerX < fp.x + fp.width && centerY >= fp.y && centerY < fp.y + fp.height) {
      return false;
    }
  }

  for (let i = 0; i < chunk.doors.length; i += 1) {
    const approach = tileOrZero(chunk.doors[i].approachTile);
    if (approach.x === globalX && approach.y === globalY) {
      return false;
    }
  }

  const tileBox: AabbLike = {
    x: globalX * TILE_SIZE_PX + 2,
    y: globalY * TILE_SIZE_PX + 2,
    width: TILE_SIZE_PX - 4,
    height: TILE_SIZE_PX - 4,
  };
  for (let i = 0; i < chunk.collisions.length; i += 1) {
    if (aabbIntersects(rectOrZero(chunk.collisions[i].bounds), tileBox)) {
      return false;
    }
  }

  return true;
}

export function getBaseSnowState(chunk: ChunkDescriptor, localTileX: number, localTileY: number): SnowTileState {
  return isSnowEligibleTile(chunk, localTileX, localTileY) ? SnowTileState.DEEP : SnowTileState.CLEARED;
}

export function resolveSnowDelta(
  deltas: readonly SnowDelta[],
  localTileX: number,
  localTileY: number,
  nowUnixMs: number,
  chunkX?: number,
  chunkY?: number,
): SnowDelta | undefined {
  for (let i = deltas.length - 1; i >= 0; i -= 1) {
    const delta = deltas[i];
    if ((chunkX !== undefined && delta.chunkX !== undefined && delta.chunkX !== chunkX)
      || (chunkY !== undefined && delta.chunkY !== undefined && delta.chunkY !== chunkY)) {
      continue;
    }
    const tile = tileOrZero(delta.tile);
    if (tile.x === localTileX && tile.y === localTileY) {
      if (delta.restoreAfterUnixMs > 0n && BigInt(Math.floor(nowUnixMs)) >= delta.restoreAfterUnixMs) {
        return undefined;
      }
      return delta;
    }
  }
  return undefined;
}

export function directionFromVector(dx: number, dy: number, fallback: Direction = Direction.DOWN): Direction {
  if (Math.abs(dx) < 0.001 && Math.abs(dy) < 0.001) {
    return fallback;
  }
  if (Math.abs(dx) > Math.abs(dy)) {
    return dx > 0 ? Direction.RIGHT : Direction.LEFT;
  }
  return dy > 0 ? Direction.DOWN : Direction.UP;
}

export function directionVector(direction: Direction): Vec2Like {
  switch (direction) {
    case Direction.UP: return { x: 0, y: -1 };
    case Direction.DOWN: return { x: 0, y: 1 };
    case Direction.LEFT: return { x: -1, y: 0 };
    case Direction.RIGHT: return { x: 1, y: 0 };
    default: return { x: 0, y: 0 };
  }
}

export function oppositeDirection(direction: Direction): Direction {
  switch (direction) {
    case Direction.UP: return Direction.DOWN;
    case Direction.DOWN: return Direction.UP;
    case Direction.LEFT: return Direction.RIGHT;
    case Direction.RIGHT: return Direction.LEFT;
    default: return Direction.DOWN;
  }
}

export function directionToAngle(direction: Direction): number {
  switch (direction) {
    case Direction.RIGHT: return 0;
    case Direction.DOWN: return Math.PI / 2;
    case Direction.LEFT: return Math.PI;
    case Direction.UP: return -Math.PI / 2;
    default: return Math.PI / 2;
  }
}

export function hash2D(seed: number, x: number, y: number): number {
  let h = Math.imul(x | 0, 0x45d9f3b) ^ Math.imul(y | 0, 0x119de1f3) ^ Math.imul(seed | 0, 0x27d4eb2d);
  h = Math.imul(h ^ (h >>> 16), 0x45d9f3b);
  h = Math.imul(h ^ (h >>> 13), 0xc2b2ae35);
  return ((h ^ (h >>> 16)) >>> 0) / 4294967296;
}
