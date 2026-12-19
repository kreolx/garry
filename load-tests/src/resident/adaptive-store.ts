import { mkdir, rename, unlink, writeFile } from 'node:fs/promises';
import { existsSync, readFileSync } from 'node:fs';
import path from 'node:path';
import type { SpellDescriptor } from '../generated/game.js';
import {
  errorMessage,
  type BotBehaviorOutcome,
  type DuelSpellSelector,
  type HeadlessBotLike,
} from './types.js';

export const DUEL_SPELL_KEY_PREFIX = 'duel.spell.';

export interface StrategyStats {
  attempts: number;
  successes: number;
  failures: number;
  totalReward: number;
  meanReward: number;
  lastReward: number;
  lastUpdated: number;
}

export interface AdaptiveStrategyStoreOptions {
  /** Optional JSON file for durable learning across restarts. */
  filePath?: string;
  /** Debounce delay for background saves; bounded writes, never one per outcome. */
  autoSaveMs?: number;
  /** UCB1 exploration coefficient. */
  explorationC?: number;
  now?: () => number;
  /** Used to randomize exploration among untried candidates. */
  rng?: () => number;
  onWarning?: (message: string) => void;
}

interface PersistedStat {
  attempts?: unknown;
  successes?: unknown;
  failures?: unknown;
  totalReward?: unknown;
  meanReward?: unknown;
  lastReward?: unknown;
  lastUpdated?: unknown;
}

interface PersistedBot {
  strategies?: Record<string, PersistedStat>;
}

interface PersistedStore {
  version?: unknown;
  updatedAt?: unknown;
  bots?: Record<string, PersistedBot>;
}

interface InternalStat extends StrategyStats {}

const MAX_REWARD = 1;
const MIN_REWARD = 0;
const DEFAULT_EXPLORATION_C = 1;
const DEFAULT_AUTOSAVE_MS = 2_000;
const MAX_AUTOSAVE_MS = 30_000;

function clamp(value: number, min: number, max: number): number {
  if (!Number.isFinite(value)) return min;
  return Math.max(min, Math.min(max, value));
}

export function normalizeReward(reward: number): number {
  if (!Number.isFinite(reward)) return 0;
  return clamp(reward, MIN_REWARD, MAX_REWARD);
}

function emptyStat(now: number): InternalStat {
  return {
    attempts: 0,
    successes: 0,
    failures: 0,
    totalReward: 0,
    meanReward: 0,
    lastReward: 0,
    lastUpdated: now,
  };
}

function sanitizeKey(value: unknown): string {
  if (typeof value !== 'string') return '';
  const key = value.trim();
  if (!key || key === '__proto__' || key === 'constructor' || key === 'prototype') return '';
  return key;
}

function sanitizeStat(raw: unknown, now: number): InternalStat | null {
  if (!raw || typeof raw !== 'object') return null;
  const r = raw as PersistedStat;
  const attempts = Number(r.attempts);
  if (!Number.isFinite(attempts) || attempts < 1) return null;
  const roundedAttempts = Math.max(1, Math.floor(attempts));
  const successes = Number.isFinite(Number(r.successes))
    ? clamp(Math.floor(Number(r.successes)), 0, roundedAttempts)
    : 0;
  const failures = Number.isFinite(Number(r.failures))
    ? clamp(Math.floor(Number(r.failures)), 0, roundedAttempts)
    : Math.max(0, roundedAttempts - successes);
  const totalReward = Number.isFinite(Number(r.totalReward))
    ? Math.max(0, Math.min(roundedAttempts, Number(r.totalReward)))
    : roundedAttempts * 0.5;
  const meanReward = clamp(totalReward / roundedAttempts, MIN_REWARD, MAX_REWARD);
  const lastReward = Number.isFinite(Number(r.lastReward))
    ? clamp(Number(r.lastReward), MIN_REWARD, MAX_REWARD)
    : 0;
  const lastUpdated = Number.isFinite(Number(r.lastUpdated))
    ? Number(r.lastUpdated)
    : now;
  return {
    attempts: roundedAttempts,
    successes,
    failures,
    totalReward,
    meanReward,
    lastReward,
    lastUpdated,
  };
}

