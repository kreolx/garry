import Phaser from 'phaser';
import { BuildingDescriptor, BuildingStyle, Direction, DoorDescriptor } from '../generated/game';
import { hash2D, rectOrZero, vec2OrZero } from '../game/math';
import { WinterAtlas } from './atlas';

export interface BuildingVisual {
  key: string;
  worldX: number;
  worldY: number;
  width: number;
  height: number;
  depth: number;
  chimneys: Array<{ x: number; y: number }>;
}

const ROOF_RISE = 44;
const OVERHANG = 14;

export function getOrCreateBuildingVisual(
  scene: Phaser.Scene,
  atlas: WinterAtlas,
  building: BuildingDescriptor,
  doors: readonly DoorDescriptor[],
): BuildingVisual {
  const fp = rectOrZero(building.footprint);
  const door = doors.find((d) => d.buildingId === building.buildingId) ?? doors[0];
  const facing = door?.facing ?? Direction.DOWN;
  const doorWorld = vec2OrZero(door?.position);
  const localDoorX = facing === Direction.LEFT || facing === Direction.RIGHT
    ? fp.height / 2
    : Math.max(20, Math.min(fp.width - 20, doorWorld.x - fp.x));
  const key = `bld_${building.style}_${building.templateVariant}_${Math.round(fp.width)}x${Math.round(fp.height)}_${facing}_${Math.round(localDoorX)}`;

  const width = Math.ceil(fp.width + OVERHANG * 2);
  const height = Math.ceil(fp.height + ROOF_RISE + 8);
  const worldX = fp.x - OVERHANG;
  const worldY = fp.y - ROOF_RISE;

  if (!scene.textures.exists(key)) {
    const texture = scene.textures.createCanvas(key, width, height);
    if (texture) {
      texture.context.imageSmoothingEnabled = false;
      drawBuilding(texture.context, width, height, fp.width, fp.height, localDoorX, facing, building.style, building.templateVariant, atlas);
      texture.refresh();
    }
  }

  const chimneys: Array<{ x: number; y: number }> = [];
  if (building.style === BuildingStyle.INN || building.style === BuildingStyle.HOUSE) {
    const side = building.templateVariant % 2 === 0 ? 1 : -1;
    chimneys.push({
      x: worldX + width / 2 + side * fp.width * 0.28,
      y: worldY + ROOF_RISE + fp.height * 0.18,
    });
  }

  return {
    key,
    worldX,
    worldY,
    width,
    height,
    depth: fp.y + fp.height - 6,
    chimneys,
  };
}

