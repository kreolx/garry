import type Phaser from 'phaser';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { CONTENT_PRIORITY, type SpriteSheetContent } from '../game/content';
import { GameContentLoader } from './GameContentLoader';

function content(key: string, priority: number): SpriteSheetContent {
  return {
    key,
    path: `/hero/female/base/down/${key}.png`,
    version: 10,
    frameRate: 7,
    repeat: -1,
    priority,
  };
}

class FakeScene {
  readonly textureKeys = new Set<string>();
  readonly animations = new Set<string>();
  readonly requests: Array<{ key: string; url: string }> = [];
  starts = 0;
  private complete: (() => void) | null = null;

  readonly textures = {
    exists: (key: string) => this.textureKeys.has(key),
  };

  readonly anims = {
    exists: (key: string) => this.animations.has(key),
    generateFrameNumbers: () => [],
    create: ({ key }: { key: string }) => this.animations.add(key),
  };

  readonly load = {
    once: (event: string, listener: () => void) => {
      if (event === 'complete') this.complete = listener;
    },
    off: (event: string, listener: () => void) => {
      if (event === 'complete' && this.complete === listener) this.complete = null;
    },
    spritesheet: (key: string, url: string) => {
      this.requests.push({ key, url });
    },
    start: () => {
      this.starts += 1;
    },
  };

  finish(successfulKeys: readonly string[]): void {
    for (const key of successfulKeys) this.textureKeys.add(key);
    const listener = this.complete;
    this.complete = null;
    listener?.();
  }

  asPhaserScene(): Phaser.Scene {
    return this as unknown as Phaser.Scene;
  }
}

afterEach(() => {
  vi.unstubAllEnvs();
});

describe('GameContentLoader', () => {
  it('deduplicates requests and starts higher priority content first', () => {
    const scene = new FakeScene();
    const loader = new GameContentLoader(scene.asPhaserScene());
    loader.ensure(content('enemy', CONTENT_PRIORITY.enemy));
    loader.ensure(content('npc', CONTENT_PRIORITY.npc));
    loader.ensure(content('remote', CONTENT_PRIORITY.remoteHero));
    loader.ensure(content('local', CONTENT_PRIORITY.localHero));
    loader.ensure(content('local', CONTENT_PRIORITY.localHero));

    expect(scene.requests.map((request) => request.key)).toEqual(['enemy']);
    scene.finish(['enemy']);
    expect(scene.requests.map((request) => request.key)).toEqual(['enemy', 'local', 'remote', 'npc']);
    expect(loader.getDiagnostics()).toEqual({ queued: 0, active: 3, retrying: 0 });
    loader.destroy();
  });

  it('falls back to the origin after a CDN failure without reloading the page', () => {
    vi.stubEnv('VITE_CDN_URL', 'https://cdn.example.com/');
    const scene = new FakeScene();
    const loader = new GameContentLoader(scene.asPhaserScene());
    loader.ensure(content('idle', CONTENT_PRIORITY.localHero));

    expect(scene.requests[0].url).toBe('https://cdn.example.com/hero/female/base/down/idle.png?v=10');
    scene.finish([]);
    expect(scene.requests[1].url).toBe('/hero/female/base/down/idle.png?v=10');
    scene.finish(['idle']);
    expect(scene.anims.exists('idle')).toBe(true);
    expect(loader.getDiagnostics()).toEqual({ queued: 0, active: 0, retrying: 0 });
    loader.destroy();
  });
});
