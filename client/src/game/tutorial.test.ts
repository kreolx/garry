import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { Direction, NpcGender } from '../generated/game';
import { VILLAGE_SPAWN } from './worldTopology';
import {
  GUIDE_NPC,
  GUIDE_ROLE,
  HINTS_SEEN_FLAG,
  TUTORIAL_DONE_FLAG,
  TUTORIAL_STEPS,
  areHintsSeen,
  isTutorialDone,
  markHintsSeen,
  markTutorialDone,
} from './tutorial';

class MemoryStorage {
  readonly values = new Map<string, string>();
  getItem(key: string): string | null {
    return this.values.get(key) ?? null;
  }
  setItem(key: string, value: string): void {
    this.values.set(key, value);
  }
}

describe('tutorial content and flags', () => {
  const originalDescriptor = Object.getOwnPropertyDescriptor(globalThis, 'localStorage');
  let storage: MemoryStorage;

  beforeEach(() => {
    storage = new MemoryStorage();
    Object.defineProperty(globalThis, 'localStorage', {
      value: storage,
      configurable: true,
      writable: true,
    });
  });

  afterEach(() => {
    if (originalDescriptor) {
      Object.defineProperty(globalThis, 'localStorage', originalDescriptor);
    } else {
      delete (globalThis as { localStorage?: unknown }).localStorage;
    }
  });

  it('has exactly four non-empty tutorial steps', () => {
    expect(TUTORIAL_STEPS).toHaveLength(4);
    for (const step of TUTORIAL_STEPS) {
      expect(step.title.trim().length).toBeGreaterThan(0);
      expect(step.text.trim().length).toBeGreaterThan(0);
    }
  });

  it('describes the guide NPC near the village spawn', () => {
    expect(GUIDE_NPC.role).toBe('guide');
    expect(GUIDE_NPC.role).toBe(GUIDE_ROLE);
    expect(GUIDE_NPC.npcId).toBe('npc_tutorial_guide');
    expect(GUIDE_NPC.facing).toBe(Direction.DOWN);
    expect(GUIDE_NPC.gender).toBe(NpcGender.MALE);
    expect(GUIDE_NPC.position).toBeDefined();
    expect(Math.hypot((GUIDE_NPC.position?.x ?? 0) - VILLAGE_SPAWN.x, (GUIDE_NPC.position?.y ?? 0) - VILLAGE_SPAWN.y)).toBeLessThan(200);
  });

  it('round-trips the tutorial and hints flags through localStorage', () => {
    expect(isTutorialDone()).toBe(false);
    expect(areHintsSeen()).toBe(false);

    markTutorialDone();
    expect(isTutorialDone()).toBe(true);
    expect(storage.values.get(TUTORIAL_DONE_FLAG)).toBe('1');

    markHintsSeen();
    expect(areHintsSeen()).toBe(true);
    expect(storage.values.get(HINTS_SEEN_FLAG)).toBe('1');
  });

  it('defaults to not done when localStorage throws', () => {
    Object.defineProperty(globalThis, 'localStorage', {
      value: {
        getItem(): string | null { throw new Error('blocked'); },
        setItem(): void { throw new Error('blocked'); },
      },
      configurable: true,
      writable: true,
    });
    expect(isTutorialDone()).toBe(false);
    expect(areHintsSeen()).toBe(false);
    expect(() => markTutorialDone()).not.toThrow();
    expect(() => markHintsSeen()).not.toThrow();
  });
});