function drawBuilding(
  ctx: CanvasRenderingContext2D,
  _w: number,
  _h: number,
  fpW: number,
  fpH: number,
  doorX: number,
  facing: Direction,
  style: BuildingStyle,
  variant: number,
  atlas: WinterAtlas,
): void {
  const left = OVERHANG;
  const top = ROOF_RISE;
  const seed = Math.round(fpW * 7 + fpH * 13 + variant * 31 + style * 17);

  ctx.fillStyle = 'rgba(15, 25, 40, 0.35)';
  ctx.fillRect(left - 4, top + fpH - 10, fpW + 12, 16);

  const palette = getPalette(style, variant);
  const frontWallHeight = 46;

  // Main wall block inside footprint
  fill(ctx, palette.wallDark, left, top + fpH - frontWallHeight, fpW, frontWallHeight);
  fill(ctx, palette.wall, left + 2, top + fpH - frontWallHeight + 2, fpW - 4, frontWallHeight - 4);

  if (style === BuildingStyle.INN) {
    for (let x = 4; x < fpW - 4; x += 32) {
      fill(ctx, palette.trim, left + x, top + fpH - frontWallHeight, 4, frontWallHeight);
    }
    fill(ctx, palette.trim, left, top + fpH - frontWallHeight + 14, fpW, 3);
  } else if (style === BuildingStyle.SHOP) {
    // Striped shop awning
    for (let x = 0; x < fpW; x += 12) {
      fill(ctx, (x / 12) % 2 === 0 ? palette.accent : '#f8fafc', left + x, top + fpH - frontWallHeight - 4, Math.min(12, fpW - x), 8);
    }
    fill(ctx, palette.trim, left, top + fpH - frontWallHeight + 4, fpW, 2);
  } else {
    // Stone foundation course
    for (let x = 0; x < fpW; x += 16) {
      fill(ctx, '#6b5d55', left + x + 1, top + fpH - 8, 14, 6);
    }
  }

  // Roof polygon: gable roof with snowy slopes
  const roofTop = 6;
  const roofBottom = top + fpH - frontWallHeight + 6;
  const ridgeY = roofTop + (roofBottom - roofTop) * 0.42;
  ctx.fillStyle = palette.roofDark;
  ctx.beginPath();
  ctx.moveTo(left - 6, roofBottom);
  ctx.lineTo(left + fpW * 0.18, roofTop);
  ctx.lineTo(left + fpW * 0.82, roofTop);
  ctx.lineTo(left + fpW + 6, roofBottom);
  ctx.closePath();
  ctx.fill();

  // Shingle rows
  for (let y = roofTop + 6; y < roofBottom - 2; y += 7) {
    const t = (y - roofTop) / Math.max(1, roofBottom - roofTop);
    const inset = 6 + (fpW * 0.18) * (1 - t);
    ctx.strokeStyle = palette.roofLine;
    ctx.lineWidth = 1;
    ctx.beginPath();
    ctx.moveTo(left - 4 + inset, y);
    ctx.lineTo(left + fpW + 4 - inset, y);
    ctx.stroke();
    for (let x = inset; x < fpW - inset; x += 14) {
      const offset = Math.floor(y / 7) % 2 === 0 ? 0 : 7;
      fill(ctx, palette.roofLine, left + x + offset, y - 6, 1, 5);
    }
  }

  // Snow blanket on lower roof slope with wavy upper drift line, leaving upper shingles visible
  const snowUpperY = roofTop + (roofBottom - roofTop) * 0.48;
  const upperInset = 6 + (fpW * 0.18) * (1 - (snowUpperY - roofTop) / Math.max(1, roofBottom - roofTop));
  ctx.fillStyle = '#eef5fc';
  ctx.beginPath();
  ctx.moveTo(left + upperInset, snowUpperY);
  ctx.quadraticCurveTo(left + fpW * 0.35, snowUpperY - 6, left + fpW * 0.55, snowUpperY + 2);
  ctx.quadraticCurveTo(left + fpW * 0.75, snowUpperY + 6, left + fpW + 4 - upperInset, snowUpperY - 2);
  ctx.lineTo(left + fpW + 4, roofBottom - 12);
  ctx.lineTo(left + fpW - 4, roofBottom - 6);
  ctx.lineTo(left + fpW * 0.7, roofBottom - 9);
  ctx.lineTo(left + fpW * 0.5, roofBottom - 5);
  ctx.lineTo(left + fpW * 0.3, roofBottom - 9);
  ctx.lineTo(left + 6, roofBottom - 6);
  ctx.lineTo(left - 4, roofBottom - 12);
  ctx.closePath();
  ctx.fill();

  // Cool shadow along snow drift crest
  ctx.strokeStyle = '#c9dcef';
  ctx.lineWidth = 2;
  ctx.beginPath();
  ctx.moveTo(left + upperInset, snowUpperY + 1);
  ctx.quadraticCurveTo(left + fpW * 0.35, snowUpperY - 5, left + fpW * 0.55, snowUpperY + 3);
  ctx.quadraticCurveTo(left + fpW * 0.75, snowUpperY + 7, left + fpW + 4 - upperInset, snowUpperY - 1);
  ctx.stroke();

  // Wind-swept exposed shingle strip near eaves
  ctx.fillStyle = palette.roof;
  ctx.beginPath();
  ctx.moveTo(left + 6, roofBottom - 3);
  ctx.lineTo(left + fpW - 6, roofBottom - 3);
  ctx.lineTo(left + fpW - 12, roofBottom - 8);
  ctx.lineTo(left + 12, roofBottom - 8);
  ctx.closePath();
  ctx.fill();

  // Ridge snow highlight
  fill(ctx, '#ffffff', left + fpW * 0.18, roofTop - 3, fpW * 0.64, 4);
  fill(ctx, '#c9dcef', left - 2, roofBottom - 12, fpW + 4, 2);

  // Icicles along front eave
  for (let x = 4; x < fpW - 2; x += 9) {
    const len = 3 + Math.floor(hash2D(seed, x, 1) * 7);
    fill(ctx, '#dbeafe', left + x, roofBottom - 4, 2, len);
    fill(ctx, '#ffffff', left + x, roofBottom - 4, 1, Math.max(1, len - 2));
  }

  // Chimney
  if (style === BuildingStyle.INN || style === BuildingStyle.HOUSE) {
    const side = variant % 2 === 0 ? 1 : -1;
    const cx = left + fpW / 2 + side * fpW * 0.28;
    const cy = ridgeY + 4;
    fill(ctx, '#4a3530', cx - 7, cy - 12, 14, 22);
    fill(ctx, '#7c5a50', cx - 5, cy - 10, 10, 18);
    fill(ctx, '#5a423b', cx - 5, cy - 4, 10, 2);
    fill(ctx, '#f1f5f9', cx - 8, cy - 14, 16, 4);
  }

  // Windows & door on the facade (south facade for Down, dormer facade for Up)
  if (facing === Direction.DOWN) {
    drawFacade(ctx, left, top + fpH - frontWallHeight, fpW, frontWallHeight, doorX, style, palette, seed, atlas);
  } else if (facing === Direction.UP) {
    // North-facing entrance dormer drawn visibly on the upper part of the roof
    const dormerY = top + 10;
    fill(ctx, palette.wallDark, left + doorX - 22, dormerY, 44, 40);
    fill(ctx, palette.wall, left + doorX - 20, dormerY + 2, 40, 38);
    fill(ctx, palette.roofDark, left + doorX - 25, dormerY - 4, 50, 6);
    fill(ctx, '#f8fafc', left + doorX - 25, dormerY - 6, 50, 3);
    drawDoor(ctx, left + doorX - 9, dormerY + 6, 18, 32, palette, style);
    drawWindow(ctx, left + 10, dormerY + 12, style);
    drawWindow(ctx, left + fpW - 28, dormerY + 12, style);
  } else {
    // Side-facing entrance porch visible on the roof edge
    const isLeft = facing === Direction.LEFT;
    const px = isLeft ? left + 4 : left + fpW - 26;
    const py = top + fpH - frontWallHeight - 12;
    fill(ctx, palette.wallDark, px - 2, py, 26, 44);
    fill(ctx, palette.wall, px, py + 2, 22, 42);
    fill(ctx, '#f8fafc', px - 3, py - 2, 28, 4);
    drawDoor(ctx, px + 3, py + 8, 16, 34, palette, style);
    drawWindow(ctx, left + fpW / 2 - 9, top + fpH - frontWallHeight + 10, style);
  }

  // Hanging signboard beside the entrance
  const signX = facing === Direction.LEFT
    ? left + 30
    : facing === Direction.RIGHT
      ? left + fpW - 52
      : left + Math.max(8, Math.min(fpW - 48, doorX + (doorX < fpW / 2 ? 18 : -42)));
  const signY = facing === Direction.UP ? top + 14 : top + fpH - frontWallHeight + 4;
  drawSign(ctx, signX, signY, style, palette);
}