/**
 * Lightweight per-identity online learner with UCB1 action selection.
 * Rewards are finite and clamped to [0, 1]. Statistics are kept for arbitrary
 * strategy keys, including per-spell keys such as `duel.spell.stupefy`.
 */
export class AdaptiveStrategyStore {
  private readonly filePath?: string;
  private readonly autoSaveMs: number;
  private readonly explorationC: number;
  private readonly now: () => number;
  private readonly rng: () => number;
  private readonly onWarning: (message: string) => void;
  private readonly stats = new Map<string, Map<string, InternalStat>>();

  private dirty = false;
  private saveTimer: ReturnType<typeof setTimeout> | null = null;
  private writeChain: Promise<void> = Promise.resolve();
  private tempCounter = 0;

  constructor(options: AdaptiveStrategyStoreOptions = {}) {
    this.filePath = options.filePath ? path.resolve(options.filePath) : undefined;
    this.autoSaveMs = clamp(
      options.autoSaveMs ?? DEFAULT_AUTOSAVE_MS,
      10,
      MAX_AUTOSAVE_MS,
    );
    this.explorationC = clamp(options.explorationC ?? DEFAULT_EXPLORATION_C, 0, 10);
    this.now = options.now ?? (() => Date.now());
    this.rng = options.rng ?? (() => Math.random());
    this.onWarning = options.onWarning ?? (() => {});
    this.loadFromDisk();
  }

  get file(): string | undefined {
    return this.filePath;
  }

  get identityCount(): number {
    return this.stats.size;
  }

  hasIdentity(identity: string): boolean {
    return this.stats.has(sanitizeKey(identity));
  }

  getStats(identity: string, strategyId: string): StrategyStats | undefined {
    const id = sanitizeKey(identity);
    const strategy = sanitizeKey(strategyId);
    if (!id || !strategy) return undefined;
    const stat = this.stats.get(id)?.get(strategy);
    return stat ? { ...stat } : undefined;
  }

  getBotStats(identity: string): Record<string, StrategyStats> {
    const id = sanitizeKey(identity);
    const result: Record<string, StrategyStats> = {};
    if (!id) return result;
    const bot = this.stats.get(id);
    if (!bot) return result;
    for (const [strategy, stat] of bot) {
      result[strategy] = { ...stat };
    }
    return result;
  }

  /**
   * Record a normalized outcome for one (identity, strategy) pair.
   */
  recordOutcome(
    identity: string,
    strategyId: string,
    reward: number,
    success?: boolean,
  ): StrategyStats | undefined {
    const id = sanitizeKey(identity);
    const strategy = sanitizeKey(strategyId);
    if (!id || !strategy) return undefined;

    const bounded = normalizeReward(reward);
    const succeeded = success ?? bounded >= 0.5;
    let bot = this.stats.get(id);
    if (!bot) {
      bot = new Map();
      this.stats.set(id, bot);
    }
    let stat = bot.get(strategy);
    if (!stat) {
      stat = emptyStat(this.now());
      bot.set(strategy, stat);
    }
    stat.attempts += 1;
    if (succeeded) stat.successes += 1;
    else stat.failures += 1;
    stat.totalReward += bounded;
    stat.meanReward = stat.totalReward / stat.attempts;
    stat.lastReward = bounded;
    stat.lastUpdated = this.now();

    this.markDirtyAndSchedule();
    return { ...stat };
  }

  /**
   * Learn from a HeadlessBot behavior outcome. In addition to the strategy
   * itself, records `duel.spell.<metadata.spellId>` when a spellId is present.
   */
  recordBehaviorOutcome(identity: string, outcome: BotBehaviorOutcome): void {
    if (!outcome || typeof outcome.strategy !== 'string') return;
    const strategy = outcome.strategy.trim();
    if (!strategy) return;
    this.recordOutcome(identity, strategy, outcome.reward, outcome.success);
    const metadata = outcome.metadata;
    const spellId = typeof metadata?.spellId === 'string' ? metadata.spellId.trim() : '';
    if (spellId) {
      const spellKey = `${DUEL_SPELL_KEY_PREFIX}${spellId}`;
      if (spellKey !== strategy) {
        this.recordOutcome(identity, spellKey, outcome.reward, outcome.success);
      }
    }
  }

