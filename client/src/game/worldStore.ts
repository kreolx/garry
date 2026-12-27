import {
  DuelChallenge,
  DuelEvent,
  DuelEventKind,
  DuelLeaderboard,
  EnemyState,
  ErrorCode,
  InteriorDescriptor,
  LootDropState,
  MagicState,
  ManaState,
  SpellDescriptor,
  SpellEffect,
  WandDescriptor,
  MiniGameEnd,
  MiniGameKind,
  MiniGameState,
  PlayerState,
  ProgressionState,
  PurchaseResult,
  ActionResult,
  ShopItem,
  WalletBalance,
} from '../generated/game';
import { InterpolatedPlayer, InterpolatedSnowball } from './interpolation';
import { CachedChunk, type SnowChunkChange } from './chunkCache';
import { estimateMana, type ManaView } from './mana';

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

export interface ActiveDuelInfo {
  duelId: string;
  opponentPlayerId: string;
  opponentDisplayName: string;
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
  magic: MagicState;
  mana: ManaState;
  progression: ProgressionState | null;
  'magic-selection': { spellId: string };
  'spell-bar': { spellBar: string[] };
  /** Панель изменил сам игрок (или её нужно впервые сохранить в аккаунт). */
  'spell-bar-edited': { spellBar: string[] };
  'spell-cooldown': { spellId: string };
  'spell-effect': SpellEffect;
  purchase: PurchaseResult;
  action: ActionResult;
  error: ServerErrorInfo;
  interior: { interiorId: string; interior: InteriorDescriptor | null };
  'minigame-state': MiniGameSession;
  'minigame-end': MiniGameSession;
  'duel-challenge': DuelChallenge | null;
  'duel-state': ActiveDuelInfo | null;
  'duel-event': DuelEvent;
  'duel-leaderboard': DuelLeaderboard;
  hit: { playerId: string; hits: number; previousHits: number };
  appearance: { equippedCosmetics: Record<string, string> };
  notice: { message: string; tone: 'info' | 'success' | 'warning' | 'error' };
}

export class WorldStore {
  status: ConnectionStatus = 'idle';
  statusMessage = '';
  playerId = '';
  displayName = '';
  broomActive = false;
  readonly SPELL_BAR_SIZE = 6;
  spellBar: string[] = new Array<string>(6).fill('');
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
  magic: MagicState | null = null;
  mana: ManaState | null = null;
  progression: ProgressionState | null = null;
  manaUpdatedAtMs = 0;
  selectedSpellId = '';
  readonly spellEffects = new Map<string, SpellEffect>();
  readonly spellCooldowns = new Map<string, { startedAt: number; endsAt: number }>();
  equippedCosmetics: Record<string, string> = {};

  interiorId = '';
  currentInterior: InteriorDescriptor | null = null;
  seatId = '';
  selfState: PlayerState | null = null;
  interactionTarget: { type: string; id: string; label: string } | null = null;

  readonly players = new Map<string, InterpolatedPlayer>();
  readonly snowballs = new Map<string, InterpolatedSnowball>();
  readonly enemies = new Map<string, EnemyState>();
  readonly loot = new Map<string, LootDropState>();
  readonly interiors = new Map<string, InteriorDescriptor>();
  readonly activeEffects: ActiveEffect[] = [];
  minigame: MiniGameSession | null = null;
  duelChallenge: DuelChallenge | null = null;
  activeDuel: ActiveDuelInfo | null = null;
  duelLeaderboard: DuelLeaderboard | null = null;
  lastDuelEvent: DuelEvent | null = null;
  lastError: ServerErrorInfo | null = null;
  instanceNotice = '';

  private spellBarLoaded = false;
  private spellBarFromLocal = false;
  private spellBarEdited = false;
  /** undefined — ответ сервера ещё не получен, null — в аккаунте панели нет. */
  private accountSpellBar: string[] | null | undefined = undefined;

