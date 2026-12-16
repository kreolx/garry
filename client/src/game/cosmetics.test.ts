import { describe, expect, it } from 'vitest';
import {
  COSMETIC_ITEM_VALUES,
  DEFAULT_HAT,
  DEFAULT_ROBE,
  DEFAULT_SCARF,
  HAT_COLORS,
  ROBE_COLORS,
  SCARF_COLORS,
  getHatSwatch,
  getRobeSwatch,
  getScarfSwatch,
  normalizeHatKey,
  normalizeRobeKey,
  normalizeScarfKey,
  resolveLocalAppearance,
} from './cosmetics';
import { resolveLocalRobeColor } from '../settings';

const CSS_HEX_COLOR = /^#[0-9a-f]{6}$/i;

describe('cosmetics palettes and defaults', () => {
  it('exposes the expected robe, scarf and hat palette keys', () => {
    expect(Object.keys(ROBE_COLORS).sort()).toEqual(
      ['emerald', 'festive_burgundy', 'midnight_snow', 'navy', 'plum'],
    );
    expect(Object.keys(SCARF_COLORS).sort()).toEqual(
      ['crimson', 'ember', 'frost', 'gold', 'pine'],
    );
    expect(Object.keys(HAT_COLORS).sort()).toEqual(
      ['burgundy', 'forest', 'midnight', 'plum', 'snow'],
    );
  });

  it('uses navy, ember and midnight as default palette keys', () => {
    expect(DEFAULT_ROBE).toBe('navy');
    expect(DEFAULT_SCARF).toBe('ember');
    expect(DEFAULT_HAT).toBe('midnight');
  });
});

describe('resolveLocalAppearance', () => {
  it('returns default appearance when equipped and server appearance are empty', () => {
    expect(resolveLocalAppearance({}, {})).toEqual({
      robeColor: 'navy',
      scarfColor: 'ember',
      hatColor: 'midnight',
      accessoryId: 'none',
      skinId: 'default',
    });
  });

  it('falls back to defaults when server appearance has empty or unknown values', () => {
    expect(resolveLocalAppearance({}, {
      robeColor: '',
      scarfColor: 'unknown_scarf',
      hatColor: 'unknown_hat',
      accessoryId: '',
      skinId: '',
    })).toEqual({
      robeColor: 'navy',
      scarfColor: 'ember',
      hatColor: 'midnight',
      accessoryId: 'none',
      skinId: 'default',
    });
  });

  it('prioritizes locally equipped robe, scarf and hat cosmetics over server appearance', () => {
    const appearance = resolveLocalAppearance(
      { robe_color: 'festive_robe', scarf_color: 'scarf_gold', hat_color: 'hat_burgundy' },
      { robeColor: 'navy', scarfColor: 'pine', hatColor: 'snow' },
    );

    expect(appearance).toEqual({
      robeColor: 'festive_burgundy',
      scarfColor: 'gold',
      hatColor: 'burgundy',
      accessoryId: 'none',
      skinId: 'default',
    });
  });

  it('resolves each new equipped wardrobe item to its palette key', () => {
    expect(resolveLocalAppearance({ robe_color: 'robe_emerald' }, {}).robeColor).toBe('emerald');
    expect(resolveLocalAppearance({ robe_color: 'robe_plum' }, {}).robeColor).toBe('plum');
    expect(resolveLocalAppearance({ scarf_color: 'scarf_crimson' }, {}).scarfColor).toBe('crimson');
    expect(resolveLocalAppearance({ scarf_color: 'scarf_frost' }, {}).scarfColor).toBe('frost');
    expect(resolveLocalAppearance({ scarf_color: 'scarf_pine' }, {}).scarfColor).toBe('pine');
    expect(resolveLocalAppearance({ hat_color: 'hat_forest' }, {}).hatColor).toBe('forest');
    expect(resolveLocalAppearance({ hat_color: 'hat_plum' }, {}).hatColor).toBe('plum');
    expect(resolveLocalAppearance({ hat_color: 'hat_snow' }, {}).hatColor).toBe('snow');
  });

  it('uses server appearance for slots without locally equipped items', () => {
    const appearance = resolveLocalAppearance(
      { scarf_color: 'scarf_gold' },
      { robeColor: 'midnight_snow', scarfColor: 'ember', hatColor: 'forest', accessoryId: 'scarf_frost_knit' },
    );

    expect(appearance).toEqual({
      robeColor: 'midnight_snow',
      scarfColor: 'gold',
      hatColor: 'forest',
      accessoryId: 'scarf_frost_knit',
      skinId: 'default',
    });
  });

  it('resolves equipped frost-knit scarf accessory', () => {
    expect(resolveLocalAppearance({ accessory_id: 'scarf_frost_knit' }, {}).accessoryId).toBe('scarf_frost_knit');
  });

  it('falls back to server values or defaults when equipped item belongs to another slot', () => {
    const withServer = resolveLocalAppearance(
      { scarf_color: 'festive_robe', robe_color: 'scarf_gold', hat_color: 'robe_emerald' },
      { robeColor: 'plum', scarfColor: 'pine', hatColor: 'snow' },
    );
    expect(withServer).toEqual({
      robeColor: 'plum',
      scarfColor: 'pine',
      hatColor: 'snow',
      accessoryId: 'none',
      skinId: 'default',
    });

    const withDefaults = resolveLocalAppearance(
      { scarf_color: 'festive_robe', robe_color: 'hat_burgundy', hat_color: 'scarf_gold', accessory_id: '' },
      {},
    );
    expect(withDefaults).toEqual({
      robeColor: 'navy',
      scarfColor: 'ember',
      hatColor: 'midnight',
      accessoryId: 'none',
      skinId: 'default',
    });
  });

  it('ignores unknown equipped item ids instead of leaking them into appearance', () => {
    const appearance = resolveLocalAppearance(
      { robe_color: 'robe_unknown', scarf_color: 'scarf_unknown', hat_color: 'hat_unknown' },
      {},
    );

    expect(appearance.robeColor).toBe('navy');
    expect(appearance.scarfColor).toBe('ember');
    expect(appearance.hatColor).toBe('midnight');
  });
});

