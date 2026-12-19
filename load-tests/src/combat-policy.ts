/**
 * Reusable deterministic combat helpers shared by player duels and future mob/NPC combat.
 * Keep this module free of bot/runtime dependencies so it can be unit-tested in isolation.
 */

export interface Vec2Like {
  x: number;
  y: number;
}

export interface CombatEntityLike extends Vec2Like {
  id?: string;
  entityId?: string;
  playerId?: string;
  interiorId?: string;
  instanceId?: string;
}

export interface CombatSpellLike {
  spellId: string;
  name?: string;
  category?: string;
  learned?: boolean;
  cooldownMs?: number;
  manaCost?: number;
  power?: number;
}

export const MAGIC_MAX_TARGET_DISTANCE_PX = 320;
export const MIN_SPELL_COOLDOWN_MS = 250;
export const DEFAULT_CAST_SAFETY_MARGIN_MS = 0;

export interface CombatBand {
  min: number;
  max: number;
}

/** Preferred duel distance band: far enough to avoid melee, safely below the 320 px spell limit. */
export const DEFAULT_DUEL_BAND: CombatBand = { min: 100, max: 180 };

export type CombatTargetInvalidReason =
  | 'missing_target'
  | 'invalid_position'
  | 'self_target'
  | 'different_interior'
  | 'different_instance'
  | 'out_of_range';

export interface CombatTargetValidation {
  valid: boolean;
  reason?: CombatTargetInvalidReason;
  distance: number;
}

export interface CombatTargetValidationOptions {
  maxDistance?: number;
  requireSameInterior?: boolean;
  requireSameInstance?: boolean;
}

function finiteOr(value: number | undefined, fallback: number): number {
  return typeof value === 'number' && Number.isFinite(value) ? value : fallback;
}

function isValidPosition(position: Vec2Like | null | undefined): position is Vec2Like {
  return !!position
    && typeof position.x === 'number'
    && typeof position.y === 'number'
    && Number.isFinite(position.x)
    && Number.isFinite(position.y);
}

export function isValidTargetPosition(target: Vec2Like | null | undefined): target is Vec2Like {
  return isValidPosition(target);
}

export function distanceBetween(a: Vec2Like, b: Vec2Like): number {
  if (!isValidPosition(a) || !isValidPosition(b)) return Number.NaN;
  const dx = b.x - a.x;
  const dy = b.y - a.y;
  const distance = Math.hypot(dx, dy);
  return Number.isFinite(distance) ? distance : Number.NaN;
}

/**
 * Server-compatible effective cooldown: max(250 ms, cooldownMs / wandSpeed).
 */
export function effectiveSpellCooldownMs(
  cooldownMs: number | undefined,
  wandSpeed = 1,
  minCooldownMs = MIN_SPELL_COOLDOWN_MS,
): number {
  const base = typeof cooldownMs === 'number' && Number.isFinite(cooldownMs) && cooldownMs > 0 ? cooldownMs : 0;
  const speed = typeof wandSpeed === 'number' && Number.isFinite(wandSpeed) && wandSpeed > 0 ? wandSpeed : 1;
  const minimum = typeof minCooldownMs === 'number' && Number.isFinite(minCooldownMs) && minCooldownMs >= 0
    ? minCooldownMs
    : MIN_SPELL_COOLDOWN_MS;
  return Math.max(minimum, base / speed);
}

/**
 * Server-compatible mana cost: max(1, ceil(manaCost * wandMultiplier)).
 * Unknown/undefined cost is treated as zero so generic descriptors without mana remain usable.
 */
export function effectiveSpellManaCost(manaCost: number | undefined, manaCostMultiplier = 1): number {
  if (manaCost === undefined) return 0;
  const base = typeof manaCost === 'number' && Number.isFinite(manaCost) && manaCost > 0 ? manaCost : 0;
  const multiplier = typeof manaCostMultiplier === 'number' && Number.isFinite(manaCostMultiplier) && manaCostMultiplier > 0
    ? manaCostMultiplier
    : 1;
  return Math.max(1, Math.ceil(base * multiplier));
}

function isLearnedDamageSpell(spell: CombatSpellLike, learnedIds?: ReadonlySet<string> | readonly string[]): boolean {
  if (!spell || typeof spell.spellId !== 'string' || spell.spellId.length === 0) return false;
  if (typeof spell.category !== 'string' || spell.category.trim().toLowerCase() !== 'damage') return false;
  if (learnedIds) {
    const has = typeof (learnedIds as ReadonlySet<string>).has === 'function'
      ? (learnedIds as ReadonlySet<string>).has(spell.spellId)
      : (learnedIds as readonly string[]).includes(spell.spellId);
    return has;
  }
  if (typeof spell.learned === 'boolean' && !spell.learned) return false;
  return true;
}