  private readonly listeners: { [K in keyof WorldEvents]: Set<(payload: WorldEvents[K]) => void> } = {
    status: new Set(),
    welcome: new Set(),
    instance: new Set(),
    snapshot: new Set(),
    snow: new Set(),
    chunk: new Set(),
    wallet: new Set(),
    catalog: new Set(),
    magic: new Set(),
    mana: new Set(),
    progression: new Set(),
    'magic-selection': new Set(),
    'spell-bar': new Set(),
    'spell-bar-edited': new Set(),
    'spell-cooldown': new Set(),
    'spell-effect': new Set(),
    purchase: new Set(),
    action: new Set(),
    error: new Set(),
    interior: new Set(),
    'minigame-state': new Set(),
    'minigame-end': new Set(),
    'duel-challenge': new Set(),
    'duel-state': new Set(),
    'duel-event': new Set(),
    'duel-leaderboard': new Set(),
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

  setBroomActive(active: boolean): void {
    this.broomActive = active;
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

  setMagic(state: MagicState): void {
    this.magic = state;
    if (this.playerId) {
      this.loadSpellBar(state);
    }
    if (state.mana) {
      this.setMana(state.mana);
    }
    const selected = state.spells.find((spell) => spell.spellId === this.selectedSpellId);
    if (this.selectedSpellId && !selected?.learned) {
      this.selectedSpellId = '';
      this.emit('magic-selection', { spellId: '' });
    }
    this.emit('magic', state);
  }

  setMana(state: ManaState, atMs: number = performance.now()): void {
    this.mana = state;
    this.manaUpdatedAtMs = atMs;
    this.emit('mana', state);
  }

  setProgression(state: ProgressionState | null): void {
    if (state && state.playerId && this.playerId && state.playerId !== this.playerId) {
      return;
    }
    this.progression = state;
    this.emit('progression', state);
  }

  resetProgression(): void {
    if (this.progression === null) return;
    this.progression = null;
    this.emit('progression', null);
  }

  /**
   * Отображаемое состояние манны: авторитетный current плюс локальная оценка
   * регенерации с момента последнего серверного состояния. Оценка не меняет
   * хранимое значение и сбрасывается каждым новым setMana.
   */
  getManaView(nowMs: number = performance.now()): ManaView | null {
    if (!this.mana) return null;
    const { currentMana, maxMana, regenerationPercentPerMinute } = this.mana;
    return {
      currentMana: estimateMana(currentMana, maxMana, regenerationPercentPerMinute, nowMs - this.manaUpdatedAtMs),
      maxMana,
    };
  }

  selectSpell(spellId: string): boolean {
    if (spellId) {
      const spell = this.magic?.spells.find((candidate) => candidate.spellId === spellId);
      if (!spell?.learned) return false;
    }
    this.selectedSpellId = spellId;
    this.emit('magic-selection', { spellId });
    return true;
  }

  setSpellCooldown(spellId: string, cooldownMs: number, nowMs: number = performance.now()): void {
    this.spellCooldowns.set(spellId, { startedAt: nowMs, endsAt: nowMs + cooldownMs });
    this.emit('spell-cooldown', { spellId });
  }

  getSpellCooldown(spellId: string): { startedAt: number; endsAt: number } | null {
    return this.spellCooldowns.get(spellId) ?? null;
  }

  getSelectedSpell(): SpellDescriptor | null {
    return this.magic?.spells.find((spell) => spell.spellId === this.selectedSpellId && spell.learned) ?? null;
  }

  loadSpellBar(magic: MagicState): void {
    if (this.spellBarLoaded) return;
    this.spellBarLoaded = true;
    this.magic = magic;
    const local = this.accountSpellBar ? null : this.readSavedSpellBar();
    const saved = this.accountSpellBar ?? local;
    this.spellBarFromLocal = local !== null;
    let next = new Array<string>(this.SPELL_BAR_SIZE).fill('');
    if (saved) {
      next = this.sanitizeSpellBar(saved);
    } else {
      const auto = magic.spells.filter((spell) => spell.learned).slice(0, this.SPELL_BAR_SIZE);
      for (let i = 0; i < auto.length; i += 1) {
        next[i] = auto[i].spellId;
      }
    }
    this.spellBar = next;
    this.persistSpellBar();
    this.emitSpellBar();
    this.migrateLocalSpellBar();
  }

  /**
   * Панель из аккаунта главнее локальной копии, если игрок не успел изменить её в этой сессии.
   * null — в аккаунте её ещё нет: тогда туда уходит панель, сохранённая раньше в этом браузере.
   */
  applyAccountSpellBar(spellBar: string[] | null): void {
    this.accountSpellBar = spellBar;
    if (!this.spellBarLoaded || this.spellBarEdited) return;
    if (!spellBar) {
      this.migrateLocalSpellBar();
      return;
    }
    this.spellBar = this.sanitizeSpellBar(spellBar);
    this.persistSpellBar();
    this.emitSpellBar();
  }

  resetSpellBar(): void {
    this.spellBarLoaded = false;
    this.spellBarFromLocal = false;
    this.spellBarEdited = false;
    this.accountSpellBar = undefined;
    this.spellBar = new Array<string>(this.SPELL_BAR_SIZE).fill('');
  }

  private migrateLocalSpellBar(): void {
    if (this.accountSpellBar !== null || !this.spellBarFromLocal || this.spellBarEdited) return;
    this.spellBarFromLocal = false;
    this.emit('spell-bar-edited', { spellBar: [...this.spellBar] });
  }

  private sanitizeSpellBar(source: readonly string[]): string[] {
    return Array.from({ length: this.SPELL_BAR_SIZE }, (_, index) => {
      const spellId = source[index];
      return spellId && this.isLearnedSpell(spellId) ? spellId : '';
    });
  }

  setBarSlot(index: number, spellId: string): void {
    const target = this.normalizeBarIndex(index);
    if (target === null) return;
    if (spellId && !this.isLearnedSpell(spellId)) return;
    this.spellBar[target] = spellId;
    this.commitSpellBar();
  }

  clearBarSlot(index: number): void {
    const target = this.normalizeBarIndex(index);
    if (target === null) return;
    this.spellBar[target] = '';
    this.commitSpellBar();
  }

  moveBarSlot(from: number, to: number): void {
    const source = this.normalizeBarIndex(from);
    const target = this.normalizeBarIndex(to);
    if (source === null || target === null || source === target) return;
    const [entry] = this.spellBar.splice(source, 1);
    this.spellBar.splice(target, 0, entry);
    this.commitSpellBar();
  }

  addSpellToBar(spellId: string): boolean {
    if (!this.isLearnedSpell(spellId)) return false;
    const index = this.spellBar.indexOf('');
    if (index === -1) return false;
    this.spellBar[index] = spellId;
    this.commitSpellBar();
    return true;
  }

  selectBarSlot(index: number): void {
    const target = this.normalizeBarIndex(index);
    if (target === null) return;
    this.selectSpell(this.spellBar[target] || '');
  }

  private commitSpellBar(): void {
    this.spellBarEdited = true;
    this.persistSpellBar();
    this.emitSpellBar();
    this.emit('spell-bar-edited', { spellBar: [...this.spellBar] });
  }

  private emitSpellBar(): void {
    this.emit('spell-bar', { spellBar: [...this.spellBar] });
  }

  private normalizeBarIndex(index: number): number | null {
    if (!Number.isFinite(index)) return null;
    return Math.max(0, Math.min(this.SPELL_BAR_SIZE - 1, Math.trunc(index)));
  }

  private isLearnedSpell(spellId: string): boolean {
    return this.magic?.spells.some((spell) => spell.spellId === spellId && spell.learned) ?? false;
  }

  private spellBarStorageKey(): string {
    return `hogsmeade.spellBar.${this.playerId}`;
  }

  private readSavedSpellBar(): string[] | null {
    if (!this.playerId) return null;
    try {
      if (typeof localStorage === 'undefined') return null;
      const raw = localStorage.getItem(this.spellBarStorageKey());
      if (!raw) return null;
      const parsed = JSON.parse(raw) as unknown;
      if (!Array.isArray(parsed)) return null;
      return parsed.map((value) => (typeof value === 'string' ? value : ''));
    } catch {
      return null;
    }
  }

  private persistSpellBar(): void {
    if (!this.playerId) return;
    try {
      if (typeof localStorage === 'undefined') return;
      localStorage.setItem(this.spellBarStorageKey(), JSON.stringify(this.spellBar));
    } catch {
      // ignore storage errors
    }
  }

  getActiveWand(): WandDescriptor | null {
    return this.magic?.wands.find((wand) => wand.itemId === this.magic?.activeWandId) ?? null;
  }

  addSpellEffect(effect: SpellEffect): void {
    if (this.spellEffects.size >= 128 && !this.spellEffects.has(effect.effectId)) {
      const oldest = this.spellEffects.keys().next().value;
      if (oldest !== undefined) this.spellEffects.delete(oldest);
    }
    this.spellEffects.set(effect.effectId, effect);
    this.emit('spell-effect', effect);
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

  setDuelChallenge(challenge: DuelChallenge | null): void {
    this.duelChallenge = challenge;
    this.emit('duel-challenge', challenge);
  }

  setActiveDuel(duel: ActiveDuelInfo | null): void {
    this.activeDuel = duel;
    this.emit('duel-state', duel);
  }

  setDuelLeaderboard(leaderboard: DuelLeaderboard): void {
    this.duelLeaderboard = leaderboard;
    this.emit('duel-leaderboard', leaderboard);
  }

  applyDuelEvent(event: DuelEvent): void {
    this.lastDuelEvent = event;
    if (event.kind === DuelEventKind.STARTED) {
      if (this.duelChallenge) this.setDuelChallenge(null);
      this.setActiveDuel({
        duelId: event.duelId,
        opponentPlayerId: event.opponentPlayerId,
        opponentDisplayName: event.opponentDisplayName,
      });
    } else {
      if (this.activeDuel && this.activeDuel.duelId === event.duelId) this.setActiveDuel(null);
      if (
        event.kind === DuelEventKind.DECLINED
        || event.kind === DuelEventKind.CANCELLED
        || event.kind === DuelEventKind.EXPIRED
      ) {
        if (this.duelChallenge) this.setDuelChallenge(null);
      }
    }
    this.emit('duel-event', event);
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
