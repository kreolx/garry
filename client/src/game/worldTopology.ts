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
export const WORLD_CHUNK_COUNT = 45;
export const WORLD_WIDTH_PX = WORLD_CHUNK_COLUMNS * CHUNK_SIZE_PX;
export const WORLD_HEIGHT_PX = WORLD_CHUNK_ROWS * CHUNK_SIZE_PX;
export const WORLD_MIN_X_PX = WORLD_CHUNK_MIN_X * CHUNK_SIZE_PX;
export const WORLD_MIN_Y_PX = WORLD_MIN_X_PX;
export const WORLD_MAX_X_PX = (WORLD_CHUNK_MAX_X + 1) * CHUNK_SIZE_PX;
export const WORLD_MAX_Y_PX = WORLD_MAX_X_PX;
export const VILLAGE_SPAWN = { x: 26 * TILE_SIZE_PX + TILE_SIZE_PX / 2, y: 32 * TILE_SIZE_PX + TILE_SIZE_PX / 2 };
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
  '...CCC...',
  '...FCF...',
  '...CCF...',
  'FCFVVVFCF',
  'FCFVVVCFF',
  'FFCVVVFCC',
  '...FFF...',
  '...CCC...',
  '...CCC...',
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
      const outer = (chunkY === WORLD_CHUNK_MIN_Y || chunkY === WORLD_CHUNK_MAX_Y)
          && chunkX >= -1
          && chunkX <= 1;
      const side = (chunkX === WORLD_CHUNK_MIN_X || chunkX === WORLD_CHUNK_MAX_X)
          && chunkY >= -1
          && chunkY <= 1;
      chunks.push({
        chunkX,
        chunkY,
        biome: region.biome,
        name: region.name,
        shortName: region.shortName,
        color: region.color,
        regionId: region.id,
        isTeleportChunk: region.id !== 'village' && (outer || side),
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
  const chunk = worldChunkDefinition(chunkX, chunkY);
  if (!chunk || chunk.biome === 'village') return false;
  const outerRow = (chunkY === WORLD_CHUNK_MIN_Y || chunkY === WORLD_CHUNK_MAX_Y)
    && chunkX >= -1
    && chunkX <= 1;
  const outerColumn = (chunkX === WORLD_CHUNK_MIN_X || chunkX === WORLD_CHUNK_MAX_X)
    && chunkY >= -1
    && chunkY <= 1;
  return outerRow || outerColumn;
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
    if (candidate.x < sourceLeft) {
      const t = clamp((candidate.y - sourceTop) / CHUNK_SIZE_PX, 0, 1);
      return { x: inset, y: inset + t * (CHUNK_SIZE_PX - 2 * inset) };
    }
    if (candidate.x >= sourceRight) {
      const t = clamp((candidate.y - sourceTop) / CHUNK_SIZE_PX, 0, 1);
      return { x: CHUNK_SIZE_PX - inset, y: inset + t * (CHUNK_SIZE_PX - 2 * inset) };
    }
    if (candidate.y < sourceTop) {
      const t = clamp((candidate.x - sourceLeft) / CHUNK_SIZE_PX, 0, 1);
      return { x: inset + t * (CHUNK_SIZE_PX - 2 * inset), y: inset };
    }
    const t = clamp((candidate.x - sourceLeft) / CHUNK_SIZE_PX, 0, 1);
    return { x: inset + t * (CHUNK_SIZE_PX - 2 * inset), y: CHUNK_SIZE_PX - inset };
  }

  const x = clamp(candidate.x, sourceLeft + inset, sourceRight - inset);
  const y = clamp(candidate.y, sourceTop + inset, sourceBottom - inset);
  return { x, y };
}