  /**
   * UCB1 selection across candidate strategy keys.
   * - Never-tried candidates are explored first (in deterministic order).
   * - Otherwise picks the highest mean reward + exploration bonus.
   */
  select(identity: string, candidates: readonly string[]): string | undefined {
    const id = sanitizeKey(identity);
    if (!id) return undefined;
    const actions: string[] = [];
    const seen = new Set<string>();
    for (const candidate of candidates) {
      const key = sanitizeKey(candidate);
      if (key && !seen.has(key)) {
        seen.add(key);
        actions.push(key);
      }
    }
    if (actions.length === 0) return undefined;
    if (actions.length === 1) return actions[0];

    const bot = this.stats.get(id);
    const stats = actions.map((action) => bot?.get(action));
    const anyUntried = stats.some((stat) => !stat || stat.attempts === 0);
    if (anyUntried) {
      const untried: string[] = [];
      for (let i = 0; i < actions.length; i += 1) {
        if (!stats[i] || stats[i]!.attempts === 0) untried.push(actions[i]);
      }
      const roll = clamp(this.rng(), 0, 0.999999999);
      return untried[Math.floor(roll * untried.length)];
    }

    let totalAttempts = 0;
    for (const stat of stats) totalAttempts += stat?.attempts ?? 0;
    const logTotal = Math.log(Math.max(1, totalAttempts) + 1);

    let bestAction = actions[0];
    let bestScore = -Infinity;
    for (let i = 0; i < actions.length; i += 1) {
      const stat = stats[i]!;
      const mean = clamp(stat.meanReward, MIN_REWARD, MAX_REWARD);
      const bonus = this.explorationC * Math.sqrt(logTotal / Math.max(1, stat.attempts));
      const score = mean + bonus;
      if (score > bestScore) {
        bestScore = score;
        bestAction = actions[i];
      }
    }
    return bestAction;
  }

  /**
   * Select a spell using per-spell keys `duel.spell.<spellId>`.
   */
  selectSpell(
    identity: string,
    spells: readonly SpellDescriptor[],
  ): SpellDescriptor | undefined {
    if (!spells || spells.length === 0) return undefined;
    const byKey = new Map<string, SpellDescriptor>();
    const keys: string[] = [];
    for (const spell of spells) {
      const spellId = typeof spell?.spellId === 'string' ? spell.spellId.trim() : '';
      if (!spellId) continue;
      const key = `${DUEL_SPELL_KEY_PREFIX}${spellId}`;
      if (!byKey.has(key)) {
        byKey.set(key, spell);
        keys.push(key);
      }
    }
    if (keys.length === 0) return spells[0];
    const selectedKey = this.select(identity, keys);
    return selectedKey ? byKey.get(selectedKey) ?? spells[0] : spells[0];
  }

