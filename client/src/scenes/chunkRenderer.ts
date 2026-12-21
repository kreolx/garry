import Phaser from 'phaser';
import {
  BuildingStyle,
  ChunkDescriptor,
  DecorInstance,
  Direction,
  DoorDescriptor,
  NpcDescriptor,
  RoadKind,
  SnowTileState,
} from '../generated/game';
import {
  CHUNK_SIZE_PX,
  CHUNK_SIZE_TILES,
  ROAD_END_TILE_EXCLUSIVE,
  ROAD_START_TILE,
  ROAD_WIDTH_TILES,
  TILE_SIZE_PX,
} from '../config';
import type { CachedChunk, SnowTileRef } from '../game/chunkCache';
import { chunkOriginPx, getBaseSnowState, hash2D, parseChunkKey, rectOrZero, tileOrZero, vec2OrZero } from '../game/math';
import { npcSpriteSheetContent } from '../game/content';
import { npcDirection, npcTextureKey } from '../game/npcs';
import { WORLD_GROUND_DEPTH, worldDepth } from '../game/renderDepth';
import { ATLAS_KEY, WinterAtlas } from '../art/atlas';
import { getOrCreateBuildingVisual } from '../art/buildings';
import { ClientSettings } from '../settings';
import { GameContentLoader } from './GameContentLoader';

export const SUBTILE_TILES = 16;
export const SUBTILE_PX = SUBTILE_TILES * TILE_SIZE_PX;
export const SUBTILES_PER_SIDE = CHUNK_SIZE_TILES / SUBTILE_TILES;
export const SUBTILE_COUNT = SUBTILES_PER_SIDE * SUBTILES_PER_SIDE;
export const FRAME_BUDGET_MS = 4;

// Small row band per step (4 × 16 = 64 tiles) so even a single step stays well below FRAME_BUDGET_MS.
const SUBTILE_STEP_ROWS = 4;
const PLACEHOLDER_SNOW_FRAME = 'tile_snow_deep_0';
const PLACEHOLDER_ROAD_COLOR = 0x5c6b80;

interface GroundSubtile {
  readonly index: number;
  readonly sx: number;
  readonly sy: number;
  readonly textureKey: string;
  texture: Phaser.Textures.CanvasTexture | null;
  image: Phaser.GameObjects.Image | null;
  /** Rows (0..SUBTILE_TILES) drawn into the current canvas since the last bake/repaint started. */
  paintedRows: number;
  /** True once the subtile has completed at least one full bake and GPU upload. */
  ready: boolean;
}

interface DecorTask {
  kind: 'building' | 'door' | 'decor';
  index: number;
}

export interface AnimatedDecor {
  kind: 'carousel' | 'ferris_wheel';
  sprite: Phaser.GameObjects.Image;
  rotor?: Phaser.GameObjects.Image;
  baseAngle: number;
  phase: number;
  baseScale: number;
  baseAlpha: number;
}

export interface GlowAnimation {
  image: Phaser.GameObjects.Image;
  baseAlpha: number;
  baseScale: number;
  phase: number;
  /** Angular speed in radians per millisecond. */
  speed: number;
  minAlpha: number;
  /** Relative scale variation applied around midpoint (e.g. 0.15 = ±7.5%). */
  pulseScale: number;
}

export interface FestiveEmitter {
  x: number;
  y: number;
  kind: 'fountain' | 'tree' | 'ride' | 'rink' | 'stall' | 'lamp';
  phase: number;
}

interface BuildingLightLike {
  x: number;
  y: number;
  scale: number;
  phase: number;
  frame?: string;
}

export interface OutdoorChunkView {
  key: string;
  chunkX: number;
  chunkY: number;
  active: boolean;
  entry: CachedChunk | null;
  descriptor: ChunkDescriptor | null;
  subtiles: GroundSubtile[];
  pendingSubtiles: Set<number>;
  bakingSubtile: GroundSubtile | null;
  groundComplete: boolean;
  placeholderObjects: Phaser.GameObjects.GameObject[];
  objects: Phaser.GameObjects.GameObject[];
  glows: Phaser.GameObjects.Image[];
  glowAnimations: GlowAnimation[];
  animatedDecor: AnimatedDecor[];
  festiveEmitters: FestiveEmitter[];
  chimneys: Array<{ x: number; y: number }>;
  decorTasks: DecorTask[];
  decorCursor: number;
  pathTiles: Set<number>;
  snowVersion: number;
  lastUsedAt: number;
  nowUnixMs: number;
}

export interface NpcView {
  npcId: string;
  descriptor: NpcDescriptor;
  sprite: Phaser.GameObjects.Sprite;
  label: Phaser.GameObjects.Text;
  interiorId: string;
}

export function createNpcView(
  scene: Phaser.Scene,
  npc: NpcDescriptor,
  atlas: WinterAtlas,
  interiorId: string,
  content: GameContentLoader,
): NpcView {
  const pos = vec2OrZero(npc.position);
  const direction = npcDirection(npc.facing);
  const sprite = scene.add.sprite(pos.x, pos.y, ATLAS_KEY, `char_body_navy_${direction}_idle`)
    .setOrigin(0.5, 0.82)
    .setScale(0.75)
    .setDepth(worldDepth(pos.y));
  const label = scene.add.text(pos.x, pos.y - 66, npc.displayName, {
    fontFamily: 'system-ui, sans-serif',
    fontSize: '10px',
    color: '#fde68a',
    stroke: '#0f172a',
    strokeThickness: 3,
  }).setOrigin(0.5, 1).setDepth(worldDepth(pos.y, 1));
  const view = { npcId: npc.npcId, descriptor: npc, sprite, label, interiorId };
  refreshNpcView(scene, view, content);
  void atlas;
  return view;
}

export function refreshNpcView(scene: Phaser.Scene, view: NpcView, content: GameContentLoader): void {
  const animationKey = npcAnimationKey(view.descriptor);
  content.ensure(npcSpriteSheetContent(view.descriptor));
  if (scene.anims.exists(animationKey)) {
    if (view.sprite.anims.currentAnim?.key !== animationKey) view.sprite.play(animationKey);
    return;
  }
  const direction = npcDirection(view.descriptor.facing);
  const frame = `char_body_navy_${direction}_idle`;
  if (view.sprite.texture.key !== ATLAS_KEY || view.sprite.frame.name !== frame) {
    view.sprite.stop();
    view.sprite.setTexture(ATLAS_KEY, frame);
  }
}

export function npcAnimationKey(npc: Pick<NpcDescriptor, 'npcId' | 'facing' | 'dialogueId' | 'gender'>): string {
  return npcTextureKey(npc.npcId, npcDirection(npc.facing), npc.dialogueId, npc.gender);
}

export function destroyNpcView(scene: Phaser.Scene, view: NpcView): void {
  view.sprite.destroy();
  view.label.destroy();
  void scene;
}

