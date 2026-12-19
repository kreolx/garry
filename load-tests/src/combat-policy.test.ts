import assert from 'node:assert/strict';
import test from 'node:test';
import {
  DEFAULT_DUEL_BAND,
  availableDamageSpells,
  decideMovementBand,
  effectiveSpellCooldownMs,
  effectiveSpellManaCost,
  isWithinCastRange,
  pickDuelSpell,
  selectFallbackDuelSpell,
  validateCombatTarget,
  type CombatSpellLike,
} from './combat-policy.js';

function spell(overrides: Partial<CombatSpellLike> & { spellId: string }): CombatSpellLike {
  return {
    category: 'damage',
    learned: true,
    cooldownMs: 1000,
    manaCost: 10,
    power: 10,
    ...overrides,
  };
}

test('damage spell filtering keeps only learned damage spells and respects learned set', () => {
  const spells = [
    spell({ spellId: 'joke', category: 'joke' }),
    spell({ spellId: 'heal', category: 'healing' }),
    spell({ spellId: 'locked', learned: false }),
    spell({ spellId: 'stupefy', power: 15 }),
  ];
  const filtered = availableDamageSpells({ spells });
  assert.deepEqual(filtered.map((s) => s.spellId), ['stupefy']);

  const byId = availableDamageSpells({
    spells: [
      spell({ spellId: 'a', learned: false }),
      spell({ spellId: 'b', learned: false }),
      spell({ spellId: 'c', category: 'joke', learned: true }),
    ],
    learnedIds: new Set(['a', 'c']),
  });
  assert.deepEqual(byId.map((s) => s.spellId), ['a']);
});

test('spell availability respects global/per-spell cooldowns', () => {
  const spells = [
    spell({ spellId: 'fast', cooldownMs: 1000 }),
    spell({ spellId: 'slow', cooldownMs: 2000 }),
  ];
  assert.deepEqual(
    availableDamageSpells({ spells, nowMs: 999, lastCastAtMs: 0 }).map((s) => s.spellId),
    [],
  );
  assert.deepEqual(
    availableDamageSpells({ spells, nowMs: 1499, lastCastAtMs: 0 }).map((s) => s.spellId),
    ['fast'],
  );
  assert.deepEqual(
    availableDamageSpells({
      spells,
      nowMs: 1000,
      lastCastAtMs: 0,
      wandSpeed: 2,
    }).map((s) => s.spellId),
    ['fast', 'slow'],
  );
  const perSpell = availableDamageSpells({
    spells,
    nowMs: 5000,
    cooldownUntilBySpellId: new Map([['fast', 5500], ['slow', 4000]]),
  });
  assert.deepEqual(perSpell.map((s) => s.spellId), ['slow']);
});

test('effective cooldown mirrors server wand speed and 250ms floor', () => {
  assert.equal(effectiveSpellCooldownMs(1400, 1), 1400);
  assert.ok(Math.abs(effectiveSpellCooldownMs(1400, 1.35) - 1400 / 1.35) < 1e-6);
  assert.equal(effectiveSpellCooldownMs(200, 1), 250);
  assert.equal(effectiveSpellCooldownMs(700, 0), 700);
  assert.equal(effectiveSpellCooldownMs(700, Number.NaN), 700);
  assert.equal(effectiveSpellCooldownMs(Number.NaN, 1), 250);
});

test('mana cost mirrors ceil(manaCost * wand multiplier) and filters unaffordable spells', () => {
  assert.equal(effectiveSpellManaCost(10, 1), 10);
  assert.equal(effectiveSpellManaCost(10, 0.5), 5);
  assert.equal(effectiveSpellManaCost(10, 0.78), 8);
  assert.equal(effectiveSpellManaCost(10, 0), 10);
  assert.equal(effectiveSpellManaCost(undefined), 0);

  const spells = [
    spell({ spellId: 'cheap', manaCost: 10, power: 5 }),
    spell({ spellId: 'costly', manaCost: 20, power: 30 }),
  ];
  // Starter wand multiplier x0.5 -> costs 5 and 10.
  assert.deepEqual(
    availableDamageSpells({
      spells,
      currentMana: 9,
      manaCostMultiplier: 0.5,
    }).map((s) => s.spellId),
    ['cheap'],
  );
  assert.deepEqual(
    availableDamageSpells({
      spells,
      currentMana: 10,
      manaCostMultiplier: 0.5,
    }).map((s) => s.spellId),
    ['cheap', 'costly'],
  );
});

