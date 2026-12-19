import assert from 'node:assert/strict';
import test from 'node:test';
import {
  PopulationController,
  selectBotsToRemove,
  type PruneCandidate,
} from './population.js';

test('population controller computes desired = max(0, maxBots - humanPlayers) directly', () => {
  const controller = new PopulationController({ maxBots: 50, pendingGraceMs: 35_000 });
  let snap = controller.snapshot();
  assert.equal(snap.maxBots, 50);
  assert.equal(snap.initialPaused, true);
  assert.equal(snap.desiredBots, 0, 'dynamic host pauses launches before first human count');
  assert.equal(snap.humanPlayers, 0);

  snap = controller.observe({
    humanPlayers: 0,
    activePlayers: 0,
    syntheticPlayers: 0,
    now: 100,
  });
  assert.equal(snap.hasEstimate, true);
  assert.equal(snap.humanPlayers, 0);
  assert.equal(snap.desiredBots, 50);
  assert.equal(snap.presenceActivePlayers, 0);
  assert.equal(snap.presenceSyntheticPlayers, 0);

  snap = controller.observe({
    humanPlayers: 2,
    activePlayers: 52,
    syntheticPlayers: 50,
    now: 300,
  });
  assert.equal(snap.humanPlayers, 2);
  assert.equal(snap.desiredBots, 48);

  snap = controller.observe({ humanPlayers: 60, activePlayers: 60, syntheticPlayers: 0, now: 400 });
  assert.equal(snap.humanPlayers, 60);
  assert.equal(snap.desiredBots, 0, 'desired clamps at zero');
});

test('pending departures are diagnostics only and never change humanPlayers or desired', () => {
  const controller = new PopulationController({ maxBots: 10, pendingGraceMs: 35_000 });
  const bots = ['bot0', 'bot1', 'bot2', 'bot3', 'bot4', 'bot5', 'bot6', 'bot7', 'bot8', 'bot9'];

  let snap = controller.observe({
    humanPlayers: 1,
    activePlayers: 11,
    syntheticPlayers: 10,
    now: 1_000,
  });
  assert.equal(snap.desiredBots, 9);

  // Dispose one bot: ghosts/pending must not enter the human calculation.
  snap = controller.noteDeparture('bot9', 1_000);
  assert.equal(snap.pendingDepartures, 1);
  assert.equal(snap.humanPlayers, 1);
  assert.equal(snap.desiredBots, 9);

  // Server still counts the ghost as synthetic and reports the exact human count.
  for (const now of [1_000, 3_000, 5_000, 7_000]) {
    snap = controller.observe({
      humanPlayers: 1,
      activePlayers: 11,
      syntheticPlayers: 10,
      now,
    });
    assert.equal(snap.pendingDepartures, 1);
    assert.equal(snap.humanPlayers, 1, 'ghost bot never becomes a human');
    assert.equal(snap.desiredBots, 9, 'exactly one removal, no cascade');
  }

  // Human leaves while bot ghost is still active: direct count restores target
  // immediately, without waiting for pending TTL.
  snap = controller.observe({
    humanPlayers: 0,
    activePlayers: 10,
    syntheticPlayers: 10,
    now: 8_000,
  });
  assert.equal(snap.humanPlayers, 0);
  assert.equal(snap.desiredBots, 10, 'scale-up is not blocked by pending ghosts');
  assert.equal(snap.pendingDepartures, 1, 'pending remains diagnostics-only');

  // Fixed TTL eventually clears the diagnostic record; humans unchanged.
  snap = controller.observe({
    humanPlayers: 0,
    activePlayers: 10,
    syntheticPlayers: 10,
    now: 40_000,
  });
  assert.equal(snap.pendingDepartures, 0);
  assert.equal(snap.humanPlayers, 0);
  assert.equal(snap.desiredBots, 10);
  void bots;
});

