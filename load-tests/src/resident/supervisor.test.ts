import assert from 'node:assert/strict';
import test from 'node:test';
import type { HeadlessBot } from '../bot.js';
import { defaultConfig, type LoadConfig } from '../config.js';
import { AdaptiveStrategyStore } from './adaptive-store.js';
import type { ResidentAuthProvider } from './auth.js';
import {
  createDefaultStrategyRegistry,
  prepareResidentBaseConfig,
} from './strategy-registry.js';
import { ResidentSupervisor } from './supervisor.js';
import {
  getResidentConfigFields,
  mulberry32,
  setResidentConfigFields,
  type BotBehaviorOutcome,
  type ResidentBot,
  type ResidentBotCreateContext,
} from './types.js';

class FakeBot implements ResidentBot {
  readonly index: number;
  readonly displayName: string;
  readonly districtId: string;
  readonly accountId = '';
  phase = 'active';
  isActive = true;
  isConnected = true;
  isDueling = false;
  x = 0;
  y = 0;
  started = false;
  disposed = false;
  ticks = 0;
  lastConfig?: LoadConfig;
  startError?: Error;

  constructor(private readonly context: ResidentBotCreateContext) {
    this.index = context.index;
    this.displayName = context.identity.displayName;
    this.districtId = context.districtId;
  }

  start(): void {
    this.started = true;
    if (this.startError) throw this.startError;
  }

  tick(_now: number, config: LoadConfig): void {
    this.ticks += 1;
    this.lastConfig = config;
  }

  dispose(): void {
    this.disposed = true;
  }
}

function fakeAuth(botCount: number): ResidentAuthProvider {
  return {
    mode: 'dev',
    identityFor(index: number) {
      const displayName = `Bot_${String(index + 1).padStart(3, '0')}`;
      return { index, key: displayName, displayName };
    },
    authenticatorFor() {
      return undefined;
    },
    describe() {
      return 'fake';
    },
  };
}

function residentConfig(): LoadConfig {
  const config = defaultConfig('custom');
  config.handshakeTimeoutMs = 1_000;
  return config;
}

interface Harness {
  supervisor: ResidentSupervisor;
  contexts: ResidentBotCreateContext[];
  bots: FakeBot[];
  store: AdaptiveStrategyStore;
}

function makeSupervisor(overrides: {
  targetBots?: number;
  rampSec?: number;
  district?: string;
  pinnedStrategy?: string;
  reviewIntervalSec?: number;
  stuckTimeoutMs?: number;
  restartBaseDelayMs?: number;
  restartMaxDelayMs?: number;
  config?: LoadConfig;
  store?: AdaptiveStrategyStore;
  hooks?: (context: ResidentBotCreateContext, bot: FakeBot) => void;
} = {}): Harness {
  const contexts: ResidentBotCreateContext[] = [];
  const bots: FakeBot[] = [];
  const target = overrides.targetBots ?? 1;
  const store = overrides.store ?? new AdaptiveStrategyStore({ rng: mulberry32(42) });
  const supervisor = new ResidentSupervisor({
    config: overrides.config ?? residentConfig(),
    targetBots: target,
    rampSec: overrides.rampSec ?? 0,
    seed: 123,
    inputHz: 10,
    district: overrides.district ?? 'd_0_0',
    auth: fakeAuth(target),
    strategyStore: store,
    registry: createDefaultStrategyRegistry(),
    pinnedStrategy: overrides.pinnedStrategy,
    strategyReviewIntervalSec: overrides.reviewIntervalSec ?? 60,
    metricsLogIntervalSec: 3600,
    autoTimers: false,
    handleSignals: false,
    clock: () => 0,
    logger: () => {},
    stuckTimeoutMs: overrides.stuckTimeoutMs,
    restartBaseDelayMs: overrides.restartBaseDelayMs ?? 1000,
    restartMaxDelayMs: overrides.restartMaxDelayMs ?? 10000,
    botFactory: (context) => {
      contexts.push(context);
      const bot = new FakeBot(context);
      bots.push(bot);
      overrides.hooks?.(context, bot);
      return bot;
    },
  });
  return { supervisor, contexts, bots, store };
}

