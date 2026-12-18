import { realtimeClient } from '../net/connection';
import { worldStore } from '../game/worldStore';
import { chunkFromWorld, type Vec2Like } from '../game/math';
import { CHUNK_SIZE_PX } from '../config';
import {
  WORLD_CHUNKS,
  WORLD_CHUNK_COLUMNS,
  WORLD_CHUNK_MAX_X,
  WORLD_CHUNK_MAX_Y,
  WORLD_CHUNK_MIN_X,
  WORLD_CHUNK_MIN_Y,
  WORLD_CHUNK_ROWS,
  WORLD_REGIONS,
  worldChunkDefinition,
  type WorldBiome,
  type WorldMapChunk,
  type WorldMapRegion,
} from '../game/worldTopology';
import { button, clear, el } from './dom';

const MAP_WIDTH = 840;
const MAP_HEIGHT = 900;
const CELL_SIZE = 70;
const CELL_GAP = 6;
const GRID_WIDTH = WORLD_CHUNK_COLUMNS * CELL_SIZE + (WORLD_CHUNK_COLUMNS - 1) * CELL_GAP;
const GRID_HEIGHT = WORLD_CHUNK_ROWS * CELL_SIZE + (WORLD_CHUNK_ROWS - 1) * CELL_GAP;
const GRID_X = (MAP_WIDTH - GRID_WIDTH) / 2;
const GRID_Y = 126;

const INK = '#3a2516';
const INK_DARK = '#2f1e10';
const GOLD = '#d4a64a';
const OXBLOOD = '#5b1b17';

const MAP_HINT =
  'Выход за внешний край карты переносит к противоположному краю — на границу чанка с тем же номером по столбцу или строке. Переходить между соседними чанками можно в любом месте границы.';

export class MapModal {
  private readonly root: HTMLElement;
  private backdrop: HTMLElement | null = null;
  private canvas: HTMLCanvasElement | null = null;
  private summary: HTMLElement | null = null;
  private readonly legend = new Map<WorldMapRegion['id'], HTMLElement>();
  private unsubscribers: Array<() => void> = [];

  constructor(root: HTMLElement) {
    this.root = root;
  }

  get isOpen(): boolean {
    return this.backdrop !== null;
  }

  open(): void {
    if (this.backdrop) {
      this.render();
      return;
    }
    const backdrop = el('div', 'modal-backdrop');
    const modal = el('div', 'modal modal--lg map-modal');
    modal.setAttribute('role', 'dialog');
    modal.setAttribute('aria-modal', 'true');
    modal.setAttribute('aria-label', 'Карта мира');

    const header = el('div', 'modal__header');
    header.append(el('h2', 'modal__title', '🗺️ Карта мира'));
    const closeButton = button('✕', 'btn btn--sm btn--ghost', () => this.close());
    closeButton.setAttribute('aria-label', 'Закрыть карту');
    header.append(closeButton);

    const body = el('div', 'modal__body');
    this.summary = el('div', 'map-summary');
    this.summary.dataset.testid = 'world-map-progress';
    const canvas = el('canvas', 'world-map-canvas') as HTMLCanvasElement;
    canvas.width = MAP_WIDTH;
    canvas.height = MAP_HEIGHT;
    canvas.dataset.testid = 'world-map';
    canvas.setAttribute('role', 'img');
    this.canvas = canvas;

    const legend = el('div', 'world-map-legend');
    for (const region of WORLD_REGIONS) {
      const item = el('div', 'world-map-legend__item');
      item.dataset.testid = `map-region-${region.id}`;
      item.dataset.total = String(countRegionChunks(region.id));
      this.legend.set(region.id, item);
      legend.append(item);
    }
    body.append(this.summary, canvas, legend, el('div', 'hint', MAP_HINT));
    modal.append(header, body);
    backdrop.append(modal);
    backdrop.addEventListener('pointerdown', (event) => {
      if (event.target === backdrop) this.close();
    });
    this.backdrop = backdrop;
    this.root.append(backdrop);
    this.unsubscribers.push(
      worldStore.on('snapshot', () => this.render()),
      worldStore.on('chunk', () => this.render()),
    );
    this.render();
  }

  close(): void {
    for (const unsubscribe of this.unsubscribers) unsubscribe();
    this.unsubscribers.length = 0;
    this.backdrop?.remove();
    this.backdrop = null;
    this.canvas = null;
    this.summary = null;
    this.legend.clear();
  }

  destroy(): void {
    this.close();
    clear(this.root);
  }

