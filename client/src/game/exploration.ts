import { chunkFromWorld, chunkKey, type Vec2Like } from './math';
import { isPlayableChunk, WORLD_CHUNKS } from './worldTopology';

export interface ExplorationStorage {
  getItem(key: string): string | null;
  setItem(key: string, value: string): void;
}

function browserStorage(): ExplorationStorage | null {
  try {
    return typeof localStorage === 'undefined' ? null : localStorage;
  } catch {
    return null;
  }
}

export function parseExploredChunks(raw: string | null): Set<string> {
  const result = new Set<string>();
  if (!raw) return result;
  try {
    const parsed = JSON.parse(raw) as unknown;
    if (!Array.isArray(parsed)) return result;
    for (const value of parsed) {
      if (typeof value !== 'string') continue;
      const [xText, yText, extra] = value.split(',');
      if (extra !== undefined) continue;
      const x = Number(xText);
      const y = Number(yText);
      if (Number.isInteger(x) && Number.isInteger(y) && isPlayableChunk(x, y)) result.add(chunkKey(x, y));
    }
  } catch {
    return new Set<string>();
  }
  return result;
}

export class ExplorationTracker {
  private readonly storage: ExplorationStorage | null;
  private readonly visited = new Set<string>();
  private storageKey = '';
  lastOutdoorPosition: Vec2Like | null = null;

  constructor(storage: ExplorationStorage | null = browserStorage()) {
    this.storage = storage;
  }

  get count(): number {
    return this.visited.size;
  }

  configure(playerId: string, worldSeed: bigint): void {
    const key = `hogsmeade.exploredChunks:${playerId}:${worldSeed.toString()}`;
    if (key === this.storageKey) return;
    this.storageKey = key;
    this.visited.clear();
    this.lastOutdoorPosition = null;
    if (!playerId) return;
    let raw: string | null = null;
    try {
      raw = this.storage?.getItem(key) ?? null;
    } catch {
      raw = null;
    }
    for (const visited of parseExploredChunks(raw)) this.visited.add(visited);
  }

  updatePlayer(position: Vec2Like, interiorId: string): string | null {
    if (interiorId) return null;
    const { chunkX, chunkY } = chunkFromWorld(position.x, position.y);
    if (!isPlayableChunk(chunkX, chunkY)) return null;
    this.lastOutdoorPosition = { x: position.x, y: position.y };
    return this.visitChunk(chunkX, chunkY) ? chunkKey(chunkX, chunkY) : null;
  }

  visitChunk(chunkX: number, chunkY: number): boolean {
    if (!isPlayableChunk(chunkX, chunkY)) return false;
    const key = chunkKey(chunkX, chunkY);
    if (this.visited.has(key)) return false;
    this.visited.add(key);
    this.save();
    return true;
  }

  isExplored(chunkX: number, chunkY: number): boolean {
    return this.visited.has(chunkKey(chunkX, chunkY));
  }

  keys(): string[] {
    return WORLD_CHUNKS
      .filter((chunk) => this.isExplored(chunk.chunkX, chunk.chunkY))
      .map((chunk) => chunkKey(chunk.chunkX, chunk.chunkY));
  }

  private save(): void {
    if (!this.storage || !this.storageKey) return;
    try {
      this.storage.setItem(this.storageKey, JSON.stringify(this.keys()));
    } catch {
      return;
    }
  }
}
