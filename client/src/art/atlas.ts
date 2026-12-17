import Phaser from 'phaser';
import {
  HAT_COLORS,
  HatPalette,
  ROBE_COLORS,
  RobePalette,
  SCARF_COLORS,
  ScarfPalette,
} from '../game/cosmetics';
import { hash2D } from '../game/math';

export const ATLAS_KEY = 'hogsmeade-winter-atlas';

export interface AtlasFrame {
  name: string;
  x: number;
  y: number;
  width: number;
  height: number;
}

export class WinterAtlas {
  readonly texture: Phaser.Textures.CanvasTexture;
  readonly frames = new Map<string, AtlasFrame>();
  private readonly ctx: CanvasRenderingContext2D;
  private readonly size: number;
  private cursorX = 2;
  private cursorY = 2;
  private rowHeight = 0;
  private dataUrl = '';

  constructor(scene: Phaser.Scene, size = 1024) {
    this.size = size;
    if (scene.textures.exists(ATLAS_KEY)) {
      scene.textures.remove(ATLAS_KEY);
    }
    const texture = scene.textures.createCanvas(ATLAS_KEY, size, size);
    if (!texture) {
      throw new Error('Unable to create procedural winter atlas canvas.');
    }
    this.texture = texture;
    const ctx = texture.context;
    ctx.imageSmoothingEnabled = false;
    ctx.clearRect(0, 0, size, size);
    this.ctx = ctx;
  }

  add(name: string, width: number, height: number, draw: (ctx: CanvasRenderingContext2D, x: number, y: number) => void): AtlasFrame {
    if (this.cursorX + width + 2 > this.size) {
      this.cursorX = 2;
      this.cursorY += this.rowHeight + 2;
      this.rowHeight = 0;
    }
    if (this.cursorY + height + 2 > this.size) {
      throw new Error(`Procedural atlas overflow at frame "${name}" (${width}x${height}).`);
    }
    const x = this.cursorX;
    const y = this.cursorY;
    this.ctx.save();
    this.ctx.beginPath();
    this.ctx.rect(x, y, width, height);
    this.ctx.clip();
    draw(this.ctx, x, y);
    this.ctx.restore();
    this.texture.add(name, 0, x, y, width, height);
    const frame: AtlasFrame = { name, x, y, width, height };
    this.frames.set(name, frame);
    this.cursorX += width + 2;
    this.rowHeight = Math.max(this.rowHeight, height);
    return frame;
  }

  finish(): void {
    this.texture.refresh();
    this.dataUrl = this.texture.canvas.toDataURL('image/png');
  }

  getDataUrl(): string {
    return this.dataUrl;
  }

  applyIcon(element: HTMLElement, frameName: string, scale = 1.5): boolean {
    const frame = this.frames.get(frameName);
    if (!frame) return false;
    element.style.width = `${Math.round(frame.width * scale)}px`;
    element.style.height = `${Math.round(frame.height * scale)}px`;
    element.style.backgroundImage = `url("${this.getDataUrl()}")`;
    element.style.backgroundRepeat = 'no-repeat';
    element.style.backgroundSize = `${this.size * scale}px ${this.size * scale}px`;
    element.style.backgroundPosition = `-${Math.round(frame.x * scale)}px -${Math.round(frame.y * scale)}px`;
    element.style.imageRendering = 'pixelated';
    return true;
  }
}

export function buildWinterAtlas(scene: Phaser.Scene): WinterAtlas {
  const atlas = new WinterAtlas(scene, 1024);

  buildGroundTiles(atlas);
  buildInteriorTiles(atlas);
  buildCharacters(atlas);
  buildOutdoorDecor(atlas);
  buildFurniture(atlas);
  buildEffects(atlas);
  buildItemIcons(atlas);

  atlas.finish();
  return atlas;
}

function rect(ctx: CanvasRenderingContext2D, color: string, x: number, y: number, w: number, h: number): void {
  ctx.fillStyle = color;
  ctx.fillRect(Math.round(x), Math.round(y), Math.round(w), Math.round(h));
}

function buildGroundTiles(atlas: WinterAtlas): void {
  for (let variant = 0; variant < 3; variant += 1) {
    atlas.add(`tile_snow_deep_${variant}`, 32, 32, (ctx, ox, oy) => {
      rect(ctx, '#d9e6f4', ox, oy, 32, 32);
      for (let i = 0; i < 26; i += 1) {
        const px = Math.floor(hash2D(variant + 11, i, 1) * 32);
        const py = Math.floor(hash2D(variant + 23, i, 2) * 32);
        const shade = hash2D(variant + 7, i, 3);
        rect(ctx, shade > 0.6 ? '#cbdcef' : shade > 0.25 ? '#e5eff9' : '#f3f8fd', ox + px, oy + py, shade > 0.85 ? 2 : 1, 1);
      }
      // Soft wind-carved drift curves
      ctx.strokeStyle = '#cddff0';
      ctx.lineWidth = 1;
      ctx.beginPath();
      ctx.moveTo(ox + 2 + variant * 3, oy + 22);
      ctx.quadraticCurveTo(ox + 12, oy + 17 + variant * 2, ox + 26, oy + 21);
      ctx.stroke();
      if (variant === 2) {
        rect(ctx, '#ffffff', ox + 8, oy + 7, 1, 1);
        rect(ctx, '#ffffff', ox + 23, oy + 18, 1, 1);
      }
    });
  }

  for (let variant = 0; variant < 2; variant += 1) {
    atlas.add(`tile_snow_trampled_${variant}`, 32, 32, (ctx, ox, oy) => {
      rect(ctx, '#c3d4e6', ox, oy, 32, 32);
      for (let i = 0; i < 20; i += 1) {
        const px = Math.floor(hash2D(variant + 31, i, 4) * 32);
        const py = Math.floor(hash2D(variant + 17, i, 5) * 32);
        rect(ctx, '#b5c9df', ox + px, oy + py, 2, 1);
      }
      const sx = variant === 0 ? 9 : 17;
      rect(ctx, '#9fb6d0', ox + sx, oy + 8, 4, 6);
      rect(ctx, '#9fb6d0', ox + 24 - sx, oy + 19, 4, 6);
      rect(ctx, '#d3e1ef', ox, oy, 32, 1);
    });
  }

  for (let variant = 0; variant < 2; variant += 1) {
    atlas.add(`tile_snow_cleared_${variant}`, 32, 32, (ctx, ox, oy) => {
      rect(ctx, '#7d8b9d', ox, oy, 32, 32);
      for (let y = 0; y < 4; y += 1) {
        for (let x = 0; x < 4; x += 1) {
          const jx = Math.floor(hash2D(variant, x, y) * 3);
          const jy = Math.floor(hash2D(variant + 5, x, y) * 3);
          rect(ctx, '#6d7b8f', ox + x * 8 + jx, oy + y * 8 + jy, 6, 5);
          rect(ctx, '#95a3b5', ox + x * 8 + jx, oy + y * 8 + jy, 6, 1);
        }
      }
      rect(ctx, '#dce8f5', ox, oy, 32, 2);
      rect(ctx, '#cdddf0', ox, oy + 30, 32, 2);
      rect(ctx, '#dce8f5', ox, oy, 2, 32);
      rect(ctx, '#cdddf0', ox + 30, oy, 2, 32);
    });
  }

  for (let variant = 0; variant < 4; variant += 1) {
    atlas.add(`tile_road_${variant}`, 32, 32, (ctx, ox, oy) => {
      rect(ctx, '#5c6b80', ox, oy, 32, 32);
      for (let row = 0; row < 4; row += 1) {
        const offset = row % 2 === 0 ? 0 : 4;
        for (let col = -1; col < 5; col += 1) {
          const cx = ox + col * 8 + offset;
          const cy = oy + row * 8;
          const tone = hash2D(variant + 3, row, col);
          const stone = tone > 0.66 ? '#77879c' : tone > 0.33 ? '#6b7b91' : '#5f6f85';
          rect(ctx, stone, cx + 1, cy + 1, 6, 6);
          rect(ctx, '#8b9bb0', cx + 1, cy + 1, 6, 1);
          rect(ctx, '#4d5b6f', cx + 1, cy + 6, 6, 1);
          if (hash2D(variant + 19, row, col) > 0.62) {
            rect(ctx, '#dbe7f4', cx + 2, cy + 1, 3, 1);
          }
        }
      }
    });
  }

  const edges: Array<[string, (ctx: CanvasRenderingContext2D, ox: number, oy: number) => void]> = [
    ['n', (ctx, ox, oy) => {
      rect(ctx, '#d9e6f4', ox, oy, 32, 3);
      for (let x = 0; x < 32; x += 4) rect(ctx, '#d9e6f4', ox + x, oy + 3, 3, hash2D(1, x, 0) > 0.5 ? 2 : 1);
    }],
    ['s', (ctx, ox, oy) => {
      rect(ctx, '#b9cde3', ox, oy + 29, 32, 3);
      for (let x = 0; x < 32; x += 4) rect(ctx, '#cbdcf0', ox + x, oy + 27, 3, 2);
    }],
    ['w', (ctx, ox, oy) => {
      rect(ctx, '#d9e6f4', ox, oy, 3, 32);
      for (let y = 0; y < 32; y += 4) rect(ctx, '#d9e6f4', ox + 3, oy + y, 1, 3);
    }],
    ['e', (ctx, ox, oy) => {
      rect(ctx, '#c5d7eb', ox + 29, oy, 3, 32);
      for (let y = 0; y < 32; y += 4) rect(ctx, '#d9e6f4', ox + 28, oy + y, 1, 3);
    }],
  ];
  for (const [dir, drawEdge] of edges) {
    atlas.add(`tile_road_edge_${dir}`, 32, 32, (ctx, ox, oy) => drawEdge(ctx, ox, oy));
  }
}

