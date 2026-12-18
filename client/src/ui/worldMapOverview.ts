import {
  CHUNK_SIZE_TILES,
  ROAD_END_TILE_EXCLUSIVE,
  ROAD_START_TILE,
  TILE_SIZE_PX,
} from '../config';
import { hash2D, type Vec2Like } from '../game/math';

export const WORLD_MAP_CANVAS_SIZE = 512;
export const WORLD_MAP_ZOOM = 3;

const DEFAULT_TILE_MIN = -512;
const DEFAULT_TILE_SIZE = 1152;
const DEFAULT_CELL_TILES = 8;
const ROAD_CHUNK_MIN = -4;
const ROAD_CHUNK_MAX = 4;

// Bright stylized winter pixel palette.
const LAND_BASE = '#9ed9c9';
const LAND_LIGHT = '#c9f3e4';
const LAND_SOFT_LIGHT = '#b8ecdb';
const LAND_SHADOW = '#82c4b6';
const LAND_DEEP_SHADOW = '#72b5aa';
const LAND_SPARKLE = '#e9fff7';

const ROAD_OUTLINE = '#18473f';
const ROAD_FILL = '#d8ebd2';

interface TreePalette {
  readonly dark: string;
  readonly body: string;
  readonly light: string;
}

const TREE_PALETTES: readonly TreePalette[] = [
  { dark: '#0f4637', body: '#1f9a5c', light: '#2bb36b' },
  { dark: '#155a43', body: '#178353', light: '#27a767' },
  { dark: '#0d4034', body: '#22a368', light: '#3cc47e' },
  { dark: '#175240', body: '#1c8f63', light: '#30ad77' },
];
const TREE_SNOW = '#eafff5';

const RUIN_OUTLINE = '#383246';
const RUIN_BASE = '#8f87a3';
const RUIN_LIGHT = '#aaa2bb';
const RUIN_HIGHLIGHT = '#c9c2d8';
const RUIN_CRACK = '#5f5a68';

interface RoofTone {
  readonly roof: string;
  readonly shade: string;
}

const HOUSE_ROOFS: readonly RoofTone[] = [
  { roof: '#e2584a', shade: '#b63f3c' },
  { roof: '#e8763b', shade: '#bb552a' },
  { roof: '#d94a5a', shade: '#aa3347' },
  { roof: '#2fa7a0', shade: '#1f807c' },
  { roof: '#e0a23a', shade: '#b37c25' },
];
const INN_ROOFS: readonly RoofTone[] = [
  { roof: '#8f2f55', shade: '#6b2141' },
  { roof: '#7a3a8f', shade: '#5b2a6f' },
  { roof: '#a13a62', shade: '#7b2a4a' },
];
const SHOP_ROOFS: readonly RoofTone[] = [
  { roof: '#2f7fc4', shade: '#215fa0' },
  { roof: '#2f9fb0', shade: '#207b8c' },
  { roof: '#3a6fd0', shade: '#2a52a6' },
  { roof: '#3aa7a0', shade: '#287f7c' },
];

const BUILDING_OUTLINE = '#243447';
const BUILDING_WALL = '#f3e7c9';
const BUILDING_WALL_SHADE = '#dec9a6';
const BUILDING_SNOW = '#f6fffb';
const BUILDING_DOOR = '#4c3b33';
const BUILDING_WINDOW = '#3f4f62';
const BUILDING_SHADOW = 'rgba(20, 62, 55, 0.32)';
const PLAYER_MARKER_SHADOW = 'rgba(15, 38, 45, 0.35)';
const PLAYER_MARKER_OUTLINE = '#162636';
const PLAYER_MARKER_GOLD = '#ffc62e';
const PLAYER_MARKER_SHINE = '#fff3ad';

export type WorldMapBuilding = [x: number, y: number, w: number, h: number, style: number];
export type WorldMapCell = [x: number, y: number];

export interface WorldMapCamera {
  /** Center of the zoomed viewport in unscaled base-map coordinates (0..512). */
  x: number;
  y: number;
}

export interface WorldMapOverview {
  version: number;
  cellTiles: number;
  tileMin: number;
  tileSize: number;
  buildings: WorldMapBuilding[];
  trees: WorldMapCell[];
  ruins: WorldMapCell[];
}

