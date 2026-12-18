import Phaser from 'phaser';
import { WORLD_OVERLAY_DEPTH } from '../game/renderDepth';
import type { ClientSettings } from '../settings';

export const TWILIGHT_BACKGROUND_COLOR = '#172235';

const GRADE_TEXTURE_KEY = 'twilight-grade-texture';
const FOG_TEXTURE_KEY = 'twilight-fog-texture';
const GRADE_TEXTURE_WIDTH = 64;
const GRADE_TEXTURE_HEIGHT = 128;
const FOG_TEXTURE_SIZE = 128;

// Above all world entities/glows (max ~1,001,000), below clear tile (OVERLAY-1),
// aim ring (OVERLAY) and snowfall flakes (FLAKE).
const GRADE_DEPTH = WORLD_OVERLAY_DEPTH - 5;
const FOG_FAR_DEPTH = WORLD_OVERLAY_DEPTH - 4;
const FOG_NEAR_DEPTH = WORLD_OVERLAY_DEPTH - 3;

const FOG_FAR_ALPHA = 0.14;
const FOG_LOW_ALPHA = 0.11;
const FOG_NEAR_ALPHA = 0.075;
const FOG_FAR_TILE_SCALE = 2.6;
const FOG_NEAR_TILE_SCALE = 1.55;
// Tile texture pixels per second (scaled on screen by the TileSprite tileScale).
const FOG_FAR_DRIFT_X = 3.2;
const FOG_FAR_DRIFT_Y = 0.6;
const FOG_NEAR_DRIFT_X = 8.5;
const FOG_NEAR_DRIFT_Y = 1.6;

const FOG_BLOBS: ReadonlyArray<{ x: number; y: number; radius: number; alpha: number }> = [
  { x: 36, y: 38, radius: 32, alpha: 0.5 },
  { x: 92, y: 32, radius: 26, alpha: 0.42 },
  { x: 34, y: 92, radius: 28, alpha: 0.46 },
  { x: 92, y: 94, radius: 30, alpha: 0.5 },
  { x: 64, y: 64, radius: 30, alpha: 0.34 },
];

export interface ScreenSpaceTransform {
  /** Local x for an origin-(0,0) object with scrollFactor(0). */
  x: number;
  /** Local y for an origin-(0,0) object with scrollFactor(0). */
  y: number;
  /** Sanitized viewport width used for the transform. */
  viewportWidth: number;
  viewportHeight: number;
  /** Sanitized camera zoom used for the transform. */
  zoom: number;
  /** Required overlay display dimensions in local units. */
  displayWidth: number;
  displayHeight: number;
  /** Uniform object scale for objects with an explicit local size (fog TileSprites). */
  scale: number;
}

export interface AtmosphereObjectDiagnostics {
  x: number;
  y: number;
  width: number;
  height: number;
  displayWidth: number;
  displayHeight: number;
  scaleX: number;
  scaleY: number;
  visible: boolean;
}

export interface AtmosphereDiagnostics {
  overlay: AtmosphereObjectDiagnostics | null;
  fogFar: AtmosphereObjectDiagnostics | null;
  fogNear: AtmosphereObjectDiagnostics | null;
}

/**
 * Computes the local position, display size and inverse scale needed for a
 * scrollFactor(0), origin-(0,0) object to cover the camera viewport exactly
 * while the camera zoom is z.
 *
 * A scrollFactor(0) object is mapped around the camera origin in pixels:
 *   screen = originPx + z * (local - originPx)
 * Setting local = originPx - originPx / z and local size = viewport / z gives
 * screen bounds [0, viewportWidth] x [0, viewportHeight].
 */
export function computeScreenSpaceTransform(
  viewportWidth: number,
  viewportHeight: number,
  zoom: number,
  originX = 0.5,
  originY = 0.5,
): ScreenSpaceTransform {
  const width = Number.isFinite(viewportWidth) && viewportWidth > 0 ? viewportWidth : 1;
  const height = Number.isFinite(viewportHeight) && viewportHeight > 0 ? viewportHeight : 1;
  const safeZoom = Number.isFinite(zoom) && zoom > 1e-6 ? zoom : 1;
  const safeOriginX = Number.isFinite(originX) ? originX : 0.5;
  const safeOriginY = Number.isFinite(originY) ? originY : 0.5;
  const originPxX = safeOriginX * width;
  const originPxY = safeOriginY * height;
  const displayWidth = width / safeZoom;
  const displayHeight = height / safeZoom;
  return {
    x: originPxX - originPxX / safeZoom,
    y: originPxY - originPxY / safeZoom,
    viewportWidth: width,
    viewportHeight: height,
    zoom: safeZoom,
    displayWidth,
    displayHeight,
    scale: 1 / safeZoom,
  };
}

function snapshotObject(
  object: Phaser.GameObjects.Image | Phaser.GameObjects.TileSprite | null,
): AtmosphereObjectDiagnostics | null {
  if (!object) return null;
  return {
    x: object.x,
    y: object.y,
    width: object.width,
    height: object.height,
    displayWidth: object.displayWidth,
    displayHeight: object.displayHeight,
    scaleX: object.scaleX,
    scaleY: object.scaleY,
    visible: object.visible,
  };
}