  private render(): void {
    if (!this.canvas || !this.summary) return;
    const exploration = realtimeClient.exploration;
    this.summary.textContent = `Исследовано областей: ${exploration.count} из ${WORLD_CHUNKS.length}`;
    this.canvas.setAttribute('aria-label', `Карта мира. Исследовано ${exploration.count} из ${WORLD_CHUNKS.length} областей.`);

    for (const region of WORLD_REGIONS) {
      const item = this.legend.get(region.id);
      if (!item) continue;
      const chunks = WORLD_CHUNKS.filter((chunk) => chunk.regionId === region.id);
      const total = chunks.length;
      let count = 0;
      for (const chunk of chunks) {
        if (exploration.isExplored(chunk.chunkX, chunk.chunkY)) count += 1;
      }
      item.dataset.exploredCount = String(count);
      item.dataset.total = String(total);
      const stateClass = count === total ? 'is-explored' : count === 0 ? 'is-fog' : 'is-partial';
      item.className = `world-map-legend__item ${stateClass}`;
      item.textContent = `${region.name}: ${count}/${total}`;
    }

    const position = worldStore.interiorId
      ? exploration.lastOutdoorPosition
      : realtimeClient.predictor.isInitialized
        ? realtimeClient.predictor.predictedPosition
        : exploration.lastOutdoorPosition;
    drawWorldMap(this.canvas, position);
  }
}

function countRegionChunks(regionId: WorldMapRegion['id']): number {
  return WORLD_CHUNKS.filter((chunk) => chunk.regionId === regionId).length;
}

function chunkCellPosition(chunk: WorldMapChunk): Vec2Like {
  const col = chunk.chunkX - WORLD_CHUNK_MIN_X;
  const row = chunk.chunkY - WORLD_CHUNK_MIN_Y;
  return {
    x: GRID_X + col * (CELL_SIZE + CELL_GAP),
    y: GRID_Y + row * (CELL_SIZE + CELL_GAP),
  };
}

function chunkBaseColor(chunk: WorldMapChunk): string {
  if (chunk.isHubChunk) return '#3f8a5c';
  if (chunk.isTeleportChunk) return '#c06a2e';
  switch (chunk.biome) {
    case 'village':
      return '#9a7656';
    case 'forest':
      return '#657347';
    case 'castle':
      return '#7f6f62';
  }
}

function createRng(seed: number): () => number {
  let state = seed >>> 0;
  return () => {
    state = (Math.imul(state, 1664525) + 1013904223) >>> 0;
    return state / 4294967296;
  };
}

function chunkSeed(chunkX: number, chunkY: number, salt: number): number {
  let hash = Math.imul(chunkX + 32, 374761393) ^ Math.imul(chunkY + 32, 668265263) ^ Math.imul(salt + 1, 2246822519);
  hash = Math.imul(hash ^ (hash >>> 13), 1274126177);
  return (hash ^ (hash >>> 16)) >>> 0;
}

function roundedRectPath(ctx: CanvasRenderingContext2D, x: number, y: number, w: number, h: number, r: number): void {
  const radius = Math.min(r, w / 2, h / 2);
  ctx.beginPath();
  ctx.moveTo(x + radius, y);
  ctx.lineTo(x + w - radius, y);
  ctx.quadraticCurveTo(x + w, y, x + w, y + radius);
  ctx.lineTo(x + w, y + h - radius);
  ctx.quadraticCurveTo(x + w, y + h, x + w - radius, y + h);
  ctx.lineTo(x + radius, y + h);
  ctx.quadraticCurveTo(x, y + h, x, y + h - radius);
  ctx.lineTo(x, y + radius);
  ctx.quadraticCurveTo(x, y, x + radius, y);
  ctx.closePath();
}

function circlePath(ctx: CanvasRenderingContext2D, cx: number, cy: number, r: number): void {
  ctx.beginPath();
  ctx.arc(cx, cy, r, 0, Math.PI * 2);
}

