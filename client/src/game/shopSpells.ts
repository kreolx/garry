import { ShopItemKind } from '../generated/game';
import type { ShopItemDto } from '../net/http';

export type ShopSpellCategory = 'joke' | 'damage' | 'healing' | 'protection';
export type ShopSpellCategoryFilter = 'all' | ShopSpellCategory;

const SHOP_SPELL_CATEGORIES: ReadonlySet<string> = new Set<ShopSpellCategory>([
  'joke',
  'damage',
  'healing',
  'protection',
]);

export function getShopSpellCategory(metadataJson: string): ShopSpellCategory | null {
  if (typeof metadataJson !== 'string' || metadataJson.trim() === '') return null;
  let parsed: unknown;
  try {
    parsed = JSON.parse(metadataJson);
  } catch {
    return null;
  }
  if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) return null;
  const category = (parsed as Record<string, unknown>).category;
  if (typeof category !== 'string') return null;
  return SHOP_SPELL_CATEGORIES.has(category) ? (category as ShopSpellCategory) : null;
}

export function filterShopSpells(
  items: ShopItemDto[],
  category: ShopSpellCategoryFilter = 'all',
): ShopItemDto[] {
  return items.filter((item) => {
    if (!item || item.kind !== ShopItemKind.SPELL) return false;
    if (!(typeof item.priceGalleons === 'number' && item.priceGalleons > 0)) return false;
    if (typeof item.priceTickets === 'number' && item.priceTickets > 0) return false;
    if (category !== 'all' && getShopSpellCategory(item.metadataJson) !== category) return false;
    return true;
  });
}