/**
 * Screen-space twilight color grade + two cheap drifting fog TileSprites.
 * Only 1 image + 2 TileSprites and 2 small procedural textures; hidden indoors.
 */
export class TwilightAtmosphere {
  private readonly scene: Phaser.Scene;
  private readonly getSettings: () => ClientSettings;
  private overlay: Phaser.GameObjects.Image | null = null;
  private fogFar: Phaser.GameObjects.TileSprite | null = null;
  private fogNear: Phaser.GameObjects.TileSprite | null = null;
  private lowQuality = false;
  private destroyed = false;
  private lastTransform: ScreenSpaceTransform | null = null;

  constructor(scene: Phaser.Scene, getSettings: () => ClientSettings) {
    this.scene = scene;
    this.getSettings = getSettings;
    this.createGradeTexture();
    this.createFogTexture();

    this.overlay = scene.add.image(0, 0, GRADE_TEXTURE_KEY)
      .setOrigin(0, 0)
      .setScrollFactor(0)
      .setDepth(GRADE_DEPTH)
      .setVisible(false);

    this.fogFar = scene.add.tileSprite(0, 0, FOG_TEXTURE_SIZE, FOG_TEXTURE_SIZE, FOG_TEXTURE_KEY)
      .setOrigin(0, 0)
      .setScrollFactor(0)
      .setDepth(FOG_FAR_DEPTH)
      .setAlpha(FOG_FAR_ALPHA)
      .setTileScale(FOG_FAR_TILE_SCALE)
      .setVisible(false);

    this.fogNear = scene.add.tileSprite(0, 0, FOG_TEXTURE_SIZE, FOG_TEXTURE_SIZE, FOG_TEXTURE_KEY)
      .setOrigin(0, 0)
      .setScrollFactor(0)
      .setDepth(FOG_NEAR_DEPTH)
      .setAlpha(FOG_NEAR_ALPHA)
      .setTileScale(FOG_NEAR_TILE_SCALE)
      .setVisible(false);

    this.lowQuality = getSettings().quality === 'low';
    this.applyQuality(this.lowQuality);
  }

  resize(width: number, height: number): void {
    if (this.destroyed) return;
    this.syncTransform(width, height);
  }

  getDiagnostics(): AtmosphereDiagnostics {
    return {
      overlay: snapshotObject(this.overlay),
      fogFar: snapshotObject(this.fogFar),
      fogNear: snapshotObject(this.fogNear),
    };
  }

  update(timeMs: number, dtSeconds: number, indoors: boolean): void {
    void timeMs;
    if (this.destroyed) return;
    this.syncTransform();
    const settings = this.getSettings();
    const low = settings.quality === 'low';
    if (low !== this.lowQuality) {
      this.lowQuality = low;
      this.applyQuality(low);
    }

    const visible = !indoors;
    if (this.overlay) {
      if (this.overlay.visible !== visible) this.overlay.setVisible(visible);
    }
    const farVisible = visible;
    if (this.fogFar && this.fogFar.visible !== farVisible) this.fogFar.setVisible(farVisible);
    const nearVisible = visible && !low;
    if (this.fogNear && this.fogNear.visible !== nearVisible) this.fogNear.setVisible(nearVisible);

    if (!visible || settings.reducedMotion) return;
    // Canvas TileSprite re-rasterizes its full-screen fill canvas whenever the
    // tile position changes, so keep fog static on the Canvas fallback renderer.
    if (this.scene.game?.renderer?.type === Phaser.CANVAS) return;
    const dt = Math.min(0.1, Math.max(0, dtSeconds));
    if (dt <= 0) return;

    const far = this.fogFar;
    if (far) {
      far.tilePositionX += FOG_FAR_DRIFT_X * dt;
      far.tilePositionY += FOG_FAR_DRIFT_Y * dt;
    }
    const near = this.fogNear;
    if (near && !low) {
      near.tilePositionX += FOG_NEAR_DRIFT_X * dt;
      near.tilePositionY += FOG_NEAR_DRIFT_Y * dt;
    }
  }

  destroy(): void {
    if (this.destroyed) return;
    this.destroyed = true;
    this.overlay?.destroy();
    this.overlay = null;
    this.fogFar?.destroy();
    this.fogFar = null;
    this.fogNear?.destroy();
    this.fogNear = null;
    this.removeTexture(GRADE_TEXTURE_KEY);
    this.removeTexture(FOG_TEXTURE_KEY);
  }

