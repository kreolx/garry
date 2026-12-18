import { CHUNK_SIZE_PX, PLAYER_RADIUS_PX, TILE_SIZE_PX } from '../config';
import { chunkFromWorld, clamp, type Vec2Like } from './math';

export type WorldBiome = 'village' | 'forest' | 'castle';
export type WorldRegionId = 'village' | 'forest' | 'castle';

export interface WorldMapRegion {
  id: WorldRegionId;
  biome: WorldBiome;
  name: string;
  shortName: string;
  color: string;
}

export interface WorldMapChunk {
  chunkX: number;
  chunkY: number;
  biome: WorldBiome;
  name: string;
  shortName: string;
  color: string;
  regionId: WorldRegionId;
  isTeleportChunk: boolean;
  isHubChunk: boolean;
}

export const WORLD_CHUNK_MIN_X = -4;
export const WORLD_CHUNK_MAX_X = 4;
export const WORLD_CHUNK_MIN_Y = -4;
export const WORLD_CHUNK_MAX_Y = 4;
export const WORLD_CHUNK_COLUMNS = 9;
export const WORLD_CHUNK_ROWS = 9;
export const WORLD_CHUNK_COUNT = 81;
export const WORLD_WIDTH_PX = WORLD_CHUNK_COLUMNS * CHUNK_SIZE_PX;
export const WORLD_HEIGHT_PX = WORLD_CHUNK_ROWS * CHUNK_SIZE_PX;
export const WORLD_MIN_X_PX = WORLD_CHUNK_MIN_X * CHUNK_SIZE_PX;
export const WORLD_MIN_Y_PX = WORLD_MIN_X_PX;
export const WORLD_MAX_X_PX = (WORLD_CHUNK_MAX_X + 1) * CHUNK_SIZE_PX;
export const WORLD_MAX_Y_PX = WORLD_MAX_X_PX;
export const VILLAGE_SPAWN = { x: 52 * TILE_SIZE_PX + TILE_SIZE_PX / 2, y: 64 * TILE_SIZE_PX + TILE_SIZE_PX / 2 };
export const HUB_CHUNK_X = 0;
export const HUB_CHUNK_Y = 0;

export const WORLD_REGIONS: readonly WorldMapRegion[] = [
  {
    id: 'village',
    biome: 'village',
    name: 'Зимний Хогсмид',
    shortName: 'Город',
    color: '#31547a',
  },
  {
    id: 'forest',
    biome: 'forest',
    name: 'Чарованный лес',
    shortName: 'Лес',
    color: '#285843',
  },
  {
    id: 'castle',
    biome: 'castle',
    name: 'Развалины замка',
    shortName: 'Замок',
    color: '#62576f',
  },
];

// Rows correspond to chunkY from WORLD_CHUNK_MIN_Y (-4) to WORLD_CHUNK_MAX_Y (4);
// columns correspond to chunkX from WORLD_CHUNK_MIN_X (-4) to WORLD_CHUNK_MAX_X (4).
// '.' — void, 'V' — village, 'F' — forest, 'C' — castle.
const WORLD_LAYOUT: readonly string[] = [
  'FFFCCCFFF',
  'FFFFCFFFF',
  'FFFCCFFFF',
  'FCFVVVFCF',
  'FCFVVVCFF',
  'FFCVVVFCC',
  'FFFFFFFFF',
  'FFFCCCFFF',
  'FFFCCCFFF',
];

function regionForLayoutChar(char: string): WorldMapRegion | undefined {
  if (char === 'V') return WORLD_REGIONS.find((region) => region.id === 'village');
  if (char === 'F') return WORLD_REGIONS.find((region) => region.id === 'forest');
  if (char === 'C') return WORLD_REGIONS.find((region) => region.id === 'castle');
  return undefined;
}

function layoutCharAt(chunkX: number, chunkY: number): string | undefined {
  const row = chunkY - WORLD_CHUNK_MIN_Y;
  const col = chunkX - WORLD_CHUNK_MIN_X;
  if (row < 0 || row >= WORLD_CHUNK_ROWS || col < 0 || col >= WORLD_CHUNK_COLUMNS) {
    return undefined;
  }
  return WORLD_LAYOUT[row][col];
}