let overviewRequest: Promise<WorldMapOverview | null> | null = null;
let fallbackCanvas: HTMLCanvasElement | null = null;
let overviewCanvas: HTMLCanvasElement | null = null;
let overviewCanvasSource: WorldMapOverview | null = null;

export function loadWorldMapOverview(): Promise<WorldMapOverview | null> {
  if (!overviewRequest) {
    overviewRequest = fetch('/api/world/map', { credentials: 'same-origin' })
      .then((response) => {
        if (!response.ok) throw new Error(`World map request failed: ${response.status}`);
        return response.json() as Promise<unknown>;
      })
      .then((payload) => parseWorldMapOverview(payload))
      .catch(() => null)
      .then((overview) => {
        if (!overview) overviewRequest = null;
        return overview;
      });
  }
  return overviewRequest;
}

export function createWorldMapCamera(
  overview: WorldMapOverview | null,
  position: Vec2Like | null,
): WorldMapCamera {
  if (!position || !Number.isFinite(position.x) || !Number.isFinite(position.y)) {
    return clampWorldMapCamera(WORLD_MAP_CANVAS_SIZE / 2, WORLD_MAP_CANVAS_SIZE / 2);
  }

  const tileMin = overview?.tileMin ?? DEFAULT_TILE_MIN;
  const tileSize = overview?.tileSize ?? DEFAULT_TILE_SIZE;
  const playerTileX = position.x / TILE_SIZE_PX;
  const playerTileY = position.y / TILE_SIZE_PX;
  return clampWorldMapCamera(
    tileToCanvas(playerTileX, tileMin, tileSize),
    tileToCanvas(playerTileY, tileMin, tileSize),
  );
}

export function panWorldMapCamera(
  camera: WorldMapCamera,
  deltaX: number,
  deltaY: number,
): WorldMapCamera {
  const safeDeltaX = Number.isFinite(deltaX) ? deltaX : 0;
  const safeDeltaY = Number.isFinite(deltaY) ? deltaY : 0;
  const centerX = Number.isFinite(camera.x) ? camera.x : WORLD_MAP_CANVAS_SIZE / 2;
  const centerY = Number.isFinite(camera.y) ? camera.y : WORLD_MAP_CANVAS_SIZE / 2;
  // Content follows the pointer: dragging right moves the camera left in base coords.
  return clampWorldMapCamera(
    centerX - safeDeltaX / WORLD_MAP_ZOOM,
    centerY - safeDeltaY / WORLD_MAP_ZOOM,
  );
}

function clampWorldMapCamera(x: number, y: number): WorldMapCamera {
  const halfView = WORLD_MAP_CANVAS_SIZE / WORLD_MAP_ZOOM / 2;
  const min = halfView;
  const max = WORLD_MAP_CANVAS_SIZE - halfView;
  const fallback = WORLD_MAP_CANVAS_SIZE / 2;
  return {
    x: Number.isFinite(x) ? Math.min(max, Math.max(min, x)) : fallback,
    y: Number.isFinite(y) ? Math.min(max, Math.max(min, y)) : fallback,
  };
}

export function drawWorldMapFrame(
  canvas: HTMLCanvasElement,
  overview: WorldMapOverview | null,
  position: Vec2Like | null,
  camera: WorldMapCamera,
): void {
  const ctx = canvas.getContext('2d');
  if (!ctx) return;

  const base = getBaseCanvas(overview);
  const safeCamera = clampWorldMapCamera(camera.x, camera.y);
  const sourceSize = WORLD_MAP_CANVAS_SIZE / WORLD_MAP_ZOOM;
  const sourceX = safeCamera.x - sourceSize / 2;
  const sourceY = safeCamera.y - sourceSize / 2;

  ctx.imageSmoothingEnabled = false;
  ctx.clearRect(0, 0, canvas.width, canvas.height);
  ctx.drawImage(
    base,
    sourceX,
    sourceY,
    sourceSize,
    sourceSize,
    0,
    0,
    canvas.width,
    canvas.height,
  );

  if (!position || !Number.isFinite(position.x) || !Number.isFinite(position.y)) return;

  const tileMin = overview?.tileMin ?? DEFAULT_TILE_MIN;
  const tileSize = overview?.tileSize ?? DEFAULT_TILE_SIZE;
  const baseX = tileToCanvas(position.x / TILE_SIZE_PX, tileMin, tileSize);
  const baseY = tileToCanvas(position.y / TILE_SIZE_PX, tileMin, tileSize);
  if (!Number.isFinite(baseX) || !Number.isFinite(baseY)) return;
  const viewportX = Math.round((baseX - sourceX) * WORLD_MAP_ZOOM);
  const viewportY = Math.round((baseY - sourceY) * WORLD_MAP_ZOOM);
  drawPlayerMarker(ctx, viewportX, viewportY);
}

