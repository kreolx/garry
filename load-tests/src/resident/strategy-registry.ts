import type { LoadConfig } from '../config.js';
import { cloneLoadConfig, setResidentConfigFields, timingSetting } from './types.js';

export interface StrategyDefinition {
  id: string;
  description: string;
  configure(config: LoadConfig): void;
}

export interface StrategyRegistryOptions {
  allowReplace?: boolean;
}

const STRATEGY_ID_RE = /^[a-zA-Z0-9][a-zA-Z0-9_.-]*$/;

/** Hard cap on resident handoff sampling; only explore opts into a small rate. */
export const RESIDENT_MAX_HANDOFF_SAMPLE_RATE = 0.03;
export const RESIDENT_EXPLORE_HANDOFF_SAMPLE_RATE = 0.02;

export const RESIDENT_FOLLOW_DEFAULTS = {
  enablePlayerFollow: true,
  playerFollowChance: 0.5,
  playerFollowDurationSec: { min: 15, max: 40 },
  playerFollowDistancePx: 160,
  playerFollowLostTimeoutSec: 8,
} as const;

function isPositiveFinite(value: unknown): value is number {
  return typeof value === 'number' && Number.isFinite(value) && value > 0;
}

function isValidPositiveRange(value: unknown): boolean {
  if (!value || typeof value !== 'object') return false;
  const range = value as { min?: unknown; max?: unknown };
  return isPositiveFinite(range.min) && isPositiveFinite(range.max) && range.max >= range.min;
}

/**
 * Enable safe player-follow settings on resident configs. Profiles may tune
 * values, but follow can never be disabled and invalid values fall back to
 * conservative defaults.
 */
export function applyResidentFollowDefaults(config: LoadConfig): void {
  const fields = config as unknown as Record<string, unknown>;
  fields.enablePlayerFollow = true;
  if (!isPositiveFinite(fields.playerFollowChance) || (fields.playerFollowChance as number) > 1) {
    fields.playerFollowChance = RESIDENT_FOLLOW_DEFAULTS.playerFollowChance;
  }
  if (!isValidPositiveRange(fields.playerFollowDurationSec)) {
    fields.playerFollowDurationSec = { ...RESIDENT_FOLLOW_DEFAULTS.playerFollowDurationSec };
  }
  if (!isPositiveFinite(fields.playerFollowDistancePx)) {
    fields.playerFollowDistancePx = RESIDENT_FOLLOW_DEFAULTS.playerFollowDistancePx;
  }
  if (!isPositiveFinite(fields.playerFollowLostTimeoutSec)) {
    fields.playerFollowLostTimeoutSec = RESIDENT_FOLLOW_DEFAULTS.playerFollowLostTimeoutSec;
  }
}

function setDuelTiming(
  config: LoadConfig,
  challengeMinSec: number,
  challengeMaxSec: number,
  acceptMinSec: number,
  acceptMaxSec: number,
): void {
  setResidentConfigFields(config, {
    duelChallengeIntervalSec: timingSetting(challengeMinSec, challengeMaxSec),
    duelAcceptDelaySec: timingSetting(acceptMinSec, acceptMaxSec),
  });
}

/**
 * Apply resident safety invariants after any profile. Economy/payment mocks
 * stay disabled, reconnect/handoff stay off, and every resident bot answers
 * incoming duels even when its profile is not duel-focused. Only players may
 * initiate duels: outgoing challenges are always disabled, including for
 * custom profiles and after profile switches.
 */
export function enforceResidentInvariants(config: LoadConfig): void {
  config.enableEconomy = false;
  config.mockPaymentSampleRate = 0;
  config.enableReconnect = false;
  config.reconnectSampleRate = 0;
  // Handoff stays off by default (base config) and profiles may opt into only
  // a very small safe rate; oversized/caller-supplied values are neutralized.
  if (
    !Number.isFinite(config.handoffSampleRate)
    || config.handoffSampleRate < 0
    || config.handoffSampleRate > RESIDENT_MAX_HANDOFF_SAMPLE_RATE
  ) {
    config.handoffSampleRate = 0;
  }
  setResidentConfigFields(config, { enableDuels: true, enableOutgoingDuels: false });
  applyResidentFollowDefaults(config);
  const fields = config as unknown as Record<string, unknown>;
  if (fields.duelChallengeIntervalSec === undefined) {
    fields.duelChallengeIntervalSec = timingSetting(60, 120);
  }
  if (fields.duelAcceptDelaySec === undefined) {
    fields.duelAcceptDelaySec = timingSetting(0.4, 1.2);
  }
}

