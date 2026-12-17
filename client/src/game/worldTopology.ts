import { CHUNK_SIZE_PX, PLAYER_RADIUS_PX, ROAD_END_TILE_EXCLUSIVE, ROAD_START_TILE, TILE_SIZE_PX } from '../config';
import type { Vec2Like } from './math';

export type WorldBiome = 'village' | 'forest' | 'castle';

export interface WorldMapChunk {
  chunkX: number;
  chunkY: number;
  biome: WorldBiome;
  name: string;
  shortName: string;
  color: string;
}

export const WORLD_CHUNK_COUNT = 4;
export const WORLD_WIDTH_PX = WORLD_CHUNK_COUNT * CHUNK_SIZE_PX;
export const VILLAGE_SPAWN = { x: 26 * TILE_SIZE_PX + TILE_SIZE_PX / 2, y: 32 * TILE_SIZE_PX + TILE_SIZE_PX / 2 };

export const WORLD_CHUNKS: readonly WorldMapChunk[] = [
  { chunkX: 0, chunkY: 0, biome: 'village', name: 'Зимний Хогсмид', shortName: 'Город', color: '#31547a' },
  { chunkX: 1, chunkY: 0, biome: 'forest', name: 'Чарованный лес', shortName: 'Лес', color: '#285843' },
  { chunkX: 2, chunkY: 0, biome: 'castle', name: 'Развалины замка', shortName: 'Замок', color: '#62576f' },
  { chunkX: 3, chunkY: 0, biome: 'forest', name: 'Дальний лес', shortName: 'Лес', color: '#285843' },
];

export function isPlayableChunk(chunkX: number, chunkY: number): boolean {
  return chunkY === 0 && Number.isInteger(chunkX) && chunkX >= 0 && chunkX < WORLD_CHUNK_COUNT;
}

export function worldChunkDefinition(chunkX: number, chunkY: number): WorldMapChunk | undefined {
  return WORLD_CHUNKS.find((chunk) => chunk.chunkX === chunkX && chunk.chunkY === chunkY);
}

export function normalizeOutdoorPosition(position: Vec2Like, radius = PLAYER_RADIUS_PX): Vec2Like {
  if (!Number.isFinite(position.x) || !Number.isFinite(position.y)) return { ...VILLAGE_SPAWN };
  const inset = Math.min(CHUNK_SIZE_PX * 0.25, Math.max(1, Number.isFinite(radius) ? radius + 1 : PLAYER_RADIUS_PX + 1));
  const y = Math.min(CHUNK_SIZE_PX - inset, Math.max(inset, position.y));
  const canWrap = y >= ROAD_START_TILE * TILE_SIZE_PX + inset
    && y <= ROAD_END_TILE_EXCLUSIVE * TILE_SIZE_PX - inset;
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
