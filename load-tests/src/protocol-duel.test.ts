import assert from 'node:assert/strict';
import test from 'node:test';
import { HeadlessBot } from './bot.js';
import { defaultConfig, districtIdForIndex, validateConfig, type LoadConfig } from './config.js';
import {
  ChunkDescriptor,
  Direction,
  DuelChallenge,
  DuelEvent,
  DuelEventKind,
  DuelLeaderboard,
  DuelLeaderboardRequest,
  DuelResponse,
  InteractionKind,
  InteractionRequest,
  MagicState,
  ManaState,
  MessageType,
  NpcGender,
  SpellDescriptor,
} from './generated/game.js';
import { HttpClient } from './http-client.js';
import { MetricsRegistry } from './metrics.js';
import { MiniGamePairingCoordinator } from './minigames.js';
import {
  CHUNK_SIZE_PX,
  CHUNK_SIZE_TILES,
  ROAD_END_TILE_EXCLUSIVE,
  ROAD_START_TILE,
  TILE_SIZE_PX,
  chunkFromWorld,
  decodeEnvelope,
  encodeEnvelope,
  isRoadLocalTile,
  tileCenterWorld,
} from './protocol.js';
import { TopologyCache } from './world-cache.js';

test('duel challenge envelope roundtrip preserves request id and fields', () => {
  const encoded = encodeEnvelope(
    MessageType.DUEL_CHALLENGE,
    DuelChallenge.create({
      challengeId: 'duelch-1',
      challengerPlayerId: 'player-a',
      challengerDisplayName: 'Alice',
      expiresAtUnixMs: 1_900_000_000_000n,
    }),
    { sequence: 7n, requestId: 'req-challenge', serverTick: 42n },
  );
  const decoded = decodeEnvelope(encoded);
  assert.equal(decoded.protocolVersion, 1);
  assert.equal(decoded.type, MessageType.DUEL_CHALLENGE);
  assert.equal(decoded.sequence, 7n);
  assert.equal(decoded.requestId, 'req-challenge');
  assert.equal(decoded.serverTick, 42n);
  const payload = decoded.payload as DuelChallenge;
  assert.equal(payload.challengeId, 'duelch-1');
  assert.equal(payload.challengerPlayerId, 'player-a');
  assert.equal(payload.challengerDisplayName, 'Alice');
  assert.equal(payload.expiresAtUnixMs, 1_900_000_000_000n);
});

test('duel response and event envelopes roundtrip', () => {
  const responseBytes = encodeEnvelope(
    MessageType.DUEL_RESPONSE,
    DuelResponse.create({ challengeId: 'duelch-1', accept: true }),
    { requestId: 'req-accept' },
  );
  const responseDecoded = decodeEnvelope(responseBytes);
  assert.equal(responseDecoded.type, MessageType.DUEL_RESPONSE);
  assert.equal(responseDecoded.requestId, 'req-accept');
  const response = responseDecoded.payload as DuelResponse;
  assert.equal(response.challengeId, 'duelch-1');
  assert.equal(response.accept, true);

  const eventBytes = encodeEnvelope(
    MessageType.DUEL_EVENT,
    DuelEvent.create({
      kind: DuelEventKind.ENDED,
      duelId: 'duel-1',
      opponentPlayerId: 'player-b',
      opponentDisplayName: 'Bob',
      winnerPlayerId: 'player-a',
      winnerDisplayName: 'Alice',
      loserPlayerId: 'player-b',
      loserDisplayName: 'Bob',
      galleonsReward: 5n,
      ratingDelta: 25,
      yourRating: 1025,
      message: 'won',
    }),
  );
  const eventDecoded = decodeEnvelope(eventBytes);
  assert.equal(eventDecoded.type, MessageType.DUEL_EVENT);
  const event = eventDecoded.payload as DuelEvent;
  assert.equal(event.kind, DuelEventKind.ENDED);
  assert.equal(event.duelId, 'duel-1');
  assert.equal(event.winnerPlayerId, 'player-a');
  assert.equal(event.loserPlayerId, 'player-b');
  assert.equal(event.galleonsReward, 5n);
  assert.equal(event.ratingDelta, 25);
  assert.equal(event.yourRating, 1025);
});