  private syncTransform(widthOverride?: number, heightOverride?: number): void {
    const camera = this.scene.cameras?.main;
    const width = widthOverride ?? camera?.width ?? this.scene.scale?.gameSize?.width ?? 0;
    const height = heightOverride ?? camera?.height ?? this.scene.scale?.gameSize?.height ?? 0;
    const transform = computeScreenSpaceTransform(
      width,
      height,
      camera?.zoom ?? 1,
      camera?.originX ?? 0.5,
      camera?.originY ?? 0.5,
    );
    if (this.lastTransform && isSameTransform(this.lastTransform, transform)) return;
    this.lastTransform = transform;

    const overlay = this.overlay;
    if (overlay) {
      overlay.setPosition(transform.x, transform.y);
      overlay.setDisplaySize(transform.displayWidth, transform.displayHeight);
    }

    const fogFar = this.fogFar;
    if (fogFar) {
      if (fogFar.width !== transform.viewportWidth || fogFar.height !== transform.viewportHeight) {
        fogFar.setSize(transform.viewportWidth, transform.viewportHeight);
      }
      fogFar.setPosition(transform.x, transform.y);
      fogFar.setScale(transform.scale);
    }

    const fogNear = this.fogNear;
    if (fogNear) {
      if (fogNear.width !== transform.viewportWidth || fogNear.height !== transform.viewportHeight) {
        fogNear.setSize(transform.viewportWidth, transform.viewportHeight);
      }
      fogNear.setPosition(transform.x, transform.y);
      fogNear.setScale(transform.scale);
    }
  }

  private applyQuality(low: boolean): void {
    this.fogFar?.setAlpha(low ? FOG_LOW_ALPHA : FOG_FAR_ALPHA);
    if (this.fogNear) {
      this.fogNear.setVisible(false);
    }
  }

  private removeTexture(key: string): void {
    const textures = this.scene.textures;
    if (!textures) return;
    if (textures.exists(key)) textures.remove(key);
  }

  private createGradeTexture(): void {
    const textures = this.scene.textures;
    if (textures.exists(GRADE_TEXTURE_KEY)) textures.remove(GRADE_TEXTURE_KEY);
    const texture = textures.createCanvas(GRADE_TEXTURE_KEY, GRADE_TEXTURE_WIDTH, GRADE_TEXTURE_HEIGHT);
    if (!texture) return;
    const ctx = texture.context;
    ctx.clearRect(0, 0, GRADE_TEXTURE_WIDTH, GRADE_TEXTURE_HEIGHT);
    const gradient = ctx.createLinearGradient(0, 0, 0, GRADE_TEXTURE_HEIGHT);
    // Baked alpha keeps the grade to a single normal-blend draw call.
    gradient.addColorStop(0, 'rgba(20, 26, 64, 0.42)');
    gradient.addColorStop(0.38, 'rgba(52, 48, 104, 0.36)');
    gradient.addColorStop(0.72, 'rgba(86, 64, 112, 0.32)');
    gradient.addColorStop(1, 'rgba(116, 82, 128, 0.28)');
    ctx.fillStyle = gradient;
    ctx.fillRect(0, 0, GRADE_TEXTURE_WIDTH, GRADE_TEXTURE_HEIGHT);
    texture.refresh();
    texture.setFilter(Phaser.Textures.FilterMode.LINEAR);
  }

  private createFogTexture(): void {
    const textures = this.scene.textures;
    if (textures.exists(FOG_TEXTURE_KEY)) textures.remove(FOG_TEXTURE_KEY);
    const texture = textures.createCanvas(FOG_TEXTURE_KEY, FOG_TEXTURE_SIZE, FOG_TEXTURE_SIZE);
    if (!texture) return;
    const ctx = texture.context;
    ctx.clearRect(0, 0, FOG_TEXTURE_SIZE, FOG_TEXTURE_SIZE);
    ctx.imageSmoothingEnabled = true;
    ctx.globalCompositeOperation = 'lighter';
    for (const blob of FOG_BLOBS) {
      const gradient = ctx.createRadialGradient(blob.x, blob.y, 0, blob.x, blob.y, blob.radius);
      gradient.addColorStop(0, `rgba(206, 220, 242, ${blob.alpha})`);
      gradient.addColorStop(0.45, `rgba(198, 212, 238, ${blob.alpha * 0.62})`);
      gradient.addColorStop(0.78, `rgba(190, 206, 235, ${blob.alpha * 0.2})`);
      gradient.addColorStop(1, 'rgba(188, 204, 234, 0)');
      ctx.fillStyle = gradient;
      ctx.beginPath();
      ctx.arc(blob.x, blob.y, blob.radius, 0, Math.PI * 2);
      ctx.fill();
    }
    ctx.globalCompositeOperation = 'source-over';
    texture.refresh();
    texture.setFilter(Phaser.Textures.FilterMode.LINEAR);
    texture.setWrap(Phaser.Textures.WrapMode.REPEAT, Phaser.Textures.WrapMode.REPEAT);
  }
}

function isSameTransform(a: ScreenSpaceTransform, b: ScreenSpaceTransform): boolean {
  const epsilon = 1e-6;
  return Math.abs(a.x - b.x) <= epsilon
    && Math.abs(a.y - b.y) <= epsilon
    && Math.abs(a.viewportWidth - b.viewportWidth) <= epsilon
    && Math.abs(a.viewportHeight - b.viewportHeight) <= epsilon
    && Math.abs(a.zoom - b.zoom) <= epsilon
    && Math.abs(a.displayWidth - b.displayWidth) <= epsilon
    && Math.abs(a.displayHeight - b.displayHeight) <= epsilon
    && Math.abs(a.scale - b.scale) <= epsilon;
}
