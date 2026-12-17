import { realtimeClient } from '../net/connection';
import { worldStore } from '../game/worldStore';
import { chunkFromWorld, type Vec2Like } from '../game/math';
import { CHUNK_SIZE_PX } from '../config';
import { WORLD_CHUNKS, type WorldMapChunk } from '../game/worldTopology';
import { button, clear, el } from './dom';

export class MapModal {
  private readonly root: HTMLElement;
  private backdrop: HTMLElement | null = null;
  private canvas: HTMLCanvasElement | null = null;
  private summary: HTMLElement | null = null;
  private readonly legend = new Map<string, HTMLElement>();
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
    canvas.width = 840;
    canvas.height = 400;
    canvas.dataset.testid = 'world-map';
    canvas.setAttribute('role', 'img');
    this.canvas = canvas;

    const legend = el('div', 'world-map-legend');
    for (const chunk of WORLD_CHUNKS) {
      const item = el('div', 'world-map-legend__item');
      item.dataset.testid = `map-chunk-${chunk.chunkX}`;
      this.legend.set(`${chunk.chunkX},${chunk.chunkY}`, item);
      legend.append(item);
    }
    body.append(this.summary, canvas, legend, el('div', 'hint', 'Пройдите по дороге через внешнюю границу последнего леса, чтобы вернуться в город с противоположной стороны.'));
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

    for (const chunk of WORLD_CHUNKS) {
      const item = this.legend.get(`${chunk.chunkX},${chunk.chunkY}`);
      if (!item) continue;
      const explored = exploration.isExplored(chunk.chunkX, chunk.chunkY);
      item.dataset.explored = String(explored);
      item.className = `world-map-legend__item ${explored ? 'is-explored' : 'is-fog'}`;
      item.textContent = explored ? chunk.name : 'Неизвестная область';
    }

    const position = worldStore.interiorId
      ? exploration.lastOutdoorPosition
      : realtimeClient.predictor.isInitialized
        ? realtimeClient.predictor.predictedPosition
        : exploration.lastOutdoorPosition;
    drawWorldMap(this.canvas, position);
  }
}

function drawWorldMap(canvas: HTMLCanvasElement, position: Vec2Like | null): void {
  const ctx = canvas.getContext('2d');
  if (!ctx) return;
  const exploration = realtimeClient.exploration;
  const cardWidth = 180;
  const cardHeight = 190;
  const gap = 24;
  const startX = 24;
  const cardY = 82;

  ctx.clearRect(0, 0, canvas.width, canvas.height);
  ctx.fillStyle = '#08111f';
  ctx.fillRect(0, 0, canvas.width, canvas.height);
  ctx.fillStyle = '#9fb3cd';
  ctx.font = '600 15px system-ui, sans-serif';
  ctx.textAlign = 'center';
  ctx.fillText('Город → лес → замок → лес → город', canvas.width / 2, 34);

  ctx.strokeStyle = '#334a67';
  ctx.lineWidth = 5;
  for (let i = 0; i < WORLD_CHUNKS.length - 1; i += 1) {
    const x1 = startX + i * (cardWidth + gap) + cardWidth;
    const x2 = x1 + gap;
    const y = cardY + cardHeight / 2;
    ctx.beginPath();
    ctx.moveTo(x1, y);
    ctx.lineTo(x2, y);
    ctx.stroke();
  }

  ctx.strokeStyle = '#4b6f93';
  ctx.lineWidth = 3;
  ctx.setLineDash([8, 7]);
  ctx.beginPath();
  ctx.moveTo(startX + 3 * (cardWidth + gap) + cardWidth / 2, cardY + cardHeight);
  ctx.bezierCurveTo(790, 370, 50, 370, startX + cardWidth / 2, cardY + cardHeight);
  ctx.stroke();
  ctx.setLineDash([]);

  for (let i = 0; i < WORLD_CHUNKS.length; i += 1) {
    const chunk = WORLD_CHUNKS[i];
    const x = startX + i * (cardWidth + gap);
    const explored = exploration.isExplored(chunk.chunkX, chunk.chunkY);
    drawChunkCard(ctx, chunk, x, cardY, cardWidth, cardHeight, explored);
  }

  if (position) {
    const { chunkX, chunkY } = chunkFromWorld(position.x, position.y);
    const index = WORLD_CHUNKS.findIndex((chunk) => chunk.chunkX === chunkX && chunk.chunkY === chunkY);
    if (index >= 0 && exploration.isExplored(chunkX, chunkY)) {
      const localX = (position.x - chunkX * CHUNK_SIZE_PX) / CHUNK_SIZE_PX;
      const localY = (position.y - chunkY * CHUNK_SIZE_PX) / CHUNK_SIZE_PX;
      const x = startX + index * (cardWidth + gap) + Math.max(0, Math.min(1, localX)) * cardWidth;
      const y = cardY + Math.max(0, Math.min(1, localY)) * cardHeight;
      ctx.fillStyle = '#fbbf24';
      ctx.strokeStyle = '#fff7d6';
      ctx.lineWidth = 3;
      ctx.beginPath();
      ctx.arc(x, y, 8, 0, Math.PI * 2);
      ctx.fill();
      ctx.stroke();
    }
  }
}