test('supervisor ramps to target with stable identities and isolated per-bot configs', async () => {
  const input = residentConfig();
  // Caller config attempts outgoing duels; resident clones must still force it off.
  setResidentConfigFields(input, { enableOutgoingDuels: true });
  const harness = makeSupervisor({
    targetBots: 3,
    rampSec: 60,
    config: input,
    pinnedStrategy: 'explore',
  });
  const { supervisor, contexts, bots } = harness;

  await supervisor.start();
  assert.equal(supervisor.getMetrics(0).spawned, 1);
  assert.equal(supervisor.getMetrics(0).scheduledBots, 1);

  await supervisor.maintainNow(30_000);
  assert.equal(supervisor.getMetrics(30_000).scheduledBots, 2);
  assert.equal(supervisor.getMetrics(30_000).spawned, 2);

  await supervisor.maintainNow(60_000);
  const metrics = supervisor.getMetrics(60_000);
  assert.equal(metrics.scheduledBots, 3);
  assert.equal(metrics.spawned, 3);
  assert.equal(metrics.connected, 3);
  assert.equal(metrics.joined, 3);

  assert.equal(bots.length, 3);
  assert.deepEqual(bots.map((b) => b.displayName), ['Bot_001', 'Bot_002', 'Bot_003']);
  assert.ok(bots.every((b) => b.districtId === 'd_0_0'));
  assert.ok(bots.every((b) => b.started));

  assert.notEqual(contexts[0].config, contexts[1].config);
  assert.notEqual(contexts[0].config, input);
  for (const context of contexts) {
    assert.equal(getResidentConfigFields(context.config).enableDuels, true);
    assert.equal(getResidentConfigFields(context.config).enableOutgoingDuels, false);
    assert.equal(getResidentConfigFields(context.config).districtIdOverride, 'd_0_0');
    assert.equal(context.config.enableEconomy, false);
    assert.equal(context.config.enableReconnect, false);
    assert.equal(
      getResidentConfigFields(context.config).botDisplayNames?.[context.index],
      context.identity.displayName,
    );
  }
  // Shared caller config was not mutated by per-bot clones.
  assert.equal(input.enableEconomy, true);
  assert.equal(input.districts, 20);
  assert.equal(getResidentConfigFields(input).enableOutgoingDuels, true);

  await supervisor.stop();
  assert.ok(bots.every((b) => b.disposed));
  assert.ok(supervisor.getMetrics(60_000).disposedBots >= 3);
});

test('supervisor applies non-default district via config override and bot context', async () => {
  const harness = makeSupervisor({
    targetBots: 1,
    rampSec: 0,
    district: 'd_2_1',
    pinnedStrategy: 'duel',
  });
  await harness.supervisor.start();
  assert.equal(harness.contexts.length, 1);
  assert.equal(harness.contexts[0].districtId, 'd_2_1');
  assert.equal(getResidentConfigFields(harness.contexts[0].config).districtIdOverride, 'd_2_1');
  assert.equal(harness.bots[0].districtId, 'd_2_1');
  await harness.supervisor.stop();
});

test('supervisor recreates failed and stuck bots with backoff and disposes replaced instances', async () => {
  const harness = makeSupervisor({
    targetBots: 1,
    restartBaseDelayMs: 1000,
    restartMaxDelayMs: 5000,
    stuckTimeoutMs: 500,
  });
  const { supervisor, bots, contexts } = harness;
  await supervisor.start();
  assert.equal(bots.length, 1);
  const first = bots[0];

  first.phase = 'failed';
  first.isActive = false;
  first.isConnected = false;
  await supervisor.maintainNow(1000);
  assert.equal(first.disposed, true);
  let metrics = supervisor.getMetrics(1000);
  assert.equal(metrics.spawned, 0);
  assert.equal(metrics.restarts, 1);
  assert.equal(metrics.errors, 1);

  await supervisor.maintainNow(1500);
  assert.equal(bots.length, 1, 'backoff must delay immediate replacement');

  await supervisor.maintainNow(3000);
  assert.equal(bots.length, 2);
  assert.equal(bots[1].displayName, first.displayName);
  assert.equal(contexts[1].identity.key, contexts[0].identity.key);
  assert.equal(bots[1].disposed, false);

  // Stuck connected but never active after having been active.
  const second = bots[1];
  second.isActive = false;
  second.isConnected = true;
  second.phase = 'joining';
  await supervisor.maintainNow(3600);
  await supervisor.maintainNow(4200);
  assert.equal(second.disposed, true);
  metrics = supervisor.getMetrics(4200);
  assert.equal(metrics.restarts, 2);

  await supervisor.maintainNow(8000);
  assert.equal(bots.length, 3);
  assert.equal(bots[2].displayName, first.displayName);
  await supervisor.stop();
  assert.equal(bots[2].disposed, true);
});