test('duel leaderboard request/response and mana state codecs are registered', () => {
  const requestDecoded = decodeEnvelope(encodeEnvelope(
    MessageType.DUEL_LEADERBOARD_REQUEST,
    DuelLeaderboardRequest.create(),
    { requestId: 'req-board' },
  ));
  assert.equal(requestDecoded.type, MessageType.DUEL_LEADERBOARD_REQUEST);

  const boardBytes = encodeEnvelope(
    MessageType.DUEL_LEADERBOARD,
    DuelLeaderboard.create({
      top: [
        { playerId: 'p1', displayName: 'Alice', rating: 1025, wins: 1, losses: 0, rank: 1 },
        { playerId: 'p2', displayName: 'Bob', rating: 1000, wins: 0, losses: 1, rank: 2 },
      ],
      self: { playerId: 'p1', displayName: 'Alice', rating: 1025, wins: 1, losses: 0, rank: 1 },
    }),
  );
  const board = decodeEnvelope(boardBytes).payload as DuelLeaderboard;
  assert.equal(board.top.length, 2);
  assert.equal(board.top[1].playerId, 'p2');
  assert.equal(board.self?.rating, 1025);

  const manaDecoded = decodeEnvelope(encodeEnvelope(
    MessageType.MANA_STATE,
    ManaState.create({ currentMana: 84.5, maxMana: 100, regenerationPercentPerMinute: 6 }),
  ));
  const mana = manaDecoded.payload as ManaState;
  assert.equal(mana.currentMana, 84.5);
  assert.equal(mana.maxMana, 100);
  assert.equal(mana.regenerationPercentPerMinute, 6);
});

test('magic state including nested mana and spell descriptors roundtrips', () => {
  const bytes = encodeEnvelope(
    MessageType.MAGIC_STATE,
    MagicState.create({
      activeWandId: 'wand_rowan',
      mana: { currentMana: 75, maxMana: 100, regenerationPercentPerMinute: 5 },
      spells: [
        SpellDescriptor.create({
          spellId: 'stupefy',
          category: 'damage',
          learned: true,
          cooldownMs: 1400,
          manaCost: 10,
        }),
      ],
    }),
  );
  const magic = decodeEnvelope(bytes).payload as MagicState;
  assert.equal(magic.activeWandId, 'wand_rowan');
  assert.equal(magic.mana?.currentMana, 75);
  assert.equal(magic.spells[0].spellId, 'stupefy');
  assert.equal(magic.spells[0].learned, true);
  assert.equal(magic.spells[0].cooldownMs, 1400);
  assert.equal(magic.spells[0].manaCost, 10);
});

interface CapturedSend {
  type: MessageType;
  payload: unknown;
  requestId?: string;
  command?: string;
}