function buildInteriorTiles(atlas: WinterAtlas): void {
  for (let v = 0; v < 2; v += 1) {
    atlas.add(`tile_floor_wood_${v}`, 32, 32, (ctx, ox, oy) => {
      rect(ctx, '#7a5236', ox, oy, 32, 32);
      for (let row = 0; row < 4; row += 1) {
        const shift = row % 2 === 0 ? 0 : 16;
        rect(ctx, '#5c3b26', ox, oy + row * 8, 32, 1);
        rect(ctx, '#96694a', ox, oy + row * 8 + 1, 32, 1);
        rect(ctx, '#5c3b26', ox + ((shift + v * 8) % 32), oy + row * 8, 1, 8);
        rect(ctx, '#8a5e40', ox + ((shift + 12 + v * 4) % 32), oy + row * 8 + 3, 5, 1);
      }
    });
    atlas.add(`tile_floor_stone_${v}`, 32, 32, (ctx, ox, oy) => {
      rect(ctx, '#6b625c', ox, oy, 32, 32);
      for (let row = 0; row < 2; row += 1) {
        for (let col = 0; col < 2; col += 1) {
          const shade = (row + col + v) % 2 === 0 ? '#7c726b' : '#736962';
          rect(ctx, shade, ox + col * 16 + 1, oy + row * 16 + 1, 14, 14);
          rect(ctx, '#8c827a', ox + col * 16 + 1, oy + row * 16 + 1, 14, 1);
        }
      }
    });
    atlas.add(`tile_floor_shop_${v}`, 32, 32, (ctx, ox, oy) => {
      const a = (v === 0 ? 0 : 1) % 2 === 0;
      rect(ctx, a ? '#9c6b4f' : '#8e5f45', ox, oy, 32, 32);
      for (let y = 0; y < 32; y += 8) {
        for (let x = 0; x < 32; x += 8) {
          if (((x + y) / 8) % 2 === 0) rect(ctx, '#a97859', ox + x, oy + y, 8, 8);
          rect(ctx, '#7d5139', ox + x, oy + y, 8, 1);
          rect(ctx, '#7d5139', ox + x, oy + y, 1, 8);
        }
      }
    });
  }

  atlas.add('tile_wall_top', 32, 32, (ctx, ox, oy) => {
    rect(ctx, '#4a3428', ox, oy, 32, 32);
    rect(ctx, '#5d4333', ox, oy, 32, 6);
    rect(ctx, '#dce8f5', ox, oy, 32, 4);
    rect(ctx, '#b9cde3', ox, oy + 4, 32, 2);
  });
  atlas.add('tile_wall_face', 32, 32, (ctx, ox, oy) => {
    rect(ctx, '#6b4c3a', ox, oy, 32, 32);
    rect(ctx, '#7d5b45', ox + 2, oy + 2, 12, 12);
    rect(ctx, '#7d5b45', ox + 18, oy + 2, 12, 12);
    rect(ctx, '#7d5b45', ox + 2, oy + 18, 28, 12);
    rect(ctx, '#4a3428', ox, oy + 14, 32, 3);
    rect(ctx, '#4a3428', ox + 15, oy, 2, 14);
  });
  atlas.add('tile_rug_red', 32, 32, (ctx, ox, oy) => {
    rect(ctx, '#7f1d1d', ox, oy, 32, 32);
    rect(ctx, '#b45309', ox + 2, oy + 2, 28, 28);
    rect(ctx, '#991b1b', ox + 4, oy + 4, 24, 24);
    rect(ctx, '#fca5a5', ox + 14, oy + 14, 4, 4);
  });
  atlas.add('tile_rug_blue', 32, 32, (ctx, ox, oy) => {
    rect(ctx, '#1e3a8a', ox, oy, 32, 32);
    rect(ctx, '#d4a017', ox + 2, oy + 2, 28, 28);
    rect(ctx, '#1e40af', ox + 4, oy + 4, 24, 24);
    rect(ctx, '#bfdbfe', ox + 14, oy + 14, 4, 4);
  });
}

type CharacterDirection = 'down' | 'left' | 'right' | 'up';
type CharacterPose = 'idle' | 'walk0' | 'walk1' | 'sit';

function buildCharacters(atlas: WinterAtlas): void {
  const dirs: readonly CharacterDirection[] = ['down', 'left', 'right', 'up'];
  const poses: readonly CharacterPose[] = ['idle', 'walk0', 'walk1', 'sit'];
  for (const [robeKey, palette] of Object.entries(ROBE_COLORS)) {
    for (const dir of dirs) {
      for (const pose of poses) {
        atlas.add(`char_body_${robeKey}_${dir}_${pose}`, 32, 48, (ctx, ox, oy) => {
          drawWizardBody(ctx, ox, oy, dir, pose, palette);
        });
      }
    }
  }

  for (const [scarfKey, palette] of Object.entries(SCARF_COLORS)) {
    for (const dir of dirs) {
      for (const pose of poses) {
        atlas.add(`char_scarf_${scarfKey}_${dir}_${pose}`, 32, 48, (ctx, ox, oy) => {
          drawWizardScarf(ctx, ox, oy, dir, pose, palette);
        });
      }
    }
  }

  for (const [hatKey, palette] of Object.entries(HAT_COLORS)) {
    for (const dir of dirs) {
      for (const pose of poses) {
        atlas.add(`char_hat_${hatKey}_${dir}_${pose}`, 32, 48, (ctx, ox, oy) => {
          drawWizardHat(ctx, ox, oy, dir, pose, palette);
        });
      }
    }
  }

  const npcConfigs: Array<[string, string, string, string]> = [
    ['npc_barkeeper', '#5b3a29', '#e5e7eb', '#7f1d1d'],
    ['npc_shopkeeper', '#3f6212', '#fef3c7', '#365314'],
    ['npc_resident', '#6d28d9', '#e9d5ff', '#4c1d95'],
    ['npc_patron', '#374151', '#d1d5db', '#1f2937'],
    ['npc_villager', '#1e40af', '#dbeafe', '#1e3a8a'],
    ['npc_spell_teacher', '#6d28d9', '#fef08a', '#4c1d95'],
  ];
  for (const [key, coat, apron, hat] of npcConfigs) {
    atlas.add(key, 32, 48, (ctx, ox, oy) => {
      drawWizardBody(ctx, ox, oy, 'down', 'idle', { robe: coat, dark: '#1f2937', light: apron });
      drawWizardScarf(ctx, ox, oy, 'down', 'idle', { scarf: apron, scarfStripe: hat });
      drawWizardHat(ctx, ox, oy, 'down', 'idle', { hat, hatLight: apron });
    });
  }

  atlas.add('fx_foam_moustache', 16, 8, (ctx, ox, oy) => {
    rect(ctx, '#fffbeb', ox + 2, oy + 2, 12, 4);
    rect(ctx, '#ffffff', ox + 1, oy + 3, 14, 3);
    rect(ctx, '#ffffff', ox + 4, oy + 1, 3, 2);
    rect(ctx, '#ffffff', ox + 9, oy + 1, 3, 2);
    rect(ctx, '#e5e7eb', ox + 3, oy + 6, 2, 1);
    rect(ctx, '#e5e7eb', ox + 11, oy + 6, 2, 1);
  });
}

