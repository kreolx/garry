import { describe, expect, it } from 'vitest';
import type { ProgressionState, ProgressionSpellChoice } from '../generated/game';
import {
  DEFAULT_EXPERIENCE_REQUIRED,
  formatPlayerLabel,
  getActiveProgressionOffer,
  getExperienceBarView,
  hasActiveProgressionOffer,
  isInDanger,
  normalizePlayerLevel,
  progressionCategoryLabel,
} from './progression';

function choice(spellId: string): ProgressionSpellChoice {
  return {
    spellId,
    name: `Заклинание ${spellId}`,
    description: 'Описание',
    iconKey: `icon_${spellId}`,
    category: 'joke',
  };
}

function state(overrides: Partial<ProgressionState> = {}): ProgressionState {
  return {
    playerId: 'p1',
    level: 0,
    totalExperience: 0n,
    experience: 0n,
    experienceRequired: 100n,
    offerId: '',
    spellChoices: [],
    ...overrides,
  };
}

describe('progression helpers', () => {
  describe('isInDanger', () => {
    const calm = { position: { x: 0, y: 0 }, downed: false, inDuel: false, indoors: false, enemies: [] };
    const enemyAt = (x: number, healthCurrent = 10) => ({ position: { x, y: 0 }, healthCurrent });

    it('is safe without living enemies nearby', () => {
      expect(isInDanger(calm)).toBe(false);
      expect(isInDanger({ ...calm, enemies: [enemyAt(2_000), enemyAt(50, 0)] })).toBe(false);
      expect(isInDanger({ ...calm, indoors: true, enemies: [enemyAt(50)] })).toBe(false);
    });

    it('reports nearby enemies, duels and being downed', () => {
      expect(isInDanger({ ...calm, enemies: [enemyAt(300)] })).toBe(true);
      expect(isInDanger({ ...calm, inDuel: true })).toBe(true);
      expect(isInDanger({ ...calm, downed: true })).toBe(true);
    });
  });

  it('localizes spell categories', () => {
    expect(['joke', 'damage', 'healing', 'protection'].map(progressionCategoryLabel))
      .toEqual(['Шуточное', 'Урон', 'Лечение', 'Защита']);
    expect(progressionCategoryLabel('unknown')).toBe('');
  });

  describe('normalizePlayerLevel', () => {
    it('normalizes missing, invalid and fractional levels to integers starting at zero', () => {
      expect(normalizePlayerLevel(0)).toBe(0);
      expect(normalizePlayerLevel(5)).toBe(5);
      expect(normalizePlayerLevel(2.7)).toBe(2);
      expect(normalizePlayerLevel(-3)).toBe(0);
      expect(normalizePlayerLevel(Number.NaN)).toBe(0);
      expect(normalizePlayerLevel(Number.POSITIVE_INFINITY)).toBe(0);
      expect(normalizePlayerLevel(undefined)).toBe(0);
      expect(normalizePlayerLevel(null)).toBe(0);
    });
  });

  describe('formatPlayerLabel', () => {
    it('formats the exact player label with normalized level', () => {
      expect(formatPlayerLabel('kreol', 0)).toBe('kreol, ур. 0');
      expect(formatPlayerLabel('kreol', undefined)).toBe('kreol, ур. 0');
      expect(formatPlayerLabel('kreol', -1)).toBe('kreol, ур. 0');
      expect(formatPlayerLabel('kreol', 3.9)).toBe('kreol, ур. 3');
    });
  });

  describe('getExperienceBarView', () => {
    it('builds the default level-0 bar 0/100 with zero ratio', () => {
      const view = getExperienceBarView(null, 0);

      expect(view.level).toBe(0);
      expect(view.current).toBe(0n);
      expect(view.required).toBe(DEFAULT_EXPERIENCE_REQUIRED);
      expect(view.required).toBe(100n);
      expect(view.clampedCurrent).toBe(0n);
      expect(view.ratio).toBe(0);
      expect(view.percent).toBe(0);
      expect(view.levelText).toBe('ур. 0');
      expect(view.text).toBe('ур. 0 · 0 / 100 XP');
      expect(view.ariaLabel).toBe('Опыт персонажа: уровень 0, 0 из 100');
    });

    it('renders 50% for half of the required experience', () => {
      const view = getExperienceBarView(state({ experience: 50n }));

      expect(view.current).toBe(50n);
      expect(view.clampedCurrent).toBe(50n);
      expect(view.ratio).toBe(0.5);
      expect(view.percent).toBe(50);
      expect(view.text).toBe('ур. 0 · 50 / 100 XP');
    });

    it('clamps current experience above the requirement to a full bar', () => {
      const view = getExperienceBarView(state({ experience: 150n, experienceRequired: 100n }));

      expect(view.clampedCurrent).toBe(100n);
      expect(view.ratio).toBe(1);
      expect(view.percent).toBe(100);
      // Raw current is preserved for display.
      expect(view.current).toBe(150n);
    });

    it('treats a zero requirement as an empty bar without NaN', () => {
      const view = getExperienceBarView(state({ experience: 40n, experienceRequired: 0n }));

      expect(view.required).toBe(0n);
      expect(view.clampedCurrent).toBe(0n);
      expect(view.ratio).toBe(0);
      expect(view.percent).toBe(0);
      expect(Number.isFinite(view.ratio)).toBe(true);
      expect(view.text).toBe('ур. 0 · 40 / 0 XP');
    });

    it('stays finite for huge bigint values beyond Number.MAX_SAFE_INTEGER', () => {
      const huge = 18_446_744_073_709_551_615n; // 2^64 - 1
      const third = getExperienceBarView(state({ experience: huge / 3n, experienceRequired: huge }));
      expect(Number.isFinite(third.ratio)).toBe(true);
      expect(third.ratio).toBeGreaterThan(0.3);
      expect(third.ratio).toBeLessThan(0.34);
      expect(third.percent).toBeGreaterThan(33);
      expect(third.percent).toBeLessThan(34);

      const full = getExperienceBarView(state({ experience: huge, experienceRequired: huge }));
      expect(full.ratio).toBe(1);
      expect(full.percent).toBe(100);
      expect(Number.isFinite(full.ratio)).toBe(true);
    });

    it('falls back to the provided level when the state carries none', () => {
      const view = getExperienceBarView(undefined, 4);
      expect(view.level).toBe(4);
      expect(view.levelText).toBe('ур. 4');
    });
  });

  describe('getActiveProgressionOffer', () => {
    it('returns the offer view with exactly three choices', () => {
      const choices = [choice('push'), choice('stupefy'), choice('episkey')];
      const offer = getActiveProgressionOffer(state({ offerId: 'offer-1', spellChoices: choices }));

      expect(offer).not.toBeNull();
      expect(offer!.offerId).toBe('offer-1');
      expect(offer!.choices).toHaveLength(3);
      expect(offer!.choices.map((c) => c.spellId)).toEqual(['push', 'stupefy', 'episkey']);
      expect(hasActiveProgressionOffer(state({ offerId: 'offer-1', spellChoices: choices }))).toBe(true);
    });

    it('returns null when the offer id is missing or the choices are cleared', () => {
      expect(getActiveProgressionOffer(null)).toBeNull();
      expect(getActiveProgressionOffer(undefined)).toBeNull();
      expect(getActiveProgressionOffer(state({ offerId: '' }))).toBeNull();
      expect(getActiveProgressionOffer(state({ offerId: 'offer-1', spellChoices: [] }))).toBeNull();

      expect(hasActiveProgressionOffer(null)).toBe(false);
      expect(hasActiveProgressionOffer(state({ offerId: '' }))).toBe(false);
      expect(hasActiveProgressionOffer(state({ offerId: 'offer-1', spellChoices: [] }))).toBe(false);
    });
  });
});
