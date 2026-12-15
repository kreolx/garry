import { describe, expect, it } from 'vitest';
import { parseCosmeticSlot, resolveLocalRobeColor } from './settings';

describe('cosmetic appearance helpers', () => {
  it('resolves locally equipped robe cosmetics and falls back to server appearance', () => {
    expect(resolveLocalRobeColor({}, 'navy')).toBe('navy');
    expect(resolveLocalRobeColor({ robe_color: 'festive_robe' }, 'navy')).toBe('festive_burgundy');
    expect(resolveLocalRobeColor({ robe_color: 'robe_midnight_snow' }, 'navy')).toBe('midnight_snow');
    expect(resolveLocalRobeColor({ robe_color: 'unknown_robe' }, 'plum')).toBe('plum');
  });

  it('parses cosmetic slot metadata safely', () => {
    expect(parseCosmeticSlot('{"slot":"accessory_id","value":"scarf_frost_knit"}')).toBe('accessory_id');
    expect(parseCosmeticSlot('{"slot":"robe_color","value":"midnight_snow"}')).toBe('robe_color');
    expect(parseCosmeticSlot('{"value":"no-slot"}')).toBeNull();
    expect(parseCosmeticSlot('{"slot":"  "}')).toBeNull();
    expect(parseCosmeticSlot('not-json')).toBeNull();
  });
});