function drawWizardBody(
  ctx: CanvasRenderingContext2D,
  ox: number,
  oy: number,
  dir: CharacterDirection,
  pose: CharacterPose,
  p: RobePalette,
): void {
  const bob = pose === 'walk0' ? -1 : pose === 'walk1' ? 0 : 0;
  const legOffset = pose === 'walk0' ? 2 : pose === 'walk1' ? -2 : 0;
  const baseY = oy + (pose === 'sit' ? 6 : 0);

  // Soft ground shadow
  ctx.fillStyle = 'rgba(30, 45, 66, 0.28)';
  ctx.fillRect(ox + 8, oy + 43, 16, 3);

  if (pose !== 'sit') {
    const leftBootY = baseY + 40 + (legOffset > 0 ? -2 : 0);
    const rightBootY = baseY + 40 + (legOffset < 0 ? -2 : 0);
    rect(ctx, '#1e293b', ox + 10 + Math.min(0, legOffset), leftBootY, 5, 5);
    rect(ctx, '#1e293b', ox + 17 + Math.max(0, legOffset), rightBootY, 5, 5);
    rect(ctx, '#0f172a', ox + 10 + Math.min(0, legOffset), leftBootY + 4, 5, 1);
    rect(ctx, '#0f172a', ox + 17 + Math.max(0, legOffset), rightBootY + 4, 5, 1);
  } else {
    rect(ctx, '#1e293b', ox + 9, baseY + 38, 6, 4);
    rect(ctx, '#1e293b', ox + 17, baseY + 38, 6, 4);
  }

  const robeBottom = baseY + 40;
  const robeTop = baseY + 24 + bob;
  // Robe body with flared winter cut
  rect(ctx, '#1e293b', ox + 8, robeTop, 16, robeBottom - robeTop);
  rect(ctx, p.robe, ox + 9, robeTop + 1, 14, robeBottom - robeTop - 2);
  rect(ctx, p.dark, ox + 9, robeBottom - 6, 14, 5);
  rect(ctx, p.light, ox + 10, robeTop + 2, 2, robeBottom - robeTop - 8);
  rect(ctx, '#e5e7eb', ox + 9, robeBottom - 3, 14, 2); // snow/fur hem
  // Belt
  rect(ctx, '#3f2d20', ox + 9, baseY + 30 + bob, 14, 2);
  rect(ctx, '#fbbf24', ox + 15, baseY + 30 + bob, 2, 2);

  // Arms / sleeves
  if (dir === 'left' || dir === 'right') {
    const sign = dir === 'right' ? 1 : -1;
    const handX = sign > 0 ? ox + 23 : ox + 6;
    rect(ctx, '#1e293b', handX - 1, baseY + 25 + bob, 5, 10);
    rect(ctx, p.robe, handX, baseY + 26 + bob, 3, 7);
    rect(ctx, '#f1c27d', handX, baseY + 33 + bob, 3, 3);
    // Wand
    const wandX = sign > 0 ? handX + 2 : handX - 3;
    rect(ctx, '#5c3b26', wandX, baseY + 22 + bob, 1, 11);
    rect(ctx, '#fef08a', wandX - 1, baseY + 21 + bob, 3, 2);
  } else {
    rect(ctx, '#1e293b', ox + 7, baseY + 25 + bob, 3, 9);
    rect(ctx, '#1e293b', ox + 22, baseY + 25 + bob, 3, 9);
    rect(ctx, p.robe, ox + 8, baseY + 26 + bob, 2, 6);
    rect(ctx, p.robe, ox + 22, baseY + 26 + bob, 2, 6);
  }

  // Head
  const headY = baseY + 14 + bob;
  rect(ctx, '#1e293b', ox + 10, headY, 12, 11);
  rect(ctx, '#f1c27d', ox + 11, headY + 1, 10, 9);
  rect(ctx, '#d99b62', ox + 11, headY + 8, 10, 2);

  if (dir === 'down') {
    rect(ctx, '#1e293b', ox + 12, headY + 4, 2, 2);
    rect(ctx, '#1e293b', ox + 18, headY + 4, 2, 2);
    rect(ctx, '#e88b7d', ox + 11, headY + 6, 2, 1);
    rect(ctx, '#e88b7d', ox + 19, headY + 6, 2, 1);
  } else if (dir === 'left') {
    rect(ctx, '#1e293b', ox + 11, headY + 4, 2, 2);
    rect(ctx, '#e88b7d', ox + 10, headY + 6, 2, 1);
  } else if (dir === 'right') {
    rect(ctx, '#1e293b', ox + 19, headY + 4, 2, 2);
    rect(ctx, '#e88b7d', ox + 20, headY + 6, 2, 1);
  } else {
    rect(ctx, '#6b442a', ox + 11, headY + 1, 10, 8);
    rect(ctx, '#5c3b26', ox + 10, headY + 5, 12, 4);
  }

  // Snow dust on shoulders
  rect(ctx, '#e2e8f0', ox + 9, robeTop, 4, 1);
  rect(ctx, '#e2e8f0', ox + 19, robeTop, 4, 1);
}

function drawWizardScarf(
  ctx: CanvasRenderingContext2D,
  ox: number,
  oy: number,
  dir: CharacterDirection,
  pose: CharacterPose,
  p: ScarfPalette,
): void {
  const bob = pose === 'walk0' ? -1 : pose === 'walk1' ? 0 : 0;
  const baseY = oy + (pose === 'sit' ? 6 : 0);

  // Winter scarf wrapped around neck with trailing tail
  const scarfY = baseY + 23 + bob;
  rect(ctx, p.scarf, ox + 9, scarfY, 14, 3);
  rect(ctx, p.scarfStripe, ox + 13, scarfY, 2, 3);
  if (dir === 'left') {
    rect(ctx, p.scarf, ox + 20, scarfY + 2, 3, 7);
    rect(ctx, p.scarfStripe, ox + 20, scarfY + 5, 3, 1);
  } else {
    rect(ctx, p.scarf, ox + 9, scarfY + 2, 3, 7);
    rect(ctx, p.scarfStripe, ox + 9, scarfY + 5, 3, 1);
  }
}

function drawWizardHat(
  ctx: CanvasRenderingContext2D,
  ox: number,
  oy: number,
  dir: CharacterDirection,
  pose: CharacterPose,
  p: HatPalette,
): void {
  const bob = pose === 'walk0' ? -1 : pose === 'walk1' ? 0 : 0;
  const baseY = oy + (pose === 'sit' ? 6 : 0);
  const headY = baseY + 14 + bob;

  // Pointed winter hat with snowy brim and pompom
  const hatY = headY - 1;
  rect(ctx, '#1e293b', ox + 8, hatY - 2, 16, 3);
  rect(ctx, '#f8fafc', ox + 9, hatY - 2, 14, 2);
  rect(ctx, '#cbd5e1', ox + 9, hatY, 14, 1);
  const lean = dir === 'left' ? -2 : dir === 'right' ? 2 : 1;
  rect(ctx, p.hat, ox + 10, hatY - 6, 12, 4);
  rect(ctx, p.hat, ox + 12 + lean, hatY - 10, 8, 4);
  rect(ctx, p.hat, ox + 14 + lean * 2, hatY - 13, 4, 3);
  rect(ctx, p.hatLight, ox + 10, hatY - 6, 2, 4);
  rect(ctx, '#ffffff', ox + 13 + lean * 2, hatY - 15, 4, 3);
}

