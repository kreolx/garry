import { describe, expect, it, vi } from 'vitest';

// Node test environment has no `window`; the pure helper does not touch Phaser.
vi.mock('phaser', () => ({ default: {} }));

import { computeScreenSpaceTransform } from './twilightAtmosphere';

function screenBounds(
  transform: ReturnType<typeof computeScreenSpaceTransform>,
  originX: number,
  originY: number,
): { left: number; top: number; right: number; bottom: number; width: number; height: number } {
  const { viewportWidth, viewportHeight, zoom, x, y, displayWidth, displayHeight } = transform;
  const originPxX = originX * viewportWidth;
  const originPxY = originY * viewportHeight;
  const left = originPxX + zoom * (x - originPxX);
  const top = originPxY + zoom * (y - originPxY);
  const right = originPxX + zoom * (x + displayWidth - originPxX);
  const bottom = originPxY + zoom * (y + displayHeight - originPxY);
  return { left, top, right, bottom, width: right - left, height: bottom - top };
}

describe('computeScreenSpaceTransform', () => {
  it('covers the mobile 844x390 viewport at z=0.72 with origin 0.5', () => {
    const transform = computeScreenSpaceTransform(844, 390, 0.72);
    expect(transform.viewportWidth).toBe(844);
    expect(transform.viewportHeight).toBe(390);
    expect(transform.zoom).toBe(0.72);
    expect(transform.x).toBeCloseTo(422 - 422 / 0.72, 8);
    expect(transform.y).toBeCloseTo(195 - 195 / 0.72, 8);
    expect(transform.displayWidth).toBeCloseTo(844 / 0.72, 8);
    expect(transform.displayHeight).toBeCloseTo(390 / 0.72, 8);
    expect(transform.scale).toBeCloseTo(1 / 0.72, 8);

    const bounds = screenBounds(transform, 0.5, 0.5);
    expect(bounds.left).toBeCloseTo(0, 8);
    expect(bounds.top).toBeCloseTo(0, 8);
    expect(bounds.right).toBeCloseTo(844, 8);
    expect(bounds.bottom).toBeCloseTo(390, 8);
  });

  it('covers a zoomed-in desktop viewport at z=1.2', () => {
    const transform = computeScreenSpaceTransform(1920, 1080, 1.2);
    expect(transform.x).toBeCloseTo(960 - 960 / 1.2, 8);
    expect(transform.y).toBeCloseTo(540 - 540 / 1.2, 8);
    expect(transform.displayWidth).toBeCloseTo(1600, 8);
    expect(transform.displayHeight).toBeCloseTo(900, 8);
    expect(transform.scale).toBeCloseTo(1 / 1.2, 8);

    const bounds = screenBounds(transform, 0.5, 0.5);
    expect(bounds.left).toBeCloseTo(0, 8);
    expect(bounds.top).toBeCloseTo(0, 8);
    expect(bounds.right).toBeCloseTo(1920, 8);
    expect(bounds.bottom).toBeCloseTo(1080, 8);
  });

  it('is an identity-sized, zero-offset transform at z=1', () => {
    const transform = computeScreenSpaceTransform(800, 600, 1);
    expect(transform.x).toBe(0);
    expect(transform.y).toBe(0);
    expect(transform.displayWidth).toBe(800);
    expect(transform.displayHeight).toBe(600);
    expect(transform.scale).toBe(1);

    const bounds = screenBounds(transform, 0.5, 0.5);
    expect(bounds).toMatchObject({ left: 0, top: 0, right: 800, bottom: 600 });
  });

  it('supports arbitrary camera origins and non-default viewports', () => {
    const transform = computeScreenSpaceTransform(1000, 500, 2, 0, 1);
    // originX=0 -> originPx=0, originY=1 -> originPx=500
    expect(transform.x).toBe(0);
    expect(transform.y).toBe(500 - 500 / 2);
    expect(transform.displayWidth).toBe(500);
    expect(transform.displayHeight).toBe(250);
    expect(transform.scale).toBe(0.5);

    const bounds = screenBounds(transform, 0, 1);
    expect(bounds.left).toBeCloseTo(0, 8);
    expect(bounds.top).toBeCloseTo(0, 8);
    expect(bounds.right).toBeCloseTo(1000, 8);
    expect(bounds.bottom).toBeCloseTo(500, 8);
  });

  it('scales fog dimensions by 1/z so zoom restores the viewport size', () => {
    const transform = computeScreenSpaceTransform(844, 390, 0.72);
    // Fog TileSprite sized to viewport and scaled uniformly by transform.scale.
    const fogScreenWidth = transform.viewportWidth * transform.scale * transform.zoom;
    const fogScreenHeight = transform.viewportHeight * transform.scale * transform.zoom;
    expect(fogScreenWidth).toBeCloseTo(844, 8);
    expect(fogScreenHeight).toBeCloseTo(390, 8);
  });

  it('falls back to zoom 1 for invalid, zero or negative zoom and invalid sizes', () => {
    for (const zoom of [0, -1, Number.NaN, Number.POSITIVE_INFINITY, Number.NEGATIVE_INFINITY]) {
      const transform = computeScreenSpaceTransform(844, 390, zoom);
      expect(transform.zoom).toBe(1);
      expect(transform.x).toBe(0);
      expect(transform.y).toBe(0);
      expect(transform.displayWidth).toBe(844);
      expect(transform.displayHeight).toBe(390);
      expect(transform.scale).toBe(1);
    }

    const invalidSize = computeScreenSpaceTransform(Number.NaN, 0, 0.72);
    expect(invalidSize.viewportWidth).toBe(1);
    expect(invalidSize.viewportHeight).toBe(1);
    expect(invalidSize.zoom).toBe(0.72);
  });
});