function drawWorldMap(canvas: HTMLCanvasElement, position: Vec2Like | null): void {
  const ctx = canvas.getContext('2d');
  if (!ctx) return;
  const exploration = realtimeClient.exploration;

  ctx.clearRect(0, 0, canvas.width, canvas.height);
  drawParchmentBackground(ctx, canvas.width, canvas.height);
  drawOrnateFrame(ctx, canvas.width, canvas.height);
  drawTitleBanner(ctx, canvas.width / 2, 40);
  drawCompassRose(ctx, 752, 79, 25);

  for (const chunk of WORLD_CHUNKS) {
    const cell = chunkCellPosition(chunk);
    drawChunkCell(
      ctx,
      chunk,
      cell.x,
      cell.y,
      CELL_SIZE,
      exploration.isExplored(chunk.chunkX, chunk.chunkY),
    );
  }

  drawBottomFlourish(ctx, canvas.width / 2, GRID_Y + GRID_HEIGHT + 32);

  if (position && Number.isFinite(position.x) && Number.isFinite(position.y)) {
    const { chunkX, chunkY } = chunkFromWorld(position.x, position.y);
    const chunk = worldChunkDefinition(chunkX, chunkY);
    if (chunk) {
      const localX = Math.max(0, Math.min(1, (position.x - chunkX * CHUNK_SIZE_PX) / CHUNK_SIZE_PX));
      const localY = Math.max(0, Math.min(1, (position.y - chunkY * CHUNK_SIZE_PX) / CHUNK_SIZE_PX));
      const cell = chunkCellPosition(chunk);
      drawPlayerMarker(ctx, cell.x + localX * CELL_SIZE, cell.y + localY * CELL_SIZE);
    }
  }
}

function drawParchmentBackground(ctx: CanvasRenderingContext2D, width: number, height: number): void {
  const bg = ctx.createLinearGradient(0, 0, width, height);
  bg.addColorStop(0, '#e2cfa5');
  bg.addColorStop(0.55, '#d7be8e');
  bg.addColorStop(1, '#c9ae7c');
  ctx.fillStyle = bg;
  ctx.fillRect(0, 0, width, height);

  const rng = createRng(0x5eed1234);

  // Large water stains and sun-bleached patches.
  for (let i = 0; i < 28; i += 1) {
    const cx = rng() * width;
    const cy = rng() * height;
    const r = 42 + rng() * 140;
    const dark = rng() < 0.65;
    const alpha = 0.035 + rng() * 0.055;
    const stain = ctx.createRadialGradient(cx, cy, 0, cx, cy, r);
    stain.addColorStop(0, dark ? `rgba(108,76,40,${alpha})` : `rgba(248,238,212,${alpha + 0.02})`);
    stain.addColorStop(1, 'rgba(0,0,0,0)');
    ctx.fillStyle = stain;
    ctx.fillRect(cx - r, cy - r, r * 2, r * 2);
  }

  // Smaller blotches.
  for (let i = 0; i < 110; i += 1) {
    const cx = rng() * width;
    const cy = rng() * height;
    const r = 2 + rng() * 9;
    ctx.fillStyle = `rgba(96,66,36,${0.025 + rng() * 0.05})`;
    circlePath(ctx, cx, cy, r);
    ctx.fill();
  }

  // Paper grain / speckles.
  for (let i = 0; i < 950; i += 1) {
    const x = rng() * width;
    const y = rng() * height;
    const r = 0.4 + rng() * 1.25;
    ctx.fillStyle = rng() < 0.7
      ? `rgba(86,60,34,${0.05 + rng() * 0.12})`
      : `rgba(248,238,212,${0.06 + rng() * 0.12})`;
    circlePath(ctx, x, y, r);
    ctx.fill();
  }

  // Vignette darkened edges.
  const vignette = ctx.createRadialGradient(
    width / 2,
    height / 2,
    Math.min(width, height) * 0.3,
    width / 2,
    height / 2,
    Math.max(width, height) * 0.72,
  );
  vignette.addColorStop(0, 'rgba(70,45,22,0)');
  vignette.addColorStop(0.68, 'rgba(70,45,22,0.10)');
  vignette.addColorStop(1, 'rgba(50,30,14,0.42)');
  ctx.fillStyle = vignette;
  ctx.fillRect(0, 0, width, height);
}

