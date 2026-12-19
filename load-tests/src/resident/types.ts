import type { HeadlessBot } from '../bot.js';
import type { LoadConfig, RangeSec } from '../config.js';
import type { SpellDescriptor } from '../generated/game.js';

/**
 * Structural copies of the concurrent HeadlessBot public contract.
 * They intentionally live here (instead of re-exporting from bot.ts) so the
 * resident supervisor can be developed and tested even while the core branch
 * is still landing.
 */
export interface BotBehaviorOutcome {
  strategy: string;
  success: boolean;
  reward: number;
  reason: string;
  metadata?: Record<string, unknown>;
}

export interface BotAuthenticationResult {
  cookie: string;
  accountId: string;
}

export type BotAuthenticator = (
  bot: HeadlessBotLike,
  config: LoadConfig,
) => Promise<BotAuthenticationResult>;

export type DuelSpellSelector = (
  bot: HeadlessBotLike,
  spells: readonly SpellDescriptor[],
) => SpellDescriptor | undefined;

export type SyntheticPlayerPredicate = (playerId: string) => boolean;

export interface ResidentHeadlessBotOptions {
  authenticator?: BotAuthenticator;
  selectDuelSpell?: DuelSpellSelector;
  isSyntheticPlayer?: SyntheticPlayerPredicate;
}

export interface HeadlessBotLike {
  readonly index?: number;
  readonly displayName?: string;
  readonly accountId?: string;
}

/**
 * Structural copy of HeadlessBot.getResidentPresence(). Presence is local to
 * the bot's current instance/snapshot stream; never infer another instance's
 * visibility from a single bot.
 */
export interface ResidentPresence {
  playerId: string;
  instanceId: string;
  x: number;
  y: number;
  interiorId: string;
  visiblePlayerIds: string[];
  visibleHumanIds: string[];
  followingPlayerId: string | null;
  lastHumanInteractionAt: number | null;
  lastHumanInteractionKind: string;
}

/**
 * Public surface the supervisor needs from a resident bot. Real HeadlessBot
 * instances satisfy this structurally; tests use lightweight fakes.
 */
export interface ResidentBot {
  readonly index: number;
  readonly displayName: string;
  readonly districtId: string;
  readonly phase: string;
  readonly isActive: boolean;
  readonly isConnected: boolean;
  readonly isDueling?: boolean;
  readonly x?: number;
  readonly y?: number;
  readonly accountId?: string;
  readonly playerId?: string;
  start(): Promise<void> | void;
  tick(now: number, config: LoadConfig): void;
  dispose(): Promise<void> | void;
  getResidentPresence?(): ResidentPresence;
}

export interface ResidentBotHooks {
  onConnectedChange: (bot: HeadlessBot, connected: boolean) => void;
  onInstanceObserved: (bot: HeadlessBot, instanceId: string, districtId: string) => void;
  onRewardKeyObserved: (bot: HeadlessBot, key: string, matchId: string) => void;
  onBehaviorOutcome?: (bot: HeadlessBot, outcome: BotBehaviorOutcome) => void;
}

export interface ResidentBotIdentity {
  index: number;
  /** Stable, non-secret key used for online-learning stats. */
  key: string;
  displayName: string;
}

export interface ResidentBotCreateContext {
  index: number;
  identity: ResidentBotIdentity;
  districtId: string;
  config: LoadConfig;
  hooks: ResidentBotHooks;
  authenticator?: BotAuthenticator;
  selectDuelSpell: DuelSpellSelector;
  /**
   * Dynamic predicate backed by the supervisor's knownBotIds set. Passed into
   * HeadlessBotOptions so bots never mistake synthetic residents for humans.
   */
  isSyntheticPlayer?: SyntheticPlayerPredicate;
}

export type ResidentBotFactory = (
  context: ResidentBotCreateContext,
) => ResidentBot | Promise<ResidentBot>;

/**
 * Fields the concurrent config branch adds to LoadConfig. They are written
 * through `setResidentConfigFields` so this module compiles both before and
 * after those fields appear in config.ts.
 */
export interface ResidentConfigFields {
  enableDuels: boolean;
  /** Resident policy: only players initiate duels; bots never send challenges. */
  enableOutgoingDuels: boolean;
  duelChallengeIntervalSec: RangeSec;
  duelAcceptDelaySec: RangeSec;
  botDisplayNames: string[];
  districtIdOverride: string;
  /** Player-follow settings (core fields; set structurally for compatibility). */
  enablePlayerFollow?: boolean;
  playerFollowChance?: number;
  playerFollowDurationSec?: RangeSec;
  playerFollowDistancePx?: number;
  playerFollowLostTimeoutSec?: number;
}

export function setResidentConfigFields(
  config: LoadConfig,
  fields: Partial<ResidentConfigFields>,
): void {
  Object.assign(config as unknown as Record<string, unknown>, fields);
}

export function getResidentConfigFields(config: LoadConfig): Partial<ResidentConfigFields> {
  return config as unknown as Partial<ResidentConfigFields>;
}

export function timingSetting(min: number, max?: number): RangeSec {
  return { min, max: max === undefined ? min : max };
}

export function isDuelingSafe(bot: ResidentBot | undefined): boolean {
  if (!bot) return false;
  return Boolean((bot as unknown as { isDueling?: boolean }).isDueling);
}

export function errorMessage(err: unknown): string {
  return err instanceof Error ? err.message : String(err);
}

export function mulberry32(seed: number): () => number {
  let a = seed >>> 0;
  return () => {
    a = (a + 0x6d2b79f5) >>> 0;
    let t = a;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

export function cloneLoadConfig(config: LoadConfig): LoadConfig {
  // LoadConfig is plain JSON-like data; structuredClone also preserves any
  // fields added by the concurrent config branch.
  return structuredClone(config);
}
