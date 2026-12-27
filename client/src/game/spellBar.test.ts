import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { MagicState } from '../generated/game';
import { WorldStore } from './worldStore';

function createMemoryStorage(): Storage {
  const data = new Map<string, string>();
  return {
    get length(): number {
      return data.size;
    },
    clear(): void {
      data.clear();
    },
    getItem(key: string): string | null {
      return data.has(key) ? data.get(key) ?? null : null;
    },
    key(index: number): string | null {
      return Array.from(data.keys())[index] ?? null;
    },
    removeItem(key: string): void {
      data.delete(key);
    },
    setItem(key: string, value: string): void {
      data.set(key, String(value));
    },
  };
}

function magicState(): MagicState {
  return MagicState.create({
    activeWandId: 'wand_rowan',
    spells: [
      { spellId: 'light', name: 'Свет', iconKey: '✨', learned: true, cooldownMs: 700 },
      { spellId: 'snowman', name: 'Снеговик', iconKey: '⛄', learned: true, cooldownMs: 1200 },
      { spellId: 'push', name: 'Толчок', iconKey: '💨', learned: false, cooldownMs: 900 },
      { spellId: 'heal', name: 'Лечение', iconKey: '💚', learned: true, cooldownMs: 1000 },
      { spellId: 'shield', name: 'Щит', iconKey: '🛡️', learned: true, cooldownMs: 1100 },
      { spellId: 'spark', name: 'Искра', iconKey: '⚡', learned: true, cooldownMs: 600 },
      { spellId: 'toad', name: 'Жаба', iconKey: '🐸', learned: true, cooldownMs: 800 },
      { spellId: 'extra', name: 'Лишнее', iconKey: '🌟', learned: true, cooldownMs: 800 },
    ],
  });
}

function createStore(): WorldStore {
  const store = new WorldStore();
  store.playerId = 'test';
  return store;
}