/**
 * Prepare the shared base config for resident bots. Callers should pass a
 * clone; profiles are then applied per bot.
 */
export function prepareResidentBaseConfig(config: LoadConfig): void {
  config.enableMovement = true;
  config.enableChunks = true;
  // Residents live in a persistent social world: ambient snowballs stay rare.
  config.snowballIntervalSec = { min: 25, max: 75 };
  config.handoffSampleRate = 0;
  setResidentConfigFields(config, { enableDuels: true, enableOutgoingDuels: false });
  enforceResidentInvariants(config);
}

export class StrategyRegistry {
  private readonly definitions = new Map<string, StrategyDefinition>();
  private readonly allowReplace: boolean;

  constructor(definitions: readonly StrategyDefinition[] = [], options: StrategyRegistryOptions = {}) {
    this.allowReplace = options.allowReplace === true;
    for (const definition of definitions) this.register(definition);
  }

  register(definition: StrategyDefinition, options: { replace?: boolean } = {}): void {
    if (!definition || typeof definition !== 'object') {
      throw new Error('Strategy definition must be an object');
    }
    const id = typeof definition.id === 'string' ? definition.id.trim() : '';
    if (!STRATEGY_ID_RE.test(id)) {
      throw new Error(`Invalid strategy id '${definition.id}': use letters, digits, '_', '-', '.'`);
    }
    if (typeof definition.description !== 'string' || definition.description.trim().length === 0) {
      throw new Error(`Strategy '${id}' must have a non-empty description`);
    }
    if (typeof definition.configure !== 'function') {
      throw new Error(`Strategy '${id}' must provide configure(config)`);
    }
    const exists = this.definitions.has(id);
    if (exists && !(options.replace || this.allowReplace)) {
      throw new Error(`Strategy '${id}' is already registered`);
    }
    const key = id;
    this.definitions.set(key, {
      id: key,
      description: definition.description,
      configure: definition.configure,
    });
  }

  has(id: string): boolean {
    return this.definitions.has(id);
  }

  get(id: string): StrategyDefinition {
    const definition = this.definitions.get(id);
    if (!definition) {
      throw new Error(`Unknown strategy '${id}'. Registered strategies: ${this.ids().join(', ') || '(none)'}`);
    }
    return definition;
  }

  list(): StrategyDefinition[] {
    return [...this.definitions.values()];
  }

  ids(): string[] {
    return [...this.definitions.keys()];
  }

  /**
   * Create a fresh per-bot config clone with the selected profile applied.
   * Never mutates baseConfig.
   */
  createConfig(baseConfig: LoadConfig, strategyId: string): LoadConfig {
    const definition = this.get(strategyId);
    const clone = cloneLoadConfig(baseConfig);
    definition.configure(clone);
    enforceResidentInvariants(clone);
    return clone;
  }

  /**
   * Update an existing per-bot config in place so HeadlessBot keeps observing
   * the same config object reference across profile changes.
   */
  applyConfigInPlace(target: LoadConfig, baseTemplate: LoadConfig, strategyId: string): void {
    const next = this.createConfig(baseTemplate, strategyId);
    const targetRecord = target as unknown as Record<string, unknown>;
    const nextRecord = next as unknown as Record<string, unknown>;
    for (const key of Object.keys(targetRecord)) {
      if (!(key in nextRecord)) delete targetRecord[key];
    }
    Object.assign(targetRecord, nextRecord);
  }
}

