import assert from 'node:assert/strict';
import test from 'node:test';
import type { HeadlessBot } from '../bot.js';
import { defaultConfig, type LoadConfig } from '../config.js';
import { AdaptiveStrategyStore } from './adaptive-store.js';
import type { ResidentAuthProvider } from './auth.js';
import type { HumanPlayersProvider } from './population.js';
import { createDefaultStrategyRegistry } from './strategy-registry.js';
import { ResidentSupervisor } from './supervisor.js';
import {
  getResidentConfigFields,
  mulberry32,
  type ResidentBot,
  type ResidentBotCreateContext,
  type ResidentPresence,
} from './types.js';

class PresenceFakeBot implements ResidentBot {
  readonly index: number;
  readonly displayName: string;
  readonly districtId: string;
  readonly accountId: string;
  readonly playerId: string;
  phase = 'active';
  isActive = true;
  isConnected = true;
  isDueling = false;
  started = false;
  disposed = false;
  ticks = 0;
  lastConfig?: LoadConfig;
  readonly presence: ResidentPresence;

  constructor(context: ResidentBotCreateContext) {
    this.index = context.index;
    this.displayName = context.identity.displayName;
    this.districtId = context.districtId;
    this.accountId = `acc-${context.index + 1}`;
    this.playerId = `player-${context.index + 1}`;
    this.presence = {
      playerId: this.playerId,
      instanceId: 'inst-1',
      x: 0,
      y: 0,
      interiorId: '',
      visiblePlayerIds: [],
      visibleHumanIds: [],
      followingPlayerId: null,
      lastHumanInteractionAt: null,
      lastHumanInteractionKind: '',
    };
  }

  start(): void {
    this.started = true;
  }

  tick(_now: number, config: LoadConfig): void {
    this.ticks += 1;
    this.lastConfig = config;
  }

  dispose(): void {
    this.disposed = true;
  }

