import { isRoadLocalTile, localTileFromWorld, Vec2Like } from './math';

export type FootstepSurface = 'floor' | 'stone' | 'snow';

const STEP_DISTANCE_PX = 48;
const MAX_TRACKED_MOVE_PX = 96;

export function footstepSurfaceAt(x: number, y: number, interiorId: string): FootstepSurface {
  if (interiorId) return 'floor';
  const tile = localTileFromWorld(x, y);
  return isRoadLocalTile(tile.localX, tile.localY) ? 'stone' : 'snow';
}

export class FootstepController {
  private initialized = false;
  private lastX = 0;
  private lastY = 0;
  private distanceSinceStep = 0;
  private surface: FootstepSurface = 'snow';

  update(position: Vec2Like, moving: boolean, surface: FootstepSurface): FootstepSurface | null {
    if (!Number.isFinite(position.x) || !Number.isFinite(position.y)) {
      this.reset();
      return null;
    }
    if (!this.initialized) {
      this.initialized = true;
      this.lastX = position.x;
      this.lastY = position.y;
      this.surface = surface;
      return null;
    }

    const distance = Math.hypot(position.x - this.lastX, position.y - this.lastY);
    this.lastX = position.x;
    this.lastY = position.y;
    if (!moving || surface !== this.surface || distance > MAX_TRACKED_MOVE_PX) {
      this.distanceSinceStep = 0;
      this.surface = surface;
      return null;
    }

    this.distanceSinceStep += distance;
    if (this.distanceSinceStep < STEP_DISTANCE_PX) return null;
    this.distanceSinceStep %= STEP_DISTANCE_PX;
    return surface;
  }

  reset(): void {
    this.initialized = false;
    this.distanceSinceStep = 0;
  }
}
