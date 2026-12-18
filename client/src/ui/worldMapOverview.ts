import {
  CHUNK_SIZE_TILES,
  ROAD_END_TILE_EXCLUSIVE,
  ROAD_START_TILE,
  TILE_SIZE_PX,
} from '../config';
import { hash2D, type Vec2Like } from '../game/math';

export const WORLD_MAP_CANVAS_SIZE = 512;

const DEFAULT_TILE_MIN = -512;
const DEFAULT_TILE_SIZE = 1152;
const DEFAULT_CELL_TILES = 8;
const ROAD_CHUNK_MIN = -4;
const ROAD_CHUNK_MAX = 4;

const SNOW_BASE = '#c7d4e4';
const SNOW_LIGHT = '#d3deeb';
const SNOW_SHADOW = '#bcc9da';
const ROAD_COLOR = '#596579';
const TREE_COLORS = ['#2f5a43', '#3a6b4f', '#345e49'] as const;
const RUIN_BASE = '#7a7482';
const RUIN_LIGHT = '#9992a1';
const RUIN_DARK = '#5f5a68';
const HOUSE_COLOR = '#b5524b';
const INN_COLOR = '#7c2f42';
const SHOP_COLOR = '#3f6f8a';
const BUILDING_OUTLINE = '#26303d';
const ROOF_SNOW = '#e8eef6';

export type WorldMapBuilding = [x: number, y: number, w: number, h: number, style: number];
export type WorldMapCell = [x: number, y: number];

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

export function drawWorldMapFrame(
  canvas: HTMLCanvasElement,
  overview: WorldMapOverview | null,
  position: Vec2Like | null,
): void {
  const ctx = canvas.getContext('2d');
  if (!ctx) return;

  const base = getBaseCanvas(overview);
  ctx.imageSmoothingEnabled = false;
  ctx.clearRect(0, 0, canvas.width, canvas.height);
  ctx.drawImage(base, 0, 0);

  if (!position || !Number.isFinite(position.x) || !Number.isFinite(position.y)) return;

  const tileMin = overview?.tileMin ?? DEFAULT_TILE_MIN;
  const tileSize = overview?.tileSize ?? DEFAULT_TILE_SIZE;
  const playerTileX = position.x / TILE_SIZE_PX;
  const playerTileY = position.y / TILE_SIZE_PX;
  const px = Math.round(tileToCanvas(playerTileX, tileMin, tileSize));
  const py = Math.round(tileToCanvas(playerTileY, tileMin, tileSize));
  drawPlayerMarker(ctx, px, py);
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
  ctx.fillStyle = SNOW_BASE;
  ctx.fillRect(0, 0, WORLD_MAP_CANVAS_SIZE, WORLD_MAP_CANVAS_SIZE);

  // Sparse low-fi drift patches, all derived from a deterministic hash.
  for (let i = 0; i < 90; i += 1) {
    const x = Math.floor(hash2D(11, i, 1) * WORLD_MAP_CANVAS_SIZE);
    const y = Math.floor(hash2D(11, i, 2) * WORLD_MAP_CANVAS_SIZE);
    const w = 2 + Math.floor(hash2D(11, i, 3) * 7);
    const h = 2 + Math.floor(hash2D(11, i, 4) * 4);
    ctx.fillStyle = hash2D(11, i, 5) < 0.55 ? SNOW_LIGHT : SNOW_SHADOW;
    ctx.fillRect(x, y, w, h);
  }

  // Single-pixel snow speckles.
  for (let i = 0; i < 420; i += 1) {
    const x = Math.floor(hash2D(23, i, 1) * WORLD_MAP_CANVAS_SIZE);
    const y = Math.floor(hash2D(23, i, 2) * WORLD_MAP_CANVAS_SIZE);
    ctx.fillStyle = hash2D(23, i, 3) < 0.5 ? SNOW_LIGHT : SNOW_SHADOW;
    ctx.fillRect(x, y, 1, 1);
  }
}

