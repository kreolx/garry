import { describe, expect, it } from 'vitest';
import { TILE_SIZE_PX } from '../config';
import {
  createWorldMapCamera,
  panWorldMapCamera,
  WORLD_MAP_CANVAS_SIZE,
  WORLD_MAP_ZOOM,
  type WorldMapCamera,
  type WorldMapOverview,
} from './worldMapOverview';

// Mirrors DEFAULT_TILE_MIN / DEFAULT_TILE_SIZE in worldMapOverview.ts.
const DEFAULT_TILE_MIN = -512;
const DEFAULT_TILE_SIZE = 1152;

const MAP_CENTER = WORLD_MAP_CANVAS_SIZE / 2;
const HALF_VIEW = WORLD_MAP_CANVAS_SIZE / WORLD_MAP_ZOOM / 2;
const MIN_CAMERA = HALF_VIEW;
const MAX_CAMERA = WORLD_MAP_CANVAS_SIZE - HALF_VIEW;

function defaultTileToBase(tile: number): number {
  return ((tile - DEFAULT_TILE_MIN) / DEFAULT_TILE_SIZE) * WORLD_MAP_CANVAS_SIZE;
}

function makeOverview(overrides: Partial<WorldMapOverview> = {}): WorldMapOverview {
  return {
    version: 1,
    cellTiles: 8,
    tileMin: DEFAULT_TILE_MIN,
    tileSize: DEFAULT_TILE_SIZE,
    buildings: [],
    trees: [],
    ruins: [],
    ...overrides,
  };
}