function drawOrnateFrame(ctx: CanvasRenderingContext2D, width: number, height: number): void {
  ctx.save();
  ctx.strokeStyle = INK;
  ctx.lineWidth = 4;
  ctx.strokeRect(14, 14, width - 28, height - 28);
  ctx.lineWidth = 2;
  ctx.strokeRect(24, 24, width - 48, height - 48);
  ctx.strokeStyle = 'rgba(201,162,77,0.85)';
  ctx.lineWidth = 1.2;
  ctx.strokeRect(31.5, 31.5, width - 63, height - 63);

  const corners: Array<[number, number, number, number]> = [
    [36, 36, 1, 1],
    [width - 36, 36, -1, 1],
    [36, height - 36, 1, -1],
    [width - 36, height - 36, -1, -1],
  ];
  for (const [cx, cy, sx, sy] of corners) {
    ctx.save();
    ctx.translate(cx, cy);
    ctx.scale(sx, sy);
    ctx.strokeStyle = INK;
    ctx.lineWidth = 2.2;
    ctx.beginPath();
    ctx.moveTo(0, 26);
    ctx.quadraticCurveTo(0, 0, 26, 0);
    ctx.stroke();
    ctx.lineWidth = 1.5;
    ctx.beginPath();
    ctx.moveTo(6, 34);
    ctx.quadraticCurveTo(6, 8, 34, 6);
    ctx.stroke();
    ctx.beginPath();
    ctx.moveTo(0, 14);
    ctx.quadraticCurveTo(6, 6, 14, 0);
    ctx.stroke();
    ctx.fillStyle = INK;
    ctx.beginPath();
    ctx.moveTo(13, 7);
    ctx.lineTo(19, 13);
    ctx.lineTo(13, 19);
    ctx.lineTo(7, 13);
    ctx.closePath();
    ctx.fill();
    ctx.fillStyle = GOLD;
    circlePath(ctx, 13, 13, 2.2);
    ctx.fill();
    ctx.restore();
  }
  ctx.restore();
}

function drawTitleBanner(ctx: CanvasRenderingContext2D, cx: number, top: number): void {
  const bodyWidth = 400;
  const bodyHeight = 58;
  const left = cx - bodyWidth / 2;
  const right = cx + bodyWidth / 2;
  const bottom = top + bodyHeight;
  const midY = (top + bottom) / 2;

  ctx.save();
  // Ribbon tails.
  ctx.fillStyle = '#4a1411';
  ctx.strokeStyle = GOLD;
  ctx.lineWidth = 1.5;
  ctx.beginPath();
  ctx.moveTo(left - 36, top + 12);
  ctx.lineTo(left + 12, top + 12);
  ctx.lineTo(left + 12, bottom - 8);
  ctx.lineTo(left - 36, bottom - 8);
  ctx.lineTo(left - 22, midY);
  ctx.closePath();
  ctx.fill();
  ctx.stroke();
  ctx.beginPath();
  ctx.moveTo(right + 36, top + 12);
  ctx.lineTo(right - 12, top + 12);
  ctx.lineTo(right - 12, bottom - 8);
  ctx.lineTo(right + 36, bottom - 8);
  ctx.lineTo(right + 22, midY);
  ctx.closePath();
  ctx.fill();
  ctx.stroke();

  // Banner body.
  const bodyGradient = ctx.createLinearGradient(0, top, 0, bottom);
  bodyGradient.addColorStop(0, '#6a201b');
  bodyGradient.addColorStop(0.5, OXBLOOD);
  bodyGradient.addColorStop(1, '#441310');
  roundedRectPath(ctx, left, top, bodyWidth, bodyHeight, 4);
  ctx.fillStyle = bodyGradient;
  ctx.fill();
  ctx.strokeStyle = GOLD;
  ctx.lineWidth = 2.4;
  ctx.stroke();
  roundedRectPath(ctx, left + 4, top + 4, bodyWidth - 8, bodyHeight - 8, 3);
  ctx.strokeStyle = 'rgba(212,166,74,0.55)';
  ctx.lineWidth = 1;
  ctx.stroke();

  // Gold corner studs.
  for (const sx of [left + 10, right - 10]) {
    for (const sy of [top + 10, bottom - 10]) {
      ctx.fillStyle = GOLD;
      circlePath(ctx, sx, sy, 2);
      ctx.fill();
    }
  }

  ctx.textAlign = 'center';
  ctx.textBaseline = 'middle';
  ctx.font = 'bold 28px Georgia, "Times New Roman", serif';
  ctx.fillStyle = 'rgba(20,8,5,0.6)';
  ctx.fillText('КАРТА МИРА', cx + 1.5, top + 25.5);
  ctx.fillStyle = '#f1dfb2';
  ctx.fillText('КАРТА МИРА', cx, top + 24);
  ctx.font = 'italic 12px Georgia, "Times New Roman", serif';
  ctx.fillStyle = 'rgba(212,166,74,0.95)';
  ctx.fillText('Зимний Хогсмид', cx, top + 45);
  ctx.textBaseline = 'alphabetic';
  ctx.restore();
}

