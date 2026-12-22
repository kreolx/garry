import { describe, expect, it } from 'vitest';
import {
  BROOM_SPEED_DEFINITIONS,
  DEFAULT_BROOM_SPEED_MULTIPLIER,
  getBroomSpeedMultiplier,
} from './brooms';

const EXPECTED_BROOMS: ReadonlyArray<{
  itemId: string;
  priceGalleons: number;
  speedMultiplier: number;
}> = [
  { itemId: 'broom_oak', priceGalleons: 40, speedMultiplier: 1.5 },
  { itemId: 'broom_frost', priceGalleons: 75, speedMultiplier: 1.65 },
  { itemId: 'broom_emerald', priceGalleons: 100, speedMultiplier: 1.8 },
  { itemId: 'broom_nocturne', priceGalleons: 140, speedMultiplier: 2.0 },
  { itemId: 'broom_phoenix', priceGalleons: 200, speedMultiplier: 2.25 },
];

describe('broom speed definitions', () => {
  it('exposes all five brooms with exact prices and multipliers', () => {
    expect(BROOM_SPEED_DEFINITIONS).toHaveLength(EXPECTED_BROOMS.length);

    EXPECTED_BROOMS.forEach((expected, index) => {
      const actual = BROOM_SPEED_DEFINITIONS[index];
      expect(actual.itemId).toBe(expected.itemId);
      expect(actual.priceGalleons).toBe(expected.priceGalleons);
      expect(actual.speedMultiplier).toBeCloseTo(expected.speedMultiplier, 5);
    });
  });

  it('orders definitions by ascending price with strictly increasing speed', () => {
    for (let i = 1; i < BROOM_SPEED_DEFINITIONS.length; i += 1) {
      const previous = BROOM_SPEED_DEFINITIONS[i - 1];
      const current = BROOM_SPEED_DEFINITIONS[i];
      expect(current.priceGalleons).toBeGreaterThan(previous.priceGalleons);
      expect(current.speedMultiplier).toBeGreaterThan(previous.speedMultiplier);
    }
  });

  it('keeps definitions intact when callers sort or mutate their own copies', () => {
    const snapshot = BROOM_SPEED_DEFINITIONS.map((d) => ({ ...d }));
    const sortedCopy = [...BROOM_SPEED_DEFINITIONS].sort((a, b) => b.priceGalleons - a.priceGalleons);
    expect(sortedCopy[0].itemId).toBe('broom_phoenix');
    expect(BROOM_SPEED_DEFINITIONS).toEqual(snapshot);
  });
});

describe('getBroomSpeedMultiplier', () => {
  it('exposes a 1.5 default multiplier', () => {
    expect(DEFAULT_BROOM_SPEED_MULTIPLIER).toBe(1.5);
  });

  it.each(EXPECTED_BROOMS.map((b) => [b.itemId, b.speedMultiplier] as const))(
    'returns exact multiplier for %s',
    (itemId, speedMultiplier) => {
      expect(getBroomSpeedMultiplier(itemId)).toBeCloseTo(speedMultiplier, 5);
    },
  );

  it('accepts short broom names without the broom_ prefix', () => {
    expect(getBroomSpeedMultiplier('oak')).toBeCloseTo(1.5, 5);
    expect(getBroomSpeedMultiplier('frost')).toBeCloseTo(1.65, 5);
    expect(getBroomSpeedMultiplier('emerald')).toBeCloseTo(1.8, 5);
    expect(getBroomSpeedMultiplier('nocturne')).toBeCloseTo(2.0, 5);
    expect(getBroomSpeedMultiplier('phoenix')).toBeCloseTo(2.25, 5);
  });

  it('matches case-insensitively with or without the prefix', () => {
    expect(getBroomSpeedMultiplier('BROOM_FROST')).toBeCloseTo(1.65, 5);
    expect(getBroomSpeedMultiplier('Broom_Phoenix')).toBeCloseTo(2.25, 5);
    expect(getBroomSpeedMultiplier('FROST')).toBeCloseTo(1.65, 5);
    expect(getBroomSpeedMultiplier('Phoenix')).toBeCloseTo(2.25, 5);
  });

  it('falls back to the default for null, empty or unknown ids', () => {
    expect(getBroomSpeedMultiplier(undefined)).toBe(DEFAULT_BROOM_SPEED_MULTIPLIER);
    expect(getBroomSpeedMultiplier(null)).toBe(DEFAULT_BROOM_SPEED_MULTIPLIER);
    expect(getBroomSpeedMultiplier('')).toBe(DEFAULT_BROOM_SPEED_MULTIPLIER);
    expect(getBroomSpeedMultiplier('broom_unknown')).toBe(DEFAULT_BROOM_SPEED_MULTIPLIER);
    expect(getBroomSpeedMultiplier('unknown')).toBe(DEFAULT_BROOM_SPEED_MULTIPLIER);
  });
});
