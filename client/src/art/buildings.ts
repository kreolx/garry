import Phaser from 'phaser';
import { BuildingDescriptor, BuildingStyle, Direction, DoorDescriptor } from '../generated/game';
import { clamp, hash2D, rectOrZero, vec2OrZero } from '../game/math';
import { WinterAtlas } from './atlas';

export interface BuildingLight {
  x: number; // world X
  y: number; // world Y
  scale: number; // glow scale
  phase: number; // rad, deterministic phase
  frame: 'fx_glow_warm' | 'fx_glow_cool';
}

export interface BuildingVisual {
  key: string;
  worldX: number;
  worldY: number;
  width: number;
  height: number;
  depth: number;
  chimneys: Array<{ x: number; y: number }>;
  lights: BuildingLight[];
}

const OVERHANG = 16;
const ROOF_RISE = 54;
const ROOF_TOP = 12;
const TAU = Math.PI * 2;

const FAIRY_COLORS = ['#fbbf24', '#f87171', '#60a5fa', '#4ade80', '#f472b6'];
const DOOR_COLORS = ['#8f2f2f', '#2f4f86', '#2f6b48', '#b07a24', '#6d3f7a', '#2c6a70'];
const SHUTTER_COLORS = ['#3f6b52', '#7a3340', '#3f5677', '#7a5a26', '#5d4a7a', '#2f6660'];

interface WallSet {
  wall: string;
  wallShade: string;
  wallDark: string;
}

const WALL_SETS: WallSet[] = [
  { wall: '#f3e6c9', wallShade: '#dfcda8', wallDark: '#b8a37c' }, // cream plaster
  { wall: '#e8d2aa', wallShade: '#d2b88c', wallDark: '#ad9164' }, // warm beige
  { wall: '#c9c7be', wallShade: '#b2afa4', wallDark: '#8c897e' }, // stone grey
  { wall: '#c2d0af', wallShade: '#a9ba95', wallDark: '#84956e' }, // sage green
  { wall: '#e3bfb6', wallShade: '#cda39a', wallDark: '#a67f77' }, // dusty rose
  { wall: '#d9ad78', wallShade: '#c0925d', wallDark: '#977147' }, // honey wood
];

interface RoofSet {
  roof: string;
  roofDark: string;
  roofLine: string;
}

const ROOF_SETS: RoofSet[] = [
  { roof: '#4e6383', roofDark: '#33425c', roofLine: '#3f5270' }, // slate blue
  { roof: '#87384a', roofDark: '#5a2130', roofLine: '#6f2c3b' }, // burgundy
  { roof: '#3c6b4f', roofDark: '#274936', roofLine: '#315c43' }, // forest green
  { roof: '#634673', roofDark: '#412c4d', roofLine: '#523a60' }, // plum
  { roof: '#464e5c', roofDark: '#2c323d', roofLine: '#39404c' }, // charcoal
  { roof: '#b45c3f', roofDark: '#7d3b28', roofLine: '#984b33' }, // terracotta
];

const SHOP_AWNINGS: Array<[string, string]> = [
  ['#b91c1c', '#f8fafc'],
  ['#15803d', '#fef3c7'],
  ['#1d4ed8', '#f8fafc'],
  ['#7e22ce', '#fde68a'],
];

interface BuildingPalette {
  wall: string;
  wallShade: string;
  wallDark: string;
  timber: string;
  timberLight: string;
  trim: string;
  roof: string;
  roofDark: string;
  roofLine: string;
  door: string;
  doorDark: string;
  accent: string;
  shutter: string;
  awningA: string;
  awningB: string;
  stone: string;
  stoneLight: string;
  chimney: string;
  chimneyLight: string;
  wreath: string;
  bow: string;
}

type RoofFeature =
  | 'single-dormer'
  | 'twin-dormers'
  | 'central-gable'
  | 'cross-gable'
  | 'twin-gables'
  | 'corner-turret';

interface ChimneySpec {
  x: number;
  topY: number;
  baseY: number;
  width: number;
}

interface LocalLight {
  x: number;
  y: number;
  scale: number;
  phase: number;
  frame: 'fx_glow_warm' | 'fx_glow_cool';
}

interface BuildingLayout {
  stories: number;
  isTwoStory: boolean;
  wallH: number;
  wallTop: number;
  midY: number;
  eaveY: number;
  seed: number;
  palette: BuildingPalette;
  chimneys: ChimneySpec[];
  lights: LocalLight[];
  roofFeature: RoofFeature;
}

export function getOrCreateBuildingVisual(
  scene: Phaser.Scene,
  atlas: WinterAtlas,
  building: BuildingDescriptor,
  doors: readonly DoorDescriptor[],
): BuildingVisual {
  void atlas;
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

  const layout = buildLayout(fp.width, fp.height, localDoorX, facing, building.style, building.templateVariant);

  if (!scene.textures.exists(key)) {
    const texture = scene.textures.createCanvas(key, width, height);
    if (texture) {
      texture.context.imageSmoothingEnabled = false;
      drawBuilding(texture.context, width, height, fp.width, fp.height, localDoorX, facing, building.style, building.templateVariant, layout);
      texture.refresh();
    }
  }

  return {
    key,
    worldX,
    worldY,
    width,
    height,
    depth: fp.y + fp.height - 6,
    chimneys: layout.chimneys.map((c) => ({ x: worldX + c.x, y: worldY + c.topY })),
    lights: layout.lights.map((l) => ({
      x: worldX + l.x,
      y: worldY + l.y,
      scale: l.scale,
      phase: l.phase,
      frame: l.frame,
    })),
  };
}

function storiesFor(style: BuildingStyle, variant: number): number {
  if (style === BuildingStyle.INN) return 2;
  if (style === BuildingStyle.SHOP) return variant >= 2 ? 2 : 1;
  if (style === BuildingStyle.HOUSE) return variant >= 4 ? 2 : 1;
  return variant >= 4 ? 2 : 1;
}

function getPalette(style: BuildingStyle, variant: number): BuildingPalette {
  const wallA = WALL_SETS[((variant % 6) + 6) % 6];
  const roofA = ROOF_SETS[((variant * 2 + 1) % 6 + 6) % 6];
  if (style === BuildingStyle.INN) {
    const walls = [WALL_SETS[0], WALL_SETS[5], WALL_SETS[1], WALL_SETS[4]];
    const wall = walls[((variant % walls.length) + walls.length) % walls.length];
    const roofs = [ROOF_SETS[1], ROOF_SETS[2], ROOF_SETS[0], ROOF_SETS[3]];
    const roof = roofs[((variant % roofs.length) + roofs.length) % roofs.length];
    return {
      wall: wall.wall,
      wallShade: wall.wallShade,
      wallDark: wall.wallDark,
      timber: '#3a2418',
      timberLight: '#5d4030',
      trim: '#e6d2a8',
      roof: roof.roof,
      roofDark: roof.roofDark,
      roofLine: roof.roofLine,
      door: variant % 2 === 0 ? '#5c3520' : '#4a2a1a',
      doorDark: '#2f1c12',
      accent: '#d4a017',
      shutter: '#6b4a2a',
      awningA: '#7a2f2a',
      awningB: '#f4e3c1',
      stone: '#7b6a5e',
      stoneLight: '#988574',
      chimney: '#6b4a3a',
      chimneyLight: '#8c6650',
      wreath: '#1f6b40',
      bow: '#c2262e',
    };
  }
  if (style === BuildingStyle.SHOP) {
    const walls = [WALL_SETS[0], WALL_SETS[4], WALL_SETS[3], WALL_SETS[1]];
    const wall = walls[((variant % walls.length) + walls.length) % walls.length];
    const roofs = [ROOF_SETS[0], ROOF_SETS[3], ROOF_SETS[2], ROOF_SETS[1]];
    const roof = roofs[((variant % roofs.length) + roofs.length) % roofs.length];
    const awning = SHOP_AWNINGS[((variant % SHOP_AWNINGS.length) + SHOP_AWNINGS.length) % SHOP_AWNINGS.length];
    return {
      wall: wall.wall,
      wallShade: wall.wallShade,
      wallDark: wall.wallDark,
      timber: '#4a3528',
      timberLight: '#6e5140',
      trim: '#efe2c4',
      roof: roof.roof,
      roofDark: roof.roofDark,
      roofLine: roof.roofLine,
      door: DOOR_COLORS[((variant + 2) % DOOR_COLORS.length + DOOR_COLORS.length) % DOOR_COLORS.length],
      doorDark: '#221712',
      accent: awning[0],
      shutter: awning[0],
      awningA: awning[0],
      awningB: awning[1],
      stone: '#75675d',
      stoneLight: '#938274',
      chimney: '#5f4b40',
      chimneyLight: '#806457',
      wreath: '#1f6b40',
      bow: '#c2262e',
    };
  }
  // House / fallback
  const door = DOOR_COLORS[((variant + 1) % DOOR_COLORS.length + DOOR_COLORS.length) % DOOR_COLORS.length];
  const shutter = SHUTTER_COLORS[((variant + 2) % SHUTTER_COLORS.length + SHUTTER_COLORS.length) % SHUTTER_COLORS.length];
  return {
    wall: wallA.wall,
    wallShade: wallA.wallShade,
    wallDark: wallA.wallDark,
    timber: '#4a3324',
    timberLight: '#6b4c37',
    trim: '#f2e5c8',
    roof: roofA.roof,
    roofDark: roofA.roofDark,
    roofLine: roofA.roofLine,
    door,
    doorDark: '#2a1a12',
    accent: shutter,
    shutter,
    awningA: '#b91c1c',
    awningB: '#f8fafc',
    stone: '#7b6a5e',
    stoneLight: '#988574',
    chimney: '#6d5040',
    chimneyLight: '#8f6c56',
    wreath: '#1f6b40',
    bow: '#c2262e',
  };
}

function pickRoofFeature(style: BuildingStyle, variant: number, stories: number, fpW: number): RoofFeature {
  const narrow = fpW < 130;
  if (style === BuildingStyle.INN) {
    if (variant % 4 === 1 && !narrow) return 'corner-turret';
    if (variant % 4 === 2 && !narrow) return 'twin-gables';
    if (variant % 4 === 3 && !narrow) return 'cross-gable';
    return 'central-gable';
  }
  if (style === BuildingStyle.SHOP) {
    if (variant % 4 === 1 && !narrow) return 'central-gable';
    if (variant % 4 === 3 && !narrow) return 'twin-dormers';
    return 'single-dormer';
  }
  if (stories === 2) {
    if (variant % 3 === 0 && !narrow) return 'central-gable';
    if (variant % 3 === 1 && !narrow) return 'cross-gable';
    if (variant % 2 === 0 && !narrow) return 'twin-dormers';
    return 'single-dormer';
  }
  const pick = variant % 4;
  if (pick === 0) return 'single-dormer';
  if (pick === 1 && !narrow) return 'cross-gable';
  if (pick === 2 && fpW >= 200) return 'twin-dormers';
  return variant % 2 === 0 ? 'single-dormer' : 'central-gable';
}

