import { describe, expect, it } from 'vitest';
import { ROAD_START_TILE, TILE_SIZE_PX } from '../config';
import { FootstepController, footstepSurfaceAt } from './footsteps';

describe('footstepSurfaceAt', () => {
  it('selects interior floors, stone roads and outdoor snow', () => {
    expect(footstepSurfaceAt(16, 16, 'tavern')).toBe('floor');
    expect(footstepSurfaceAt(ROAD_START_TILE * TILE_SIZE_PX + 16, 16, '')).toBe('stone');
    expect(footstepSurfaceAt(16, 16, '')).toBe('snow');
  });
});

describe('FootstepController', () => {
  it('plays one step per travelled distance instead of one per frame', () => {
    const controller = new FootstepController();
    expect(controller.update({ x: 0, y: 0 }, true, 'snow')).toBeNull();
    expect(controller.update({ x: 24, y: 0 }, true, 'snow')).toBeNull();
    expect(controller.update({ x: 48, y: 0 }, true, 'snow')).toBe('snow');
    expect(controller.update({ x: 48, y: 0 }, true, 'snow')).toBeNull();
    expect(controller.update({ x: 72, y: 0 }, true, 'snow')).toBeNull();
    expect(controller.update({ x: 96, y: 0 }, true, 'snow')).toBe('snow');
  });

  it('resets cadence when movement stops and when the surface changes', () => {
    const controller = new FootstepController();
    controller.update({ x: 0, y: 0 }, true, 'snow');
    controller.update({ x: 40, y: 0 }, true, 'snow');
    expect(controller.update({ x: 40, y: 0 }, false, 'snow')).toBeNull();
    expect(controller.update({ x: 88, y: 0 }, true, 'snow')).toBe('snow');

    const roadX = ROAD_START_TILE * TILE_SIZE_PX + 16;
    expect(controller.update({ x: roadX, y: 16 }, true, 'stone')).toBeNull();
    expect(controller.update({ x: roadX + 48, y: 16 }, true, 'stone')).toBe('stone');
  });

  it('ignores teleports instead of emitting a burst of steps', () => {
    const controller = new FootstepController();
    controller.update({ x: 0, y: 0 }, true, 'snow');
    expect(controller.update({ x: 500, y: 0 }, true, 'snow')).toBeNull();
    expect(controller.update({ x: 547, y: 0 }, true, 'snow')).toBeNull();
    expect(controller.update({ x: 548, y: 0 }, true, 'snow')).toBe('snow');
  });
});
