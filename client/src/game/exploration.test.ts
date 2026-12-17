import { describe, expect, it } from 'vitest';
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
    expect(Array.from(parseExploredChunks('["0,0","2,0","-1,0","4,0","bad",3]')).sort())
      .toEqual(['0,0', '2,0']);
    expect(parseExploredChunks('not-json').size).toBe(0);
  });

  it('marks only visited outdoor chunks and persists them per player and seed', () => {
    const storage = new MemoryStorage();
    const tracker = new ExplorationTracker(storage);
    tracker.configure('player-a', 77n);

    expect(tracker.updatePlayer({ x: 848, y: 1040 }, '')).toBe('0,0');
    expect(tracker.count).toBe(1);
    expect(tracker.updatePlayer({ x: 2048 + 500, y: 1040 }, '')).toBe('1,0');
    expect(tracker.count).toBe(2);
    expect(tracker.updatePlayer({ x: 2048 + 500, y: 1040 }, '')).toBeNull();
    expect(tracker.updatePlayer({ x: 100, y: 100 }, 'int_city')).toBeNull();
    expect(tracker.lastOutdoorPosition).toEqual({ x: 2548, y: 1040 });

    const restored = new ExplorationTracker(storage);
    restored.configure('player-a', 77n);
    expect(restored.keys()).toEqual(['0,0', '1,0']);
    restored.configure('player-b', 77n);
    expect(restored.count).toBe(0);
  });

  it('loads valid progress and ignores malformed storage data', () => {
    const storage = new MemoryStorage();
    storage.values.set('hogsmeade.exploredChunks:player-a:77', '["0,0","2,0","0,1"]');
    const tracker = new ExplorationTracker(storage);
    tracker.configure('player-a', 77n);
    expect(tracker.count).toBe(2);
    expect(tracker.isExplored(2, 0)).toBe(true);
    expect(tracker.isExplored(1, 0)).toBe(false);
  });
});