test('pending departure lifecycle stays bounded and clears on reattach, removePending or TTL', () => {
  const controller = new PopulationController({ maxBots: 3, pendingGraceMs: 30_000 });
  controller.observe({ humanPlayers: 1, activePlayers: 4, syntheticPlayers: 3, now: 0 });
  controller.noteDeparture('b3', 0);
  let snap = controller.recompute(0);
  assert.equal(snap.pendingDepartures, 1);
  assert.equal(snap.humanPlayers, 1);
  assert.equal(snap.desiredBots, 2);

  // Failure keeps pending diagnostics and last human count.
  snap = controller.recordFailure(2_500);
  assert.equal(snap.pendingDepartures, 1);
  assert.equal(snap.failures, 1);
  assert.equal(snap.humanPlayers, 1);
  assert.equal(snap.desiredBots, 2);

  controller.removePending('b3', 3_000);
  assert.equal(controller.pendingCount(3_000), 0);

  controller.noteDeparture('b2', 3_100);
  assert.equal(controller.hasPending('b2'), true);
  assert.equal(controller.pendingCount(33_099), 1);
  assert.equal(controller.pendingCount(33_100), 0, 'TTL expiry clears pending');
});

test('bounded-capacity pending pruning stays safe', () => {
  const controller = new PopulationController({
    maxBots: 3,
    pendingGraceMs: 30_000,
    maxPendingDepartures: 2,
  });
  controller.noteDeparture('p1', 0);
  controller.noteDeparture('p2', 1);
  controller.noteDeparture('p3', 2);
  assert.equal(controller.pendingCount(2), 2);
  assert.equal(controller.hasPending('p1'), false, 'oldest pending evicted at capacity');
  assert.equal(controller.hasPending('p2'), true);
  assert.equal(controller.hasPending('p3'), true);
});

test('multiple human joins and leaves update exact desired', () => {
  const controller = new PopulationController({ maxBots: 10, pendingGraceMs: 30_000 });
  controller.observe({ humanPlayers: 0, activePlayers: 10, syntheticPlayers: 10, now: 0 });
  let snap = controller.observe({
    humanPlayers: 2,
    activePlayers: 12,
    syntheticPlayers: 10,
    now: 2_000,
  });
  assert.equal(snap.humanPlayers, 2);
  assert.equal(snap.desiredBots, 8);
  snap = controller.observe({
    humanPlayers: 3,
    activePlayers: 12,
    syntheticPlayers: 9,
    now: 4_000,
  });
  assert.equal(snap.humanPlayers, 3);
  assert.equal(snap.desiredBots, 7);
  snap = controller.observe({
    humanPlayers: 0,
    activePlayers: 9,
    syntheticPlayers: 9,
    now: 6_000,
  });
  assert.equal(snap.humanPlayers, 0);
  assert.equal(snap.desiredBots, 10);
});

test('failures keep last human estimate and initial pause before first success', () => {
  const controller = new PopulationController({ maxBots: 3, pendingGraceMs: 30_000 });
  const snapBefore = controller.recordFailure(0);
  assert.equal(snapBefore.initialPaused, true);
  assert.equal(snapBefore.desiredBots, 0);

  controller.observe({ humanPlayers: 1, activePlayers: 4, syntheticPlayers: 3, now: 1_000 });
  const failed = controller.recordFailure(2_000);
  assert.equal(failed.failures, 1);
  assert.equal(failed.humanPlayers, 1);
  assert.equal(failed.desiredBots, 2);
  assert.equal(failed.hasEstimate, true);

  // Recovery updates from the direct count.
  const recovered = controller.observe({
    humanPlayers: 0,
    activePlayers: 3,
    syntheticPlayers: 3,
    now: 3_000,
  });
  assert.equal(recovered.failures, 0);
  assert.equal(recovered.desiredBots, 3);
});

test('invalid human count or inconsistent response is rejected without mutating state', () => {
  const controller = new PopulationController({ maxBots: 5 });
  controller.observe({ humanPlayers: 1, activePlayers: 6, syntheticPlayers: 5, now: 1_000 });
  assert.throws(() => controller.observe({ humanPlayers: -1, now: 2_000 }));
  assert.throws(() => controller.observe({ humanPlayers: Number.NaN, now: 2_000 }));
  assert.throws(() => controller.observe({
    humanPlayers: 2,
    activePlayers: 6,
    syntheticPlayers: 5,
    now: 2_000,
  }), /inconsistent presence counts/);
  const snap = controller.snapshot();
  assert.equal(snap.humanPlayers, 1);
  assert.equal(snap.desiredBots, 4);
});