export class OutdoorRenderer {
  private readonly scene: Phaser.Scene;
  private readonly atlas: WinterAtlas;
  private readonly views = new Map<string, OutdoorChunkView>();
  private readonly evictionQueue = new Map<string, OutdoorChunkView>();
  private readonly retiredObjects: Phaser.GameObjects.GameObject[] = [];
  private readonly retiredTextures: string[] = [];
  private readonly retiredTextureKeys = new Set<string>();
  private readonly workViews: OutdoorChunkView[] = [];
  private readonly maxViews: number;
  private settings: ClientSettings;
  private visible = true;
  private lruCounter = 0;

  constructor(scene: Phaser.Scene, atlas: WinterAtlas, settings: ClientSettings) {
    this.scene = scene;
    this.atlas = atlas;
    this.settings = settings;
    this.maxViews = settings.quality === 'low' ? 7 : 11;
  }

  setSettings(settings: ClientSettings): void {
    this.settings = settings;
    for (const view of this.views.values()) {
      const showGlows = this.visible && view.active && settings.quality === 'high';
      for (const glow of view.glows) {
        glow.setVisible(showGlows);
      }
    }
  }

  get activeViews(): ReadonlyMap<string, OutdoorChunkView> {
    return this.views;
  }

  setVisible(visible: boolean): void {
    this.visible = visible;
    for (const view of this.views.values()) {
      this.applyViewVisibility(view);
    }
  }

  update(nowMs: number, focusX: number, focusY: number): void {
    const deadline = performance.now() + FRAME_BUDGET_MS;
    this.processDisposals(deadline);

    const safeFocusX = Number.isFinite(focusX) ? focusX : 0;
    const safeFocusY = Number.isFinite(focusY) ? focusY : 0;

    // Animate active visible views every frame, even when no baking/decor work is pending.
    this.animateViews(nowMs, safeFocusX, safeFocusY);

    // Never bake canvases or spawn decor while indoors/hidden; resume on setVisible(true).
    if (!this.visible) return;

    this.workViews.length = 0;
    for (const view of this.views.values()) {
      if (!view.active || !view.entry) continue;
      if (view.pendingSubtiles.size === 0 && view.decorCursor >= view.decorTasks.length) continue;
      this.workViews.push(view);
    }
    if (this.workViews.length === 0) return;

    this.workViews.sort((a, b) => {
      const adx = a.chunkX * CHUNK_SIZE_PX + CHUNK_SIZE_PX / 2 - safeFocusX;
      const ady = a.chunkY * CHUNK_SIZE_PX + CHUNK_SIZE_PX / 2 - safeFocusY;
      const bdx = b.chunkX * CHUNK_SIZE_PX + CHUNK_SIZE_PX / 2 - safeFocusX;
      const bdy = b.chunkY * CHUNK_SIZE_PX + CHUNK_SIZE_PX / 2 - safeFocusY;
      return (adx * adx + ady * ady) - (bdx * bdx + bdy * bdy);
    });

    let didWork = false;
    for (const view of this.workViews) {
      while (view.decorCursor < view.decorTasks.length) {
        const task = view.decorTasks[view.decorCursor];
        if (task.kind === 'decor') break;
        if (didWork && performance.now() >= deadline) return;
        view.decorCursor += 1;
        this.runDecorTask(view, task);
        didWork = true;
      }
    }

    for (const view of this.workViews) {
      if (!view.active || !view.entry) continue;

      while (view.pendingSubtiles.size > 0) {
        if (didWork && performance.now() >= deadline) return;
        const subtile = this.pickNextSubtile(view, safeFocusX, safeFocusY);
        if (!subtile) break;
        this.stepSubtileBake(view, subtile);
        didWork = true;
      }

      while (view.decorCursor < view.decorTasks.length) {
        if (didWork && performance.now() >= deadline) return;
        const task = view.decorTasks[view.decorCursor];
        view.decorCursor += 1;
        this.runDecorTask(view, task);
        didWork = true;
      }

      if (didWork && performance.now() >= deadline) return;
    }
  }

  private animateViews(nowMs: number, focusX: number, focusY: number): void {
    if (!this.visible) return;
    const time = Number.isFinite(nowMs) ? nowMs : 0;
    const reduced = this.settings.reducedMotion;
    const range = CHUNK_SIZE_PX * 2;

    for (const view of this.views.values()) {
      if (!view.active) continue;
      if (view.animatedDecor.length === 0 && view.glowAnimations.length === 0) continue;
      const centerX = view.chunkX * CHUNK_SIZE_PX + CHUNK_SIZE_PX / 2;
      const centerY = view.chunkY * CHUNK_SIZE_PX + CHUNK_SIZE_PX / 2;
      if (Math.abs(centerX - focusX) > range || Math.abs(centerY - focusY) > range) continue;

      for (const anim of view.animatedDecor) {
        if (reduced) {
          anim.sprite.setAngle(anim.baseAngle).setScale(anim.baseScale).setAlpha(anim.baseAlpha);
          continue;
        }
        const speed = anim.kind === 'carousel' ? 0.012 : 0.0143;
        const angle = ((anim.baseAngle + anim.phase + time * speed) % 360 + 360) % 360;
        anim.sprite.setAngle(angle);
      }

      for (const glow of view.glowAnimations) {
        if (reduced) {
          glow.image.setAlpha(glow.baseAlpha).setScale(glow.baseScale);
          continue;
        }
        const wave = 0.5 + 0.5 * Math.sin(time * glow.speed + glow.phase);
        glow.image.setAlpha(glow.minAlpha + (glow.baseAlpha - glow.minAlpha) * wave);
        glow.image.setScale(glow.baseScale * (1 + glow.pulseScale * (wave - 0.5)));
      }
    }
  }

  syncChunks(
    entries: readonly CachedChunk[],
    desiredKeys: ReadonlySet<string>,
    nowUnixMs: number,
  ): void {
    const entriesByKey = new Map<string, CachedChunk>();
    for (let i = 0; i < entries.length; i += 1) {
      entriesByKey.set(entries[i].key, entries[i]);
    }

    for (const key of desiredKeys) {
      let view = this.views.get(key);
      if (!view) {
        view = this.evictionQueue.get(key);
        if (view) {
          this.evictionQueue.delete(key);
        } else {
          const { chunkX, chunkY } = parseChunkKey(key);
          view = this.createPlaceholderView(key, chunkX, chunkY, nowUnixMs);
        }
        this.views.set(key, view);
      }

      view.lastUsedAt = ++this.lruCounter;
      view.nowUnixMs = nowUnixMs;

      const entry = entriesByKey.get(key);
      if (entry) {
        this.attachEntry(view, entry, nowUnixMs);
      }

      if (!view.active) {
        view.active = true;
        this.applyViewVisibility(view);
      }
    }

    for (const view of this.views.values()) {
      if (!desiredKeys.has(view.key) && view.active) {
        view.active = false;
        this.applyViewVisibility(view);
      }
    }

    this.queueLruEvictions();
  }

