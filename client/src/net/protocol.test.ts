import { describe, expect, it } from 'vitest';
import {
  CastSpell,
  ChunkRequest,
  ClientHello,
  ClearSnow,
  Envelope,
  ErrorCode,
  InputCommand,
  MagicState,
  MessageType,
  MiniGameCommand,
  PurchaseRequest,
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
  });
});