test('scale-down priority: invisible > inactive > least recent, then seeded tie-break', () => {
  const now = 1_000_000;
  const candidates: PruneCandidate[] = [
    {
      key: 'recent-new',
      index: 0,
      visibleHumanIds: ['h1'],
      lastHumanInteractionAt: now - 1_000,
    },
    {
      key: 'recent-old',
      index: 1,
      visibleHumanIds: ['h1'],
      lastHumanInteractionAt: now - 10_000,
    },
    {
      key: 'inactive',
      index: 2,
      visibleHumanIds: ['h1'],
      lastHumanInteractionAt: now - 120_000,
    },
    {
      key: 'invisible',
      index: 3,
      visibleHumanIds: [],
      lastHumanInteractionAt: now - 500,
    },
  ];
  const one = selectBotsToRemove(candidates, 1, { now, recentInteractionMs: 60_000, seed: 7 });
  assert.equal(one[0].candidate.key, 'invisible');
  assert.equal(one[0].reason, 'invisible');

  const two = selectBotsToRemove(candidates.slice(0, 3), 1, { now, recentInteractionMs: 60_000, seed: 7 });
  assert.equal(two[0].candidate.key, 'inactive');
  assert.equal(two[0].reason, 'inactive_human');

  const three = selectBotsToRemove(candidates.slice(0, 2), 1, { now, recentInteractionMs: 60_000, seed: 7 });
  assert.equal(three[0].candidate.key, 'recent-old', 'least recent interaction first');

  const tied: PruneCandidate[] = [
    { key: 'tie-a', index: 0, visibleHumanIds: [], lastHumanInteractionAt: null },
    { key: 'tie-b', index: 1, visibleHumanIds: [], lastHumanInteractionAt: null },
  ];
  const first = selectBotsToRemove(tied, 1, { now, seed: 42 })[0].candidate.key;
  const again = selectBotsToRemove(tied, 1, { now, seed: 42 })[0].candidate.key;
  assert.equal(first, again, 'seeded tie-break is deterministic');
});

test('scale-down preserves active duel bots while visible alternatives exist', () => {
  const now = 10_000;
  const candidates: PruneCandidate[] = [
    {
      key: 'duel-visible',
      index: 0,
      visibleHumanIds: ['h1'],
      lastHumanInteractionAt: now - 1_000,
      isDueling: true,
    },
    {
      key: 'free-visible',
      index: 1,
      visibleHumanIds: ['h1'],
      lastHumanInteractionAt: now - 1_000,
      isDueling: false,
    },
  ];
  const one = selectBotsToRemove(candidates, 1, { now, seed: 1 });
  assert.equal(one.length, 1);
  assert.equal(one[0].candidate.key, 'free-visible');
  assert.equal(one[0].duelFallback, false);

  const two = selectBotsToRemove(candidates, 2, { now, seed: 1 });
  assert.deepEqual(two.map((d) => d.candidate.key).sort(), ['duel-visible', 'free-visible']);
  const duelDecision = two.find((d) => d.candidate.key === 'duel-visible')!;
  assert.equal(duelDecision.duelFallback, true, 'duel only removed when no alternatives remain');
});

test('invisible active duelist outranks visible interacting non-duelist', () => {
  const now = 10_000;
  const candidates: PruneCandidate[] = [
    {
      key: 'duel-invisible',
      index: 0,
      visibleHumanIds: [],
      lastHumanInteractionAt: now - 500,
      isDueling: true,
    },
    {
      key: 'free-visible',
      index: 1,
      visibleHumanIds: ['h1'],
      lastHumanInteractionAt: now - 1_000,
      isDueling: false,
    },
  ];
  const one = selectBotsToRemove(candidates, 1, { now, seed: 1 });
  assert.equal(one.length, 1);
  assert.equal(one[0].candidate.key, 'duel-invisible', 'visibility outranks duel preservation');
  assert.equal(one[0].reason, 'invisible');
  assert.equal(one[0].duelFallback, false, 'duel was chosen by visibility, not fallback');
});

test('visible duel preservation yields to recent inactivity priority', () => {
  const now = 10_000;
  const candidates: PruneCandidate[] = [
    {
      key: 'duel-inactive',
      index: 0,
      visibleHumanIds: ['h1'],
      lastHumanInteractionAt: now - 120_000,
      isDueling: true,
    },
    {
      key: 'free-recent',
      index: 1,
      visibleHumanIds: ['h1'],
      lastHumanInteractionAt: now - 1_000,
      isDueling: false,
    },
  ];
  const one = selectBotsToRemove(candidates, 1, { now, recentInteractionMs: 60_000, seed: 1 });
  assert.equal(one[0].candidate.key, 'duel-inactive');
  assert.equal(one[0].reason, 'inactive_human');
  assert.equal(one[0].duelFallback, false);
});
