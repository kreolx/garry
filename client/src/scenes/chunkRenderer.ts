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
import { CHUNK_SIZE_PX, CHUNK_SIZE_TILES, ROAD_END_TILE_EXCLUSIVE, ROAD_START_TILE, TILE_SIZE_PX } from '../config';
import { CachedChunk } from '../game/chunkCache';
import { chunkOriginPx, getBaseSnowState, hash2D, rectOrZero, tileOrZero, vec2OrZero } from '../game/math';
import { WORLD_GROUND_DEPTH, worldDepth } from '../game/renderDepth';
import { ATLAS_KEY, WinterAtlas } from '../art/atlas';
import { getOrCreateBuildingVisual } from '../art/buildings';
import { ClientSettings } from '../settings';

export interface OutdoorChunkView {
  key: string;
  chunkX: number;
  chunkY: number;
  groundTextureKey: string;
  groundImage: Phaser.GameObjects.Image;
  objects: Phaser.GameObjects.GameObject[];
  glows: Phaser.GameObjects.Image[];
  chimneys: Array<{ x: number; y: number }>;
  snowVersion: number;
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
): NpcView {
  const pos = vec2OrZero(npc.position);
  const textureFrame = npcTextureFrame(npc.role);
  const sprite = scene.add.sprite(pos.x, pos.y, ATLAS_KEY, textureFrame)
    .setOrigin(0.5, 0.9)
    .setDepth(worldDepth(pos.y));
  const label = scene.add.text(pos.x, pos.y - 48, npc.displayName, {
    fontFamily: 'system-ui, sans-serif',
    fontSize: '10px',
    color: '#fde68a',
    stroke: '#0f172a',
    strokeThickness: 3,
  }).setOrigin(0.5, 1).setDepth(worldDepth(pos.y, 1));
  void atlas;
  return { npcId: npc.npcId, descriptor: npc, sprite, label, interiorId };
}

