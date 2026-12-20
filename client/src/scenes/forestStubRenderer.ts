import Phaser from 'phaser';
import { CHUNK_SIZE_PX } from '../config';
import { ATLAS_KEY, type WinterAtlas } from '../art/atlas';
import { chunkKey, chunkOriginPx } from '../game/math';
import { WORLD_GROUND_DEPTH, worldDepth } from '../game/renderDepth';
import {
  forestStubDecor,
  forestStubFrame,
  isForestStubChunk,
  type ForestStubDecorKind,
} from '../game/forestStubs';

const STUB_CULL_MARGIN_PX = 128;
const STUB_GROUND_FRAME = 'tile_snow_deep_0';

type StubVisibleObject = Phaser.GameObjects.GameObject & {
  setVisible(value: boolean): unknown;
};

interface ForestStubChunkView {
  objects: StubVisibleObject[];
}

export class ForestStubRenderer {
  private readonly scene: Phaser.Scene;
  private readonly atlas: WinterAtlas;
  private readonly chunks = new Map<string, ForestStubChunkView>();
  private visible = true;

  constructor(scene: Phaser.Scene, atlas: WinterAtlas) {
    this.scene = scene;
    this.atlas = atlas;
  }

  setVisible(visible: boolean): void {
    if (this.visible === visible) return;
    this.visible = visible;
    for (const view of this.chunks.values()) {
      for (const object of view.objects) {
        object.setVisible(visible);
      }
    }
  }

  sync(centerX: number, centerY: number, viewWidth: number, viewHeight: number): void {
    if (!this.visible) return;
    if (!Number.isFinite(centerX)
      || !Number.isFinite(centerY)
      || !Number.isFinite(viewWidth)
      || !Number.isFinite(viewHeight)
      || viewWidth <= 0
      || viewHeight <= 0) {
      return;
    }

    const halfW = viewWidth / 2 + STUB_CULL_MARGIN_PX;
    const halfH = viewHeight / 2 + STUB_CULL_MARGIN_PX;
    const minChunkX = Math.floor((centerX - halfW) / CHUNK_SIZE_PX);
    const maxChunkX = Math.floor((centerX + halfW) / CHUNK_SIZE_PX);
    const minChunkY = Math.floor((centerY - halfH) / CHUNK_SIZE_PX);
    const maxChunkY = Math.floor((centerY + halfH) / CHUNK_SIZE_PX);

    const desired = new Set<string>();
    for (let chunkY = minChunkY; chunkY <= maxChunkY; chunkY += 1) {
      for (let chunkX = minChunkX; chunkX <= maxChunkX; chunkX += 1) {
        if (!isForestStubChunk(chunkX, chunkY)) continue;
        const key = chunkKey(chunkX, chunkY);
        desired.add(key);
        if (!this.chunks.has(key)) {
          this.chunks.set(key, this.createChunkView(chunkX, chunkY));
        }
      }
    }

    for (const [key, view] of this.chunks) {
      if (desired.has(key)) continue;
      this.destroyChunkView(view);
      this.chunks.delete(key);
    }
  }

  destroy(): void {
    for (const view of this.chunks.values()) {
      this.destroyChunkView(view);
    }
    this.chunks.clear();
  }

  private createChunkView(chunkX: number, chunkY: number): ForestStubChunkView {
    const origin = chunkOriginPx(chunkX, chunkY);
    const objects: StubVisibleObject[] = [];

    const ground = this.scene.add.tileSprite(
      origin.x,
      origin.y,
      CHUNK_SIZE_PX,
      CHUNK_SIZE_PX,
      ATLAS_KEY,
      STUB_GROUND_FRAME,
    )
      .setOrigin(0, 0)
      .setDepth(WORLD_GROUND_DEPTH - 2)
      .setVisible(this.visible);
    objects.push(ground);

    for (const placement of forestStubDecor(chunkX, chunkY)) {
      const frame = this.resolveFrame(forestStubFrame(placement, chunkX, chunkY), placement.kind);
      const image = this.scene.add.image(placement.x, placement.y, ATLAS_KEY, frame)
        .setFlipX(placement.flipX)
        .setVisible(this.visible);
      if (placement.kind === 'fir') {
        image.setOrigin(0.5, 0.96);
      } else {
        image.setOrigin(0.5, 0.85);
      }
      image.setDepth(worldDepth(placement.y));
      objects.push(image);
    }

    return { objects };
  }

  private resolveFrame(frame: string, kind: ForestStubDecorKind): string {
    if (this.atlas.frames.has(frame)) return frame;
    return kind === 'fir' ? 'decor_fir_0' : 'decor_snowdrift_0';
  }

  private destroyChunkView(view: ForestStubChunkView): void {
    for (const object of view.objects) {
      object.destroy();
    }
    view.objects.length = 0;
  }
}
