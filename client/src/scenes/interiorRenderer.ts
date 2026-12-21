import Phaser from 'phaser';
import { BuildingStyle, CollisionRect, InteriorDescriptor } from '../generated/game';
import { TILE_SIZE_PX } from '../config';
import { vec2OrZero } from '../game/math';
import { WORLD_GROUND_DEPTH } from '../game/renderDepth';
import { ATLAS_KEY, WinterAtlas } from '../art/atlas';
import { createNpcView, destroyNpcView, NpcView, refreshNpcView } from './chunkRenderer';
import { ClientSettings } from '../settings';
import { GameContentLoader } from './GameContentLoader';

export class InteriorRenderer {
  private readonly scene: Phaser.Scene;
  private readonly atlas: WinterAtlas;
  private currentId = '';
  private groundKey = '';
  private objects: Phaser.GameObjects.GameObject[] = [];
  private npcs: NpcView[] = [];
  private glows: Phaser.GameObjects.Image[] = [];
  private settings: ClientSettings;
  private readonly content: GameContentLoader;

  constructor(scene: Phaser.Scene, atlas: WinterAtlas, settings: ClientSettings, content: GameContentLoader) {
    this.scene = scene;
    this.atlas = atlas;
    this.settings = settings;
    this.content = content;
  }

  get interiorId(): string {
    return this.currentId;
  }

  update(): void {
    for (const npc of this.npcs) refreshNpcView(this.scene, npc, this.content);
  }

  show(interior: InteriorDescriptor, buildingStyle: BuildingStyle): { width: number; height: number; collisions: readonly CollisionRect[] } {
    this.hide();
    this.currentId = interior.interiorId;
    const width = interior.widthTiles * TILE_SIZE_PX;
    const height = interior.heightTiles * TILE_SIZE_PX;

    this.groundKey = `interior_ground_${interior.interiorId}`;
    if (this.scene.textures.exists(this.groundKey)) this.scene.textures.remove(this.groundKey);
    const texture = this.scene.textures.createCanvas(this.groundKey, width, height);
    if (!texture) throw new Error(`Failed to allocate interior ground ${this.groundKey}`);
    texture.context.imageSmoothingEnabled = false;
    this.paintInteriorFloor(texture.context, interior, width, height, buildingStyle);
    texture.refresh();

    const ground = this.scene.add.image(0, 0, this.groundKey).setOrigin(0, 0).setDepth(WORLD_GROUND_DEPTH);
    this.objects.push(ground);

    // Walls along top, left and right edges
    for (let x = 0; x < interior.widthTiles; x += 1) {
      const topWall = this.scene.add.image(x * TILE_SIZE_PX, 0, ATLAS_KEY, 'tile_wall_top').setOrigin(0, 0).setDepth(-400);
      this.objects.push(topWall);
      const exitTileX = interior.exits[0]?.approachTile?.x ?? -1;
      if (x < exitTileX - 1 || x > exitTileX + 1) {
        const bottomWall = this.scene.add.image(x * TILE_SIZE_PX, height - TILE_SIZE_PX, ATLAS_KEY, 'tile_wall_face')
          .setOrigin(0, 0)
          .setDepth(height - 4);
        this.objects.push(bottomWall);
      }
    }
    for (let y = 1; y < interior.heightTiles - 1; y += 1) {
      const leftWall = this.scene.add.image(0, y * TILE_SIZE_PX, ATLAS_KEY, 'tile_wall_face').setOrigin(0, 0).setDepth(y * TILE_SIZE_PX + 16);
      const rightWall = this.scene.add.image(width - TILE_SIZE_PX, y * TILE_SIZE_PX, ATLAS_KEY, 'tile_wall_face').setOrigin(0, 0).setDepth(y * TILE_SIZE_PX + 16);
      this.objects.push(leftWall, rightWall);
    }

    // Exit doorway marker
    for (const exit of interior.exits) {
      const pos = vec2OrZero(exit.position);
      const mat = this.scene.add.image(pos.x, height - 14, ATLAS_KEY, 'furn_door_mat').setDepth(-450);
      const hint = this.scene.add.text(pos.x, height - 34, 'Выход', {
        fontFamily: 'system-ui, sans-serif',
        fontSize: '10px',
        color: '#fef3c7',
        backgroundColor: 'rgba(15, 23, 42, 0.7)',
        padding: { x: 4, y: 1 },
      }).setOrigin(0.5).setDepth(height + 10);
      this.objects.push(mat, hint);
    }

    for (const decor of interior.decor) {
      const pos = vec2OrZero(decor.position);
      const frame = interiorDecorFrame(decor.templateId, buildingStyle);
      const img = this.scene.add.image(pos.x, pos.y, ATLAS_KEY, frame).setFlipX(decor.flipX);
      const flat = decor.templateId === 'rug';
      if (flat) {
        img.setOrigin(0.5).setDepth(-300);
      } else {
        img.setOrigin(0.5, 0.85).setDepth(pos.y);
      }
      this.objects.push(img);

      if (decor.templateId === 'fireplace') {
        const fire = this.scene.add.sprite(pos.x, pos.y - 4, ATLAS_KEY, 'fire_0')
          .setDepth(pos.y + 2);
        fire.play('fire_anim');
        this.objects.push(fire);
        if (this.settings.quality === 'high') {
          const glow = this.scene.add.image(pos.x, pos.y, ATLAS_KEY, 'fx_glow_warm')
            .setBlendMode(Phaser.BlendModes.ADD)
            .setScale(1.1)
            .setAlpha(0.85)
            .setDepth(pos.y + 3);
          this.glows.push(glow);
        }
      } else if (decor.templateId === 'lamp' && this.settings.quality === 'high') {
        const glow = this.scene.add.image(pos.x, pos.y - 8, ATLAS_KEY, 'fx_glow_warm')
          .setBlendMode(Phaser.BlendModes.ADD)
          .setScale(0.8)
          .setAlpha(0.65)
          .setDepth(pos.y + 3);
        this.glows.push(glow);
      }
    }

    for (const npc of interior.npcs) {
      const view = createNpcView(this.scene, npc, this.atlas, interior.interiorId, this.content);
      this.npcs.push(view);
    }

    return { width, height, collisions: interior.collisions };
  }