function buildOutdoorDecor(atlas: WinterAtlas): void {
  atlas.add('decor_lamp', 24, 56, (ctx, ox, oy) => {
    ctx.fillStyle = 'rgba(15,23,42,0.3)';
    ctx.fillRect(ox + 5, oy + 51, 14, 3);
    rect(ctx, '#1f2937', ox + 9, oy + 18, 6, 34);
    rect(ctx, '#4b5563', ox + 10, oy + 18, 2, 34);
    rect(ctx, '#111827', ox + 6, oy + 50, 12, 4);
    rect(ctx, '#e2e8f0', ox + 6, oy + 50, 12, 1);
    // Lantern cage
    rect(ctx, '#111827', ox + 4, oy + 5, 16, 14);
    rect(ctx, '#fbbf24', ox + 6, oy + 7, 12, 10);
    rect(ctx, '#fef3c7', ox + 8, oy + 8, 8, 8);
    rect(ctx, '#f59e0b', ox + 11, oy + 11, 2, 5);
    rect(ctx, '#111827', ox + 11, oy + 6, 2, 12);
    rect(ctx, '#111827', ox + 5, oy + 3, 14, 3);
    rect(ctx, '#f8fafc', ox + 4, oy + 2, 16, 2);
    rect(ctx, '#111827', ox + 10, oy, 4, 3);
  });

  atlas.add('decor_bench', 40, 28, (ctx, ox, oy) => {
    ctx.fillStyle = 'rgba(15,23,42,0.25)';
    ctx.fillRect(ox + 3, oy + 23, 34, 3);
    rect(ctx, '#3f2d20', ox + 5, oy + 16, 4, 10);
    rect(ctx, '#3f2d20', ox + 31, oy + 16, 4, 10);
    rect(ctx, '#4a3428', ox + 2, oy + 2, 36, 12);
    rect(ctx, '#7c5236', ox + 3, oy + 3, 34, 10);
    rect(ctx, '#f1f5f9', ox + 2, oy + 2, 36, 4);
    rect(ctx, '#cbd5e1', ox + 2, oy + 6, 36, 1);
    rect(ctx, '#4a3428', ox + 1, oy + 14, 38, 6);
    rect(ctx, '#8b5e3c', ox + 2, oy + 15, 36, 4);
    rect(ctx, '#e2e8f0', ox + 4, oy + 14, 32, 2);
  });

  atlas.add('decor_bench_v', 28, 40, (ctx, ox, oy) => {
    ctx.fillStyle = 'rgba(15,23,42,0.25)';
    ctx.fillRect(ox + 4, oy + 35, 20, 3);
    rect(ctx, '#3f2d20', ox + 3, oy + 4, 22, 4);
    rect(ctx, '#7c5236', ox + 4, oy + 5, 20, 2);
    rect(ctx, '#f1f5f9', ox + 3, oy + 4, 22, 1);
    rect(ctx, '#4a3428', ox + 6, oy + 9, 16, 26);
    rect(ctx, '#8b5e3c', ox + 7, oy + 10, 14, 24);
    rect(ctx, '#e2e8f0', ox + 7, oy + 10, 3, 24);
    rect(ctx, '#3f2d20', ox + 7, oy + 34, 4, 4);
    rect(ctx, '#3f2d20', ox + 17, oy + 34, 4, 4);
  });

  for (let v = 0; v < 2; v += 1) {
    atlas.add(`decor_snowdrift_${v}`, 40, 26, (ctx, ox, oy) => {
      ctx.fillStyle = 'rgba(30,45,66,0.2)';
      ctx.fillRect(ox + 3, oy + 21, 34, 3);
      rect(ctx, '#b8cde4', ox + 2, oy + 14, 36, 8);
      rect(ctx, '#d6e4f2', ox + 5, oy + 8, 30, 12);
      rect(ctx, '#e8f1fa', ox + 10, oy + 4 + v * 2, 20, 12);
      rect(ctx, '#ffffff', ox + 12, oy + 4 + v * 2, 12, 2);
      rect(ctx, '#a3bdd9', ox + 4, oy + 19, 32, 2);
    });
  }

  atlas.add('decor_snowman', 32, 44, (ctx, ox, oy) => {
    ctx.fillStyle = 'rgba(15,23,42,0.25)';
    ctx.fillRect(ox + 5, oy + 40, 22, 3);
    // Stick arms
    rect(ctx, '#5c3b26', ox + 1, oy + 18, 7, 2);
    rect(ctx, '#5c3b26', ox + 3, oy + 15, 2, 4);
    rect(ctx, '#5c3b26', ox + 24, oy + 18, 7, 2);
    rect(ctx, '#5c3b26', ox + 27, oy + 15, 2, 4);
    // Body
    rect(ctx, '#94a3b8', ox + 6, oy + 22, 20, 19);
    rect(ctx, '#e2e8f0', ox + 7, oy + 21, 18, 19);
    rect(ctx, '#ffffff', ox + 9, oy + 22, 12, 16);
    rect(ctx, '#94a3b8', ox + 8, oy + 8, 16, 15);
    rect(ctx, '#f8fafc', ox + 9, oy + 7, 14, 15);
    // Face
    rect(ctx, '#111827', ox + 12, oy + 12, 2, 2);
    rect(ctx, '#111827', ox + 18, oy + 12, 2, 2);
    rect(ctx, '#ea580c', ox + 14, oy + 15, 6, 2);
    // Scarf
    rect(ctx, '#b91c1c', ox + 8, oy + 21, 16, 4);
    rect(ctx, '#b91c1c', ox + 18, oy + 24, 4, 8);
    // Buttons
    rect(ctx, '#1e293b', ox + 15, oy + 28, 2, 2);
    rect(ctx, '#1e293b', ox + 15, oy + 33, 2, 2);
    // Bucket hat
    rect(ctx, '#374151', ox + 8, oy + 5, 16, 3);
    rect(ctx, '#4b5563', ox + 10, oy, 12, 6);
    rect(ctx, '#e2e8f0', ox + 10, oy, 12, 2);
  });

  atlas.add('decor_cart', 48, 36, (ctx, ox, oy) => {
    ctx.fillStyle = 'rgba(15,23,42,0.25)';
    ctx.fillRect(ox + 4, oy + 30, 40, 4);
    rect(ctx, '#3f2d20', ox + 6, oy + 10, 34, 18);
    rect(ctx, '#7c5236', ox + 7, oy + 11, 32, 15);
    rect(ctx, '#5c3b26', ox + 7, oy + 16, 32, 2);
    rect(ctx, '#5c3b26', ox + 7, oy + 21, 32, 2);
    rect(ctx, '#f1f5f9', ox + 6, oy + 9, 34, 3);
    // Cargo sacks
    rect(ctx, '#b45309', ox + 12, oy + 4, 10, 7);
    rect(ctx, '#d97706', ox + 23, oy + 3, 11, 8);
    rect(ctx, '#fef3c7', ox + 12, oy + 4, 22, 2);
    // Wheels
    rect(ctx, '#1f2937', ox + 8, oy + 24, 10, 10);
    rect(ctx, '#6b7280', ox + 10, oy + 26, 6, 6);
    rect(ctx, '#1f2937', ox + 28, oy + 24, 10, 10);
    rect(ctx, '#6b7280', ox + 30, oy + 26, 6, 6);
    // Handles
    rect(ctx, '#5c3b26', ox + 39, oy + 14, 8, 2);
    rect(ctx, '#5c3b26', ox + 39, oy + 20, 8, 2);
  });

  atlas.add('decor_sign', 28, 44, (ctx, ox, oy) => {
    ctx.fillStyle = 'rgba(15,23,42,0.25)';
    ctx.fillRect(ox + 8, oy + 40, 12, 3);
    rect(ctx, '#3f2d20', ox + 12, oy + 12, 4, 30);
    rect(ctx, '#7c5236', ox + 13, oy + 12, 2, 30);
    rect(ctx, '#3f2d20', ox + 2, oy + 8, 24, 16);
    rect(ctx, '#8b5e3c', ox + 3, oy + 9, 22, 14);
    rect(ctx, '#f8fafc', ox + 2, oy + 7, 24, 3);
    rect(ctx, '#fbbf24', ox + 8, oy + 13, 12, 6);
    rect(ctx, '#78350f', ox + 10, oy + 15, 8, 2);
  });

  for (let v = 0; v < 2; v += 1) {
    const w = v === 0 ? 56 : 44;
    const h = v === 0 ? 80 : 64;
    atlas.add(`decor_fir_${v}`, w, h, (ctx, ox, oy) => {
      ctx.fillStyle = 'rgba(15,23,42,0.28)';
      ctx.fillRect(ox + w * 0.2, oy + h - 5, w * 0.6, 4);
      rect(ctx, '#4a2e1f', ox + w / 2 - 3, oy + h - 16, 6, 13);
      const tiers = v === 0 ? 5 : 4;
      for (let t = 0; t < tiers; t += 1) {
        const ty = oy + 8 + t * ((h - 22) / tiers);
        const halfW = 6 + t * ((w / 2 - 6) / (tiers - 1));
        const th = (h - 18) / tiers + 5;
        rect(ctx, '#14532d', ox + w / 2 - halfW, ty + 4, halfW * 2, th);
        rect(ctx, '#166534', ox + w / 2 - halfW + 2, ty + 2, halfW * 2 - 4, th - 2);
        rect(ctx, '#1d7a43', ox + w / 2 - halfW + 4, ty + 3, Math.max(2, halfW - 2), 2);
        // Snow on branches
        rect(ctx, '#f0f7ff', ox + w / 2 - halfW + 1, ty + 2, halfW * 2 - 2, 3);
        rect(ctx, '#cbdff0', ox + w / 2 - halfW + 3, ty + 5, halfW, 2);
      }
      rect(ctx, '#ffffff', ox + w / 2 - 2, oy + 2, 4, 5);
    });
  }

  atlas.add('decor_castle_tower', 64, 80, (ctx, ox, oy) => {
    ctx.fillStyle = 'rgba(15,23,42,0.3)';
    ctx.fillRect(ox + 7, oy + 74, 50, 4);
    rect(ctx, '#3f4653', ox + 12, oy + 22, 40, 52);
    rect(ctx, '#596273', ox + 16, oy + 20, 32, 52);
    rect(ctx, '#737e8f', ox + 18, oy + 24, 6, 42);
    rect(ctx, '#303744', ox + 27, oy + 47, 12, 27);
    rect(ctx, '#171e29', ox + 30, oy + 52, 6, 22);
    rect(ctx, '#4b5563', ox + 8, oy + 14, 12, 14);
    rect(ctx, '#4b5563', ox + 26, oy + 8, 12, 20);
    rect(ctx, '#4b5563', ox + 44, oy + 16, 12, 12);
    rect(ctx, '#dbe7f4', ox + 8, oy + 12, 12, 4);
    rect(ctx, '#dbe7f4', ox + 26, oy + 6, 12, 4);
    rect(ctx, '#dbe7f4', ox + 44, oy + 14, 12, 4);
    for (let y = 30; y < 68; y += 12) {
      rect(ctx, '#414a59', ox + 16, oy + y, 32, 2);
      rect(ctx, '#8994a5', ox + 18 + (y % 24), oy + y - 5, 10, 4);
    }
  });

  atlas.add('decor_castle_wall', 88, 52, (ctx, ox, oy) => {
    ctx.fillStyle = 'rgba(15,23,42,0.25)';
    ctx.fillRect(ox + 4, oy + 46, 80, 4);
    rect(ctx, '#454e5d', ox + 5, oy + 18, 78, 28);
    for (let row = 0; row < 3; row += 1) {
      for (let col = 0; col < 7; col += 1) {
        const x = ox + 7 + col * 11 + (row % 2) * 5;
        rect(ctx, (row + col) % 3 === 0 ? '#687385' : '#596474', x, oy + 20 + row * 8, 9, 6);
      }
    }
    rect(ctx, '#4b5563', ox + 4, oy + 10, 14, 12);
    rect(ctx, '#4b5563', ox + 25, oy + 14, 14, 8);
    rect(ctx, '#4b5563', ox + 50, oy + 6, 14, 16);
    rect(ctx, '#4b5563', ox + 72, oy + 13, 12, 9);
    rect(ctx, '#e2ecf7', ox + 4, oy + 8, 14, 4);
    rect(ctx, '#e2ecf7', ox + 50, oy + 4, 14, 4);
    rect(ctx, '#cbd9e8', ox + 72, oy + 11, 12, 3);
  });

  atlas.add('decor_rubble', 36, 26, (ctx, ox, oy) => {
    ctx.fillStyle = 'rgba(15,23,42,0.22)';
    ctx.fillRect(ox + 3, oy + 21, 30, 3);
    rect(ctx, '#4b5563', ox + 4, oy + 13, 12, 8);
    rect(ctx, '#6b7280', ox + 13, oy + 7, 13, 14);
    rect(ctx, '#7c8798', ox + 16, oy + 8, 8, 4);
    rect(ctx, '#454e5d', ox + 25, oy + 15, 8, 6);
    rect(ctx, '#e4edf7', ox + 13, oy + 5, 10, 3);
  });
}

