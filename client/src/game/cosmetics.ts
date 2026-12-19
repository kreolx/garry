export interface RobePalette {
  robe: string;
  dark: string;
  light: string;
}

export interface ScarfPalette {
  scarf: string;
  scarfStripe: string;
}

export interface HatPalette {
  hat: string;
  hatLight: string;
}

export const ROBE_COLORS: Record<string, RobePalette> = {
  navy: { robe: '#3b4d75', dark: '#253454', light: '#5b709c' },
  festive_burgundy: { robe: '#7f1d2d', dark: '#4c101b', light: '#a83548' },
  emerald: { robe: '#1f4d3a', dark: '#123024', light: '#357a5e' },
  plum: { robe: '#4c2a5c', dark: '#2e173a', light: '#704385' },
  midnight_snow: { robe: '#1e293b', dark: '#0f172a', light: '#475569' },
};

export const SCARF_COLORS: Record<string, ScarfPalette> = {
  ember: { scarf: '#c2410c', scarfStripe: '#fdba74' },
  gold: { scarf: '#d4a017', scarfStripe: '#fef08a' },
  crimson: { scarf: '#b91c1c', scarfStripe: '#fecaca' },
  frost: { scarf: '#38bdf8', scarfStripe: '#e0f2fe' },
  pine: { scarf: '#166534', scarfStripe: '#bbf7d0' },
};

export const HAT_COLORS: Record<string, HatPalette> = {
  midnight: { hat: '#2c3c60', hatLight: '#5b709c' },
  burgundy: { hat: '#631624', hatLight: '#a83548' },
  forest: { hat: '#173d2d', hatLight: '#357a5e' },
  plum: { hat: '#3b1f4a', hatLight: '#704385' },
  snow: { hat: '#cbd5e1', hatLight: '#f8fafc' },
};

export const DEFAULT_ROBE = 'navy';
export const DEFAULT_SCARF = 'ember';
export const DEFAULT_HAT = 'midnight';

export function normalizeRobeKey(value?: string | null): string {
  if (!value) return DEFAULT_ROBE;
  const key = value.toLowerCase().replace(/^robe_/, '');
  return Object.prototype.hasOwnProperty.call(ROBE_COLORS, key) ? key : DEFAULT_ROBE;
}

export function normalizeScarfKey(value?: string | null): string {
  if (!value) return DEFAULT_SCARF;
  const key = value.toLowerCase().replace(/^scarf_/, '');
  return Object.prototype.hasOwnProperty.call(SCARF_COLORS, key) ? key : DEFAULT_SCARF;
}

export function normalizeHatKey(value?: string | null): string {
  if (!value) return DEFAULT_HAT;
  const key = value.toLowerCase().replace(/^hat_/, '');
  return Object.prototype.hasOwnProperty.call(HAT_COLORS, key) ? key : DEFAULT_HAT;
}

export function getRobeSwatch(value?: string | null): string {
  return ROBE_COLORS[normalizeRobeKey(value)].robe;
}

export function getScarfSwatch(value?: string | null): string {
  return SCARF_COLORS[normalizeScarfKey(value)].scarf;
}

export function getHatSwatch(value?: string | null): string {
  return HAT_COLORS[normalizeHatKey(value)].hat;
}

export type WardrobeSlot = 'robe_color' | 'scarf_color' | 'hat_color';

export const COSMETIC_ITEM_VALUES: Record<string, { slot: string; value: string }> = {
  festive_robe: { slot: 'robe_color', value: 'festive_burgundy' },
  robe_midnight_snow: { slot: 'robe_color', value: 'midnight_snow' },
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
  scarf_frost_knit: { slot: 'accessory_id', value: 'scarf_frost_knit' },
  wand_trail_starlight: { slot: 'wand_trail', value: 'starlight' },
  broom_oak: { slot: 'broom_id', value: 'oak' },
  broom_frost: { slot: 'broom_id', value: 'frost' },
  broom_emerald: { slot: 'broom_id', value: 'emerald' },
  broom_nocturne: { slot: 'broom_id', value: 'nocturne' },
  broom_phoenix: { slot: 'broom_id', value: 'phoenix' },
};

export interface ServerAppearance {
  robeColor?: string | null;
  scarfColor?: string | null;
  hatColor?: string | null;
  accessoryId?: string | null;
  skinId?: string | null;
}

export interface ResolvedAppearance {
  robeColor: string;
  scarfColor: string;
  hatColor: string;
  accessoryId: string;
  skinId: string;
}

export function resolveLocalAppearance(
  equipped: Record<string, string>,
  server: ServerAppearance = {},
): ResolvedAppearance {
  let robeColor = normalizeRobeKey(server.robeColor);
  let scarfColor = normalizeScarfKey(server.scarfColor);
  let hatColor = normalizeHatKey(server.hatColor);

  const robeItem = equipped.robe_color ? COSMETIC_ITEM_VALUES[equipped.robe_color] : undefined;
  if (robeItem?.slot === 'robe_color') {
    robeColor = normalizeRobeKey(robeItem.value);
  }

  const scarfItem = equipped.scarf_color ? COSMETIC_ITEM_VALUES[equipped.scarf_color] : undefined;
  if (scarfItem?.slot === 'scarf_color') {
    scarfColor = normalizeScarfKey(scarfItem.value);
  }

  const hatItem = equipped.hat_color ? COSMETIC_ITEM_VALUES[equipped.hat_color] : undefined;
  if (hatItem?.slot === 'hat_color') {
    hatColor = normalizeHatKey(hatItem.value);
  }

  return {
    robeColor,
    scarfColor,
    hatColor,
    accessoryId: equipped.accessory_id || server.accessoryId || 'none',
    skinId: server.skinId || 'default',
  };
}
