import {
  ActionResult,
  ChunkDescriptor,
  ChunkRequest,
  ClearSnow,
  CastSpell,
  ClientHello,
  DuelChallenge,
  DuelEvent,
  DuelLeaderboard,
  DuelLeaderboardRequest,
  DuelResponse,
  Envelope,
  EnterDoor,
  Error as ProtocolErrorMessage,
  ExitInterior,
  InputCommand,
  InstanceAssigned,
  InteractionRequest,
  JoinWorld,
  MagicState,
  ManaState,
  MessageType,
  MiniGameCommand,
  MiniGameEnd,
  MiniGameJoin,
  MiniGameState,
  Ping,
  Pong,
  ProgressionState,
  PurchaseRequest,
  PurchaseResult,
  ResyncRequest,
  SelectProgressionSpell,
  ShopCatalog,
  Snapshot,
  SnapshotAck,
  SpellEffect,
  ThrowSnowball,
  TransferBegin,
  TransferComplete,
  WalletBalance,
  Welcome,
} from '../generated/game';
import { PROTOCOL_VERSION } from '../config';

export class ProtocolDecodeError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'ProtocolDecodeError';
  }
}

interface MessageCodec<T> {
  toBinary(message: T): Uint8Array;
  fromBinary(bytes: Uint8Array): T;
}

const codecs = new Map<MessageType, MessageCodec<unknown>>([
  [MessageType.CLIENT_HELLO, ClientHello],
  [MessageType.WELCOME, Welcome],
  [MessageType.JOIN_WORLD, JoinWorld],
  [MessageType.INSTANCE_ASSIGNED, InstanceAssigned],
  [MessageType.INPUT_COMMAND, InputCommand],
  [MessageType.SNAPSHOT, Snapshot],
  [MessageType.SNAPSHOT_ACK, SnapshotAck],
  [MessageType.ENTER_DOOR, EnterDoor],
  [MessageType.EXIT_INTERIOR, ExitInterior],
  [MessageType.INTERACTION_REQUEST, InteractionRequest],
  [MessageType.ACTION_RESULT, ActionResult],
  [MessageType.THROW_SNOWBALL, ThrowSnowball],
  [MessageType.CLEAR_SNOW, ClearSnow],
  [MessageType.CHUNK_REQUEST, ChunkRequest],
  [MessageType.CHUNK_DESCRIPTOR, ChunkDescriptor],
  [MessageType.TRANSFER_BEGIN, TransferBegin],
  [MessageType.TRANSFER_COMPLETE, TransferComplete],
  [MessageType.MINI_GAME_JOIN, MiniGameJoin],
  [MessageType.MINI_GAME_COMMAND, MiniGameCommand],
  [MessageType.MINI_GAME_STATE, MiniGameState],
  [MessageType.MINI_GAME_END, MiniGameEnd],
  [MessageType.SHOP_CATALOG, ShopCatalog],
  [MessageType.PURCHASE_REQUEST, PurchaseRequest],
  [MessageType.PURCHASE_RESULT, PurchaseResult],
  [MessageType.WALLET_BALANCE, WalletBalance],
  [MessageType.PING, Ping],
  [MessageType.PONG, Pong],
  [MessageType.RESYNC_REQUEST, ResyncRequest],
  [MessageType.MAGIC_STATE, MagicState],
  [MessageType.MANA_STATE, ManaState],
  [MessageType.PROGRESSION_STATE, ProgressionState],
  [MessageType.SELECT_PROGRESSION_SPELL, SelectProgressionSpell],
  [MessageType.CAST_SPELL, CastSpell],
  [MessageType.SPELL_EFFECT, SpellEffect],
  [MessageType.DUEL_CHALLENGE, DuelChallenge],
  [MessageType.DUEL_RESPONSE, DuelResponse],
  [MessageType.DUEL_EVENT, DuelEvent],
  [MessageType.DUEL_LEADERBOARD_REQUEST, DuelLeaderboardRequest],
  [MessageType.DUEL_LEADERBOARD, DuelLeaderboard],
  [MessageType.ERROR, ProtocolErrorMessage],
]);

export interface DecodedEnvelope<T = unknown> {
  protocolVersion: number;
  type: MessageType;
  sequence: bigint;
  requestId: string;
  serverTick: bigint;
  payload: T;
}

export interface EncodeOptions {
  sequence?: bigint | number;
  requestId?: string;
  serverTick?: bigint | number;
}