function makeTestBot(
  config: LoadConfig,
  topology: TopologyCache = new TopologyCache(),
): { bot: HeadlessBot; sent: CapturedSend[]; http: HttpClient } {
  const http = new HttpClient('http://127.0.0.1:1');
  const bot = new HeadlessBot(
    0,
    config,
    http,
    topology,
    new MetricsRegistry(),
    new MiniGamePairingCoordinator(),
    {
      onConnectedChange: () => undefined,
      onInstanceObserved: () => undefined,
      onRewardKeyObserved: () => undefined,
    },
    'ws://127.0.0.1:1/ws',
  );
  bot.phase = 'active';
  bot.joined = true;
  bot.welcomed = true;
  bot.playerId = 'bot-player';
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

test('incoming duel challenge: free bot accepts, busy bot declines after delay, duplicates/stale are ignored', () => {
  const config = defaultConfig('custom');
  config.enableDuels = true;
  config.duelAcceptDelaySec = { min: 0, max: 0 };
  const future = BigInt(Date.now() + 30_000);

  const free = makeTestBot(config);
  const freeChallenge = DuelChallenge.create({
    challengeId: 'ch-free',
    challengerPlayerId: 'challenger-1',
    challengerDisplayName: 'Alice',
    expiresAtUnixMs: future,
  });
  (free.bot as unknown as { onDuelChallenge: (challenge: DuelChallenge) => void }).onDuelChallenge(freeChallenge);
  // Duplicate while pending must not create a second response.
  (free.bot as unknown as { onDuelChallenge: (challenge: DuelChallenge) => void }).onDuelChallenge(freeChallenge);
  (free.bot as unknown as {
    tickIncomingChallengeResponse: (now: number, config: LoadConfig) => void;
  }).tickIncomingChallengeResponse(performance.now() + 1000, config);
  const freeResponses = free.sent.filter((entry) => entry.type === MessageType.DUEL_RESPONSE);
  assert.equal(freeResponses.length, 1);
  assert.equal((freeResponses[0].payload as DuelResponse).accept, true);
  assert.ok(freeResponses[0].requestId);
  // Duplicate after sending is still ignored.
  (free.bot as unknown as { onDuelChallenge: (challenge: DuelChallenge) => void }).onDuelChallenge(freeChallenge);
  (free.bot as unknown as {
    tickIncomingChallengeResponse: (now: number, config: LoadConfig) => void;
  }).tickIncomingChallengeResponse(performance.now() + 2000, config);
  assert.equal(free.sent.filter((entry) => entry.type === MessageType.DUEL_RESPONSE).length, 1);

  const busy = makeTestBot(config);
  const busyInternal = busy.bot as unknown as {
    duel: unknown;
    onDuelChallenge: (challenge: DuelChallenge) => void;
    tickIncomingChallengeResponse: (now: number, config: LoadConfig) => void;
  };
  busyInternal.duel = {
    duelId: 'duel-active',
    opponentPlayerId: 'other',
    opponentDisplayName: 'Other',
    startedAt: performance.now(),
    lastOpponentSeenAt: performance.now(),
  };
  const busyChallenge = DuelChallenge.create({
    challengeId: 'ch-busy',
    challengerPlayerId: 'challenger-2',
    challengerDisplayName: 'Bob',
    expiresAtUnixMs: future,
  });
  busyInternal.onDuelChallenge(busyChallenge);
  busyInternal.tickIncomingChallengeResponse(performance.now() + 1000, config);
  const busyResponses = busy.sent.filter((entry) => entry.type === MessageType.DUEL_RESPONSE);
  assert.equal(busyResponses.length, 1);
  assert.equal((busyResponses[0].payload as DuelResponse).accept, false);
  assert.equal((busyResponses[0].payload as DuelResponse).challengeId, 'ch-busy');
  // Duplicate busy challenge must not produce a second decline.
  busyInternal.onDuelChallenge(busyChallenge);
  busyInternal.tickIncomingChallengeResponse(performance.now() + 2000, config);
  assert.equal(busy.sent.filter((entry) => entry.type === MessageType.DUEL_RESPONSE).length, 1);

  const stale = makeTestBot(config);
  const staleInternal = stale.bot as unknown as {
    onDuelChallenge: (challenge: DuelChallenge) => void;
    tickIncomingChallengeResponse: (now: number, config: LoadConfig) => void;
  };
  staleInternal.onDuelChallenge(DuelChallenge.create({
    challengeId: 'ch-stale',
    challengerPlayerId: 'challenger-3',
    challengerDisplayName: 'Carol',
    expiresAtUnixMs: BigInt(Date.now() - 1000),
  }));
  staleInternal.tickIncomingChallengeResponse(performance.now() + 1000, config);
  assert.equal(stale.sent.filter((entry) => entry.type === MessageType.DUEL_RESPONSE).length, 0);

  free.http.close();
  busy.http.close();
  stale.http.close();
});

test('response-only bot never sends outgoing duel challenges while incoming accept/decline still work', () => {
  assert.equal(defaultConfig('custom').enableOutgoingDuels, false);

  const config = defaultConfig('custom');
  config.enableDuels = true;
  config.enableOutgoingDuels = false;
  config.duelAcceptDelaySec = { min: 0, max: 0 };
  config.duelChallengeIntervalSec = { min: 0, max: 0 };

  const responseOnly = makeTestBot(config);
  const internal = responseOnly.bot as unknown as {
    magicState: MagicState | null;
    nearbyPlayers: Map<string, { x: number; y: number; interiorId: string }>;
    nextDuelChallengeAt: number;
    challengeApproach: unknown;
    pendingOutgoingChallenge: unknown;
    onDuelChallenge: (challenge: DuelChallenge) => void;
    tickIncomingChallengeResponse: (now: number, config: LoadConfig) => void;
    tickOutgoingChallenge: (now: number, config: LoadConfig) => boolean;
    getDuelDiagnostics: () => Record<string, unknown>;
  };
  internal.magicState = MagicState.create({
    activeWandId: '',
    wands: [],
    spells: [SpellDescriptor.create({
      spellId: 'stupefy',
      category: 'damage',
      learned: true,
      cooldownMs: 1400,
      manaCost: 10,
    })],
  });
  internal.nearbyPlayers.set('nearby-player', { x: responseOnly.bot.x + 30, y: responseOnly.bot.y, interiorId: '' });
  internal.nextDuelChallengeAt = 0;
  const farFuture = performance.now() + 600_000;
  assert.equal(internal.tickOutgoingChallenge(farFuture, config), false);
  assert.equal(internal.challengeApproach, null);
  assert.equal(internal.pendingOutgoingChallenge, null);
  const outgoingRequests = responseOnly.sent.filter((entry) => entry.type === MessageType.INTERACTION_REQUEST
    && (entry.payload as InteractionRequest).kind === InteractionKind.DUEL_CHALLENGE);
  assert.equal(outgoingRequests.length, 0);
  assert.equal(internal.getDuelDiagnostics().outgoingDuelsEnabled, false);
  assert.equal(internal.getDuelDiagnostics().nextDuelChallengeInMs, null);

  // Response-only bots still answer incoming challenges: free accepts, busy declines.
  internal.onDuelChallenge(DuelChallenge.create({
    challengeId: 'ch-response-only-free',
    challengerPlayerId: 'challenger-free',
    challengerDisplayName: 'Alice',
    expiresAtUnixMs: BigInt(Date.now() + 30_000),
  }));
  internal.tickIncomingChallengeResponse(farFuture, config);
  const freeResponse = responseOnly.sent.find((entry) => entry.type === MessageType.DUEL_RESPONSE);
  assert.ok(freeResponse);
  assert.equal((freeResponse!.payload as DuelResponse).challengeId, 'ch-response-only-free');
  assert.equal((freeResponse!.payload as DuelResponse).accept, true);

  const busy = makeTestBot(config);
  const busyInternal = busy.bot as unknown as {
    duel: unknown;
    onDuelChallenge: (challenge: DuelChallenge) => void;
    tickIncomingChallengeResponse: (now: number, config: LoadConfig) => void;
  };
  busyInternal.duel = {
    duelId: 'duel-busy',
    opponentPlayerId: 'other',
    opponentDisplayName: 'Other',
    startedAt: performance.now(),
    lastOpponentSeenAt: performance.now(),
  };
  busyInternal.onDuelChallenge(DuelChallenge.create({
    challengeId: 'ch-response-only-busy',
    challengerPlayerId: 'challenger-busy',
    challengerDisplayName: 'Bob',
    expiresAtUnixMs: BigInt(Date.now() + 30_000),
  }));
  busyInternal.tickIncomingChallengeResponse(farFuture, config);
  const busyResponse = busy.sent.find((entry) => entry.type === MessageType.DUEL_RESPONSE);
  assert.ok(busyResponse);
  assert.equal((busyResponse!.payload as DuelResponse).challengeId, 'ch-response-only-busy');
  assert.equal((busyResponse!.payload as DuelResponse).accept, false);
  assert.equal(busy.sent.filter((entry) => entry.type === MessageType.INTERACTION_REQUEST
    && (entry.payload as InteractionRequest).kind === InteractionKind.DUEL_CHALLENGE).length, 0);

  // Generic HeadlessBot still supports explicit outgoing mode for dedicated drivers.
  const outgoingConfig = defaultConfig('custom');
  outgoingConfig.enableDuels = true;
  outgoingConfig.enableOutgoingDuels = true;
  const outgoing = makeTestBot(outgoingConfig);
  const outgoingInternal = outgoing.bot as unknown as typeof internal;
  outgoingInternal.magicState = internal.magicState;
  outgoingInternal.nearbyPlayers.set('outgoing-target', { x: outgoing.bot.x + 40, y: outgoing.bot.y, interiorId: '' });
  outgoingInternal.nextDuelChallengeAt = 0;
  assert.equal(outgoingInternal.tickOutgoingChallenge(farFuture, outgoingConfig), true);
  assert.ok(outgoingInternal.challengeApproach);
  outgoingInternal.tickOutgoingChallenge(farFuture, outgoingConfig);
  const explicitRequests = outgoing.sent.filter((entry) => entry.type === MessageType.INTERACTION_REQUEST
    && (entry.payload as InteractionRequest).kind === InteractionKind.DUEL_CHALLENGE);
  assert.equal(explicitRequests.length, 1);
  assert.equal((explicitRequests[0].payload as InteractionRequest).targetId, 'outgoing-target');

  responseOnly.http.close();
  busy.http.close();
  outgoing.http.close();
});

test('duel spell teacher discovery supports cached indoor NPCs and builds a door route', () => {
  const cache = new TopologyCache();
  cache.ingest('d_0_0', ChunkDescriptor.create({
    chunkX: 0,
    chunkY: -1,
    sizeTiles: 128,
    tileSizePx: 32,
    doors: [{
      doorId: 'door_teacher',
      buildingId: 'bld_teacher',
      position: { x: 1952, y: -3920 },
      approachTile: { x: 61, y: -123 },
      targetInteriorId: 'int_teacher',
      facing: Direction.RIGHT,
    }],
    interiors: [{
      interiorId: 'int_teacher',
      buildingId: 'bld_teacher',
      widthTiles: 16,
      heightTiles: 10,
      spawnPoint: { x: 80, y: 80 },
      returnPoint: { x: 1968, y: -3920 },
      exits: [{
        doorId: 'door_teacher_exit',
        buildingId: 'bld_teacher',
        position: { x: 80, y: 80 },
        targetInteriorId: '',
        facing: Direction.DOWN,
      }],
      npcs: [{
        npcId: 'npc_dueling_teacher',
        displayName: 'Dueling Teacher',
        role: 'spell_teacher',
        dialogueId: 'village_dueling',
        gender: NpcGender.MALE,
        position: { x: 112, y: 48 },
      }],
    }],
  }), 1024);
  const config = defaultConfig('custom');
  config.enableDuels = true;
  config.districtIdOverride = 'd_0_0';
  const { bot, http } = makeTestBot(config, cache);
  const teacher = (bot as unknown as {
    findDuelSpellTeacher: () => {
      npcId: string;
      interiorId: string;
      door?: { doorId: string; approachX: number; approachY: number };
    } | undefined;
  }).findDuelSpellTeacher();
  assert.ok(teacher, 'indoor spell teacher must be discoverable from cached chunk topology');
  assert.equal(teacher.npcId, 'npc_dueling_teacher');
  assert.equal(teacher.interiorId, 'int_teacher');
  assert.equal(teacher.door?.doorId, 'door_teacher');
  assert.equal(teacher.door?.approachX, 61 * 32 + 16);
  assert.equal(teacher.door?.approachY, -123 * 32 + 16);

  const route = (bot as unknown as {
    buildRouteToDoor: (door: unknown) => Array<{ x: number; y: number }>;
  }).buildRouteToDoor(teacher.door);
  assert.ok(route.length > 0);
  assert.deepEqual(route[route.length - 1], { x: 61 * 32 + 16, y: -123 * 32 + 16 });
  http.close();
});

test('districtIdOverride uses valid override and falls back to districtIdForIndex otherwise', () => {
  const config = defaultConfig('custom');
  config.districts = 1;
  config.playersPerDistrict = 1;
  config.districtIdOverride = 'd_4_7';
  assert.doesNotThrow(() => validateConfig(config));
  const overridden = makeTestBot(config);
  assert.equal(overridden.bot.districtId, 'd_4_7');
  overridden.http.close();

  const fallbackConfig = defaultConfig('custom');
  fallbackConfig.districts = 1;
  fallbackConfig.playersPerDistrict = 1;
  fallbackConfig.districtIdOverride = 'not-a-district';
  assert.throws(() => validateConfig(fallbackConfig), /districtIdOverride/);
  const fallback = makeTestBot(fallbackConfig);
  assert.equal(fallback.bot.districtId, districtIdForIndex(fallbackConfig, 0));
  fallback.http.close();

  const emptyConfig = defaultConfig('custom');
  emptyConfig.districts = 1;
  emptyConfig.playersPerDistrict = 1;
  emptyConfig.districtIdOverride = '';
  assert.doesNotThrow(() => validateConfig(emptyConfig));
  const emptyBot = makeTestBot(emptyConfig);
  assert.equal(emptyBot.bot.districtId, districtIdForIndex(emptyConfig, 0));
  emptyBot.http.close();
});

test('world helpers use current 128-tile / 4096px chunks and 4-tile road', () => {
  assert.equal(CHUNK_SIZE_TILES, 128);
  assert.equal(CHUNK_SIZE_PX, 4096);
  assert.equal(TILE_SIZE_PX, 32);
  assert.deepEqual(chunkFromWorld(0, 0), { chunkX: 0, chunkY: 0 });
  assert.deepEqual(chunkFromWorld(4095, 4095), { chunkX: 0, chunkY: 0 });
  assert.deepEqual(chunkFromWorld(4096, 8192), { chunkX: 1, chunkY: 2 });
  assert.deepEqual(chunkFromWorld(-1, -4097), { chunkX: -1, chunkY: -2 });
  assert.deepEqual(tileCenterWorld(1, 2, 3, 4), { x: (128 + 3) * 32 + 16, y: (256 + 4) * 32 + 16 });
  assert.equal(ROAD_START_TILE, 62);
  assert.equal(ROAD_END_TILE_EXCLUSIVE, 66);
  assert.equal(isRoadLocalTile(62, 10), true);
  assert.equal(isRoadLocalTile(10, 65), true);
  assert.equal(isRoadLocalTile(61, 10), false);
  assert.equal(isRoadLocalTile(10, 66), false);
});