  getResidentPresence(): ResidentPresence {
    return this.presence;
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
  bots: PresenceFakeBot[];
  providerCalls: Array<readonly string[]>;
  setHumanPlayers: (value: number | null | undefined | Error) => void;
}

function makeHarness(options: {
  maxBots: number;
  provider?: HumanPlayersProvider;
  recentInteractionSec?: number;
  scaleDownDebounceSec?: number;
  seed?: number;
  initiallyInactive?: boolean;
  onBotCreated?: (bot: PresenceFakeBot, context: ResidentBotCreateContext) => void;
}): Harness {
  let human: number | null | undefined | Error = 0;
  const contexts: ResidentBotCreateContext[] = [];
  const bots: PresenceFakeBot[] = [];
  const providerCalls: Array<readonly string[]> = [];
  const humanPlayersProvider: HumanPlayersProvider = options.provider
    ?? ((botPlayerIds) => {
      providerCalls.push(botPlayerIds);
      if (human instanceof Error) throw human;
      if (typeof human === 'number') {
        return {
          humanPlayers: human,
          activePlayers: human + options.maxBots,
          syntheticPlayers: options.maxBots,
        };
      }
      return human;
    });
  const supervisor = new ResidentSupervisor({
    config: residentConfig(),
    maxBots: options.maxBots,
    humanPlayersProvider,
    populationPollIntervalSec: 0.001,
    rampSec: 0,
    seed: options.seed ?? 123,
    inputHz: 10,
    district: 'd_0_0',
    auth: fakeAuth(options.maxBots),
    strategyStore: new AdaptiveStrategyStore({ rng: mulberry32(42) }),
    registry: createDefaultStrategyRegistry(),
    recentHumanInteractionSec: options.recentInteractionSec ?? 60,
    scaleDownDebounceSec: options.scaleDownDebounceSec ?? 0,
    strategyReviewIntervalSec: 60,
    metricsLogIntervalSec: 3600,
    autoTimers: false,
    handleSignals: false,
    clock: () => 0,
    logger: () => {},
    botFactory: (context) => {
      contexts.push(context);
      const bot = new PresenceFakeBot(context);
      if (options.initiallyInactive) {
        bot.isActive = false;
        bot.isConnected = false;
        bot.phase = 'joining';
      }
      options.onBotCreated?.(bot, context);
      bots.push(bot);
      return bot;
    },
  });
  return {
    supervisor,
    contexts,
    bots,
    providerCalls,
    setHumanPlayers: (value) => {
      human = value;
    },
  };
}

test('10 bots + 1 human => desired 9 and exactly one prune; human leave => desired 10 without ghost churn', async () => {
  const harness = makeHarness({ maxBots: 10 });
  const { supervisor, bots } = harness;
  await supervisor.start();
  assert.equal(bots.length, 10);
  assert.equal(supervisor.getMetrics(0).desiredBots, 10);
  assert.equal(supervisor.getMetrics(0).humanPlayers, 0);

  // One human joins: exact direct count yields desired 9.
  harness.setHumanPlayers(1);
  await supervisor.maintainNow(2_000);
  let metrics = supervisor.getMetrics(2_000);
  assert.equal(metrics.humanPlayers, 1);
  assert.equal(metrics.desiredBots, 9);
  assert.equal(metrics.joined, 9);
  assert.equal(metrics.disposedBots, 1, 'exactly one prune');
  assert.equal(metrics.pendingDepartures, 1, 'pending tracked for diagnostics only');
  assert.equal(metrics.presenceActivePlayers, 11);
  assert.equal(metrics.presenceSyntheticPlayers, 10);
  const disposedBot = bots.find((bot) => bot.disposed);
  assert.ok(disposedBot);

  // Server presence still reports the same human; the grace ghost bot is
  // synthetic and never changes humanPlayers or triggers another prune.
  await supervisor.maintainNow(4_000);
  metrics = supervisor.getMetrics(4_000);
  assert.equal(metrics.humanPlayers, 1);
  assert.equal(metrics.desiredBots, 9);
  assert.equal(metrics.joined, 9);
  assert.equal(metrics.disposedBots, 1, 'no cascade removal while ghost lingers');
  assert.equal(supervisor.getMetrics(4_000).restarts, 0);

  // Human leaves while the removed bot ghost is still active on the server.
  // Direct human count restores desired=10 immediately; pending ghosts do not
  // block scale-up and do not cause churn.
  harness.setHumanPlayers(0);
  await supervisor.maintainNow(6_000);
  metrics = supervisor.getMetrics(6_000);
  assert.equal(metrics.humanPlayers, 0);
  assert.equal(metrics.desiredBots, 10);
  assert.equal(metrics.joined, 10, 'replacement launches immediately despite pending ghost');
  assert.equal(metrics.spawned, 10);
  assert.equal(metrics.pendingDepartures, 0, 'same-ID reattach clears diagnostic pending');
  assert.equal(metrics.disposedBots, 1);
  assert.equal(bots.length, 11);
  assert.equal(bots[10].displayName, disposedBot.displayName, 'stable slot identity reused');
  assert.equal(bots[10].disposed, false);

  // Later polls stay stable: no ghost churn or extra launches.
  await supervisor.maintainNow(8_000);
  metrics = supervisor.getMetrics(8_000);
  assert.equal(metrics.desiredBots, 10);
  assert.equal(metrics.joined, 10);
  assert.equal(metrics.spawned, 10);
  assert.equal(metrics.disposedBots, 1);
  assert.equal(metrics.pendingDepartures, 0);

  // Diagnostic pending TTL expiry later does not change population either.
  await supervisor.maintainNow(40_000);
  metrics = supervisor.getMetrics(40_000);
  assert.equal(metrics.desiredBots, 10);
  assert.equal(metrics.joined, 10);
  assert.equal(metrics.spawned, 10);
  assert.equal(metrics.disposedBots, 1);
  assert.equal(metrics.pendingDepartures, 0);
  await supervisor.stop();
});

test('multiple humans update desired proportionally and recover after transient failure', async () => {
  const harness = makeHarness({ maxBots: 4 });
  const { supervisor, bots } = harness;
  await supervisor.start();
  assert.equal(bots.length, 4);

  harness.setHumanPlayers(2);
  await supervisor.maintainNow(2_000);
  let metrics = supervisor.getMetrics(2_000);
  assert.equal(metrics.humanPlayers, 2);
  assert.equal(metrics.desiredBots, 2);
  assert.equal(metrics.joined, 2);
  assert.equal(metrics.disposedBots, 2);

  harness.setHumanPlayers(3);
  await supervisor.maintainNow(4_000);
  metrics = supervisor.getMetrics(4_000);
  assert.equal(metrics.humanPlayers, 3);
  assert.equal(metrics.desiredBots, 1);
  assert.equal(metrics.joined, 1);
  assert.equal(metrics.disposedBots, 3);

  // Transient failure keeps last good pose (human=3, desired=1), no churn.
  harness.setHumanPlayers(null);
  await supervisor.maintainNow(6_000);
  metrics = supervisor.getMetrics(6_000);
  assert.equal(metrics.humanPlayers, 3);
  assert.equal(metrics.desiredBots, 1);
  assert.equal(metrics.joined, 1);
  assert.equal(metrics.disposedBots, 3);
  assert.equal(metrics.restarts, 0);
  assert.equal(metrics.errors, 0);
  assert.ok(metrics.populationFailures >= 1);

  // Thrown provider error is also failure-safe.
  harness.setHumanPlayers(new Error('presence API timeout'));
  await supervisor.maintainNow(8_000);
  metrics = supervisor.getMetrics(8_000);
  assert.equal(metrics.humanPlayers, 3);
  assert.equal(metrics.desiredBots, 1);
  assert.ok(metrics.populationFailures >= 2);

  // Recovery from exact human count restores population.
  harness.setHumanPlayers(0);
  await supervisor.maintainNow(10_000);
  metrics = supervisor.getMetrics(10_000);
  assert.equal(metrics.humanPlayers, 0);
  assert.equal(metrics.desiredBots, 4);
  assert.equal(metrics.joined, 4);
  assert.equal(metrics.spawned, 4);
  assert.equal(metrics.populationFailures, 0);
  await supervisor.stop();
});

test('removal priority preserves active duels and orders inactive before recent', async () => {
  const harness = makeHarness({ maxBots: 3 });
  const { supervisor, bots } = harness;
  await supervisor.start();
  for (const bot of bots) {
    bot.presence.visibleHumanIds = ['h1'];
  }
  bots[0].isDueling = true;
  bots[0].presence.lastHumanInteractionAt = 99_000;
  bots[1].presence.lastHumanInteractionAt = 0;
  bots[2].presence.lastHumanInteractionAt = 99_000;

  harness.setHumanPlayers(1);
  await supervisor.maintainNow(100_000);
  const metrics = supervisor.getMetrics(100_000);
  assert.equal(metrics.humanPlayers, 1);
  assert.equal(metrics.removalsByReason.inactive_human, 1);
  assert.equal(bots[1].disposed, true);
  assert.equal(bots[0].disposed, false, 'active duel preserved while alternative exists');
  assert.equal(bots[2].disposed, false);
  await supervisor.stop();
});

test('multi-instance visibility uses each bot local presence snapshot', async () => {
  const harness = makeHarness({ maxBots: 3 });
  const { supervisor, bots } = harness;
  await supervisor.start();
  bots[0].presence.instanceId = 'inst-a';
  bots[0].presence.visibleHumanIds = ['h1'];
  bots[0].presence.lastHumanInteractionAt = 1_000;
  bots[1].presence.instanceId = 'inst-a';
  bots[1].presence.visibleHumanIds = ['h1'];
  bots[1].presence.lastHumanInteractionAt = 1_000;
  bots[2].presence.instanceId = 'inst-b';
  bots[2].presence.visibleHumanIds = [];
  bots[2].presence.lastHumanInteractionAt = 1_000;

  harness.setHumanPlayers(1);
  await supervisor.maintainNow(2_000);
  const metrics = supervisor.getMetrics(2_000);
  assert.equal(bots[2].disposed, true, 'bot in another instance sees no human and is pruned');
  assert.equal(bots[0].disposed, false);
  assert.equal(bots[1].disposed, false);
  assert.equal(metrics.removalsByReason.invisible, 1);
  await supervisor.stop();
});

test('supervisor passes dynamic known-bot predicate, current bot IDs, and reports follow/visibility metrics', async () => {
  const harness = makeHarness({ maxBots: 2 });
  const { supervisor, contexts, bots, providerCalls } = harness;
  await supervisor.start();
  assert.equal(contexts.length, 2);
  const predicate = contexts[0].isSyntheticPlayer;
  assert.equal(typeof predicate, 'function');
  assert.equal(predicate?.('player-1'), true);
  assert.equal(predicate?.('player-2'), true);
  assert.equal(predicate?.('human-999'), false);
  assert.equal(contexts[1].isSyntheticPlayer?.('player-1'), true, 'shared dynamic predicate');
  assert.ok(supervisor.getKnownBotIds().has('player-1'));

  await supervisor.maintainNow(2_000);
  const lastIds = providerCalls[providerCalls.length - 1] ?? [];
  assert.ok(lastIds.includes('player-1'));
  assert.ok(lastIds.includes('player-2'));

  bots[0].presence.visibleHumanIds = ['h1'];
  bots[0].presence.followingPlayerId = 'h1';
  bots[1].presence.visibleHumanIds = [];
  bots[1].presence.followingPlayerId = null;
  const metrics = supervisor.getMetrics(2_000);
  assert.equal(metrics.visibleBots, 1);
  assert.equal(metrics.invisibleBots, 1);
  assert.equal(metrics.followBots, 1);

  for (const context of contexts) {
    const fields = getResidentConfigFields(context.config);
    assert.equal(fields.enablePlayerFollow, true);
    assert.ok((fields.playerFollowChance ?? 0) > 0);
    assert.ok((fields.playerFollowDurationSec?.min ?? 0) > 0);
    assert.ok((fields.playerFollowDurationSec?.max ?? 0) >= (fields.playerFollowDurationSec?.min ?? 0));
    assert.ok((fields.playerFollowDistancePx ?? 0) > 0);
    assert.ok((fields.playerFollowLostTimeoutSec ?? 0) > 0);
    assert.equal(fields.enableDuels, true);
    assert.equal(fields.enableOutgoingDuels, false);
  }
  await supervisor.stop();
});

test('initial human-count failure pauses launches; recovery launches target', async () => {
  const harness = makeHarness({ maxBots: 2 });
  const { supervisor, bots, setHumanPlayers } = harness;
  setHumanPlayers(null);
  await supervisor.start();
  let metrics = supervisor.getMetrics(0);
  assert.equal(metrics.populationEstimateAvailable, false);
  assert.equal(metrics.desiredBots, 0);
  assert.equal(metrics.spawned, 0);
  assert.equal(bots.length, 0);

  setHumanPlayers(0);
  await supervisor.maintainNow(2_000);
  metrics = supervisor.getMetrics(2_000);
  assert.equal(metrics.populationEstimateAvailable, true);
  assert.equal(metrics.humanPlayers, 0);
  assert.equal(metrics.desiredBots, 2);
  assert.equal(metrics.spawned, 2);
  await supervisor.stop();
});

test('scale-down debounce holds reduction and cancels when human leaves', async () => {
  const harness = makeHarness({ maxBots: 3, scaleDownDebounceSec: 2.5 });
  const { supervisor } = harness;
  await supervisor.start();
  harness.setHumanPlayers(1);
  await supervisor.maintainNow(2_000);
  let metrics = supervisor.getMetrics(2_000);
  assert.equal(metrics.humanPlayers, 1);
  assert.equal(metrics.desiredBots, 2);
  assert.equal(metrics.stableDesiredBots, 3);
  assert.equal(metrics.pendingScaleDownTarget, 2);
  assert.equal(metrics.disposedBots, 0);

  harness.setHumanPlayers(0); // human leaves before stability window
  await supervisor.maintainNow(4_000);
  metrics = supervisor.getMetrics(4_000);
  assert.equal(metrics.desiredBots, 3);
  assert.equal(metrics.stableDesiredBots, 3);
  assert.equal(metrics.pendingScaleDownTarget, null);
  assert.equal(metrics.disposedBots, 0);

  // Stable reduction applies after the debounce window.
  harness.setHumanPlayers(1);
  await supervisor.maintainNow(5_000);
  assert.equal(supervisor.getMetrics(5_000).stableDesiredBots, 3);
  assert.equal(supervisor.getMetrics(5_000).pendingScaleDownTarget, 2);
  await supervisor.maintainNow(7_500);
  metrics = supervisor.getMetrics(7_500);
  assert.equal(metrics.desiredBots, 2);
  assert.equal(metrics.stableDesiredBots, 2);
  assert.equal(metrics.disposedBots, 1);
  await supervisor.stop();
});

test('disconnect and stale callbacks keep pending diagnostics without affecting population', async () => {
  const harness = makeHarness({ maxBots: 2, scaleDownDebounceSec: 0 });
  const { supervisor, bots, contexts } = harness;
  await supervisor.start();
  harness.setHumanPlayers(1);
  await supervisor.maintainNow(2_000);
  let metrics = supervisor.getMetrics(2_000);
  assert.equal(metrics.humanPlayers, 1);
  assert.equal(metrics.desiredBots, 1);
  assert.equal(metrics.disposedBots, 1);
  assert.equal(metrics.pendingDepartures, 1);
  const disposedBot = bots.find((bot) => bot.disposed);
  assert.ok(disposedBot);
  const removedContext = contexts.find((context) => context.index === disposedBot.index);
  assert.ok(removedContext);

  removedContext.hooks.onConnectedChange(disposedBot as unknown as HeadlessBot, false);
  removedContext.hooks.onConnectedChange(disposedBot as unknown as HeadlessBot, true);
  removedContext.hooks.onInstanceObserved(
    disposedBot as unknown as HeadlessBot,
    'stale-instance',
    'd_0_0',
  );
  assert.equal(supervisor.getMetrics(2_000).pendingDepartures, 1);

  // Human leaves: replacement launches immediately while pending stays.
  harness.setHumanPlayers(0);
  await supervisor.maintainNow(4_000);
  metrics = supervisor.getMetrics(4_000);
  assert.equal(metrics.humanPlayers, 0);
  assert.equal(metrics.desiredBots, 2);
  assert.equal(metrics.joined, 2);
  assert.equal(metrics.spawned, 2);
  assert.equal(metrics.pendingDepartures, 0, 'same-ID replacement clears pending');
  assert.equal(bots.length, 3);

  // Diagnostic TTL expiry later; no population change/churn.
  await supervisor.maintainNow(40_000);
  metrics = supervisor.getMetrics(40_000);
  assert.equal(metrics.pendingDepartures, 0);
  assert.equal(metrics.desiredBots, 2);
  assert.equal(metrics.joined, 2);
  assert.equal(metrics.disposedBots, 1);
  await supervisor.stop();
});

test('custom provider returning plain number is supported', async () => {
  let humans = 0;
  const harness = makeHarness({
    maxBots: 3,
    provider: () => humans,
  });
  const { supervisor } = harness;
  await supervisor.start();
  assert.equal(supervisor.getMetrics(0).desiredBots, 3);
  humans = 2;
  await supervisor.maintainNow(2_000);
  const metrics = supervisor.getMetrics(2_000);
  assert.equal(metrics.humanPlayers, 2);
  assert.equal(metrics.desiredBots, 1);
  assert.equal(metrics.joined, 1);
  assert.equal(metrics.presenceActivePlayers, null);
  assert.equal(metrics.presenceSyntheticPlayers, null);
  await supervisor.stop();
});
