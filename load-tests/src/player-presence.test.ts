import assert from 'node:assert/strict';
import test from 'node:test';
import { HeadlessBot, type HeadlessBotOptions } from './bot.js';
import { defaultConfig, validateConfig, type LoadConfig } from './config.js';
import {
  ActionResult,
  DuelEvent,
  DuelEventKind,
  InputCommand,
  MiniGameKind,
  MiniGameState,
  MessageType,
  PlayerState,
  Snapshot,
} from './generated/game.js';
import { HttpClient } from './http-client.js';
import { MetricsRegistry } from './metrics.js';
import { MiniGamePairingCoordinator } from './minigames.js';
import { TopologyCache } from './world-cache.js';

interface CapturedSend {
  type: MessageType;
  payload: unknown;
  requestId?: string;
  command?: string;
}

function makeTestBot(
  config: LoadConfig,
  options: HeadlessBotOptions = {},
): { bot: HeadlessBot; sent: CapturedSend[]; http: HttpClient } {
  const http = new HttpClient('http://127.0.0.1:1');
  const bot = new HeadlessBot(
    0,
    config,
    http,
    new TopologyCache(),
    new MetricsRegistry(),
    new MiniGamePairingCoordinator(),
    {
      onConnectedChange: () => undefined,
      onInstanceObserved: () => undefined,
      onRewardKeyObserved: () => undefined,
    },
    'ws://127.0.0.1:1/ws',
    options,
  );
  bot.phase = 'active';
  bot.joined = true;
  bot.welcomed = true;
  bot.playerId = 'self';
  const sent: CapturedSend[] = [];
  (bot as unknown as { ws: unknown }).ws = { isOpen: true };
  (bot as unknown as {
    send: (type: MessageType, payload: unknown, requestId?: string, trackedCommand?: string) => string;
  }).send = (type, payload, requestId, trackedCommand) => {
    sent.push({ type, payload, requestId, command: trackedCommand });
    return requestId ?? 'stub-request';
  };
  return { bot, sent, http };
}

function internals(bot: HeadlessBot): Record<string, any> {
  return bot as unknown as Record<string, any>;
}

function player(playerId: string, x: number, y: number, interiorId = ''): PlayerState {
  return PlayerState.create({
    playerId,
    displayName: playerId,
    position: { x, y },
    interiorId,
  });
}

function snapshot(options: {
  isFull: boolean;
  players: PlayerState[];
  removedPlayerIds?: string[];
}): Snapshot {
  return Snapshot.create({
    baseTick: options.isFull ? 0n : 10n,
    isFull: options.isFull,
    lastProcessedInputSeq: 0n,
    players: options.players,
    snowballs: [],
    removedPlayerIds: options.removedPlayerIds ?? [],
    removedSnowballIds: [],
    snowUpdates: [],
  });
}

const isSynthetic = (id: string): boolean => id.startsWith('bot-');

test('player follow config fields have backward-compatible defaults and validation', () => {
  const config = defaultConfig('custom');
  assert.equal(config.enablePlayerFollow, false);
  assert.equal(config.playerFollowChance, 0.25);
  assert.deepEqual(config.playerFollowDurationSec, { min: 15, max: 40 });
  assert.equal(config.playerFollowDistancePx, 80);
  assert.equal(config.playerFollowLostTimeoutSec, 5);
  assert.doesNotThrow(() => validateConfig(config));

  const badChance = { ...config, playerFollowChance: 1.5 };
  assert.throws(() => validateConfig(badChance), /playerFollowChance/);
  const badDuration = { ...config, playerFollowDurationSec: { min: 20, max: 10 } };
  assert.throws(() => validateConfig(badDuration), /playerFollowDurationSec/);
  const badDistance = { ...config, playerFollowDistancePx: 0 };
  assert.throws(() => validateConfig(badDistance), /playerFollowDistancePx/);
  const badLost = { ...config, playerFollowLostTimeoutSec: 0 };
  assert.throws(() => validateConfig(badLost), /playerFollowLostTimeoutSec/);
  const badFlag = { ...config, enablePlayerFollow: 'yes' as unknown as boolean };
  assert.throws(() => validateConfig(badFlag), /enablePlayerFollow/);
});