export function createDefaultStrategyRegistry(): StrategyRegistry {
  const registry = new StrategyRegistry();

  registry.register({
    id: 'explore',
    description: 'Balanced exploration of movement, snow, doors, social interactions and minigames; answers incoming player-initiated duels.',
    configure(config: LoadConfig): void {
      config.enableMovement = true;
      config.enableChunks = true;
      config.enableSnowballs = true;
      config.enableClearSnow = true;
      config.enableDoors = true;
      config.enableInteractions = true;
      config.enableMiniGames = true;
      // Explore roams between instances: allow a small, bounded handoff rate.
      config.handoffSampleRate = RESIDENT_EXPLORE_HANDOFF_SAMPLE_RATE;
      config.snowballIntervalSec = { min: 25, max: 75 };
      config.clearSnowIntervalSec = { min: 12, max: 30 };
      config.doorIntervalSec = { min: 20, max: 50 };
      config.miniGameIntervalSec = { min: 20, max: 50 };
      setDuelTiming(config, 90, 180, 0.4, 1.2);
    },
  });

  registry.register({
    id: 'social',
    description: 'Roams between doors and nearby players, prioritizing interactions/chat and answering incoming player-initiated duels.',
    configure(config: LoadConfig): void {
      config.enableMovement = true;
      config.enableChunks = true;
      config.enableSnowballs = false;
      config.enableClearSnow = false;
      config.enableDoors = true;
      config.enableInteractions = true;
      config.enableMiniGames = false;
      config.handoffSampleRate = 0;
      config.doorIntervalSec = { min: 8, max: 20 };
      setDuelTiming(config, 60, 120, 0.4, 1.2);
    },
  });

  registry.register({
    id: 'duel',
    description: 'Combat-ready training profile: fast accepts for incoming player-initiated duels, minimal distractions; never initiates challenges.',
    configure(config: LoadConfig): void {
      config.enableMovement = true;
      config.enableChunks = true;
      config.enableSnowballs = false;
      config.enableClearSnow = false;
      config.enableDoors = false;
      config.enableInteractions = false;
      config.enableMiniGames = false;
      config.handoffSampleRate = 0;
      config.snowballIntervalSec = { min: 999999, max: 999999 };
      config.clearSnowIntervalSec = { min: 999999, max: 999999 };
      config.doorIntervalSec = { min: 999999, max: 999999 };
      config.miniGameIntervalSec = { min: 999999, max: 999999 };
      setDuelTiming(config, 5, 12, 0.3, 0.9);
    },
  });

  registry.register({
    id: 'minigame',
    description: 'Plays wizard chess, exploding snap and gobstones frequently while answering incoming player-initiated duels.',
    configure(config: LoadConfig): void {
      config.enableMovement = true;
      config.enableChunks = true;
      config.enableSnowballs = false;
      config.enableClearSnow = false;
      config.enableDoors = false;
      config.enableInteractions = false;
      config.enableMiniGames = true;
      config.handoffSampleRate = 0;
      config.miniGameIntervalSec = { min: 8, max: 20 };
      config.snowballIntervalSec = { min: 999999, max: 999999 };
      config.clearSnowIntervalSec = { min: 999999, max: 999999 };
      config.doorIntervalSec = { min: 999999, max: 999999 };
      setDuelTiming(config, 180, 300, 0.4, 1.2);
    },
  });

  registry.register({
    id: 'chores',
    description: 'Clears snow, visits buildings and talks to NPCs; answers incoming player-initiated duels.',
    configure(config: LoadConfig): void {
      config.enableMovement = true;
      config.enableChunks = true;
      config.enableSnowballs = false;
      config.enableClearSnow = true;
      config.enableDoors = true;
      config.enableInteractions = true;
      config.enableMiniGames = false;
      config.handoffSampleRate = 0;
      config.clearSnowIntervalSec = { min: 5, max: 12 };
      config.doorIntervalSec = { min: 15, max: 35 };
      config.snowballIntervalSec = { min: 999999, max: 999999 };
      config.miniGameIntervalSec = { min: 999999, max: 999999 };
      setDuelTiming(config, 180, 300, 0.4, 1.2);
    },
  });

  return registry;
}
