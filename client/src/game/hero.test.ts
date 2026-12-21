import { describe, expect, it } from 'vitest';
import { existsSync, readFileSync } from 'node:fs';
import path from 'node:path';
import { ATLAS_KEY } from '../art/atlas';
import {
  HERO_BROOMS,
  HERO_DIRECTIONS,
  hasLoadedHeroTexture,
  heroAssetPath,
  heroActionsForLayer,
  heroLayerVariants,
  heroTextureKey,
  normalizeHeroBroom,
  normalizeHeroWand,
  resolveHeroAction,
} from './hero';

describe('hero assets', () => {
  it('keeps every equipment layer independent', () => {
    expect(heroTextureKey('female', 'base', 'base', 'down', 'idle')).toBe('hero-female-base-down-idle');
    expect(heroTextureKey('female', 'robe', 'plum', 'left', 'walk')).toBe('hero-female-robe-plum-left-walk');
    expect(heroAssetPath('female', 'hat', 'snow', 'up', 'broom')).toBe('/hero/female/hat/snow/up/broom.png');
    expect(heroAssetPath('male', 'wand', 'elder', 'right', 'attack')).toBe('/hero/male/wand/elder/right/attack.png');
  });

  it('maps active wand ids to generated variants', () => {
    expect(normalizeHeroWand('wand_elder')).toBe('elder');
    expect(normalizeHeroWand('missing')).toBe('rowan');
    expect(normalizeHeroWand(null)).toBe('rowan');
    expect(normalizeHeroBroom('broom_frost')).toBe('frost');
    expect(normalizeHeroBroom('')).toBe('');
    expect(normalizeHeroBroom('unknown')).toBe('');
  });

  it('selects death, broom, attack, walk and idle with explicit priority', () => {
    expect(resolveHeroAction(0, true, true, true)).toBe('death');
    expect(resolveHeroAction(100, true, true, true)).toBe('broom');
    expect(resolveHeroAction(100, false, true, true)).toBe('attack');
    expect(resolveHeroAction(100, false, false, true)).toBe('walk');
    expect(resolveHeroAction(100, false, false, false)).toBe('idle');
  });

  it('recognizes loaded hero textures for both genders and every layer', () => {
    const keys = [
      heroTextureKey('female', 'base', 'base', 'down', 'idle'),
      heroTextureKey('male', 'base', 'base', 'up', 'walk'),
      heroTextureKey('female', 'robe', 'plum', 'left', 'idle'),
      heroTextureKey('male', 'robe', 'navy', 'right', 'walk'),
      heroTextureKey('female', 'hat', 'snow', 'up', 'idle'),
      heroTextureKey('male', 'hat', 'midnight', 'down', 'walk'),
      heroTextureKey('female', 'wand', 'rowan', 'left', 'idle'),
      heroTextureKey('male', 'wand', 'elder', 'right', 'attack'),
      heroTextureKey('female', 'broom', 'frost', 'up', 'broom'),
      heroTextureKey('male', 'broom', 'oak', 'down', 'broom'),
    ];
    for (const key of keys) {
      expect(hasLoadedHeroTexture(key), key).toBe(true);
    }
  });

  it('rejects the procedural atlas, empty and missing textures as loaded hero textures', () => {
    expect(hasLoadedHeroTexture(ATLAS_KEY)).toBe(false);
    expect(hasLoadedHeroTexture('')).toBe(false);
    expect(hasLoadedHeroTexture('__MISSING')).toBe(false);
  });

  it('suppresses procedural fallback while another hero sheet is pending', () => {
    const currentTexture = heroTextureKey('female', 'base', 'base', 'down', 'idle');
    const requestedAttackKey = heroTextureKey('female', 'base', 'base', 'down', 'attack');
    const attackSheetReady = false;

    // Mirrors WorldScene: when the desired animation is absent, only fall back
    // if the sprite does not already display a real loaded hero texture.
    const shouldFallback = !attackSheetReady && !hasLoadedHeroTexture(currentTexture);
    expect(requestedAttackKey).toBe('hero-female-base-down-attack');
    expect(shouldFallback).toBe(false);
    expect(!attackSheetReady && !hasLoadedHeroTexture(ATLAS_KEY)).toBe(true);
  });

  it('ships eight aligned frames for both models and every equipment variant', () => {
    for (const gender of ['female', 'male'] as const) {
      for (const layer of ['base', 'robe', 'hat', 'wand', 'broom'] as const) {
        for (const variant of heroLayerVariants(layer)) {
          for (const direction of HERO_DIRECTIONS) {
            for (const action of heroActionsForLayer(layer)) {
              const url = heroAssetPath(gender, layer, variant, direction, action);
              const file = path.resolve('public', url.slice(1));
              expect(existsSync(file), file).toBe(true);
              const png = readFileSync(file);
              expect(png.readUInt32BE(16), file).toBe(96 * 8);
              expect(png.readUInt32BE(20), file).toBe(96);
            }
          }
        }
      }
    }
  });

  it('ships PixelLab icons for all five shop brooms', () => {
    for (const broom of HERO_BROOMS) {
      const file = path.resolve('public', 'icons', 'brooms', `broom_${broom}.png`);
      expect(existsSync(file), file).toBe(true);
      const png = readFileSync(file);
      expect(png.readUInt32BE(16), file).toBe(64);
      expect(png.readUInt32BE(20), file).toBe(64);
    }
  });
});
