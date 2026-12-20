import type { SpellDescriptor, WandDescriptor } from '../generated/game';

export interface ManaView {
  currentMana: number;
  maxMana: number;
}

/**
 * Локальная оценка манны между серверными обновлениями: сервер регенерирует
 * лениво, поэтому клиент докручивает current на max * regen%/мин за прошедшее
 * время, ограничивая результат нулём и max. Авторитетное значение не трогаем.
 */
export function estimateMana(
  currentMana: number,
  maxMana: number,
  regenerationPercentPerMinute: number,
  elapsedMs: number,
): number {
  if (!Number.isFinite(maxMana) || maxMana <= 0) return 0;
  const current = Number.isFinite(currentMana) ? currentMana : 0;
  const rate = Number.isFinite(regenerationPercentPerMinute) ? Math.max(0, regenerationPercentPerMinute) : 0;
  const elapsedMinutes = Number.isFinite(elapsedMs) ? Math.max(0, elapsedMs) / 60_000 : 0;
  const estimate = current + maxMana * (rate / 100) * elapsedMinutes;
  return Math.min(maxMana, Math.max(0, estimate));
}

/**
 * Фактическая стоимость заклинания с активной палочкой: ceil от произведения,
 * но не меньше 1. Палочка без множителя (0) считается нейтральной (×1).
 */
export function spellManaCost(
  spell: Pick<SpellDescriptor, 'manaCost'>,
  wand: Pick<WandDescriptor, 'manaCostMultiplier'> | null,
): number {
  const base = Number.isFinite(spell.manaCost) ? Math.max(0, spell.manaCost) : 0;
  const multiplier = wand && Number.isFinite(wand.manaCostMultiplier) && wand.manaCostMultiplier > 0
    ? wand.manaCostMultiplier
    : 1;
  if (base === 0) return 0;
  return Math.max(1, Math.ceil(base * multiplier));
}