test('selector is deterministic, favors highest power, and respects custom selector contract', () => {
  const spells = [
    spell({ spellId: 'zeta', power: 15, manaCost: 10 }),
    spell({ spellId: 'alpha', power: 15, manaCost: 8 }),
    spell({ spellId: 'omega', power: 30, manaCost: 20 }),
  ];
  assert.equal(selectFallbackDuelSpell(spells)?.spellId, 'omega');
  assert.equal(pickDuelSpell({ spells })?.spellId, 'omega');
  // Same power: cheaper mana wins; tie-break by spellId.
  assert.equal(selectFallbackDuelSpell([spells[0], spells[1]])?.spellId, 'alpha');
  assert.equal(selectFallbackDuelSpell([
    spell({ spellId: 'b', power: 10, manaCost: 5 }),
    spell({ spellId: 'a', power: 10, manaCost: 5 }),
  ])?.spellId, 'a');

  // Custom selector only sees filtered (learned damage, ready, affordable) spells.
  let seen: string[] = [];
  const chosen = pickDuelSpell(
    {
      spells: [
        spell({ spellId: 'joke', category: 'joke', power: 100 }),
        spell({ spellId: 'stupefy', power: 15 }),
      ],
      nowMs: 500,
      lastCastAtMs: 0,
    },
    (available) => {
      seen = available.map((s) => s.spellId);
      return available[0];
    },
  );
  assert.deepEqual(seen, []); // stupefy cooldown 1000 not ready at t=500
  assert.equal(chosen, undefined);

  const custom = pickDuelSpell({ spells }, (available) => {
    seen = available.map((s) => s.spellId);
    return available.find((s) => s.spellId === 'alpha');
  });
  assert.deepEqual(seen, ['zeta', 'alpha', 'omega']);
  assert.equal(custom?.spellId, 'alpha');

  // Returning undefined from custom selector means intentionally skip casting.
  assert.equal(pickDuelSpell({ spells }, () => undefined), undefined);
  // Invalid custom return (unlearned/non-damage) is rejected.
  const invalid = pickDuelSpell(
    { spells: [spell({ spellId: 'stupefy' })] },
    () => spell({ spellId: 'joke', category: 'joke' }),
  );
  assert.equal(invalid, undefined);
});

test('movement band approaches, holds, and retreats with finite normalized vectors', () => {
  const self = { playerId: 'me', interiorId: '', x: 0, y: 0 };
  const far = { playerId: 'other', interiorId: '', x: 500, y: 0 };
  const near = { playerId: 'other', interiorId: '', x: 50, y: 0 };
  const inside = { playerId: 'other', interiorId: '', x: 140, y: 0 };

  const approach = decideMovementBand(self, far, DEFAULT_DUEL_BAND);
  assert.equal(approach.mode, 'approach');
  assert.equal(approach.dx, 1);
  assert.equal(approach.dy, 0);
  assert.equal(approach.distance, 500);

  const retreat = decideMovementBand(self, near, DEFAULT_DUEL_BAND);
  assert.equal(retreat.mode, 'retreat');
  assert.equal(retreat.dx, -1);
  assert.equal(retreat.dy, 0);

  const hold = decideMovementBand(self, inside, DEFAULT_DUEL_BAND);
  assert.equal(hold.mode, 'hold');
  assert.equal(hold.dx, 0);
  assert.equal(hold.dy, 0);

  const diagonal = decideMovementBand(
    { ...self },
    { playerId: 'other', interiorId: '', x: 300, y: 400 },
    { min: 100, max: 180 },
  );
  assert.equal(diagonal.mode, 'approach');
  assert.ok(Math.abs(Math.hypot(diagonal.dx, diagonal.dy) - 1) < 1e-9);

  const overlapping = decideMovementBand(self, { playerId: 'other', interiorId: '', x: 0, y: 0 });
  assert.equal(overlapping.mode, 'retreat');
  assert.ok(Number.isFinite(overlapping.dx) && Number.isFinite(overlapping.dy));
  assert.ok(Math.abs(Math.hypot(overlapping.dx, overlapping.dy) - 1) < 1e-9);
});