  refreshChunkSnow(entry: CachedChunk, nowUnixMs: number, dirtyTiles?: readonly SnowTileRef[]): void {
    const view = this.views.get(entry.key);
    if (!view || !view.active) return;

    view.nowUnixMs = nowUnixMs;
    view.entry = entry;
    view.descriptor = entry.descriptor;

    if (dirtyTiles && dirtyTiles.length === 0) {
      view.snowVersion = entry.version;
      return;
    }

    if (!dirtyTiles) {
      this.scheduleSnowRepaint(view, entry, nowUnixMs);
      return;
    }

    const seed = Number(entry.descriptor.worldSeed & 0x7fffffffn);
    const atlasCanvas = this.atlas.texture.canvas;
    const frames = this.atlas.frames;
    let touchedMask = 0;

    for (let i = 0; i < dirtyTiles.length; i += 1) {
      const { localX, localY } = dirtyTiles[i];
      if (localX < 0 || localX >= CHUNK_SIZE_TILES || localY < 0 || localY >= CHUNK_SIZE_TILES) continue;

      const sx = Math.floor(localX / SUBTILE_TILES);
      const sy = Math.floor(localY / SUBTILE_TILES);
      const index = sy * SUBTILES_PER_SIDE + sx;
      const subtile = view.subtiles[index];
      if (!subtile || !subtile.texture) continue;

      const rowInSubtile = localY - sy * SUBTILE_TILES;
      // Rows not yet painted by an active/queued bake will read the updated snowByTile when drawn.
      if (view.pendingSubtiles.has(index) && rowInSubtile >= subtile.paintedRows) continue;

      this.drawGroundTile(
        subtile.texture.context,
        atlasCanvas,
        frames,
        entry,
        localX,
        localY,
        seed,
        nowUnixMs,
        sx * SUBTILE_TILES,
        sy * SUBTILE_TILES,
        view.pathTiles,
      );
      if (subtile.ready) {
        touchedMask |= (1 << index);
      }
    }

    for (let index = 0; index < SUBTILE_COUNT; index += 1) {
      if ((touchedMask & (1 << index)) === 0) continue;
      const subtile = view.subtiles[index];
      if (!subtile.texture) continue;
      this.drawSubtileApproachMats(subtile.texture.context, entry.descriptor, subtile.sx, subtile.sy);
      subtile.texture.refresh();
    }
    view.snowVersion = entry.version;
  }

  private createPlaceholderView(key: string, chunkX: number, chunkY: number, nowUnixMs: number): OutdoorChunkView {
    const subtiles: GroundSubtile[] = [];
    for (let sy = 0; sy < SUBTILES_PER_SIDE; sy += 1) {
      for (let sx = 0; sx < SUBTILES_PER_SIDE; sx += 1) {
        subtiles.push({
          index: sy * SUBTILES_PER_SIDE + sx,
          sx,
          sy,
          textureKey: `chunk_ground_${key}_${sx}_${sy}`,
          texture: null,
          image: null,
          paintedRows: 0,
          ready: false,
        });
      }
    }

    return {
      key,
      chunkX,
      chunkY,
      active: true,
      entry: null,
      descriptor: null,
      subtiles,
      pendingSubtiles: new Set<number>(),
      bakingSubtile: null,
      groundComplete: false,
      placeholderObjects: this.createPlaceholderObjects(chunkX, chunkY, this.visible),
      objects: [],
      glows: [],
      glowAnimations: [],
      animatedDecor: [],
      festiveEmitters: [],
      chimneys: [],
      decorTasks: [],
      decorCursor: 0,
      pathTiles: new Set<number>(),
      snowVersion: -1,
      lastUsedAt: ++this.lruCounter,
      nowUnixMs,
    };
  }

  private createPlaceholderObjects(chunkX: number, chunkY: number, visible: boolean): Phaser.GameObjects.GameObject[] {
    const origin = chunkOriginPx(chunkX, chunkY);
    const snow = this.scene.add.tileSprite(
      origin.x,
      origin.y,
      CHUNK_SIZE_PX,
      CHUNK_SIZE_PX,
      ATLAS_KEY,
      PLACEHOLDER_SNOW_FRAME,
    )
      .setOrigin(0, 0)
      .setDepth(WORLD_GROUND_DEPTH - 2)
      .setVisible(visible);

    const roadOffset = ROAD_START_TILE * TILE_SIZE_PX;
    const roadSize = ROAD_WIDTH_TILES * TILE_SIZE_PX;
    const horizontalRoad = this.scene.add.rectangle(
      origin.x,
      origin.y + roadOffset,
      CHUNK_SIZE_PX,
      roadSize,
      PLACEHOLDER_ROAD_COLOR,
    )
      .setOrigin(0, 0)
      .setDepth(WORLD_GROUND_DEPTH - 1)
      .setVisible(visible);

    const verticalRoad = this.scene.add.rectangle(
      origin.x + roadOffset,
      origin.y,
      roadSize,
      CHUNK_SIZE_PX,
      PLACEHOLDER_ROAD_COLOR,
    )
      .setOrigin(0, 0)
      .setDepth(WORLD_GROUND_DEPTH - 1)
      .setVisible(visible);

    return [snow, horizontalRoad, verticalRoad];
  }

  private attachEntry(view: OutdoorChunkView, entry: CachedChunk, nowUnixMs: number): void {
    const descriptor = entry.descriptor;
    const prev = view.descriptor;
    const differentChunk = view.chunkX !== descriptor.chunkX
      || view.chunkY !== descriptor.chunkY
      || (prev !== null && (prev.worldSeed !== descriptor.worldSeed || prev.generatorVersion !== descriptor.generatorVersion));

    if (differentChunk) {
      this.resetViewContent(view);
    }
    if (!view.descriptor
      || view.descriptor.buildings !== descriptor.buildings
      || view.descriptor.doors !== descriptor.doors
      || view.descriptor.decor !== descriptor.decor) {
      // Fresh placeholder or replaced static layout: stage decor creation; same-chunk
      // snow/interior merges keep array references and skip rebuilding decor.
      if (view.objects.length > 0 || view.glows.length > 0) {
        this.retireDecor(view);
      }
      view.descriptor = descriptor;
      this.buildDecorTasks(view);
    }

    view.pathTiles.clear();
    const originTileX = descriptor.chunkX * CHUNK_SIZE_TILES;
    const originTileY = descriptor.chunkY * CHUNK_SIZE_TILES;
    for (let i = 0; i < descriptor.decor.length; i += 1) {
      const decor = descriptor.decor[i];
      if (decor.templateId !== 'path' || !decor.position) continue;
      const localX = Math.floor(decor.position.x / TILE_SIZE_PX) - originTileX;
      const localY = Math.floor(decor.position.y / TILE_SIZE_PX) - originTileY;
      if (localX >= 0 && localX < CHUNK_SIZE_TILES && localY >= 0 && localY < CHUNK_SIZE_TILES) {
        view.pathTiles.add(localY * CHUNK_SIZE_TILES + localX);
      }
    }

    view.entry = entry;
    view.descriptor = descriptor;
    view.nowUnixMs = nowUnixMs;

    if (view.snowVersion !== entry.version) {
      let hasBakedSubtile = false;
      for (const subtile of view.subtiles) {
        if (subtile.texture) {
          hasBakedSubtile = true;
          break;
        }
      }
      if (hasBakedSubtile) {
        this.scheduleSnowRepaint(view, entry, nowUnixMs);
      } else {
        // Nothing baked yet: initial subtile bake will already use entry.snowByTile.
        view.snowVersion = entry.version;
      }
    }

    for (const subtile of view.subtiles) {
      if (!subtile.ready) {
        view.pendingSubtiles.add(subtile.index);
      }
    }
  }