describe('cosmetic key normalization', () => {
  it('accepts canonical palette keys, casing and item-prefixed keys', () => {
    expect(normalizeRobeKey('emerald')).toBe('emerald');
    expect(normalizeRobeKey('robe_plum')).toBe('plum');
    expect(normalizeRobeKey('robe_midnight_snow')).toBe('midnight_snow');
    expect(normalizeRobeKey('EMERALD')).toBe('emerald');

    expect(normalizeScarfKey('gold')).toBe('gold');
    expect(normalizeScarfKey('scarf_frost')).toBe('frost');
    expect(normalizeScarfKey('PINE')).toBe('pine');

    expect(normalizeHatKey('burgundy')).toBe('burgundy');
    expect(normalizeHatKey('hat_forest')).toBe('forest');
    expect(normalizeHatKey('SNOW')).toBe('snow');
  });

  it('falls back to defaults for unknown, empty or invalid values', () => {
    expect(normalizeRobeKey('unknown')).toBe('navy');
    expect(normalizeRobeKey('robe_unknown')).toBe('navy');
    expect(normalizeRobeKey('scarf_gold')).toBe('navy');
    expect(normalizeRobeKey('')).toBe('navy');

    expect(normalizeScarfKey('scarf_unknown')).toBe('ember');
    expect(normalizeScarfKey('festive_burgundy')).toBe('ember');
    expect(normalizeScarfKey('')).toBe('ember');

    expect(normalizeHatKey('')).toBe('midnight');
    expect(normalizeHatKey('hat_unknown')).toBe('midnight');
    expect(normalizeHatKey('midnight_snow')).toBe('midnight');
  });
});