describe('spell bar', () => {
  beforeEach(() => {
    vi.stubGlobal('localStorage', createMemoryStorage());
  });

  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('auto-fills learned spells in catalog order up to six slots', () => {
    const store = createStore();
    store.loadSpellBar(magicState());

    expect(store.spellBar).toEqual(['light', 'snowman', 'heal', 'shield', 'spark', 'toad']);
    expect(localStorage.getItem('hogsmeade.spellBar.test')).toBe(JSON.stringify(store.spellBar));
  });

  it('fills slots from setMagic when playerId is set', () => {
    const store = createStore();
    store.setMagic(magicState());

    expect(store.spellBar).toEqual(['light', 'snowman', 'heal', 'shield', 'spark', 'toad']);
  });

  it('validates saved bar entries against learned spells', () => {
    const storage = createMemoryStorage();
    storage.setItem(
      'hogsmeade.spellBar.test',
      JSON.stringify(['push', 'missing', 'snowman', '', 'heal', 'push']),
    );
    vi.stubGlobal('localStorage', storage);
    const store = createStore();
    store.loadSpellBar(magicState());

    expect(store.spellBar).toEqual(['', '', 'snowman', '', 'heal', '']);
  });

  it('adds a spell to the first empty slot and rejects when full or not learned', () => {
    const store = createStore();
    store.loadSpellBar(magicState());
    store.clearBarSlot(1);
    store.clearBarSlot(4);

    expect(store.addSpellToBar('push')).toBe(false);
    expect(store.addSpellToBar('extra')).toBe(true);
    expect(store.spellBar[1]).toBe('extra');
    expect(store.addSpellToBar('toad')).toBe(true);
    expect(store.spellBar[4]).toBe('toad');
    expect(store.spellBar.includes('')).toBe(false);
    expect(store.addSpellToBar('extra')).toBe(false);
  });

  it('sets and clears slots with validation and index clamping', () => {
    const store = createStore();
    store.loadSpellBar(magicState());

    store.setBarSlot(0, 'heal');
    expect(store.spellBar[0]).toBe('heal');
    store.setBarSlot(0, 'push');
    expect(store.spellBar[0]).toBe('heal');
    store.setBarSlot(0, 'missing');
    expect(store.spellBar[0]).toBe('heal');
    store.setBarSlot(99, 'spark');
    expect(store.spellBar[store.SPELL_BAR_SIZE - 1]).toBe('spark');

    store.clearBarSlot(2);
    expect(store.spellBar[2]).toBe('');
    store.setBarSlot(-5, 'toad');
    expect(store.spellBar[0]).toBe('toad');
  });

  it('moves slots for reordering', () => {
    const store = createStore();
    store.loadSpellBar(magicState());

    store.moveBarSlot(0, 2);
    expect(store.spellBar).toEqual(['snowman', 'heal', 'light', 'shield', 'spark', 'toad']);
    store.moveBarSlot(5, 1);
    expect(store.spellBar).toEqual(['snowman', 'toad', 'heal', 'light', 'shield', 'spark']);
  });

  it('selects the spell in a bar slot and emits spell-bar updates', () => {
    const store = createStore();
    const events: string[][] = [];
    store.on('spell-bar', ({ spellBar }) => events.push(spellBar));
    store.setMagic(magicState());

    store.selectBarSlot(1);
    expect(store.selectedSpellId).toBe('snowman');

    store.clearBarSlot(1);
    expect(events.length).toBe(2);
    expect(events[1][1]).toBe('');

    store.selectBarSlot(1);
    expect(store.selectedSpellId).toBe('');
  });

  it('persists mutations to localStorage', () => {
    const store = createStore();
    store.loadSpellBar(magicState());
    store.moveBarSlot(0, 1);
    store.clearBarSlot(5);

    expect(localStorage.getItem('hogsmeade.spellBar.test')).toBe(JSON.stringify(store.spellBar));
  });

  describe('account copy', () => {
    const saved = ['heal', '', 'light', 'push', '', ''];
    const applied = ['heal', '', 'light', '', '', ''];

    it('prefers the account bar whether it arrives before or after magic state', () => {
      localStorage.setItem('hogsmeade.spellBar.test', JSON.stringify(['toad']));
      const before = createStore();
      before.applyAccountSpellBar(saved);
      before.loadSpellBar(magicState());
      expect(before.spellBar).toEqual(applied);

      const after = createStore();
      const edits: string[][] = [];
      after.on('spell-bar-edited', ({ spellBar }) => edits.push(spellBar));
      after.loadSpellBar(magicState());
      after.applyAccountSpellBar(saved);
      expect(after.spellBar).toEqual(applied);
      expect(edits).toEqual([]);
    });

    it('does not overwrite an edit made before the account bar arrived', () => {
      const store = createStore();
      store.loadSpellBar(magicState());
      store.clearBarSlot(0);
      const edited = [...store.spellBar];
      store.applyAccountSpellBar(saved);
      expect(store.spellBar).toEqual(edited);
    });

    it.each(['before', 'after'])('uploads a bar saved earlier in this browser once (account answer %s magic)', (order) => {
      localStorage.setItem('hogsmeade.spellBar.test', JSON.stringify(['toad']));
      const store = createStore();
      const edits: string[][] = [];
      store.on('spell-bar-edited', ({ spellBar }) => edits.push(spellBar));
      if (order === 'before') store.applyAccountSpellBar(null);
      store.loadSpellBar(magicState());
      if (order === 'after') store.applyAccountSpellBar(null);
      store.applyAccountSpellBar(null);
      expect(edits).toEqual([['toad', '', '', '', '', '']]);
    });

    it('does not leak the bar into the next account after logout', () => {
      const store = createStore();
      store.applyAccountSpellBar(saved);
      store.loadSpellBar(magicState());
      store.resetSpellBar();
      store.playerId = 'other';
      store.loadSpellBar(magicState());
      expect(store.spellBar).toEqual(['light', 'snowman', 'heal', 'shield', 'spark', 'toad']);
    });
  });
});