test('presence reports snapshot visibility with synthetic predicate, full/delta removal and interior identity', () => {
  const config = defaultConfig('custom');
  const { bot, http } = makeTestBot(config, { isSyntheticPlayer: isSynthetic });
  const internal = internals(bot);
  bot.instanceId = 'inst-1';

  (internal.onSnapshot as (s: Snapshot, tick: bigint, receivedAt: number) => void)(
    snapshot({
      isFull: true,
      players: [
        player('self', 10, 20),
        player('bot-friend', 40, 20),
        player('human-friend', 60, 20),
        player('human-other-interior', 70, 20, 'int-1'),
      ],
    }),
    10n,
    100,
  );

  let presence = bot.getResidentPresence();
  assert.equal(presence.playerId, 'self');
  assert.equal(presence.instanceId, 'inst-1');
  assert.equal(presence.x, 10);
  assert.equal(presence.y, 20);
  assert.equal(presence.interiorId, '');
  assert.deepEqual(presence.visiblePlayerIds, ['bot-friend', 'human-friend']);
  assert.deepEqual(presence.visibleHumanIds, ['human-friend']);
  assert.equal(presence.followingPlayerId, null);
  assert.equal(presence.lastHumanInteractionAt, null);
  assert.equal(presence.lastHumanInteractionKind, '');

  // Delta removes a player without inventing visibility for absent players.
  (internal.onSnapshot as (s: Snapshot, tick: bigint, receivedAt: number) => void)(
    snapshot({
      isFull: false,
      players: [player('bot-friend', 45, 20)],
      removedPlayerIds: ['human-friend'],
    }),
    12n,
    120,
  );
  presence = bot.getResidentPresence();
  assert.deepEqual(presence.visiblePlayerIds, ['bot-friend']);
  assert.deepEqual(presence.visibleHumanIds, []);

  // Full snapshot replaces the old set.
  (internal.onSnapshot as (s: Snapshot, tick: bigint, receivedAt: number) => void)(
    snapshot({
      isFull: true,
      players: [player('self', 15, 25), player('human-new', 30, 25)],
    }),
    20n,
    140,
  );
  presence = bot.getResidentPresence();
  assert.deepEqual(presence.visiblePlayerIds, ['human-new']);
  assert.deepEqual(presence.visibleHumanIds, ['human-new']);
  assert.ok(presence.x > 10 && presence.x <= 15);
  assert.ok(presence.y > 20 && presence.y <= 25);

  http.close();
});

test('without a predicate other players count as non-synthetic only when follow is enabled', () => {
  const disabledConfig = defaultConfig('custom');
  disabledConfig.enablePlayerFollow = false;
  const disabled = makeTestBot(disabledConfig);
  const disabledInternal = internals(disabled.bot);
  disabledInternal.nearbyPlayers.set('other', { x: 10, y: 0, interiorId: '' });
  const disabledPresence = disabled.bot.getResidentPresence();
  assert.deepEqual(disabledPresence.visiblePlayerIds, ['other']);
  assert.deepEqual(disabledPresence.visibleHumanIds, []);

  const enabledConfig = defaultConfig('custom');
  enabledConfig.enablePlayerFollow = true;
  const enabled = makeTestBot(enabledConfig);
  const enabledInternal = internals(enabled.bot);
  enabledInternal.nearbyPlayers.set('self', { x: 0, y: 0, interiorId: '' });
  enabledInternal.nearbyPlayers.set('other', { x: 10, y: 0, interiorId: '' });
  const enabledPresence = enabled.bot.getResidentPresence();
  assert.deepEqual(enabledPresence.visiblePlayerIds, ['other']);
  assert.deepEqual(enabledPresence.visibleHumanIds, ['other']);

  disabled.http.close();
  enabled.http.close();
});

