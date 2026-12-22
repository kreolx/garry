import { describe, expect, it } from 'vitest';
import { isDownedPlayerState } from './survival';

describe('isDownedPlayerState', () => {
  it('returns true for zero health with positive max', () => {
    expect(isDownedPlayerState({ healthCurrent: 0, healthMax: 100 })).toBe(true);
  });

  it('returns true for negative health with positive max', () => {
    expect(isDownedPlayerState({ healthCurrent: -25, healthMax: 100 })).toBe(true);
  });

  it('returns false for positive health', () => {
    expect(isDownedPlayerState({ healthCurrent: 1, healthMax: 100 })).toBe(false);
    expect(isDownedPlayerState({ healthCurrent: 50, healthMax: 100 })).toBe(false);
    expect(isDownedPlayerState({ healthCurrent: 100, healthMax: 100 })).toBe(false);
  });

  it('returns false for null and undefined states', () => {
    expect(isDownedPlayerState(null)).toBe(false);
    expect(isDownedPlayerState(undefined)).toBe(false);
  });

  it('returns false for zero or negative health max', () => {
    expect(isDownedPlayerState({ healthCurrent: 0, healthMax: 0 })).toBe(false);
    expect(isDownedPlayerState({ healthCurrent: -5, healthMax: 0 })).toBe(false);
    expect(isDownedPlayerState({ healthCurrent: 0, healthMax: -10 })).toBe(false);
  });

  it('returns false for NaN health values', () => {
    expect(isDownedPlayerState({ healthCurrent: Number.NaN, healthMax: 100 })).toBe(false);
    expect(isDownedPlayerState({ healthCurrent: 0, healthMax: Number.NaN })).toBe(false);
  });

  it('returns false for infinite health values', () => {
    expect(isDownedPlayerState({ healthCurrent: 0, healthMax: Number.POSITIVE_INFINITY })).toBe(false);
    expect(isDownedPlayerState({ healthCurrent: Number.NEGATIVE_INFINITY, healthMax: 100 })).toBe(false);
    expect(isDownedPlayerState({ healthCurrent: Number.POSITIVE_INFINITY, healthMax: 100 })).toBe(false);
  });
});