function parseWorldMapOverview(raw: unknown): WorldMapOverview | null {
  if (!raw || typeof raw !== 'object') return null;
  const record = raw as Record<string, unknown>;
  const version = finiteNumber(record.version) ?? 1;
  const cellTiles = finiteNumber(record.cellTiles);
  const tileMin = finiteNumber(record.tileMin);
  const tileSize = finiteNumber(record.tileSize);
  if (cellTiles === null || cellTiles <= 0) return null;
  if (tileMin === null || tileSize === null || tileSize <= 0) return null;
  if (!Array.isArray(record.buildings) || !Array.isArray(record.trees) || !Array.isArray(record.ruins)) {
    return null;
  }

  const buildings: WorldMapBuilding[] = [];
  for (const entry of record.buildings) {
    if (!Array.isArray(entry) || entry.length < 5) continue;
    const x = finiteNumber(entry[0]);
    const y = finiteNumber(entry[1]);
    const w = finiteNumber(entry[2]);
    const h = finiteNumber(entry[3]);
    const style = finiteNumber(entry[4]);
    if (x === null || y === null || w === null || h === null || style === null) continue;
    if (w <= 0 || h <= 0) continue;
    buildings.push([x, y, w, h, style]);
  }

  return {
    version,
    cellTiles,
    tileMin,
    tileSize,
    buildings,
    trees: parseCells(record.trees),
    ruins: parseCells(record.ruins),
  };
}

function parseCells(entries: unknown[]): WorldMapCell[] {
  const cells: WorldMapCell[] = [];
  for (const entry of entries) {
    if (!Array.isArray(entry) || entry.length < 2) continue;
    const x = finiteNumber(entry[0]);
    const y = finiteNumber(entry[1]);
    if (x === null || y === null) continue;
    cells.push([x, y]);
  }
  return cells;
}

function finiteNumber(value: unknown): number | null {
  return typeof value === 'number' && Number.isFinite(value) ? value : null;
}

function fallbackOverview(): WorldMapOverview {
  return {
    version: 1,
    cellTiles: DEFAULT_CELL_TILES,
    tileMin: DEFAULT_TILE_MIN,
    tileSize: DEFAULT_TILE_SIZE,
    buildings: [],
    trees: [],
    ruins: [],
  };
}

function getBaseCanvas(overview: WorldMapOverview | null): HTMLCanvasElement {
  if (!overview) {
    if (!fallbackCanvas) fallbackCanvas = renderOverviewCanvas(fallbackOverview());
    return fallbackCanvas;
  }
  if (!overviewCanvas || overviewCanvasSource !== overview) {
    overviewCanvas = renderOverviewCanvas(overview);
    overviewCanvasSource = overview;
  }
  return overviewCanvas;
}

function renderOverviewCanvas(overview: WorldMapOverview): HTMLCanvasElement {
  const canvas = document.createElement('canvas');
  canvas.width = WORLD_MAP_CANVAS_SIZE;
  canvas.height = WORLD_MAP_CANVAS_SIZE;
  const ctx = canvas.getContext('2d');
  if (!ctx) return canvas;

  ctx.imageSmoothingEnabled = false;
  drawSnowBackground(ctx);
  drawRoads(ctx, overview.tileMin, overview.tileSize);
  drawTrees(ctx, overview);
  drawRuins(ctx, overview);
  drawBuildings(ctx, overview);
  return canvas;
}

function tileToCanvas(tile: number, tileMin: number, tileSize: number): number {
  return ((tile - tileMin) / tileSize) * WORLD_MAP_CANVAS_SIZE;
}