function drawFacade(
  ctx: CanvasRenderingContext2D,
  left: number,
  wallTop: number,
  fpW: number,
  wallH: number,
  doorX: number,
  style: BuildingStyle,
  palette: ReturnType<typeof getPalette>,
  seed: number,
  atlas: WinterAtlas,
): void {
  void atlas;
  const doorW = 18;
  const doorH = 34;
  const doorY = wallTop + wallH - doorH;
  drawDoor(ctx, left + doorX - doorW / 2, doorY, doorW, doorH, palette, style);

  const slots = [fpW * 0.22, fpW * 0.5, fpW * 0.78];
  for (let i = 0; i < slots.length; i += 1) {
    const wx = Math.round(left + slots[i] - 10);
    if (Math.abs(wx + 10 - (left + doorX)) < 24) continue;
    drawWindow(ctx, wx, wallTop + 12 + (i % 2 === 0 ? 0 : 1), style);
  }
  if (fpW > 300 && hash2D(seed, 1, 1) > 0.3) {
    drawWindow(ctx, left + 16, wallTop + 12, style);
  }
}

function drawDoor(
  ctx: CanvasRenderingContext2D,
  x: number,
  y: number,
  w: number,
  h: number,
  palette: ReturnType<typeof getPalette>,
  style: BuildingStyle,
): void {
  fill(ctx, '#2a1a12', x - 2, y - 2, w + 4, h + 2);
  fill(ctx, palette.door, x, y, w, h);
  fill(ctx, palette.accent, x + 2, y + 3, w - 4, h * 0.4);
  fill(ctx, '#fbbf24', x + w - 5, y + h * 0.55, 2, 3);
  // Warm transom light above door
  fill(ctx, '#fde68a', x + 3, y - 1, w - 6, 2);
  if (style === BuildingStyle.HOUSE) {
    ctx.strokeStyle = '#166534';
    ctx.lineWidth = 2;
    ctx.beginPath();
    ctx.arc(x + w / 2, y + 9, 4, 0, Math.PI * 2);
    ctx.stroke();
    fill(ctx, '#dc2626', x + w / 2 - 1, y + 5, 2, 2);
  }
}