test('adaptive review applies profiles without breaking active duels or config references', async () => {
  const store = new AdaptiveStrategyStore({ rng: mulberry32(5) });
  const identities = ['Bot_001', 'Bot_002'];
  const actions = ['explore', 'social', 'duel', 'minigame', 'chores'];
  // Equal initial means -> deterministic first strategy 'explore'.
  for (const identity of identities) {
    for (const action of actions) {
      for (let i = 0; i < 10; i += 1) store.recordOutcome(identity, action, 0.5, true);
    }
  }

  const harness = makeSupervisor({
    targetBots: 2,
    rampSec: 0,
    reviewIntervalSec: 1,
    store,
  });
  const { supervisor, contexts, bots } = harness;
  await supervisor.start();
  assert.equal(contexts.length, 2);
  assert.equal(contexts[0].config.enableDoors, true);
  assert.equal(contexts[1].config.enableDoors, true);
  const firstConfigRef = contexts[0].config;

  // Make duel clearly the best action for both identities.
  for (const identity of identities) {
    for (const action of actions) {
      if (action === 'duel') {
        for (let i = 0; i < 30; i += 1) store.recordOutcome(identity, action, 1, true);
      } else {
        for (let i = 0; i < 30; i += 1) store.recordOutcome(identity, action, 0, false);
      }
    }
  }
  await supervisor.maintainNow(1000);
  assert.equal(contexts[0].config, firstConfigRef, 'config object identity must be preserved');
  assert.equal(contexts[0].config.enableDoors, false);
  assert.equal(contexts[1].config.enableDoors, false);
  assert.equal(getResidentConfigFields(contexts[0].config).enableDuels, true);
  assert.equal(getResidentConfigFields(contexts[0].config).enableOutgoingDuels, false);
  assert.equal(getResidentConfigFields(contexts[1].config).enableOutgoingDuels, false);
  assert.equal(supervisor.getMetrics(1000).profileChanges, 2);

  // Reverse preference back to explore, but keep bot 1 in an active duel.
  for (const identity of identities) {
    for (let i = 0; i < 100; i += 1) {
      store.recordOutcome(identity, 'explore', 1, true);
      store.recordOutcome(identity, 'duel', 0, false);
    }
  }
  bots[0].isDueling = true;
  bots[1].isDueling = false;
  await supervisor.maintainNow(2000);
  assert.equal(contexts[0].config.enableDoors, false, 'active duel must not be interrupted');
  assert.equal(contexts[1].config.enableDoors, true);
  assert.equal(supervisor.getMetrics(2000).profileChanges, 3);

  // Once the duel ends, the deferred profile applies on the next maintenance tick.
  bots[0].isDueling = false;
  await supervisor.maintainNow(2100);
  assert.equal(contexts[0].config, firstConfigRef);
  assert.equal(contexts[0].config.enableDoors, true);
  assert.equal(getResidentConfigFields(contexts[0].config).enableOutgoingDuels, false);
  assert.equal(supervisor.getMetrics(2100).profileChanges, 4);
  await supervisor.stop();
});

test('pinned duel strategy is combat-ready/response-only while learning and spell stats stay active', async () => {
  const store = new AdaptiveStrategyStore({ rng: mulberry32(1) });
  const harness = makeSupervisor({
    targetBots: 1,
    pinnedStrategy: 'duel',
    reviewIntervalSec: 1,
    store,
  });
  const { supervisor, contexts, bots, store: usedStore } = harness;
  await supervisor.start();
  assert.equal(usedStore.identityCount, 0);
  assert.equal(contexts[0].config.enableDoors, false);
  assert.equal(getResidentConfigFields(contexts[0].config).enableDuels, true);
  assert.equal(getResidentConfigFields(contexts[0].config).enableOutgoingDuels, false);
  assert.equal(supervisor.getMetrics(0).pinnedStrategy, 'duel');
  assert.deepEqual(supervisor.getMetrics(0).strategies, { duel: 1 });

  const outcome: BotBehaviorOutcome = {
    strategy: 'duel',
    success: true,
    reward: 1,
    reason: 'duel_won',
    metadata: { spellId: 'stupefy' },
  };
  contexts[0].hooks.onBehaviorOutcome?.(
    bots[0] as unknown as HeadlessBot,
    outcome,
  );
  assert.equal(usedStore.getStats('Bot_001', 'duel')?.attempts, 1);
  assert.equal(usedStore.getStats('Bot_001', 'duel.spell.stupefy')?.attempts, 1);

  // Even if learning strongly prefers another strategy, pinned selection wins.
  for (const action of ['explore', 'social', 'minigame', 'chores']) {
    for (let i = 0; i < 20; i += 1) usedStore.recordOutcome('Bot_001', action, 1, true);
  }
  for (let i = 0; i < 20; i += 1) usedStore.recordOutcome('Bot_001', 'duel', 0, false);
  await supervisor.maintainNow(1000);
  assert.equal(contexts[0].config.enableDoors, false);
  assert.equal(supervisor.getMetrics(1000).profileChanges, 0);
  assert.deepEqual(supervisor.getMetrics(1000).strategies, { duel: 1 });
  await supervisor.stop();
});

test('unknown pinned strategy is rejected', () => {
  assert.throws(() => makeSupervisor({ pinnedStrategy: 'not-a-strategy' }), /Unknown pinned strategy/);
});

test('prepareResidentBaseConfig enforces resident safety defaults', () => {
  const config = defaultConfig('custom');
  config.enableEconomy = true;
  config.enableReconnect = true;
  config.handoffSampleRate = 0.4;
  setResidentConfigFields(config, { enableOutgoingDuels: true });
  prepareResidentBaseConfig(config);
  assert.equal(config.enableEconomy, false);
  assert.equal(config.enableReconnect, false);
  assert.equal(config.handoffSampleRate, 0);
  assert.equal(getResidentConfigFields(config).enableDuels, true);
  assert.equal(getResidentConfigFields(config).enableOutgoingDuels, false);
});
