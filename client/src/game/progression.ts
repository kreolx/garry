import type { ProgressionSpellChoice, ProgressionState } from '../generated/game';

export const DEFAULT_EXPERIENCE_REQUIRED = 100n;

export interface ExperienceBarView {
  level: number;
  current: bigint;
  required: bigint;
  clampedCurrent: bigint;
  ratio: number;
  percent: number;
  text: string;
  levelText: string;
  ariaLabel: string;
}

export interface ProgressionOfferView {
  offerId: string;
  choices: ProgressionSpellChoice[];
}

export function normalizePlayerLevel(level: number | null | undefined): number {
  if (typeof level !== 'number' || !Number.isFinite(level) || level <= 0) return 0;
  return Math.floor(level);
}

export function formatPlayerLabel(name: string, level: number | null | undefined): string {
  return `${name}, ур. ${normalizePlayerLevel(level)}`;
}

export function getExperienceBarView(
  state: ProgressionState | null | undefined,
  fallbackLevel: number | null | undefined = 0,
): ExperienceBarView {
  const level = normalizePlayerLevel(state ? state.level : fallbackLevel);
  const current = state ? toNonNegativeBigInt(state.experience) : 0n;
  const required = state ? toNonNegativeBigInt(state.experienceRequired) : DEFAULT_EXPERIENCE_REQUIRED;
  const clampedCurrent = required > 0n
    ? (current < 0n ? 0n : current > required ? required : current)
    : 0n;
  const ratio = computeExperienceRatio(clampedCurrent, required);
  const percent = Math.round(ratio * 10_000) / 100;
  const levelText = `ур. ${level}`;
  const text = `${levelText} · ${current.toString()} / ${required.toString()} XP`;
  const ariaLabel = `Опыт персонажа: уровень ${level}, ${current.toString()} из ${required.toString()}`;
  return {
    level,
    current,
    required,
    clampedCurrent,
    ratio,
    percent,
    text,
    levelText,
    ariaLabel,
  };
}

export function getActiveProgressionOffer(
  state: ProgressionState | null | undefined,
): ProgressionOfferView | null {
  if (!state) return null;
  if (!state.offerId) return null;
  if (!Array.isArray(state.spellChoices) || state.spellChoices.length === 0) return null;
  return {
    offerId: state.offerId,
    choices: state.spellChoices,
  };
}

export function hasActiveProgressionOffer(state: ProgressionState | null | undefined): boolean {
  return getActiveProgressionOffer(state) !== null;
}

function toNonNegativeBigInt(value: bigint | number | null | undefined): bigint {
  if (typeof value === 'bigint') {
    return value > 0n ? value : 0n;
  }
  if (typeof value === 'number' && Number.isFinite(value) && value > 0) {
    return BigInt(Math.trunc(value));
  }
  return 0n;
}

function computeExperienceRatio(current: bigint, required: bigint): number {
  if (required <= 0n) return 0;
  if (current <= 0n) return 0;
  if (current >= required) return 1;
  const scale = 1_000_000n;
  const ratio = Number((current * scale) / required) / Number(scale);
  if (!Number.isFinite(ratio)) return 0;
  return Math.min(1, Math.max(0, ratio));
}