function buildLayout(
  fpW: number,
  fpH: number,
  doorX: number,
  facing: Direction,
  style: BuildingStyle,
  variant: number,
): BuildingLayout {
  const stories = storiesFor(style, variant);
  const isTwoStory = stories === 2;
  const maxWall = Math.max(26, fpH - 18);
  const desired = isTwoStory ? clamp(fpH * 0.42, 82, 124) : clamp(fpH * 0.26, 42, 62);
  const wallH = Math.min(desired, maxWall);
  const wallTop = ROOF_RISE + fpH - wallH;
  const midY = wallTop + Math.round(wallH * 0.46);
  const eaveY = wallTop + 5;
  const seed = Math.round(fpW * 7 + fpH * 13 + variant * 31 + style * 17);
  const palette = getPalette(style, variant);
  const roofFeature = pickRoofFeature(style, variant, stories, fpW);

  const centerX = OVERHANG + fpW / 2;
  const chimneyXs: number[] = [];
  if (isTwoStory) {
    const spread = Math.min(fpW * 0.27, 96);
    if (fpW < 120) {
      chimneyXs.push(centerX + (variant % 2 === 0 ? 1 : -1) * Math.min(fpW * 0.22, 28));
    } else {
      chimneyXs.push(centerX - spread, centerX + spread);
    }
  } else {
    const side = variant % 2 === 0 ? 1 : -1;
    chimneyXs.push(centerX + side * Math.min(fpW * 0.28, 74));
  }
  const chimneys: ChimneySpec[] = chimneyXs.map((x) => {
    const cx = clamp(x, OVERHANG + 14, OVERHANG + fpW - 14);
    const baseY = ROOF_TOP + 18 + (variant % 2) * 3;
    const width = 14;
    return { x: cx, topY: baseY - 24, baseY, width };
  });

  const phaseAt = (i: number): number => {
    const v = seed * 0.017 + i * 1.93;
    return ((v % TAU) + TAU) % TAU;
  };

  const left = OVERHANG;
  const lights: LocalLight[] = [];
  const mainScale = clamp(0.85 + (fpW + fpH) / 560, 0.85, 1.45);

  if (facing === Direction.UP) {
    const ecx = clamp(left + doorX, left + 28, left + fpW - 28);
    lights.push({ x: ecx, y: ROOF_RISE - 6, scale: mainScale, phase: phaseAt(0), frame: 'fx_glow_warm' });
    lights.push({ x: left + fpW / 2, y: wallTop + wallH * 0.55, scale: Math.max(0.85, mainScale * 0.8), phase: phaseAt(1), frame: 'fx_glow_warm' });
    lights.push({ x: ecx + 18, y: ROOF_RISE - 22, scale: 0.55, phase: phaseAt(2), frame: 'fx_glow_warm' });
    if (fpW >= 140) {
      lights.push({ x: left + fpW * 0.3, y: eaveY + 4, scale: 0.68, phase: phaseAt(3), frame: 'fx_glow_cool' });
    }
  } else if (facing === Direction.LEFT || facing === Direction.RIGHT) {
    const isLeft = facing === Direction.LEFT;
    const dcx = isLeft ? left + 14 : left + fpW - 14;
    lights.push({ x: left + fpW / 2, y: wallTop + wallH * 0.5, scale: mainScale, phase: phaseAt(0), frame: 'fx_glow_warm' });
    lights.push({ x: dcx, y: wallTop + wallH - 24, scale: 0.55, phase: phaseAt(1), frame: 'fx_glow_warm' });
    if (fpW >= 140) {
      lights.push({ x: left + fpW / 2, y: eaveY + 4, scale: 0.76, phase: phaseAt(2), frame: 'fx_glow_warm' });
    }
    if ((variant + style) % 4 === 3) {
      lights.push({ x: left + fpW * (isLeft ? 0.7 : 0.3), y: wallTop + wallH * 0.35, scale: 0.55, phase: phaseAt(3), frame: 'fx_glow_cool' });
    }
  } else {
    const dcx = clamp(left + doorX, left + 20, left + fpW - 20);
    lights.push({ x: left + fpW / 2, y: wallTop + wallH * 0.52, scale: mainScale, phase: phaseAt(0), frame: 'fx_glow_warm' });
    const lanternSide = dcx < left + fpW / 2 ? 1 : -1;
    lights.push({ x: clamp(dcx + lanternSide * 20, left + 8, left + fpW - 8), y: wallTop + wallH - 34, scale: 0.55, phase: phaseAt(1), frame: 'fx_glow_warm' });
    if (fpW >= 140) {
      lights.push({ x: left + fpW / 2, y: eaveY + 4, scale: 0.76, phase: phaseAt(2), frame: 'fx_glow_warm' });
    }
    if ((variant + style) % 4 === 3) {
      lights.push({ x: left + fpW * 0.28, y: wallTop + wallH * 0.35, scale: 0.55, phase: phaseAt(3), frame: 'fx_glow_cool' });
    }
  }

  return {
    stories,
    isTwoStory,
    wallH,
    wallTop,
    midY,
    eaveY,
    seed,
    palette,
    chimneys,
    lights,
    roofFeature,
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
  layout: BuildingLayout,
): void {
  const left = OVERHANG;
  const bottom = ROOF_RISE + fpH;
  const { wallH, wallTop, midY, eaveY, seed, palette } = layout;

  // Soft ground shadow
  ctx.fillStyle = 'rgba(15, 25, 40, 0.32)';
  ctx.beginPath();
  ctx.ellipse(left + fpW / 2, bottom + 1, fpW / 2 + 10, 9, 0, 0, TAU);
  ctx.fill();
  fill(ctx, 'rgba(15, 25, 40, 0.18)', left - 8, bottom - 4, fpW + 16, 8);

  drawWallStructure(ctx, left, fpW, wallTop, bottom, wallH, midY, layout, style, variant, seed);

  if (style === BuildingStyle.SHOP) {
    drawAwning(ctx, left, fpW, wallTop, midY, wallH, layout, variant);
  }

  drawRoof(ctx, left, fpW, eaveY, wallTop, layout, style, variant, seed, facing, doorX);

  drawRoofFeatures(ctx, left, fpW, eaveY, wallTop, layout, style, variant, seed, facing, doorX);

  for (const chimney of layout.chimneys) {
    drawChimney(ctx, chimney, palette, seed);
  }

  drawEaveGarland(ctx, left, fpW, eaveY, seed, layout, facing);
  if (layout.isTwoStory) {
    drawBeamLights(ctx, left + 7, fpW - 14, midY + 2, seed + 3);
  }

  // Facade (windows / door / entrance structures)
  if (facing === Direction.UP) {
    drawWindowRows(ctx, left, fpW, doorX, bottom, facing, style, variant, seed, layout);
    drawDormerEntrance(ctx, left, fpW, doorX, bottom, layout, style, variant, seed);
    drawSign(ctx, clamp(left + doorX + 34, left + 8, left + fpW - 38), ROOF_RISE + 12, style, palette, variant);
  } else if (facing === Direction.LEFT || facing === Direction.RIGHT) {
    drawWindowRows(ctx, left, fpW, doorX, bottom, facing, style, variant, seed, layout);
    drawSideEntrance(ctx, left, fpW, bottom, facing, layout, style, variant, seed);
  } else {
    drawWindowRows(ctx, left, fpW, doorX, bottom, facing, style, variant, seed, layout);
    drawFrontEntrance(ctx, left, fpW, doorX, bottom, layout, style, variant, seed);
  }

  drawBaseSnow(ctx, left, fpW, bottom, facing, doorX, layout, variant);

  if (style === BuildingStyle.HOUSE || style === BuildingStyle.INN || (style === BuildingStyle.SHOP && variant % 2 === 0)) {
    drawProps(ctx, left, fpW, bottom, facing, doorX, layout, variant, seed);
  }
}

function drawWallStructure(
  ctx: CanvasRenderingContext2D,
  left: number,
  fpW: number,
  wallTop: number,
  bottom: number,
  wallH: number,
  midY: number,
  layout: BuildingLayout,
  style: BuildingStyle,
  variant: number,
  seed: number,
): void {
  const { palette, isTwoStory } = layout;

  if (isTwoStory) {
    const upperH = midY - wallTop;
    const lowerTop = midY - 2;
    // Lower story slightly inset from jetty upper story
    fill(ctx, palette.wallDark, left + 2, lowerTop, fpW - 4, bottom - lowerTop);
    fill(ctx, palette.wall, left + 4, lowerTop + 2, fpW - 8, bottom - lowerTop - 2);
    fill(ctx, palette.wallShade, left + 4, bottom - 18, fpW - 8, 18);
    // Upper story jettied out slightly
    fill(ctx, palette.wallDark, left - 4, wallTop, fpW + 8, upperH + 2);
    fill(ctx, palette.wall, left - 2, wallTop + 2, fpW + 4, upperH - 2);
    fill(ctx, palette.wallShade, left - 2, wallTop + 2, fpW + 4, 8);
    // Jetty shadow
    fill(ctx, 'rgba(24, 18, 14, 0.34)', left - 4, midY - 1, fpW + 8, 5);
    fill(ctx, palette.timber, left - 4, midY - 3, fpW + 8, 4);
  } else {
    fill(ctx, palette.wallDark, left, wallTop, fpW, wallH);
    fill(ctx, palette.wall, left + 2, wallTop + 2, fpW - 4, wallH - 2);
    fill(ctx, palette.wallShade, left + 2, bottom - 20, fpW - 4, 20);
  }

  // Subtle plaster variation patches
  const patchCount = Math.min(26, Math.max(5, Math.round((fpW * wallH) / 3800)));
  for (let i = 0; i < patchCount; i += 1) {
    const px = left + 6 + hash2D(seed + 3, i, 5) * Math.max(1, fpW - 18);
    const py = wallTop + 8 + hash2D(seed + 9, i, 6) * Math.max(1, wallH - 24);
    const light = hash2D(seed + 13, i, 7) > 0.5;
    ctx.fillStyle = light ? 'rgba(255, 248, 232, 0.16)' : 'rgba(60, 45, 30, 0.08)';
    ctx.fillRect(Math.round(px), Math.round(py), 8 + Math.floor(hash2D(seed, i, 8) * 10), 3);
  }

  // Timber framing
  const timber = palette.timber;
  const timberLight = palette.timberLight;
  const beamW = 4;
  const drawBeamV = (x: number, y: number, h: number): void => {
    fill(ctx, timber, x, y, beamW, h);
    fill(ctx, timberLight, x + 1, y, 1, h);
  };
  const drawBeamH = (x: number, y: number, w: number): void => {
    fill(ctx, timber, x, y, w, beamW);
    fill(ctx, timberLight, x, y + 1, w, 1);
  };

  if (isTwoStory) {
    const upperTop = wallTop + 6;
    const upperBottom = midY - 4;
    drawBeamH(left - 1, wallTop + 3, fpW + 2);
    drawBeamV(left + 1, wallTop + 3, midY - wallTop - 1);
    drawBeamV(left + fpW - 5, wallTop + 3, midY - wallTop - 1);
    const studs = Math.max(2, Math.round(fpW / 78));
    for (let i = 1; i < studs; i += 1) {
      const sx = Math.round(left + (fpW * i) / studs);
      if (fpW > 160 || i !== Math.floor(studs / 2)) {
        drawBeamV(sx - 2, upperTop, upperBottom - upperTop);
      }
    }
    // Diagonal braces on upper story corners
    ctx.strokeStyle = timber;
    ctx.lineWidth = 3;
    const brace = Math.min(26, Math.max(12, fpW * 0.08));
    ctx.beginPath();
    ctx.moveTo(left + 2, upperTop + brace);
    ctx.lineTo(left + 2 + brace, upperTop);
    ctx.moveTo(left + fpW - 2, upperTop + brace);
    ctx.lineTo(left + fpW - 2 - brace, upperTop);
    ctx.stroke();
    // Lower story corner posts and center beam
    drawBeamV(left + 5, midY + 1, bottom - midY - 10);
    drawBeamV(left + fpW - 9, midY + 1, bottom - midY - 10);
    if (style === BuildingStyle.INN || style === BuildingStyle.HOUSE) {
      drawBeamH(left + 4, bottom - 14, fpW - 8);
    }
  } else {
    drawBeamH(left + 1, wallTop + 3, fpW - 2);
    drawBeamV(left + 1, wallTop + 2, wallH - 2);
    drawBeamV(left + fpW - 5, wallTop + 2, wallH - 2);
    if (style !== BuildingStyle.SHOP) {
      const studs = Math.max(2, Math.round(fpW / 72));
      for (let i = 1; i < studs; i += 1) {
        const sx = Math.round(left + (fpW * i) / studs);
        drawBeamV(sx - 2, wallTop + 4, wallH - 12);
      }
      ctx.strokeStyle = timber;
      ctx.lineWidth = 3;
      const brace = Math.min(18, Math.max(10, wallH * 0.28));
      ctx.beginPath();
      ctx.moveTo(left + 5, bottom - 18);
      ctx.lineTo(left + 5 + brace, bottom - 18 - brace);
      ctx.moveTo(left + fpW - 5, bottom - 18);
      ctx.lineTo(left + fpW - 5 - brace, bottom - 18 - brace);
      ctx.stroke();
    }
    if (style === BuildingStyle.INN) {
      drawBeamH(left + 1, Math.round(wallTop + wallH * 0.45), fpW - 2);
      void variant;
    }
  }

  // Stone foundation course
  const stoneTop = bottom - 9;
  const stoneH = 9;
  fill(ctx, palette.wallDark, left + (isTwoStory ? 3 : 1), stoneTop, fpW - (isTwoStory ? 6 : 2), stoneH);
  const stoneStep = 15;
  for (let x = 3; x < fpW - 4; x += stoneStep) {
    const bw = Math.min(stoneStep - 2, fpW - 4 - x);
    if (bw <= 2) break;
    const shade = hash2D(seed + 21, x, 3);
    fill(ctx, shade > 0.66 ? palette.stoneLight : palette.stone, left + x + 1, stoneTop + 1, bw, stoneH - 2);
    fill(ctx, 'rgba(255,255,255,0.18)', left + x + 1, stoneTop + 1, bw, 1);
  }
  // Snow settling on foundation corners
  fill(ctx, '#eef5fc', left + 2, stoneTop - 2, Math.min(28, fpW * 0.16), 2);
  fill(ctx, '#eef5fc', left + fpW - 2 - Math.min(28, fpW * 0.16), stoneTop - 2, Math.min(28, fpW * 0.16), 2);
}

function drawAwning(
  ctx: CanvasRenderingContext2D,
  left: number,
  fpW: number,
  wallTop: number,
  midY: number,
  wallH: number,
  layout: BuildingLayout,
  variant: number,
): void {
  const { palette, isTwoStory } = layout;
  void variant;
  const y = isTwoStory ? midY + 4 : Math.round(wallTop + wallH * 0.24);
  const h = 12;
  const stripeW = 10;
  const x0 = left + 6;
  const x1 = left + fpW - 6;
  for (let x = x0, i = 0; x < x1; x += stripeW, i += 1) {
    const w = Math.min(stripeW, x1 - x);
    fill(ctx, i % 2 === 0 ? palette.awningA : palette.awningB, x, y, w, h);
    fill(ctx, 'rgba(20, 20, 30, 0.16)', x, y + h - 3, w, 3);
    // Scalloped lower edge
    ctx.fillStyle = i % 2 === 0 ? palette.awningA : palette.awningB;
    ctx.beginPath();
    ctx.arc(x + w / 2, y + h, w / 2, 0, Math.PI);
    ctx.fill();
  }
  fill(ctx, palette.timber, x0, y - 3, x1 - x0, 3);
  fill(ctx, '#f8fafc', x0 + 1, y - 4, x1 - x0 - 2, 2);
}

function drawRoof(
  ctx: CanvasRenderingContext2D,
  left: number,
  fpW: number,
  eaveY: number,
  wallTop: number,
  layout: BuildingLayout,
  style: BuildingStyle,
  variant: number,
  seed: number,
  facing: Direction,
  doorX: number,
): void {
  void style;
  void variant;
  void facing;
  void doorX;
  const { palette } = layout;
  const eaveL = left - 4;
  const eaveR = left + fpW + 4;
  const inset = Math.min(fpW * 0.32, Math.max(18, fpW * 0.2));
  const ridgeL = left + inset;
  const ridgeR = left + fpW - inset;
  const ridgeY = ROOF_TOP;

  const roofPath = (): void => {
    ctx.beginPath();
    ctx.moveTo(eaveL, eaveY);
    ctx.lineTo(ridgeL, ridgeY);
    ctx.lineTo(ridgeR, ridgeY);
    ctx.lineTo(eaveR, eaveY);
    ctx.closePath();
  };

  // Roof base and shaded edges
  roofPath();
  ctx.fillStyle = palette.roofDark;
  ctx.fill();

  // Inner roof surface
  ctx.beginPath();
  ctx.moveTo(eaveL + 3, eaveY - 1);
  ctx.lineTo(ridgeL + 4, ridgeY + 2);
  ctx.lineTo(ridgeR - 4, ridgeY + 2);
  ctx.lineTo(eaveR - 3, eaveY - 1);
  ctx.closePath();
  ctx.fillStyle = palette.roof;
  ctx.fill();

  // Shingles, clipped to roof
  ctx.save();
  roofPath();
  ctx.clip();
  const rowStep = 9;
  const tickStep = 16;
  for (let y = ridgeY + 8, row = 0; y < eaveY + rowStep; y += rowStep, row += 1) {
    ctx.strokeStyle = palette.roofLine;
    ctx.lineWidth = 1;
    ctx.beginPath();
    ctx.moveTo(eaveL, Math.round(y) + 0.5);
    ctx.lineTo(eaveR, Math.round(y) + 0.5);
    ctx.stroke();
    const offset = row % 2 === 0 ? 0 : tickStep / 2;
    ctx.fillStyle = palette.roofDark;
    for (let x = eaveL + offset; x < eaveR; x += tickStep) {
      ctx.fillRect(Math.round(x), Math.round(y) - 7, 1, 6);
    }
  }
  // Soft eave shadow
  ctx.fillStyle = 'rgba(15, 22, 35, 0.25)';
  ctx.fillRect(eaveL, eaveY - 12, eaveR - eaveL, 12);
  ctx.restore();

  // Snow blanket with wavy lower edge
  const roofSpan = Math.max(1, eaveY - ridgeY);
  const snowBottom = eaveY - Math.max(13, roofSpan * 0.15);
  const t = clamp((snowBottom - ridgeY) / roofSpan, 0.15, 0.95);
  const snowLeft = ridgeL + (eaveL - ridgeL) * t;
  const snowRight = ridgeR + (eaveR - ridgeR) * t;
  const snowTop = ridgeY - 3;
  const waves = 6;
  ctx.beginPath();
  ctx.moveTo(left + inset - 4, snowTop);
  ctx.lineTo(left + fpW - inset + 4, snowTop);
  ctx.lineTo(snowRight + 3, snowBottom);
  for (let i = waves; i >= 0; i -= 1) {
    const x1 = snowLeft - 3 + ((snowRight - snowLeft + 6) * i) / waves;
    const x2 = snowLeft - 3 + ((snowRight - snowLeft + 6) * (i - 0.5)) / waves;
    const dip = i % 2 === 0 ? 5 : -2;
    ctx.quadraticCurveTo(x2, snowBottom + dip + 4, x1, snowBottom + (i % 2 === 0 ? 0 : 2));
  }
  ctx.closePath();
  ctx.fillStyle = '#eef5fc';
  ctx.fill();

  // Snow shading along drift crest / lower lip
  ctx.strokeStyle = '#c9dcef';
  ctx.lineWidth = 2;
  ctx.beginPath();
  ctx.moveTo(snowLeft, snowBottom);
  for (let i = 0; i <= waves; i += 1) {
    const x = snowLeft + ((snowRight - snowLeft) * i) / waves;
    const xm = snowLeft + ((snowRight - snowLeft) * (i + 0.5)) / waves;
    const y = snowBottom + (i % 2 === 0 ? 0 : 2);
    if (i === waves) {
      ctx.lineTo(x, y);
    } else {
      ctx.quadraticCurveTo(xm, snowBottom + (i % 2 === 0 ? 7 : 1), x, y);
    }
  }
  ctx.stroke();

  // Soft snow highlights
  ctx.fillStyle = '#ffffff';
  ctx.beginPath();
  ctx.ellipse(left + fpW * 0.5, ridgeY + roofSpan * 0.28, Math.max(8, fpW * 0.16), Math.max(3, roofSpan * 0.06), -0.05, 0, TAU);
  ctx.fill();
  ctx.globalAlpha = 0.55;
  ctx.beginPath();
  ctx.ellipse(left + fpW * 0.3, ridgeY + roofSpan * 0.48, Math.max(6, fpW * 0.1), 4, -0.25, 0, TAU);
  ctx.ellipse(left + fpW * 0.7, ridgeY + roofSpan * 0.42, Math.max(6, fpW * 0.12), 4, 0.22, 0, TAU);
  ctx.fill();
  ctx.globalAlpha = 1;

  // Exposed shingle strip near eaves
  ctx.fillStyle = palette.roof;
  ctx.beginPath();
  ctx.moveTo(eaveL + 4, eaveY - 2);
  ctx.lineTo(eaveR - 4, eaveY - 2);
  ctx.lineTo(eaveR - 12, snowBottom - 1);
  ctx.lineTo(eaveL + 12, snowBottom - 1);
  ctx.closePath();
  ctx.fill();
  ctx.strokeStyle = palette.roofDark;
  ctx.lineWidth = 1;
  for (let x = eaveL + 16; x < eaveR - 10; x += 14) {
    ctx.beginPath();
    ctx.moveTo(x, snowBottom);
    ctx.lineTo(x + 2, eaveY - 2);
    ctx.stroke();
  }

  // Snow lip on eave
  ctx.fillStyle = '#f8fbff';
  ctx.beginPath();
  ctx.moveTo(eaveL - 2, eaveY - 7);
  ctx.quadraticCurveTo(left + fpW * 0.25, eaveY - 2, left + fpW * 0.5, eaveY - 6);
  ctx.quadraticCurveTo(left + fpW * 0.75, eaveY - 1, eaveR + 2, eaveY - 7);
  ctx.lineTo(eaveR + 2, eaveY + 1);
  ctx.lineTo(eaveL - 2, eaveY + 1);
  ctx.closePath();
  ctx.fill();
  fill(ctx, '#c9dcef', eaveL - 1, eaveY + 1, eaveR - eaveL + 2, 2);

  // Ridge snow highlight
  const ridgeCapW = ridgeR - ridgeL + 12;
  ctx.fillStyle = '#ffffff';
  ctx.beginPath();
  ctx.ellipse((ridgeL + ridgeR) / 2, ridgeY - 2, ridgeCapW / 2, 5, 0, 0, TAU);
  ctx.fill();
  ctx.fillStyle = '#dbe9f7';
  ctx.beginPath();
  ctx.ellipse((ridgeL + ridgeR) / 2, ridgeY + 2, ridgeCapW / 2 - 4, 2.5, 0, 0, TAU);
  ctx.fill();

  // Icicles along eave
  const icicleMax = Math.max(1, Math.floor((fpW - 8) / 11));
  for (let i = 0; i < icicleMax; i += 1) {
    const x = eaveL + 6 + hash2D(seed + 41, i, 1) * (fpW - 6);
    const len = 3 + Math.floor(hash2D(seed + 43, i, 2) * 8);
    const w = 2 + (hash2D(seed + 47, i, 3) > 0.6 ? 1 : 0);
    ctx.fillStyle = '#dbeafe';
    ctx.beginPath();
    ctx.moveTo(x - w / 2, eaveY + 2);
    ctx.lineTo(x + w / 2, eaveY + 2);
    ctx.lineTo(x, eaveY + 2 + len);
    ctx.closePath();
    ctx.fill();
    fill(ctx, '#ffffff', x - 0.5, eaveY + 2, 1, Math.max(1, len - 3));
  }

  // Small snow drifts on roof corners
  ctx.fillStyle = '#ffffff';
  ctx.beginPath();
  ctx.ellipse(eaveL + 10, eaveY - 10, 12, 5, -0.2, 0, TAU);
  ctx.ellipse(eaveR - 10, eaveY - 12, 13, 5, 0.2, 0, TAU);
  ctx.fill();

  void wallTop;
}

function drawRoofFeatures(
  ctx: CanvasRenderingContext2D,
  left: number,
  fpW: number,
  eaveY: number,
  wallTop: number,
  layout: BuildingLayout,
  style: BuildingStyle,
  variant: number,
  seed: number,
  facing: Direction,
  doorX: number,
): void {
  const { palette, roofFeature } = layout;
  const centerX = left + fpW / 2;

  if (roofFeature === 'central-gable') {
    drawGable(ctx, centerX, wallTop + 2, clamp(fpW * 0.2, 26, 58), eaveY, wallTop, palette, style, variant, seed, true);
    return;
  }
  if (roofFeature === 'twin-gables') {
    if (fpW < 170) {
      drawGable(ctx, centerX, wallTop + 2, clamp(fpW * 0.2, 26, 52), eaveY, wallTop, palette, style, variant, seed, true);
      return;
    }
    const offset = fpW * 0.21;
    drawGable(ctx, centerX - offset, wallTop + 2, clamp(fpW * 0.14, 20, 40), eaveY, wallTop, palette, style, variant, seed + 1, false);
    drawGable(ctx, centerX + offset, wallTop + 2, clamp(fpW * 0.14, 20, 40), eaveY, wallTop, palette, style, variant, seed + 2, false);
    return;
  }
  if (roofFeature === 'cross-gable') {
    const side = doorX < fpW / 2 ? 1 : -1;
    const gx = centerX + side * Math.min(fpW * 0.22, 62);
    drawGable(ctx, clamp(gx, left + 34, left + fpW - 34), wallTop + 2, clamp(fpW * 0.16, 22, 44), eaveY, wallTop, palette, style, variant, seed, true);
    const dx = centerX - side * Math.min(fpW * 0.18, 48);
    drawDormer(ctx, dx, eaveY + 2, clamp(fpW * 0.13, 30, 42), 34, 16, palette, seed + 17);
    return;
  }
  if (roofFeature === 'corner-turret' && fpW >= 130) {
    drawTurret(ctx, left, fpW, wallTop, eaveY, layout, style, variant, seed, facing, doorX);
    return;
  }
  if (roofFeature === 'twin-dormers' && fpW >= 180) {
    const ox = Math.min(fpW * 0.2, 80);
    const dw = clamp(fpW * 0.12, 34, 46);
    const dh = clamp((eaveY - ROOF_TOP) * 0.32, 30, 44);
    drawDormer(ctx, centerX - ox, eaveY + 2, dw, dh, 16, palette, seed + 3);
    drawDormer(ctx, centerX + ox, eaveY + 2, dw, dh, 16, palette, seed + 4);
    return;
  }
  // Single dormer
  const dw = clamp(fpW * 0.16, 34, 48);
  const dh = clamp((eaveY - ROOF_TOP) * 0.3, 30, 44);
  const dx = style === BuildingStyle.INN ? centerX : left + fpW * (variant % 2 === 0 ? 0.5 : 0.36 + (variant % 2) * 0.1);
  drawDormer(ctx, clamp(dx, left + dw / 2 + 12, left + fpW - dw / 2 - 12), eaveY + 2, dw, dh, 16, palette, seed + 5);
}

function drawGable(
  ctx: CanvasRenderingContext2D,
  cx: number,
  baseY: number,
  halfW: number,
  eaveY: number,
  wallTop: number,
  palette: BuildingPalette,
  style: BuildingStyle,
  variant: number,
  seed: number,
  withWindow: boolean,
): void {
  const avail = Math.max(18, baseY - (ROOF_TOP + 2));
  const rise = Math.min(avail, Math.max(32, (eaveY - wallTop) + 16), clamp(halfW * 1.25, 32, 68));
  const apexY = Math.max(ROOF_TOP + 2, baseY - rise);
  const x0 = cx - halfW;
  const x1 = cx + halfW;

  // Outer dark timber triangle
  ctx.beginPath();
  ctx.moveTo(x0, baseY);
  ctx.lineTo(cx, apexY);
  ctx.lineTo(x1, baseY);
  ctx.closePath();
  ctx.fillStyle = palette.timber;
  ctx.fill();

  // Wall inset
  const insetX = Math.min(5, halfW * 0.2);
  const insetY = Math.min(6, rise * 0.18);
  ctx.beginPath();
  ctx.moveTo(x0 + insetX, baseY);
  ctx.lineTo(cx, apexY + insetY);
  ctx.lineTo(x1 - insetX, baseY);
  ctx.closePath();
  ctx.fillStyle = palette.wall;
  ctx.fill();

  // Timber beams inside gable
  fill(ctx, palette.timber, cx - 2, apexY + insetY + 2, 4, baseY - apexY - insetY - 2);
  fill(ctx, palette.timber, x0 + insetX, baseY - Math.round(rise * 0.32), x1 - x0 - insetX * 2, 3);
  ctx.strokeStyle = palette.timber;
  ctx.lineWidth = 2;
  ctx.beginPath();
  ctx.moveTo(x0 + insetX + 3, baseY - 3);
  ctx.lineTo(cx - 5, baseY - Math.round(rise * 0.32));
  ctx.moveTo(x1 - insetX - 3, baseY - 3);
  ctx.lineTo(cx + 5, baseY - Math.round(rise * 0.32));
  ctx.stroke();

  // Snowy gable roof edges
  ctx.lineCap = 'round';
  ctx.strokeStyle = '#f8fbff';
  ctx.lineWidth = 6;
  ctx.beginPath();
  ctx.moveTo(x0 - 3, baseY + 1);
  ctx.lineTo(cx, apexY - 1);
  ctx.lineTo(x1 + 3, baseY + 1);
  ctx.stroke();
  ctx.strokeStyle = '#c9dcef';
  ctx.lineWidth = 2;
  ctx.beginPath();
  ctx.moveTo(x0 - 2, baseY + 4);
  ctx.lineTo(cx, apexY + 3);
  ctx.lineTo(x1 + 2, baseY + 4);
  ctx.stroke();
  ctx.lineCap = 'butt';

  // Snow cap at gable peak
  ctx.fillStyle = '#ffffff';
  ctx.beginPath();
  ctx.ellipse(cx, apexY - 1, 6, 3.5, 0, 0, TAU);
  ctx.fill();

  if (withWindow && halfW >= 26) {
    const wy = apexY + (baseY - apexY) * 0.5;
    const ww = clamp(halfW * 0.5, 16, 22);
    const wh = clamp(rise * 0.3, 14, 22);
    drawWindow(ctx, cx - ww / 2, Math.min(wy, baseY - wh - 4), ww, wh, style, palette, variant, seed, 0, {
      shutters: false,
      box: false,
      wreath: false,
      display: false,
    });
  }
}

function drawDormer(
  ctx: CanvasRenderingContext2D,
  cx: number,
  baseY: number,
  w: number,
  h: number,
  roofRise: number,
  palette: BuildingPalette,
  seed: number,
): void {
  const maxH = baseY - ROOF_TOP - roofRise - 6;
  const bodyH = Math.max(18, Math.min(h, maxH));
  const topY = baseY - bodyH;
  const x = cx - w / 2;

  // Wall box
  fill(ctx, palette.wallDark, x - 2, topY, w + 4, bodyH);
  fill(ctx, palette.wall, x, topY + 2, w, bodyH - 2);
  fill(ctx, palette.timber, x - 2, topY, 4, bodyH);
  fill(ctx, palette.timber, x + w - 2, topY, 4, bodyH);

  // Dormer roof
  const roofHalf = w / 2 + 7;
  ctx.beginPath();
  ctx.moveTo(cx - roofHalf, topY + 2);
  ctx.lineTo(cx, topY - roofRise);
  ctx.lineTo(cx + roofHalf, topY + 2);
  ctx.closePath();
  ctx.fillStyle = palette.roofDark;
  ctx.fill();
  ctx.beginPath();
  ctx.moveTo(cx - roofHalf + 4, topY);
  ctx.lineTo(cx, topY - roofRise + 4);
  ctx.lineTo(cx + roofHalf - 4, topY);
  ctx.closePath();
  ctx.fillStyle = palette.roof;
  ctx.fill();
  // Snow on dormer roof
  ctx.strokeStyle = '#f8fbff';
  ctx.lineWidth = 5;
  ctx.lineCap = 'round';
  ctx.beginPath();
  ctx.moveTo(cx - roofHalf, topY + 1);
  ctx.lineTo(cx, topY - roofRise);
  ctx.lineTo(cx + roofHalf, topY + 1);
  ctx.stroke();
  ctx.lineCap = 'butt';
  ctx.fillStyle = '#ffffff';
  ctx.beginPath();
  ctx.ellipse(cx, topY - roofRise + 1, 5, 3, 0, 0, TAU);
  ctx.fill();

  // Dormer window
  const ww = clamp(w * 0.55, 14, 24);
  const wh = clamp(bodyH * 0.58, 12, 24);
  const wx = cx - ww / 2;
  const wy = topY + Math.max(4, (bodyH - wh) / 2 + 2);
  drawWindow(ctx, wx, wy, ww, wh, BuildingStyle.HOUSE, palette, 0, seed, 0, {
    shutters: false,
    box: false,
    wreath: false,
    display: false,
  });
  // Snow on sill
  fill(ctx, '#ffffff', x - 2, baseY - 3, w + 4, 3);
}

function drawTurret(
  ctx: CanvasRenderingContext2D,
  left: number,
  fpW: number,
  wallTop: number,
  eaveY: number,
  layout: BuildingLayout,
  style: BuildingStyle,
  variant: number,
  seed: number,
  facing: Direction,
  doorX: number,
): void {
  const { palette } = layout;
  let side = -1;
  if (facing === Direction.LEFT) side = 1;
  else if (facing === Direction.RIGHT) side = -1;
  else side = doorX > fpW / 2 ? -1 : 1;
  const centerX = side < 0 ? left + 34 : left + fpW - 34;
  const halfW = 22;
  const topY = Math.max(ROOF_TOP + 24, wallTop - 18);
  const baseY = eaveY + 4;
  const apexY = Math.max(2, topY - 40);

  // Tower body
  fill(ctx, palette.wallDark, centerX - halfW, topY, halfW * 2, baseY - topY);
  fill(ctx, palette.wall, centerX - halfW + 2, topY + 2, halfW * 2 - 4, baseY - topY - 2);
  fill(ctx, palette.wallShade, centerX + halfW - 9, topY + 2, 7, baseY - topY - 2);
  // Timber ring bands
  fill(ctx, palette.timber, centerX - halfW - 1, topY, halfW * 2 + 2, 4);
  fill(ctx, palette.timber, centerX - halfW - 1, baseY - 5, halfW * 2 + 2, 4);
  // Window
  drawWindow(ctx, centerX - 8, topY + 14, 16, 18, style, palette, variant, seed, 1, {
    shutters: false,
    box: false,
    wreath: false,
    display: false,
  });
  // Conical snowy roof
  ctx.beginPath();
  ctx.moveTo(centerX - halfW - 5, topY + 2);
  ctx.lineTo(centerX, apexY);
  ctx.lineTo(centerX + halfW + 5, topY + 2);
  ctx.closePath();
  ctx.fillStyle = palette.roofDark;
  ctx.fill();
  ctx.beginPath();
  ctx.moveTo(centerX - halfW, topY);
  ctx.lineTo(centerX, apexY + 4);
  ctx.lineTo(centerX + halfW, topY);
  ctx.closePath();
  ctx.fillStyle = palette.roof;
  ctx.fill();
  // Snow cone
  ctx.beginPath();
  ctx.moveTo(centerX - halfW - 3, topY + 1);
  ctx.quadraticCurveTo(centerX - halfW * 0.4, apexY + 10, centerX, apexY - 1);
  ctx.quadraticCurveTo(centerX + halfW * 0.4, apexY + 10, centerX + halfW + 3, topY + 1);
  ctx.quadraticCurveTo(centerX, topY + 9, centerX - halfW - 3, topY + 1);
  ctx.closePath();
  ctx.fillStyle = '#f8fbff';
  ctx.fill();
  ctx.fillStyle = '#c9dcef';
  ctx.beginPath();
  ctx.ellipse(centerX, topY + 2, halfW + 3, 4, 0, 0, TAU);
  ctx.fill();
  // Finial star
  drawStar(ctx, centerX, apexY - 2, 4, '#fbbf24', '#fffbeb');
}

function drawChimney(
  ctx: CanvasRenderingContext2D,
  chimney: ChimneySpec,
  palette: BuildingPalette,
  seed: number,
): void {
  const x = Math.round(chimney.x - chimney.width / 2);
  const w = chimney.width;
  const top = chimney.topY;
  const base = chimney.baseY;
  const bodyTop = top + 5;

  fill(ctx, '#2f231e', x - 1, bodyTop, w + 2, base - bodyTop);
  fill(ctx, palette.chimney, x, bodyTop + 1, w, base - bodyTop - 1);
  fill(ctx, palette.chimneyLight, x + 1, bodyTop + 1, 3, base - bodyTop - 1);
  // Brick lines
  for (let y = bodyTop + 6; y < base - 2; y += 6) {
    fill(ctx, 'rgba(40, 26, 20, 0.45)', x, y, w, 1);
    const offset = Math.floor(hash2D(seed, y, 9) * (w - 6));
    fill(ctx, 'rgba(40, 26, 20, 0.35)', x + 2 + offset, y - 5, 1, 5);
  }
  // Chimney cap
  fill(ctx, '#3a2a22', x - 2, bodyTop, w + 4, 4);
  // Snow cap
  ctx.fillStyle = '#ffffff';
  ctx.beginPath();
  ctx.ellipse(chimney.x, top + 2, w / 2 + 2, 4.5, 0, 0, TAU);
  ctx.fill();
  ctx.fillStyle = '#c9dcef';
  ctx.beginPath();
  ctx.ellipse(chimney.x, top + 4.5, w / 2 + 1, 2, 0, 0, TAU);
  ctx.fill();
  // Snow dribble on one side
  fill(ctx, '#eef5fc', x - 1, bodyTop + 2, 4, 6 + Math.floor(hash2D(seed, x, 2) * 5));
}

function drawEaveGarland(
  ctx: CanvasRenderingContext2D,
  left: number,
  fpW: number,
  eaveY: number,
  seed: number,
  layout: BuildingLayout,
  facing: Direction,
): void {
  void facing;
  const x0 = left + 8;
  const x1 = left + fpW - 8;
  if (x1 - x0 < 20) return;
  const segW = Math.max(28, Math.min(44, (x1 - x0) / Math.max(1, Math.round((x1 - x0) / 40))));
  const y = eaveY + 2;
  ctx.strokeStyle = '#14532d';
  ctx.lineWidth = 2.5;
  ctx.beginPath();
  ctx.moveTo(x0, y);
  for (let x = x0; x < x1; x += segW) {
    const nx = Math.min(x1, x + segW);
    ctx.quadraticCurveTo((x + nx) / 2, y + 7, nx, y);
  }
  ctx.stroke();
  ctx.strokeStyle = '#22c55e';
  ctx.lineWidth = 1;
  ctx.stroke();

  let i = 0;
  for (let x = x0; x <= x1; x += segW, i += 1) {
    const nx = Math.min(x1, x + segW);
    const mx = (x + nx) / 2;
    const my = y + 4;
    const color = FAIRY_COLORS[(i + seed) % FAIRY_COLORS.length];
    ctx.fillStyle = color;
    ctx.beginPath();
    ctx.arc(mx, my, 2, 0, TAU);
    ctx.fill();
    ctx.fillStyle = 'rgba(255, 244, 200, 0.35)';
    ctx.beginPath();
    ctx.arc(mx, my, 3.6, 0, TAU);
    ctx.fill();
    if (i % 2 === 0) {
      ctx.fillStyle = '#dc2626';
      ctx.beginPath();
      ctx.arc(x + segW * 0.2, y + 2, 1.4, 0, TAU);
      ctx.arc(x + segW * 0.8, y + 2, 1.4, 0, TAU);
      ctx.fill();
    }
  }
  void layout;
}

function drawBeamLights(
  ctx: CanvasRenderingContext2D,
  x: number,
  w: number,
  y: number,
  seed: number,
): void {
  if (w < 40) return;
  ctx.strokeStyle = '#14532d';
  ctx.lineWidth = 1.5;
  ctx.beginPath();
  ctx.moveTo(x, y);
  for (let sx = x; sx < x + w; sx += 30) {
    const nx = Math.min(x + w, sx + 30);
    ctx.quadraticCurveTo((sx + nx) / 2, y + 4, nx, y);
  }
  ctx.stroke();
  let i = 0;
  for (let sx = x + 15; sx < x + w; sx += 30, i += 1) {
    const c = FAIRY_COLORS[(i + seed) % FAIRY_COLORS.length];
    ctx.fillStyle = c;
    ctx.beginPath();
    ctx.arc(sx, y + 2, 1.8, 0, TAU);
    ctx.fill();
  }
}

function drawWindowRows(
  ctx: CanvasRenderingContext2D,
  left: number,
  fpW: number,
  doorX: number,
  bottom: number,
  facing: Direction,
  style: BuildingStyle,
  variant: number,
  seed: number,
  layout: BuildingLayout,
): void {
  const { wallTop, midY, isTwoStory, palette } = layout;
  const isShop = style === BuildingStyle.SHOP;
  const doorCx = facing === Direction.DOWN
    ? clamp(left + doorX, left + 20, left + fpW - 20)
    : facing === Direction.LEFT
      ? left + 14
      : facing === Direction.RIGHT
        ? left + fpW - 14
        : -9999;

  interface Row { top: number; bottom: number; upper: boolean }
  const rows: Row[] = [];
  if (isTwoStory) {
    rows.push({ top: wallTop + 8, bottom: midY - 8, upper: true });
    rows.push({ top: midY + 8, bottom: bottom - 14, upper: false });
  } else {
    rows.push({ top: wallTop + (isShop ? 20 : 10), bottom: bottom - 14, upper: false });
  }

  let windowIndex = 0;
  for (const row of rows) {
    const availH = row.bottom - row.top;
    if (availH < 10) continue;
    const baseH = clamp(Math.floor(availH * 0.86), 14, isShop && !row.upper ? 30 : 26);
    const baseW = isShop && !row.upper ? clamp(baseH + 8, 24, 38) : clamp(baseH * 0.84, 16, 24);
    const sidePad = row.upper ? 12 : 14;
    const usable = Math.max(10, fpW - sidePad * 2);
    const maxCols = Math.max(1, Math.floor(usable / (baseW + 26)));
    const cols = Math.max(1, Math.min(6, maxCols));
    const winY = row.top + Math.max(0, Math.floor((availH - baseH) / 2));
    for (let c = 0; c < cols; c += 1) {
      const cx = left + sidePad + (usable * (c + 0.5)) / cols;
      const w = baseW;
      const h = baseH;
      // Keep clear of the door / side entrance on the lower row
      const rowIsDoorRow = !row.upper || (!isTwoStory && !row.upper);
      if (rowIsDoorRow && facing === Direction.DOWN) {
        if (Math.abs(cx - doorCx) < w / 2 + (style === BuildingStyle.INN ? 16 : 13) + 6) continue;
      }
      if (rowIsDoorRow && (facing === Direction.LEFT || facing === Direction.RIGHT)) {
        if (Math.abs(cx - doorCx) < w / 2 + 20) continue;
      }
      const wx = clamp(cx - w / 2, left + 6, left + fpW - 6 - w);
      const shutters = !isShop && (variant % 2 === 0 || row.upper || hash2D(seed + 61, c, windowIndex) > 0.55);
      const box = !isShop && (!row.upper ? variant % 2 === 0 || hash2D(seed + 67, c, windowIndex) > 0.5 : variant % 3 === 0);
      const wreath = !isShop && hash2D(seed + 71, c, windowIndex) > 0.78 && w >= 18 && h >= 18;
      drawWindow(ctx, wx, winY, w, h, style, palette, variant, seed, windowIndex, {
        shutters,
        box,
        wreath,
        display: isShop && !row.upper,
      });
      windowIndex += 1;
    }
  }
}

function drawFrontEntrance(
  ctx: CanvasRenderingContext2D,
  left: number,
  fpW: number,
  doorX: number,
  bottom: number,
  layout: BuildingLayout,
  style: BuildingStyle,
  variant: number,
  seed: number,
): void {
  const { wallTop, wallH, isTwoStory, midY, palette } = layout;
  const doorW = style === BuildingStyle.INN ? 24 : style === BuildingStyle.SHOP ? 20 : 18;
  const maxDoorH = Math.max(14, wallH - (isTwoStory ? 14 : 12));
  const desiredH = style === BuildingStyle.INN ? 42 : style === BuildingStyle.SHOP ? 36 : 36;
  const doorH = Math.min(desiredH, maxDoorH);
  const dcx = clamp(left + doorX, left + doorW / 2 + 8, left + fpW - doorW / 2 - 8);
  const baseY = bottom - 4;
  const topY = baseY - doorH;

  // Porch canopy / step
  fill(ctx, '#9a8574', dcx - doorW / 2 - 6, baseY, doorW + 12, 5);
  fill(ctx, '#e8f1fa', dcx - doorW / 2 - 4, baseY - 1, doorW + 8, 3);
  drawDoor(ctx, dcx, baseY, doorW, doorH, style, palette, variant, seed);

  // Lantern beside the door
  const lanternSide = dcx < left + fpW / 2 ? 1 : -1;
  const lx = clamp(dcx + lanternSide * (doorW / 2 + 10), left + 10, left + fpW - 10);
  drawLantern(ctx, lx, Math.max(wallTop + 10, topY + 4), palette);

  // Hanging signboard beside the entrance
  const signW = 30;
  const signX = clamp(
    dcx + lanternSide * (doorW / 2 + signW / 2 + 16),
    left + 6,
    left + fpW - signW - 6,
  );
  const signY = isTwoStory ? Math.max(midY + 6, topY - 20) : Math.max(wallTop + 7, topY + 2);
  drawSign(ctx, signX, signY, style, palette, variant);

  // House / inn door wreath is drawn by drawDoor; add tiny snow drift at foot
  ctx.fillStyle = '#ffffff';
  ctx.beginPath();
  ctx.ellipse(dcx - doorW / 2 - 2, baseY - 1, 6, 3, 0, 0, TAU);
  ctx.ellipse(dcx + doorW / 2 + 2, baseY - 1, 6, 3, 0, 0, TAU);
  ctx.fill();
}

function drawDormerEntrance(
  ctx: CanvasRenderingContext2D,
  left: number,
  fpW: number,
  doorX: number,
  bottom: number,
  layout: BuildingLayout,
  style: BuildingStyle,
  variant: number,
  seed: number,
): void {
  void bottom;
  const { palette } = layout;
  const ecx = clamp(left + doorX, left + 30, left + fpW - 30);
  const halfW = clamp(fpW * 0.16, 26, 44);
  const baseY = ROOF_RISE + 4;
  const wallTopY = Math.max(ROOF_TOP + 14, ROOF_RISE - 34);
  const apexY = Math.max(4, wallTopY - 20);

  // Dormer entrance wall
  fill(ctx, palette.wallDark, ecx - halfW, wallTopY, halfW * 2, baseY - wallTopY);
  fill(ctx, palette.wall, ecx - halfW + 2, wallTopY + 2, halfW * 2 - 4, baseY - wallTopY - 2);
  fill(ctx, palette.timber, ecx - halfW, wallTopY, 4, baseY - wallTopY);
  fill(ctx, palette.timber, ecx + halfW - 4, wallTopY, 4, baseY - wallTopY);
  fill(ctx, palette.timber, ecx - halfW, wallTopY, halfW * 2, 4);

  // Gable triangle roof
  ctx.beginPath();
  ctx.moveTo(ecx - halfW - 6, wallTopY + 2);
  ctx.lineTo(ecx, apexY);
  ctx.lineTo(ecx + halfW + 6, wallTopY + 2);
  ctx.closePath();
  ctx.fillStyle = palette.roofDark;
  ctx.fill();
  ctx.beginPath();
  ctx.moveTo(ecx - halfW - 2, wallTopY);
  ctx.lineTo(ecx, apexY + 4);
  ctx.lineTo(ecx + halfW + 2, wallTopY);
  ctx.closePath();
  ctx.fillStyle = palette.roof;
  ctx.fill();
  // Snowy roof edges
  ctx.strokeStyle = '#f8fbff';
  ctx.lineWidth = 6;
  ctx.lineCap = 'round';
  ctx.beginPath();
  ctx.moveTo(ecx - halfW - 5, wallTopY + 1);
  ctx.lineTo(ecx, apexY - 1);
  ctx.lineTo(ecx + halfW + 5, wallTopY + 1);
  ctx.stroke();
  ctx.lineCap = 'butt';
  ctx.fillStyle = '#ffffff';
  ctx.beginPath();
  ctx.ellipse(ecx, apexY - 1, 5, 3, 0, 0, TAU);
  ctx.fill();

  // Entrance door
  const doorW = style === BuildingStyle.INN ? 20 : 18;
  const doorH = Math.min(style === BuildingStyle.INN ? 36 : 32, Math.max(18, baseY - apexY - 10));
  const baseDoorY = Math.min(baseY + 2, ROOF_RISE + 8);
  const topDoorY = baseDoorY - doorH;
  if (topDoorY < apexY + 6) {
    // Very shallow roof margin: draw a modest door closer to the eave
    return;
  }
  drawDoor(ctx, ecx, baseDoorY, doorW, doorH, style, palette, variant, seed);

  // Small snow drift in front of entrance
  fill(ctx, '#ffffff', ecx - doorW / 2 - 5, baseDoorY - 1, doorW + 10, 3);

  drawLantern(ctx, clamp(ecx + doorW / 2 + 10, left + 12, left + fpW - 12), topDoorY + 4, palette);
}

function drawSideEntrance(
  ctx: CanvasRenderingContext2D,
  left: number,
  fpW: number,
  bottom: number,
  facing: Direction,
  layout: BuildingLayout,
  style: BuildingStyle,
  variant: number,
  seed: number,
): void {
  const { palette, wallTop, wallH } = layout;
  const isLeft = facing === Direction.LEFT;
  const dcx = isLeft ? left + 14 : left + fpW - 14;
  const doorW = style === BuildingStyle.INN ? 20 : 18;
  const doorH = Math.min(style === BuildingStyle.INN ? 38 : 34, Math.max(16, wallH - 12));
  const baseY = bottom - 4;
  const topY = baseY - doorH;

  // Small porch wall bump so the side door reads clearly
  const px = isLeft ? left - 1 : left + fpW - 13;
  fill(ctx, palette.wallDark, px, topY - 6, 14, doorH + 8);
  fill(ctx, palette.wall, px + 2, topY - 4, 10, doorH + 4);

  // Mini sloping porch roof with snow
  const roofX = isLeft ? left - 3 : left + fpW - 35;
  fill(ctx, palette.roofDark, roofX, topY - 14, 38, 8);
  fill(ctx, palette.roof, roofX + 2, topY - 12, 34, 5);
  fill(ctx, '#f8fbff', roofX, topY - 16, 38, 4);
  fill(ctx, '#c9dcef', roofX + 1, topY - 12, 36, 2);

  drawDoor(ctx, dcx, baseY, doorW, doorH, style, palette, variant, seed);
  fill(ctx, '#9a8574', dcx - doorW / 2 - 4, baseY, doorW + 8, 4);
  fill(ctx, '#e8f1fa', dcx - doorW / 2 - 2, baseY - 1, doorW + 4, 2);

  // Lantern beside the entrance
  const lx = clamp(isLeft ? left + 34 : left + fpW - 34, left + 10, left + fpW - 10);
  drawLantern(ctx, lx, topY + 6, palette);

  // Hanging sign near the porch
  const signX = clamp(isLeft ? left + 40 : left + fpW - 72, left + 6, left + fpW - 36);
  drawSign(ctx, signX, Math.max(wallTop + 9, topY + 2), style, palette, variant);
  void variant;
}

function drawWindow(
  ctx: CanvasRenderingContext2D,
  x: number,
  y: number,
  w: number,
  h: number,
  _style: BuildingStyle,
  palette: BuildingPalette,
  variant: number,
  seed: number,
  index: number,
  opts: { shutters: boolean; box: boolean; wreath: boolean; display: boolean },
): void {
  const rx = Math.round(x);
  const ry = Math.round(y);
  const rw = Math.max(8, Math.round(w));
  const rh = Math.max(8, Math.round(h));

  // Shutters (drawn behind frame)
  if (opts.shutters && rw >= 14) {
    const sw = Math.max(4, Math.min(7, Math.round(rw * 0.3)));
    fill(ctx, '#2a1c14', rx - sw - 2, ry - 1, sw + 1, rh + 2);
    fill(ctx, palette.shutter, rx - sw - 1, ry, sw, rh);
    fill(ctx, '#2a1c14', rx + rw + 2, ry - 1, sw + 1, rh + 2);
    fill(ctx, palette.shutter, rx + rw + 2, ry, sw, rh);
    for (let sy = ry + 4; sy < ry + rh - 2; sy += 5) {
      fill(ctx, 'rgba(15, 18, 24, 0.35)', rx - sw - 1, sy, sw, 1);
      fill(ctx, 'rgba(15, 18, 24, 0.35)', rx + rw + 2, sy, sw, 1);
    }
    fill(ctx, '#ffffff', rx - sw - 1, ry - 2, sw, 2);
    fill(ctx, '#ffffff', rx + rw + 2, ry - 2, sw, 2);
  }

  // Frame
  fill(ctx, palette.timber, rx - 2, ry - 2, rw + 4, rh + 4);
  fill(ctx, palette.timberLight, rx - 2, ry - 2, rw + 4, 1);

  // Warm glass with subtle amber gradient
  const grad = ctx.createLinearGradient(rx, ry, rx, ry + rh);
  grad.addColorStop(0, '#fde68a');
  grad.addColorStop(0.55, '#fbbf24');
  grad.addColorStop(1, '#f59e0b');
  ctx.fillStyle = grad;
  ctx.fillRect(rx, ry, rw, rh);

  // Candle glow / bright center
  fill(ctx, '#fff7d6', rx + Math.max(1, Math.round(rw * 0.18)), ry + Math.max(1, Math.round(rh * 0.2)), Math.max(2, Math.round(rw * 0.3)), Math.max(2, Math.round(rh * 0.28)));
  if (opts.display) {
    // Big shop display window: shelves and tiny goods
    const shelfY = ry + Math.round(rh * 0.62);
    fill(ctx, 'rgba(90, 54, 26, 0.55)', rx + 1, shelfY, rw - 2, 2);
    const goods = ['#ef4444', '#3b82f6', '#22c55e', '#eab308', '#a855f7', '#ec4899'];
    const count = Math.max(2, Math.floor((rw - 6) / 7));
    for (let i = 0; i < count; i += 1) {
      const gx = rx + 3 + i * ((rw - 6) / count);
      const gh = 4 + ((i + index) % 3) * 2;
      fill(ctx, goods[(i + variant + index) % goods.length], gx, shelfY - gh, Math.max(3, Math.floor((rw - 10) / count)), gh);
      fill(ctx, '#fffbeb', gx, shelfY - gh, Math.max(2, Math.floor((rw - 10) / count) - 1), 1);
    }
    // Tiny fairy light swag across top of display
    for (let i = 0; i < count; i += 1) {
      const lx = rx + 4 + i * ((rw - 8) / Math.max(1, count - 1));
      fill(ctx, FAIRY_COLORS[(i + seed) % FAIRY_COLORS.length], lx - 1, ry + 2, 2, 2);
    }
  } else {
    // Mullions
    const mx = rx + Math.round(rw / 2);
    fill(ctx, palette.timber, mx - 1, ry, 2, rh);
    fill(ctx, palette.timber, rx, ry + Math.round(rh / 2) - 1, rw, 2);
    // Pane highlights
    fill(ctx, 'rgba(255,255,255,0.45)', rx + 2, ry + 2, Math.max(2, Math.round(rw * 0.18)), 1);
    fill(ctx, 'rgba(255,255,255,0.35)', mx + 2, ry + 2, Math.max(2, Math.round(rw * 0.16)), 1);
  }

  // Frost in corners
  fill(ctx, '#e0f2fe', rx, ry + rh - 3, 3, 3);
  fill(ctx, '#e0f2fe', rx + rw - 3, ry, 3, 2);

  // Snowy sill
  fill(ctx, '#ffffff', rx - 3, ry + rh + 1, rw + 6, 3);
  fill(ctx, '#c9dcef', rx - 2, ry + rh + 4, rw + 4, 1);

  // Window wreath
  if (opts.wreath && rw >= 18 && rh >= 18) {
    const wx = rx + rw / 2;
    const wy = ry + rh * 0.48;
    const wr = Math.min(rw, rh) * 0.24;
    ctx.strokeStyle = palette.wreath;
    ctx.lineWidth = 3;
    ctx.beginPath();
    ctx.arc(wx, wy, wr, 0, TAU);
    ctx.stroke();
    ctx.fillStyle = '#dc2626';
    ctx.beginPath();
    ctx.arc(wx - wr * 0.6, wy - wr * 0.4, 1.3, 0, TAU);
    ctx.arc(wx + wr * 0.5, wy + wr * 0.5, 1.3, 0, TAU);
    ctx.fill();
    fill(ctx, palette.bow, wx - 2, wy + wr - 1, 4, 3);
  }

  // Flower box / pine window box
  if (opts.box && rw >= 16) {
    const by = ry + rh + 2;
    fill(ctx, '#4a2f1f', rx - 4, by, rw + 8, 4);
    fill(ctx, '#7c5236', rx - 3, by + 1, rw + 6, 2);
    for (let bx = rx - 2; bx < rx + rw + 2; bx += 5) {
      const shade = hash2D(seed + 73, bx, index) > 0.5 ? '#166534' : '#1f7a45';
      ctx.fillStyle = shade;
      ctx.beginPath();
      ctx.moveTo(bx, by);
      ctx.lineTo(bx + 3, by - 5);
      ctx.lineTo(bx + 6, by);
      ctx.closePath();
      ctx.fill();
      if (hash2D(seed + 79, bx, index) > 0.55) {
        fill(ctx, '#dc2626', bx + 2, by - 5, 2, 2);
      }
    }
    fill(ctx, '#ffffff', rx - 4, by - 2, rw + 8, 2);
  }
}

function drawDoor(
  ctx: CanvasRenderingContext2D,
  cx: number,
  baseY: number,
  w: number,
  h: number,
  style: BuildingStyle,
  palette: BuildingPalette,
  variant: number,
  seed: number,
): void {
  const x = Math.round(cx - w / 2);
  const y = Math.round(baseY - h);
  const arched = style === BuildingStyle.HOUSE || style === BuildingStyle.INN;
  const frame = 3;

  const doorPath = (inset: number): void => {
    const px = x - inset;
    const py = y - inset;
    const pw = w + inset * 2;
    ctx.beginPath();
    ctx.moveTo(px, baseY);
    ctx.lineTo(px, py + pw / 2);
    if (arched) {
      ctx.arc(px + pw / 2, py + pw / 2, pw / 2, Math.PI, 0);
    } else {
      ctx.lineTo(px, py + 2);
      ctx.quadraticCurveTo(px, py, px + 2, py);
      ctx.lineTo(px + pw - 2, py);
      ctx.quadraticCurveTo(px + pw, py, px + pw, py + 2);
    }
    ctx.lineTo(px + pw, baseY);
    ctx.closePath();
  };

  // Door frame
  doorPath(frame);
  ctx.fillStyle = palette.timber;
  ctx.fill();
  // Door panel
  doorPath(0);
  ctx.fillStyle = palette.door;
  ctx.fill();

  // Planks
  const plankStep = Math.max(4, Math.round(w / 4));
  for (let px = x + plankStep; px < x + w - 2; px += plankStep) {
    const isArchTop = arched && px > x && px < x + w;
    if (isArchTop) {
      // Keep plank lines clipped visually inside the door body
      const topLimit = arched ? y + (w / 2 - Math.sqrt(Math.max(0, (w / 2) ** 2 - (px - cx) ** 2))) : y;
      fill(ctx, 'rgba(20, 12, 8, 0.35)', px, topLimit + 2, 1, baseY - topLimit - 4);
    } else {
      fill(ctx, 'rgba(20, 12, 8, 0.35)', px, y + 4, 1, h - 6);
    }
  }

  // Door highlight panel / small window
  const innerW = Math.max(4, w - 8);
  const winH = Math.max(4, Math.min(8, Math.round(h * 0.2)));
  fill(ctx, 'rgba(255, 244, 214, 0.18)', x + 3, y + 4, 2, h - 10);
  const glassY = arched ? y + Math.round(w * 0.28) : y + 5;
  const grad = ctx.createLinearGradient(x, glassY, x, glassY + winH);
  grad.addColorStop(0, '#fef3c7');
  grad.addColorStop(1, '#fbbf24');
  ctx.fillStyle = grad;
  ctx.fillRect(x + 4, glassY, innerW, winH);
  fill(ctx, palette.timber, x + Math.round(w / 2) - 1, glassY, 2, winH);
  fill(ctx, palette.timber, x + 4, glassY + Math.round(winH / 2) - 1, innerW, 1);
  // Transom glow
  fill(ctx, '#fde68a', x + 4, y - 1, innerW, 2);

  // Handle
  fill(ctx, '#fbbf24', x + w - 5, y + Math.round(h * 0.52), 2, 4);
  fill(ctx, '#fef08a', x + w - 5, y + Math.round(h * 0.52), 1, 2);

  // Wreath with red bow for houses and inns (and some shops)
  if (arched || variant % 2 === 0) {
    const wx = cx;
    const wy = y + (arched ? h * 0.42 : h * 0.35);
    const wr = Math.min(6.5, Math.max(4, w * 0.26));
    ctx.strokeStyle = palette.wreath;
    ctx.lineWidth = 3;
    ctx.beginPath();
    ctx.arc(wx, wy, wr, 0, TAU);
    ctx.stroke();
    ctx.strokeStyle = '#2e8b57';
    ctx.lineWidth = 1;
    ctx.beginPath();
    ctx.arc(wx, wy, wr - 1.5, 0, TAU);
    ctx.stroke();
    fill(ctx, '#dc2626', wx - wr * 0.7, wy - wr * 0.5, 2, 2);
    fill(ctx, '#dc2626', wx + wr * 0.4, wy + wr * 0.4, 2, 2);
    // Bow
    fill(ctx, palette.bow, wx - 3, wy - wr - 1, 3, 3);
    fill(ctx, palette.bow, wx + 1, wy - wr - 1, 3, 3);
    fill(ctx, '#fca5a5', wx - 1, wy - wr, 2, 2);
  }
  void seed;
}

function drawLantern(
  ctx: CanvasRenderingContext2D,
  cx: number,
  topY: number,
  palette: BuildingPalette,
): void {
  const x = Math.round(cx - 5);
  const y = Math.round(topY);
  // Warm halo
  const halo = ctx.createRadialGradient(cx, y + 9, 1, cx, y + 9, 16);
  halo.addColorStop(0, 'rgba(255, 214, 138, 0.5)');
  halo.addColorStop(1, 'rgba(255, 214, 138, 0)');
  ctx.fillStyle = halo;
  ctx.beginPath();
  ctx.arc(cx, y + 9, 16, 0, TAU);
  ctx.fill();
  // Bracket
  fill(ctx, palette.timber, x + 4, y - 3, 2, 5);
  fill(ctx, palette.timber, x + 4, y - 3, 8, 2);
  // Lantern
  fill(ctx, '#1f2937', x, y + 2, 10, 14);
  fill(ctx, '#fbbf24', x + 2, y + 4, 6, 10);
  fill(ctx, '#fff7d6', x + 3, y + 5, 3, 7);
  fill(ctx, '#1f2937', x + 4, y + 3, 2, 12);
  fill(ctx, '#1f2937', x + 1, y + 1, 8, 2);
  fill(ctx, '#f8fafc', x, y, 10, 2);
}

function drawSign(
  ctx: CanvasRenderingContext2D,
  x: number,
  y: number,
  style: BuildingStyle,
  palette: BuildingPalette,
  variant: number,
): void {
  const sx = Math.round(x);
  const sy = Math.round(y);
  // Bracket
  fill(ctx, '#2f2018', sx + 4, sy - 4, 3, 5);
  fill(ctx, '#2f2018', sx + 3, sy - 4, 9, 2);
  // Board
  fill(ctx, '#2a1c14', sx - 1, sy, 34, 24);
  fill(ctx, palette.accent, sx, sy + 1, 32, 22);
  fill(ctx, '#f8fafc', sx - 1, sy - 1, 34, 3);
  fill(ctx, 'rgba(255,255,255,0.25)', sx + 1, sy + 3, 30, 2);

  if (style === BuildingStyle.INN) {
    // Golden mug icon
    fill(ctx, '#78350f', sx + 11, sy + 8, 11, 10);
    fill(ctx, '#fbbf24', sx + 12, sy + 9, 9, 8);
    fill(ctx, '#fffbeb', sx + 11, sy + 6, 12, 4);
    fill(ctx, '#ffffff', sx + 13, sy + 5, 6, 3);
    fill(ctx, '#fbbf24', sx + 22, sy + 11, 4, 5);
    fill(ctx, '#b45309', sx + 15, sy + 17, 3, 2);
  } else if (style === BuildingStyle.SHOP) {
    // Gift / festive shop icon
    fill(ctx, '#f472b6', sx + 7, sy + 10, 8, 8);
    fill(ctx, '#60a5fa', sx + 18, sy + 9, 8, 9);
    fill(ctx, '#fef08a', sx + 10, sy + 6, 2, 14);
    fill(ctx, '#fef08a', sx + 2, sy + 13, 28, 2);
    fill(ctx, '#22c55e', sx + 21, sy + 5, 2, 4);
  } else {
    // Snowflake / star icon
    fill(ctx, '#e0f2fe', sx + 15, sy + 5, 3, 14);
    fill(ctx, '#e0f2fe', sx + 10, sy + 10, 13, 3);
    fill(ctx, '#ffffff', sx + 14, sy + 9, 5, 5);
    fill(ctx, '#fbbf24', sx + 15, sy + 10, 3, 3);
  }
  if (style === BuildingStyle.INN && variant % 2 === 0) {
    fill(ctx, '#fbbf24', sx - 1, sy + 23, 34, 2);
  }
}

function drawBaseSnow(
  ctx: CanvasRenderingContext2D,
  left: number,
  fpW: number,
  bottom: number,
  facing: Direction,
  doorX: number,
  layout: BuildingLayout,
  variant: number,
): void {
  void layout;
  // Snow drifts along base
  ctx.fillStyle = '#ffffff';
  ctx.beginPath();
  ctx.ellipse(left + 8, bottom - 2, 18, 6, 0, 0, TAU);
  ctx.ellipse(left + fpW - 8, bottom - 2, 20, 6, 0, 0, TAU);
  ctx.fill();
  ctx.fillStyle = '#dbe9f7';
  ctx.beginPath();
  ctx.ellipse(left + 8, bottom + 1, 18, 3, 0, 0, TAU);
  ctx.ellipse(left + fpW - 8, bottom + 1, 20, 3, 0, 0, TAU);
  ctx.fill();
  ctx.fillStyle = '#ffffff';
  const mid = left + fpW / 2;
  ctx.beginPath();
  ctx.ellipse(mid, bottom, Math.min(26, fpW * 0.14), 4, 0, 0, TAU);
  ctx.fill();

  // Icicle / snow clump at door sides for downward facing
  if (facing === Direction.DOWN) {
    const dcx = left + doorX;
    ctx.fillStyle = '#ffffff';
    ctx.beginPath();
    ctx.ellipse(dcx - 16, bottom - 2, 8, 3.5, 0, 0, TAU);
    ctx.ellipse(dcx + 16, bottom - 2, 8, 3.5, 0, 0, TAU);
    ctx.fill();
  }
  void variant;
}

function drawProps(
  ctx: CanvasRenderingContext2D,
  left: number,
  fpW: number,
  bottom: number,
  facing: Direction,
  doorX: number,
  layout: BuildingLayout,
  variant: number,
  seed: number,
): void {
  const { palette, wallTop, wallH } = layout;
  const doorCx = facing === Direction.DOWN
    ? clamp(left + doorX, left + 20, left + fpW - 20)
    : facing === Direction.LEFT
      ? left + 14
      : facing === Direction.RIGHT
        ? left + fpW - 14
        : -9999;

  const freeSlot = (x: number, half: number): boolean => {
    if (x - half < left + 2 || x + half > left + fpW - 2) return false;
    if (Math.abs(x - doorCx) < half + 18) return false;
    return true;
  };

  const leftX = left + 20;
  const rightX = left + fpW - 20;
  const pickLeft = hash2D(seed + 91, variant, 1) > 0.4;
  const primaryX = pickLeft ? leftX : rightX;
  const secondaryX = pickLeft ? rightX : leftX;

  if (freeSlot(primaryX, 10)) {
    if (variant % 3 === 0) {
      drawBarrel(ctx, primaryX, bottom - 2, 18, palette);
    } else if (variant % 3 === 1) {
      drawCrate(ctx, primaryX, bottom - 2, 16, palette);
    } else {
      drawCandyCane(ctx, primaryX, bottom - 2, 28);
    }
  }
  if (freeSlot(secondaryX, 12)) {
    if (variant % 2 === 0) {
      drawBench(ctx, secondaryX, bottom - 2, 26);
    } else if (variant % 3 === 0) {
      drawCandyCane(ctx, secondaryX, bottom - 2, 24);
    }
  }
  // Warm window-level detail: small hanging star near one side for some variants
  if (variant % 4 === 2 && fpW > 140) {
    drawStar(ctx, left + 14, wallTop + Math.min(26, wallH * 0.3), 4, '#fbbf24', '#fffbeb');
    drawStar(ctx, left + fpW - 14, wallTop + Math.min(26, wallH * 0.3), 4, '#fbbf24', '#fffbeb');
  }
  void facing;
}

function drawBarrel(ctx: CanvasRenderingContext2D, cx: number, baseY: number, h: number, palette: BuildingPalette): void {
  const w = Math.round(h * 0.72);
  const x = Math.round(cx - w / 2);
  const y = Math.round(baseY - h);
  fill(ctx, '#2b1b12', x - 1, y, w + 2, h);
  fill(ctx, '#7c5236', x, y + 1, w, h - 2);
  fill(ctx, '#96694a', x + 2, y + 1, Math.max(2, Math.round(w * 0.28)), h - 2);
  fill(ctx, '#4b5563', x, y + Math.max(2, Math.round(h * 0.2)), w, 2);
  fill(ctx, '#4b5563', x, y + h - Math.round(h * 0.26), w, 2);
  fill(ctx, '#f8fafc', x, y - 2, w, 3);
  fill(ctx, '#dbe9f7', x + 1, y + 1, w - 2, 1);
  void palette;
}

function drawCrate(ctx: CanvasRenderingContext2D, cx: number, baseY: number, size: number, palette: BuildingPalette): void {
  const x = Math.round(cx - size / 2);
  const y = Math.round(baseY - size);
  fill(ctx, '#3f2d20', x - 1, y - 1, size + 2, size + 2);
  fill(ctx, '#8b5e3c', x, y, size, size);
  fill(ctx, '#a97859', x + 1, y + 1, size - 2, 2);
  fill(ctx, '#5c3b26', x, y + Math.round(size * 0.35), size, 1);
  fill(ctx, '#5c3b26', x, y + Math.round(size * 0.68), size, 1);
  fill(ctx, '#f8fafc', x, y - 1, size, 2);
  fill(ctx, palette.bow, x + Math.round(size * 0.4), y + 2, Math.max(2, Math.round(size * 0.2)), 2);
}

function drawCandyCane(ctx: CanvasRenderingContext2D, cx: number, baseY: number, h: number): void {
  const x = Math.round(cx);
  const topY = Math.round(baseY - h);
  for (let i = 0; i < Math.floor(h / 4); i += 1) {
    const y = baseY - 4 - i * 4;
    fill(ctx, i % 2 === 0 ? '#dc2626' : '#ffffff', x - 1, y, 3, 4);
  }
  // Hook
  fill(ctx, '#dc2626', x - 1, topY, 3, 4);
  fill(ctx, '#ffffff', x + 2, topY - 2, 3, 3);
  fill(ctx, '#dc2626', x + 4, topY, 3, 3);
  fill(ctx, '#ffffff', x + 5, topY + 3, 3, 3);
  // Bow
  fill(ctx, '#b91c1c', x - 3, baseY - 13, 2, 3);
  fill(ctx, '#b91c1c', x + 2, baseY - 13, 2, 3);
  fill(ctx, '#fca5a5', x - 1, baseY - 13, 2, 2);
  // Snow mound
  ctx.fillStyle = '#ffffff';
  ctx.beginPath();
  ctx.ellipse(cx, baseY, 6, 2.5, 0, 0, TAU);
  ctx.fill();
}

function drawBench(ctx: CanvasRenderingContext2D, cx: number, baseY: number, w: number): void {
  const x = Math.round(cx - w / 2);
  const y = Math.round(baseY - 16);
  fill(ctx, '#3f2d20', x + 2, y + 6, 3, 10);
  fill(ctx, '#3f2d20', x + w - 5, y + 6, 3, 10);
  fill(ctx, '#3f2d20', x, y, w, 9);
  fill(ctx, '#7c5236', x + 1, y + 1, w - 2, 7);
  fill(ctx, '#f8fafc', x, y - 1, w, 3);
  fill(ctx, '#4a3428', x - 1, y + 10, w + 2, 4);
  fill(ctx, '#8b5e3c', x, y + 11, w, 2);
  fill(ctx, '#e2e0d8', x + 1, y + 10, w - 2, 1);
}

function drawStar(
  ctx: CanvasRenderingContext2D,
  cx: number,
  cy: number,
  r: number,
  color: string,
  highlight: string,
): void {
  ctx.fillStyle = color;
  ctx.beginPath();
  for (let i = 0; i < 10; i += 1) {
    const angle = -Math.PI / 2 + (i * Math.PI) / 5;
    const radius = i % 2 === 0 ? r : r * 0.45;
    const px = cx + Math.cos(angle) * radius;
    const py = cy + Math.sin(angle) * radius;
    if (i === 0) ctx.moveTo(px, py);
    else ctx.lineTo(px, py);
  }
  ctx.closePath();
  ctx.fill();
  ctx.fillStyle = highlight;
  ctx.beginPath();
  ctx.arc(cx, cy, Math.max(1, r * 0.3), 0, TAU);
  ctx.fill();
}

function fill(ctx: CanvasRenderingContext2D, color: string, x: number, y: number, w: number, h: number): void {
  ctx.fillStyle = color;
  ctx.fillRect(Math.round(x), Math.round(y), Math.round(w), Math.round(h));
}