function drawCompassRose(ctx: CanvasRenderingContext2D, cx: number, cy: number, radius: number): void {
  ctx.save();
  ctx.strokeStyle = INK;
  ctx.lineWidth = 2;
  circlePath(ctx, cx, cy, radius);
  ctx.stroke();
  ctx.lineWidth = 1;
  circlePath(ctx, cx, cy, radius * 0.82);
  ctx.stroke();

  drawStar(ctx, cx, cy, radius * 0.8, radius * 0.26, 4, Math.PI / 4, '#8a6a44');
  drawStar(ctx, cx, cy, radius * 0.98, radius * 0.24, 4, 0, INK);

  ctx.fillStyle = GOLD;
  circlePath(ctx, cx, cy, 3.4);
  ctx.fill();
  ctx.strokeStyle = INK;
  ctx.lineWidth = 1.1;
  ctx.stroke();

  ctx.fillStyle = INK;
  ctx.font = 'bold 13px Georgia, "Times New Roman", serif';
  ctx.textAlign = 'center';
  ctx.textBaseline = 'middle';
  const offset = radius + 11;
  ctx.fillText('N', cx, cy - offset);
  ctx.fillText('S', cx, cy + offset);
  ctx.fillText('E', cx + offset, cy);
  ctx.fillText('W', cx - offset, cy);
  ctx.textBaseline = 'alphabetic';
  ctx.restore();
}

function drawStar(
  ctx: CanvasRenderingContext2D,
  cx: number,
  cy: number,
  outer: number,
  inner: number,
  points: number,
  rotation: number,
  fill: string,
): void {
  ctx.beginPath();
  const vertices = points * 2;
  for (let i = 0; i < vertices; i += 1) {
    const angle = rotation + (i * Math.PI) / points - Math.PI / 2;
    const r = i % 2 === 0 ? outer : inner;
    const x = cx + Math.cos(angle) * r;
    const y = cy + Math.sin(angle) * r;
    if (i === 0) ctx.moveTo(x, y);
    else ctx.lineTo(x, y);
  }
  ctx.closePath();
  ctx.fillStyle = fill;
  ctx.fill();
}

function drawBottomFlourish(ctx: CanvasRenderingContext2D, cx: number, y: number): void {
  ctx.save();
  ctx.strokeStyle = 'rgba(58,37,22,0.55)';
  ctx.lineWidth = 1.5;
  ctx.beginPath();
  ctx.moveTo(cx - 130, y);
  ctx.lineTo(cx - 18, y);
  ctx.moveTo(cx + 18, y);
  ctx.lineTo(cx + 130, y);
  ctx.stroke();
  ctx.fillStyle = 'rgba(58,37,22,0.65)';
  ctx.beginPath();
  ctx.moveTo(cx, y - 6);
  ctx.lineTo(cx + 9, y);
  ctx.lineTo(cx, y + 6);
  ctx.lineTo(cx - 9, y);
  ctx.closePath();
  ctx.fill();
  ctx.fillStyle = GOLD;
  circlePath(ctx, cx, y, 2.4);
  ctx.fill();
  ctx.fillStyle = 'rgba(58,37,22,0.5)';
  for (const dx of [-146, 146]) {
    circlePath(ctx, cx + dx, y, 3);
    ctx.fill();
  }
  ctx.restore();
}

function drawChunkCell(
  ctx: CanvasRenderingContext2D,
  chunk: WorldMapChunk,
  x: number,
  y: number,
  size: number,
  explored: boolean,
): void {
  const base = chunkBaseColor(chunk);
  const cx = x + size / 2;
  const cy = y + size / 2;

  // Tile base with soft shadow.
  ctx.save();
  ctx.shadowColor = 'rgba(40,25,10,0.35)';
  ctx.shadowBlur = 5;
  ctx.shadowOffsetY = 2;
  roundedRectPath(ctx, x, y, size, size, 8);
  ctx.fillStyle = base;
  ctx.fill();
  ctx.restore();

  // Parchment shading pass over the tile.
  const shade = ctx.createLinearGradient(0, y, 0, y + size);
  shade.addColorStop(0, 'rgba(255,243,212,0.18)');
  shade.addColorStop(0.5, 'rgba(255,243,212,0)');
  shade.addColorStop(1, 'rgba(45,28,14,0.22)');
  roundedRectPath(ctx, x, y, size, size, 8);
  ctx.fillStyle = shade;
  ctx.fill();

  if (!explored) {
    drawFogOverlay(ctx, chunk, x, y, size);
    roundedRectPath(ctx, x + 1, y + 1, size - 2, size - 2, 8);
    ctx.strokeStyle = 'rgba(74,54,36,0.85)';
    ctx.lineWidth = 1.8;
    ctx.stroke();
    return;
  }

  // Biome / hub glyphs.
  if (chunk.isHubChunk) {
    drawHubGlyph(ctx, cx, cy, size);
  } else if (chunk.isTeleportChunk) {
    drawBiomeGlyph(ctx, chunk.biome, cx, cy, 0.8);
    drawPortalChevrons(ctx, chunk, x, y, size);
  } else {
    drawBiomeGlyph(ctx, chunk.biome, cx, cy);
  }

  // Ink border.
  roundedRectPath(ctx, x + 1, y + 1, size - 2, size - 2, 8);
  ctx.strokeStyle = INK;
  ctx.lineWidth = 2.2;
  ctx.stroke();

  if (chunk.isTeleportChunk) {
    ctx.save();
    ctx.shadowColor = 'rgba(255,170,70,0.85)';
    ctx.shadowBlur = 9;
    roundedRectPath(ctx, x + 3.5, y + 3.5, size - 7, size - 7, 7);
    ctx.strokeStyle = 'rgba(248,196,108,0.9)';
    ctx.lineWidth = 2;
    ctx.stroke();
    ctx.restore();
  }

  if (chunk.isHubChunk) {
    roundedRectPath(ctx, x + 4, y + 4, size - 8, size - 8, 7);
    ctx.strokeStyle = 'rgba(212,166,74,0.9)';
    ctx.lineWidth = 1.8;
    ctx.stroke();
  }
}