  private buildDecorTasks(view: OutdoorChunkView): void {
    const chunk = view.descriptor;
    view.decorTasks.length = 0;
    view.decorCursor = 0;
    if (!chunk) return;
    for (let i = 0; i < chunk.buildings.length; i += 1) {
      view.decorTasks.push({ kind: 'building', index: i });
    }
    for (let i = 0; i < chunk.doors.length; i += 1) {
      view.decorTasks.push({ kind: 'door', index: i });
    }
    for (let i = 0; i < chunk.decor.length; i += 1) {
      if (chunk.decor[i].templateId === 'path') continue;
      view.decorTasks.push({ kind: 'decor', index: i });
    }
  }

  private runDecorTask(view: OutdoorChunkView, task: DecorTask): void {
    const chunk = view.descriptor;
    if (!chunk) return;
    const visible = this.visible && view.active;
    const showGlow = visible && this.settings.quality === 'high';

    if (task.kind === 'building') {
      const building = chunk.buildings[task.index];
      const visual = getOrCreateBuildingVisual(this.scene, this.atlas, building, chunk.doors);
      const img = this.scene.add.image(visual.worldX, visual.worldY, visual.key)
        .setOrigin(0, 0)
        .setDepth(visual.depth)
        .setVisible(visible);
      view.objects.push(img);
      for (const chimney of visual.chimneys) {
        view.chimneys.push(chimney);
      }
      if (this.settings.quality === 'high') {
        const lights = getBuildingLights(visual);
        if (lights.length > 0) {
          for (let i = 0; i < lights.length; i += 1) {
            const light = lights[i];
            const frame = typeof light.frame === 'string' && light.frame.length > 0 ? light.frame : 'fx_glow_warm';
            const scale = Number.isFinite(light.scale) ? Math.max(0.15, light.scale) : 0.8;
            const baseAlpha = frame === 'fx_glow_cool' ? 0.4 : 0.42;
            const glow = this.createGlow(light.x, light.y, frame, scale, baseAlpha, visual.depth + 2, showGlow);
            const phase = Number.isFinite(light.phase) ? light.phase : i * 1.3;
            view.glows.push(glow);
            view.glowAnimations.push({
              image: glow,
              baseAlpha,
              baseScale: scale,
              phase,
              speed: 0.0028 + (i % 4) * 0.0006,
              minAlpha: baseAlpha * 0.55,
              pulseScale: 0.14,
            });
          }
        } else {
          const fp = rectOrZero(building.footprint);
          const scale = Math.max(1.2, fp.width / 110);
          const glow = this.createGlow(
            fp.x + fp.width / 2,
            fp.y + fp.height - 18,
            'fx_glow_warm',
            scale,
            0.45,
            visual.depth + 2,
            showGlow,
          );
          view.glows.push(glow);
          view.glowAnimations.push({
            image: glow,
            baseAlpha: 0.45,
            baseScale: scale,
            phase: task.index * 1.17,
            speed: 0.003,
            minAlpha: 0.34,
            pulseScale: 0.06,
          });
        }
      }
      return;
    }

    if (task.kind === 'door') {
      const stoop = this.createDoorStoop(chunk.doors[task.index], chunk);
      if (stoop) {
        stoop.setVisible(visible);
        view.objects.push(stoop);
      }
      return;
    }

    const decor = chunk.decor[task.index];
    const decorPos = vec2OrZero(decor.position);
    const img = this.createDecorImage(decor, view.chunkX, view.chunkY).setVisible(visible);
    view.objects.push(img);
    const phaseSeed = hash2D(view.chunkX * 53 + view.chunkY * 29, decor.decorId.length, decor.templateId.length) * Math.PI * 2;
    const pushGlow = (
      x: number,
      y: number,
      frame: string,
      scale: number,
      baseAlpha: number,
      depth: number,
      speed: number,
      minAlpha: number,
      pulseScale: number,
      phase = phaseSeed,
      tint?: number,
    ): void => {
      const glow = this.createGlow(x, y, frame, scale, baseAlpha, depth, showGlow);
      if (tint !== undefined) glow.setTint(tint);
      view.glows.push(glow);
      view.glowAnimations.push({
        image: glow,
        baseAlpha,
        baseScale: scale,
        phase,
        speed,
        minAlpha,
        pulseScale,
      });
    };

    switch (decor.templateId) {
      case 'lamp': {
        if (this.settings.quality === 'high') {
          pushGlow(decorPos.x, decorPos.y - 36, 'fx_glow_warm', 0.85, 0.8, worldDepth(decorPos.y, 2), 0.009, 0.55, 0.08);
        }
        view.festiveEmitters.push({ x: decorPos.x, y: decorPos.y - 44, kind: 'lamp', phase: phaseSeed });
        break;
      }
      case 'festive_lamp': {
        if (this.settings.quality === 'high') {
          pushGlow(decorPos.x, decorPos.y - 46, 'fx_glow_warm', 0.95, 0.82, worldDepth(decorPos.y, 2), 0.008, 0.5, 0.12);
        }
        view.festiveEmitters.push({ x: decorPos.x, y: decorPos.y - 50, kind: 'lamp', phase: phaseSeed });
        break;
      }
      case 'fountain': {
        if (this.settings.quality === 'high') {
          pushGlow(decorPos.x, decorPos.y - 34, 'fx_glow_cool', 1.15, 0.42, worldDepth(decorPos.y, 2), 0.0028, 0.26, 0.16);
        }
        view.festiveEmitters.push({ x: decorPos.x, y: decorPos.y - 34, kind: 'fountain', phase: phaseSeed });
        break;
      }
      case 'carousel': {
        view.animatedDecor.push({
          kind: 'carousel',
          sprite: img,
          baseAngle: 0,
          phase: (phaseSeed / (Math.PI * 2)) * 360,
          baseScale: 1,
          baseAlpha: 1,
        });
        if (this.settings.quality === 'high') {
          pushGlow(decorPos.x, decorPos.y - 38, 'fx_glow_warm', 1.35, 0.45, worldDepth(decorPos.y, 2), 0.0034, 0.26, 0.14);
        }
        view.festiveEmitters.push({ x: decorPos.x, y: decorPos.y - 44, kind: 'ride', phase: phaseSeed });
        break;
      }
      case 'ferris_wheel': {
        const hubWorldX = decorPos.x;
        const hubWorldY = decorPos.y - 81;
        const rotor = this.scene.add.image(hubWorldX, hubWorldY, ATLAS_KEY, 'decor_ferris_wheel_rotor')
          .setOrigin(0.5, 0.5)
          .setDepth(worldDepth(decorPos.y, 1))
          .setVisible(visible);
        view.objects.push(rotor);
        view.animatedDecor.push({
          kind: 'ferris_wheel',
          sprite: rotor,
          rotor,
          baseAngle: 0,
          phase: (phaseSeed / (Math.PI * 2)) * 360,
          baseScale: 1,
          baseAlpha: 1,
        });
        if (this.settings.quality === 'high') {
          pushGlow(hubWorldX, hubWorldY, 'fx_glow_warm', 1.5, 0.42, worldDepth(decorPos.y, 2), 0.003, 0.26, 0.12);
        }
        view.festiveEmitters.push({ x: hubWorldX, y: hubWorldY, kind: 'ride', phase: phaseSeed });
        break;
      }
      case 'christmas_tree': {
        view.festiveEmitters.push({ x: decorPos.x, y: decorPos.y - 72, kind: 'tree', phase: phaseSeed });
        if (this.settings.quality === 'high') {
          const twinkles = [
            { dx: 0, dy: -102, scale: 0.55, tint: 0xfde68a },
            { dx: -16, dy: -78, scale: 0.42, tint: 0xfca5a5 },
            { dx: 15, dy: -64, scale: 0.42, tint: 0x86efac },
            { dx: -11, dy: -46, scale: 0.4, tint: 0xfbbf24 },
            { dx: 10, dy: -32, scale: 0.38, tint: 0xfef3c7 },
          ];
          for (let i = 0; i < twinkles.length; i += 1) {
            const sparkle = twinkles[i];
            pushGlow(
              decorPos.x + sparkle.dx,
              decorPos.y + sparkle.dy,
              'fx_glow_warm',
              sparkle.scale,
              0.55,
              worldDepth(decorPos.y, 2),
              0.005 + i * 0.0013,
              0.15,
              0.3,
              phaseSeed + i * 1.7,
              sparkle.tint,
            );
          }
        }
        break;
      }
      case 'ice_rink': {
        if (this.settings.quality === 'high') {
          pushGlow(decorPos.x, decorPos.y - 24, 'fx_glow_cool', 1.9, 0.32, worldDepth(decorPos.y, 2), 0.004, 0.16, 0.12);
        }
        view.festiveEmitters.push({ x: decorPos.x, y: decorPos.y - 24, kind: 'rink', phase: phaseSeed });
        break;
      }
      case 'gazebo': {
        if (this.settings.quality === 'high') {
          pushGlow(decorPos.x, decorPos.y - 42, 'fx_glow_warm', 1.2, 0.42, worldDepth(decorPos.y, 2), 0.0032, 0.24, 0.1);
        }
        view.festiveEmitters.push({ x: decorPos.x, y: decorPos.y - 42, kind: 'stall', phase: phaseSeed });
        break;
      }
      case 'market_stall': {
        if (this.settings.quality === 'high') {
          pushGlow(decorPos.x, decorPos.y - 38, 'fx_glow_warm', 1.0, 0.4, worldDepth(decorPos.y, 2), 0.0036, 0.24, 0.1);
        }
        view.festiveEmitters.push({ x: decorPos.x, y: decorPos.y - 38, kind: 'stall', phase: phaseSeed });
        break;
      }
      case 'gift_stack': {
        if (this.settings.quality === 'high') {
          pushGlow(decorPos.x, decorPos.y - 14, 'fx_glow_warm', 0.5, 0.35, worldDepth(decorPos.y, 1), 0.0045, 0.15, 0.22);
        }
        break;
      }
      case 'candy_cane': {
        if (this.settings.quality === 'high') {
          pushGlow(decorPos.x, decorPos.y - 24, 'fx_glow_warm', 0.38, 0.32, worldDepth(decorPos.y, 1), 0.005, 0.12, 0.2);
        }
        break;
      }
      default:
        break;
    }
  }

