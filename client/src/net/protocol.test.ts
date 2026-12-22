import { describe, expect, it } from 'vitest';
import {
  CastSpell,
  ChunkRequest,
  ClientHello,
  ClearSnow,
  DuelChallenge,
  DuelEvent,
  DuelEventKind,
  DuelLeaderboard,
  DuelLeaderboardRequest,
  DuelResponse,
  Envelope,
  ErrorCode,
  InputCommand,
  InteractionKind,
  MagicState,
  ManaState,
  MessageType,
  MiniGameCommand,
  ProgressionState,
  PurchaseRequest,
  SelectProgressionSpell,
  Snapshot,
  SpellEffect,
  ThrowSnowball,
  TransferBegin,
  TransferComplete,
  WalletBalance,
} from '../generated/game';
import {
  compareUint64,
  decodeEnvelope,
  encodeEnvelope,
  ProtocolDecodeError,
  toUint64,
  uint64ToClampedNumber,
  uint64ToSafeNumber,
} from './protocol';
import { PROTOCOL_VERSION } from '../config';

describe('protocol codec', () => {
  it('roundtrips ClientHello inside Envelope', () => {
    const hello = ClientHello.create({
      protocolVersion: PROTOCOL_VERSION,
      sessionToken: '',
      clientBuild: 'test-build',
      deviceLabel: 'vitest',
    });
    const bytes = encodeEnvelope(MessageType.CLIENT_HELLO, hello, { sequence: 7n, requestId: 'req-1' });
    const decoded = decodeEnvelope(bytes);
    expect(decoded.type).toBe(MessageType.CLIENT_HELLO);
    expect(decoded.sequence).toBe(7n);
    expect(decoded.requestId).toBe('req-1');
    const payload = decoded.payload as ClientHello;
    expect(payload.protocolVersion).toBe(1);
    expect(payload.clientBuild).toBe('test-build');
    expect(payload.deviceLabel).toBe('vitest');
  });

  it('preserves uint64 values above Number.MAX_SAFE_INTEGER across fencing, ticks and sequences', () => {
    const huge = 9_007_199_254_740_993n; // 2^53 + 1
    const transfer = TransferBegin.create({
      transferId: 'tr-1',
      districtId: '0,0',
      instanceId: 'inst-2',
      endpointUrl: 'ws://localhost:8080/ws',
      transferToken: 'tok',
      fencingSessionId: huge,
    });
    const completeBytes = encodeEnvelope(
      MessageType.TRANSFER_COMPLETE,
      TransferComplete.create({ transferId: 'tr-1', fencingSessionId: huge }),
      { sequence: huge, serverTick: huge },
    );
    const beginBytes = encodeEnvelope(MessageType.TRANSFER_BEGIN, transfer, { sequence: 1n });

    const complete = decodeEnvelope(completeBytes);
    expect(complete.sequence).toBe(huge);
    expect(complete.serverTick).toBe(huge);
    expect((complete.payload as TransferComplete).fencingSessionId).toBe(huge);
    expect((decodeEnvelope(beginBytes).payload as TransferBegin).fencingSessionId).toBe(huge);
    expect(compareUint64(huge, huge - 1n)).toBe(1);
  });

  it('converts uint64 safely without silent precision loss', () => {
    expect(uint64ToSafeNumber(42n)).toBe(42);
    expect(() => uint64ToSafeNumber(9_007_199_254_740_993n)).toThrow(RangeError);
    expect(uint64ToClampedNumber(9_007_199_254_740_993n)).toBe(Number.MAX_SAFE_INTEGER);
    expect(uint64ToClampedNumber(0n)).toBe(0);
    expect(toUint64(12.9)).toBe(12n);
    expect(() => toUint64(-1)).toThrow(RangeError);
    expect(() => toUint64(Number.NaN)).toThrow(RangeError);
  });

  it('encodes gameplay and economy payloads with matching types', () => {
    const frames = [
      encodeEnvelope(MessageType.INPUT_COMMAND, InputCommand.create({ inputSeq: 3n, moveX: -0.5, moveY: 1, clientTick: 10n })),
      encodeEnvelope(MessageType.SNAPSHOT, Snapshot.create({ baseTick: 0n, isFull: true, lastProcessedInputSeq: 3n })),
      encodeEnvelope(MessageType.CHUNK_REQUEST, ChunkRequest.create({ chunkX: -2, chunkY: 3 })),
      encodeEnvelope(MessageType.CLEAR_SNOW, ClearSnow.create({ inputSeq: 4n, chunkX: 1, chunkY: 1, tile: { x: 5, y: 6 }, active: true })),
      encodeEnvelope(MessageType.THROW_SNOWBALL, ThrowSnowball.create({ inputSeq: 5n, targetPosition: { x: 100, y: 200 } })),
      encodeEnvelope(MessageType.MINI_GAME_COMMAND, MiniGameCommand.create({ matchId: 'mg-1', commandSeq: 1n, commandJson: '{"type":"flip","cardId":"c1"}' })),
      encodeEnvelope(MessageType.PURCHASE_REQUEST, PurchaseRequest.create({ itemId: 'butterbeer', quantity: 1, idempotencyKey: 'key-1' })),
      encodeEnvelope(MessageType.WALLET_BALANCE, WalletBalance.create({ galleons: 100n, tickets: 3n, version: 2n })),
    ];
    const types = frames.map((f) => decodeEnvelope(f).type);
    expect(types).toEqual([
      MessageType.INPUT_COMMAND,
      MessageType.SNAPSHOT,
      MessageType.CHUNK_REQUEST,
      MessageType.CLEAR_SNOW,
      MessageType.THROW_SNOWBALL,
      MessageType.MINI_GAME_COMMAND,
      MessageType.PURCHASE_REQUEST,
      MessageType.WALLET_BALANCE,
    ]);
    const wallet = decodeEnvelope(frames[7]).payload as WalletBalance;
    expect(wallet.galleons).toBe(100n);
    expect(wallet.tickets).toBe(3n);
  });

  it('roundtrips magic catalog, cast command and server effect', () => {
    const cast = decodeEnvelope(encodeEnvelope(MessageType.CAST_SPELL, CastSpell.create({
      inputSeq: 9n,
      spellId: 'snowman',
      targetPosition: { x: 944, y: 1040 },
    })));
    expect((cast.payload as CastSpell).spellId).toBe('snowman');
    expect((cast.payload as CastSpell).inputSeq).toBe(9n);

    const state = decodeEnvelope(encodeEnvelope(MessageType.MAGIC_STATE, MagicState.create({
      activeWandId: 'wand_rowan',
      spells: [{ spellId: 'light', name: 'Свет', iconKey: '✨', learned: true }],
      wands: [{ itemId: 'wand_rowan', speed: 1, power: 1, duration: 1, owned: true }],
    })));
    expect((state.payload as MagicState).spells[0].learned).toBe(true);

    const effect = decodeEnvelope(encodeEnvelope(MessageType.SPELL_EFFECT, SpellEffect.create({
      effectId: 'fx-1',
      spellId: 'light',
      ownerPlayerId: 'player-1',
      expiresAtUnixMs: 123456n,
      power: 1.5,
    })));
    expect((effect.payload as SpellEffect).expiresAtUnixMs).toBe(123456n);
    expect((effect.payload as SpellEffect).power).toBe(1.5);
  });

  it('roundtrips mana state as a standalone frame and inside MagicState', () => {
    const mana = ManaState.create({ currentMana: 42.5, maxMana: 120, regenerationPercentPerMinute: 10 });
    const standalone = decodeEnvelope(encodeEnvelope(MessageType.MANA_STATE, mana, { serverTick: 77n }));
    expect(standalone.type).toBe(MessageType.MANA_STATE);
    expect(standalone.serverTick).toBe(77n);
    expect(standalone.payload as ManaState).toEqual({
      currentMana: 42.5,
      maxMana: 120,
      regenerationPercentPerMinute: 10,
    });

    const magic = decodeEnvelope(encodeEnvelope(MessageType.MAGIC_STATE, MagicState.create({
      activeWandId: 'wand_rowan',
      wands: [{ itemId: 'wand_rowan', speed: 1, power: 1, duration: 1, owned: true, manaCostMultiplier: 0.8, maxManaBonus: 20 }],
      spells: [{ spellId: 'light', name: 'Свет', iconKey: '✨', learned: true, manaCost: 6, maxManaBonus: 5 }],
      mana: { currentMana: 10, maxMana: 100, regenerationPercentPerMinute: 12 },
    })));
    const magicPayload = magic.payload as MagicState;
    expect(magicPayload.mana?.currentMana).toBe(10);
    expect(magicPayload.mana?.regenerationPercentPerMinute).toBe(12);
    expect(magicPayload.wands[0].manaCostMultiplier).toBeCloseTo(0.8);
    expect(magicPayload.wands[0].maxManaBonus).toBe(20);
    expect(magicPayload.spells[0].manaCost).toBe(6);
    expect(magicPayload.spells[0].maxManaBonus).toBe(5);
  });

  it('rejects empty, oversized, wrong-version and unspecified frames', () => {
    expect(() => decodeEnvelope(new Uint8Array(0))).toThrow(ProtocolDecodeError);
    expect(() => decodeEnvelope(new Uint8Array(64), 32)).toThrow(ProtocolDecodeError);

    const wrongVersion = Envelope.toBinary(Envelope.create({
      protocolVersion: 99,
      type: MessageType.PING,
      payload: new Uint8Array(0),
    }));
    expect(() => decodeEnvelope(wrongVersion)).toThrow(/protocol version/i);

    const unspecified = Envelope.toBinary(Envelope.create({
      protocolVersion: 1,
      type: MessageType.UNSPECIFIED,
    }));
    expect(() => decodeEnvelope(unspecified)).toThrow(/unspecified/i);

    const unknownType = Envelope.toBinary(Envelope.create({
      protocolVersion: 1,
      type: 999 as MessageType,
    }));
    expect(() => decodeEnvelope(unknownType)).toThrow(/unknown envelope message type/i);
  });

  it('keeps ErrorCode numeric mapping intact', () => {
    expect(ErrorCode.INSUFFICIENT_FUNDS).toBe(13);
    expect(ErrorCode.IDEMPOTENCY_CONFLICT).toBe(14);
    expect(ErrorCode.RESYNC_REQUIRED).toBe(15);
    expect(ErrorCode.INSUFFICIENT_MANA).toBe(17);
  });

  it('keeps duel MessageType, InteractionKind and DuelEventKind numeric mappings intact', () => {
    expect(MessageType.DUEL_CHALLENGE).toBe(34);
    expect(MessageType.DUEL_RESPONSE).toBe(35);
    expect(MessageType.DUEL_EVENT).toBe(36);
    expect(MessageType.DUEL_LEADERBOARD_REQUEST).toBe(37);
    expect(MessageType.DUEL_LEADERBOARD).toBe(38);
    expect(InteractionKind.DUEL_CHALLENGE).toBe(7);

    expect(DuelEventKind.UNSPECIFIED).toBe(0);
    expect(DuelEventKind.STARTED).toBe(1);
    expect(DuelEventKind.ENDED).toBe(2);
    expect(DuelEventKind.DECLINED).toBe(3);
    expect(DuelEventKind.CANCELLED).toBe(4);
    expect(DuelEventKind.EXPIRED).toBe(5);
  });

  it('roundtrips DuelChallenge preserving bigint expiresAtUnixMs', () => {
    const challenge = DuelChallenge.create({
      challengeId: 'duelch-1',
      challengerPlayerId: 'player-1',
      challengerDisplayName: 'Гарри Поттер',
      expiresAtUnixMs: 1_800_000_000_123n,
    });
    const decoded = decodeEnvelope(encodeEnvelope(MessageType.DUEL_CHALLENGE, challenge, { sequence: 12n, serverTick: 340n }));
    expect(decoded.type).toBe(MessageType.DUEL_CHALLENGE);
    expect(decoded.sequence).toBe(12n);
    expect(decoded.serverTick).toBe(340n);
    const payload = decoded.payload as DuelChallenge;
    expect(payload).toEqual(challenge);
    expect(typeof payload.expiresAtUnixMs).toBe('bigint');
    expect(payload.expiresAtUnixMs).toBe(1_800_000_000_123n);
  });

  it('roundtrips DuelResponse for both accept and decline', () => {
    const accepted = decodeEnvelope(encodeEnvelope(
      MessageType.DUEL_RESPONSE,
      DuelResponse.create({ challengeId: 'duelch-1', accept: true }),
      { requestId: 'duel-resp-1' },
    ));
    expect(accepted.type).toBe(MessageType.DUEL_RESPONSE);
    expect(accepted.requestId).toBe('duel-resp-1');
    expect(accepted.payload as DuelResponse).toEqual({ challengeId: 'duelch-1', accept: true });

    const declined = decodeEnvelope(encodeEnvelope(
      MessageType.DUEL_RESPONSE,
      DuelResponse.create({ challengeId: 'duelch-2', accept: false }),
    ));
    expect(declined.type).toBe(MessageType.DUEL_RESPONSE);
    expect(declined.payload as DuelResponse).toEqual({ challengeId: 'duelch-2', accept: false });
  });

  it('roundtrips DuelEvent started and ended payloads with all fields', () => {
    const started = DuelEvent.create({
      kind: DuelEventKind.STARTED,
      duelId: 'duel-1',
      opponentPlayerId: 'player-2',
      opponentDisplayName: 'Драко Малфой',
    });
    const startedFrame = decodeEnvelope(encodeEnvelope(MessageType.DUEL_EVENT, started));
    expect(startedFrame.type).toBe(MessageType.DUEL_EVENT);
    expect(startedFrame.payload as DuelEvent).toEqual({
      kind: DuelEventKind.STARTED,
      duelId: 'duel-1',
      opponentPlayerId: 'player-2',
      opponentDisplayName: 'Драко Малфой',
      winnerPlayerId: '',
      winnerDisplayName: '',
      loserPlayerId: '',
      loserDisplayName: '',
      galleonsReward: 0n,
      ratingDelta: 0,
      yourRating: 0,
      message: '',
    });

    const ended = DuelEvent.create({
      kind: DuelEventKind.ENDED,
      duelId: 'duel-1',
      opponentPlayerId: 'player-2',
      opponentDisplayName: 'Драко Малфой',
      winnerPlayerId: 'player-1',
      winnerDisplayName: 'Гарри Поттер',
      loserPlayerId: 'player-2',
      loserDisplayName: 'Драко Малфой',
      galleonsReward: 5n,
      ratingDelta: 25,
      yourRating: 1025,
      message: 'Победа в дуэли! +25 рейтинга.',
    });
    const endedFrame = decodeEnvelope(encodeEnvelope(MessageType.DUEL_EVENT, ended));
    expect(endedFrame.type).toBe(MessageType.DUEL_EVENT);
    const payload = endedFrame.payload as DuelEvent;
    expect(payload).toEqual(ended);
    expect(payload.galleonsReward).toBe(5n);
    expect(payload.ratingDelta).toBe(25);
    expect(payload.yourRating).toBe(1025);
  });

  it('roundtrips ProgressionState and SelectProgressionSpell with bigint experience', () => {
    const huge = 9_007_199_254_740_993n; // 2^53 + 1
    const state = ProgressionState.create({
      playerId: 'player-1',
      level: 2,
      totalExperience: huge,
      experience: 10n,
      experienceRequired: 200n,
      offerId: 'offer-1',
      spellChoices: [
        { spellId: 'push', name: 'Толчок', description: 'Отталкивает.', iconKey: 'icon_push', category: 'joke' },
        { spellId: 'stupefy', name: 'Оглушение', description: 'Оглушает.', iconKey: 'icon_stupefy', category: 'damage' },
        { spellId: 'episkey', name: 'Эпискей', description: 'Лечит.', iconKey: 'icon_heal', category: 'healing' },
      ],
    });
    const decoded = decodeEnvelope(encodeEnvelope(MessageType.PROGRESSION_STATE, state, { serverTick: 12n }));
    expect(decoded.type).toBe(MessageType.PROGRESSION_STATE);
    expect(decoded.serverTick).toBe(12n);
    const payload = decoded.payload as ProgressionState;
    expect(payload).toEqual(state);
    expect(payload.totalExperience).toBe(huge);
    expect(typeof payload.totalExperience).toBe('bigint');
    expect(payload.spellChoices).toHaveLength(3);
    expect(payload.spellChoices[1].spellId).toBe('stupefy');
    expect(payload.spellChoices[2].category).toBe('healing');

    const cleared = decodeEnvelope(encodeEnvelope(
      MessageType.PROGRESSION_STATE,
      ProgressionState.create({ playerId: 'player-1', level: 2, totalExperience: huge, experience: 10n, experienceRequired: 200n }),
    )).payload as ProgressionState;
    expect(cleared.offerId).toBe('');
    expect(cleared.spellChoices).toEqual([]);

    const select = decodeEnvelope(encodeEnvelope(
      MessageType.SELECT_PROGRESSION_SPELL,
      SelectProgressionSpell.create({ offerId: 'offer-1', spellId: 'push' }),
      { requestId: 'sel-1' },
    ));
    expect(select.type).toBe(MessageType.SELECT_PROGRESSION_SPELL);
    expect(select.requestId).toBe('sel-1');
    expect(select.payload as SelectProgressionSpell).toEqual({ offerId: 'offer-1', spellId: 'push' });
  });

  it('keeps progression MessageType numeric values 39 and 40 without shifting existing tags', () => {
    expect(MessageType.PROGRESSION_STATE).toBe(39);
    expect(MessageType.SELECT_PROGRESSION_SPELL).toBe(40);
    // Existing neighbours must remain untouched by the additive extension.
    expect(MessageType.DUEL_LEADERBOARD).toBe(38);
    expect(MessageType.CAST_SPELL).toBe(31);
    expect(MessageType.MANA_STATE).toBe(33);
  });

  it('roundtrips DuelLeaderboardRequest and DuelLeaderboard with top and self entries', () => {
    const request = decodeEnvelope(encodeEnvelope(
      MessageType.DUEL_LEADERBOARD_REQUEST,
      DuelLeaderboardRequest.create(),
      { requestId: 'lb-req-1' },
    ));
    expect(request.type).toBe(MessageType.DUEL_LEADERBOARD_REQUEST);
    expect(request.requestId).toBe('lb-req-1');
    expect(request.payload as DuelLeaderboardRequest).toEqual({});

    const leaderboard = DuelLeaderboard.create({
      top: [
        { playerId: 'player-1', displayName: 'Гарри Поттер', rating: 1050, wins: 2, losses: 0, rank: 1 },
        { playerId: 'player-2', displayName: 'Драко Малфой', rating: 1000, wins: 0, losses: 1, rank: 2 },
      ],
      self: { playerId: 'player-2', displayName: 'Драко Малфой', rating: 1000, wins: 0, losses: 1, rank: 2 },
    });
    const decoded = decodeEnvelope(encodeEnvelope(MessageType.DUEL_LEADERBOARD, leaderboard));
    expect(decoded.type).toBe(MessageType.DUEL_LEADERBOARD);
    expect(decoded.payload as DuelLeaderboard).toEqual(leaderboard);

    const empty = decodeEnvelope(encodeEnvelope(
      MessageType.DUEL_LEADERBOARD,
      DuelLeaderboard.create({
        top: [],
        self: { playerId: 'player-3', displayName: 'Новичок', rating: 1000, wins: 0, losses: 0, rank: 1 },
      }),
    )).payload as DuelLeaderboard;
    expect(empty.top).toEqual([]);
    expect(empty.self?.rank).toBe(1);
  });
});