function drawFogOverlay(
  ctx: CanvasRenderingContext2D,
  chunk: WorldMapChunk,
  x: number,
  y: number,
  size: number,
): void {
  const rng = createRng(chunkSeed(chunk.chunkX, chunk.chunkY, 7));

  ctx.save();
  roundedRectPath(ctx, x, y, size, size, 8);
  ctx.clip();

  // Translucent parchment fog, letting the tile tint show through subtly.
  ctx.fillStyle = 'rgba(220,203,168,0.78)';
  ctx.fillRect(x, y, size, size);

  // Soft cloud puffs.
  for (let i = 0; i < 5; i += 1) {
    const px = x + rng() * size;
    const py = y + rng() * size;
    const pr = size * (0.10 + rng() * 0.13);
    ctx.fillStyle = `rgba(244,234,211,${0.22 + rng() * 0.18})`;
    circlePath(ctx, px, py, pr);
    ctx.fill();
  }

  // Cloud swirl arcs.
  ctx.strokeStyle = 'rgba(112,86,54,0.24)';
  ctx.lineWidth = 1.6;
  for (let i = 0; i < 4; i += 1) {
    const px = x + rng() * size;
    const py = y + rng() * size;
    const pr = size * (0.10 + rng() * 0.14);
    const start = rng() * Math.PI * 2;
    ctx.beginPath();
    ctx.arc(px, py, pr, start, start + Math.PI * 1.15);
    ctx.stroke();
  }

  // Fine diagonal hatching.
  ctx.strokeStyle = 'rgba(95,70,42,0.11)';
  ctx.lineWidth = 1;
  for (let d = -size; d < size; d += 11) {
    ctx.beginPath();
    ctx.moveTo(x + d, y + size);
    ctx.lineTo(x + d + size, y);
    ctx.stroke();
  }
  ctx.restore();

  // Emblem with question mark.
  const cx = x + size / 2;
  const cy = y + size / 2;
  ctx.save();
  ctx.fillStyle = 'rgba(240,228,200,0.4)';
  circlePath(ctx, cx, cy, size * 0.24);
  ctx.fill();
  ctx.strokeStyle = 'rgba(90,66,40,0.4)';
  ctx.lineWidth = 1.2;
  ctx.stroke();
  ctx.fillStyle = '#5b3d22';
  ctx.font = 'bold 28px Georgia, "Times New Roman", serif';
  ctx.textAlign = 'center';
  ctx.textBaseline = 'middle';
  ctx.fillText('?', cx, cy + 1);
  ctx.textBaseline = 'alphabetic';
  ctx.restore();
}

function drawBiomeGlyph(
  ctx: CanvasRenderingContext2D,
  biome: WorldBiome,
  cx: number,
  cy: number,
  scale = 1,
): void {
  ctx.save();
  ctx.translate(cx, cy);
  ctx.scale(scale, scale);
  if (biome === 'village') {
    ctx.strokeStyle = 'rgba(47,30,16,0.55)';
    ctx.lineWidth = 1.5;
    ctx.beginPath();
    ctx.moveTo(-24, 18);
    ctx.lineTo(24, 18);
    ctx.stroke();
    drawHouseGlyph(ctx, -9, 17, 23, 26, INK_DARK);
    drawHouseGlyph(ctx, 14, 17, 17, 19, INK_DARK);
  } else if (biome === 'forest') {
    drawFirGlyph(ctx, -16, 18, 24, INK_DARK);
    drawFirGlyph(ctx, 0, 19, 34, INK_DARK);
    drawFirGlyph(ctx, 16, 18, 22, INK_DARK);
  } else {
    drawRuinGlyph(ctx, INK_DARK);
  }
  ctx.restore();
}