function drawSnowBackground(ctx: CanvasRenderingContext2D): void {
  ctx.fillStyle = LAND_BASE;
  ctx.fillRect(0, 0, WORLD_MAP_CANVAS_SIZE, WORLD_MAP_CANVAS_SIZE);

  // Hand-pixelled terrain blobs: stepped clusters with no chunk alignment.
  // Kept sparse because the base map is magnified by WORLD_MAP_ZOOM.
  for (let i = 0; i < 180; i += 1) {
    const x = Math.floor(hash2D(11, i, 1) * WORLD_MAP_CANVAS_SIZE);
    const y = Math.floor(hash2D(11, i, 2) * WORLD_MAP_CANVAS_SIZE);
    const w = 3 + Math.floor(hash2D(11, i, 3) * 7);
    const h = 2 + Math.floor(hash2D(11, i, 4) * 4);
    const tone = hash2D(11, i, 5);
    ctx.fillStyle = tone < 0.34
      ? LAND_LIGHT
      : tone < 0.56
        ? LAND_SOFT_LIGHT
        : tone < 0.86
          ? LAND_SHADOW
          : LAND_DEEP_SHADOW;
    ctx.fillRect(x, y, w, h);
    // Stepped cap/corner so patches read as blobs rather than rectangles.
    if (h >= 3 && w >= 4) {
      ctx.fillRect(x + 1, y - 1, w - 2, 1);
      if (hash2D(13, i, 1) < 0.5) ctx.fillRect(x + 2, y + h, Math.max(2, w - 4), 1);
    }
  }

  // Short 2px pixel strokes for extra hand-pixelled grain.
  for (let i = 0; i < 90; i += 1) {
    const x = Math.floor(hash2D(17, i, 1) * WORLD_MAP_CANVAS_SIZE);
    const y = Math.floor(hash2D(17, i, 2) * WORLD_MAP_CANVAS_SIZE);
    ctx.fillStyle = hash2D(17, i, 3) < 0.62 ? LAND_LIGHT : LAND_SHADOW;
    if (hash2D(17, i, 4) < 0.5) {
      ctx.fillRect(x, y, 2, 1);
    } else {
      ctx.fillRect(x, y, 1, 2);
    }
  }

  // Sparse single-pixel snow speckles and glints; dense speckle reads as
  // visual noise when magnified, so keep this low.
  for (let i = 0; i < 260; i += 1) {
    const x = Math.floor(hash2D(23, i, 1) * WORLD_MAP_CANVAS_SIZE);
    const y = Math.floor(hash2D(23, i, 2) * WORLD_MAP_CANVAS_SIZE);
    const tone = hash2D(23, i, 3);
    ctx.fillStyle = tone < 0.42
      ? LAND_LIGHT
      : tone < 0.72
        ? LAND_SHADOW
        : tone < 0.86
          ? LAND_DEEP_SHADOW
          : LAND_SPARKLE;
    ctx.fillRect(x, y, 1, 1);
  }
}

function drawRoads(ctx: CanvasRenderingContext2D, tileMin: number, tileSize: number): void {
  const roadTiles = ROAD_END_TILE_EXCLUSIVE - ROAD_START_TILE;
  const innerThickness = Math.max(2, Math.round((roadTiles / tileSize) * WORLD_MAP_CANVAS_SIZE));
  const outerThickness = innerThickness + 2;
  const centerLocalTile = (ROAD_START_TILE + ROAD_END_TILE_EXCLUSIVE) / 2;
  const centers: number[] = [];
  for (let chunk = ROAD_CHUNK_MIN; chunk <= ROAD_CHUNK_MAX; chunk += 1) {
    const centerTile = chunk * CHUNK_SIZE_TILES + centerLocalTile;
    centers.push(tileToCanvas(centerTile, tileMin, tileSize));
  }

  // Dark outlined road borders first so crossings stay clean and continuous.
  ctx.fillStyle = ROAD_OUTLINE;
  for (const centerPx of centers) {
    const start = Math.round(centerPx - outerThickness / 2);
    ctx.fillRect(start, 0, outerThickness, WORLD_MAP_CANVAS_SIZE);
    ctx.fillRect(0, start, WORLD_MAP_CANVAS_SIZE, outerThickness);
  }

  // Light snow-packed road interior on top.
  ctx.fillStyle = ROAD_FILL;
  for (const centerPx of centers) {
    const start = Math.round(centerPx - innerThickness / 2);
    ctx.fillRect(start, 0, innerThickness, WORLD_MAP_CANVAS_SIZE);
    ctx.fillRect(0, start, WORLD_MAP_CANVAS_SIZE, innerThickness);
  }
}

