import { realtimeClient } from '../net/connection';
import { worldStore } from '../game/worldStore';
import type { Vec2Like } from '../game/math';
import { button, clear, el } from './dom';
import {
  drawWorldMapFrame,
  loadWorldMapOverview,
  WORLD_MAP_CANVAS_SIZE,
  type WorldMapOverview,
} from './worldMapOverview';

export class MapModal {
  private readonly root: HTMLElement;
  private backdrop: HTMLElement | null = null;
  private canvas: HTMLCanvasElement | null = null;
  private overview: WorldMapOverview | null = null;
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
    const modal = el('div', 'modal map-modal');
    modal.setAttribute('role', 'dialog');
    modal.setAttribute('aria-modal', 'true');
    modal.setAttribute('aria-label', 'Карта мира');

    const canvas = el('canvas', 'world-map-canvas') as HTMLCanvasElement;
    canvas.width = WORLD_MAP_CANVAS_SIZE;
    canvas.height = WORLD_MAP_CANVAS_SIZE;
    canvas.dataset.testid = 'world-map';
    canvas.setAttribute('role', 'img');
    canvas.setAttribute('aria-label', 'Карта мира');
    this.canvas = canvas;

    const closeButton = button('✕', 'map-modal__close', () => this.close());
    closeButton.setAttribute('aria-label', 'Закрыть карту');

    modal.append(canvas, closeButton);
    backdrop.append(modal);
    backdrop.addEventListener('pointerdown', (event) => {
      if (event.target === backdrop) this.close();
    });
    this.backdrop = backdrop;
    this.root.append(backdrop);
    this.unsubscribers.push(worldStore.on('snapshot', () => this.render()));
    this.render();
    void this.ensureOverview();
  }

  close(): void {
    for (const unsubscribe of this.unsubscribers) unsubscribe();
    this.unsubscribers.length = 0;
    this.backdrop?.remove();
    this.backdrop = null;
    this.canvas = null;
  }

  destroy(): void {
    this.close();
    clear(this.root);
  }

  private ensureOverview(): void {
    void loadWorldMapOverview().then((overview) => {
      if (!overview) return;
      this.overview = overview;
      if (this.backdrop) this.render();
    });
  }

  private currentPosition(): Vec2Like | null {
    const exploration = realtimeClient.exploration;
    if (worldStore.interiorId) return exploration.lastOutdoorPosition;
    if (realtimeClient.predictor.isInitialized) return realtimeClient.predictor.predictedPosition;
    return exploration.lastOutdoorPosition;
  }

  private render(): void {
    if (!this.canvas) return;
    drawWorldMapFrame(this.canvas, this.overview, this.currentPosition());
  }
}
