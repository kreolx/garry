import {
  ErrorCode,
  InteriorDescriptor,
  MiniGameEnd,
  MiniGameKind,
  MiniGameState,
  PlayerState,
  PurchaseResult,
  ActionResult,
  ShopItem,
  WalletBalance,
} from '../generated/game';
import { InterpolatedPlayer, InterpolatedSnowball } from './interpolation';
import { CachedChunk, type SnowChunkChange } from './chunkCache';

export type ConnectionStatus =
  | 'idle'
  | 'connecting'
  | 'authenticating'
  | 'joining'
  | 'connected'
  | 'reconnecting'
  | 'transferring'
  | 'error';

export interface InstanceInfo {
  districtId: string;
  instanceId: string;
  originChunkX: number;
  originChunkY: number;
  worldSeed: bigint;
  generatorVersion: number;
}

export interface WalletState {
  galleons: bigint;
  tickets: bigint;
  version: bigint;
}

export interface ActiveEffect {
  key: string;
  text: string;
  expiresAt: number;
}

export interface MiniGameSession {
  matchId: string;
  gameKind: MiniGameKind;
  state: MiniGameState | null;
  end: MiniGameEnd | null;
  updatedAt: number;
}

export interface ServerErrorInfo {
  code: ErrorCode;
  message: string;
  fatal: boolean;
  at: number;
}

export interface WorldEvents {
  status: { status: ConnectionStatus; message: string };
  welcome: { playerId: string; displayName: string };
  instance: InstanceInfo;
  snapshot: { serverTick: bigint; isFull: boolean };
  snow: { chunkKeys: string[]; changes?: SnowChunkChange[] };
  chunk: CachedChunk;
  wallet: WalletState;
  catalog: ShopItem[];
  purchase: PurchaseResult;
  action: ActionResult;
  error: ServerErrorInfo;
  interior: { interiorId: string; interior: InteriorDescriptor | null };
  'minigame-state': MiniGameSession;
  'minigame-end': MiniGameSession;
  hit: { playerId: string; hits: number; previousHits: number };
  appearance: { equippedCosmetics: Record<string, string> };
  notice: { message: string; tone: 'info' | 'success' | 'warning' | 'error' };
}

export class WorldStore {
  status: ConnectionStatus = 'idle';
  statusMessage = '';
  playerId = '';
  displayName = '';
  fencingSessionId = 0n;
  tickRateHz = 20;
  snapshotRateHz = 10;
  maxEnvelopeBytes = 65_536;

  instance: InstanceInfo | null = null;
  preferredInstanceId = '';
  latencyMs = 0;
  serverTick = 0n;
  lastSnapshotAt = 0;
  connectedPlayers = 0;

  wallet: WalletState | null = null;
  catalog: ShopItem[] = [];
  catalogVersion = 0n;
  equippedCosmetics: Record<string, string> = {};

  interiorId = '';
  currentInterior: InteriorDescriptor | null = null;
  seatId = '';
  selfState: PlayerState | null = null;
  interactionTarget: { type: string; id: string; label: string } | null = null;

  readonly players = new Map<string, InterpolatedPlayer>();
  readonly snowballs = new Map<string, InterpolatedSnowball>();
  readonly interiors = new Map<string, InteriorDescriptor>();
  readonly activeEffects: ActiveEffect[] = [];
  minigame: MiniGameSession | null = null;
  lastError: ServerErrorInfo | null = null;
  instanceNotice = '';

  private readonly listeners: { [K in keyof WorldEvents]: Set<(payload: WorldEvents[K]) => void> } = {
    status: new Set(),
    welcome: new Set(),
    instance: new Set(),
    snapshot: new Set(),
    snow: new Set(),
    chunk: new Set(),
    wallet: new Set(),
    catalog: new Set(),
    purchase: new Set(),
    action: new Set(),
    error: new Set(),
    interior: new Set(),
    'minigame-state': new Set(),
    'minigame-end': new Set(),
    hit: new Set(),
    appearance: new Set(),
    notice: new Set(),
  };

  on<K extends keyof WorldEvents>(event: K, listener: (payload: WorldEvents[K]) => void): () => void {
    this.listeners[event].add(listener);
    return () => this.listeners[event].delete(listener);
  }

  emit<K extends keyof WorldEvents>(event: K, payload: WorldEvents[K]): void {
    for (const listener of this.listeners[event]) {
      listener(payload);
    }
  }

  setStatus(status: ConnectionStatus, message = ''): void {
    this.status = status;
    this.statusMessage = message;
    this.emit('status', { status, message });
  }

  setInstance(info: InstanceInfo): void {
    const previous = this.instance?.instanceId;
    this.instance = info;
    if (previous && previous !== info.instanceId) {
      this.interiors.clear();
      this.emit('notice', {
        message: `Вы перенесены в экземпляр ${shortInstanceId(info.instanceId)} района ${info.districtId}.`,
        tone: 'info',
      });
    }
    this.emit('instance', info);
  }

  updateWallet(balance: WalletBalance): void {
    this.wallet = {
      galleons: balance.galleons,
      tickets: balance.tickets,
      version: balance.version,
    };
    this.emit('wallet', this.wallet);
  }

  setEquippedCosmetics(equipped: Record<string, string>): void {
    this.equippedCosmetics = { ...equipped };
    this.emit('appearance', { equippedCosmetics: this.equippedCosmetics });
  }

  clearMinigame(): void {
    this.minigame = null;
    try {
      sessionStorage.removeItem('hogsmeade.activeMatch');
    } catch {
      // ignore storage errors
    }
  }

  setInterior(interiorId: string): void {
    if (this.interiorId === interiorId) return;
    this.interiorId = interiorId;
    this.currentInterior = interiorId ? this.interiors.get(interiorId) ?? null : null;
    this.emit('interior', { interiorId, interior: this.currentInterior });
  }

  registerInterior(interior: InteriorDescriptor): void {
    this.interiors.set(interior.interiorId, interior);
    if (this.interiorId === interior.interiorId) {
      this.currentInterior = interior;
    }
  }

  addEffect(key: string, text: string, durationSeconds: number): void {
    const now = performance.now();
    const existing = this.activeEffects.find((e) => e.key === key);
    const expiresAt = now + Math.max(1, durationSeconds) * 1000;
    if (existing) {
      existing.expiresAt = Math.max(existing.expiresAt, expiresAt);
      existing.text = text;
    } else {
      this.activeEffects.push({ key, text, expiresAt });
    }
  }

  pruneEffects(now: number): void {
    for (let i = this.activeEffects.length - 1; i >= 0; i -= 1) {
      if (this.activeEffects[i].expiresAt <= now) {
        this.activeEffects.splice(i, 1);
      }
    }
  }
}

export function shortInstanceId(instanceId: string): string {
  if (instanceId.length <= 12) return instanceId;
  return `${instanceId.slice(0, 8)}…${instanceId.slice(-4)}`;
}

export const worldStore = new WorldStore();