function cellCenterCanvas(
  cellX: number,
  cellY: number,
  overview: WorldMapOverview,
): { x: number; y: number } {
  const half = overview.cellTiles / 2;
  const tileX = cellX * overview.cellTiles + half;
  const tileY = cellY * overview.cellTiles + half;
  return {
    x: Math.round(tileToCanvas(tileX, overview.tileMin, overview.tileSize)),
    y: Math.round(tileToCanvas(tileY, overview.tileMin, overview.tileSize)),
  };
}

function isNearCanvas(x: number, y: number, margin = 4): boolean {
  return x >= -margin && y >= -margin
    && x <= WORLD_MAP_CANVAS_SIZE + margin
    && y <= WORLD_MAP_CANVAS_SIZE + margin;
}

function drawTrees(ctx: CanvasRenderingContext2D, overview: WorldMapOverview): void {
  for (const [cellX, cellY] of overview.trees) {
    const { x, y } = cellCenterCanvas(cellX, cellY, overview);
    if (!isNearCanvas(x, y)) continue;
    const variant = Math.floor(hash2D(31, cellX, cellY) * TREE_PALETTES.length);
    const palette = TREE_PALETTES[Math.min(variant, TREE_PALETTES.length - 1)];
    const wide = hash2D(37, cellX, cellY) > 0.5;

    // Dark pixel silhouette: 3px-wide pine crown plus a 1px trunk.
    ctx.fillStyle = palette.dark;
    ctx.fillRect(x - 1, y - 2, 1, 3);
    ctx.fillRect(x + 1, y - 2, 1, 3);
    ctx.fillRect(x, y + 1, 1, 1);

    // Clear bright center, snow-capped top and a lighter upper highlight.
    ctx.fillStyle = TREE_SNOW;
    ctx.fillRect(x, y - 2, 1, 1);
    ctx.fillStyle = palette.light;
    ctx.fillRect(x, y - 1, 1, 1);
    ctx.fillStyle = palette.body;
    ctx.fillRect(x, y, 1, 1);

    // Half of the pines get a wider green skirt, keeping forests lush.
    if (wide) {
      ctx.fillStyle = palette.body;
      ctx.fillRect(x - 1, y, 1, 1);
      ctx.fillRect(x + 1, y, 1, 1);
    }
  }
}

function drawRuins(ctx: CanvasRenderingContext2D, overview: WorldMapOverview): void {
  for (const [cellX, cellY] of overview.ruins) {
    const { x, y } = cellCenterCanvas(cellX, cellY, overview);
    if (!isNearCanvas(x, y)) continue;
    const variant = hash2D(41, cellX, cellY);

    // Broken crenellations on top of a 5px chunky stone block.
    ctx.fillStyle = RUIN_OUTLINE;
    ctx.fillRect(x - 2, y - 2, 1, 1);
    if (variant < 0.72) ctx.fillRect(x, y - 2, 1, 1);
    if (variant < 0.48) ctx.fillRect(x + 2, y - 2, 1, 1);
    ctx.fillRect(x - 2, y - 1, 5, 3);

    // Stone body with highlight and a dark crack/door pixel.
    ctx.fillStyle = variant > 0.5 ? RUIN_BASE : RUIN_LIGHT;
    ctx.fillRect(x - 1, y - 1, 3, 2);
    ctx.fillStyle = RUIN_HIGHLIGHT;
    ctx.fillRect(x - 1, y - 1, 1, 1);
    if (variant > 0.25) {
      ctx.fillStyle = RUIN_CRACK;
      ctx.fillRect(variant > 0.75 ? x + 1 : x, y, 1, 1);
    }
  }
}

function buildingRoof(style: number, tileX: number, tileY: number): RoofTone {
  const palette = style === 1 ? SHOP_ROOFS : style === 2 ? INN_ROOFS : HOUSE_ROOFS;
  const index = Math.floor(
    hash2D(53, Math.round(tileX * 2), Math.round(tileY * 2)) * palette.length,
  );
  return palette[Math.min(index, palette.length - 1)];
}