export function encodeEnvelope<T>(type: MessageType, message: T, options: EncodeOptions = {}): Uint8Array {
  const codec = codecs.get(type);
  if (!codec) {
    throw new ProtocolDecodeError(`Unsupported outgoing message type: ${type}`);
  }
  const envelope = Envelope.create({
    protocolVersion: PROTOCOL_VERSION,
    type,
    sequence: toUint64(options.sequence ?? 0n),
    requestId: options.requestId ?? '',
    serverTick: toUint64(options.serverTick ?? 0n),
    payload: codec.toBinary(message),
  });
  return Envelope.toBinary(envelope);
}

export function decodeEnvelope(data: ArrayBuffer | Uint8Array | DataView, maxBytes = 1_048_576): DecodedEnvelope {
  const bytes = data instanceof Uint8Array
    ? data
    : data instanceof ArrayBuffer
      ? new Uint8Array(data)
      : new Uint8Array(data.buffer, data.byteOffset, data.byteLength);

  if (bytes.byteLength === 0) {
    throw new ProtocolDecodeError('Empty WebSocket frame.');
  }
  if (bytes.byteLength > maxBytes) {
    throw new ProtocolDecodeError(`Frame exceeds limit (${bytes.byteLength} > ${maxBytes} bytes).`);
  }

  let envelope: Envelope;
  try {
    envelope = Envelope.fromBinary(bytes);
  } catch (error) {
    throw new ProtocolDecodeError(`Malformed envelope: ${error instanceof Error ? error.message : String(error)}`);
  }

  if (envelope.protocolVersion !== PROTOCOL_VERSION) {
    throw new ProtocolDecodeError(`Unsupported protocol version ${envelope.protocolVersion}; expected ${PROTOCOL_VERSION}.`);
  }
  if (envelope.type === MessageType.UNSPECIFIED) {
    throw new ProtocolDecodeError('Envelope message type is unspecified.');
  }

  const codec = codecs.get(envelope.type);
  if (!codec) {
    throw new ProtocolDecodeError(`Unknown envelope message type: ${envelope.type}`);
  }

  let payload: unknown;
  try {
    payload = codec.fromBinary(envelope.payload);
  } catch (error) {
    throw new ProtocolDecodeError(`Malformed payload for type ${envelope.type}: ${error instanceof Error ? error.message : String(error)}`);
  }

  return {
    protocolVersion: envelope.protocolVersion,
    type: envelope.type,
    sequence: envelope.sequence,
    requestId: envelope.requestId,
    serverTick: envelope.serverTick,
    payload,
  };
}

export function toUint64(value: number | bigint): bigint {
  if (typeof value === 'bigint') {
    if (value < 0n) {
      throw new RangeError('uint64 cannot be negative.');
    }
    return value;
  }
  if (!Number.isFinite(value) || value < 0) {
    throw new RangeError(`Cannot convert ${value} to uint64.`);
  }
  return BigInt(Math.floor(value));
}

export function uint64ToSafeNumber(value: bigint, fieldName = 'uint64'): number {
  if (value < 0n) {
    throw new RangeError(`${fieldName} cannot be negative.`);
  }
  if (value > BigInt(Number.MAX_SAFE_INTEGER)) {
    throw new RangeError(`${fieldName} exceeds Number.MAX_SAFE_INTEGER: ${value}.`);
  }
  return Number(value);
}

export function uint64ToClampedNumber(value: bigint): number {
  if (value <= 0n) {
    return 0;
  }
  if (value >= BigInt(Number.MAX_SAFE_INTEGER)) {
    return Number.MAX_SAFE_INTEGER;
  }
  return Number(value);
}

export function compareUint64(a: bigint, b: bigint): number {
  return a < b ? -1 : a > b ? 1 : 0;
}

export function createId(): string {
  if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') {
    return crypto.randomUUID();
  }
  const bytes = new Uint8Array(16);
  if (typeof crypto !== 'undefined' && typeof crypto.getRandomValues === 'function') {
    crypto.getRandomValues(bytes);
  } else {
    for (let i = 0; i < bytes.length; i += 1) {
      bytes[i] = Math.floor(Math.random() * 256);
    }
  }
  bytes[6] = (bytes[6] & 0x0f) | 0x40;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  const hex = Array.from(bytes, (b) => b.toString(16).padStart(2, '0')).join('');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}