export interface DamageSpellInput<T extends CombatSpellLike> {
  spells: readonly T[];
  learnedIds?: ReadonlySet<string> | readonly string[];
  wandSpeed?: number;
  manaCostMultiplier?: number;
  currentMana?: number;
  nowMs?: number;
  lastCastAtMs?: number;
  cooldownUntilBySpellId?: ReadonlyMap<string, number> | Readonly<Record<string, number>>;
  minCooldownMs?: number;
  safetyMarginMs?: number;
}

function cooldownUntil(spellId: string, source: DamageSpellInput<CombatSpellLike>['cooldownUntilBySpellId']): number | undefined {
  if (!source) return undefined;
  if (typeof (source as ReadonlyMap<string, number>).get === 'function') {
    const value = (source as ReadonlyMap<string, number>).get(spellId);
    return typeof value === 'number' && Number.isFinite(value) ? value : undefined;
  }
  const value = (source as Readonly<Record<string, number>>)[spellId];
  return typeof value === 'number' && Number.isFinite(value) ? value : undefined;
}

export function availableDamageSpells<T extends CombatSpellLike>(input: DamageSpellInput<T>): T[] {
  const now = finiteOr(input.nowMs, Number.NaN);
  const lastCastAt = input.lastCastAtMs !== undefined && Number.isFinite(input.lastCastAtMs)
    ? input.lastCastAtMs
    : undefined;
  const safetyMargin = typeof input.safetyMarginMs === 'number' && Number.isFinite(input.safetyMarginMs) && input.safetyMarginMs >= 0
    ? input.safetyMarginMs
    : DEFAULT_CAST_SAFETY_MARGIN_MS;
  const hasMana = typeof input.currentMana === 'number' && Number.isFinite(input.currentMana);
  const available: T[] = [];

  for (const spell of input.spells) {
    if (!isLearnedDamageSpell(spell, input.learnedIds)) continue;

    const readyUntil = cooldownUntil(spell.spellId, input.cooldownUntilBySpellId);
    if (readyUntil !== undefined) {
      if (Number.isFinite(now) && now < readyUntil) continue;
    } else if (lastCastAt !== undefined && Number.isFinite(now)) {
      const cooldown = effectiveSpellCooldownMs(spell.cooldownMs, input.wandSpeed, input.minCooldownMs);
      if (now - lastCastAt < cooldown + safetyMargin) continue;
    }

    if (hasMana) {
      const cost = effectiveSpellManaCost(spell.manaCost, input.manaCostMultiplier);
      if ((input.currentMana as number) < cost) continue;
    }

    available.push(spell);
  }
  return available;
}

export function selectFallbackDuelSpell<T extends CombatSpellLike>(spells: readonly T[]): T | undefined {
  if (spells.length === 0) return undefined;
  return [...spells].sort((a, b) => {
    const powerDiff = finiteOr(b.power, 0) - finiteOr(a.power, 0);
    if (powerDiff !== 0) return powerDiff;
    const manaDiff = finiteOr(a.manaCost, 0) - finiteOr(b.manaCost, 0);
    if (manaDiff !== 0) return manaDiff;
    const cooldownDiff = finiteOr(a.cooldownMs, 0) - finiteOr(b.cooldownMs, 0);
    if (cooldownDiff !== 0) return cooldownDiff;
    if (a.spellId < b.spellId) return -1;
    if (a.spellId > b.spellId) return 1;
    return 0;
  })[0];
}

export type DuelSpellSelector<T extends CombatSpellLike> = (spells: readonly T[]) => T | undefined;

/**
 * Applies learned/damage/cooldown/mana filtering, then optional custom selection, then deterministic fallback.
 * A custom selector can choose only from the already-filtered list; returning undefined means "do not cast".
 */
export function pickDuelSpell<T extends CombatSpellLike>(
  input: DamageSpellInput<T>,
  customSelector?: DuelSpellSelector<T>,
): T | undefined {
  const available = availableDamageSpells(input);
  if (available.length === 0) return undefined;
  if (customSelector) {
    const selected = customSelector(available);
    if (!selected) return undefined;
    return available.find((spell) => spell.spellId === selected.spellId);
  }
  return selectFallbackDuelSpell(available);
}