export const WORLD_CHUNKS: readonly WorldMapChunk[] = (() => {
  const chunks: WorldMapChunk[] = [];
  for (let chunkY = WORLD_CHUNK_MIN_Y; chunkY <= WORLD_CHUNK_MAX_Y; chunkY += 1) {
    for (let chunkX = WORLD_CHUNK_MIN_X; chunkX <= WORLD_CHUNK_MAX_X; chunkX += 1) {
      const char = layoutCharAt(chunkX, chunkY);
      if (!char || char === '.') continue;
      const region = regionForLayoutChar(char);
      if (!region) continue;
      const isHub = isHubChunk(chunkX, chunkY);
      chunks.push({
        chunkX,
        chunkY,
        biome: region.biome,
        name: region.name,
        shortName: region.shortName,
        color: region.color,
        regionId: region.id,
        isTeleportChunk: isTeleportChunk(chunkX, chunkY),
        isHubChunk: isHub,
      });
    }
  }
  return chunks;
})();

export function isPlayableChunk(chunkX: number, chunkY: number): boolean {
  if (!Number.isInteger(chunkX) || !Number.isInteger(chunkY)) return false;
  if (chunkX < WORLD_CHUNK_MIN_X || chunkX > WORLD_CHUNK_MAX_X) return false;
  if (chunkY < WORLD_CHUNK_MIN_Y || chunkY > WORLD_CHUNK_MAX_Y) return false;
  const char = layoutCharAt(chunkX, chunkY);
  return char !== undefined && char !== '.';
}

export function isTeleportChunk(chunkX: number, chunkY: number): boolean {
  if (!isPlayableChunk(chunkX, chunkY)) return false;
  return chunkX === WORLD_CHUNK_MIN_X
    || chunkX === WORLD_CHUNK_MAX_X
    || chunkY === WORLD_CHUNK_MIN_Y
    || chunkY === WORLD_CHUNK_MAX_Y;
}

export function isHubChunk(chunkX: number, chunkY: number): boolean {
  return chunkX === HUB_CHUNK_X && chunkY === HUB_CHUNK_Y;
}

export function worldChunkDefinition(chunkX: number, chunkY: number): WorldMapChunk | undefined {
  return WORLD_CHUNKS.find((chunk) => chunk.chunkX === chunkX && chunk.chunkY === chunkY);
}

export function resolveOutdoorPosition(previous: Vec2Like, candidate: Vec2Like, radius = PLAYER_RADIUS_PX): Vec2Like {
  const candidateFinite = Number.isFinite(candidate.x) && Number.isFinite(candidate.y);
  const previousFinite = Number.isFinite(previous.x) && Number.isFinite(previous.y);
  if (!candidateFinite) {
    return previousFinite ? { ...previous } : { ...VILLAGE_SPAWN };
  }

  const candidateChunk = chunkFromWorld(candidate.x, candidate.y);
  if (isPlayableChunk(candidateChunk.chunkX, candidateChunk.chunkY)) {
    return { x: candidate.x, y: candidate.y };
  }

  const source = previousFinite ? chunkFromWorld(previous.x, previous.y) : null;
  if (!source || !isPlayableChunk(source.chunkX, source.chunkY)) {
    return { ...VILLAGE_SPAWN };
  }

  const inset = Math.min(CHUNK_SIZE_PX * 0.25, Math.max(1, Number.isFinite(radius) ? radius + 1 : PLAYER_RADIUS_PX + 1));
  const sourceLeft = source.chunkX * CHUNK_SIZE_PX;
  const sourceTop = source.chunkY * CHUNK_SIZE_PX;
  const sourceRight = sourceLeft + CHUNK_SIZE_PX;
  const sourceBottom = sourceTop + CHUNK_SIZE_PX;

  if (isTeleportChunk(source.chunkX, source.chunkY)) {
    let wrappedX = candidate.x;
    let wrappedY = candidate.y;
    while (wrappedX < WORLD_MIN_X_PX) wrappedX += WORLD_WIDTH_PX;
    while (wrappedX >= WORLD_MAX_X_PX) wrappedX -= WORLD_WIDTH_PX;
    while (wrappedY < WORLD_MIN_Y_PX) wrappedY += WORLD_HEIGHT_PX;
    while (wrappedY >= WORLD_MAX_Y_PX) wrappedY -= WORLD_HEIGHT_PX;
    wrappedX = clamp(wrappedX, WORLD_MIN_X_PX + inset, WORLD_MAX_X_PX - inset);
    wrappedY = clamp(wrappedY, WORLD_MIN_Y_PX + inset, WORLD_MAX_Y_PX - inset);
    return { x: wrappedX, y: wrappedY };
  }

  const x = clamp(candidate.x, sourceLeft + inset, sourceRight - inset);
  const y = clamp(candidate.y, sourceTop + inset, sourceBottom - inset);
  return { x, y };
}
