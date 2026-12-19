import assert from 'node:assert/strict';
import { mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import test from 'node:test';
import type { SpellDescriptor } from '../generated/game.js';
import {
  AdaptiveStrategyStore,
  createDuelSpellSelector,
  DUEL_SPELL_KEY_PREFIX,
} from './adaptive-store.js';
import { mulberry32 } from './types.js';

function tempDir(): string {
  return mkdtempSync(path.join(os.tmpdir(), 'resident-store-'));
}

function spell(spellId: string): SpellDescriptor {
  return { spellId } as unknown as SpellDescriptor;
}

test('adaptive store explores untried strategies, then selects the highest reward', () => {
  const store = new AdaptiveStrategyStore({ rng: mulberry32(123) });
  const actions = ['explore', 'social', 'duel', 'minigame', 'chores'];
  const seen = new Set<string>();
  for (let i = 0; i < actions.length; i += 1) {
    const selected = store.select('Bot_001', actions);
    assert.ok(selected);
    assert.ok(actions.includes(selected));
    seen.add(selected);
    store.recordOutcome('Bot_001', selected, i % 2);
  }
  assert.deepEqual([...seen].sort(), [...actions].sort());

  // Untried candidates are preferred over tried ones.
  store.recordOutcome('Bot_002', 'a', 1);
  assert.equal(store.select('Bot_002', ['a', 'b']), 'b');

  // With all actions tried, UCB exploits the clearly better action.
  for (let i = 0; i < 12; i += 1) {
    store.recordOutcome('Bot_003', 'explore', 1, true);
    store.recordOutcome('Bot_003', 'duel', 0, false);
  }
  assert.equal(store.select('Bot_003', ['duel', 'explore']), 'explore');
});

test('adaptive store clamps rewards and tracks success/failure statistics', () => {
  const store = new AdaptiveStrategyStore();
  let stats = store.recordOutcome('Bot_001', 'duel', 999, true)!;
  assert.equal(stats.attempts, 1);
  assert.equal(stats.successes, 1);
  assert.equal(stats.failures, 0);
  assert.equal(stats.meanReward, 1);
  assert.equal(stats.lastReward, 1);

  stats = store.recordOutcome('Bot_001', 'duel', -999, false)!;
  assert.equal(stats.attempts, 2);
  assert.equal(stats.successes, 1);
  assert.equal(stats.failures, 1);
  assert.equal(stats.meanReward, 0.5);

  stats = store.recordOutcome('Bot_001', 'duel', Number.NaN, false)!;
  assert.ok(Number.isFinite(stats.meanReward));
  assert.equal(stats.lastReward, 0);
  assert.equal(stats.attempts, 3);
});

test('adaptive store records per-spell keys from behavior outcomes and selects spells', () => {
  const store = new AdaptiveStrategyStore();
  store.recordBehaviorOutcome('Bot_001', {
    strategy: 'duel',
    success: true,
    reward: 1,
    reason: 'duel_won',
    metadata: { spellId: 'stupefy' },
  });
  assert.equal(store.getStats('Bot_001', 'duel')?.attempts, 1);
  assert.equal(store.getStats('Bot_001', `${DUEL_SPELL_KEY_PREFIX}stupefy`)?.attempts, 1);

  for (let i = 0; i < 8; i += 1) {
    store.recordOutcome('Bot_001', `${DUEL_SPELL_KEY_PREFIX}stupefy`, 1, true);
    store.recordOutcome('Bot_001', `${DUEL_SPELL_KEY_PREFIX}expelliarmus`, 0, false);
  }
  const selector = createDuelSpellSelector(store);
  const chosen = selector(
    { displayName: 'Bot_001', index: 0 },
    [spell('expelliarmus'), spell('stupefy')],
  );
  assert.equal(chosen?.spellId, 'stupefy');
});

test('adaptive store persists atomically across restarts via serialized flush', async () => {
  const dir = tempDir();
  const file = path.join(dir, 'learning.json');
  try {
    const store = new AdaptiveStrategyStore({
      filePath: file,
      autoSaveMs: 60_000,
      rng: mulberry32(7),
      now: () => 1_700_000_000_000,
    });
    for (let i = 0; i < 10; i += 1) store.recordOutcome('Bot_001', 'duel', 1, true);
    for (let i = 0; i < 10; i += 1) store.recordOutcome('Bot_001', 'chores', 0, false);
    store.recordBehaviorOutcome('Bot_001', {
      strategy: 'duel',
      success: true,
      reward: 1,
      reason: 'won',
      metadata: { spellId: 'stupefy' },
    });
    await Promise.all([store.flush(), store.flush()]);

    const files = readdirSync(dir);
    assert.deepEqual(files, ['learning.json']);
    const parsed = JSON.parse(readFileSync(file, 'utf8'));
    assert.equal(parsed.version, 1);
    assert.equal(parsed.bots.Bot_001.strategies.duel.attempts, 11);

    const restored = new AdaptiveStrategyStore({
      filePath: file,
      autoSaveMs: 60_000,
      rng: mulberry32(9),
    });
    assert.equal(restored.getStats('Bot_001', 'duel')?.attempts, 11);
    assert.equal(restored.getStats('Bot_001', 'duel')?.meanReward, 1);
    assert.equal(restored.getStats('Bot_001', 'chores')?.attempts, 10);
    assert.equal(restored.getStats('Bot_001', 'duel.spell.stupefy')?.attempts, 1);
    assert.equal(restored.select('Bot_001', ['chores', 'duel']), 'duel');
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test('adaptive store recovers gracefully from missing, corrupt and invalid files', async () => {
  const dir = tempDir();
  try {
    const missing = new AdaptiveStrategyStore({
      filePath: path.join(dir, 'missing.json'),
      autoSaveMs: 60_000,
    });
    assert.equal(missing.identityCount, 0);

    const corruptPath = path.join(dir, 'corrupt.json');
    writeFileSync(corruptPath, '{not valid json', 'utf8');
    const warnings: string[] = [];
    const corrupt = new AdaptiveStrategyStore({
      filePath: corruptPath,
      autoSaveMs: 60_000,
      onWarning: (msg) => warnings.push(msg),
    });
    assert.equal(corrupt.identityCount, 0);
    assert.equal(warnings.length, 1);
    corrupt.recordOutcome('Bot_001', 'duel', 1);
    await corrupt.flush();
    assert.equal(JSON.parse(readFileSync(corruptPath, 'utf8')).version, 1);

    const invalidPath = path.join(dir, 'invalid.json');
    writeFileSync(invalidPath, JSON.stringify({
      version: 1,
      bots: {
        Bot_001: {
          strategies: {
            duel: { attempts: 'bad', meanReward: 1 },
            explore: { attempts: 4, successes: 2, failures: 2, totalReward: 2, lastUpdated: 123 },
          },
        },
        __proto__: { strategies: { duel: { attempts: 2 } } },
      },
    }), 'utf8');
    const invalidWarnings: string[] = [];
    const partial = new AdaptiveStrategyStore({
      filePath: invalidPath,
      autoSaveMs: 60_000,
      onWarning: (msg) => invalidWarnings.push(msg),
    });
    assert.equal(partial.getStats('Bot_001', 'duel'), undefined);
    assert.equal(partial.getStats('Bot_001', 'explore')?.attempts, 4);
    assert.ok(invalidWarnings.some((w) => w.includes('invalid')));

    // Unsupported version starts fresh and never throws.
    const unsupportedPath = path.join(dir, 'unsupported.json');
    writeFileSync(unsupportedPath, JSON.stringify({ version: 99, bots: {} }), 'utf8');
    const unsupported = new AdaptiveStrategyStore({
      filePath: unsupportedPath,
      autoSaveMs: 60_000,
      onWarning: () => {},
    });
    assert.equal(unsupported.identityCount, 0);
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});