test('follow selects only visible humans, respects distance, heartbeats, loss timeout and duration', () => {
  const config = defaultConfig('custom');
  config.enablePlayerFollow = true;
  config.playerFollowChance = 1;
  config.playerFollowDistancePx = 80;
  config.playerFollowLostTimeoutSec = 5;
  config.playerFollowDurationSec = { min: 15, max: 40 };

  const { bot, sent, http } = makeTestBot(config, { isSyntheticPlayer: isSynthetic });
  const internal = internals(bot);
  internal.rand = () => 0; // chance passes, start delay = 500ms, duration = 15s
  internal.nextInputAt = 0;
  internal.x = 0;
  internal.y = 0;
  internal.nearbyPlayers.set('self', { x: 0, y: 0, interiorId: '' });
  internal.nearbyPlayers.set('bot-close', { x: 20, y: 0, interiorId: '' });
  internal.nearbyPlayers.set('human-friend', { x: 300, y: 0, interiorId: '' });

  const tickFollow = (now: number): boolean => (internal.tickPlayerFollow as (now: number, cfg: LoadConfig) => boolean)(now, config);

  assert.equal(tickFollow(1000), false);
  assert.equal(internal.pendingFollow?.targetPlayerId, 'human-friend');
  assert.equal(bot.getResidentPresence().followingPlayerId, null);

  assert.equal(tickFollow(1500), true);
  assert.equal(bot.getResidentPresence().followingPlayerId, 'human-friend');
  const presence = bot.getResidentPresence();
  assert.equal(presence.lastHumanInteractionKind, 'following');
  assert.ok(typeof presence.lastHumanInteractionAt === 'number');
  const firstTimestamp = presence.lastHumanInteractionAt as number;
  const moveInput = sent.filter((entry) => entry.type === MessageType.INPUT_COMMAND).at(-1);
  assert.ok(moveInput);
  assert.ok((moveInput!.payload as InputCommand).moveX > 0);
  assert.ok(bot.x > 0);

  // Close enough: stops moving while still actively following.
  internal.nearbyPlayers.set('human-friend', { x: bot.x + 40, y: bot.y, interiorId: '' });
  internal.nextInputAt = 0;
  const xBeforeStop = bot.x;
  assert.equal(tickFollow(1600), true);
  assert.equal(bot.moveX, 0);
  assert.equal(bot.x, xBeforeStop);

  // Ongoing follow heartbeat is throttled to ~5s.
  internal.nextInputAt = 0;
  assert.equal(tickFollow(1700), true);
  assert.equal(bot.getResidentPresence().lastHumanInteractionAt, firstTimestamp);
  internal.follow.lastHeartbeatWallMs = Date.now() - 6000;
  assert.equal(tickFollow(1800), true);
  assert.ok((bot.getResidentPresence().lastHumanInteractionAt as number) >= firstTimestamp);
  assert.equal(bot.getResidentPresence().lastHumanInteractionKind, 'following');

  // Target loss within timeout holds still, after timeout follow ends and cools down.
  internal.nearbyPlayers.delete('human-friend');
  internal.nextInputAt = 0;
  assert.equal(tickFollow(2000), true);
  assert.equal(bot.moveX, 0);
  assert.equal(bot.getResidentPresence().followingPlayerId, 'human-friend');
  assert.equal(tickFollow(7001), false);
  assert.equal(bot.getResidentPresence().followingPlayerId, null);
  assert.ok(internal.nextFollowDecisionAt > 7001);

  // Bounded duration stops the follow even while the target stays visible.
  const durationBot = makeTestBot(config, { isSyntheticPlayer: isSynthetic });
  const durationInternal = internals(durationBot.bot);
  durationInternal.rand = () => 0;
  durationInternal.nextInputAt = 0;
  durationInternal.nearbyPlayers.set('human-friend', { x: 300, y: 0, interiorId: '' });
  const tickDuration = (now: number): boolean => (durationInternal.tickPlayerFollow as (now: number, cfg: LoadConfig) => boolean)(now, config);
  assert.equal(tickDuration(1000), false);
  assert.equal(tickDuration(1500), true);
  assert.equal(durationBot.bot.getResidentPresence().followingPlayerId, 'human-friend');
  durationInternal.nextInputAt = 0;
  assert.equal(tickDuration(16_500), false);
  assert.equal(durationBot.bot.getResidentPresence().followingPlayerId, null);

  // Reset on reconnect/instance keeps interaction history.
  const resetBot = makeTestBot(config, { isSyntheticPlayer: isSynthetic });
  const resetInternal = internals(resetBot.bot);
  resetInternal.rand = () => 0;
  resetInternal.nextInputAt = 0;
  resetInternal.nearbyPlayers.set('human-friend', { x: 300, y: 0, interiorId: '' });
  (resetInternal.tickPlayerFollow as (now: number, cfg: LoadConfig) => boolean)(1000, config);
  (resetInternal.tickPlayerFollow as (now: number, cfg: LoadConfig) => boolean)(1500, config);
  const beforeReset = resetBot.bot.getResidentPresence();
  assert.equal(beforeReset.followingPlayerId, 'human-friend');
  resetInternal.resetDuelSessionState(2000);
  const afterReset = resetBot.bot.getResidentPresence();
  assert.equal(afterReset.followingPlayerId, null);
  assert.equal(afterReset.lastHumanInteractionKind, 'following');
  assert.equal(afterReset.lastHumanInteractionAt, beforeReset.lastHumanInteractionAt);

  // No follow when blocked by duel/activity or when no human is visible.
  const blockedBot = makeTestBot(config, { isSyntheticPlayer: isSynthetic });
  const blockedInternal = internals(blockedBot.bot);
  blockedInternal.rand = () => 0;
  blockedInternal.nearbyPlayers.set('human-friend', { x: 300, y: 0, interiorId: '' });
  blockedInternal.duel = {
    duelId: 'duel-1',
    opponentPlayerId: 'human-friend',
    opponentDisplayName: 'Human',
    startedAt: 0,
    lastOpponentSeenAt: 0,
  };
  assert.equal((blockedInternal.tickPlayerFollow as (now: number, cfg: LoadConfig) => boolean)(1000, config), false);
  assert.equal(blockedInternal.pendingFollow, null);
  assert.equal(blockedInternal.follow, null);

  const syntheticOnlyBot = makeTestBot(config, { isSyntheticPlayer: isSynthetic });
  const syntheticOnlyInternal = internals(syntheticOnlyBot.bot);
  syntheticOnlyInternal.rand = () => 0;
  syntheticOnlyInternal.nearbyPlayers.set('bot-friend', { x: 300, y: 0, interiorId: '' });
  assert.equal((syntheticOnlyInternal.tickPlayerFollow as (now: number, cfg: LoadConfig) => boolean)(1000, config), false);
  assert.equal(syntheticOnlyInternal.pendingFollow, null);

  http.close();
  durationBot.http.close();
  resetBot.http.close();
  blockedBot.http.close();
  syntheticOnlyBot.http.close();
});

