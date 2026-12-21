export type HeroGender = 'female' | 'male';
export type HeroDirection = 'left' | 'right' | 'up' | 'down';
export type HeroAction = 'idle' | 'walk' | 'attack' | 'death' | 'broom';
export type HeroLayer = 'base' | 'robe' | 'hat' | 'wand' | 'broom';

export const HERO_DIRECTIONS = ['left', 'right', 'up', 'down'] as const;
export const HERO_ACTIONS = ['idle', 'walk', 'attack', 'death', 'broom'] as const;
export const HERO_ROBES = ['navy', 'festive_burgundy', 'emerald', 'plum', 'midnight_snow'] as const;
export const HERO_HATS = ['midnight', 'burgundy', 'forest', 'plum', 'snow'] as const;
export const HERO_WANDS = ['rowan', 'willow', 'holly', 'yew', 'elder'] as const;
export const HERO_BROOMS = ['oak', 'frost', 'emerald', 'nocturne', 'phoenix'] as const;

export const HERO_ANIMATION_SETTINGS = {
  idle: { frameRate: 7, repeat: -1 },
  walk: { frameRate: 10, repeat: -1 },
  attack: { frameRate: 12, repeat: 0 },
  death: { frameRate: 7, repeat: 0 },
  broom: { frameRate: 8, repeat: -1 },
} as const;

export function normalizeHeroWand(value?: string | null): string {
  const key = (value || 'wand_rowan').toLowerCase().replace(/^wand_/, '');
  return (HERO_WANDS as readonly string[]).includes(key) ? key : 'rowan';
}

export function normalizeHeroGender(value?: string | null): HeroGender {
  return value === 'male' ? 'male' : 'female';
}

export function normalizeHeroBroom(value?: string | null): string {
  const key = (value || '').toLowerCase().replace(/^broom_/, '');
  return (HERO_BROOMS as readonly string[]).includes(key) ? key : '';
}

export function resolveHeroAction(
  healthCurrent: number,
  broomActive: boolean,
  attackActive: boolean,
  moving: boolean,
): HeroAction {
  if (healthCurrent <= 0) return 'death';
  if (broomActive) return 'broom';
  if (attackActive) return 'attack';
  return moving ? 'walk' : 'idle';
}

export function heroTextureKey(
  gender: HeroGender,
  layer: HeroLayer,
  variant: string,
  direction: HeroDirection,
  action: HeroAction,
): string {
  const suffix = layer === 'base' ? '' : `-${variant}`;
  return `hero-${gender}-${layer}${suffix}-${direction}-${action}`;
}

export function hasLoadedHeroTexture(textureKey: string): boolean {
  return textureKey.startsWith('hero-');
}

export function heroAssetPath(
  gender: HeroGender,
  layer: HeroLayer,
  variant: string,
  direction: HeroDirection,
  action: HeroAction,
): string {
  const layerPath = layer === 'base' ? 'base' : `${layer}/${variant}`;
  return `/hero/${gender}/${layerPath}/${direction}/${action}.png`;
}

export function heroLayerVariants(layer: HeroLayer): readonly string[] {
  switch (layer) {
    case 'robe': return HERO_ROBES;
    case 'hat': return HERO_HATS;
    case 'wand': return HERO_WANDS;
    case 'broom': return HERO_BROOMS;
    default: return ['base'];
  }
}

export function heroActionsForLayer(layer: HeroLayer): readonly HeroAction[] {
  return layer === 'broom' ? ['broom'] : HERO_ACTIONS;
}