function buildFurniture(atlas: WinterAtlas): void {
  atlas.add('furn_bar_counter', 64, 40, (ctx, ox, oy) => {
    rect(ctx, '#2b1b12', ox + 1, oy + 10, 62, 28);
    rect(ctx, '#5c3b26', ox + 2, oy + 11, 60, 26);
    for (let x = 6; x < 60; x += 12) rect(ctx, '#3f2a1c', ox + x, oy + 14, 2, 20);
    rect(ctx, '#8b5e3c', ox, oy + 4, 64, 9);
    rect(ctx, '#a97859', ox + 1, oy + 5, 62, 3);
    rect(ctx, '#d4a017', ox, oy + 12, 64, 2);
    // Mugs on counter
    rect(ctx, '#d97706', ox + 12, oy, 6, 6);
    rect(ctx, '#fffbeb', ox + 12, oy, 6, 2);
    rect(ctx, '#d97706', ox + 42, oy + 1, 6, 5);
    rect(ctx, '#fffbeb', ox + 42, oy + 1, 6, 2);
  });

  atlas.add('furn_shop_counter', 96, 36, (ctx, ox, oy) => {
    rect(ctx, '#2b1b12', ox + 1, oy + 8, 94, 26);
    rect(ctx, '#6d4c33', ox + 2, oy + 9, 92, 24);
    rect(ctx, '#8b5e3c', ox, oy + 3, 96, 8);
    rect(ctx, '#a97859', ox + 1, oy + 4, 94, 2);
    rect(ctx, '#fbbf24', ox + 20, oy, 10, 5);
    rect(ctx, '#ec4899', ox + 44, oy, 10, 5);
    rect(ctx, '#60a5fa', ox + 68, oy, 10, 5);
  });

  atlas.add('furn_barrel', 28, 36, (ctx, ox, oy) => {
    rect(ctx, '#2b1b12', ox + 3, oy + 2, 22, 32);
    rect(ctx, '#7c5236', ox + 4, oy + 3, 20, 30);
    rect(ctx, '#96694a', ox + 6, oy + 3, 5, 30);
    rect(ctx, '#4b5563', ox + 3, oy + 6, 22, 3);
    rect(ctx, '#4b5563', ox + 3, oy + 26, 22, 3);
    rect(ctx, '#e2e8f0', ox + 5, oy + 2, 18, 2);
  });

  atlas.add('furn_shelf', 64, 36, (ctx, ox, oy) => {
    rect(ctx, '#3f2a1c', ox, oy + 2, 64, 32);
    rect(ctx, '#6b4c36', ox + 2, oy + 4, 60, 28);
    rect(ctx, '#3f2a1c', ox + 2, oy + 16, 60, 3);
    for (let i = 0; i < 5; i += 1) {
      const colors = ['#ef4444', '#3b82f6', '#22c55e', '#eab308', '#a855f7'];
      rect(ctx, colors[i], ox + 6 + i * 11, oy + 7, 5, 9);
      rect(ctx, '#fef3c7', ox + 6 + i * 11, oy + 6, 5, 2);
      rect(ctx, colors[(i + 2) % 5], ox + 8 + i * 11, oy + 21, 6, 8);
    }
    rect(ctx, '#f1f5f9', ox, oy + 1, 64, 2);
  });

  atlas.add('furn_table_round', 56, 52, (ctx, ox, oy) => {
    ctx.fillStyle = 'rgba(15,23,42,0.25)';
    ctx.fillRect(ox + 10, oy + 42, 36, 6);
    rect(ctx, '#3f2a1c', ox + 24, oy + 26, 8, 18);
    rect(ctx, '#3f2a1c', ox + 14, oy + 42, 28, 4);
    ctx.fillStyle = '#3f2a1c';
    ctx.beginPath();
    ctx.ellipse(ox + 28, oy + 24, 27, 21, 0, 0, Math.PI * 2);
    ctx.fill();
    ctx.fillStyle = '#8b5e3c';
    ctx.beginPath();
    ctx.ellipse(ox + 28, oy + 22, 25, 19, 0, 0, Math.PI * 2);
    ctx.fill();
    ctx.strokeStyle = '#a97859';
    ctx.lineWidth = 2;
    ctx.beginPath();
    ctx.ellipse(ox + 28, oy + 22, 19, 14, 0, 0, Math.PI * 2);
    ctx.stroke();
    rect(ctx, '#fbbf24', ox + 18, oy + 16, 4, 5);
    rect(ctx, '#fef3c7', ox + 18, oy + 15, 4, 2);
    rect(ctx, '#60a5fa', ox + 34, oy + 24, 4, 5);
  });

  atlas.add('furn_table', 56, 36, (ctx, ox, oy) => {
    rect(ctx, '#3f2a1c', ox + 6, oy + 22, 4, 12);
    rect(ctx, '#3f2a1c', ox + 46, oy + 22, 4, 12);
    rect(ctx, '#3f2a1c', ox + 2, oy + 8, 52, 18);
    rect(ctx, '#8b5e3c', ox + 3, oy + 9, 50, 15);
    rect(ctx, '#a97859', ox + 3, oy + 9, 50, 3);
    rect(ctx, '#fbbf24', ox + 24, oy + 4, 5, 6);
    rect(ctx, '#fef3c7', ox + 24, oy + 3, 5, 2);
  });

  atlas.add('furn_fireplace', 56, 48, (ctx, ox, oy) => {
    rect(ctx, '#374151', ox + 2, oy + 4, 52, 42);
    for (let y = 0; y < 5; y += 1) {
      for (let x = 0; x < 6; x += 1) {
        rect(ctx, (x + y) % 2 === 0 ? '#4b5563' : '#6b7280', ox + 4 + x * 8, oy + 6 + y * 7, 7, 6);
      }
    }
    rect(ctx, '#1f2937', ox + 12, oy + 18, 32, 26);
    rect(ctx, '#0f172a', ox + 14, oy + 20, 28, 24);
    rect(ctx, '#78350f', ox + 16, oy + 36, 24, 4);
    rect(ctx, '#f8fafc', ox, oy + 3, 56, 4);
    rect(ctx, '#9ca3af', ox, oy + 7, 56, 3);
  });

  for (let f = 0; f < 3; f += 1) {
    atlas.add(`fire_${f}`, 20, 24, (ctx, ox, oy) => {
      rect(ctx, '#dc2626', ox + 3, oy + 12, 14, 10);
      rect(ctx, '#f97316', ox + 5, oy + 6 + (f % 2) * 2, 10, 14);
      rect(ctx, '#fbbf24', ox + 7, oy + 9 + ((f + 1) % 2) * 3, 6, 11);
      rect(ctx, '#fef08a', ox + 9, oy + 13, 3, 7);
    });
  }

  atlas.add('furn_stool', 20, 20, (ctx, ox, oy) => {
    rect(ctx, '#3f2a1c', ox + 3, oy + 8, 3, 10);
    rect(ctx, '#3f2a1c', ox + 14, oy + 8, 3, 10);
    rect(ctx, '#3f2a1c', ox + 2, oy + 3, 16, 9);
    rect(ctx, '#8b5e3c', ox + 3, oy + 4, 14, 7);
    rect(ctx, '#a97859', ox + 3, oy + 4, 14, 2);
  });

  atlas.add('furn_crate', 28, 28, (ctx, ox, oy) => {
    rect(ctx, '#3f2a1c', ox + 1, oy + 1, 26, 26);
    rect(ctx, '#8b5e3c', ox + 2, oy + 2, 24, 24);
    rect(ctx, '#5c3b26', ox + 2, oy + 8, 24, 2);
    rect(ctx, '#5c3b26', ox + 2, oy + 18, 24, 2);
    rect(ctx, '#5c3b26', ox + 13, oy + 2, 2, 24);
    rect(ctx, '#e2e8f0', ox + 2, oy + 2, 24, 2);
  });

  atlas.add('furn_bed', 56, 88, (ctx, ox, oy) => {
    rect(ctx, '#3f2a1c', ox + 2, oy + 2, 52, 84);
    rect(ctx, '#7c5236', ox + 4, oy + 4, 48, 80);
    rect(ctx, '#f8fafc', ox + 6, oy + 8, 44, 72);
    rect(ctx, '#7f1d1d', ox + 6, oy + 28, 44, 52);
    rect(ctx, '#991b1b', ox + 8, oy + 30, 40, 48);
    rect(ctx, '#fca5a5', ox + 6, oy + 28, 44, 3);
    rect(ctx, '#ffffff', ox + 10, oy + 12, 36, 14);
    rect(ctx, '#e2e8f0', ox + 10, oy + 23, 36, 3);
  });

  atlas.add('furn_wardrobe', 36, 56, (ctx, ox, oy) => {
    rect(ctx, '#2b1b12', ox + 2, oy + 2, 32, 52);
    rect(ctx, '#6b4c36', ox + 3, oy + 3, 30, 50);
    rect(ctx, '#8b5e3c', ox + 5, oy + 5, 12, 46);
    rect(ctx, '#8b5e3c', ox + 19, oy + 5, 12, 46);
    rect(ctx, '#fbbf24', ox + 15, oy + 28, 2, 4);
    rect(ctx, '#fbbf24', ox + 19, oy + 28, 2, 4);
    rect(ctx, '#f1f5f9', ox + 2, oy + 2, 32, 3);
  });

  atlas.add('furn_door_mat', 28, 14, (ctx, ox, oy) => {
    rect(ctx, '#3f2a1c', ox, oy, 28, 14);
    rect(ctx, '#a16207', ox + 2, oy + 2, 24, 10);
    rect(ctx, '#fef08a', ox + 10, oy + 5, 8, 4);
  });
}