test('invalid targets are rejected for missing/invalid positions, self, interior/instance mismatch, and range', () => {
  const self = { playerId: 'me', entityId: 'e1', interiorId: 'int_a', instanceId: 'inst1', x: 100, y: 100 };

  assert.equal(validateCombatTarget(self, null).valid, false);
  assert.equal(validateCombatTarget(self, null).reason, 'missing_target');

  assert.equal(validateCombatTarget(null, { x: 0, y: 0 }).reason, 'invalid_position');
  assert.equal(validateCombatTarget(self, { x: Number.NaN, y: 0 }).reason, 'invalid_position');
  assert.equal(validateCombatTarget(self, { x: 0, y: Number.POSITIVE_INFINITY }).reason, 'invalid_position');

  const selfTarget = validateCombatTarget(self, { playerId: 'me', x: 120, y: 100 });
  assert.equal(selfTarget.valid, false);
  assert.equal(selfTarget.reason, 'self_target');

  const entitySelf = validateCombatTarget(self, { entityId: 'e1', x: 120, y: 100 });
  assert.equal(entitySelf.reason, 'self_target');

  const differentInterior = validateCombatTarget(self, { playerId: 'b', interiorId: 'int_b', x: 120, y: 100 });
  assert.equal(differentInterior.valid, false);
  assert.equal(differentInterior.reason, 'different_interior');

  const differentInstance = validateCombatTarget(self, { playerId: 'b', interiorId: 'int_a', instanceId: 'inst2', x: 120, y: 100 });
  assert.equal(differentInstance.reason, 'different_instance');

  const outOfRange = validateCombatTarget(self, { playerId: 'b', interiorId: 'int_a', instanceId: 'inst1', x: 500, y: 100 });
  assert.equal(outOfRange.valid, false);
  assert.equal(outOfRange.reason, 'out_of_range');
  assert.equal(outOfRange.distance, 400);

  const boundary = validateCombatTarget(self, { playerId: 'b', interiorId: 'int_a', instanceId: 'inst1', x: 420, y: 100 });
  assert.equal(boundary.valid, true);
  assert.equal(boundary.distance, 320);
  assert.equal(isWithinCastRange(320), true);
  assert.equal(isWithinCastRange(320.01), false);
  assert.equal(isWithinCastRange(Number.NaN), false);

  // Movement decision still approaches an out-of-cast-range-but-valid target.
  const farMovement = decideMovementBand(
    self,
    { playerId: 'b', interiorId: 'int_a', instanceId: 'inst1', x: 1000, y: 100 },
  );
  assert.equal(farMovement.mode, 'approach');
  assert.equal(farMovement.dx, 1);

  // Movement rejects invalid/self/mismatched targets with zero finite vectors.
  for (const decision of [
    decideMovementBand(self, null),
    decideMovementBand(self, { x: Number.NaN, y: 0 }),
    decideMovementBand(self, { playerId: 'me', interiorId: 'int_a', instanceId: 'inst1', x: 120, y: 100 }),
    decideMovementBand(self, { playerId: 'b', interiorId: 'int_b', instanceId: 'inst1', x: 120, y: 100 }),
  ]) {
    assert.equal(decision.mode, 'invalid');
    assert.equal(decision.dx, 0);
    assert.equal(decision.dy, 0);
    assert.ok(Number.isFinite(decision.distance));
  }
});