  private createGlow(
    x: number,
    y: number,
    frame: string,
    scale: number,
    alpha: number,
    depth: number,
    visible: boolean,
  ): Phaser.GameObjects.Image {
    return this.scene.add.image(x, y, ATLAS_KEY, frame)
      .setBlendMode(Phaser.BlendModes.ADD)
      .setAlpha(alpha)
      .setScale(scale)
      .setDepth(depth)
      .setVisible(visible);
  }

  private createDoorStoop(door: DoorDescriptor, chunk: ChunkDescriptor): Phaser.GameObjects.Container | null {
    const pos = vec2OrZero(door.position);
    const building = chunk.buildings.find((b) => b.buildingId === door.buildingId);
    const name = building?.displayName ?? '';
    const container = this.scene.add.container(pos.x, pos.y);
    const glow = this.scene.add.image(0, 0, ATLAS_KEY, 'fx_glow_warm')
      .setScale(0.65)
      .setAlpha(0.65)
      .setBlendMode(Phaser.BlendModes.ADD);
    const plaque = this.scene.add.text(0, door.facing === Direction.UP ? 12 : -14, name, {
      fontFamily: 'system-ui, sans-serif',
      fontSize: '10px',
      color: '#fef3c7',
      backgroundColor: 'rgba(15, 23, 42, 0.72)',
      padding: { x: 4, y: 2 },
    }).setOrigin(0.5);
    container.add([glow, plaque]);
    container.setDepth(worldDepth(pos.y, door.facing === Direction.UP ? -20 : 4));
    return container;
  }