function buildEffects(atlas: WinterAtlas): void {
  for (let f = 0; f < 3; f += 1) {
    atlas.add(`proj_snowball_${f}`, 12, 12, (ctx, ox, oy) => {
      rect(ctx, '#94a3b8', ox + 2, oy + 1, 8, 10);
      rect(ctx, '#cbd5e1', ox + 1, oy + 2, 10, 8);
      rect(ctx, '#ffffff', ox + 2, oy + 2, 7, 6);
      rect(ctx, '#e2e8f0', ox + 3 + f * 2, oy + 8, 3, 2);
    });
  }

  for (let f = 0; f < 3; f += 1) {
    atlas.add(`fx_puff_${f}`, 24, 24, (ctx, ox, oy) => {
      const r = 4 + f * 4;
      ctx.fillStyle = `rgba(241, 245, 249, ${0.95 - f * 0.28})`;
      ctx.beginPath();
      ctx.arc(ox + 12, oy + 12, r, 0, Math.PI * 2);
      ctx.fill();
      for (let i = 0; i < 6; i += 1) {
        const a = (i / 6) * Math.PI * 2 + f * 0.4;
        const d = 3 + f * 5;
        rect(ctx, '#ffffff', ox + 11 + Math.cos(a) * d, oy + 11 + Math.sin(a) * d, 2 + (2 - f), 2 + (2 - f));
      }
    });
  }

  atlas.add('fx_star', 12, 12, (ctx, ox, oy) => {
    rect(ctx, '#fbbf24', ox + 5, oy + 1, 2, 10);
    rect(ctx, '#fbbf24', ox + 1, oy + 5, 10, 2);
    rect(ctx, '#fef08a', ox + 4, oy + 4, 4, 4);
    rect(ctx, '#ffffff', ox + 5, oy + 5, 2, 2);
  });

  atlas.add('fx_sparkle', 8, 8, (ctx, ox, oy) => {
    rect(ctx, '#bfdbfe', ox + 3, oy, 2, 8);
    rect(ctx, '#bfdbfe', ox, oy + 3, 8, 2);
    rect(ctx, '#ffffff', ox + 3, oy + 3, 2, 2);
  });

  atlas.add('fx_confetti', 6, 8, (ctx, ox, oy) => {
    rect(ctx, '#ec4899', ox, oy, 6, 8);
    rect(ctx, '#fbbf24', ox, oy, 6, 3);
  });

  atlas.add('fx_crumb', 5, 5, (ctx, ox, oy) => {
    rect(ctx, '#b45309', ox, oy, 5, 5);
    rect(ctx, '#d97706', ox + 1, oy + 1, 3, 2);
  });

  atlas.add('fx_steam', 12, 16, (ctx, ox, oy) => {
    ctx.fillStyle = 'rgba(255, 251, 235, 0.75)';
    ctx.fillRect(ox + 4, oy + 6, 5, 8);
    ctx.fillRect(ox + 6, oy + 2, 4, 8);
    ctx.fillStyle = 'rgba(255, 255, 255, 0.9)';
    ctx.fillRect(ox + 5, oy + 5, 2, 4);
  });

  for (let f = 0; f < 2; f += 1) {
    atlas.add(`fx_smoke_${f}`, 16, 16, (ctx, ox, oy) => {
      ctx.fillStyle = f === 0 ? 'rgba(203, 213, 225, 0.55)' : 'rgba(226, 232, 240, 0.4)';
      ctx.fillRect(ox + 4, oy + 5, 8, 7);
      ctx.fillRect(ox + 6, oy + 3, 7, 9);
      ctx.fillRect(ox + 3, oy + 7, 6, 5);
    });
  }

  atlas.add('fx_flake_0', 3, 3, (ctx, ox, oy) => rect(ctx, '#ffffff', ox, oy, 3, 3));
  atlas.add('fx_flake_1', 5, 5, (ctx, ox, oy) => {
    rect(ctx, '#e2e8f0', ox + 1, oy + 1, 3, 3);
    rect(ctx, '#ffffff', ox + 2, oy, 1, 5);
    rect(ctx, '#ffffff', ox, oy + 2, 5, 1);
  });
  atlas.add('fx_flake_2', 7, 7, (ctx, ox, oy) => {
    rect(ctx, '#ffffff', ox + 3, oy, 1, 7);
    rect(ctx, '#ffffff', ox, oy + 3, 7, 1);
    rect(ctx, '#dbeafe', ox + 2, oy + 2, 3, 3);
    rect(ctx, '#ffffff', ox + 3, oy + 3, 1, 1);
  });

  atlas.add('fx_aim_ring', 36, 36, (ctx, ox, oy) => {
    ctx.strokeStyle = 'rgba(254, 243, 199, 0.85)';
    ctx.lineWidth = 2;
    ctx.setLineDash([4, 3]);
    ctx.beginPath();
    ctx.arc(ox + 18, oy + 18, 14, 0, Math.PI * 2);
    ctx.stroke();
    ctx.setLineDash([]);
    rect(ctx, '#fef3c7', ox + 16, oy + 16, 4, 4);
  });

  atlas.add('fx_glow_warm', 128, 128, (ctx, ox, oy) => {
    const gradient = ctx.createRadialGradient(ox + 64, oy + 64, 4, ox + 64, oy + 64, 62);
    gradient.addColorStop(0, 'rgba(255, 214, 138, 0.55)');
    gradient.addColorStop(0.4, 'rgba(251, 191, 36, 0.22)');
    gradient.addColorStop(1, 'rgba(251, 191, 36, 0)');
    ctx.fillStyle = gradient;
    ctx.fillRect(ox, oy, 128, 128);
  });
}

