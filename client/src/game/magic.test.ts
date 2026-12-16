import { describe, expect, it } from 'vitest';
import { MagicState, SpellEffect } from '../generated/game';
import { WorldStore } from './worldStore';

function magicState(): MagicState {
  return MagicState.create({
    activeWandId: 'wand_rowan',
    wands: [
      { itemId: 'wand_rowan', name: 'Рябина', speed: 1, power: 1, duration: 1, owned: true },
      { itemId: 'wand_elder', name: 'Бузина', speed: 2, power: 2, duration: 2, owned: false },
    ],
    spells: [
      { spellId: 'light', name: 'Свет', iconKey: '✨', learned: true, cooldownMs: 700 },
      { spellId: 'snowman', name: 'Снеговик', iconKey: '⛄', learned: true, cooldownMs: 1200 },
      { spellId: 'push', name: 'Толчок', iconKey: '💨', learned: false, cooldownMs: 900 },
    ],
  });
}

describe('magic state', () => {
  it('selects only learned spells and returns to snowballs on empty selection', () => {
    const store = new WorldStore();
    store.setMagic(magicState());

    expect(store.selectSpell('push')).toBe(false);
    expect(store.selectedSpellId).toBe('');
    expect(store.selectSpell('light')).toBe(true);
    expect(store.getSelectedSpell()?.name).toBe('Свет');
    expect(store.getActiveWand()?.itemId).toBe('wand_rowan');
    expect(store.selectSpell('')).toBe(true);
    expect(store.getSelectedSpell()).toBeNull();
  });

  it('clears selection when the server no longer reports the spell as learned', () => {
    const store = new WorldStore();
    store.setMagic(magicState());
    store.selectSpell('light');
    const updated = magicState();
    updated.spells[0].learned = false;

    store.setMagic(updated);

    expect(store.selectedSpellId).toBe('');
    expect(store.getSelectedSpell()).toBeNull();
  });

  it('keeps bounded server-driven spell effects', () => {
    const store = new WorldStore();
    for (let i = 0; i < 130; i += 1) {
      store.addSpellEffect(SpellEffect.create({ effectId: `effect-${i}`, spellId: 'light' }));
    }

    expect(store.spellEffects.size).toBe(128);
    expect(store.spellEffects.has('effect-0')).toBe(false);
    expect(store.spellEffects.has('effect-129')).toBe(true);
  });
});
