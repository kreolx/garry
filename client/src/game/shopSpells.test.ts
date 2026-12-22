import { describe, expect, it } from 'vitest';
import { ShopItemKind } from '../generated/game';
import type { ShopItemDto } from '../net/http';
import { filterShopSpells, getShopSpellCategory } from './shopSpells';

function makeItem(overrides: Partial<ShopItemDto> = {}): ShopItemDto {
  return {
    itemId: 'spell_test',
    title: 'Test spell',
    description: '',
    kind: ShopItemKind.SPELL,
    priceGalleons: 10,
    priceTickets: null,
    iconKey: 'icon',
    metadataJson: '{}',
    ...overrides,
  };
}

function spellItem(spellId: string, category: string, overrides: Partial<ShopItemDto> = {}): ShopItemDto {
  return makeItem({
    itemId: `spell_${spellId}`,
    metadataJson: JSON.stringify({ spellId, teacherId: 'village_tricks', biome: 'village', category }),
    ...overrides,
  });
}

describe('getShopSpellCategory', () => {
  it.each(['joke', 'damage', 'healing', 'protection'] as const)('recognizes the "%s" category', (category) => {
    const metadataJson = JSON.stringify({ spellId: 'stupefy', teacherId: 'village_dueling', biome: 'village', category });
    expect(getShopSpellCategory(metadataJson)).toBe(category);
  });

  it('returns null for malformed JSON', () => {
    expect(getShopSpellCategory('{oops')).toBeNull();
    expect(getShopSpellCategory('{"category":')).toBeNull();
  });

  it('returns null for empty metadata', () => {
    expect(getShopSpellCategory('')).toBeNull();
  });

  it('returns null for non-object JSON', () => {
    expect(getShopSpellCategory('null')).toBeNull();
    expect(getShopSpellCategory('42')).toBeNull();
    expect(getShopSpellCategory('"joke"')).toBeNull();
    expect(getShopSpellCategory('[{"category":"joke"}]')).toBeNull();
  });

  it('returns null for unknown or missing category', () => {
    expect(getShopSpellCategory('{}')).toBeNull();
    expect(getShopSpellCategory('{"category":"dark"}')).toBeNull();
    expect(getShopSpellCategory('{"category":"Joke"}')).toBeNull();
    expect(getShopSpellCategory('{"category":5}')).toBeNull();
  });
});

describe('filterShopSpells', () => {
  it('keeps only purchasable galleon-priced spells by default', () => {
    const purchasable = spellItem('stupefy', 'damage');
    const items: ShopItemDto[] = [
      purchasable,
      makeItem({ itemId: 'robe_red', kind: ShopItemKind.COSMETIC, priceTickets: 3 }),
      spellItem('light', 'joke', { priceGalleons: 0 }),
      spellItem('gift', 'joke', { priceGalleons: -5 }),
      spellItem('ticket_spell', 'healing', { priceTickets: 2 }),
    ];

    expect(filterShopSpells(items)).toEqual([purchasable]);
  });

  it('excludes spells with both galleon and ticket prices', () => {
    const items: ShopItemDto[] = [
      spellItem('hybrid', 'protection', { priceGalleons: 10, priceTickets: 1 }),
    ];

    expect(filterShopSpells(items)).toEqual([]);
  });

  it('filters by category when one is requested', () => {
    const jokeA = spellItem('bubbles', 'joke');
    const damage = spellItem('incendio', 'damage');
    const jokeB = spellItem('giggle', 'joke');
    const healing = spellItem('ferula', 'healing');
    const protection = spellItem('protego_maxima', 'protection');
    const items = [jokeA, damage, jokeB, healing, protection];

    expect(filterShopSpells(items, 'joke')).toEqual([jokeA, jokeB]);
    expect(filterShopSpells(items, 'damage')).toEqual([damage]);
    expect(filterShopSpells(items, 'healing')).toEqual([healing]);
    expect(filterShopSpells(items, 'protection')).toEqual([protection]);
  });

  it('preserves input order and does not mutate the input array', () => {
    const first = spellItem('z_last_order', 'joke');
    const second = spellItem('a_first_order', 'joke');
    const third = spellItem('m_middle', 'damage');
    const items = [first, second, third];
    const snapshot = [...items];

    const filtered = filterShopSpells(items, 'joke');

    expect(filtered).toEqual([first, second]);
    expect(filtered).not.toBe(items);
    expect(items).toEqual(snapshot);
    expect(items).toHaveLength(3);
  });

  it('keeps uncategorized spell items when no category filter is requested', () => {
    const noMetadata = makeItem({ itemId: 'spell_plain' });
    const malformed = spellItem('broken', 'joke', { metadataJson: '{broken' });
    const unknown = spellItem('mystery', 'mystery');
    const joke = spellItem('feathers', 'joke');
    const items = [noMetadata, malformed, unknown, joke];

    expect(filterShopSpells(items)).toEqual([noMetadata, malformed, unknown, joke]);
    expect(filterShopSpells(items, 'joke')).toEqual([joke]);
    expect(filterShopSpells(items, 'damage')).toEqual([]);
  });
});
