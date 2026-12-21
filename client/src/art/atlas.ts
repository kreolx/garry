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
  buildFestiveDecor(atlas);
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

  for (let variant = 0; variant < 2; variant += 1) {
    atlas.add(`tile_path_${variant}`, 32, 32, (ctx, ox, oy) => {
      // Snowy base visible in crevices and around the edges
      rect(ctx, '#d9e6f4', ox, oy, 32, 32);
      for (let i = 0; i < 18; i += 1) {
        const px = Math.floor(hash2D(variant + 41, i, 6) * 32);
        const py = Math.floor(hash2D(variant + 53, i, 7) * 32);
        rect(ctx, hash2D(variant + 47, i, 8) > 0.5 ? '#c8dbee' : '#e8f2fb', ox + px, oy + py, 2, 1);
      }
      // Warm gray/brown rounded cobbles with slightly different layouts per variant
      for (let row = 0; row < 4; row += 1) {
        const rowShift = variant === 0 ? (row % 2 === 0 ? 0 : 4) : (row % 2 === 0 ? 3 : 7);
        const rowY = oy + row * 8 + (variant === 1 ? (row % 2) : 0);
        for (let col = -1; col < 5; col += 1) {
          const cx = ox + col * 9 + rowShift + (variant === 1 ? 1 : 0);
          const tone = hash2D(variant + 61, row, col);
          const stone = tone > 0.66 ? '#9a8a76' : tone > 0.33 ? '#8c7b68' : '#7d6d5c';
          rect(ctx, stone, cx + 1, rowY + 2, 7, 5);
          rect(ctx, stone, cx + 2, rowY + 1, 5, 7);
          rect(ctx, '#b0a18c', cx + 2, rowY + 2, 4, 1);
          rect(ctx, '#6a5c4d', cx + 2, rowY + 6, 5, 1);
          if (hash2D(variant + 71, row, col) > 0.45) {
            rect(ctx, '#f3f8fd', cx + 1, rowY + 8, 3, 1);
          }
          if (hash2D(variant + 79, row, col) > 0.62) {
            rect(ctx, '#ffffff', cx + 6, rowY + 1, 2, 1);
          }
        }
      }
      // Snowy edge drifts
      rect(ctx, '#f0f7fd', ox, oy, 32, 1);
      rect(ctx, '#e2eef9', ox, oy + 31, 32, 1);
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
    ['npc_guide', '#b45309', '#fef3c7', '#7c2d12'],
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
    // Festive snow cap, garland swag and red bow
    rect(ctx, '#ffffff', ox + 6, oy + 1, 12, 2);
    ctx.strokeStyle = '#166534';
    ctx.lineWidth = 2;
    ctx.beginPath();
    ctx.moveTo(ox + 5, oy + 28);
    ctx.quadraticCurveTo(ox + 12, oy + 35, ox + 19, oy + 28);
    ctx.stroke();
    rect(ctx, '#22c55e', ox + 11, oy + 30, 2, 2);
    rect(ctx, '#fbbf24', ox + 7, oy + 29, 2, 2);
    rect(ctx, '#dc2626', ox + 15, oy + 29, 2, 2);
    rect(ctx, '#b91c1c', ox + 8, oy + 31, 3, 2);
    rect(ctx, '#b91c1c', ox + 13, oy + 31, 3, 2);
    rect(ctx, '#fca5a5', ox + 11, oy + 31, 2, 2);
    rect(ctx, '#f1f5f9', ox + 5, oy + 49, 14, 2);
    rect(ctx, '#e2e8f0', ox + 2, oy + 51, 20, 2);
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

function festiveCircle(ctx: CanvasRenderingContext2D, cx: number, cy: number, r: number, color: string): void {
  ctx.fillStyle = color;
  ctx.beginPath();
  ctx.arc(cx, cy, Math.max(0.5, r), 0, Math.PI * 2);
  ctx.fill();
}

function festiveEllipse(ctx: CanvasRenderingContext2D, cx: number, cy: number, rx: number, ry: number, color: string): void {
  ctx.fillStyle = color;
  ctx.beginPath();
  ctx.ellipse(cx, cy, Math.max(0.5, rx), Math.max(0.5, ry), 0, 0, Math.PI * 2);
  ctx.fill();
}

function festiveLine(ctx: CanvasRenderingContext2D, x1: number, y1: number, x2: number, y2: number, width: number, color: string): void {
  ctx.strokeStyle = color;
  ctx.lineWidth = width;
  ctx.lineCap = 'round';
  ctx.beginPath();
  ctx.moveTo(x1, y1);
  ctx.lineTo(x2, y2);
  ctx.stroke();
  ctx.lineCap = 'butt';
}

function festivePoly(ctx: CanvasRenderingContext2D, color: string, points: ReadonlyArray<readonly [number, number]>): void {
  if (points.length === 0) return;
  ctx.fillStyle = color;
  ctx.beginPath();
  ctx.moveTo(points[0][0], points[0][1]);
  for (let i = 1; i < points.length; i += 1) {
    ctx.lineTo(points[i][0], points[i][1]);
  }
  ctx.closePath();
  ctx.fill();
}

function festiveStar(
  ctx: CanvasRenderingContext2D,
  cx: number,
  cy: number,
  outer: number,
  inner: number,
  color: string,
  points = 5,
  rotation = -Math.PI / 2,
): void {
  ctx.fillStyle = color;
  ctx.beginPath();
  for (let i = 0; i < points * 2; i += 1) {
    const angle = rotation + (i * Math.PI) / points;
    const radius = i % 2 === 0 ? outer : inner;
    const px = cx + Math.cos(angle) * radius;
    const py = cy + Math.sin(angle) * radius;
    if (i === 0) ctx.moveTo(px, py);
    else ctx.lineTo(px, py);
  }
  ctx.closePath();
  ctx.fill();
}

function festiveGlow(ctx: CanvasRenderingContext2D, cx: number, cy: number, radius: number, inner: string, outer: string): void {
  const gradient = ctx.createRadialGradient(cx, cy, 0.5, cx, cy, radius);
  gradient.addColorStop(0, inner);
  gradient.addColorStop(1, outer);
  ctx.fillStyle = gradient;
  ctx.beginPath();
  ctx.arc(cx, cy, radius, 0, Math.PI * 2);
  ctx.fill();
}

function buildFestiveDecor(atlas: WinterAtlas): void {
  atlas.add('decor_fountain', 96, 96, (ctx, ox, oy) => {
    const cx = ox + 48;
    festiveEllipse(ctx, cx, oy + 90, 36, 5, 'rgba(15,23,42,0.28)');
    // Plinth base
    rect(ctx, '#5b6675', ox + 26, oy + 82, 44, 8);
    rect(ctx, '#8d99a8', ox + 28, oy + 78, 40, 8);
    rect(ctx, '#b9c4d1', ox + 30, oy + 79, 36, 2);
    rect(ctx, '#687485', ox + 30, oy + 86, 36, 3);
    festiveEllipse(ctx, ox + 28, oy + 88, 14, 4, '#f3f8fd');
    festiveEllipse(ctx, ox + 68, oy + 88, 15, 4, '#f3f8fd');
    // Lower basin
    festiveEllipse(ctx, cx, oy + 76, 39, 12, '#4e5968');
    festiveEllipse(ctx, cx, oy + 73, 38, 12, '#9ba7b6');
    festiveEllipse(ctx, cx, oy + 71, 32, 9, '#6f7d8d');
    festiveEllipse(ctx, cx, oy + 72, 31, 9, '#7dd3fc');
    festiveEllipse(ctx, cx, oy + 71, 25, 6, '#bae6fd');
    rect(ctx, '#ffffff', ox + 30, oy + 70, 9, 2);
    rect(ctx, '#e0f2fe', ox + 56, oy + 72, 11, 2);
    // Snow rim on lower basin
    festiveEllipse(ctx, ox + 24, oy + 71, 8, 3.5, '#f8fbfe');
    festiveEllipse(ctx, ox + 72, oy + 71, 8, 3.5, '#f8fbfe');
    festiveEllipse(ctx, cx, oy + 63, 21, 5, '#e0edf9');
    // Pedestal
    rect(ctx, '#535f6f', ox + 41, oy + 48, 14, 25);
    rect(ctx, '#7d8998', ox + 42, oy + 48, 12, 25);
    rect(ctx, '#a9b5c3', ox + 44, oy + 48, 3, 25);
    rect(ctx, '#4e5968', ox + 39, oy + 69, 18, 3);
    // Upper basin
    festiveEllipse(ctx, cx, oy + 50, 25, 8, '#4e5968');
    festiveEllipse(ctx, cx, oy + 47, 24, 8, '#a8b4c2');
    festiveEllipse(ctx, cx, oy + 45, 18, 5, '#7dd3fc');
    festiveEllipse(ctx, cx, oy + 44, 13, 3.5, '#d6f0fb');
    festiveEllipse(ctx, ox + 27, oy + 46, 6, 2.5, '#f8fbfe');
    festiveEllipse(ctx, ox + 65, oy + 46, 6, 2.5, '#f8fbfe');
    // Upper stem and spray
    rect(ctx, '#7d8998', ox + 45, oy + 30, 6, 17);
    rect(ctx, '#c3cedb', ox + 46, oy + 30, 2, 17);
    festiveEllipse(ctx, cx, oy + 44, 11, 3, '#687485');
    festiveEllipse(ctx, cx, oy + 37, 15, 3, 'rgba(191,231,255,0.75)');
    festiveCircle(ctx, ox + 35, oy + 36, 1.6, '#bfe7ff');
    festiveCircle(ctx, ox + 61, oy + 36, 1.6, '#bfe7ff');
    festiveCircle(ctx, ox + 40, oy + 41, 1.4, '#e0f2fe');
    festiveCircle(ctx, ox + 57, oy + 42, 1.4, '#e0f2fe');
    // Finial
    rect(ctx, '#d4a017', ox + 47, oy + 25, 2, 6);
    festiveStar(ctx, cx, oy + 17, 9, 4.2, '#fbbf24');
    festiveStar(ctx, cx, oy + 17, 5, 2.4, '#fef3c7');
    // Ice sparkles
    rect(ctx, '#ffffff', ox + 16, oy + 56, 2, 2);
    rect(ctx, '#e0f2fe', ox + 78, oy + 61, 2, 2);
    rect(ctx, '#ffffff', ox + 24, oy + 34, 2, 2);
    rect(ctx, '#ffffff', ox + 70, oy + 30, 2, 2);
    rect(ctx, '#bae6fd', ox + 12, oy + 78, 2, 2);
    // Small icicles under rim
    rect(ctx, '#dbeafe', ox + 20, oy + 78, 2, 4);
    rect(ctx, '#ffffff', ox + 20, oy + 78, 1, 2);
    rect(ctx, '#dbeafe', ox + 68, oy + 80, 2, 5);
    rect(ctx, '#ffffff', ox + 68, oy + 80, 1, 3);
  });

  atlas.add('decor_carousel', 104, 104, (ctx, ox, oy) => {
    const cx = ox + 52;
    const cy = oy + 52;
    // Symmetric soft rim shadow so rotation stays centered
    festiveCircle(ctx, cx, cy, 52, 'rgba(15,23,42,0.18)');
    festiveCircle(ctx, cx, cy + 1, 48, '#3f2d20');
    festiveCircle(ctx, cx, cy, 47, '#6b4a2a');
    festiveCircle(ctx, cx, cy, 45, '#d4a017');
    festiveCircle(ctx, cx, cy, 42, '#7a2f2a');
    // Striped canopy
    const wedgeCount = 16;
    const palette = ['#c0392b', '#fdf2d0', '#c0392b', '#eab308'];
    for (let i = 0; i < wedgeCount; i += 1) {
      const a0 = (i / wedgeCount) * Math.PI * 2;
      const a1 = ((i + 1) / wedgeCount) * Math.PI * 2;
      ctx.fillStyle = palette[i % palette.length];
      ctx.beginPath();
      ctx.moveTo(cx, cy);
      ctx.arc(cx, cy, 41, a0, a1);
      ctx.closePath();
      ctx.fill();
    }
    // Scalloped gold ribs
    ctx.strokeStyle = '#b8860b';
    ctx.lineWidth = 1;
    for (let i = 0; i < wedgeCount; i += 1) {
      const a = (i / wedgeCount) * Math.PI * 2;
      ctx.beginPath();
      ctx.moveTo(cx + Math.cos(a) * 14, cy + Math.sin(a) * 14);
      ctx.lineTo(cx + Math.cos(a) * 41, cy + Math.sin(a) * 41);
      ctx.stroke();
      festiveCircle(ctx, cx + Math.cos(a) * 42, cy + Math.sin(a) * 42, 2.4, '#fdf2d0');
    }
    // Rim lights
    for (let i = 0; i < 12; i += 1) {
      const a = (i / 12) * Math.PI * 2 + 0.13;
      const lx = cx + Math.cos(a) * 45;
      const ly = cy + Math.sin(a) * 45;
      festiveCircle(ctx, lx, ly, 2.2, 'rgba(255, 244, 190, 0.35)');
      festiveCircle(ctx, lx, ly, 1.3, i % 2 === 0 ? '#fff7d6' : '#fbbf24');
    }
    // Snow clumps on rim
    festiveEllipse(ctx, cx + 31, cy - 31, 7, 3.2, '#f8fbfe');
    festiveEllipse(ctx, cx - 34, cy + 28, 6, 2.8, '#f8fbfe');
    festiveEllipse(ctx, cx - 12, cy - 42, 5, 2.4, '#f8fbfe');
    festiveEllipse(ctx, cx + 38, cy + 18, 4.5, 2.2, '#eef5fc');
    // Central medallion
    festiveCircle(ctx, cx, cy, 16, '#b8860b');
    festiveCircle(ctx, cx, cy, 14, '#f8e7b8');
    festiveCircle(ctx, cx, cy, 11, '#d4a017');
    festiveStar(ctx, cx, cy, 10, 4.4, '#fef08a');
    festiveCircle(ctx, cx, cy, 5, '#c0392b');
    festiveCircle(ctx, cx, cy, 2.4, '#fffbeb');
    festiveCircle(ctx, cx - 3, cy - 3, 1.6, '#ffffff');
  });

  atlas.add('decor_ferris_wheel_base', 112, 140, (ctx, ox, oy) => {
    const hubX = ox + 56;
    const hubY = oy + 52;
    festiveEllipse(ctx, ox + 56, oy + 134, 46, 5, 'rgba(15,23,42,0.3)');
    // Rear support legs
    festiveLine(ctx, ox + 38, oy + 124, hubX, hubY, 4, '#475569');
    festiveLine(ctx, ox + 74, oy + 124, hubX, hubY, 4, '#475569');
    // Cross braces
    festiveLine(ctx, ox + 44, oy + 100, ox + 68, oy + 84, 2.5, '#64748b');
    festiveLine(ctx, ox + 68, oy + 100, ox + 44, oy + 84, 2.5, '#64748b');
    festiveLine(ctx, ox + 37, oy + 112, ox + 75, oy + 112, 2.5, '#475569');
    // Front legs
    festiveLine(ctx, ox + 22, oy + 126, hubX, hubY, 7, '#1f2937');
    festiveLine(ctx, ox + 90, oy + 126, hubX, hubY, 7, '#1f2937');
    festiveLine(ctx, ox + 22, oy + 126, hubX, hubY, 4, '#4b5563');
    festiveLine(ctx, ox + 90, oy + 126, hubX, hubY, 4, '#4b5563');
    // Leg feet with snow
    rect(ctx, '#111827', ox + 15, oy + 120, 16, 8);
    rect(ctx, '#374151', ox + 17, oy + 121, 12, 5);
    rect(ctx, '#111827', ox + 81, oy + 120, 16, 8);
    rect(ctx, '#374151', ox + 83, oy + 121, 12, 5);
    rect(ctx, '#f8fbff', ox + 15, oy + 118, 16, 3);
    rect(ctx, '#f8fbff', ox + 81, oy + 118, 16, 3);
    // Boarding platform
    rect(ctx, '#2f2018', ox + 12, oy + 126, 88, 7);
    rect(ctx, '#3f2d20', ox + 14, oy + 116, 84, 12);
    rect(ctx, '#8b5e3c', ox + 16, oy + 118, 80, 8);
    for (let x = 24; x < 96; x += 12) rect(ctx, '#5c3b26', ox + x, oy + 118, 1, 8);
    rect(ctx, '#a97859', ox + 16, oy + 118, 80, 2);
    rect(ctx, '#f8fbff', ox + 13, oy + 113, 86, 4);
    rect(ctx, '#dbe9f7', ox + 15, oy + 117, 82, 1);
    // Steps
    rect(ctx, '#2f2018', ox + 38, oy + 130, 36, 8);
    rect(ctx, '#7c5236', ox + 40, oy + 131, 32, 3);
    rect(ctx, '#6b4429', ox + 42, oy + 135, 28, 3);
    rect(ctx, '#eef5fc', ox + 38, oy + 129, 36, 2);
    // Warm lights along legs
    const bulbs: Array<[number, number]> = [
      [ox + 32, oy + 104],
      [ox + 42, oy + 84],
      [ox + 80, oy + 104],
      [ox + 70, oy + 84],
    ];
    for (const [bx, by] of bulbs) {
      festiveCircle(ctx, bx, by, 4.4, 'rgba(255, 214, 138, 0.4)');
      festiveCircle(ctx, bx, by, 2, '#fbbf24');
      festiveCircle(ctx, bx, by, 0.9, '#fff7d6');
    }
    // Festive garland on platform edge
    ctx.strokeStyle = '#166534';
    ctx.lineWidth = 2;
    ctx.beginPath();
    ctx.moveTo(ox + 14, oy + 128);
    for (let x = 14; x < 98; x += 14) {
      ctx.quadraticCurveTo(ox + x + 7, oy + 132, ox + Math.min(98, x + 14), oy + 128);
    }
    ctx.stroke();
    for (let x = 21, i = 0; x < 96; x += 14, i += 1) {
      rect(ctx, i % 2 === 0 ? '#fbbf24' : '#dc2626', ox + x - 1, oy + 129, 2, 2);
    }
    // Hub mount (wheel rotor draws on top centered here)
    festiveCircle(ctx, hubX, hubY, 9, '#1f2937');
    festiveCircle(ctx, hubX, hubY, 7, '#d4a017');
    festiveCircle(ctx, hubX, hubY, 4, '#4b5563');
    festiveEllipse(ctx, hubX, hubY - 6, 7, 2.5, '#f8fbff');
  });

  atlas.add('decor_ferris_wheel_rotor', 96, 96, (ctx, ox, oy) => {
    const cx = ox + 48;
    const cy = oy + 48;
    // Spokes
    for (let i = 0; i < 8; i += 1) {
      const a = (i / 8) * Math.PI * 2;
      const x1 = cx + Math.cos(a) * 8;
      const y1 = cy + Math.sin(a) * 8;
      const x2 = cx + Math.cos(a) * 39;
      const y2 = cy + Math.sin(a) * 39;
      festiveLine(ctx, x1, y1, x2, y2, 3, '#6b4a2a');
      festiveLine(ctx, x1, y1, x2, y2, 1.4, '#f4e3c1');
    }
    // Rings
    ctx.strokeStyle = '#6b4a2a';
    ctx.lineWidth = 5;
    ctx.beginPath();
    ctx.arc(cx, cy, 40, 0, Math.PI * 2);
    ctx.stroke();
    ctx.strokeStyle = '#d4a017';
    ctx.lineWidth = 2.5;
    ctx.beginPath();
    ctx.arc(cx, cy, 40, 0, Math.PI * 2);
    ctx.stroke();
    ctx.strokeStyle = '#f4e3c1';
    ctx.lineWidth = 1.2;
    ctx.beginPath();
    ctx.arc(cx, cy, 36, 0, Math.PI * 2);
    ctx.stroke();
    // Tiny rim lights
    for (let i = 0; i < 16; i += 1) {
      const a = (i / 16) * Math.PI * 2 + 0.19;
      const lx = cx + Math.cos(a) * 38;
      const ly = cy + Math.sin(a) * 38;
      festiveCircle(ctx, lx, ly, 2.8, 'rgba(255, 244, 190, 0.35)');
      festiveCircle(ctx, lx, ly, 1.3, i % 2 === 0 ? '#fff7d6' : '#fbbf24');
    }
    // Gondola cabins
    const cabinColors = ['#c0392b', '#eab308', '#2f8f4e', '#2563eb', '#7e3f8f'];
    for (let i = 0; i < 8; i += 1) {
      const a = (i / 8) * Math.PI * 2 + Math.PI / 8;
      const gx = cx + Math.cos(a) * 34;
      const gy = cy + Math.sin(a) * 34;
      const color = cabinColors[i % cabinColors.length];
      ctx.save();
      ctx.translate(gx, gy);
      ctx.rotate(a + Math.PI / 2);
      rect(ctx, '#3f2d20', -7, -6, 14, 12);
      rect(ctx, color, -6, -5, 12, 10);
      rect(ctx, '#fffbeb', -4, -4, 8, 4);
      rect(ctx, '#fde68a', -3, -3, 6, 2);
      rect(ctx, color, -6, 3, 12, 2);
      rect(ctx, '#f8fbff', -6, -6, 12, 2);
      rect(ctx, 'rgba(255,255,255,0.35)', -5, -3, 1, 7);
      rect(ctx, '#3f2d20', -1, 5, 2, 3);
      ctx.restore();
    }
    // Star center hub
    festiveStar(ctx, cx, cy, 10, 4.4, '#fbbf24');
    festiveStar(ctx, cx, cy, 6, 2.6, '#fef3c7');
    festiveCircle(ctx, cx, cy, 3.4, '#c0392b');
    festiveCircle(ctx, cx, cy, 1.5, '#fffbeb');
  });

  atlas.add('decor_christmas_tree', 96, 124, (ctx, ox, oy) => {
    const cx = ox + 48;
    festiveEllipse(ctx, cx, oy + 118, 30, 4.5, 'rgba(15,23,42,0.28)');
    // Trunk and pot
    rect(ctx, '#4a2e1f', ox + 43, oy + 102, 10, 10);
    rect(ctx, '#7f1d1d', ox + 37, oy + 109, 22, 11);
    rect(ctx, '#b91c1c', ox + 39, oy + 110, 18, 7);
    rect(ctx, '#fbbf24', ox + 36, oy + 108, 24, 3);
    rect(ctx, '#f8fafc', ox + 38, oy + 107, 20, 2);
    // Tiers from bottom to top
    for (let t = 4; t >= 0; t -= 1) {
      const baseY = oy + 88 + t * 5;
      const topY = oy + 20 + t * 14;
      const halfW = 14 + (4 - t) * 6.5;
      festivePoly(ctx, '#14532d', [[cx, topY], [cx - halfW, baseY], [cx + halfW, baseY]]);
      festivePoly(ctx, '#1d7a43', [[cx, topY + 4], [cx - halfW + 4, baseY - 1], [cx + halfW - 4, baseY - 1]]);
      festivePoly(ctx, '#166534', [[cx, topY + 10], [cx - halfW + 8, baseY - 3], [cx + halfW - 10, baseY - 3]]);
      // Snow along left slope and bottom edge
      ctx.strokeStyle = '#f0f7ff';
      ctx.lineWidth = 3;
      ctx.lineCap = 'round';
      ctx.beginPath();
      ctx.moveTo(cx - halfW + 2, baseY - 3);
      ctx.lineTo(cx - halfW * 0.4, (topY + baseY) / 2 + 2);
      ctx.stroke();
      ctx.lineCap = 'butt';
      festiveEllipse(ctx, cx - halfW * 0.6, baseY - 2, halfW * 0.35, 2.6, '#eef5fc');
      festiveEllipse(ctx, cx + halfW * 0.35, baseY - 1, halfW * 0.3, 2.2, '#f8fbff');
    }
    // Strings of lights
    const lightRows = [34, 56, 78, 98];
    for (let r = 0; r < lightRows.length; r += 1) {
      const y = oy + lightRows[r];
      const halfW = 8 + r * 7.5;
      ctx.strokeStyle = 'rgba(15, 40, 25, 0.55)';
      ctx.lineWidth = 1;
      ctx.beginPath();
      ctx.moveTo(cx - halfW, y);
      ctx.quadraticCurveTo(cx, y + 7, cx + halfW, y);
      ctx.stroke();
      for (let i = 0; i < 5; i += 1) {
        const lx = cx - halfW + 2 + ((halfW * 2 - 4) * i) / 4;
        const ly = y + 3 + Math.sin((i / 4) * Math.PI) * 2;
        const colors = ['#fef08a', '#f87171', '#93c5fd', '#fbbf24', '#f472b6'];
        festiveCircle(ctx, lx, ly, 2.6, 'rgba(255, 244, 190, 0.3)');
        festiveCircle(ctx, lx, ly, 1.6, colors[(i + r) % colors.length]);
      }
    }
    // Ornaments
    const ornaments: Array<[number, number, string]> = [
      [-10, 44, '#ef4444'], [12, 40, '#fbbf24'], [-20, 66, '#60a5fa'],
      [4, 62, '#ef4444'], [20, 68, '#fbbf24'], [-28, 88, '#a855f7'],
      [-6, 84, '#fbbf24'], [16, 90, '#ef4444'], [30, 96, '#60a5fa'],
      [-18, 104, '#22c55e'], [8, 102, '#f472b6'], [-34, 104, '#fbbf24'],
    ];
    for (const [dx, dy, color] of ornaments) {
      festiveCircle(ctx, cx + dx, oy + dy, 3.2, '#1e293b');
      festiveCircle(ctx, cx + dx, oy + dy, 2.6, color);
      festiveCircle(ctx, cx + dx - 0.9, oy + dy - 0.9, 0.9, '#ffffff');
    }
    // Star on top
    festiveGlow(ctx, cx, oy + 14, 17, 'rgba(255, 230, 140, 0.55)', 'rgba(255, 230, 140, 0)');
    festiveStar(ctx, cx, oy + 14, 11, 5, '#fbbf24');
    festiveStar(ctx, cx, oy + 14, 7, 3, '#fef08a');
    festiveCircle(ctx, cx, oy + 14, 1.6, '#ffffff');
    // Gifts at base
    rect(ctx, '#7f1d1d', ox + 18, oy + 103, 15, 12);
    rect(ctx, '#c0392b', ox + 19, oy + 104, 13, 10);
    rect(ctx, '#fbbf24', ox + 24, oy + 104, 3, 10);
    rect(ctx, '#fbbf24', ox + 19, oy + 108, 13, 2.5);
    rect(ctx, '#fef3c7', ox + 18, oy + 102, 15, 2);
    rect(ctx, '#1e3a8a', ox + 63, oy + 105, 13, 10);
    rect(ctx, '#2563eb', ox + 64, oy + 106, 11, 8);
    rect(ctx, '#fde68a', ox + 69, oy + 106, 2, 8);
    rect(ctx, '#fde68a', ox + 64, oy + 109, 11, 2);
    rect(ctx, '#f8fafc', ox + 63, oy + 104, 13, 2);
  });

  atlas.add('decor_ice_rink', 184, 120, (ctx, ox, oy) => {
    const cx = ox + 92;
    const cy = oy + 64;
    // Snowy banks
    festiveEllipse(ctx, cx, cy + 4, 88, 50, '#c5d7eb');
    festiveEllipse(ctx, cx, cy + 1, 86, 49, '#e8f1fa');
    festiveEllipse(ctx, cx, cy, 82, 46, '#f8fbff');
    // Ice surface
    festiveEllipse(ctx, cx, cy, 74, 39, '#8ecdea');
    festiveEllipse(ctx, cx, cy - 1, 72, 37, '#bfe4f7');
    festiveEllipse(ctx, cx, cy - 2, 64, 31, '#d6f0fb');
    festiveEllipse(ctx, cx - 6, cy - 5, 44, 21, 'rgba(240, 250, 255, 0.55)');
    // Shine lines
    ctx.strokeStyle = 'rgba(255, 255, 255, 0.85)';
    ctx.lineWidth = 2;
    ctx.lineCap = 'round';
    ctx.beginPath();
    ctx.moveTo(ox + 42, oy + 44);
    ctx.lineTo(ox + 86, oy + 42);
    ctx.moveTo(ox + 54, oy + 52);
    ctx.lineTo(ox + 74, oy + 51);
    ctx.moveTo(ox + 104, oy + 78);
    ctx.lineTo(ox + 136, oy + 76);
    ctx.stroke();
    ctx.lineCap = 'butt';
    // Skate marks
    ctx.strokeStyle = 'rgba(255, 255, 255, 0.6)';
    ctx.lineWidth = 1;
    ctx.beginPath();
    ctx.arc(ox + 108, oy + 64, 12, 0.2, 1.6);
    ctx.stroke();
    ctx.beginPath();
    ctx.arc(ox + 114, oy + 68, 16, 2.4, 3.8);
    ctx.stroke();
    ctx.beginPath();
    ctx.arc(ox + 72, oy + 72, 9, -0.4, 1.1);
    ctx.stroke();
    // Sparkles
    rect(ctx, '#ffffff', ox + 60, oy + 62, 2, 2);
    rect(ctx, '#ffffff', ox + 122, oy + 54, 2, 2);
    rect(ctx, '#e0f2fe', ox + 90, oy + 80, 2, 2);
    // Fence posts around the back edge and sides
    const postAngles = [1.02 * Math.PI, 1.16 * Math.PI, 1.3 * Math.PI, 1.44 * Math.PI, 1.58 * Math.PI, 1.72 * Math.PI, 1.86 * Math.PI, 2.0 * Math.PI];
    const posts: Array<[number, number]> = [];
    for (const a of postAngles) {
      const px = cx + Math.cos(a) * 80;
      const py = oy + 62 + Math.sin(a) * 44;
      posts.push([px, py]);
      rect(ctx, '#3f2d20', px - 2, py - 11, 4, 13);
      rect(ctx, '#8b5e3c', px - 1, py - 10, 2, 11);
      rect(ctx, '#ffffff', px - 3, py - 13, 6, 3);
    }
    // Garland swags between back posts
    ctx.strokeStyle = '#166534';
    ctx.lineWidth = 2;
    for (let i = 0; i < posts.length - 1; i += 1) {
      const [x1, y1] = posts[i];
      const [x2, y2] = posts[i + 1];
      ctx.beginPath();
      ctx.moveTo(x1 - 2, y1 - 9);
      ctx.quadraticCurveTo((x1 + x2) / 2, (y1 + y2) / 2 - 2, x2 + 2, y2 - 9);
      ctx.stroke();
      rect(ctx, i % 2 === 0 ? '#fbbf24' : '#dc2626', (x1 + x2) / 2 - 1, (y1 + y2) / 2 - 5, 2, 2);
    }
    // Front corner posts
    const frontPosts: Array<[number, number]> = [
      [cx - 78, oy + 72],
      [cx + 78, oy + 72],
    ];
    for (const [px, py] of frontPosts) {
      rect(ctx, '#3f2d20', px - 2, py - 12, 4, 14);
      rect(ctx, '#8b5e3c', px - 1, py - 11, 2, 12);
      rect(ctx, '#ffffff', px - 3, py - 14, 6, 3);
    }
    // Snow lumps on banks
    festiveEllipse(ctx, ox + 20, oy + 84, 10, 4, '#ffffff');
    festiveEllipse(ctx, ox + 164, oy + 82, 11, 4, '#ffffff');
  });

  atlas.add('decor_gazebo', 96, 108, (ctx, ox, oy) => {
    const cx = ox + 48;
    festiveEllipse(ctx, cx, oy + 100, 40, 7, 'rgba(15,23,42,0.26)');
    festiveEllipse(ctx, cx, oy + 96, 38, 9, '#9aa5b3');
    festiveEllipse(ctx, cx, oy + 93, 36, 8, '#cbd5e1');
    festiveEllipse(ctx, cx, oy + 91, 32, 8, '#8b5e3c');
    festiveEllipse(ctx, cx, oy + 92, 28, 6, '#a97859');
    // Warm interior glow
    festiveGlow(ctx, cx, oy + 64, 30, 'rgba(255, 214, 138, 0.5)', 'rgba(255, 214, 138, 0)');
    // Back columns and railing
    rect(ctx, '#3f2d20', ox + 18, oy + 54, 4, 34);
    rect(ctx, '#3f2d20', ox + 74, oy + 54, 4, 34);
    rect(ctx, '#7c5236', ox + 19, oy + 55, 1.5, 32);
    rect(ctx, '#7c5236', ox + 75, oy + 55, 1.5, 32);
    rect(ctx, '#3f2d20', ox + 14, oy + 76, 68, 3);
    rect(ctx, '#8b5e3c', ox + 16, oy + 76, 64, 1);
    // Front columns
    const columns = [12, 26, 70, 84];
    for (const cxp of columns) {
      rect(ctx, '#3f2d20', ox + cxp - 2, oy + 52, 5, 38);
      rect(ctx, '#a97859', ox + cxp - 1, oy + 52, 2, 38);
      rect(ctx, '#f8fafc', ox + cxp - 3, oy + 49, 7, 3);
    }
    // Hanging lantern inside
    rect(ctx, '#1f2937', cx - 1, oy + 48, 2, 10);
    rect(ctx, '#1f2937', cx - 4, oy + 58, 8, 10);
    rect(ctx, '#fbbf24', cx - 3, oy + 60, 6, 7);
    rect(ctx, '#fff7d6', cx - 2, oy + 61, 3, 5);
    // Pointed roof
    festivePoly(ctx, '#2f2018', [[cx, oy + 9], [ox + 90, oy + 52], [ox + 6, oy + 52]]);
    festivePoly(ctx, '#4e6383', [[cx, oy + 13], [ox + 84, oy + 50], [ox + 12, oy + 50]]);
    // Shingle rows
    ctx.strokeStyle = '#3f5270';
    ctx.lineWidth = 1;
    for (let y = 26; y < 50; y += 6) {
      const halfW = ((y - 13) / 37) * 36;
      ctx.beginPath();
      ctx.moveTo(cx - halfW, oy + y);
      ctx.lineTo(cx + halfW, oy + y);
      ctx.stroke();
    }
    // Snow blanket on roof
    festivePoly(ctx, '#f0f7ff', [[cx, oy + 9], [ox + 58, oy + 34], [ox + 70, oy + 32], [cx + 12, oy + 40], [ox + 38, oy + 34], [ox + 30, oy + 35]]);
    festivePoly(ctx, '#f8fbff', [[cx, oy + 9], [ox + 38, oy + 32], [ox + 58, oy + 30]]);
    // Snowy eaves
    rect(ctx, '#f8fbff', ox + 5, oy + 49, 86, 5);
    rect(ctx, '#c9dcef', ox + 7, oy + 54, 82, 2);
    // Icicles
    for (let x = 12; x < 86; x += 11) {
      rect(ctx, '#dbeafe', ox + x, oy + 55, 2, 3 + ((x / 11) % 3));
      rect(ctx, '#ffffff', ox + x, oy + 55, 1, 2);
    }
    // Garland along roof edge
    ctx.strokeStyle = '#166534';
    ctx.lineWidth = 2;
    for (let x = 10; x < 86; x += 19) {
      ctx.beginPath();
      ctx.moveTo(ox + x, oy + 50);
      ctx.quadraticCurveTo(ox + x + 9.5, oy + 57, ox + x + 19, oy + 50);
      ctx.stroke();
      rect(ctx, (x / 19) % 2 === 0 ? '#dc2626' : '#fbbf24', ox + x + 9, oy + 53, 2, 2);
    }
    // Finial star
    rect(ctx, '#fbbf24', cx - 1, oy + 4, 2, 6);
    festiveStar(ctx, cx, oy + 6, 6, 2.8, '#fbbf24');
    // Snow drift base
    festiveEllipse(ctx, ox + 16, oy + 96, 12, 4, '#ffffff');
    festiveEllipse(ctx, ox + 80, oy + 96, 13, 4, '#ffffff');
  });

  atlas.add('decor_market_stall', 72, 68, (ctx, ox, oy) => {
    festiveEllipse(ctx, ox + 36, oy + 65, 32, 3.5, 'rgba(15,23,42,0.26)');
    // Posts
    rect(ctx, '#3f2d20', ox + 8, oy + 24, 4, 40);
    rect(ctx, '#8b5e3c', ox + 9, oy + 24, 1.5, 38);
    rect(ctx, '#3f2d20', ox + 60, oy + 24, 4, 40);
    rect(ctx, '#8b5e3c', ox + 61, oy + 24, 1.5, 38);
    // Back wall and warm interior
    rect(ctx, '#3f2d20', ox + 10, oy + 26, 52, 28);
    rect(ctx, '#5c3b26', ox + 12, oy + 28, 48, 24);
    rect(ctx, '#f59e0b', ox + 15, oy + 30, 42, 20);
    rect(ctx, '#fde68a', ox + 18, oy + 32, 36, 16);
    rect(ctx, '#fff7d6', ox + 22, oy + 35, 16, 9);
    // Shelves with goods
    rect(ctx, '#8b5e3c', ox + 15, oy + 42, 42, 2);
    rect(ctx, '#ef4444', ox + 19, oy + 36, 6, 6);
    rect(ctx, '#22c55e', ox + 28, oy + 37, 5, 5);
    rect(ctx, '#3b82f6', ox + 36, oy + 35, 6, 7);
    rect(ctx, '#f472b6', ox + 45, oy + 37, 5, 5);
    rect(ctx, '#fef08a', ox + 51, oy + 36, 4, 6);
    // Counter
    rect(ctx, '#2f2018', ox + 5, oy + 49, 62, 16);
    rect(ctx, '#6b4a30', ox + 7, oy + 50, 58, 13);
    rect(ctx, '#a97859', ox + 5, oy + 47, 62, 5);
    rect(ctx, '#c99366', ox + 7, oy + 48, 58, 2);
    for (let x = 16; x < 64; x += 12) rect(ctx, '#4a2f1f', ox + x, oy + 52, 1, 11);
    // Goods on counter: gifts, cocoa, cookies
    rect(ctx, '#c0392b', ox + 12, oy + 42, 8, 6);
    rect(ctx, '#fbbf24', ox + 15, oy + 42, 2, 6);
    rect(ctx, '#fbbf24', ox + 12, oy + 44, 8, 1.5);
    rect(ctx, '#2563eb', ox + 24, oy + 43, 7, 5);
    rect(ctx, '#fde68a', ox + 27, oy + 43, 1.5, 5);
    rect(ctx, '#7f1d1d', ox + 40, oy + 40, 6, 8);
    rect(ctx, '#b91c1c', ox + 41, oy + 41, 4, 6);
    rect(ctx, '#ffffff', ox + 41, oy + 39, 2, 2);
    rect(ctx, '#ffffff', ox + 44, oy + 38, 2, 3);
    rect(ctx, '#b45309', ox + 51, oy + 44, 7, 4);
    rect(ctx, '#fef3c7', ox + 51, oy + 44, 7, 1);
    // Striped awning
    const stripeW = 8;
    for (let x = 2, i = 0; x < 70; x += stripeW, i += 1) {
      const w = Math.min(stripeW, 70 - x);
      rect(ctx, i % 2 === 0 ? '#b91c1c' : '#f8fafc', ox + x, oy + 14, w, 15);
      ctx.fillStyle = i % 2 === 0 ? '#b91c1c' : '#f8fafc';
      ctx.beginPath();
      ctx.arc(ox + x + w / 2, oy + 29, w / 2, 0, Math.PI);
      ctx.fill();
    }
    rect(ctx, 'rgba(20, 20, 30, 0.18)', ox + 2, oy + 26, 68, 3);
    // Snow blanket on awning top
    festivePoly(ctx, '#f8fbff', [[ox + 2, oy + 14], [ox + 4, oy + 8], [ox + 22, oy + 11], [ox + 36, oy + 8], [ox + 52, oy + 11], [ox + 68, oy + 8], [ox + 70, oy + 14]]);
    rect(ctx, '#ffffff', ox + 6, oy + 10, 14, 2);
    rect(ctx, '#e0edf9', ox + 38, oy + 12, 18, 2);
    // String lights under awning
    for (let x = 10, i = 0; x < 64; x += 9, i += 1) {
      const c = ['#fef08a', '#f87171', '#93c5fd', '#4ade80'][i % 4];
      rect(ctx, c, ox + x, oy + 34 + (i % 2), 2, 2);
    }
    // Snow at base
    festiveEllipse(ctx, ox + 10, oy + 64, 8, 3, '#ffffff');
    festiveEllipse(ctx, ox + 62, oy + 64, 9, 3, '#ffffff');
  });

  atlas.add('decor_gift_stack', 36, 32, (ctx, ox, oy) => {
    festiveEllipse(ctx, ox + 18, oy + 30, 15, 2.6, 'rgba(15,23,42,0.25)');
    // Bottom-left red gift
    rect(ctx, '#7f1d1d', ox + 3, oy + 16, 16, 14);
    rect(ctx, '#c0392b', ox + 4, oy + 17, 14, 12);
    rect(ctx, '#fbbf24', ox + 9, oy + 17, 3, 12);
    rect(ctx, '#fbbf24', ox + 4, oy + 22, 14, 2);
    rect(ctx, '#fff7d6', ox + 3, oy + 15, 16, 2);
    // Bottom-right blue gift
    rect(ctx, '#1e3a8a', ox + 18, oy + 18, 15, 12);
    rect(ctx, '#2563eb', ox + 19, oy + 19, 13, 10);
    rect(ctx, '#fde68a', ox + 24, oy + 19, 2, 10);
    rect(ctx, '#fde68a', ox + 19, oy + 23, 13, 2);
    rect(ctx, '#f8fbff', ox + 18, oy + 17, 15, 2);
    // Top green gift
    rect(ctx, '#14532d', ox + 10, oy + 7, 15, 12);
    rect(ctx, '#22c55e', ox + 11, oy + 8, 13, 10);
    rect(ctx, '#fef08a', ox + 16, oy + 8, 2.5, 10);
    rect(ctx, '#fef08a', ox + 11, oy + 12, 13, 2);
    rect(ctx, '#ffffff', ox + 10, oy + 6, 15, 2);
    // Bows
    rect(ctx, '#b91c1c', ox + 13, oy + 3, 5, 4);
    rect(ctx, '#b91c1c', ox + 19, oy + 3, 5, 4);
    rect(ctx, '#fca5a5', ox + 16, oy + 4, 4, 3);
    rect(ctx, '#b45309', ox + 6, oy + 12, 4, 3);
    rect(ctx, '#b45309', ox + 12, oy + 12, 4, 3);
    rect(ctx, '#fde68a', ox + 9, oy + 13, 3, 2);
    // Snow dusting
    rect(ctx, '#ffffff', ox + 27, oy + 16, 5, 2);
    rect(ctx, '#ffffff', ox + 5, oy + 14, 5, 1);
    rect(ctx, '#e0edf9', ox + 19, oy + 6, 4, 1);
  });

  atlas.add('decor_candy_cane', 20, 44, (ctx, ox, oy) => {
    festiveEllipse(ctx, ox + 10, oy + 41, 7.5, 2.4, 'rgba(15,23,42,0.25)');
    const canePath = (): void => {
      ctx.beginPath();
      ctx.moveTo(ox + 6, oy + 40);
      ctx.lineTo(ox + 6, oy + 10);
      ctx.arc(ox + 10, oy + 10, 4, Math.PI, 0, true);
      ctx.lineTo(ox + 14, oy + 17);
    };
    ctx.lineCap = 'round';
    ctx.lineJoin = 'round';
    ctx.strokeStyle = '#f8fafc';
    ctx.lineWidth = 4;
    canePath();
    ctx.stroke();
    ctx.strokeStyle = '#dc2626';
    ctx.lineWidth = 4;
    ctx.setLineDash([4, 4]);
    canePath();
    ctx.stroke();
    ctx.setLineDash([]);
    ctx.lineCap = 'butt';
    // Highlight and bow
    rect(ctx, '#ffffff', ox + 5, oy + 14, 1, 24);
    rect(ctx, '#b91c1c', ox + 3, oy + 26, 3, 3);
    rect(ctx, '#b91c1c', ox + 8, oy + 26, 3, 3);
    rect(ctx, '#fca5a5', ox + 6, oy + 27, 2, 2);
    // Snow mound and snow on hook
    festiveEllipse(ctx, ox + 10, oy + 41, 8, 2.8, '#ffffff');
    festiveEllipse(ctx, ox + 10, oy + 42, 7, 1.4, '#dbe9f7');
    festiveEllipse(ctx, ox + 9, oy + 7, 4, 1.6, '#ffffff');
  });

  atlas.add('decor_snow_fort', 72, 52, (ctx, ox, oy) => {
    festiveEllipse(ctx, ox + 36, oy + 48, 32, 3.5, 'rgba(15,23,42,0.25)');
    // Main wall
    rect(ctx, '#a8c0da', ox + 8, oy + 26, 56, 23);
    rect(ctx, '#dbe9f7', ox + 9, oy + 25, 54, 20);
    rect(ctx, '#f8fbff', ox + 11, oy + 23, 50, 8);
    // Crenellations
    const merlons = [9, 23, 37, 51, 61];
    for (const mx of merlons) {
      rect(ctx, '#b8cde4', ox + mx, oy + 17, 8, 10);
      rect(ctx, '#f8fbff', ox + mx + 1, oy + 16, 7, 8);
      rect(ctx, '#ffffff', ox + mx + 1, oy + 15, 7, 3);
    }
    // Side wings
    rect(ctx, '#9fb8d4', ox + 3, oy + 31, 12, 17);
    rect(ctx, '#e8f1fa', ox + 4, oy + 30, 10, 15);
    rect(ctx, '#ffffff', ox + 4, oy + 29, 10, 3);
    rect(ctx, '#9fb8d4', ox + 57, oy + 31, 12, 17);
    rect(ctx, '#e8f1fa', ox + 58, oy + 30, 10, 15);
    rect(ctx, '#ffffff', ox + 58, oy + 29, 10, 3);
    // Snow block lines
    ctx.strokeStyle = 'rgba(160, 190, 220, 0.65)';
    ctx.lineWidth = 1;
    for (let y = 32; y < 46; y += 7) {
      ctx.beginPath();
      ctx.moveTo(ox + 10, oy + y + 0.5);
      ctx.lineTo(ox + 62, oy + y + 0.5);
      ctx.stroke();
    }
    for (let x = 20; x < 62; x += 14) {
      ctx.beginPath();
      ctx.moveTo(ox + x + 0.5, oy + 32);
      ctx.lineTo(ox + x + 0.5, oy + 45);
      ctx.stroke();
    }
    // Arch opening
    ctx.fillStyle = '#7fa3c7';
    ctx.beginPath();
    ctx.arc(ox + 36, oy + 38, 7, Math.PI, 0);
    ctx.fillRect(ox + 29, oy + 38, 14, 10);
    ctx.fill();
    // Flag
    rect(ctx, '#3f2d20', ox + 35, oy + 3, 2, 18);
    festivePoly(ctx, '#c0392b', [[ox + 37, oy + 4], [ox + 52, oy + 8], [ox + 37, oy + 12]]);
    rect(ctx, '#fbbf24', ox + 42, oy + 7, 3, 3);
    rect(ctx, '#ffffff', ox + 35, oy + 2, 3, 2);
    // Snowballs
    for (const [bx, by, br] of [[13, 42, 4], [20, 46, 3.5], [56, 45, 4], [63, 41, 3]] as const) {
      festiveCircle(ctx, ox + bx, oy + by, br, '#b8cde4');
      festiveCircle(ctx, ox + bx - 0.5, oy + by - 0.7, br - 0.8, '#ffffff');
    }
    rect(ctx, '#ffffff', ox + 6, oy + 48, 60, 2);
  });

  atlas.add('decor_festive_lamp', 28, 64, (ctx, ox, oy) => {
    festiveEllipse(ctx, ox + 14, oy + 60, 9, 2.5, 'rgba(15,23,42,0.28)');
    // Base
    rect(ctx, '#111827', ox + 6, oy + 56, 16, 5);
    rect(ctx, '#374151', ox + 8, oy + 52, 12, 5);
    rect(ctx, '#4b5563', ox + 10, oy + 50, 8, 3);
    // Post
    rect(ctx, '#1f2937', ox + 12, oy + 24, 4, 27);
    rect(ctx, '#4b5563', ox + 13, oy + 24, 1, 27);
    rect(ctx, '#1f2937', ox + 8, oy + 40, 12, 2);
    rect(ctx, '#374151', ox + 9, oy + 47, 10, 2);
    // Warm lantern glow
    festiveGlow(ctx, ox + 14, oy + 15, 15, 'rgba(255, 214, 138, 0.55)', 'rgba(255, 214, 138, 0)');
    // Lantern
    rect(ctx, '#111827', ox + 5, oy + 8, 18, 15);
    rect(ctx, '#f59e0b', ox + 7, oy + 10, 14, 11);
    rect(ctx, '#fbbf24', ox + 8, oy + 11, 12, 9);
    rect(ctx, '#fef3c7', ox + 10, oy + 12, 8, 6);
    rect(ctx, '#fff7d6', ox + 11, oy + 13, 4, 3);
    rect(ctx, '#111827', ox + 13, oy + 9, 2, 13);
    rect(ctx, '#111827', ox + 6, oy + 15, 16, 1);
    // Peaked cap with snow
    festivePoly(ctx, '#111827', [[ox + 3, oy + 8], [ox + 14, oy + 2], [ox + 25, oy + 8]]);
    rect(ctx, '#f8fafc', ox + 6, oy + 4, 16, 2);
    rect(ctx, '#ffffff', ox + 10, oy + 2, 8, 2);
    festiveCircle(ctx, ox + 14, oy + 1, 1.8, '#fbbf24');
    // Garland swag and red bow
    ctx.strokeStyle = '#166534';
    ctx.lineWidth = 2.5;
    ctx.beginPath();
    ctx.moveTo(ox + 6, oy + 28);
    ctx.quadraticCurveTo(ox + 14, oy + 36, ox + 22, oy + 28);
    ctx.stroke();
    rect(ctx, '#22c55e', ox + 10, oy + 31, 2, 2);
    rect(ctx, '#fbbf24', ox + 17, oy + 31, 2, 2);
    rect(ctx, '#dc2626', ox + 6, oy + 27, 2, 2);
    rect(ctx, '#b91c1c', ox + 10, oy + 33, 4, 3);
    rect(ctx, '#b91c1c', ox + 15, oy + 33, 4, 3);
    rect(ctx, '#fca5a5', ox + 13, oy + 33, 3, 2);
    // Snow at base
    festiveEllipse(ctx, ox + 14, oy + 61, 10, 2.6, '#ffffff');
    festiveEllipse(ctx, ox + 14, oy + 62, 8, 1.2, '#dbe9f7');
  });

  atlas.add('decor_sled', 40, 24, (ctx, ox, oy) => {
    festiveEllipse(ctx, ox + 20, oy + 22, 17, 2.4, 'rgba(15,23,42,0.25)');
    // Rear runner
    ctx.strokeStyle = '#7f1d1d';
    ctx.lineWidth = 2.5;
    ctx.lineCap = 'round';
    ctx.beginPath();
    ctx.moveTo(ox + 5, oy + 22);
    ctx.lineTo(ox + 27, oy + 22);
    ctx.quadraticCurveTo(ox + 34, oy + 22, ox + 35, oy + 16);
    ctx.stroke();
    // Front runner
    ctx.strokeStyle = '#c0392b';
    ctx.lineWidth = 3;
    ctx.beginPath();
    ctx.moveTo(ox + 4, oy + 19);
    ctx.lineTo(ox + 27, oy + 19);
    ctx.quadraticCurveTo(ox + 35, oy + 19, ox + 36, oy + 12);
    ctx.stroke();
    ctx.lineCap = 'butt';
    // Supports
    rect(ctx, '#3f2d20', ox + 10, oy + 13, 2, 6);
    rect(ctx, '#3f2d20', ox + 25, oy + 13, 2, 6);
    // Wooden seat slats
    rect(ctx, '#3f2d20', ox + 6, oy + 8, 25, 8);
    rect(ctx, '#8b5e3c', ox + 7, oy + 9, 23, 6);
    rect(ctx, '#5c3b26', ox + 7, oy + 12, 23, 1);
    rect(ctx, '#a97859', ox + 8, oy + 9, 21, 1);
    // Snow on seat and runners
    rect(ctx, '#ffffff', ox + 8, oy + 7, 18, 2);
    rect(ctx, '#e0edf9', ox + 28, oy + 18, 5, 1.5);
    // Rope bow at front
    rect(ctx, '#fbbf24', ox + 32, oy + 14, 3, 2);
    rect(ctx, '#f59e0b', ox + 3, oy + 16, 2, 2);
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

  atlas.add('fx_glow_cool', 128, 128, (ctx, ox, oy) => {
    const gradient = ctx.createRadialGradient(ox + 64, oy + 64, 4, ox + 64, oy + 64, 62);
    gradient.addColorStop(0, 'rgba(198, 236, 255, 0.55)');
    gradient.addColorStop(0.4, 'rgba(125, 211, 252, 0.24)');
    gradient.addColorStop(1, 'rgba(125, 211, 252, 0)');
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
