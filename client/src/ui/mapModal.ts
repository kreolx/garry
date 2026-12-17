import { realtimeClient } from '../net/connection';
import { worldStore } from '../game/worldStore';
import { chunkFromWorld, type Vec2Like } from '../game/math';
import { CHUNK_SIZE_PX } from '../config';
import {
  WORLD_CHUNKS,
  WORLD_REGIONS,
  worldChunkDefinition,
  type WorldMapChunk,
  type WorldMapRegion,
  type WorldRegionId,
} from '../game/worldTopology';
import { button, clear, el } from './dom';

const MAP_WIDTH = 880;
const MAP_HEIGHT = 420;
const MAP_MARGIN_X = 30;
const CELL_SIZE = 56;
const CELL_GAP = 6;
const BLOCK_SIZE = 3 * CELL_SIZE + 2 * CELL_GAP;
const BLOCK_GAP = (MAP_WIDTH - MAP_MARGIN_X * 2 - BLOCK_SIZE * WORLD_REGIONS.length) / (WORLD_REGIONS.length - 1);
const BLOCK_TOP = 96;

export class MapModal {
  private readonly root: HTMLElement;
  private backdrop: HTMLElement | null = null;
  private canvas: HTMLCanvasElement | null = null;
  private summary: HTMLElement | null = null;
  private readonly legend = new Map<WorldRegionId, HTMLElement>();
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
      item.dataset.total = String(region.sizeChunks * region.sizeChunks);
      this.legend.set(region.id, item);
      legend.append(item);
    }
    body.append(
      this.summary,
      canvas,
      legend,
      el('div', 'hint', 'Пройдите по дороге через внешний край дальнего леса, чтобы вернуться в город с противоположной стороны.'),
    );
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
      const total = region.sizeChunks * region.sizeChunks;
      let count = 0;
      for (let offsetY = 0; offsetY < region.sizeChunks; offsetY += 1) {
        for (let offsetX = 0; offsetX < region.sizeChunks; offsetX += 1) {
          if (exploration.isExplored(region.startX + offsetX, region.startY + offsetY)) count += 1;
        }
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

function blockX(regionIndex: number): number {
  return MAP_MARGIN_X + regionIndex * (BLOCK_SIZE + BLOCK_GAP);
}

function drawWorldMap(canvas: HTMLCanvasElement, position: Vec2Like | null): void {
  const ctx = canvas.getContext('2d');
  if (!ctx) return;
  const exploration = realtimeClient.exploration;

  ctx.clearRect(0, 0, canvas.width, canvas.height);
  ctx.fillStyle = '#08111f';
  ctx.fillRect(0, 0, canvas.width, canvas.height);
  ctx.fillStyle = '#9fb3cd';
  ctx.font = '600 15px system-ui, sans-serif';
  ctx.textAlign = 'center';
  ctx.fillText('Город → лес → замок → дальний лес → город', canvas.width / 2, 34);

  const centerY = BLOCK_TOP + BLOCK_SIZE / 2;

  ctx.strokeStyle = '#334a67';
  ctx.lineWidth = 5;
  for (let i = 0; i < WORLD_REGIONS.length - 1; i += 1) {
    const x1 = blockX(i) + BLOCK_SIZE;
    const x2 = blockX(i + 1);
    ctx.beginPath();
    ctx.moveTo(x1, centerY);
    ctx.lineTo(x2, centerY);
    ctx.stroke();
  }

  ctx.strokeStyle = '#4b6f93';
  ctx.lineWidth = 3;
  ctx.setLineDash([8, 7]);
  ctx.beginPath();
  ctx.moveTo(blockX(WORLD_REGIONS.length - 1) + BLOCK_SIZE / 2, BLOCK_TOP + BLOCK_SIZE);
  ctx.bezierCurveTo(820, 392, 60, 392, blockX(0) + BLOCK_SIZE / 2, BLOCK_TOP + BLOCK_SIZE);
  ctx.stroke();
  ctx.setLineDash([]);

  for (let i = 0; i < WORLD_REGIONS.length; i += 1) {
    const region = WORLD_REGIONS[i];
    drawRegionBlock(ctx, region, blockX(i), BLOCK_TOP, exploration.isExplored.bind(exploration));
  }

  if (position && Number.isFinite(position.x) && Number.isFinite(position.y)) {
    const { chunkX, chunkY } = chunkFromWorld(position.x, position.y);
    const chunk = worldChunkDefinition(chunkX, chunkY);
    if (chunk && exploration.isExplored(chunkX, chunkY)) {
      const regionIndex = WORLD_REGIONS.findIndex((region) => region.id === chunk.regionId);
      if (regionIndex >= 0) {
        const region = WORLD_REGIONS[regionIndex];
        const col = chunk.chunkX - region.startX;
        const row = chunk.chunkY - region.startY;
        const localX = Math.max(0, Math.min(1, (position.x - chunkX * CHUNK_SIZE_PX) / CHUNK_SIZE_PX));
        const localY = Math.max(0, Math.min(1, (position.y - chunkY * CHUNK_SIZE_PX) / CHUNK_SIZE_PX));
        const cellX = blockX(regionIndex) + col * (CELL_SIZE + CELL_GAP);
        const cellY = BLOCK_TOP + row * (CELL_SIZE + CELL_GAP);
        const x = cellX + localX * CELL_SIZE;
        const y = cellY + localY * CELL_SIZE;
        ctx.fillStyle = '#fbbf24';
        ctx.strokeStyle = '#fff7d6';
        ctx.lineWidth = 3;
        ctx.beginPath();
        ctx.arc(x, y, 7, 0, Math.PI * 2);
        ctx.fill();
        ctx.stroke();
      }
    }
  }
}

function drawRegionBlock(
  ctx: CanvasRenderingContext2D,
  region: WorldMapRegion,
  x: number,
  y: number,
  isExplored: (chunkX: number, chunkY: number) => boolean,
): void {
  ctx.fillStyle = '#c7d6ea';
  ctx.font = '700 14px system-ui, sans-serif';
  ctx.textAlign = 'center';
  ctx.fillText(region.shortName, x + BLOCK_SIZE / 2, y - 12);

  for (let offsetY = 0; offsetY < region.sizeChunks; offsetY += 1) {
    for (let offsetX = 0; offsetX < region.sizeChunks; offsetX += 1) {
      const chunkX = region.startX + offsetX;
      const chunkY = region.startY + offsetY;
      const cellX = x + offsetX * (CELL_SIZE + CELL_GAP);
      const cellY = y + offsetY * (CELL_SIZE + CELL_GAP);
      const explored = isExplored(chunkX, chunkY);
      const chunk = worldChunkDefinition(chunkX, chunkY);
      drawChunkCell(ctx, chunk, cellX, cellY, CELL_SIZE, explored);
    }
  }
}

function drawChunkCell(
  ctx: CanvasRenderingContext2D,
  chunk: WorldMapChunk | undefined,
  x: number,
  y: number,
  size: number,
  explored: boolean,
): void {
  if (explored) {
    ctx.fillStyle = chunk?.color ?? '#31547a';
    ctx.strokeStyle = 'rgba(125, 211, 252, 0.55)';
    ctx.lineWidth = 1.5;
    ctx.fillRect(x, y, size, size);
    ctx.strokeRect(x, y, size, size);
    return;
  }

  ctx.fillStyle = '#101b2e';
  ctx.strokeStyle = '#263c56';
  ctx.lineWidth = 1.5;
  ctx.fillRect(x, y, size, size);
  ctx.strokeRect(x, y, size, size);

  ctx.save();
  ctx.beginPath();
  ctx.rect(x, y, size, size);
  ctx.clip();
  ctx.strokeStyle = '#182942';
  ctx.lineWidth = 1;
  for (let offset = -size; offset <= size; offset += 12) {
    ctx.beginPath();
    ctx.moveTo(x + offset, y);
    ctx.lineTo(x + offset + size, y + size);
    ctx.stroke();
    ctx.beginPath();
    ctx.moveTo(x + offset + size, y);
    ctx.lineTo(x + offset, y + size);
    ctx.stroke();
  }
  ctx.restore();

  ctx.fillStyle = '#58708e';
  ctx.font = '700 22px system-ui, sans-serif';
  ctx.textAlign = 'center';
  ctx.textBaseline = 'middle';
  ctx.fillText('?', x + size / 2, y + size / 2);
  ctx.textBaseline = 'alphabetic';
}