  private createDecorImage(decor: DecorInstance, chunkX: number, chunkY: number): Phaser.GameObjects.Image {
    const pos = vec2OrZero(decor.position);
    const frame = decorFrame(decor.templateId, decor.decorId, chunkX, chunkY);
    const img = this.scene.add.image(pos.x, pos.y, ATLAS_KEY, frame).setFlipX(decor.flipX);
    switch (decor.templateId) {
      case 'lamp':
        img.setOrigin(0.5, 0.94).setDepth(worldDepth(pos.y));
        break;
      case 'fir':
        img.setOrigin(0.5, 0.96).setDepth(worldDepth(pos.y));
        break;
      case 'castle_tower':
        img.setOrigin(0.5, 0.95).setDepth(worldDepth(pos.y));
        break;
      case 'castle_wall':
        img.setOrigin(0.5, 0.8).setDepth(worldDepth(pos.y));
        break;
      case 'sign':
        img.setOrigin(0.5, 0.92).setDepth(worldDepth(pos.y));
        break;
      case 'snowman':
        img.setOrigin(0.5, 0.92).setDepth(worldDepth(pos.y));
        break;
      case 'fountain':
        img.setOrigin(0.5, 0.85).setDepth(worldDepth(pos.y));
        break;
      case 'carousel':
        img.setOrigin(0.5, 0.86).setDepth(worldDepth(pos.y));
        break;
      case 'ferris_wheel':
        img.setOrigin(0.5, 0.95).setDepth(worldDepth(pos.y));
        break;
      case 'christmas_tree':
        img.setOrigin(0.5, 0.96).setDepth(worldDepth(pos.y));
        break;
      case 'ice_rink':
        img.setOrigin(0.5, 0.8).setDepth(worldDepth(pos.y));
        break;
      case 'gazebo':
        img.setOrigin(0.5, 0.88).setDepth(worldDepth(pos.y));
        break;
      case 'market_stall':
        img.setOrigin(0.5, 0.9).setDepth(worldDepth(pos.y));
        break;
      case 'gift_stack':
        img.setOrigin(0.5, 0.9).setDepth(worldDepth(pos.y));
        break;
      case 'candy_cane':
        img.setOrigin(0.5, 0.95).setDepth(worldDepth(pos.y));
        break;
      case 'snow_fort':
        img.setOrigin(0.5, 0.86).setDepth(worldDepth(pos.y));
        break;
      case 'festive_lamp':
        img.setOrigin(0.5, 0.94).setDepth(worldDepth(pos.y));
        break;
      case 'sled':
        img.setOrigin(0.5, 0.86).setDepth(worldDepth(pos.y));
        break;
      default:
        img.setOrigin(0.5, 0.85).setDepth(worldDepth(pos.y));
        break;
    }
    return img;
  }

  private pickNextSubtile(view: OutdoorChunkView, focusX: number, focusY: number): GroundSubtile | null {
    if (view.bakingSubtile && view.pendingSubtiles.has(view.bakingSubtile.index)) {
      return view.bakingSubtile;
    }
    const origin = chunkOriginPx(view.chunkX, view.chunkY);
    let best: GroundSubtile | null = null;
    let bestDistSq = Number.POSITIVE_INFINITY;
    for (const index of view.pendingSubtiles) {
      const subtile = view.subtiles[index];
      const dx = origin.x + subtile.sx * SUBTILE_PX + SUBTILE_PX / 2 - focusX;
      const dy = origin.y + subtile.sy * SUBTILE_PX + SUBTILE_PX / 2 - focusY;
      const distSq = dx * dx + dy * dy;
      if (distSq < bestDistSq) {
        bestDistSq = distSq;
        best = subtile;
      }
    }
    view.bakingSubtile = best;
    return best;
  }

  private stepSubtileBake(view: OutdoorChunkView, subtile: GroundSubtile): void {
    const entry = view.entry;
    if (!entry) return;

    if (!subtile.texture) {
      this.removeTextureNow(subtile.textureKey);
      const texture = this.scene.textures.createCanvas(subtile.textureKey, SUBTILE_PX, SUBTILE_PX);
      if (!texture) {
        console.warn(`[hogsmeade] Failed to allocate ground texture for subtile ${subtile.textureKey}`);
        view.pendingSubtiles.delete(subtile.index);
        view.bakingSubtile = null;
        return;
      }
      texture.context.imageSmoothingEnabled = false;
      subtile.texture = texture;
      subtile.paintedRows = 0;
    }

    if (subtile.paintedRows < SUBTILE_TILES) {
      const chunk = entry.descriptor;
      const seed = Number(chunk.worldSeed & 0x7fffffffn);
      const startRow = subtile.paintedRows;
      const endRow = Math.min(SUBTILE_TILES, startRow + SUBTILE_STEP_ROWS);
      const minTileX = subtile.sx * SUBTILE_TILES;
      const minTileY = subtile.sy * SUBTILE_TILES;
      const atlasCanvas = this.atlas.texture.canvas;
      const frames = this.atlas.frames;
      const ctx = subtile.texture.context;

      for (let ly = minTileY + startRow; ly < minTileY + endRow; ly += 1) {
        for (let lx = minTileX; lx < minTileX + SUBTILE_TILES; lx += 1) {
          this.drawGroundTile(ctx, atlasCanvas, frames, entry, lx, ly, seed, view.nowUnixMs, minTileX, minTileY, view.pathTiles);
        }
      }
      subtile.paintedRows = endRow;
      if (endRow < SUBTILE_TILES) return;

      this.drawSubtileApproachMats(ctx, chunk, subtile.sx, subtile.sy);
    }

    subtile.texture.refresh();
    if (!subtile.image) {
      const origin = chunkOriginPx(view.chunkX, view.chunkY);
      subtile.image = this.scene.add.image(
        origin.x + subtile.sx * SUBTILE_PX,
        origin.y + subtile.sy * SUBTILE_PX,
        subtile.textureKey,
      )
        .setOrigin(0, 0)
        .setDepth(WORLD_GROUND_DEPTH)
        .setVisible(this.visible && view.active);
    }
    subtile.ready = true;
    view.pendingSubtiles.delete(subtile.index);
    view.bakingSubtile = null;
    this.checkGroundComplete(view);
  }

  private drawSubtileApproachMats(ctx: CanvasRenderingContext2D, chunk: ChunkDescriptor, sx: number, sy: number): void {
    const mat = this.atlas.frames.get('furn_door_mat');
    if (!mat) return;
    const atlasCanvas = this.atlas.texture.canvas;
    const minTileX = sx * SUBTILE_TILES;
    const minTileY = sy * SUBTILE_TILES;
    const maxTileX = minTileX + SUBTILE_TILES;
    const maxTileY = minTileY + SUBTILE_TILES;

    for (let i = 0; i < chunk.doors.length; i += 1) {
      const approach = tileOrZero(chunk.doors[i].approachTile);
      const lx = approach.x - chunk.chunkX * CHUNK_SIZE_TILES;
      const ly = approach.y - chunk.chunkY * CHUNK_SIZE_TILES;
      if (lx >= minTileX && lx < maxTileX && ly >= minTileY && ly < maxTileY) {
        ctx.drawImage(
          atlasCanvas,
          mat.x,
          mat.y,
          32,
          14,
          (lx - minTileX) * TILE_SIZE_PX + 2,
          (ly - minTileY) * TILE_SIZE_PX + 9,
          28,
          14,
        );
      }
    }
  }

  private scheduleSnowRepaint(view: OutdoorChunkView, entry: CachedChunk, nowUnixMs: number): void {
    view.entry = entry;
    view.descriptor = entry.descriptor;
    view.nowUnixMs = nowUnixMs;
    for (const subtile of view.subtiles) {
      if (!subtile.texture) continue;
      subtile.paintedRows = 0;
      view.pendingSubtiles.add(subtile.index);
    }
    view.snowVersion = entry.version;
  }