  /**
   * Load persisted stats synchronously. Missing files are silent; corrupt or
   * invalid files are ignored with a warning and never crash startup.
   */
  private loadFromDisk(): void {
    if (!this.filePath || !existsSync(this.filePath)) return;
    let parsed: unknown;
    try {
      parsed = JSON.parse(readFileSync(this.filePath, 'utf8'));
    } catch (err) {
      this.onWarning(`learning file is unreadable or corrupt (${errorMessage(err)}); starting fresh`);
      return;
    }
    if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) {
      this.onWarning('learning file has invalid root shape; starting fresh');
      return;
    }
    const store = parsed as PersistedStore;
    if (store.version !== 1) {
      this.onWarning('learning file has unsupported version; starting fresh');
      return;
    }
    if (!store.bots || typeof store.bots !== 'object' || Array.isArray(store.bots)) {
      this.onWarning('learning file has invalid bots map; starting fresh');
      return;
    }
    let rejectedEntries = 0;
    for (const [rawIdentity, rawBot] of Object.entries(store.bots)) {
      const identity = sanitizeKey(rawIdentity);
      if (!identity || !rawBot || typeof rawBot !== 'object') {
        rejectedEntries += 1;
        continue;
      }
      const rawStrategies = (rawBot as PersistedBot).strategies;
      if (!rawStrategies || typeof rawStrategies !== 'object' || Array.isArray(rawStrategies)) {
        rejectedEntries += 1;
        continue;
      }
      for (const [rawStrategy, rawStat] of Object.entries(rawStrategies)) {
        const strategy = sanitizeKey(rawStrategy);
        const stat = sanitizeStat(rawStat, this.now());
        if (!strategy || !stat) {
          rejectedEntries += 1;
          continue;
        }
        let bot = this.stats.get(identity);
        if (!bot) {
          bot = new Map();
          this.stats.set(identity, bot);
        }
        bot.set(strategy, stat);
      }
    }
    if (rejectedEntries > 0) {
      this.onWarning(`learning file contained ${rejectedEntries} invalid entries; skipped them`);
    }
  }

  private serialize(): PersistedStore {
    const bots: Record<string, PersistedBot> = {};
    for (const [identity, strategies] of this.stats) {
      const out: Record<string, PersistedStat> = {};
      for (const [strategy, stat] of strategies) {
        out[strategy] = {
          attempts: stat.attempts,
          successes: stat.successes,
          failures: stat.failures,
          totalReward: Number(stat.totalReward.toFixed(6)),
          meanReward: Number(stat.meanReward.toFixed(6)),
          lastReward: Number(stat.lastReward.toFixed(6)),
          lastUpdated: stat.lastUpdated,
        };
      }
      bots[identity] = { strategies: out };
    }
    return {
      version: 1,
      updatedAt: new Date(this.now()).toISOString(),
      bots,
    };
  }

  private markDirtyAndSchedule(): void {
    if (!this.filePath) return;
    this.dirty = true;
    if (this.saveTimer) return;
    this.saveTimer = setTimeout(() => {
      this.saveTimer = null;
      this.queueSave();
    }, this.autoSaveMs);
    // Never keep the process alive solely for a debounced learning write.
    (this.saveTimer as { unref?: () => void }).unref?.();
  }

  private queueSave(): void {
    if (!this.filePath || !this.dirty) return;
    this.dirty = false;
    const snapshot = this.serialize();
    this.writeChain = this.writeChain
      .then(() => this.writeSnapshot(snapshot))
      .catch((err) => {
        this.onWarning(`failed to persist learning file (${errorMessage(err)})`);
      });
  }

  private async writeSnapshot(snapshot: PersistedStore): Promise<void> {
    const file = this.filePath;
    if (!file) return;
    await mkdir(path.dirname(file), { recursive: true });
    this.tempCounter += 1;
    const temp = `${file}.${process.pid}.${this.tempCounter}.tmp`;
    const payload = `${JSON.stringify(snapshot, null, 2)}\n`;
    try {
      await writeFile(temp, payload, 'utf8');
      try {
        await rename(temp, file);
      } catch (err) {
        // Windows can briefly refuse to replace an existing destination.
        await new Promise((resolve) => setTimeout(resolve, 15));
        await rename(temp, file);
        void err;
      }
    } catch (err) {
      await unlink(temp).catch(() => {});
      throw err;
    }
  }

  /**
   * Force an immediate write and wait for all queued writes to finish.
   * Safe to call repeatedly and at shutdown.
   */
  async flush(): Promise<void> {
    if (this.saveTimer) {
      clearTimeout(this.saveTimer);
      this.saveTimer = null;
    }
    if (!this.filePath) {
      this.dirty = false;
      await this.writeChain;
      return;
    }
    for (let guard = 0; guard < 8; guard += 1) {
      if (this.dirty) this.queueSave();
      await this.writeChain;
      if (!this.dirty) return;
    }
  }
}

export function learningIdentityForBot(bot: HeadlessBotLike): string {
  const name = typeof bot.displayName === 'string' ? bot.displayName.trim() : '';
  if (name) return name;
  const account = typeof bot.accountId === 'string' ? bot.accountId.trim() : '';
  if (account) return account;
  const index = typeof bot.index === 'number' && Number.isFinite(bot.index) ? bot.index : 0;
  return `Bot_${String(index + 1).padStart(3, '0')}`;
}

/**
 * Selector compatible with HeadlessBotOptions.selectDuelSpell.
 * Spell outcomes are recorded under `duel.spell.<spellId>` for the bot's
 * stable learning identity (displayName; on real resident bots this is set
 * explicitly via the per-bot config).
 */
export function createDuelSpellSelector(store: AdaptiveStrategyStore): DuelSpellSelector {
  return (bot, spells) => store.selectSpell(learningIdentityForBot(bot), spells);
}
