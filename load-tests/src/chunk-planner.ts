import { chunkFromWorld } from './protocol.js';

export interface ChunkCoord {
  chunkX: number;
  chunkY: number;
}

export type InteriorOwnerResolver = (districtId: string, interiorId: string) => ChunkCoord | null;

export interface ChunkPlanInput {
  districtId: string;
  interiorId: string;
  serverX: number;
  serverY: number;
  hasServerPosition: boolean;
  isLoaded: (chunkX: number, chunkY: number) => boolean;
  isInFlight: (chunkX: number, chunkY: number) => boolean;
  interiorVisitKey: string;
  satisfiedInteriorVisitKey: string;
  resolveInteriorOwner: InteriorOwnerResolver;
}

export interface ChunkPlan {
  requests: ChunkCoord[];
  satisfiedInteriorVisitKey: string;
}

export function planChunkRequests(input: ChunkPlanInput): ChunkPlan {
  if (!input.hasServerPosition) {
    return { requests: [], satisfiedInteriorVisitKey: input.satisfiedInteriorVisitKey };
  }

  if (input.interiorId.length > 0) {
    if (input.satisfiedInteriorVisitKey === input.interiorVisitKey) {
      return { requests: [], satisfiedInteriorVisitKey: input.satisfiedInteriorVisitKey };
    }

    const owner = input.resolveInteriorOwner(input.districtId, input.interiorId);
    if (owner) {
      if (input.isLoaded(owner.chunkX, owner.chunkY) || input.isInFlight(owner.chunkX, owner.chunkY)) {
        return { requests: [], satisfiedInteriorVisitKey: input.interiorVisitKey };
      }
      return {
        requests: [{ chunkX: owner.chunkX, chunkY: owner.chunkY }],
        satisfiedInteriorVisitKey: input.interiorVisitKey,
      };
    }

    if (input.isInFlight(0, 0)) {
      return { requests: [], satisfiedInteriorVisitKey: input.satisfiedInteriorVisitKey };
    }
    return {
      requests: [{ chunkX: 0, chunkY: 0 }],
      satisfiedInteriorVisitKey: input.interiorVisitKey,
    };
  }

  const { chunkX, chunkY } = chunkFromWorld(input.serverX, input.serverY);
  const requests: ChunkCoord[] = [];
  for (let dy = -1; dy <= 1; dy += 1) {
    for (let dx = -1; dx <= 1; dx += 1) {
      const cx = chunkX + dx;
      const cy = chunkY + dy;
      if (!input.isLoaded(cx, cy) && !input.isInFlight(cx, cy)) {
        requests.push({ chunkX: cx, chunkY: cy });
      }
    }
  }
  return { requests, satisfiedInteriorVisitKey: '' };
}