describe('COSMETIC_ITEM_VALUES', () => {
  it('maps all ten new wardrobe items to their expected slot and value', () => {
    const expected: Record<string, { slot: string; value: string }> = {
      robe_emerald: { slot: 'robe_color', value: 'emerald' },
      robe_plum: { slot: 'robe_color', value: 'plum' },
      scarf_gold: { slot: 'scarf_color', value: 'gold' },
      scarf_crimson: { slot: 'scarf_color', value: 'crimson' },
      scarf_frost: { slot: 'scarf_color', value: 'frost' },
      scarf_pine: { slot: 'scarf_color', value: 'pine' },
      hat_burgundy: { slot: 'hat_color', value: 'burgundy' },
      hat_forest: { slot: 'hat_color', value: 'forest' },
      hat_plum: { slot: 'hat_color', value: 'plum' },
      hat_snow: { slot: 'hat_color', value: 'snow' },
    };

    for (const [itemId, mapping] of Object.entries(expected)) {
      expect(COSMETIC_ITEM_VALUES[itemId]).toEqual(mapping);
    }
  });

  it('maps values to valid palette keys for the corresponding slot', () => {
    expect(ROBE_COLORS[COSMETIC_ITEM_VALUES.robe_emerald.value]).toBeDefined();
    expect(ROBE_COLORS[COSMETIC_ITEM_VALUES.robe_plum.value]).toBeDefined();
    expect(ROBE_COLORS[COSMETIC_ITEM_VALUES.festive_robe.value]).toBeDefined();
    expect(ROBE_COLORS[COSMETIC_ITEM_VALUES.robe_midnight_snow.value]).toBeDefined();

    expect(SCARF_COLORS[COSMETIC_ITEM_VALUES.scarf_gold.value]).toBeDefined();
    expect(SCARF_COLORS[COSMETIC_ITEM_VALUES.scarf_crimson.value]).toBeDefined();
    expect(SCARF_COLORS[COSMETIC_ITEM_VALUES.scarf_frost.value]).toBeDefined();
    expect(SCARF_COLORS[COSMETIC_ITEM_VALUES.scarf_pine.value]).toBeDefined();

    expect(HAT_COLORS[COSMETIC_ITEM_VALUES.hat_burgundy.value]).toBeDefined();
    expect(HAT_COLORS[COSMETIC_ITEM_VALUES.hat_forest.value]).toBeDefined();
    expect(HAT_COLORS[COSMETIC_ITEM_VALUES.hat_plum.value]).toBeDefined();
    expect(HAT_COLORS[COSMETIC_ITEM_VALUES.hat_snow.value]).toBeDefined();
  });

  it('retains legacy robe values and accessory/wand slot mappings', () => {
    expect(COSMETIC_ITEM_VALUES.festive_robe).toEqual({ slot: 'robe_color', value: 'festive_burgundy' });
    expect(COSMETIC_ITEM_VALUES.robe_midnight_snow).toEqual({ slot: 'robe_color', value: 'midnight_snow' });
    expect(COSMETIC_ITEM_VALUES.scarf_frost_knit).toEqual({ slot: 'accessory_id', value: 'scarf_frost_knit' });
    expect(COSMETIC_ITEM_VALUES.wand_trail_starlight).toEqual({ slot: 'wand_trail', value: 'starlight' });
  });
});

describe('cosmetic swatches', () => {
  it('returns expected CSS colors for known keys', () => {
    expect(getRobeSwatch('festive_burgundy')).toBe('#7f1d2d');
    expect(getScarfSwatch('gold')).toBe('#d4a017');
    expect(getHatSwatch('burgundy')).toBe('#631624');
  });

  it('returns CSS hex colors for every palette key', () => {
    for (const key of Object.keys(ROBE_COLORS)) {
      expect(getRobeSwatch(key)).toMatch(CSS_HEX_COLOR);
    }
    for (const key of Object.keys(SCARF_COLORS)) {
      expect(getScarfSwatch(key)).toMatch(CSS_HEX_COLOR);
    }
    for (const key of Object.keys(HAT_COLORS)) {
      expect(getHatSwatch(key)).toMatch(CSS_HEX_COLOR);
    }
  });

  it('falls back to default swatches for unknown or empty keys', () => {
    expect(getRobeSwatch('unknown')).toBe(getRobeSwatch(DEFAULT_ROBE));
    expect(getRobeSwatch('')).toBe(getRobeSwatch(DEFAULT_ROBE));
    expect(getScarfSwatch('unknown')).toBe(getScarfSwatch(DEFAULT_SCARF));
    expect(getScarfSwatch('')).toBe(getScarfSwatch(DEFAULT_SCARF));
    expect(getHatSwatch('unknown')).toBe(getHatSwatch(DEFAULT_HAT));
    expect(getHatSwatch('')).toBe(getHatSwatch(DEFAULT_HAT));

    expect(getRobeSwatch('unknown')).toMatch(CSS_HEX_COLOR);
    expect(getScarfSwatch('unknown')).toMatch(CSS_HEX_COLOR);
    expect(getHatSwatch('unknown')).toMatch(CSS_HEX_COLOR);
  });
});

describe('resolveLocalRobeColor', () => {
  it('maps emerald and plum robes alongside existing festive and midnight robes', () => {
    expect(resolveLocalRobeColor({ robe_color: 'robe_emerald' }, 'navy')).toBe('emerald');
    expect(resolveLocalRobeColor({ robe_color: 'robe_plum' }, 'navy')).toBe('plum');
    expect(resolveLocalRobeColor({ robe_color: 'festive_robe' }, 'navy')).toBe('festive_burgundy');
    expect(resolveLocalRobeColor({ robe_color: 'robe_midnight_snow' }, 'navy')).toBe('midnight_snow');
  });

  it('falls back to server robe color when nothing valid is equipped', () => {
    expect(resolveLocalRobeColor({}, 'navy')).toBe('navy');
    expect(resolveLocalRobeColor({ robe_color: 'unknown_robe' }, 'plum')).toBe('plum');
  });
});
