import { describe, expect, it, vi } from 'vitest';
import { MagicState, ManaState } from '../generated/game';
import { estimateMana, spellManaCost } from './mana';
import { WorldStore } from './worldStore';

describe('estimateMana', () => {
  it('returns the authoritative current when no time has passed', () => {
    expect(estimateMana(42, 100, 10, 0)).toBe(42);
  });

  it('adds regeneration proportional to max and elapsed minutes', () => {
    // 100 max, 10%/мин → 10 маны за минуту.
    expect(estimateMana(50, 100, 10, 60_000)).toBe(60);
    expect(estimateMana(50, 100, 10, 30_000)).toBe(55);
    expect(estimateMana(0, 200, 5, 60_000)).toBe(10);
  });

  it('clamps the estimate to max mana', () => {
    expect(estimateMana(95, 100, 10, 10 * 60_000)).toBe(100);
    expect(estimateMana(120, 100, 10, 0)).toBe(100);
  });

  it('never goes below zero and handles degenerate max', () => {
    expect(estimateMana(-5, 100, 10, 0)).toBe(0);
    expect(estimateMana(5, 0, 10, 60_000)).toBe(0);
    expect(estimateMana(5, -10, 10, 60_000)).toBe(0);
  });

  it('treats negative elapsed time as zero', () => {
    expect(estimateMana(42, 100, 10, -5000)).toBe(42);
  });

  it('contains non-finite input values', () => {
    expect(estimateMana(Number.NaN, 100, 10, 60_000)).toBe(10);
    expect(estimateMana(40, 100, Number.NaN, 60_000)).toBe(40);
    expect(estimateMana(40, 100, 10, Number.NaN)).toBe(40);
    expect(estimateMana(40, Number.POSITIVE_INFINITY, 10, 60_000)).toBe(0);
  });
});

describe('spellManaCost', () => {
  it('uses the base cost without a wand', () => {
    expect(spellManaCost({ manaCost: 5 }, null)).toBe(5);
  });

  it('applies the active wand multiplier with ceiling', () => {
    expect(spellManaCost({ manaCost: 5 }, { manaCostMultiplier: 0.5 })).toBe(3);
    expect(spellManaCost({ manaCost: 4 }, { manaCostMultiplier: 1.5 })).toBe(6);
  });

  it('returns zero for free spells and never drops below 1 otherwise', () => {
    expect(spellManaCost({ manaCost: 0 }, null)).toBe(0);
    expect(spellManaCost({ manaCost: 1 }, { manaCostMultiplier: 0.2 })).toBe(1);
  });

  it('treats a zero multiplier as a neutral wand', () => {
    expect(spellManaCost({ manaCost: 5 }, { manaCostMultiplier: 0 })).toBe(5);
  });
});

describe('worldStore mana', () => {
  it('stores mana state, records receive time and emits the mana event', () => {
    const store = new WorldStore();
    const listener = vi.fn();
    store.on('mana', listener);
    const state = ManaState.create({ currentMana: 40, maxMana: 100, regenerationPercentPerMinute: 10 });

    store.setMana(state, 5000);

    expect(store.mana).toBe(state);
    expect(store.manaUpdatedAtMs).toBe(5000);
    expect(listener).toHaveBeenCalledTimes(1);
    expect(listener).toHaveBeenCalledWith(state);
  });

  it('adopts mana from MagicState without an extra request', () => {
    const store = new WorldStore();
    const listener = vi.fn();
    store.on('mana', listener);
    const magic = MagicState.create({
      activeWandId: 'wand_rowan',
      wands: [{ itemId: 'wand_rowan', name: 'Рябина', speed: 1, power: 1, duration: 1, owned: true }],
      spells: [],
      mana: { currentMana: 25, maxMana: 100, regenerationPercentPerMinute: 10 },
    });

    store.setMagic(magic);

    expect(store.mana?.currentMana).toBe(25);
    expect(listener).toHaveBeenCalledTimes(1);
  });

  it('keeps previous mana when a MagicState carries none', () => {
    const store = new WorldStore();
    store.setMana(ManaState.create({ currentMana: 10, maxMana: 100, regenerationPercentPerMinute: 10 }), 1000);
    store.setMagic(MagicState.create({ activeWandId: '', wands: [], spells: [] }));

    expect(store.mana?.currentMana).toBe(10);
  });

  it('interpolates the displayed mana without touching the stored current', () => {
    const store = new WorldStore();
    store.setMana(
      ManaState.create({ currentMana: 50, maxMana: 100, regenerationPercentPerMinute: 10 }),
      10_000,
    );

    const view = store.getManaView(10_000 + 60_000);

    expect(view).not.toBeNull();
    expect(view!.currentMana).toBe(60);
    expect(view!.maxMana).toBe(100);
    expect(store.mana!.currentMana).toBe(50);
  });

  it('resets the estimate when a newer server state arrives', () => {
    const store = new WorldStore();
    store.setMana(
      ManaState.create({ currentMana: 50, maxMana: 100, regenerationPercentPerMinute: 10 }),
      10_000,
    );
    // Сервер списал ману за заклинание и прислал новое состояние позже.
    store.setMana(
      ManaState.create({ currentMana: 35, maxMana: 100, regenerationPercentPerMinute: 10 }),
      70_000,
    );

    const view = store.getManaView(70_000);

    expect(view!.currentMana).toBe(35);
  });

  it('returns null view when no mana state was received yet', () => {
    const store = new WorldStore();
    expect(store.getManaView(1000)).toBeNull();
  });
});