function drawRoads(ctx: CanvasRenderingContext2D, tileMin: number, tileSize: number): void {
  const roadTiles = ROAD_END_TILE_EXCLUSIVE - ROAD_START_TILE;
  const thickness = Math.max(2, Math.round((roadTiles / tileSize) * WORLD_MAP_CANVAS_SIZE));
  const centerLocalTile = (ROAD_START_TILE + ROAD_END_TILE_EXCLUSIVE) / 2;
  ctx.fillStyle = ROAD_COLOR;

  for (let chunk = ROAD_CHUNK_MIN; chunk <= ROAD_CHUNK_MAX; chunk += 1) {
    const centerTile = chunk * CHUNK_SIZE_TILES + centerLocalTile;
    const centerPx = tileToCanvas(centerTile, tileMin, tileSize);
    const start = Math.round(centerPx - thickness / 2);
    ctx.fillRect(start, 0, thickness, WORLD_MAP_CANVAS_SIZE);
    ctx.fillRect(0, start, WORLD_MAP_CANVAS_SIZE, thickness);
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
    const variant = Math.floor(hash2D(31, cellX, cellY) * TREE_COLORS.length);
    ctx.fillStyle = TREE_COLORS[Math.min(variant, TREE_COLORS.length - 1)];
    // Tiny pixel pine: 1px apex over a 3px skirt.
    ctx.fillRect(x, y - 2, 1, 1);
    ctx.fillRect(x - 1, y - 1, 3, 1);
    ctx.fillRect(x - 1, y, 3, 1);
  }
}

function drawRuins(ctx: CanvasRenderingContext2D, overview: WorldMapOverview): void {
  for (const [cellX, cellY] of overview.ruins) {
    const { x, y } = cellCenterCanvas(cellX, cellY, overview);
    if (!isNearCanvas(x, y)) continue;
    ctx.fillStyle = RUIN_BASE;
    ctx.fillRect(x - 2, y - 1, 4, 3);
    ctx.fillStyle = RUIN_LIGHT;
    ctx.fillRect(x - 2, y - 2, 1, 1);
    if (hash2D(41, cellX, cellY) > 0.45) ctx.fillRect(x + 1, y - 2, 1, 1);
    ctx.fillStyle = RUIN_DARK;
    ctx.fillRect(x - 1, y, 1, 1);
    ctx.fillRect(x + 1, y + 1, 1, 1);
  }
}

function buildingColor(style: number): string {
  if (style === 1) return SHOP_COLOR;
  if (style === 2) return INN_COLOR;
  return HOUSE_COLOR;
}

function drawBuildings(ctx: CanvasRenderingContext2D, overview: WorldMapOverview): void {
  for (const [tileX, tileY, tileW, tileH, style] of overview.buildings) {
    const x0 = tileToCanvas(tileX, overview.tileMin, overview.tileSize);
    const y0 = tileToCanvas(tileY, overview.tileMin, overview.tileSize);
    const x1 = tileToCanvas(tileX + tileW, overview.tileMin, overview.tileSize);
    const y1 = tileToCanvas(tileY + tileH, overview.tileMin, overview.tileSize);
    if (x1 < 0 || y1 < 0 || x0 > WORLD_MAP_CANVAS_SIZE || y0 > WORLD_MAP_CANVAS_SIZE) continue;

    const wPx = Math.max(3, Math.round(x1 - x0));
    const hPx = Math.max(3, Math.round(y1 - y0));
    const bx = Math.round((x0 + x1) / 2 - wPx / 2);
    const by = Math.round((y0 + y1) / 2 - hPx / 2);

    ctx.fillStyle = BUILDING_OUTLINE;
    ctx.fillRect(bx + 1, by + 1, wPx, hPx);
    ctx.fillStyle = buildingColor(style);
    ctx.fillRect(bx, by, wPx, hPx);
    ctx.fillStyle = ROOF_SNOW;
    ctx.fillRect(bx, by, wPx, 1);
  }
}

function drawPlayerMarker(ctx: CanvasRenderingContext2D, x: number, y: number): void {
  ctx.fillStyle = '#1b2433';
  ctx.beginPath();
  ctx.arc(x, y, 5.5, 0, Math.PI * 2);
  ctx.fill();
  ctx.fillStyle = '#ffffff';
  ctx.beginPath();
  ctx.arc(x, y, 4.5, 0, Math.PI * 2);
  ctx.fill();
  ctx.fillStyle = '#fbbf24';
  ctx.beginPath();
  ctx.arc(x, y, 3.5, 0, Math.PI * 2);
  ctx.fill();
  ctx.fillStyle = '#fde68a';
  ctx.beginPath();
  ctx.arc(x - 1, y - 1, 1.1, 0, Math.PI * 2);
  ctx.fill();
}