function drawBuildings(ctx: CanvasRenderingContext2D, overview: WorldMapOverview): void {
  for (const [tileX, tileY, tileW, tileH, style] of overview.buildings) {
    const x0 = tileToCanvas(tileX, overview.tileMin, overview.tileSize);
    const y0 = tileToCanvas(tileY, overview.tileMin, overview.tileSize);
    const x1 = tileToCanvas(tileX + tileW, overview.tileMin, overview.tileSize);
    const y1 = tileToCanvas(tileY + tileH, overview.tileMin, overview.tileSize);
    if (x1 < -4 || y1 < -4 || x0 > WORLD_MAP_CANVAS_SIZE + 4 || y0 > WORLD_MAP_CANVAS_SIZE + 4) {
      continue;
    }

    const wPx = Math.max(4, Math.round(x1 - x0));
    const hPx = Math.max(4, Math.round(y1 - y0));
    const bx = Math.round((x0 + x1) / 2 - wPx / 2);
    const by = Math.round((y0 + y1) / 2 - hPx / 2);
    const tone = buildingRoof(style, tileX, tileY);
    const roofH = Math.max(2, Math.min(hPx - 1, Math.round(hPx * 0.45)));
    const wallH = hPx - roofH;

    // Crisp ground shadow offset down-right, then dark pixel outline.
    ctx.fillStyle = BUILDING_SHADOW;
    ctx.fillRect(bx, by, wPx + 2, hPx + 2);
    ctx.fillStyle = BUILDING_OUTLINE;
    ctx.fillRect(bx - 1, by - 1, wPx + 2, hPx + 2);

    // Cream wall with a shaded right edge when there is room.
    ctx.fillStyle = BUILDING_WALL;
    ctx.fillRect(bx, by + roofH, wPx, wallH);
    if (wPx >= 5) {
      ctx.fillStyle = BUILDING_WALL_SHADE;
      ctx.fillRect(bx + wPx - 1, by + roofH, 1, wallH);
    }

    // Colored roof with a darker eave row for slightly larger houses.
    ctx.fillStyle = tone.roof;
    ctx.fillRect(bx, by, wPx, roofH);
    if (roofH >= 3) {
      ctx.fillStyle = tone.shade;
      ctx.fillRect(bx, by + roofH - 1, wPx, 1);
    }

    // Snow cap along the roof ridge.
    ctx.fillStyle = BUILDING_SNOW;
    ctx.fillRect(bx, by, wPx, 1);

    // Tiny dark door and, when space allows, two window pixels.
    ctx.fillStyle = BUILDING_DOOR;
    const doorW = wPx >= 8 ? 2 : 1;
    const doorX = bx + Math.floor((wPx - doorW) / 2);
    const doorH = Math.min(2, wallH);
    ctx.fillRect(doorX, by + hPx - doorH, doorW, doorH);

    if (wPx >= 7 && wallH >= 3) {
      ctx.fillStyle = BUILDING_WINDOW;
      ctx.fillRect(bx + 1, by + roofH, 1, 1);
      ctx.fillRect(bx + wPx - 2, by + roofH, 1, 1);
    }
  }
}

function fillPixelDiamond(
  ctx: CanvasRenderingContext2D,
  x: number,
  y: number,
  radius: number,
  color: string,
): void {
  ctx.fillStyle = color;
  for (let dy = -radius; dy <= radius; dy += 1) {
    const half = radius - Math.abs(dy);
    ctx.fillRect(x - half, y + dy, half * 2 + 1, 1);
  }
}

function drawPlayerMarker(ctx: CanvasRenderingContext2D, x: number, y: number): void {
  // 15x15 integer-aligned pixel diamond in output-pixel space: dark outline,
  // white separation ring and gold core so terrain cannot swallow it.
  fillPixelDiamond(ctx, x + 1, y + 1, 7, PLAYER_MARKER_SHADOW);
  fillPixelDiamond(ctx, x, y, 7, PLAYER_MARKER_OUTLINE);
  fillPixelDiamond(ctx, x, y, 5, '#ffffff');
  fillPixelDiamond(ctx, x, y, 3, PLAYER_MARKER_GOLD);
  ctx.fillStyle = PLAYER_MARKER_SHINE;
  ctx.fillRect(x - 1, y - 2, 2, 2);
  ctx.fillRect(x - 2, y - 1, 1, 1);
}