function drawHouseGlyph(
  ctx: CanvasRenderingContext2D,
  cx: number,
  baseY: number,
  width: number,
  height: number,
  ink: string,
): void {
  const roofHeight = height * 0.42;
  const bodyTop = baseY - height + roofHeight;
  ctx.fillStyle = 'rgba(47,30,16,0.72)';
  ctx.fillRect(cx - width / 2, bodyTop, width, baseY - bodyTop);
  ctx.fillStyle = ink;
  ctx.beginPath();
  ctx.moveTo(cx - width * 0.62, bodyTop);
  ctx.lineTo(cx, baseY - height);
  ctx.lineTo(cx + width * 0.62, bodyTop);
  ctx.closePath();
  ctx.fill();
  ctx.fillStyle = 'rgba(240,214,158,0.85)';
  ctx.fillRect(cx - 2, bodyTop + 5, 4, 4);
}

function drawFirGlyph(ctx: CanvasRenderingContext2D, cx: number, baseY: number, height: number, ink: string): void {
  ctx.fillStyle = ink;
  ctx.fillRect(cx - height * 0.05, baseY - height * 0.16, height * 0.1, height * 0.16);
  for (let i = 0; i < 3; i += 1) {
    const t = i / 3;
    const yBottom = baseY - height * 0.12 - t * height * 0.52;
    const width = height * (0.46 - t * 0.1);
    const apexY = yBottom - height * 0.42;
    ctx.beginPath();
    ctx.moveTo(cx - width / 2, yBottom);
    ctx.lineTo(cx, apexY);
    ctx.lineTo(cx + width / 2, yBottom);
    ctx.closePath();
    ctx.fill();
  }
}

function drawRuinGlyph(ctx: CanvasRenderingContext2D, ink: string): void {
  const left = -13;
  const right = 13;
  const top = -8;
  const bottom = 18;
  ctx.fillStyle = 'rgba(47,30,16,0.72)';
  ctx.fillRect(left, top, right - left, bottom - top);
  ctx.strokeStyle = ink;
  ctx.lineWidth = 1.5;
  ctx.strokeRect(left, top, right - left, bottom - top);

  // Broken battlements.
  ctx.fillStyle = ink;
  ctx.fillRect(left, top - 7, 8, 7);
  ctx.fillRect(right - 8, top - 7, 8, 7);
  ctx.beginPath();
  ctx.moveTo(left + 8, top);
  ctx.lineTo(left + 12, top - 5);
  ctx.lineTo(left + 17, top - 2);
  ctx.lineTo(right - 8, top);
  ctx.closePath();
  ctx.fill();

  // Crack.
  ctx.strokeStyle = 'rgba(47,30,16,0.8)';
  ctx.lineWidth = 1.2;
  ctx.beginPath();
  ctx.moveTo(-2, top);
  ctx.lineTo(1, 2);
  ctx.lineTo(-2, 7);
  ctx.stroke();

  // Arch doorway.
  ctx.beginPath();
  ctx.moveTo(-5, bottom);
  ctx.lineTo(-5, 6);
  ctx.quadraticCurveTo(0, -2, 5, 6);
  ctx.lineTo(5, bottom);
  ctx.closePath();
  ctx.fillStyle = 'rgba(28,17,9,0.92)';
  ctx.fill();

  // Fallen block and ground line.
  ctx.fillStyle = 'rgba(47,30,16,0.75)';
  ctx.fillRect(17, 12, 6, 6);
  ctx.strokeStyle = 'rgba(47,30,16,0.5)';
  ctx.lineWidth = 1.5;
  ctx.beginPath();
  ctx.moveTo(-22, 18);
  ctx.lineTo(22, 18);
  ctx.stroke();
}

