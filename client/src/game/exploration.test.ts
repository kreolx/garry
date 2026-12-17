import { describe, expect, it } from 'vitest';
import { CHUNK_SIZE_PX } from '../config';
import { ExplorationTracker, parseExploredChunks, type ExplorationStorage } from './exploration';

class MemoryStorage implements ExplorationStorage {
  readonly values = new Map<string, string>();
  getItem(key: string): string | null {
    return this.values.get(key) ?? null;
  }
  setItem(key: string, value: string): void {
    this.values.set(key, value);
  }
}

describe('exploration tracking', () => {
  it('filters invalid and out-of-world persisted entries', () => {
    const parsed = parseExploredChunks('["0,0","4,0","11,2","12,0","0,3","-1,0","bad",3]');
    expect(Array.from(parsed)).toEqual(['0,0', '4,0', '11,2']);
    expect(parseExploredChunks('not-json').size).toBe(0);
  });

  it('marks visited outdoor chunks across rows and regions and persists them per player and seed', () => {
    const storage = new MemoryStorage();
    const tracker = new ExplorationTracker(storage);
    tracker.configure('player-a', 77n);

    expect(tracker.updatePlayer({ x: 848, y: 1040 }, '')).toBe('0,0');
    expect(tracker.count).toBe(1);
    expect(tracker.updatePlayer({ x: CHUNK_SIZE_PX + 500, y: 1040 }, '')).toBe('1,0');
    expect(tracker.count).toBe(2);
    expect(tracker.updatePlayer({ x: CHUNK_SIZE_PX + 500, y: 1040 }, '')).toBeNull();

    expect(tracker.updatePlayer({ x: 100, y: CHUNK_SIZE_PX + 100 }, '')).toBe('0,1');
    expect(tracker.count).toBe(3);
    expect(tracker.updatePlayer({ x: 4 * CHUNK_SIZE_PX + 500, y: 1040 }, '')).toBe('4,0');
    expect(tracker.count).toBe(4);

    expect(tracker.updatePlayer({ x: 12 * CHUNK_SIZE_PX, y: 1040 }, '')).toBeNull();
    expect(tracker.updatePlayer({ x: 100, y: 100 }, 'int_city')).toBeNull();
    expect(tracker.lastOutdoorPosition).toEqual({ x: 4 * CHUNK_SIZE_PX + 500, y: 1040 });

    const expectedKeys = ['0,0', '1,0', '0,1', '4,0'];
    expect(tracker.keys()).toEqual(expectedKeys);
    expect(JSON.parse(storage.values.get('hogsmeade.exploredChunks:player-a:77') ?? '[]')).toEqual(expectedKeys);

    const restored = new ExplorationTracker(storage);
    restored.configure('player-a', 77n);
    expect(restored.count).toBe(4);
    expect(restored.keys()).toEqual(expectedKeys);
    restored.configure('player-b', 77n);
    expect(restored.count).toBe(0);
  });

  it('loads valid progress and ignores malformed storage data', () => {
    const storage = new MemoryStorage();
    storage.values.set('hogsmeade.exploredChunks:player-a:77', '["0,0","2,0","0,1","12,0","bad"]');
    storage.values.set('hogsmeade.exploredChunks:player-b:77', '{broken');
    const tracker = new ExplorationTracker(storage);
    tracker.configure('player-a', 77n);
    expect(tracker.count).toBe(3);
    expect(tracker.keys()).toEqual(['0,0', '2,0', '0,1']);
    expect(tracker.isExplored(0, 0)).toBe(true);
    expect(tracker.isExplored(2, 0)).toBe(true);
    expect(tracker.isExplored(0, 1)).toBe(true);
    expect(tracker.isExplored(1, 0)).toBe(false);
    expect(tracker.isExplored(12, 0)).toBe(false);

    tracker.configure('player-b', 77n);
    expect(tracker.count).toBe(0);
  });
});