describe('worldMapOverview camera', () => {
  it('keeps a 512px output canvas with an exact 3x zoom', () => {
    expect(WORLD_MAP_CANVAS_SIZE).toBe(512);
    expect(WORLD_MAP_ZOOM).toBe(3);
  });

  describe('createWorldMapCamera', () => {
    it('falls back to the map center when position is missing', () => {
      expect(createWorldMapCamera(null, null)).toEqual({ x: MAP_CENTER, y: MAP_CENTER });
      expect(createWorldMapCamera(makeOverview(), null)).toEqual({ x: MAP_CENTER, y: MAP_CENTER });
    });

    it('centers on the player using TILE_SIZE_PX and default map metadata', () => {
      const centerTile = DEFAULT_TILE_MIN + DEFAULT_TILE_SIZE / 2;
      const centered = createWorldMapCamera(null, {
        x: centerTile * TILE_SIZE_PX,
        y: centerTile * TILE_SIZE_PX,
      });
      expect(centered.x).toBeCloseTo(MAP_CENTER, 10);
      expect(centered.y).toBeCloseTo(MAP_CENTER, 10);

      const position = {
        x: 128 * TILE_SIZE_PX + TILE_SIZE_PX / 2,
        y: 96 * TILE_SIZE_PX + TILE_SIZE_PX / 4,
      };
      const camera = createWorldMapCamera(makeOverview(), position);
      expect(camera.x).toBeCloseTo(defaultTileToBase(position.x / TILE_SIZE_PX), 10);
      expect(camera.y).toBeCloseTo(defaultTileToBase(position.y / TILE_SIZE_PX), 10);
      expect(camera.x).toBeGreaterThan(MAP_CENTER);
      expect(camera.y).toBeGreaterThan(MAP_CENTER);
    });

    it('uses custom overview tileMin and tileSize when provided', () => {
      const overview = makeOverview({ tileMin: -128, tileSize: 512 });
      const camera = createWorldMapCamera(overview, { x: 0, y: 128 * TILE_SIZE_PX });
      expect(camera.x).toBeCloseTo(((0 - -128) / 512) * WORLD_MAP_CANVAS_SIZE, 10);
      expect(camera.y).toBeCloseTo(MAP_CENTER, 10);
    });

    it('clamps the initial camera at every map edge and corner', () => {
      const far = DEFAULT_TILE_SIZE * TILE_SIZE_PX * 4;
      expect(createWorldMapCamera(null, { x: -far, y: -far })).toEqual({ x: MIN_CAMERA, y: MIN_CAMERA });
      expect(createWorldMapCamera(null, { x: far, y: far })).toEqual({ x: MAX_CAMERA, y: MAX_CAMERA });
      expect(createWorldMapCamera(null, { x: far, y: -far })).toEqual({ x: MAX_CAMERA, y: MIN_CAMERA });
      expect(createWorldMapCamera(null, { x: -far, y: far })).toEqual({ x: MIN_CAMERA, y: MAX_CAMERA });

      const atLeftEdge = createWorldMapCamera(null, {
        x: DEFAULT_TILE_MIN * TILE_SIZE_PX,
        y: 64 * TILE_SIZE_PX,
      });
      expect(atLeftEdge.x).toBe(MIN_CAMERA);

      const atRightEdge = createWorldMapCamera(null, {
        x: (DEFAULT_TILE_MIN + DEFAULT_TILE_SIZE) * TILE_SIZE_PX,
        y: 64 * TILE_SIZE_PX,
      });
      expect(atRightEdge.x).toBe(MAX_CAMERA);

      const atTopEdge = createWorldMapCamera(null, {
        x: 64 * TILE_SIZE_PX,
        y: DEFAULT_TILE_MIN * TILE_SIZE_PX,
      });
      expect(atTopEdge.y).toBe(MIN_CAMERA);

      const atBottomEdge = createWorldMapCamera(null, {
        x: 64 * TILE_SIZE_PX,
        y: (DEFAULT_TILE_MIN + DEFAULT_TILE_SIZE) * TILE_SIZE_PX,
      });
      expect(atBottomEdge.y).toBe(MAX_CAMERA);
    });

    it('falls back to the map center for non-finite player coordinates', () => {
      const invalidPositions = [
        { x: Number.NaN, y: 0 },
        { x: 0, y: Number.NaN },
        { x: Number.POSITIVE_INFINITY, y: 0 },
        { x: 0, y: Number.NEGATIVE_INFINITY },
      ];
      for (const position of invalidPositions) {
        expect(createWorldMapCamera(null, position)).toEqual({ x: MAP_CENTER, y: MAP_CENTER });
        expect(createWorldMapCamera(makeOverview(), position)).toEqual({ x: MAP_CENTER, y: MAP_CENTER });
      }
    });
  });

  describe('panWorldMapCamera', () => {
    it('moves the camera opposite to the drag by delta / zoom without mutating input', () => {
      const start: WorldMapCamera = { x: MAP_CENTER, y: MAP_CENTER };

      const rightDown = panWorldMapCamera(start, 30, 60);
      expect(rightDown.x).toBeCloseTo(MAP_CENTER - 30 / WORLD_MAP_ZOOM, 10);
      expect(rightDown.y).toBeCloseTo(MAP_CENTER - 60 / WORLD_MAP_ZOOM, 10);

      const leftUp = panWorldMapCamera(start, -30, -60);
      expect(leftUp.x).toBeCloseTo(MAP_CENTER + 30 / WORLD_MAP_ZOOM, 10);
      expect(leftUp.y).toBeCloseTo(MAP_CENTER + 60 / WORLD_MAP_ZOOM, 10);

      expect(panWorldMapCamera(start, 0, 0)).toEqual(start);
      expect(start).toEqual({ x: MAP_CENTER, y: MAP_CENTER });
    });

    it('clamps panning at all four edges without overshoot', () => {
      expect(panWorldMapCamera({ x: MIN_CAMERA + 1, y: MAP_CENTER }, 30, 0))
        .toEqual({ x: MIN_CAMERA, y: MAP_CENTER });
      expect(panWorldMapCamera({ x: MAX_CAMERA - 1, y: MAP_CENTER }, -30, 0))
        .toEqual({ x: MAX_CAMERA, y: MAP_CENTER });
      expect(panWorldMapCamera({ x: MAP_CENTER, y: MIN_CAMERA + 1 }, 0, 30))
        .toEqual({ x: MAP_CENTER, y: MIN_CAMERA });
      expect(panWorldMapCamera({ x: MAP_CENTER, y: MAX_CAMERA - 1 }, 0, -30))
        .toEqual({ x: MAP_CENTER, y: MAX_CAMERA });

      expect(panWorldMapCamera({ x: MAP_CENTER, y: MAP_CENTER }, 10_000, 10_000))
        .toEqual({ x: MIN_CAMERA, y: MIN_CAMERA });
      expect(panWorldMapCamera({ x: MAP_CENTER, y: MAP_CENTER }, -10_000, -10_000))
        .toEqual({ x: MAX_CAMERA, y: MAX_CAMERA });
      expect(panWorldMapCamera({ x: MAP_CENTER, y: MAP_CENTER }, 10_000, -10_000))
        .toEqual({ x: MIN_CAMERA, y: MAX_CAMERA });
      expect(panWorldMapCamera({ x: MAP_CENTER, y: MAP_CENTER }, -10_000, 10_000))
        .toEqual({ x: MAX_CAMERA, y: MIN_CAMERA });
    });

    it('treats non-finite deltas as zero and recovers from non-finite camera coordinates', () => {
      const start: WorldMapCamera = { x: MAP_CENTER, y: MAP_CENTER };
      expect(panWorldMapCamera(start, Number.NaN, 30))
        .toEqual({ x: MAP_CENTER, y: MAP_CENTER - 10 });
      expect(panWorldMapCamera(start, 30, Number.POSITIVE_INFINITY))
        .toEqual({ x: MAP_CENTER - 10, y: MAP_CENTER });
      expect(panWorldMapCamera(start, Number.NEGATIVE_INFINITY, Number.NaN))
        .toEqual(start);

      expect(panWorldMapCamera({ x: Number.NaN, y: Number.POSITIVE_INFINITY }, 0, 0))
        .toEqual(start);
      expect(panWorldMapCamera({ x: Number.NaN, y: Number.POSITIVE_INFINITY }, 30, 30))
        .toEqual({ x: MAP_CENTER - 10, y: MAP_CENTER - 10 });
    });
  });
});
