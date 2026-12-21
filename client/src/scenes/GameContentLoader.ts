import type Phaser from 'phaser';
import { contentUrl, type SpriteSheetContent } from '../game/content';

const LOAD_BATCH_SIZE = 8;
const MAX_RETRY_DELAY_MS = 30_000;

interface QueuedContent extends SpriteSheetContent {
  order: number;
  originOnly: boolean;
}

interface RetryState {
  attempts: number;
  notBefore: number;
  originOnly: boolean;
}

export class GameContentLoader {
  private readonly scene: Phaser.Scene;
  private readonly queued = new Map<string, QueuedContent>();
  private readonly active = new Map<string, QueuedContent>();
  private readonly retries = new Map<string, RetryState>();
  private order = 0;
  private loading = false;
  private destroyed = false;
  private batchComplete: (() => void) | null = null;

  constructor(scene: Phaser.Scene) {
    this.scene = scene;
  }

  ensure(content: SpriteSheetContent): void {
    if (this.destroyed || this.scene.anims.exists(content.key)) return;
    const existing = this.queued.get(content.key) ?? this.active.get(content.key);
    if (existing) {
      existing.priority = Math.min(existing.priority, content.priority);
      return;
    }
    const retry = this.retries.get(content.key);
    if (retry && performance.now() < retry.notBefore) return;
    this.queued.set(content.key, {
      ...content,
      order: ++this.order,
      originOnly: retry?.originOnly ?? false,
    });
    this.pump();
  }

  getDiagnostics(): { queued: number; active: number; retrying: number } {
    return {
      queued: this.queued.size,
      active: this.active.size,
      retrying: this.retries.size,
    };
  }

  destroy(): void {
    this.destroyed = true;
    this.queued.clear();
    this.active.clear();
    this.retries.clear();
    if (this.batchComplete) {
      this.scene.load.off('complete', this.batchComplete);
      this.batchComplete = null;
    }
  }

  private pump(): void {
    if (this.loading || this.destroyed || this.queued.size === 0) return;
    const batch = [...this.queued.values()]
      .sort((a, b) => a.priority - b.priority || a.order - b.order)
      .slice(0, LOAD_BATCH_SIZE);
    this.loading = true;
    for (const content of batch) {
      this.queued.delete(content.key);
      this.active.set(content.key, content);
    }

    this.batchComplete = () => this.finishBatch();
    this.scene.load.once('complete', this.batchComplete);
    for (const content of batch) {
      const baseUrl = content.originOnly ? content.path : contentUrl(content.path);
      this.scene.load.spritesheet(
        content.key,
        `${baseUrl}?v=${content.version}`,
        { frameWidth: 96, frameHeight: 96 },
      );
    }
    this.scene.load.start();
  }

  private finishBatch(): void {
    this.batchComplete = null;
    if (this.destroyed) return;

    for (const content of this.active.values()) {
      if (this.scene.textures.exists(content.key)) {
        this.createAnimation(content);
        this.retries.delete(content.key);
        continue;
      }

      if (!content.originOnly && contentUrl(content.path) !== content.path) {
        content.originOnly = true;
        this.queued.set(content.key, content);
        continue;
      }

      const attempts = (this.retries.get(content.key)?.attempts ?? 0) + 1;
      this.retries.set(content.key, {
        attempts,
        notBefore: performance.now() + Math.min(MAX_RETRY_DELAY_MS, 1_000 * 2 ** Math.min(attempts - 1, 5)),
        originOnly: content.originOnly,
      });
    }
    this.active.clear();
    this.loading = false;
    this.pump();
  }

  private createAnimation(content: SpriteSheetContent): void {
    if (this.scene.anims.exists(content.key)) return;
    this.scene.anims.create({
      key: content.key,
      frames: this.scene.anims.generateFrameNumbers(content.key, { start: 0, end: 7 }),
      frameRate: content.frameRate,
      repeat: content.repeat,
    });
  }
}