  private drawGroundTile(
    ctx: CanvasRenderingContext2D,
    atlasCanvas: HTMLCanvasElement,
    frames: Map<string, { x: number; y: number; width: number; height: number }>,
    entry: CachedChunk,
    lx: number,
    ly: number,
    seed: number,
    nowUnixMs: number,
    offsetTileX = 0,
    offsetTileY = 0,
    pathTiles?: ReadonlySet<number>,
  ): void {
    const dx = (lx - offsetTileX) * TILE_SIZE_PX;
    const dy = (ly - offsetTileY) * TILE_SIZE_PX;
    const road = roadAtLocal(lx, ly);
    let frameName: string;

    if (road.isRoad) {
      const variant = Math.floor(hash2D(seed + 13, lx, ly) * 4) % 4;
      frameName = `tile_road_${variant}`;
    } else if (pathTiles?.has(ly * CHUNK_SIZE_TILES + lx)) {
      const variant = Math.floor(hash2D(seed + 21, lx, ly) * 2) % 2;
      const pathFrame = frames.get(`tile_path_${variant}`) ?? frames.get('tile_path_0');
      if (pathFrame) {
        ctx.drawImage(atlasCanvas, pathFrame.x, pathFrame.y, 32, 32, dx, dy, 32, 32);
      }
      return;
    } else {
      const delta = entry.snowByTile.get(ly * CHUNK_SIZE_TILES + lx);
      let state = delta?.state;
      if (delta && delta.restoreAfterUnixMs > 0n && BigInt(Math.floor(nowUnixMs)) >= delta.restoreAfterUnixMs) {
        state = undefined;
      }
      if (state === undefined || state === SnowTileState.UNSPECIFIED) {
        state = getBaseSnowState(entry.descriptor, lx, ly);
      }
      if (state === SnowTileState.DEEP) {
        const v = Math.floor(hash2D(seed + 3, lx, ly) * 3) % 3;
        frameName = `tile_snow_deep_${v}`;
      } else if (state === SnowTileState.TRAMPLED) {
        const v = Math.floor(hash2D(seed + 9, lx, ly) * 2) % 2;
        frameName = `tile_snow_trampled_${v}`;
      } else {
        const v = Math.floor(hash2D(seed + 5, lx, ly) * 2) % 2;
        frameName = `tile_snow_cleared_${v}`;
      }
    }

    const frame = frames.get(frameName) ?? frames.get('tile_snow_deep_0');
    if (frame) {
      ctx.drawImage(atlasCanvas, frame.x, frame.y, 32, 32, dx, dy, 32, 32);
    }

    if (road.edge) {
      const edge = frames.get(`tile_road_edge_${road.edge}`);
      if (edge) ctx.drawImage(atlasCanvas, edge.x, edge.y, 32, 32, dx, dy, 32, 32);
    }
  }

  private checkGroundComplete(view: OutdoorChunkView): void {
    if (view.placeholderObjects.length === 0) {
      view.groundComplete = true;
      return;
    }
    for (const subtile of view.subtiles) {
      if (!subtile.ready) return;
    }
    view.groundComplete = true;
    for (const obj of view.placeholderObjects) {
      (obj as Phaser.GameObjects.Image).setVisible(false);
      this.retiredObjects.push(obj);
    }
    view.placeholderObjects.length = 0;
  }

  private resetViewContent(view: OutdoorChunkView): void {
    this.retireGround(view);
    this.retireDecor(view);
    view.pendingSubtiles.clear();
    view.bakingSubtile = null;
    view.groundComplete = false;
    view.snowVersion = -1;
    view.entry = null;
    view.descriptor = null;
    if (view.placeholderObjects.length === 0) {
      view.placeholderObjects = this.createPlaceholderObjects(view.chunkX, view.chunkY, this.visible && view.active);
    }
  }

  private retireGround(view: OutdoorChunkView): void {
    for (const subtile of view.subtiles) {
      if (subtile.image) {
        subtile.image.setVisible(false);
        this.retiredObjects.push(subtile.image);
        subtile.image = null;
      }
      if (subtile.texture) {
        this.retireTexture(subtile.textureKey);
        subtile.texture = null;
      }
      subtile.paintedRows = 0;
      subtile.ready = false;
    }
  }

  private retireDecor(view: OutdoorChunkView): void {
    for (const obj of view.objects) {
      (obj as Phaser.GameObjects.Image).setVisible(false);
      this.retiredObjects.push(obj);
    }
    view.objects.length = 0;
    for (const glow of view.glows) {
      glow.setVisible(false);
      this.retiredObjects.push(glow);
    }
    view.glows.length = 0;
    view.glowAnimations.length = 0;
    view.animatedDecor.length = 0;
    view.festiveEmitters.length = 0;
    view.chimneys.length = 0;
    view.decorTasks.length = 0;
    view.decorCursor = 0;
    view.pathTiles.clear();
  }

  private retireTexture(key: string): void {
    if (this.retiredTextureKeys.has(key)) return;
    this.retiredTextureKeys.add(key);
    this.retiredTextures.push(key);
  }

  private removeTextureNow(key: string): void {
    if (this.scene.textures.exists(key)) {
      this.scene.textures.remove(key);
    }
    if (this.retiredTextureKeys.delete(key)) {
      const index = this.retiredTextures.indexOf(key);
      if (index >= 0) this.retiredTextures.splice(index, 1);
    }
  }

  private applyViewVisibility(view: OutdoorChunkView): void {
    const show = this.visible && view.active;
    for (const obj of view.placeholderObjects) {
      (obj as Phaser.GameObjects.Image).setVisible(show);
    }
    for (const subtile of view.subtiles) {
      subtile.image?.setVisible(show);
    }
    for (const obj of view.objects) {
      (obj as Phaser.GameObjects.Image).setVisible(show);
    }
    const showGlows = show && this.settings.quality === 'high';
    for (const glow of view.glows) {
      glow.setVisible(showGlows);
    }
  }

  private queueLruEvictions(): void {
    const excess = this.views.size + this.evictionQueue.size - this.maxViews;
    if (excess <= 0) return;

    const inactive: OutdoorChunkView[] = [];
    for (const view of this.views.values()) {
      if (!view.active) inactive.push(view);
    }
    if (inactive.length === 0) return;

    inactive.sort((a, b) => a.lastUsedAt - b.lastUsedAt);
    const count = Math.min(excess, inactive.length);
    for (let i = 0; i < count; i += 1) {
      const view = inactive[i];
      this.views.delete(view.key);
      this.evictionQueue.set(view.key, view);
    }
  }