function drawHubGlyph(ctx: CanvasRenderingContext2D, cx: number, cy: number, size: number): void {
  ctx.save();
  ctx.translate(cx, cy);
  const radius = size * 0.3;

  const glow = ctx.createRadialGradient(0, 0, 2, 0, 0, radius * 1.2);
  glow.addColorStop(0, 'rgba(212,166,74,0.28)');
  glow.addColorStop(1, 'rgba(212,166,74,0)');
  ctx.fillStyle = glow;
  circlePath(ctx, 0, 0, radius * 1.2);
  ctx.fill();

  // Oxblood ritual circle and pentagram echo of the reference centerpiece.
  ctx.fillStyle = 'rgba(74,20,17,0.14)';
  circlePath(ctx, 0, 0, radius * 0.72);
  ctx.fill();
  ctx.strokeStyle = 'rgba(74,20,17,0.72)';
  ctx.lineWidth = 1.6;
  circlePath(ctx, 0, 0, radius * 0.72);
  ctx.stroke();

  ctx.strokeStyle = 'rgba(74,20,17,0.7)';
  ctx.lineWidth = 1.4;
  ctx.beginPath();
  for (let k = 0; k < 5; k += 1) {
    const index = (k * 2) % 5;
    const angle = -Math.PI / 2 + (index * Math.PI * 2) / 5;
    const px = Math.cos(angle) * radius * 0.68;
    const py = Math.sin(angle) * radius * 0.68;
    if (k === 0) ctx.moveTo(px, py);
    else ctx.lineTo(px, py);
  }
  ctx.closePath();
  ctx.stroke();

  // Gold rays and ring.
  ctx.strokeStyle = 'rgba(212,166,74,0.85)';
  ctx.lineWidth = 1.4;
  for (let k = 0; k < 8; k += 1) {
    const angle = (k * Math.PI) / 4 + Math.PI / 8;
    ctx.beginPath();
    ctx.moveTo(Math.cos(angle) * radius * 0.88, Math.sin(angle) * radius * 0.88);
    ctx.lineTo(Math.cos(angle) * radius * 1.18, Math.sin(angle) * radius * 1.18);
    ctx.stroke();
  }
  ctx.strokeStyle = GOLD;
  ctx.lineWidth = 2.4;
  circlePath(ctx, 0, 0, radius);
  ctx.stroke();

  ctx.fillStyle = '#f0d28a';
  circlePath(ctx, 0, 0, 2.2);
  ctx.fill();
  ctx.restore();
}

function drawPortalChevrons(
  ctx: CanvasRenderingContext2D,
  chunk: WorldMapChunk,
  x: number,
  y: number,
  size: number,
): void {
  ctx.save();
  ctx.strokeStyle = 'rgba(255,214,140,0.95)';
  ctx.lineWidth = 2;
  ctx.lineCap = 'round';
  ctx.lineJoin = 'round';

  const midX = x + size / 2;
  const midY = y + size / 2;
  const chevron = (cx: number, cy: number, dx: number, dy: number): void => {
    const px = -dy;
    const py = dx;
    ctx.beginPath();
    ctx.moveTo(cx - dx * 3 - px * 5, cy - dy * 3 - py * 5);
    ctx.lineTo(cx + dx * 4, cy + dy * 4);
    ctx.lineTo(cx - dx * 3 + px * 5, cy - dy * 3 + py * 5);
    ctx.stroke();
  };

  if (chunk.chunkY === WORLD_CHUNK_MIN_Y) chevron(midX, y + 10, 0, -1);
  if (chunk.chunkY === WORLD_CHUNK_MAX_Y) chevron(midX, y + size - 10, 0, 1);
  if (chunk.chunkX === WORLD_CHUNK_MIN_X) chevron(x + 10, midY, -1, 0);
  if (chunk.chunkX === WORLD_CHUNK_MAX_X) chevron(x + size - 10, midY, 1, 0);
  ctx.restore();
}

function drawPlayerMarker(ctx: CanvasRenderingContext2D, x: number, y: number): void {
  ctx.save();
  ctx.shadowColor = 'rgba(0,0,0,0.45)';
  ctx.shadowBlur = 6;
  ctx.shadowOffsetY = 2;

  // Gold rim / wax seal.
  ctx.fillStyle = GOLD;
  circlePath(ctx, x, y, 11);
  ctx.fill();
  ctx.shadowColor = 'transparent';

  ctx.strokeStyle = INK;
  ctx.lineWidth = 1.5;
  circlePath(ctx, x, y, 11);
  ctx.stroke();

  ctx.fillStyle = '#8f1d18';
  circlePath(ctx, x, y, 8);
  ctx.fill();
  ctx.strokeStyle = 'rgba(110,20,16,0.9)';
  ctx.lineWidth = 1;
  ctx.stroke();

  // Gold compass needle star.
  drawStar(ctx, x, y - 0.5, 6, 2.2, 4, 0, '#f6dc9a');

  ctx.strokeStyle = 'rgba(255,255,255,0.28)';
  ctx.lineWidth = 1.4;
  ctx.beginPath();
  ctx.arc(x, y, 6.4, Math.PI * 1.05, Math.PI * 1.55);
  ctx.stroke();
  ctx.restore();
}
