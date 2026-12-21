import { describe, expect, it } from 'vitest';
import {
  bootHeroContent,
  CONTENT_PRIORITY,
  enemySpriteSheetContent,
  heroSpriteSheetContent,
  resolveContentUrl,
} from './content';

describe('content URLs', () => {
  it('keeps origin-relative paths when CDN is not configured', () => {
    expect(resolveContentUrl('/hero/female/base/down/idle.png')).toBe('/hero/female/base/down/idle.png');
    expect(resolveContentUrl('npc/aline-frost/down/idle.png', '')).toBe('/npc/aline-frost/down/idle.png');
  });

  it('prefixes public content with a normalized CDN base URL', () => {
    expect(resolveContentUrl('/hero/female/base/down/idle.png', 'https://cdn.example.com/')).toBe(
      'https://cdn.example.com/hero/female/base/down/idle.png',
    );
  });
});

describe('prioritized content', () => {
  it('boots with only idle and walk sheets for the current hero appearance', () => {
    const assets = bootHeroContent({ gender: 'male', robeColor: 'plum', hatColor: 'snow' });
    expect(assets).toHaveLength(32);
    expect(new Set(assets.map((asset) => asset.key)).size).toBe(32);
    expect(assets.every((asset) => asset.priority === CONTENT_PRIORITY.localHero)).toBe(true);
    expect(assets.every((asset) => asset.key.startsWith('hero-male-'))).toBe(true);
    expect(assets.some((asset) => asset.key === 'hero-male-robe-plum-left-walk')).toBe(true);
    expect(assets.some((asset) => asset.key === 'hero-male-hat-snow-up-idle')).toBe(true);
    expect(assets.every((asset) => !asset.key.endsWith('-attack') && !asset.key.endsWith('-death'))).toBe(true);
  });

  it('assigns lower priorities to remote heroes and enemies', () => {
    const remote = heroSpriteSheetContent('female', 'robe', 'plum', 'left', 'attack', CONTENT_PRIORITY.remoteHero);
    const enemy = enemySpriteSheetContent('thorn_wolf', 'left', 'idle');
    expect(remote.priority).toBeLessThan(enemy.priority);
    expect(remote.path).toBe('/hero/female/robe/plum/left/attack.png');
    expect(enemy.path).toBe('/enemies/thorn-wolf/left/idle.png');
  });
});