export function npcTextureFrame(role: string): string {
  switch (role) {
    case 'barkeeper': return 'npc_barkeeper';
    case 'shopkeeper': return 'npc_shopkeeper';
    case 'resident': return 'npc_resident';
    case 'patron': return 'npc_patron';
    default: return 'npc_villager';
  }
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
  private readonly maxViews: number;
  private settings: ClientSettings;

  constructor(scene: Phaser.Scene, atlas: WinterAtlas, settings: ClientSettings) {
    this.scene = scene;
    this.atlas = atlas;
    this.settings = settings;
    this.maxViews = settings.quality === 'low' ? 7 : 11;
  }

  setSettings(settings: ClientSettings): void {
    this.settings = settings;
  }

  get activeViews(): ReadonlyMap<string, OutdoorChunkView> {
    return this.views;
  }

  setVisible(visible: boolean): void {
    for (const view of this.views.values()) {
      view.groundImage.setVisible(visible);
      for (const obj of view.objects) {
        (obj as Phaser.GameObjects.Image).setVisible(visible);
      }
      for (const glow of view.glows) {
        glow.setVisible(visible && this.settings.quality === 'high');
      }
    }
  }

  syncChunks(
    entries: readonly CachedChunk[],
    desiredKeys: ReadonlySet<string>,
    nowUnixMs: number,
  ): void {
    const keep = new Set<string>();
    for (let i = 0; i < entries.length; i += 1) {
      const entry = entries[i];
      keep.add(entry.key);
      let view = this.views.get(entry.key);
      if (!view) {
        view = this.createView(entry, nowUnixMs);
        this.views.set(entry.key, view);
      } else if (view.snowVersion !== entry.version) {
        this.refreshSnow(view, entry, nowUnixMs);
      }
    }

    for (const [key, view] of this.views) {
      if (!keep.has(key) || (!desiredKeys.has(key) && this.views.size > this.maxViews)) {
        if (!desiredKeys.has(key)) {
          this.destroyView(view);
          this.views.delete(key);
        }
      }
    }
  }

  refreshChunkSnow(entry: CachedChunk, nowUnixMs: number): void {
    const view = this.views.get(entry.key);
    if (!view) return;
    this.refreshSnow(view, entry, nowUnixMs);
  }

  private createView(entry: CachedChunk, nowUnixMs: number): OutdoorChunkView {
    const { chunkX, chunkY } = entry.descriptor;
    const descriptor = entry.descriptor;
    const key = entry.key;
    const origin = chunkOriginPx(chunkX, chunkY);
    const groundTextureKey = `chunk_ground_${key}`;
    if (this.scene.textures.exists(groundTextureKey)) {
      this.scene.textures.remove(groundTextureKey);
    }
    const groundTexture = this.scene.textures.createCanvas(groundTextureKey, CHUNK_SIZE_PX, CHUNK_SIZE_PX);
    if (!groundTexture) {
      throw new Error(`Failed to allocate ground texture for chunk ${key}`);
    }
    groundTexture.context.imageSmoothingEnabled = false;
    this.paintGround(groundTexture.context, entry, nowUnixMs);
    groundTexture.refresh();

    const groundImage = this.scene.add.image(origin.x, origin.y, groundTextureKey)
      .setOrigin(0, 0)
      .setDepth(WORLD_GROUND_DEPTH);

    const objects: Phaser.GameObjects.GameObject[] = [];
    const glows: Phaser.GameObjects.Image[] = [];
    const chimneys: Array<{ x: number; y: number }> = [];

    for (let i = 0; i < descriptor.buildings.length; i += 1) {
      const building = descriptor.buildings[i];
      const visual = getOrCreateBuildingVisual(this.scene, this.atlas, building, descriptor.doors);
      const img = this.scene.add.image(visual.worldX, visual.worldY, visual.key)
        .setOrigin(0, 0)
        .setDepth(visual.depth);
      objects.push(img);
      for (const chimney of visual.chimneys) {
        chimneys.push(chimney);
      }
      const fp = rectOrZero(building.footprint);
      if (this.settings.quality === 'high') {
        const glow = this.scene.add.image(fp.x + fp.width / 2, fp.y + fp.height - 18, ATLAS_KEY, 'fx_glow_warm')
          .setBlendMode(Phaser.BlendModes.ADD)
          .setAlpha(0.45)
          .setScale(Math.max(1.2, fp.width / 110))
          .setDepth(visual.depth + 2);
        glows.push(glow);
      }
    }

    for (let i = 0; i < descriptor.doors.length; i += 1) {
      const door = descriptor.doors[i];
      const stoop = this.createDoorStoop(door, descriptor);
      if (stoop) objects.push(stoop);
    }

    for (let i = 0; i < descriptor.decor.length; i += 1) {
      const decor = descriptor.decor[i];
      const img = this.createDecorImage(decor, chunkX, chunkY);
      objects.push(img);
      if (decor.templateId === 'lamp' && this.settings.quality === 'high') {
        const pos = vec2OrZero(decor.position);
        const glow = this.scene.add.image(pos.x, pos.y - 36, ATLAS_KEY, 'fx_glow_warm')
          .setBlendMode(Phaser.BlendModes.ADD)
          .setAlpha(0.8)
          .setScale(0.85)
          .setDepth(worldDepth(pos.y, 2));
        glows.push(glow);
      }
    }

    for (const glow of glows) {
      glow.setVisible(this.settings.quality === 'high');
    }

    return {
      key,
      chunkX,
      chunkY,
      groundTextureKey,
      groundImage,
      objects,
      glows,
      chimneys,
      snowVersion: entry.version,
    };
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
      case 'sign':
        img.setOrigin(0.5, 0.92).setDepth(worldDepth(pos.y));
        break;
      case 'snowman':
        img.setOrigin(0.5, 0.92).setDepth(worldDepth(pos.y));
        break;
      default:
        img.setOrigin(0.5, 0.85).setDepth(worldDepth(pos.y));
        break;
    }
    return img;
  }

  private paintGround(ctx: CanvasRenderingContext2D, entry: CachedChunk, nowUnixMs: number): void {
    const chunk = entry.descriptor;
    const atlasCanvas = this.atlas.texture.canvas;
    const frames = this.atlas.frames;
    const seed = Number(chunk.worldSeed & 0x7fffffffn);

    for (let ly = 0; ly < CHUNK_SIZE_TILES; ly += 1) {
      for (let lx = 0; lx < CHUNK_SIZE_TILES; lx += 1) {
        this.drawGroundTile(ctx, atlasCanvas, frames, entry, lx, ly, seed, nowUnixMs);
      }
    }

    // Approach mats in front of doors
    for (let i = 0; i < chunk.doors.length; i += 1) {
      const approach = tileOrZero(chunk.doors[i].approachTile);
      const lx = approach.x - chunk.chunkX * CHUNK_SIZE_TILES;
      const ly = approach.y - chunk.chunkY * CHUNK_SIZE_TILES;
      if (lx >= 0 && lx < CHUNK_SIZE_TILES && ly >= 0 && ly < CHUNK_SIZE_TILES) {
        const mat = frames.get('furn_door_mat');
        if (mat) {
          ctx.drawImage(atlasCanvas, mat.x, mat.y, 32, 14, lx * TILE_SIZE_PX + 2, ly * TILE_SIZE_PX + 9, 28, 14);
        }
      }
    }
  }

  private refreshSnow(view: OutdoorChunkView, entry: CachedChunk, nowUnixMs: number): void {
    const texture = this.scene.textures.get(view.groundTextureKey) as Phaser.Textures.CanvasTexture;
    if (!texture?.context) return;
    const seed = Number(entry.descriptor.worldSeed & 0x7fffffffn);
    for (let ly = 0; ly < CHUNK_SIZE_TILES; ly += 1) {
      for (let lx = 0; lx < CHUNK_SIZE_TILES; lx += 1) {
        if (isRoadOrEdge(lx, ly)) continue;
        this.drawGroundTile(texture.context, this.atlas.texture.canvas, this.atlas.frames, entry, lx, ly, seed, nowUnixMs);
      }
    }
    texture.refresh();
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
  ): void {
    const dx = lx * TILE_SIZE_PX;
    const dy = ly * TILE_SIZE_PX;
    const road = roadAtLocal(lx, ly);
    let frameName: string;

    if (road.isRoad) {
      const variant = Math.floor(hash2D(seed + 13, lx, ly) * 4) % 4;
      frameName = `tile_road_${variant}`;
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

  private destroyView(view: OutdoorChunkView): void {
    view.groundImage.destroy();
    for (const obj of view.objects) obj.destroy();
    for (const glow of view.glows) glow.destroy();
    if (this.scene.textures.exists(view.groundTextureKey)) {
      this.scene.textures.remove(view.groundTextureKey);
    }
  }

  destroy(): void {
    for (const view of this.views.values()) {
      this.destroyView(view);
    }
    this.views.clear();
  }
}

function isRoadOrEdge(lx: number, ly: number): boolean {
  return roadAtLocal(lx, ly).isRoad || roadAtLocal(lx, ly).edge !== null;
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
    default: return 'decor_snowdrift_0';
  }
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