function drawChunkCard(
  ctx: CanvasRenderingContext2D,
  chunk: WorldMapChunk,
  x: number,
  y: number,
  width: number,
  height: number,
  explored: boolean,
): void {
  ctx.fillStyle = explored ? chunk.color : '#101b2e';
  ctx.strokeStyle = explored ? '#7dd3fc' : '#263c56';
  ctx.lineWidth = 2;
  ctx.fillRect(x, y, width, height);
  ctx.strokeRect(x, y, width, height);

  if (!explored) {
    ctx.strokeStyle = '#182942';
    ctx.lineWidth = 1;
    for (let offset = -height; offset < width; offset += 18) {
      ctx.beginPath();
      ctx.moveTo(x + Math.max(0, offset), y + Math.max(0, -offset));
      ctx.lineTo(x + Math.min(width, offset + height), y + Math.min(height, height + offset));
      ctx.stroke();
    }
    ctx.fillStyle = '#58708e';
    ctx.font = '700 40px system-ui, sans-serif';
    ctx.textAlign = 'center';
    ctx.fillText('?', x + width / 2, y + 90);
    ctx.fillStyle = '#9fb3cd';
    ctx.font = '600 13px system-ui, sans-serif';
    ctx.fillText('Туман войны', x + width / 2, y + 125);
    return;
  }

  ctx.fillStyle = 'rgba(232,240,250,0.7)';
  ctx.fillRect(x, y + height / 2 - 9, width, 18);
  drawChunkIcon(ctx, chunk, x + width / 2, y + 65);
  ctx.fillStyle = '#f4f8ff';
  ctx.font = '700 16px system-ui, sans-serif';
  ctx.textAlign = 'center';
  const words = chunk.name.split(' ');
  if (words.length > 1) {
    ctx.fillText(words.slice(0, -1).join(' '), x + width / 2, y + 142);
    ctx.fillText(words[words.length - 1], x + width / 2, y + 163);
  } else {
    ctx.fillText(chunk.name, x + width / 2, y + 153);
  }
}

function drawChunkIcon(ctx: CanvasRenderingContext2D, chunk: WorldMapChunk, x: number, y: number): void {
  if (chunk.biome === 'forest') {
    ctx.fillStyle = '#102f25';
    for (const offset of [-28, 0, 28]) {
      ctx.beginPath();
      ctx.moveTo(x + offset, y - 38);
      ctx.lineTo(x + offset - 20, y + 20);
      ctx.lineTo(x + offset + 20, y + 20);
      ctx.closePath();
      ctx.fill();
    }
    return;
  }
  if (chunk.biome === 'castle') {
    ctx.fillStyle = '#302c39';
    ctx.fillRect(x - 40, y - 20, 80, 45);
    ctx.fillRect(x - 44, y - 38, 18, 63);
    ctx.fillRect(x + 26, y - 32, 18, 57);
    ctx.clearRect(x - 7, y + 4, 14, 21);
    return;
  }
  ctx.fillStyle = '#172c46';
  ctx.fillRect(x - 42, y - 4, 84, 30);
  ctx.beginPath();
  ctx.moveTo(x - 48, y - 4);
  ctx.lineTo(x, y - 42);
  ctx.lineTo(x + 48, y - 4);
  ctx.closePath();
  ctx.fill();
}