function drawWindow(ctx: CanvasRenderingContext2D, x: number, y: number, style: BuildingStyle): void {
  fill(ctx, '#2a1a12', x - 1, y - 1, 20, 22);
  fill(ctx, '#f59e0b', x, y, 18, 20);
  fill(ctx, '#fde68a', x + 2, y + 2, 14, 16);
  fill(ctx, '#fff7d6', x + 3, y + 3, 5, 6);
  fill(ctx, '#3b2a20', x + 8, y, 2, 20);
  fill(ctx, '#3b2a20', x, y + 9, 18, 2);
  // Frost in corners
  fill(ctx, '#e0f2fe', x, y + 17, 3, 3);
  fill(ctx, '#e0f2fe', x + 15, y, 3, 3);
  // Snowy sill
  fill(ctx, '#ffffff', x - 2, y + 20, 22, 3);
  if (style === BuildingStyle.SHOP) {
    fill(ctx, '#f8fafc', x - 2, y - 4, 22, 2);
  }
}

function drawSign(
  ctx: CanvasRenderingContext2D,
  x: number,
  y: number,
  style: BuildingStyle,
  palette: ReturnType<typeof getPalette>,
): void {
  fill(ctx, '#3f2a1c', x, y, 30, 22);
  fill(ctx, palette.accent, x + 1, y + 1, 28, 20);
  fill(ctx, '#f8fafc', x, y - 1, 30, 3);
  if (style === BuildingStyle.INN) {
    fill(ctx, '#fbbf24', x + 10, y + 7, 9, 10);
    fill(ctx, '#fffbeb', x + 10, y + 6, 9, 3);
    fill(ctx, '#fbbf24', x + 19, y + 9, 3, 5);
  } else if (style === BuildingStyle.SHOP) {
    fill(ctx, '#f472b6', x + 7, y + 8, 6, 6);
    fill(ctx, '#60a5fa', x + 16, y + 8, 6, 6);
    fill(ctx, '#fef08a', x + 11, y + 14, 8, 3);
  } else {
    fill(ctx, '#e0f2fe', x + 13, y + 5, 4, 12);
    fill(ctx, '#e0f2fe', x + 9, y + 9, 12, 4);
  }
}

interface BuildingPalette {
  wall: string;
  wallDark: string;
  trim: string;
  roof: string;
  roofDark: string;
  roofLine: string;
  door: string;
  accent: string;
}

function getPalette(style: BuildingStyle, variant: number): BuildingPalette {
  if (style === BuildingStyle.INN) {
    return {
      wall: '#d8c3a5',
      wallDark: '#3b2518',
      trim: '#4a2e1f',
      roof: '#7f3530',
      roofDark: '#4c1d1a',
      roofLine: '#5f2723',
      door: variant % 2 === 0 ? '#5c3b26' : '#3f2d20',
      accent: '#6b3f24',
    };
  }
  if (style === BuildingStyle.SHOP) {
    const walls = ['#3f6c72', '#5e4266', '#7a5a30'];
    return {
      wall: walls[variant % walls.length],
      wallDark: '#1f2937',
      trim: '#e2e8f0',
      roof: '#475569',
      roofDark: '#1e293b',
      roofLine: '#334155',
      door: '#374151',
      accent: variant % 2 === 0 ? '#9d174d' : '#1e40af',
    };
  }
  const houseWalls = ['#8ea6b8', '#9caf88', '#b59a8a'];
  return {
    wall: houseWalls[variant % houseWalls.length],
    wallDark: '#334155',
    trim: '#e2e8f0',
    roof: '#6b4c3a',
    roofDark: '#3f2a20',
    roofLine: '#543b2d',
    door: variant % 2 === 0 ? '#1e3a8a' : '#7f1d1d',
    accent: '#475569',
  };
}

function fill(ctx: CanvasRenderingContext2D, color: string, x: number, y: number, w: number, h: number): void {
  ctx.fillStyle = color;
  ctx.fillRect(Math.round(x), Math.round(y), Math.round(w), Math.round(h));
}