function buildItemIcons(atlas: WinterAtlas): void {
  atlas.add('icon_butterbeer', 32, 32, (ctx, ox, oy) => {
    rect(ctx, '#78350f', ox + 7, oy + 9, 16, 19);
    rect(ctx, '#d97706', ox + 8, oy + 10, 14, 17);
    rect(ctx, '#fbbf24', ox + 10, oy + 11, 4, 15);
    rect(ctx, '#78350f', ox + 22, oy + 13, 5, 10);
    rect(ctx, '#f59e0b', ox + 23, oy + 15, 2, 6);
    rect(ctx, '#fffbeb', ox + 6, oy + 4, 18, 8);
    rect(ctx, '#ffffff', ox + 9, oy + 2, 10, 5);
    rect(ctx, '#e5e7eb', ox + 8, oy + 11, 14, 2);
  });
  atlas.add('icon_hot_cocoa', 32, 32, (ctx, ox, oy) => {
    rect(ctx, '#7f1d1d', ox + 6, oy + 12, 18, 15);
    rect(ctx, '#b91c1c', ox + 7, oy + 13, 16, 13);
    rect(ctx, '#7f1d1d', ox + 23, oy + 15, 5, 8);
    rect(ctx, '#451a03', ox + 8, oy + 13, 14, 3);
    rect(ctx, '#ffffff', ox + 11, oy + 12, 4, 3);
    rect(ctx, '#ffffff', ox + 16, oy + 13, 4, 3);
    rect(ctx, '#e2e8f0', ox + 12, oy + 5, 2, 6);
    rect(ctx, '#e2e8f0', ox + 18, oy + 3, 2, 8);
  });
  atlas.add('icon_gingerbread_cookie', 32, 32, (ctx, ox, oy) => {
    rect(ctx, '#b45309', ox + 11, oy + 4, 10, 9);
    rect(ctx, '#d97706', ox + 12, oy + 5, 8, 7);
    rect(ctx, '#b45309', ox + 5, oy + 13, 22, 6);
    rect(ctx, '#d97706', ox + 6, oy + 14, 20, 4);
    rect(ctx, '#b45309', ox + 8, oy + 19, 6, 9);
    rect(ctx, '#b45309', ox + 18, oy + 19, 6, 9);
    rect(ctx, '#ffffff', ox + 13, oy + 7, 2, 2);
    rect(ctx, '#ffffff', ox + 17, oy + 7, 2, 2);
    rect(ctx, '#ef4444', ox + 15, oy + 15, 2, 2);
    rect(ctx, '#22c55e', ox + 15, oy + 19, 2, 2);
  });
  atlas.add('icon_honeydukes_gift', 32, 32, (ctx, ox, oy) => {
    rect(ctx, '#9d174d', ox + 5, oy + 12, 22, 16);
    rect(ctx, '#db2777', ox + 6, oy + 13, 20, 14);
    rect(ctx, '#be185d', ox + 4, oy + 9, 24, 5);
    rect(ctx, '#fbbf24', ox + 14, oy + 9, 4, 19);
    rect(ctx, '#fbbf24', ox + 4, oy + 14, 24, 3);
    rect(ctx, '#fbbf24', ox + 9, oy + 4, 6, 5);
    rect(ctx, '#fbbf24', ox + 17, oy + 4, 6, 5);
  });
  atlas.add('icon_festive_robe', 32, 32, (ctx, ox, oy) => {
    rect(ctx, '#4c101b', ox + 9, oy + 8, 14, 20);
    rect(ctx, '#7f1d2d', ox + 10, oy + 9, 12, 18);
    rect(ctx, '#7f1d2d', ox + 4, oy + 10, 6, 12);
    rect(ctx, '#7f1d2d', ox + 22, oy + 10, 6, 12);
    rect(ctx, '#d4a017', ox + 10, oy + 8, 12, 3);
    rect(ctx, '#d4a017', ox + 15, oy + 11, 2, 16);
    rect(ctx, '#e2e8f0', ox + 10, oy + 25, 12, 2);
  });
  atlas.add('icon_wand_trail_starlight', 32, 32, (ctx, ox, oy) => {
    rect(ctx, '#5c3b26', ox + 7, oy + 17, 16, 3);
    rect(ctx, '#8b5e3c', ox + 8, oy + 17, 14, 1);
    rect(ctx, '#fbbf24', ox + 21, oy + 5, 3, 11);
    rect(ctx, '#fbbf24', ox + 17, oy + 9, 11, 3);
    rect(ctx, '#fef08a', ox + 20, oy + 8, 5, 5);
    rect(ctx, '#bfdbfe', ox + 8, oy + 7, 2, 2);
    rect(ctx, '#bfdbfe', ox + 13, oy + 4, 2, 2);
    rect(ctx, '#bfdbfe', ox + 12, oy + 13, 2, 2);
  });
  atlas.add('icon_scarf_frost_knit', 32, 32, (ctx, ox, oy) => {
    rect(ctx, '#075985', ox + 5, oy + 7, 22, 7);
    rect(ctx, '#38bdf8', ox + 6, oy + 8, 20, 5);
    rect(ctx, '#e0f2fe', ox + 9, oy + 8, 2, 5);
    rect(ctx, '#e0f2fe', ox + 19, oy + 8, 2, 5);
    rect(ctx, '#075985', ox + 19, oy + 13, 6, 14);
    rect(ctx, '#38bdf8', ox + 20, oy + 13, 4, 12);
    rect(ctx, '#e0f2fe', ox + 19, oy + 26, 1, 3);
    rect(ctx, '#e0f2fe', ox + 22, oy + 26, 1, 3);
    rect(ctx, '#e0f2fe', ox + 24, oy + 26, 1, 3);
  });
  atlas.add('icon_robe_midnight_snow', 32, 32, (ctx, ox, oy) => {
    rect(ctx, '#0f172a', ox + 9, oy + 8, 14, 20);
    rect(ctx, '#1e293b', ox + 10, oy + 9, 12, 18);
    rect(ctx, '#1e293b', ox + 4, oy + 10, 6, 12);
    rect(ctx, '#1e293b', ox + 22, oy + 10, 6, 12);
    rect(ctx, '#38bdf8', ox + 10, oy + 8, 12, 3);
    rect(ctx, '#e0f2fe', ox + 13, oy + 15, 2, 2);
    rect(ctx, '#e0f2fe', ox + 19, oy + 19, 2, 2);
    rect(ctx, '#7dd3fc', ox + 16, oy + 23, 2, 2);
  });
  atlas.add('icon_robe_emerald', 32, 32, (ctx, ox, oy) => {
    drawRobeIcon(ctx, ox, oy, ROBE_COLORS.emerald);
  });
  atlas.add('icon_robe_plum', 32, 32, (ctx, ox, oy) => {
    drawRobeIcon(ctx, ox, oy, ROBE_COLORS.plum);
  });
  atlas.add('icon_scarf_gold', 32, 32, (ctx, ox, oy) => {
    drawScarfIcon(ctx, ox, oy, SCARF_COLORS.gold);
  });
  atlas.add('icon_scarf_crimson', 32, 32, (ctx, ox, oy) => {
    drawScarfIcon(ctx, ox, oy, SCARF_COLORS.crimson);
  });
  atlas.add('icon_scarf_frost', 32, 32, (ctx, ox, oy) => {
    drawScarfIcon(ctx, ox, oy, SCARF_COLORS.frost);
  });
  atlas.add('icon_scarf_pine', 32, 32, (ctx, ox, oy) => {
    drawScarfIcon(ctx, ox, oy, SCARF_COLORS.pine);
  });
  atlas.add('icon_hat_burgundy', 32, 32, (ctx, ox, oy) => {
    drawHatIcon(ctx, ox, oy, HAT_COLORS.burgundy);
  });
  atlas.add('icon_hat_forest', 32, 32, (ctx, ox, oy) => {
    drawHatIcon(ctx, ox, oy, HAT_COLORS.forest);
  });
  atlas.add('icon_hat_plum', 32, 32, (ctx, ox, oy) => {
    drawHatIcon(ctx, ox, oy, HAT_COLORS.plum);
  });
  atlas.add('icon_hat_snow', 32, 32, (ctx, ox, oy) => {
    drawHatIcon(ctx, ox, oy, HAT_COLORS.snow);
  });
  atlas.add('acc_scarf_frost_knit', 20, 12, (ctx, ox, oy) => {
    rect(ctx, '#075985', ox + 2, oy + 1, 16, 4);
    rect(ctx, '#38bdf8', ox + 3, oy + 2, 14, 2);
    rect(ctx, '#e0f2fe', ox + 7, oy + 2, 2, 2);
    rect(ctx, '#075985', ox + 13, oy + 4, 4, 7);
    rect(ctx, '#38bdf8', ox + 14, oy + 4, 2, 6);
  });
  atlas.add('icon_galleon', 32, 32, (ctx, ox, oy) => {
    ctx.fillStyle = '#b45309';
    ctx.beginPath(); ctx.arc(ox + 16, oy + 16, 12, 0, Math.PI * 2); ctx.fill();
    ctx.fillStyle = '#fbbf24';
    ctx.beginPath(); ctx.arc(ox + 16, oy + 15, 10, 0, Math.PI * 2); ctx.fill();
    rect(ctx, '#fef08a', ox + 12, oy + 9, 4, 3);
    rect(ctx, '#b45309', ox + 14, oy + 11, 4, 9);
  });
  atlas.add('icon_ticket', 32, 32, (ctx, ox, oy) => {
    rect(ctx, '#1e40af', ox + 4, oy + 8, 24, 16);
    rect(ctx, '#3b82f6', ox + 5, oy + 9, 22, 14);
    rect(ctx, '#dbeafe', ox + 14, oy + 10, 2, 12);
    rect(ctx, '#fef08a', ox + 8, oy + 14, 4, 4);
    rect(ctx, '#fef08a', ox + 19, oy + 14, 4, 4);
  });
  atlas.add('icon_snow_clearer', 32, 32, (ctx, ox, oy) => {
    rect(ctx, '#5c3b26', ox + 15, oy + 4, 3, 18);
    rect(ctx, '#94a3b8', ox + 8, oy + 20, 16, 8);
    rect(ctx, '#e2e8f0', ox + 9, oy + 21, 14, 3);
  });

  const wands = [
    ['wand_rowan', '#8b5e3c', '#fde68a'],
    ['wand_willow', '#65a30d', '#d9f99d'],
    ['wand_holly', '#b91c1c', '#fecaca'],
    ['wand_yew', '#374151', '#c4b5fd'],
    ['wand_elder', '#d4a017', '#fef3c7'],
  ];
  for (const [id, wood, glow] of wands) {
    atlas.add(`icon_${id}`, 32, 32, (ctx, ox, oy) => {
      ctx.strokeStyle = wood;
      ctx.lineWidth = 4;
      ctx.beginPath();
      ctx.moveTo(ox + 6, oy + 26);
      ctx.lineTo(ox + 23, oy + 9);
      ctx.stroke();
      rect(ctx, glow, ox + 21, oy + 5, 5, 5);
      rect(ctx, '#ffffff', ox + 22, oy + 6, 2, 2);
    });
  }
}