  hide(): void {
    for (const obj of this.objects) obj.destroy();
    for (const npc of this.npcs) destroyNpcView(this.scene, npc);
    for (const glow of this.glows) glow.destroy();
    this.objects = [];
    this.npcs = [];
    this.glows = [];
    if (this.groundKey && this.scene.textures.exists(this.groundKey)) {
      this.scene.textures.remove(this.groundKey);
    }
    this.currentId = '';
    this.groundKey = '';
  }

  destroy(): void {
    this.hide();
  }

  private paintInteriorFloor(
    ctx: CanvasRenderingContext2D,
    interior: InteriorDescriptor,
    width: number,
    height: number,
    style: BuildingStyle,
  ): void {
    ctx.fillStyle = '#141e2e';
    ctx.fillRect(0, 0, width, height);
    const atlasCanvas = this.atlas.texture.canvas;
    const floorBase = style === BuildingStyle.INN ? 'tile_floor_wood' : style === BuildingStyle.SHOP ? 'tile_floor_shop' : 'tile_floor_stone';

    for (let ty = 0; ty < interior.heightTiles; ty += 1) {
      for (let tx = 0; tx < interior.widthTiles; tx += 1) {
        const isWall = ty === 0 || tx === 0 || tx === interior.widthTiles - 1 || (ty === interior.heightTiles - 1 && !isExitTile(interior, tx));
        const variant = (tx + ty) % 2;
        const frame = this.atlas.frames.get(isWall ? 'tile_wall_top' : `${floorBase}_${variant}`);
        if (frame) {
          ctx.drawImage(atlasCanvas, frame.x, frame.y, 32, 32, tx * TILE_SIZE_PX, ty * TILE_SIZE_PX, 32, 32);
        }
      }
    }
  }
}

function isExitTile(interior: InteriorDescriptor, tx: number): boolean {
  for (const exit of interior.exits) {
    if (exit.approachTile?.x === tx) return true;
  }
  return false;
}

function interiorDecorFrame(templateId: string, style: BuildingStyle): string {
  switch (templateId) {
    case 'bar_counter': return 'furn_bar_counter';
    case 'shop_counter': return 'furn_shop_counter';
    case 'barrel': return 'furn_barrel';
    case 'shelf': return 'furn_shelf';
    case 'table_round': return 'furn_table_round';
    case 'table': return 'furn_table';
    case 'fireplace': return 'furn_fireplace';
    case 'stool': return 'furn_stool';
    case 'crate': return 'furn_crate';
    case 'bed': return 'furn_bed';
    case 'wardrobe': return 'furn_wardrobe';
    case 'lamp': return 'decor_lamp';
    case 'rug': return style === BuildingStyle.SHOP ? 'tile_rug_blue' : 'tile_rug_red';
    default: return 'furn_crate';
  }
}
