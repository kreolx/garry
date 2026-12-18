import { realtimeClient } from '../net/connection';
import { worldStore } from '../game/worldStore';
import { chunkFromWorld, type Vec2Like } from '../game/math';
import { CHUNK_SIZE_PX } from '../config';
import {
  WORLD_CHUNKS,
  WORLD_CHUNK_COLUMNS,
  WORLD_CHUNK_MIN_X,
  WORLD_CHUNK_MIN_Y,
  WORLD_REGIONS,
  worldChunkDefinition,
  type WorldMapChunk,
  type WorldMapRegion,
} from '../game/worldTopology';
import { button, clear, el } from './dom';

const MAP_WIDTH = 760;
const MAP_HEIGHT = 720;
const CELL_SIZE = 62;
const CELL_GAP = 6;
const GRID_WIDTH = WORLD_CHUNK_COLUMNS * CELL_SIZE + (WORLD_CHUNK_COLUMNS - 1) * CELL_GAP;
const GRID_X = (MAP_WIDTH - GRID_WIDTH) / 2;
const GRID_Y = 64;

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
    body.append(
      this.summary,
      canvas,
      legend,
      el('div', 'hint', 'Выход за внешнюю границу оранжевого чанка телепортирует к границе зелёного чанка. Переходить между соседними чанками можно в любом месте границы.'),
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
  if (chunk.isTeleportChunk) return '#f59e0b';
  if (chunk.isHubChunk) return '#22c55e';
  return chunk.color;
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
  ctx.fillText('Город · лес · развалины · телепорт', canvas.width / 2, 34);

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

  if (position && Number.isFinite(position.x) && Number.isFinite(position.y)) {
    const { chunkX, chunkY } = chunkFromWorld(position.x, position.y);
    const chunk = worldChunkDefinition(chunkX, chunkY);
    if (chunk) {
      const localX = Math.max(0, Math.min(1, (position.x - chunkX * CHUNK_SIZE_PX) / CHUNK_SIZE_PX));
      const localY = Math.max(0, Math.min(1, (position.y - chunkY * CHUNK_SIZE_PX) / CHUNK_SIZE_PX));
      const cell = chunkCellPosition(chunk);
      const x = cell.x + localX * CELL_SIZE;
      const y = cell.y + localY * CELL_SIZE;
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

function drawChunkCell(
  ctx: CanvasRenderingContext2D,
  chunk: WorldMapChunk,
  x: number,
  y: number,
  size: number,
  explored: boolean,
): void {
  ctx.fillStyle = chunkBaseColor(chunk);
  ctx.fillRect(x, y, size, size);

  if (!explored) {
    ctx.fillStyle = 'rgba(8, 17, 31, 0.74)';
    ctx.fillRect(x, y, size, size);
  }

  ctx.strokeStyle = explored ? 'rgba(125, 211, 252, 0.55)' : '#263c56';
  ctx.lineWidth = 1.5;
  ctx.strokeRect(x, y, size, size);

  if (!explored) {
    ctx.save();
    ctx.beginPath();
    ctx.rect(x, y, size, size);
    ctx.clip();
    ctx.strokeStyle = 'rgba(125, 211, 252, 0.12)';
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

    ctx.fillStyle = '#7890ae';
    ctx.font = '700 22px system-ui, sans-serif';
    ctx.textAlign = 'center';
    ctx.textBaseline = 'middle';
    ctx.fillText('?', x + size / 2, y + size / 2);
    ctx.textBaseline = 'alphabetic';
  }

  const highlight = chunk.isTeleportChunk ? '#fbbf24' : chunk.isHubChunk ? '#86efac' : null;
  if (highlight) {
    ctx.strokeStyle = highlight;
    ctx.lineWidth = 2;
    ctx.strokeRect(x + 1, y + 1, size - 2, size - 2);
  }
}
