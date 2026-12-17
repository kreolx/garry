import { CHUNK_SIZE_PX, PLAYER_RADIUS_PX, ROAD_END_TILE_EXCLUSIVE, ROAD_START_TILE, TILE_SIZE_PX } from '../config';
import type { Vec2Like } from './math';

export type WorldBiome = 'village' | 'forest' | 'castle';
export type WorldRegionId = 'village' | 'forest' | 'castle' | 'return_forest';

export interface WorldMapRegion {
  id: WorldRegionId;
  biome: WorldBiome;
  name: string;
  shortName: string;
  color: string;
  startX: number;
  startY: number;
  sizeChunks: number;
}

export interface WorldMapChunk {
  chunkX: number;
  chunkY: number;
  biome: WorldBiome;
  name: string;
  shortName: string;
  color: string;
  regionId: WorldRegionId;
}

export const WORLD_BLOCK_SIZE_CHUNKS = 3;
export const WORLD_BLOCK_COUNT = 4;
export const WORLD_CHUNK_COLUMNS = 12;
export const WORLD_CHUNK_ROWS = 3;
export const WORLD_CHUNK_COUNT = 36;
export const WORLD_WIDTH_PX = WORLD_CHUNK_COLUMNS * CHUNK_SIZE_PX;
export const WORLD_HEIGHT_PX = WORLD_CHUNK_ROWS * CHUNK_SIZE_PX;
export const VILLAGE_SPAWN = { x: 26 * TILE_SIZE_PX + TILE_SIZE_PX / 2, y: 32 * TILE_SIZE_PX + TILE_SIZE_PX / 2 };

export const WORLD_REGIONS: readonly WorldMapRegion[] = [
  {
    id: 'village',
    biome: 'village',
    name: 'Зимний Хогсмид',
    shortName: 'Город',
    color: '#31547a',
    startX: 0,
    startY: 0,
    sizeChunks: WORLD_BLOCK_SIZE_CHUNKS,
  },
  {
    id: 'forest',
    biome: 'forest',
    name: 'Чарованный лес',
    shortName: 'Лес',
    color: '#285843',
    startX: 3,
    startY: 0,
    sizeChunks: WORLD_BLOCK_SIZE_CHUNKS,
  },
  {
    id: 'castle',
    biome: 'castle',
    name: 'Развалины замка',
    shortName: 'Замок',
    color: '#62576f',
    startX: 6,
    startY: 0,
    sizeChunks: WORLD_BLOCK_SIZE_CHUNKS,
  },
  {
    id: 'return_forest',
    biome: 'forest',
    name: 'Дальний лес',
    shortName: 'Лес',
    color: '#285843',
    startX: 9,
    startY: 0,
    sizeChunks: WORLD_BLOCK_SIZE_CHUNKS,
  },
];

export const WORLD_CHUNKS: readonly WorldMapChunk[] = WORLD_REGIONS.flatMap((region) => {
  const chunks: WorldMapChunk[] = [];
  for (let offsetY = 0; offsetY < region.sizeChunks; offsetY += 1) {
    for (let offsetX = 0; offsetX < region.sizeChunks; offsetX += 1) {
      chunks.push({
        chunkX: region.startX + offsetX,
        chunkY: region.startY + offsetY,
        biome: region.biome,
        name: region.name,
        shortName: region.shortName,
        color: region.color,
        regionId: region.id,
      });
    }
  }
  return chunks;
});

export function isPlayableChunk(chunkX: number, chunkY: number): boolean {
  return Number.isInteger(chunkX)
    && Number.isInteger(chunkY)
    && chunkX >= 0
    && chunkX < WORLD_CHUNK_COLUMNS
    && chunkY >= 0
    && chunkY < WORLD_CHUNK_ROWS;
}

export function worldChunkDefinition(chunkX: number, chunkY: number): WorldMapChunk | undefined {
  return WORLD_CHUNKS.find((chunk) => chunk.chunkX === chunkX && chunk.chunkY === chunkY);
}

export function normalizeOutdoorPosition(position: Vec2Like, radius = PLAYER_RADIUS_PX): Vec2Like {
  if (!Number.isFinite(position.x) || !Number.isFinite(position.y)) return { ...VILLAGE_SPAWN };
  const inset = Math.min(CHUNK_SIZE_PX * 0.25, Math.max(1, Number.isFinite(radius) ? radius + 1 : PLAYER_RADIUS_PX + 1));
  const y = Math.min(WORLD_HEIGHT_PX - inset, Math.max(inset, position.y));
  const localY = y - Math.floor(y / CHUNK_SIZE_PX) * CHUNK_SIZE_PX;
  const canWrap = localY >= ROAD_START_TILE * TILE_SIZE_PX + inset
    && localY <= ROAD_END_TILE_EXCLUSIVE * TILE_SIZE_PX - inset;
  let x = position.x;
  if (canWrap) {
    if (x < 0 || x >= WORLD_WIDTH_PX) {
      x %= WORLD_WIDTH_PX;
      if (x < 0) x += WORLD_WIDTH_PX;
      if (x >= WORLD_WIDTH_PX) x = 0;
    }
  } else {
    x = Math.min(WORLD_WIDTH_PX - inset, Math.max(inset, x));
  }
  return { x, y };
}

export function wrappedWorldDelta(start: Vec2Like, end: Vec2Like): Vec2Like {
  let x = end.x - start.x;
  if (x > WORLD_WIDTH_PX / 2) x -= WORLD_WIDTH_PX;
  else if (x < -WORLD_WIDTH_PX / 2) x += WORLD_WIDTH_PX;
  return { x, y: end.y - start.y };
}
