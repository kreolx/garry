import { describe, expect, it } from 'vitest';
import { snapFaceMeta } from './snapView';

describe('snapFaceMeta', () => {
  it('returns Russian labels for known faces', () => {
    expect(snapFaceMeta('dragon').label).toBe('Дракон');
    expect(snapFaceMeta('phoenix').label).toBe('Феникс');
    expect(snapFaceMeta('exploding').label).toBe('Взрыв!');
  });

  it('falls back to a generic Russian label instead of exposing an unknown face id', () => {
    const meta = snapFaceMeta('hippogriff');
    expect(meta.label).toBe('Волшебная карта');
    expect(meta.label).not.toBe('hippogriff');
  });
});
