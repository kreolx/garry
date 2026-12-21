import type { NpcDescriptor } from '../generated/game';
import { normalizeHatKey, normalizeRobeKey } from './cosmetics';
import {
  resolveEnemyDefinition,
  enemyTextureKey,
  type EnemyAction,
  type EnemyDirection,
} from './enemies';
import {
  HERO_ANIMATION_SETTINGS,
  HERO_DIRECTIONS,
  heroAssetPath,
  heroTextureKey,
  normalizeHeroGender,
  normalizeHeroWand,
  type HeroAction,
  type HeroDirection,
  type HeroGender,
  type HeroLayer,
} from './hero';
import { npcAssetPath, npcDirection, npcModelForId, npcModelTextureKey } from './npcs';

export const CONTENT_PRIORITY = {
  localHero: 0,
  remoteHero: 10,
  npc: 20,
  enemy: 30,
} as const;

export interface SpriteSheetContent {
  key: string;
  path: string;
  version: number;
  frameRate: number;
  repeat: number;
  priority: number;
}

export interface BootProfile {
  gender?: 'female' | 'male' | null;
  robeColor?: string | null;
  hatColor?: string | null;
}

export function resolveContentUrl(path: string, cdnBaseUrl?: string): string {
  const normalizedPath = path.startsWith('/') ? path : `/${path}`;
  const base = cdnBaseUrl?.trim().replace(/\/+$/, '') ?? '';
  return base ? `${base}${normalizedPath}` : normalizedPath;
}

export function contentUrl(path: string): string {
  return resolveContentUrl(path, import.meta.env.VITE_CDN_URL);
}

export async function fetchContent(path: string): Promise<Response> {
  const primaryUrl = contentUrl(path);
  if (primaryUrl !== path) {
    try {
      const response = await fetch(primaryUrl);
      if (response.ok) return response;
    } catch {
      // Fall back to the application origin below.
    }
  }
  return fetch(path);
}

export function heroSpriteSheetContent(
  gender: HeroGender,
  layer: HeroLayer,
  variant: string,
  direction: HeroDirection,
  action: HeroAction,
  priority: number,
): SpriteSheetContent {
  const animation = HERO_ANIMATION_SETTINGS[action];
  return {
    key: heroTextureKey(gender, layer, variant, direction, action),
    path: heroAssetPath(gender, layer, variant, direction, action),
    version: 10,
    frameRate: animation.frameRate,
    repeat: animation.repeat,
    priority,
  };
}

export function npcSpriteSheetContent(npc: Pick<NpcDescriptor, 'npcId' | 'facing' | 'dialogueId' | 'gender'>): SpriteSheetContent {
  const model = npcModelForId(npc.npcId, npc.dialogueId, npc.gender);
  const direction = npcDirection(npc.facing);
  return {
    key: npcModelTextureKey(model, direction),
    path: npcAssetPath(model, direction),
    version: 1,
    frameRate: 6,
    repeat: -1,
    priority: CONTENT_PRIORITY.npc,
  };
}

export function enemySpriteSheetContent(
  kind: string,
  direction: EnemyDirection,
  action: EnemyAction,
): SpriteSheetContent {
  const definition = resolveEnemyDefinition(kind);
  const animation = {
    idle: { frameRate: 7, repeat: -1 },
    walk: { frameRate: 10, repeat: -1 },
    attack: { frameRate: 11, repeat: 0 },
    death: { frameRate: 7, repeat: 0 },
  }[action];
  return {
    key: enemyTextureKey(kind, direction, action),
    path: `/enemies/${definition.assetSlug}/${direction}/${action}.png`,
    version: definition.version,
    frameRate: animation.frameRate,
    repeat: animation.repeat,
    priority: CONTENT_PRIORITY.enemy,
  };
}

export function bootHeroContent(profile: BootProfile = {}): SpriteSheetContent[] {
  const gender = normalizeHeroGender(profile.gender);
  const robe = normalizeRobeKey(profile.robeColor);
  const hat = normalizeHatKey(profile.hatColor);
  const wand = normalizeHeroWand(null);
  const layers: Array<{ layer: HeroLayer; variant: string }> = [
    { layer: 'base', variant: 'base' },
    { layer: 'robe', variant: robe },
    { layer: 'hat', variant: hat },
    { layer: 'wand', variant: wand },
  ];
  const assets: SpriteSheetContent[] = [];
  for (const { layer, variant } of layers) {
    for (const direction of HERO_DIRECTIONS) {
      for (const action of ['idle', 'walk'] as const) {
        assets.push(heroSpriteSheetContent(
          gender,
          layer,
          variant,
          direction,
          action,
          CONTENT_PRIORITY.localHero,
        ));
      }
    }
  }
  return assets;
}