function sameEntityIdentity(self: CombatEntityLike, target: CombatEntityLike): boolean {
  const pairs: Array<[string | undefined, string | undefined]> = [
    [self.playerId, target.playerId],
    [self.entityId, target.entityId],
    [self.id, target.id],
  ];
  for (const [a, b] of pairs) {
    if (typeof a === 'string' && a.length > 0 && typeof b === 'string' && b.length > 0 && a === b) {
      return true;
    }
  }
  return false;
}

export function validateCombatTarget(
  self: CombatEntityLike | null | undefined,
  target: CombatEntityLike | null | undefined,
  options: CombatTargetValidationOptions = {},
): CombatTargetValidation {
  if (!target) {
    return { valid: false, reason: 'missing_target', distance: 0 };
  }
  if (!isValidPosition(self) || !isValidPosition(target)) {
    return { valid: false, reason: 'invalid_position', distance: 0 };
  }
  const distance = distanceBetween(self, target);
  if (!Number.isFinite(distance)) {
    return { valid: false, reason: 'invalid_position', distance: 0 };
  }
  if (sameEntityIdentity(self, target)) {
    return { valid: false, reason: 'self_target', distance };
  }
  const requireSameInterior = options.requireSameInterior ?? true;
  if (requireSameInterior
    && typeof self.interiorId === 'string'
    && typeof target.interiorId === 'string'
    && self.interiorId !== target.interiorId) {
    return { valid: false, reason: 'different_interior', distance };
  }
  const requireSameInstance = options.requireSameInstance ?? true;
  if (requireSameInstance
    && typeof self.instanceId === 'string'
    && typeof target.instanceId === 'string'
    && self.instanceId !== target.instanceId) {
    return { valid: false, reason: 'different_instance', distance };
  }
  const maxDistance = options.maxDistance ?? MAGIC_MAX_TARGET_DISTANCE_PX;
  if (typeof maxDistance === 'number' && Number.isFinite(maxDistance) && distance > maxDistance) {
    return { valid: false, reason: 'out_of_range', distance };
  }
  return { valid: true, distance };
}

export function isWithinCastRange(distance: number, maxDistance = MAGIC_MAX_TARGET_DISTANCE_PX): boolean {
  return Number.isFinite(distance)
    && distance >= 0
    && typeof maxDistance === 'number'
    && Number.isFinite(maxDistance)
    && distance <= maxDistance;
}

export type CombatMovementMode = 'approach' | 'retreat' | 'hold' | 'invalid';

export interface CombatMovementDecision {
  mode: CombatMovementMode;
  dx: number;
  dy: number;
  distance: number;
  reason?: CombatTargetInvalidReason | 'in_band';
}

export interface CombatMovementOptions {
  requireSameInterior?: boolean;
  requireSameInstance?: boolean;
  maxDistance?: number;
}

/**
 * Decides movement between a combatant and a target while maintaining [band.min, band.max].
 * Out-of-range targets (beyond spell range) are still approached by default.
 */
export function decideMovementBand(
  self: CombatEntityLike | null | undefined,
  target: CombatEntityLike | null | undefined,
  band: CombatBand = DEFAULT_DUEL_BAND,
  options: CombatMovementOptions = {},
): CombatMovementDecision {
  const validation = validateCombatTarget(self, target, {
    requireSameInterior: options.requireSameInterior,
    requireSameInstance: options.requireSameInstance,
    maxDistance: options.maxDistance ?? Number.POSITIVE_INFINITY,
  });
  if (!validation.valid || !self || !target) {
    return { mode: 'invalid', dx: 0, dy: 0, distance: validation.distance, reason: validation.reason };
  }

  const minDistance = typeof band.min === 'number' && Number.isFinite(band.min)
    ? Math.max(0, band.min)
    : DEFAULT_DUEL_BAND.min;
  const maxDistance = typeof band.max === 'number' && Number.isFinite(band.max)
    ? Math.max(minDistance, band.max)
    : Math.max(minDistance, DEFAULT_DUEL_BAND.max);
  const distance = validation.distance;

  if (distance > maxDistance) {
    return {
      mode: 'approach',
      dx: (target.x - self.x) / distance,
      dy: (target.y - self.y) / distance,
      distance,
      reason: 'in_band',
    };
  }
  if (distance < minDistance) {
    if (distance <= 1e-6) {
      return { mode: 'retreat', dx: -1, dy: 0, distance: 0, reason: 'in_band' };
    }
    return {
      mode: 'retreat',
      dx: (self.x - target.x) / distance,
      dy: (self.y - target.y) / distance,
      distance,
      reason: 'in_band',
    };
  }
  return { mode: 'hold', dx: 0, dy: 0, distance, reason: 'in_band' };
}
