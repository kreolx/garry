import { CHUNK_SIZE_PX } from '../config';
import { chunkOriginPx, hash2D } from './math';
import {
  isPlayableChunk,
  WORLD_CHUNK_MAX_X,
  WORLD_CHUNK_MAX_Y,
  WORLD_CHUNK_MIN_X,
  WORLD_CHUNK_MIN_Y,
} from './worldTopology';

// Purely cosmetic "forest continues past the map edge" ring around the playable grid.
// The ring is wider than any visible overhang of the camera at the player-clamped world edge.
export const FOREST_STUB_RING_CHUNKS = 2;

export type ForestStubDecorKind = 'fir' | 'snowdrift';

export interface ForestStubDecorPlacement {
  x: number;
  y: number;
  kind: ForestStubDecorKind;
  flipX: boolean;
}

// Stratified deterministic scatter so the forest reads as evenly dense across a chunk.
const STUB_GRID_PER_SIDE = 24;
const FIR_CHANCE = 0.52;
const SNOWDRIFT_CHANCE = 0.2;
const CELL_SIZE_PX = CHUNK_SIZE_PX / STUB_GRID_PER_SIDE;

export function isForestStubChunk(chunkX: number, chunkY: number): boolean {
  if (!Number.isInteger(chunkX) || !Number.isInteger(chunkY)) return false;
  if (isPlayableChunk(chunkX, chunkY)) return false;
  return chunkX >= WORLD_CHUNK_MIN_X - FOREST_STUB_RING_CHUNKS
    && chunkX <= WORLD_CHUNK_MAX_X + FOREST_STUB_RING_CHUNKS
    && chunkY >= WORLD_CHUNK_MIN_Y - FOREST_STUB_RING_CHUNKS
    && chunkY <= WORLD_CHUNK_MAX_Y + FOREST_STUB_RING_CHUNKS;
}

export function forestStubDecor(chunkX: number, chunkY: number): ForestStubDecorPlacement[] {
  const origin = chunkOriginPx(chunkX, chunkY);
  const seedBase = chunkX * 131 + chunkY * 977;
  const placements: ForestStubDecorPlacement[] = [];

  for (let cellY = 0; cellY < STUB_GRID_PER_SIDE; cellY += 1) {
    for (let cellX = 0; cellX < STUB_GRID_PER_SIDE; cellX += 1) {
      const kindRoll = hash2D(seedBase + 1, cellX, cellY);
      let kind: ForestStubDecorKind;
      if (kindRoll < FIR_CHANCE) {
        kind = 'fir';
      } else if (kindRoll < FIR_CHANCE + SNOWDRIFT_CHANCE) {
        kind = 'snowdrift';
      } else {
        continue;
      }

      const offsetX = 0.1 + hash2D(seedBase + 2, cellX, cellY) * 0.8;
      const offsetY = 0.1 + hash2D(seedBase + 3, cellX, cellY) * 0.8;
      const x = origin.x + Math.floor((cellX + offsetX) * CELL_SIZE_PX);
      const y = origin.y + Math.floor((cellY + offsetY) * CELL_SIZE_PX);
      const flipX = hash2D(seedBase + 4, cellX, cellY) >= 0.5;

      placements.push({ x, y, kind, flipX });
    }
  }

  return placements;
}

export function forestStubFrame(
  placement: ForestStubDecorPlacement,
  chunkX: number,
  chunkY: number,
): string {
  const variant = Math.floor(hash2D(chunkX * 31 + chunkY * 17, placement.x, placement.y) * 2) % 2;
  return placement.kind === 'fir' ? `decor_fir_${variant}` : `decor_snowdrift_${variant}`;
}