test('human interactions record real events only and ignore stale/synthetic/failed packets', () => {
  const config = defaultConfig('custom');
  const { bot, http } = makeTestBot(config, { isSyntheticPlayer: isSynthetic });
  const internal = internals(bot);

  // Valid incoming challenge from a human records wall-clock timestamp.
  const before = Date.now();
  (internal.onDuelChallenge as (challenge: any) => void)({
    challengeId: 'ch-human',
    challengerPlayerId: 'human-friend',
    challengerDisplayName: 'Human',
    expiresAtUnixMs: BigInt(Date.now() + 30_000),
  });
  const after = Date.now();
  let presence = bot.getResidentPresence();
  assert.equal(presence.lastHumanInteractionKind, 'duel_challenge_received');
  assert.ok((presence.lastHumanInteractionAt as number) >= before);
  assert.ok((presence.lastHumanInteractionAt as number) <= after);

  // Stale and synthetic challenges do not overwrite the interaction.
  const recordedAt = presence.lastHumanInteractionAt;
  (internal.onDuelChallenge as (challenge: any) => void)({
    challengeId: 'ch-stale',
    challengerPlayerId: 'human-friend',
    challengerDisplayName: 'Human',
    expiresAtUnixMs: BigInt(Date.now() - 1000),
  });
  presence = bot.getResidentPresence();
  assert.equal(presence.lastHumanInteractionKind, 'duel_challenge_received');
  assert.equal(presence.lastHumanInteractionAt, recordedAt);

  const syntheticBot = makeTestBot(config, { isSyntheticPlayer: isSynthetic });
  const syntheticInternal = internals(syntheticBot.bot);
  (syntheticInternal.onDuelChallenge as (challenge: any) => void)({
    challengeId: 'ch-bot',
    challengerPlayerId: 'bot-friend',
    challengerDisplayName: 'Bot',
    expiresAtUnixMs: BigInt(Date.now() + 30_000),
  });
  assert.equal(syntheticBot.bot.getResidentPresence().lastHumanInteractionAt, null);

  // Duel start/end with human.
  (internal.onDuelEvent as (event: DuelEvent) => void)(DuelEvent.create({
    kind: DuelEventKind.STARTED,
    duelId: 'duel-human',
    opponentPlayerId: 'human-friend',
    opponentDisplayName: 'Human',
  }));
  assert.equal(bot.getResidentPresence().lastHumanInteractionKind, 'duel_started');
  (internal.onDuelEvent as (event: DuelEvent) => void)(DuelEvent.create({
    kind: DuelEventKind.ENDED,
    duelId: 'duel-human',
    opponentPlayerId: 'human-friend',
    opponentDisplayName: 'Human',
    winnerPlayerId: 'self',
  }));
  assert.equal(bot.getResidentPresence().lastHumanInteractionKind, 'duel_ended');

  // Successful targeted snowball at human records; failed throw does not.
  const snowballRequestId = 'req-snow-human';
  const snowTimer = setTimeout(() => undefined, 1000);
  snowTimer.unref();
  internal.pendingRequests.set(snowballRequestId, {
    command: 'ws.throw_snowball',
    sentAt: performance.now(),
    timer: snowTimer,
    meta: { snowballTargetPlayerId: 'human-friend' },
  });
  (internal.onActionResult as (result: ActionResult, requestId: string, receivedAt: number) => void)(
    ActionResult.create({
      requestId: snowballRequestId,
      inputSeq: 0n,
      success: true,
      errorCode: 0,
      message: '',
    }),
    snowballRequestId,
    performance.now(),
  );
  assert.equal(bot.getResidentPresence().lastHumanInteractionKind, 'snowball_targeted');

  const failedSnowBot = makeTestBot(config, { isSyntheticPlayer: isSynthetic });
  const failedInternal = internals(failedSnowBot.bot);
  const failedRequestId = 'req-snow-failed';
  const failedTimer = setTimeout(() => undefined, 1000);
  failedTimer.unref();
  failedInternal.pendingRequests.set(failedRequestId, {
    command: 'ws.throw_snowball',
    sentAt: performance.now(),
    timer: failedTimer,
    meta: { snowballTargetPlayerId: 'human-friend' },
  });
  (failedInternal.onActionResult as (result: ActionResult, requestId: string, receivedAt: number) => void)(
    ActionResult.create({
      requestId: failedRequestId,
      inputSeq: 0n,
      success: false,
      errorCode: 1,
      message: 'failed',
    }),
    failedRequestId,
    performance.now(),
  );
  assert.equal(failedSnowBot.bot.getResidentPresence().lastHumanInteractionAt, null);

  // Shared minigame state counts only a human participant, not synthetic/NPC.
  const miniState = (players: Array<{ id: string; kind: 'human' | 'npc' }>): MiniGameState => MiniGameState.create({
    matchId: 'match-1',
    gameKind: MiniGameKind.GOBSTONES,
    stateSeq: 1n,
    serverTick: 1n,
    stateJson: JSON.stringify({
      v: 1,
      game: 'gobstones',
      matchId: 'match-1',
      phase: 'waiting',
      you: 'self',
      lastSeq: 0,
      serverTimeMs: Date.now(),
      players: players.map((p) => ({
        id: p.id,
        name: p.id,
        kind: p.kind,
        connected: true,
        score: 0,
      })),
      board: {},
    }),
    playerIds: players.map((p) => p.id),
    personalized: true,
  });
  (internal.onMiniGameState as (state: MiniGameState, requestId: string, receivedAt: number) => void)(
    miniState([{ id: 'self', kind: 'human' }, { id: 'bot-friend', kind: 'human' }, { id: 'npc-1', kind: 'npc' }]),
    '',
    performance.now(),
  );
  assert.equal(bot.getResidentPresence().lastHumanInteractionKind, 'snowball_targeted');
  (internal.onMiniGameState as (state: MiniGameState, requestId: string, receivedAt: number) => void)(
    miniState([{ id: 'self', kind: 'human' }, { id: 'human-friend', kind: 'human' }]),
    '',
    performance.now(),
  );
  assert.equal(bot.getResidentPresence().lastHumanInteractionKind, 'minigame_shared');

  http.close();
  syntheticBot.http.close();
  failedSnowBot.http.close();
});