  private processDisposals(deadline: number): void {
    let didWork = false;

    while (this.evictionQueue.size > 0) {
      if (didWork && performance.now() >= deadline) return;
      const next = this.evictionQueue.entries().next().value as [string, OutdoorChunkView] | undefined;
      if (!next) break;
      const [key, view] = next;
      this.evictionQueue.delete(key);
      view.active = false;
      this.retireGround(view);
      this.retireDecor(view);
      for (const obj of view.placeholderObjects) {
        (obj as Phaser.GameObjects.Image).setVisible(false);
        this.retiredObjects.push(obj);
      }
      view.placeholderObjects.length = 0;
      view.pendingSubtiles.clear();
      view.bakingSubtile = null;
      view.entry = null;
      view.descriptor = null;
      didWork = true;
    }

    while (this.retiredObjects.length > 0) {
      if (didWork && performance.now() >= deadline) return;
      const obj = this.retiredObjects.pop();
      if (obj) obj.destroy();
      didWork = true;
    }

    while (this.retiredTextures.length > 0) {
      if (didWork && performance.now() >= deadline) return;
      const key = this.retiredTextures.pop();
      if (key !== undefined) {
        this.retiredTextureKeys.delete(key);
        if (this.scene.textures.exists(key)) {
          this.scene.textures.remove(key);
        }
      }
      didWork = true;
    }
  }

  private destroyViewNow(view: OutdoorChunkView): void {
    view.active = false;
    for (const subtile of view.subtiles) {
      subtile.image?.destroy();
      subtile.image = null;
      subtile.texture = null;
      if (this.scene.textures.exists(subtile.textureKey)) {
        this.scene.textures.remove(subtile.textureKey);
      }
    }
    for (const obj of view.placeholderObjects) obj.destroy();
    view.placeholderObjects.length = 0;
    for (const obj of view.objects) obj.destroy();
    view.objects.length = 0;
    for (const glow of view.glows) glow.destroy();
    view.glows.length = 0;
    view.glowAnimations.length = 0;
    view.animatedDecor.length = 0;
    view.festiveEmitters.length = 0;
    view.chimneys.length = 0;
    view.pendingSubtiles.clear();
    view.decorTasks.length = 0;
    view.bakingSubtile = null;
    view.entry = null;
    view.descriptor = null;
  }

  destroy(): void {
    for (const view of this.views.values()) {
      this.destroyViewNow(view);
    }
    this.views.clear();
    for (const view of this.evictionQueue.values()) {
      this.destroyViewNow(view);
    }
    this.evictionQueue.clear();
    for (const obj of this.retiredObjects) obj.destroy();
    this.retiredObjects.length = 0;
    for (const key of this.retiredTextures) {
      if (this.scene.textures.exists(key)) {
        this.scene.textures.remove(key);
      }
    }
    this.retiredTextures.length = 0;
    this.retiredTextureKeys.clear();
    this.workViews.length = 0;
  }
}

function roadAtLocal(lx: number, ly: number): { isRoad: boolean; edge: 'n' | 's' | 'w' | 'e' | null } {
  const hRoad = ly >= ROAD_START_TILE && ly < ROAD_END_TILE_EXCLUSIVE;
  const vRoad = lx >= ROAD_START_TILE && lx < ROAD_END_TILE_EXCLUSIVE;
  if (hRoad || vRoad) {
    return { isRoad: true, edge: null };
  }
  if (ly === ROAD_START_TILE - 1 && vRoad) return { isRoad: false, edge: 's' };
  if (ly === ROAD_END_TILE_EXCLUSIVE && vRoad) return { isRoad: false, edge: 'n' };
  if (lx === ROAD_START_TILE - 1 && hRoad) return { isRoad: false, edge: 'e' };
  if (lx === ROAD_END_TILE_EXCLUSIVE && hRoad) return { isRoad: false, edge: 'w' };
  return { isRoad: false, edge: null };
}

export function decorFrame(templateId: string, decorId: string, chunkX: number, chunkY: number): string {
  const hash = Math.floor(hash2D(chunkX * 31 + chunkY * 17, decorId.length, templateId.length) * 100);
  switch (templateId) {
    case 'lamp': return 'decor_lamp';
    case 'bench': return hash % 4 === 0 ? 'decor_bench_v' : 'decor_bench';
    case 'snowdrift': return `decor_snowdrift_${hash % 2}`;
    case 'snowman': return 'decor_snowman';
    case 'cart': return 'decor_cart';
    case 'sign': return 'decor_sign';
    case 'fir': return `decor_fir_${hash % 2}`;
    case 'castle_tower': return 'decor_castle_tower';
    case 'castle_wall': return 'decor_castle_wall';
    case 'rubble': return 'decor_rubble';
    case 'fountain': return 'decor_fountain';
    case 'carousel': return 'decor_carousel';
    case 'ferris_wheel': return 'decor_ferris_wheel_base';
    case 'christmas_tree': return 'decor_christmas_tree';
    case 'ice_rink': return 'decor_ice_rink';
    case 'gazebo': return 'decor_gazebo';
    case 'market_stall': return 'decor_market_stall';
    case 'gift_stack': return 'decor_gift_stack';
    case 'candy_cane': return 'decor_candy_cane';
    case 'snow_fort': return 'decor_snow_fort';
    case 'festive_lamp': return 'decor_festive_lamp';
    case 'sled': return 'decor_sled';
    case 'path': return 'tile_path_0';
    default: return 'decor_snowdrift_0';
  }
}

interface BuildingVisualWithLights {
  lights?: ReadonlyArray<Partial<BuildingLightLike>> | null;
}

function getBuildingLights(visual: unknown): BuildingLightLike[] {
  const lights = (visual as unknown as BuildingVisualWithLights | null | undefined)?.lights;
  if (!Array.isArray(lights)) return [];
  const result: BuildingLightLike[] = [];
  for (const light of lights) {
    if (!light || typeof light !== 'object') continue;
    if (typeof light.x !== 'number' || typeof light.y !== 'number') continue;
    result.push({
      x: light.x,
      y: light.y,
      scale: typeof light.scale === 'number' && Number.isFinite(light.scale) ? light.scale : 0.8,
      phase: typeof light.phase === 'number' && Number.isFinite(light.phase) ? light.phase : 0,
      frame: typeof light.frame === 'string' ? light.frame : 'fx_glow_warm',
    });
  }
  return result;
}

export function buildingStyleLabel(style: BuildingStyle): string {
  switch (style) {
    case BuildingStyle.INN: return 'Таверна';
    case BuildingStyle.SHOP: return 'Лавка';
    case BuildingStyle.HOUSE: return 'Дом';
    default: return 'Здание';
  }
}

export function roadKindLabel(kind: RoadKind): string {
  switch (kind) {
    case RoadKind.MAIN: return 'Главная улица';
    case RoadKind.CROSS: return 'Перекрёсток';
    case RoadKind.ALLEY: return 'Переулок';
    default: return 'Дорога';
  }
}
