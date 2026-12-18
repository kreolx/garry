import { realtimeClient } from '../net/connection';
import { worldStore } from '../game/worldStore';
import type { Vec2Like } from '../game/math';
import { button, clear, el } from './dom';
import {
  createWorldMapCamera,
  drawWorldMapFrame,
  loadWorldMapOverview,
  panWorldMapCamera,
  WORLD_MAP_CANVAS_SIZE,
  type WorldMapCamera,
  type WorldMapOverview,
} from './worldMapOverview';

interface ActivePointer {
  pointerId: number;
  lastX: number;
  lastY: number;
}

export class MapModal {
  private readonly root: HTMLElement;
  private backdrop: HTMLElement | null = null;
  private canvas: HTMLCanvasElement | null = null;
  private overview: WorldMapOverview | null = null;
  private unsubscribers: Array<() => void> = [];
  private camera: WorldMapCamera | null = null;
  private userPanned = false;
  private activePointer: ActivePointer | null = null;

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
    this.resetInteractionState();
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
    this.bindCanvasPan(canvas);
    this.backdrop = backdrop;
    this.root.append(backdrop);
    this.unsubscribers.push(worldStore.on('snapshot', () => this.render()));
    this.render();
    void this.ensureOverview();
  }

  close(): void {
    for (const unsubscribe of this.unsubscribers) unsubscribe();
    this.unsubscribers.length = 0;
    this.resetInteractionState();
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

  private resetInteractionState(): void {
    const pointerId = this.activePointer?.pointerId ?? null;
    this.activePointer = null;
    this.camera = null;
    this.userPanned = false;
    const canvas = this.canvas;
    if (canvas) {
      canvas.classList.remove('is-panning');
      if (pointerId !== null && canvas.hasPointerCapture(pointerId)) {
        canvas.releasePointerCapture(pointerId);
      }
    }
  }

  private bindCanvasPan(canvas: HTMLCanvasElement): void {
    canvas.addEventListener('contextmenu', (event) => {
      event.preventDefault();
    });

    canvas.addEventListener('pointerdown', (event) => {
      if (this.activePointer) return;
      if (event.pointerType === 'mouse') {
        if (event.button !== 2) return;
      } else if (event.pointerType === 'touch' || event.pointerType === 'pen') {
        if (event.button !== 0) return;
      } else {
        return;
      }
      event.preventDefault();
      this.activePointer = {
        pointerId: event.pointerId,
        lastX: event.clientX,
        lastY: event.clientY,
      };
      canvas.classList.add('is-panning');
      canvas.setPointerCapture(event.pointerId);
    });

    canvas.addEventListener('pointermove', (event) => {
      const active = this.activePointer;
      if (!active || active.pointerId !== event.pointerId) return;
      event.preventDefault();
      const rect = canvas.getBoundingClientRect();
      if (rect.width <= 0 || rect.height <= 0) return;
      const deltaClientX = event.clientX - active.lastX;
      const deltaClientY = event.clientY - active.lastY;
      active.lastX = event.clientX;
      active.lastY = event.clientY;
      if (deltaClientX === 0 && deltaClientY === 0) return;
      const deltaX = deltaClientX * (WORLD_MAP_CANVAS_SIZE / rect.width);
      const deltaY = deltaClientY * (WORLD_MAP_CANVAS_SIZE / rect.height);
      const baseCamera = this.camera ?? createWorldMapCamera(this.overview, this.currentPosition());
      this.camera = panWorldMapCamera(baseCamera, deltaX, deltaY);
      this.userPanned = true;
      this.render();
    });

    const endPointer = (event: PointerEvent) => {
      const active = this.activePointer;
      if (!active || active.pointerId !== event.pointerId) return;
      this.activePointer = null;
      canvas.classList.remove('is-panning');
      if (canvas.hasPointerCapture(event.pointerId)) {
        canvas.releasePointerCapture(event.pointerId);
      }
    };

    canvas.addEventListener('pointerup', endPointer);
    canvas.addEventListener('pointercancel', endPointer);
    canvas.addEventListener('lostpointercapture', (event) => {
      const active = this.activePointer;
      if (!active || active.pointerId !== event.pointerId) return;
      this.activePointer = null;
      canvas.classList.remove('is-panning');
    });
  }

  private render(): void {
    if (!this.canvas) return;
    const position = this.currentPosition();
    if (!this.userPanned || !this.camera) {
      this.camera = createWorldMapCamera(this.overview, position);
    }
    drawWorldMapFrame(this.canvas, this.overview, position, this.camera);
  }
}