function drawRobeIcon(ctx: CanvasRenderingContext2D, ox: number, oy: number, p: RobePalette): void {
  rect(ctx, p.dark, ox + 9, oy + 8, 14, 20);
  rect(ctx, p.robe, ox + 10, oy + 9, 12, 18);
  rect(ctx, p.robe, ox + 4, oy + 10, 6, 12);
  rect(ctx, p.robe, ox + 22, oy + 10, 6, 12);
  rect(ctx, p.dark, ox + 4, oy + 20, 6, 2);
  rect(ctx, p.dark, ox + 22, oy + 20, 6, 2);
  rect(ctx, p.light, ox + 11, oy + 11, 2, 12);
  rect(ctx, '#3f2d20', ox + 10, oy + 17, 12, 2);
  rect(ctx, '#fbbf24', ox + 15, oy + 17, 2, 2);
  rect(ctx, '#e2e8f0', ox + 10, oy + 25, 12, 2);
}

function drawScarfIcon(ctx: CanvasRenderingContext2D, ox: number, oy: number, p: ScarfPalette): void {
  rect(ctx, p.scarf, ox + 5, oy + 7, 22, 7);
  rect(ctx, p.scarfStripe, ox + 9, oy + 7, 2, 7);
  rect(ctx, p.scarfStripe, ox + 19, oy + 7, 2, 7);
  rect(ctx, p.scarf, ox + 18, oy + 13, 7, 15);
  rect(ctx, p.scarfStripe, ox + 18, oy + 18, 7, 2);
  rect(ctx, p.scarfStripe, ox + 19, oy + 28, 1, 3);
  rect(ctx, p.scarfStripe, ox + 22, oy + 28, 1, 3);
}

function drawHatIcon(ctx: CanvasRenderingContext2D, ox: number, oy: number, p: HatPalette): void {
  rect(ctx, p.hat, ox + 6, oy + 22, 20, 4);
  rect(ctx, p.hatLight, ox + 6, oy + 22, 20, 1);
  rect(ctx, p.hat, ox + 9, oy + 15, 14, 7);
  rect(ctx, p.hat, ox + 13, oy + 9, 9, 6);
  rect(ctx, p.hat, ox + 16, oy + 5, 5, 4);
  rect(ctx, p.hatLight, ox + 9, oy + 15, 3, 7);
  rect(ctx, '#ffffff', ox + 17, oy + 3, 4, 3);
}
