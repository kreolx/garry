import {
  ActionResult,
  ChunkDescriptor,
  CastSpell,
  ChunkRequest,
  ClearSnow,
  ClientHello,
  DuelChallenge,
  DuelEvent,
  DuelLeaderboard,
  DuelLeaderboardRequest,
  DuelResponse,
  Envelope,
  EnterDoor,
  Error as ProtocolErrorMessage,
  ErrorCode,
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
} from './generated/game.js';

export const PROTOCOL_VERSION = 1;

export const TILE_SIZE_PX = 32;
export const CHUNK_SIZE_TILES = 128;
export const CHUNK_SIZE_PX = CHUNK_SIZE_TILES * TILE_SIZE_PX;
export const DISTRICT_SIZE_CHUNKS = 4;
export const DISTRICT_SIZE_PX = CHUNK_SIZE_PX * DISTRICT_SIZE_CHUNKS;
export const ROAD_WIDTH_TILES = 4;
export const ROAD_START_TILE = (CHUNK_SIZE_TILES - ROAD_WIDTH_TILES) / 2;
export const ROAD_END_TILE_EXCLUSIVE = ROAD_START_TILE + ROAD_WIDTH_TILES;
export const ROAD_CENTER_TILE = CHUNK_SIZE_TILES / 2 - 1;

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

export const MESSAGE_TYPE_NAMES = new Map<number, string>(
  Object.entries(MessageType)
    .filter(([, value]) => typeof value === 'number')
    .map(([name, value]) => [value as number, name.replace(/^MESSAGE_TYPE_/, '')]),
);

export const ERROR_CODE_NAMES = new Map<number, string>(
  Object.entries(ErrorCode)
    .filter(([, value]) => typeof value === 'number')
    .map(([name, value]) => [value as number, name.replace(/^ERROR_CODE_/, '')]),
);

export function messageTypeName(type: number): string {
  return MESSAGE_TYPE_NAMES.get(type) ?? `UNKNOWN_${type}`;
}

export function errorCodeName(code: number): string {
  return ERROR_CODE_NAMES.get(code) ?? `UNKNOWN_${code}`;
}

export interface DecodedEnvelope {
  protocolVersion: number;
  type: MessageType;
  sequence: bigint;
  requestId: string;
  serverTick: bigint;
  payload: unknown;
}

export function encodeEnvelope(
  type: MessageType,
  message: unknown,
  options: { sequence?: bigint; requestId?: string; serverTick?: bigint } = {},
): Uint8Array {
  const codec = codecs.get(type);
  if (!codec) {
    throw new Error(`Unsupported outgoing message type: ${type}`);
  }
  return Envelope.toBinary(Envelope.create({
    protocolVersion: PROTOCOL_VERSION,
    type,
    sequence: options.sequence ?? 0n,
    requestId: options.requestId ?? '',
    serverTick: options.serverTick ?? 0n,
    payload: codec.toBinary(message),
  }));
}

export function decodeEnvelope(bytes: Uint8Array, maxBytes = 1_048_576): DecodedEnvelope {
  if (bytes.byteLength === 0) {
    throw new Error('Empty WebSocket binary frame');
  }
  if (bytes.byteLength > maxBytes) {
    throw new Error(`Frame exceeds limit (${bytes.byteLength} > ${maxBytes} bytes)`);
  }
  const envelope = Envelope.fromBinary(bytes);
  if (envelope.protocolVersion !== PROTOCOL_VERSION) {
    throw new Error(`Unsupported envelope protocol_version=${envelope.protocolVersion}`);
  }
  const codec = codecs.get(envelope.type);
  if (!codec) {
    throw new Error(`Unknown envelope message type: ${envelope.type}`);
  }
  return {
    protocolVersion: envelope.protocolVersion,
    type: envelope.type,
    sequence: envelope.sequence,
    requestId: envelope.requestId,
    serverTick: envelope.serverTick,
    payload: codec.fromBinary(envelope.payload),
  };
}

export function uuid(): string {
  return crypto.randomUUID();
}

export function chunkFromWorld(x: number, y: number): { chunkX: number; chunkY: number } {
  const tileX = Math.floor(x / TILE_SIZE_PX);
  const tileY = Math.floor(y / TILE_SIZE_PX);
  return {
    chunkX: Math.floor(tileX / CHUNK_SIZE_TILES),
    chunkY: Math.floor(tileY / CHUNK_SIZE_TILES),
  };
}

export function tileCenterWorld(chunkX: number, chunkY: number, localX: number, localY: number): { x: number; y: number } {
  return {
    x: (chunkX * CHUNK_SIZE_TILES + localX) * TILE_SIZE_PX + TILE_SIZE_PX / 2,
    y: (chunkY * CHUNK_SIZE_TILES + localY) * TILE_SIZE_PX + TILE_SIZE_PX / 2,
  };
}

export function floorMod(value: number, divisor: number): number {
  return ((value % divisor) + divisor) % divisor;
}

export function isRoadLocalTile(localX: number, localY: number): boolean {
  const xRoad = localX >= ROAD_START_TILE && localX < ROAD_END_TILE_EXCLUSIVE;
  const yRoad = localY >= ROAD_START_TILE && localY < ROAD_END_TILE_EXCLUSIVE;
  return xRoad || yRoad;
}

export function clamp(value: number, min: number, max: number): number {
  return Math.max(min, Math.min(max, value));
}
