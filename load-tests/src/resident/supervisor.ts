import { performance } from 'node:perf_hooks';
import type { LoadConfig } from '../config.js';
import type { HeadlessBot } from '../bot.js';
import { AdaptiveStrategyStore } from './adaptive-store.js';
import type { ResidentAuthProvider } from './auth.js';
import {
  createDefaultStrategyRegistry,
  enforceResidentInvariants,
  prepareResidentBaseConfig,
  StrategyRegistry,
} from './strategy-registry.js';
import {
  DEFAULT_PENDING_GRACE_MS,
  PopulationController,
  selectBotsToRemove,
  type HumanPlayersProvider,
  type PruneCandidate,
} from './population.js';
import { MAX_PRESENCE_BOT_IDS, MAX_PRESENCE_PLAYER_ID_LENGTH } from './presence.js';
import {
  cloneLoadConfig,
  errorMessage,
  getResidentConfigFields,
  isDuelingSafe,
  mulberry32,
  setResidentConfigFields,
  timingSetting,
  type BotBehaviorOutcome,
  type BotAuthenticator,
  type ResidentBot,
  type ResidentBotCreateContext,
  type ResidentBotFactory,
  type ResidentBotHooks,
  type ResidentBotIdentity,
  type ResidentPresence,
} from './types.js';

export interface ResidentSupervisorOptions {
  config: LoadConfig;
  /** Backwards-compatible alias for maxBots. */
  targetBots?: number;
  /** Maximum resident bots when no humans are online. Defaults to 50. */
  maxBots?: number;
  rampSec?: number;
  seed?: number;
  inputHz?: number;
  district?: string;
  auth: ResidentAuthProvider;
  strategyStore?: AdaptiveStrategyStore;
  registry?: StrategyRegistry;
  botFactory: ResidentBotFactory;
  /**
   * Direct human-count provider backed by the protected internal presence API
   * (POST /internal/bot-host/presence). Receives the current known bot player
   * IDs. When omitted, population stays static at maxBots (fixed hosts/tests).
   */
  humanPlayersProvider?: HumanPlayersProvider;
  populationPollIntervalSec?: number;
  populationPendingGraceSec?: number;
  /** Target-stability window before applying scale-DOWN (default 2.5s). */
  scaleDownDebounceSec?: number;
  /** Recent human interaction window for scale-down priority (~60s). */
  recentHumanInteractionSec?: number;
  /** Alias for recentHumanInteractionSec. */
  recentInteractionSec?: number;
  /** Optional diagnostics pin; default is adaptive selection. */
  pinnedStrategy?: string;
  /** Smoke-test only: stop gracefully after this many seconds. Default infinite. */
  runSeconds?: number;
  strategyReviewIntervalSec?: number;
  metricsLogIntervalSec?: number;
  tickIntervalMs?: number;
  startupTimeoutMs?: number;
  stuckTimeoutMs?: number;
  disconnectedTimeoutMs?: number;
  restartBaseDelayMs?: number;
  restartMaxDelayMs?: number;
  autoTimers?: boolean;
  handleSignals?: boolean;
  clock?: () => number;
  logger?: (line: string) => void;
}

export interface ResidentSupervisorMetrics {
  uptimeMs: number;
  /** Current desired resident population (equals maxBots when static). */
  targetBots: number;
  maxBots: number;
  desiredBots: number;
  /** Target actually applied after scale-down debounce / startup gating. */
  stableDesiredBots: number;
  /** Lower target waiting for the stability window, if any. */
  pendingScaleDownTarget: number | null;
  pendingScaleDownAgeMs: number | null;
  /** Exact human player count from the protected presence API. */
  humanPlayers: number;
  /** Clearly labeled response diagnostics from the presence API, when present. */
  presenceActivePlayers: number | null;
  presenceSyntheticPlayers: number | null;
  scheduledBots: number;
  pendingDepartures: number;
  populationEstimateAvailable: boolean;
  populationFailures: number;
  visibleBots: number;
  invisibleBots: number;
  followBots: number;
  removalsByReason: Record<string, number>;
  spawned: number;
  createdTotal: number;
  connected: number;
  joined: number;
  starting: number;
  pendingRetries: number;
  errors: number;
  restarts: number;
  disposedBots: number;
  actions: number;
  behaviorOutcomes: number;
  outcomeSuccesses: number;
  outcomeFailures: number;
  profileChanges: number;
  instanceEvents: number;
  rewardKeysObserved: number;
  strategies: Record<string, number>;
  pinnedStrategy?: string;
}

interface BotSlot {
  index: number;
  identity: ResidentBotIdentity;
  hasStarted: boolean;
  bot?: ResidentBot;
  config?: LoadConfig;
  strategy?: string;
  pendingStrategy?: string;
  starting: boolean;
  startingPromise?: Promise<void>;
  startPromise?: Promise<void>;
  generation: number;
  startedAt: number;
  lastProgressAt: number;
  lastSignature: string;
  everActive: boolean;
  consecutiveFailures: number;
  nextStartAt: number;
  startAttempts: number;
  lastError?: string;
  playerId?: string;
  instanceId?: string;
}

const DISTRICT_RE = /^d_\d+_\d+$/;

export class ResidentSupervisor {
  private readonly baseConfigInput: LoadConfig;
  private readonly maxBots: number;
  private readonly rampSec: number;
  private readonly seed: number;
  private readonly inputHz: number;
  private readonly districtId: string;
  private readonly auth: ResidentAuthProvider;
  private readonly strategyStore: AdaptiveStrategyStore;
  private readonly registry: StrategyRegistry;
  private readonly botFactory: ResidentBotFactory;
  private readonly humanPlayersProvider?: HumanPlayersProvider;
  private readonly populationController: PopulationController;
  private readonly populationPollIntervalMs: number;
  private readonly scaleDownDebounceMs: number;
  private readonly recentHumanInteractionMs: number;
  private readonly pinnedStrategy?: string;
  private readonly runSeconds?: number;
  private readonly strategyReviewIntervalMs: number;
  private readonly metricsLogIntervalMs: number;
  private readonly tickIntervalMs: number;
  private readonly startupTimeoutMs: number;
  private readonly stuckTimeoutMs: number;
  private readonly disconnectedTimeoutMs: number;
  private readonly restartBaseDelayMs: number;
  private readonly restartMaxDelayMs: number;
  private readonly autoTimers: boolean;
  private readonly handleSignals: boolean;
  private readonly clock: () => number;
  private readonly logger: (line: string) => void;
  private readonly rand: () => number;

  private readonly slots: BotSlot[] = [];
  private templateConfig!: LoadConfig;

  private started = false;
  private stopping = false;
  private stopPromise: Promise<void> | null = null;
  private stopWaiters: Array<() => void> = [];
  private startTime = 0;
  private nextStrategyReviewAt = 0;
  private lastMetricsLogAt = 0;

  private maintaining: Promise<void> | null = null;
  private loopTimer: ReturnType<typeof setInterval> | null = null;
  private runTimer: ReturnType<typeof setTimeout> | null = null;
  private readonly signalHandlers = new Map<NodeJS.Signals, () => void>();

  private createdTotal = 0;
  private errorCount = 0;
  private restarts = 0;
  private disposedBots = 0;
  private actionCount = 0;
  private behaviorOutcomes = 0;
  private outcomeSuccesses = 0;
  private outcomeFailures = 0;
  private profileChanges = 0;
  private instanceEvents = 0;
  private rewardKeysObserved = 0;
  private readonly removalsByReason: Record<string, number> = {};
  private readonly knownBotIds = new Set<string>();
  private readonly maxKnownBotIds = 4096;
  private lastPopulationPollAt: number | null = null;
  private populationWarningLogged = false;
  private stableScaleDownTarget: number | null = null;
  private pendingScaleDownTarget: number | null = null;
  private pendingScaleDownSince: number | null = null;

  constructor(options: ResidentSupervisorOptions) {
    this.baseConfigInput = options.config;
    this.maxBots = options.maxBots ?? options.targetBots ?? 50;
    this.rampSec = options.rampSec ?? 60;
    this.seed = options.seed ?? options.config.seed ?? 20261214;
    this.inputHz = options.inputHz ?? 10;
    this.districtId = options.district ?? 'd_0_0';
    this.auth = options.auth;
    this.strategyStore = options.strategyStore ?? new AdaptiveStrategyStore();
    this.registry = options.registry ?? createDefaultStrategyRegistry();
    this.botFactory = options.botFactory;
    this.humanPlayersProvider = options.humanPlayersProvider;
    const pendingGraceSec = options.populationPendingGraceSec;
    this.populationController = new PopulationController({
      maxBots: this.maxBots,
      pendingGraceMs: pendingGraceSec === undefined ? DEFAULT_PENDING_GRACE_MS : pendingGraceSec * 1000,
    });
    this.populationPollIntervalMs = (options.populationPollIntervalSec ?? 2) * 1000;
    this.scaleDownDebounceMs = (options.scaleDownDebounceSec ?? 2.5) * 1000;
    const recentInteractionSec = options.recentHumanInteractionSec ?? options.recentInteractionSec ?? 60;
    this.recentHumanInteractionMs = recentInteractionSec * 1000;
    this.pinnedStrategy = options.pinnedStrategy;
    this.runSeconds = options.runSeconds;
    this.strategyReviewIntervalMs = (options.strategyReviewIntervalSec ?? 60) * 1000;
    this.metricsLogIntervalMs = (options.metricsLogIntervalSec ?? 30) * 1000;
    this.tickIntervalMs = options.tickIntervalMs ?? 40;
    this.startupTimeoutMs = options.startupTimeoutMs
      ?? Math.max(30_000, (options.config.handshakeTimeoutMs ?? 12_000) * 2 + 5_000);
    this.stuckTimeoutMs = options.stuckTimeoutMs ?? 45_000;
    this.disconnectedTimeoutMs = options.disconnectedTimeoutMs ?? 30_000;
    this.restartBaseDelayMs = options.restartBaseDelayMs ?? 1_000;
    this.restartMaxDelayMs = options.restartMaxDelayMs ?? 30_000;
    this.autoTimers = options.autoTimers ?? true;
    this.handleSignals = options.handleSignals ?? true;
    this.clock = options.clock ?? (() => performance.now());
    this.logger = options.logger ?? ((line) => console.log(line));
    this.rand = mulberry32(this.seed);

    if (!Number.isInteger(this.maxBots) || this.maxBots <= 0) {
      throw new Error('targetBots must be a positive integer');
    }
    if (!Number.isFinite(this.rampSec) || this.rampSec < 0) {
      throw new Error('rampSec must be a finite number >= 0');
    }
    if (!(this.inputHz > 0 && this.inputHz <= 30)) {
      throw new Error('inputHz must be in (0, 30]');
    }
    if (!Number.isFinite(this.seed) || !Number.isInteger(this.seed)) {
      throw new Error('seed must be an integer');
    }
    if (!DISTRICT_RE.test(this.districtId)) {
      throw new Error(`Invalid district '${this.districtId}': expected d_<x>_<y>`);
    }
    if (this.runSeconds !== undefined && (!Number.isFinite(this.runSeconds) || this.runSeconds <= 0)) {
      throw new Error('runSeconds must be > 0 when provided');
    }
    if (!(this.strategyReviewIntervalMs > 0) || !Number.isFinite(this.strategyReviewIntervalMs)) {
      throw new Error('strategyReviewIntervalSec must be > 0');
    }
    if (!(this.metricsLogIntervalMs > 0) || !Number.isFinite(this.metricsLogIntervalMs)) {
      throw new Error('metricsLogIntervalSec must be > 0');
    }
    if (!(this.tickIntervalMs > 0) || !Number.isFinite(this.tickIntervalMs)) {
      throw new Error('tickIntervalMs must be > 0');
    }
    if (!(this.populationPollIntervalMs > 0) || !Number.isFinite(this.populationPollIntervalMs)) {
      throw new Error('populationPollIntervalSec must be > 0');
    }
    if (!Number.isFinite(this.scaleDownDebounceMs) || this.scaleDownDebounceMs < 0) {
      throw new Error('scaleDownDebounceSec must be a finite number >= 0');
    }
    if (!Number.isFinite(this.recentHumanInteractionMs) || this.recentHumanInteractionMs < 0) {
      throw new Error('recentHumanInteractionSec must be a finite number >= 0');
    }
    if (this.registry.ids().length === 0) {
      throw new Error('Strategy registry has no registered strategies');
    }
    if (this.pinnedStrategy !== undefined && !this.registry.has(this.pinnedStrategy)) {
      throw new Error(
        `Unknown pinned strategy '${this.pinnedStrategy}'. Registered strategies: ${this.registry.ids().join(', ')}`,
      );
    }

    for (let index = 0; index < this.maxBots; index += 1) {
      const identity = this.auth.identityFor(index);
      this.slots.push({
        index,
        identity,
        hasStarted: false,
        starting: false,
        generation: 0,
        startedAt: 0,
        lastProgressAt: 0,
        lastSignature: '',
        everActive: false,
        consecutiveFailures: 0,
        nextStartAt: 0,
        startAttempts: 0,
      });
    }
  }

  get metricsStore(): AdaptiveStrategyStore {
    return this.strategyStore;
  }

  /**
   * Build the shared template. Each bot gets its own clone so profile changes
   * can never mutate shared config or another bot's config.
   */
  private prepareBaseConfig(): void {
    const names = this.slots.map((slot) => slot.identity.displayName);
    const base = cloneLoadConfig(this.baseConfigInput);
    base.districts = 1;
    base.playersPerDistrict = this.maxBots;
    base.districtGridColumns = 1;
    base.seed = this.seed;
    base.inputHz = this.inputHz;
    base.rampSec = this.rampSec;
    base.enableEconomy = false;
    base.mockPaymentSampleRate = 0;
    base.enableReconnect = false;
    base.reconnectSampleRate = 0;
    base.handoffSampleRate = 0;
    prepareResidentBaseConfig(base);
    const fields = getResidentConfigFields(base);
    setResidentConfigFields(base, {
      enableDuels: true,
      enableOutgoingDuels: false,
      botDisplayNames: names,
      districtIdOverride: this.districtId,
      ...(fields.duelChallengeIntervalSec === undefined
        ? { duelChallengeIntervalSec: timingSetting(60, 120) }
        : {}),
      ...(fields.duelAcceptDelaySec === undefined
        ? { duelAcceptDelaySec: timingSetting(0.4, 1.2) }
        : {}),
    });
    enforceResidentInvariants(base);
    this.templateConfig = base;
  }

  async start(): Promise<void> {
    if (this.started) return;
    if (this.stopping) return;
    this.started = true;
    this.prepareBaseConfig();
    this.startTime = this.clock();
    this.lastMetricsLogAt = this.startTime;
    this.nextStrategyReviewAt = this.startTime + this.strategyReviewIntervalMs;

    if (this.handleSignals) this.installSignals();
    if (this.autoTimers) {
      this.loopTimer = setInterval(() => {
        if (this.stopping || this.maintaining) return;
        void this.maintainNow(this.clock());
      }, this.tickIntervalMs);
    }
    await this.maintainNow(this.startTime);

    if (this.runSeconds !== undefined) {
      this.runTimer = setTimeout(() => {
        this.log(`[resident] run-seconds smoke timer (${this.runSeconds}s) elapsed; shutting down`);
        void this.stop('run-seconds elapsed');
      }, this.runSeconds * 1000);
    }
  }

  async run(): Promise<ResidentSupervisorMetrics> {
    await this.start();
    if (this.stopPromise) {
      await this.stopPromise;
    } else {
      await new Promise<void>((resolve) => {
        this.stopWaiters.push(resolve);
      });
    }
    return this.getMetrics();
  }

  async stop(reason = 'stop'): Promise<void> {
    if (this.stopPromise) return this.stopPromise;
    this.stopping = true;
    this.log(`[resident] stopping (${reason})...`);
    if (this.loopTimer) {
      clearInterval(this.loopTimer);
      this.loopTimer = null;
    }
    if (this.runTimer) {
      clearTimeout(this.runTimer);
      this.runTimer = null;
    }
    this.removeSignals();

    this.stopPromise = (async () => {
      if (this.maintaining) {
        await this.maintaining.catch(() => {});
      }
      if (process.env.RESIDENT_DIAGNOSTICS === '1') {
        this.logBotDiagnostics();
      }
      const botsToDispose: Array<{ slot: BotSlot; bot: ResidentBot }> = [];
      for (const slot of this.slots) {
        if (slot.bot) {
          botsToDispose.push({ slot, bot: slot.bot });
          slot.bot = undefined;
          slot.generation += 1;
        }
        slot.pendingStrategy = undefined;
        slot.starting = false;
      }
      await Promise.allSettled(
        botsToDispose.map(async ({ slot, bot }) => {
          try {
            await Promise.resolve(bot.dispose());
            this.disposedBots += 1;
          } catch (err) {
            this.errorCount += 1;
            this.log(`[resident] dispose error for ${slot.identity.displayName}: ${errorMessage(err)}`);
          }
        }),
      );
      await this.strategyStore.flush();
      this.log(
        `[resident] stopped; flushed learning (${this.strategyStore.identityCount} identities, ` +
        `${this.disposedBots} bots disposed)`,
      );
      for (const resolve of this.stopWaiters) resolve();
      this.stopWaiters = [];
      this.signalHandlers.clear();
    })();
    return this.stopPromise;
  }

  /**
   * One deterministic maintenance step. Public so tests can drive lifecycle
   * with an injected clock without real timers or sockets.
   */
  async maintainNow(now: number = this.clock()): Promise<void> {
    if (this.stopping) return;
    if (!this.started) {
      await this.start();
      return;
    }
    if (this.maintaining) {
      await this.maintaining;
      return;
    }
    this.maintaining = this.doMaintain(now)
      .catch((err) => {
        this.errorCount += 1;
        this.log(`[resident] maintenance error: ${errorMessage(err)}`);
      })
      .finally(() => {
        this.maintaining = null;
      });
    await this.maintaining;
  }

  private async doMaintain(now: number): Promise<void> {
    await this.pollPopulationIfDue(now);
    this.populationController.recompute(now);
    const desired = this.resolveEffectiveDesired(now);
    await this.scaleDownExcess(desired, now);
    this.populationController.recompute(now);
    const launchDesired = this.resolveEffectiveDesired(now);
    const allowed = this.scheduledBots(now, launchDesired);
    await this.launchUpTo(allowed, now);

    this.reviewStrategiesIfDue(now);
    this.applyPendingStrategies(now);

    for (const slot of this.slots) {
      const bot = slot.bot;
      if (!bot) continue;
      this.observeBotIdentity(slot, bot, now, Boolean(bot.isConnected && bot.isActive));
      if (slot.config) {
        try {
          bot.tick(now, slot.config);
        } catch (err) {
          this.errorCount += 1;
          slot.lastError = `tick: ${errorMessage(err)}`;
          await this.replaceBot(slot, `tick error: ${errorMessage(err)}`, now);
          continue;
        }
      }
      await this.checkHealth(slot, now);
    }
    this.populationController.recompute(now);

    if (now - this.lastMetricsLogAt >= this.metricsLogIntervalMs) {
      this.lastMetricsLogAt = now;
      this.log(this.formatMetrics(now));
      if (process.env.RESIDENT_DIAGNOSTICS === '1') {
        this.logBotDiagnostics();
      }
    }
  }

  private async pollPopulationIfDue(now: number): Promise<void> {
    const provider = this.humanPlayersProvider;
    if (!provider) return;
    if (this.lastPopulationPollAt !== null && now - this.lastPopulationPollAt < this.populationPollIntervalMs) {
      return;
    }
    this.lastPopulationPollAt = now;

    let failureReason: string | null = null;
    let humanPlayers: number | null = null;
    let activePlayers: number | undefined;
    let syntheticPlayers: number | undefined;
    try {
      const raw = await Promise.resolve(provider(this.currentPresenceBotPlayerIds()));
      if (typeof raw === 'number') {
        humanPlayers = raw;
      } else if (raw !== null && typeof raw === 'object' && !Array.isArray(raw)) {
        if (typeof raw.humanPlayers === 'number') humanPlayers = raw.humanPlayers;
        if (typeof raw.activePlayers === 'number') activePlayers = raw.activePlayers;
        if (typeof raw.syntheticPlayers === 'number') syntheticPlayers = raw.syntheticPlayers;
        if (humanPlayers === null) failureReason = 'provider response missing humanPlayers';
      } else {
        failureReason = 'provider returned no humanPlayers value';
      }
    } catch (err) {
      failureReason = errorMessage(err);
    }

    if (humanPlayers !== null) {
      try {
        this.populationController.observe({
          humanPlayers,
          now,
          ...(activePlayers !== undefined ? { activePlayers } : {}),
          ...(syntheticPlayers !== undefined ? { syntheticPlayers } : {}),
        });
        if (this.populationWarningLogged) {
          this.populationWarningLogged = false;
          this.log('[resident] humanPlayers presence recovered');
        }
        return;
      } catch (err) {
        failureReason = errorMessage(err);
      }
    }

    this.populationController.recordFailure(now);
    if (!this.populationWarningLogged) {
      this.populationWarningLogged = true;
      const snap = this.populationController.snapshot();
      this.log(
        `[resident] humanPlayers presence unavailable` +
        (failureReason ? ` (${failureReason})` : '') +
        `; keeping last human estimate ` +
        `(humanPlayers=${snap.humanPlayers} desired=${snap.desiredBots} ` +
        `initialPaused=${snap.initialPaused})`,
      );
    }
  }

  private currentPresenceBotPlayerIds(): string[] {
    const ids: string[] = [];
    const seen = new Set<string>();
    const add = (raw: string): void => {
      if (ids.length >= MAX_PRESENCE_BOT_IDS) return;
      if (typeof raw !== 'string' || raw.length === 0) return;
      if (raw.length > MAX_PRESENCE_PLAYER_ID_LENGTH) return;
      if (seen.has(raw)) return;
      seen.add(raw);
      ids.push(raw);
    };
    for (const slot of this.slots) {
      if (ids.length >= MAX_PRESENCE_BOT_IDS) break;
      if (!slot.bot) continue;
      add(this.readBotTrackingId(slot.bot));
    }
    for (const id of this.knownBotIds) {
      if (ids.length >= MAX_PRESENCE_BOT_IDS) break;
      add(id);
    }
    return ids;
  }

  private currentDesiredBots(): number {
    if (!this.humanPlayersProvider) return this.maxBots;
    return this.populationController.snapshot().desiredBots;
  }

  private cancelPendingScaleDown(): void {
    this.pendingScaleDownTarget = null;
    this.pendingScaleDownSince = null;
  }

  /**
   * Scale-up is immediate from the exact human count. Reductions remain stable
   * for the short debounce window; pending departure diagnostics never gate
   * launches or alter the human count.
   */
  private resolveEffectiveDesired(now: number): number {
    const raw = this.currentDesiredBots();
    if (!this.humanPlayersProvider) {
      this.stableScaleDownTarget = raw;
      this.cancelPendingScaleDown();
      return raw;
    }
    if (this.stableScaleDownTarget === null) {
      this.stableScaleDownTarget = raw;
      return raw;
    }
    if (raw >= this.stableScaleDownTarget) {
      if (raw > this.stableScaleDownTarget) this.stableScaleDownTarget = raw;
      this.cancelPendingScaleDown();
      return this.stableScaleDownTarget;
    }
    if (this.scaleDownDebounceMs <= 0) {
      this.stableScaleDownTarget = raw;
      this.cancelPendingScaleDown();
      return raw;
    }
    if (this.pendingScaleDownTarget !== raw) {
      this.pendingScaleDownTarget = raw;
      this.pendingScaleDownSince = now;
    }
    if (
      this.pendingScaleDownSince !== null
      && now - this.pendingScaleDownSince >= this.scaleDownDebounceMs
    ) {
      this.stableScaleDownTarget = raw;
      this.cancelPendingScaleDown();
      return raw;
    }
    return this.stableScaleDownTarget;
  }

  private readPresence(bot: ResidentBot | undefined): ResidentPresence | undefined {
    if (!bot || typeof bot.getResidentPresence !== 'function') return undefined;
    try {
      const presence = bot.getResidentPresence();
      if (!presence || typeof presence !== 'object') return undefined;
      return presence;
    } catch {
      return undefined;
    }
  }

  private readBotPlayerId(bot: ResidentBot | undefined): string {
    if (!bot) return '';
    const direct = (bot as unknown as { playerId?: unknown }).playerId;
    if (typeof direct === 'string' && direct.length > 0) return direct;
    const presence = this.readPresence(bot);
    if (presence && typeof presence.playerId === 'string' && presence.playerId.length > 0) {
      return presence.playerId;
    }
    return '';
  }

  private readBotTrackingId(bot: ResidentBot | undefined): string {
    if (!bot) return '';
    const playerId = this.readBotPlayerId(bot);
    if (playerId) return playerId;
    if (typeof bot.accountId === 'string' && bot.accountId.length > 0) return bot.accountId;
    return '';
  }

  private rememberKnownBotId(playerId: string): void {
    if (!playerId) return;
    if (this.knownBotIds.has(playerId)) return;
    this.knownBotIds.add(playerId);
    while (this.knownBotIds.size > this.maxKnownBotIds) {
      const oldest = this.knownBotIds.values().next().value as string | undefined;
      if (oldest === undefined) break;
      this.knownBotIds.delete(oldest);
    }
  }

  /** Dynamic predicate passed to HeadlessBotOptions via bot-factory. */
  private readonly isSyntheticPlayer = (playerId: string): boolean => {
    if (typeof playerId !== 'string' || playerId.length === 0) return false;
    return this.knownBotIds.has(playerId);
  };

  /** Exposed for diagnostics/tests; do not mutate. */
  getKnownBotIds(): ReadonlySet<string> {
    return this.knownBotIds;
  }

  private observeBotIdentity(
    slot: BotSlot,
    bot: ResidentBot,
    now: number = this.clock(),
    clearPending = false,
  ): void {
    const playerId = this.readBotPlayerId(bot);
    if (playerId) {
      slot.playerId = playerId;
      this.rememberKnownBotId(playerId);
      if (clearPending && this.populationController.hasPending(playerId)) {
        this.populationController.removePending(playerId, now);
      }
    }
    if (typeof bot.accountId === 'string' && bot.accountId.length > 0) {
      this.rememberKnownBotId(bot.accountId);
    }
    const presence = this.readPresence(bot);
    if (presence?.instanceId) slot.instanceId = presence.instanceId;
  }

  private recordPendingDeparture(slot: BotSlot, bot: ResidentBot, now: number): void {
    const id = this.readBotTrackingId(bot) || slot.playerId || '';
    if (!id) return;
    this.rememberKnownBotId(id);
    this.populationController.noteDeparture(id, now);
  }

  private async scaleDownExcess(desired: number, now: number): Promise<void> {
    const joinedSlots = this.slots.filter((slot) => slot.bot && slot.bot.isActive);
    const excess = joinedSlots.length - desired;
    if (excess <= 0) return;

    type Candidate = PruneCandidate & { slot: BotSlot; bot: ResidentBot };
    const wallNow = Date.now();
    const candidates: Candidate[] = joinedSlots.map((slot) => {
      const bot = slot.bot!;
      const presence = this.readPresence(bot);
      const rawLast = presence?.lastHumanInteractionAt ?? null;
      // Core presence uses Date.now wall-clock while supervisor timers use the
      // injectable monotonic clock. Shift wall-clock values into the current
      // clock base when they are clearly ahead of it so the recent window works
      // in production and with injected clocks in tests.
      const lastHumanInteractionAt = rawLast !== null && rawLast > now + 60_000
        ? rawLast - (wallNow - now)
        : rawLast;
      return {
        key: `${slot.index}:${slot.identity.key}`,
        index: slot.index,
        visibleHumanIds: Array.isArray(presence?.visibleHumanIds) ? presence!.visibleHumanIds : [],
        lastHumanInteractionAt,
        isDueling: isDuelingSafe(bot),
        followingPlayerId: presence?.followingPlayerId ?? null,
        slot,
        bot,
      };
    });

    const selected = selectBotsToRemove(candidates, excess, {
      now,
      recentInteractionMs: this.recentHumanInteractionMs,
      seed: this.seed,
    });
    if (selected.length === 0) return;

    const disposals: Promise<void>[] = [];
    for (const decision of selected) {
      const { slot, bot } = decision.candidate;
      if (slot.bot !== bot) continue;
      this.recordPendingDeparture(slot, bot, now);
      this.removalsByReason[decision.reason] = (this.removalsByReason[decision.reason] ?? 0) + 1;
      const pop = this.populationController.snapshot();
      this.log(
        `[resident] scale-down dispose ${slot.identity.displayName} (#${slot.index}) ` +
        `reason=${decision.reason}${decision.duelFallback ? ':duel-fallback' : ''} ` +
        `visibleHumans=${decision.visibleHumans} dueling=${Boolean(decision.candidate.isDueling)} ` +
        `desired=${desired} humanPlayers=${pop.humanPlayers} pending=${pop.pendingDepartures}`,
      );
      slot.bot = undefined;
      slot.generation += 1;
      slot.starting = false;
      slot.hasStarted = false;
      slot.consecutiveFailures = 0;
      slot.nextStartAt = now;
      slot.lastSignature = '';
      slot.everActive = false;
      slot.playerId = undefined;
      slot.instanceId = undefined;
      disposals.push((async () => {
        try {
          await Promise.resolve(bot.dispose());
          this.disposedBots += 1;
        } catch (err) {
          this.errorCount += 1;
          this.log(`[resident] dispose error for ${slot.identity.displayName}: ${errorMessage(err)}`);
        }
      })());
    }
    if (disposals.length > 0) await Promise.allSettled(disposals);
  }

  private async launchUpTo(allowed: number, now: number): Promise<void> {
    let live = 0;
    for (const slot of this.slots) {
      if (slot.bot || slot.starting) live += 1;
    }
    if (live >= allowed) return;
    const launches: Promise<void>[] = [];
    for (const slot of this.slots) {
      if (live >= allowed) break;
      if (slot.bot || slot.starting) continue;
      if (now < slot.nextStartAt) continue;
      launches.push(this.launchSlot(slot, now));
      live += 1;
    }
    if (launches.length > 0) await Promise.allSettled(launches);
  }

  private logBotDiagnostics(): void {
    for (const slot of this.slots) {
      const bot = slot.bot as (ResidentBot & { getDuelDiagnostics?: () => Record<string, unknown> }) | undefined;
      const diagnostics = bot?.getDuelDiagnostics?.();
      if (!diagnostics) continue;
      this.log(`[resident][diag] ${slot.identity.displayName} ${JSON.stringify(diagnostics)}`);
    }
  }

  private scheduledBots(now: number, desiredBots: number): number {
    const clampedDesired = Math.max(0, Math.min(this.maxBots, desiredBots));
    if (clampedDesired <= 0) return 0;
    if (this.rampSec <= 0 || this.maxBots <= 1) return clampedDesired;
    const elapsed = Math.max(0, now - this.startTime);
    const launchIntervalMs = (this.rampSec * 1000) / this.maxBots;
    const ramped = Math.min(
      this.maxBots,
      Math.floor(elapsed / Math.max(1, launchIntervalMs)) + 1,
    );
    return Math.min(clampedDesired, ramped);
  }

  private chooseStrategy(slot: BotSlot): string {
    if (this.pinnedStrategy !== undefined) return this.pinnedStrategy;
    const ids = this.registry.ids();
    if (ids.length === 0) throw new Error('Strategy registry is empty');
    return this.strategyStore.select(slot.identity.key, ids) ?? ids[0];
  }

  private launchSlot(slot: BotSlot, now: number): Promise<void> {
    if (slot.starting || slot.bot) return Promise.resolve();
    if (!slot.strategy) {
      slot.strategy = this.chooseStrategy(slot);
    }
    if (slot.pendingStrategy && !slot.bot) {
      slot.strategy = slot.pendingStrategy;
      slot.pendingStrategy = undefined;
    }
    const strategy = slot.strategy;
    const config = this.registry.createConfig(this.templateConfig, strategy);
    slot.config = config;
    slot.starting = true;
    slot.hasStarted = true;
    slot.startedAt = now;
    slot.lastProgressAt = now;
    slot.lastSignature = '';
    slot.everActive = false;
    slot.startAttempts += 1;
    const generation = ++slot.generation;

    const hooks = this.makeHooks(slot, generation);
    const authenticator: BotAuthenticator | undefined = this.auth.authenticatorFor(slot.index);
    const context: ResidentBotCreateContext = {
      index: slot.index,
      identity: slot.identity,
      districtId: this.districtId,
      config,
      hooks,
      authenticator,
      selectDuelSpell: (bot, spells) => {
        void bot;
        return this.strategyStore.selectSpell(slot.identity.key, spells);
      },
      isSyntheticPlayer: this.isSyntheticPlayer,
    };

    const creation = (async () => {
      let bot: ResidentBot;
      try {
        bot = await Promise.resolve(this.botFactory(context));
      } catch (err) {
        this.errorCount += 1;
        slot.lastError = `create: ${errorMessage(err)}`;
        this.scheduleRetryAfterFailure(slot, now);
        return;
      }
      if (this.stopping || slot.generation !== generation) {
        try {
          await Promise.resolve(bot.dispose());
          this.disposedBots += 1;
        } catch {
          // Ignore disposal failure for a bot discarded during shutdown.
        }
        return;
      }
      slot.bot = bot;
      slot.starting = false;
      this.createdTotal += 1;
      this.log(
        `[resident] started bot ${slot.identity.displayName} (#${slot.index}) ` +
        `strategy=${strategy} district=${this.districtId}`,
      );
      let startResult: Promise<void> | void;
      try {
        startResult = bot.start();
      } catch (err) {
        startResult = Promise.reject(err);
      }
      slot.startPromise = Promise.resolve(startResult)
        .then(() => undefined)
        .catch((err) => {
          if (this.stopping || slot.generation !== generation || slot.bot !== bot) return;
          this.errorCount += 1;
          slot.lastError = `start: ${errorMessage(err)}`;
          void this.replaceBot(slot, `start error: ${errorMessage(err)}`, this.clock());
        });
    })();

    slot.startingPromise = creation.finally(() => {
      slot.starting = false;
    });
    return slot.startingPromise;
  }

  private scheduleRetryAfterFailure(slot: BotSlot, now: number): void {
    slot.consecutiveFailures += 1;
    const delay = this.backoffDelay(slot);
    slot.nextStartAt = now + delay;
    slot.starting = false;
    this.log(
      `[resident] bot ${slot.identity.displayName} create failed; retrying in ${Math.round(delay)}ms`,
    );
  }

  private backoffDelay(slot: BotSlot): number {
    const exponent = Math.min(8, Math.max(0, slot.consecutiveFailures - 1));
    const base = Math.min(this.restartMaxDelayMs, this.restartBaseDelayMs * (2 ** exponent));
    const jitter = 0.75 + this.rand() * 0.5;
    return Math.max(1, base * jitter);
  }

  private async replaceBot(slot: BotSlot, reason: string, now: number): Promise<void> {
    const bot = slot.bot;
    if (!bot) return;
    const wasJoined = slot.everActive || Boolean(bot.isActive);
    if (wasJoined) {
      this.recordPendingDeparture(slot, bot, now);
    }
    slot.bot = undefined;
    slot.playerId = undefined;
    slot.instanceId = undefined;
    slot.generation += 1;
    slot.consecutiveFailures += 1;
    slot.lastError = reason;
    this.errorCount += 1;
    this.restarts += 1;
    const delay = this.backoffDelay(slot);
    slot.nextStartAt = now + delay;
    slot.starting = false;
    slot.lastSignature = '';
    slot.everActive = false;
    this.log(
      `[resident] bot ${slot.identity.displayName} needs replacement (${reason}); ` +
      `backoff ${Math.round(delay)}ms`,
    );
    try {
      await Promise.resolve(bot.dispose());
      this.disposedBots += 1;
    } catch (err) {
      this.log(`[resident] dispose error for ${slot.identity.displayName}: ${errorMessage(err)}`);
    }
  }

  private async checkHealth(slot: BotSlot, now: number): Promise<void> {
    const bot = slot.bot;
    if (!bot) return;
    const connected = Boolean(bot.isConnected);
    const active = Boolean(bot.isActive);
    const phase = String(bot.phase);
    const signature = `${connected}|${active}|${phase}`;
    if (signature !== slot.lastSignature) {
      slot.lastSignature = signature;
      slot.lastProgressAt = now;
    }

    if (active) {
      slot.everActive = true;
      if (slot.consecutiveFailures !== 0) slot.consecutiveFailures = 0;
      return;
    }

    if (phase === 'failed' || phase === 'closed') {
      await this.replaceBot(slot, `phase=${phase}`, now);
      return;
    }

    if (!slot.everActive) {
      if (now - slot.startedAt >= this.startupTimeoutMs) {
        await this.replaceBot(slot, 'startup timeout', now);
      }
      return;
    }

    if (connected) {
      if (now - slot.lastProgressAt >= this.stuckTimeoutMs) {
        await this.replaceBot(slot, 'stuck connected but not joined/active', now);
      }
    } else if (now - slot.lastProgressAt >= this.disconnectedTimeoutMs) {
      await this.replaceBot(slot, 'disconnected timeout', now);
    }
  }

  private reviewStrategiesIfDue(now: number): void {
    if (now < this.nextStrategyReviewAt) return;
    this.nextStrategyReviewAt = now + this.strategyReviewIntervalMs;
    if (this.pinnedStrategy !== undefined) return;
    const ids = this.registry.ids();
    if (ids.length === 0) return;
    for (const slot of this.slots) {
      if (!slot.hasStarted && !slot.bot) {
        // Not launched yet: selection will happen fresh at launch.
        continue;
      }
      const selected = this.strategyStore.select(slot.identity.key, ids)
        ?? slot.strategy
        ?? ids[0];
      if (selected !== (slot.bot ? slot.strategy : slot.pendingStrategy ?? slot.strategy)) {
        if (!slot.strategy && !slot.bot) {
          slot.strategy = selected;
        } else if (selected !== slot.strategy) {
          slot.pendingStrategy = selected;
        }
      }
    }
  }

  private applyPendingStrategies(now: number): void {
    for (const slot of this.slots) {
      const pending = slot.pendingStrategy;
      if (!pending) continue;
      if (slot.bot && isDuelingSafe(slot.bot)) {
        // Never interrupt an active duel just to switch profile.
        continue;
      }
      const previous = slot.strategy;
      if (slot.bot && slot.config) {
        this.registry.applyConfigInPlace(slot.config, this.templateConfig, pending);
      }
      slot.strategy = pending;
      slot.pendingStrategy = undefined;
      this.profileChanges += 1;
      this.log(
        `[resident] bot ${slot.identity.displayName} strategy ${previous ?? '(none)'} -> ${pending}` +
        (slot.bot ? '' : ' (pending next launch)'),
      );
      void now;
    }
  }

  private makeHooks(slot: BotSlot, generation: number): ResidentBotHooks {
    const isCurrentBot = (bot: HeadlessBot): boolean =>
      slot.generation === generation
      && slot.bot === (bot as unknown as ResidentBot);
    return {
      onConnectedChange: (bot, connected) => {
        // Disconnect/offline callbacks must never clear pending departures.
        if (!connected) return;
        if (!isCurrentBot(bot)) return;
        this.observeBotIdentity(slot, bot as unknown as ResidentBot, this.clock(), true);
      },
      onInstanceObserved: (bot, instanceId, _districtId) => {
        if (!isCurrentBot(bot)) return;
        this.instanceEvents += 1;
        slot.instanceId = instanceId;
        this.observeBotIdentity(slot, bot as unknown as ResidentBot, this.clock(), true);
      },
      onRewardKeyObserved: (_bot, _key, _matchId) => {
        this.rewardKeysObserved += 1;
        this.actionCount += 1;
      },
      onBehaviorOutcome: (_bot, outcome: BotBehaviorOutcome) => {
        this.actionCount += 1;
        this.behaviorOutcomes += 1;
        if (outcome.success) this.outcomeSuccesses += 1;
        else this.outcomeFailures += 1;
        this.strategyStore.recordBehaviorOutcome(slot.identity.key, outcome);
      },
    };
  }

  getMetrics(now: number = this.clock()): ResidentSupervisorMetrics {
    let spawned = 0;
    let connected = 0;
    let joined = 0;
    let starting = 0;
    let pendingRetries = 0;
    let visibleBots = 0;
    let invisibleBots = 0;
    let followBots = 0;
    const strategies: Record<string, number> = {};
    for (const slot of this.slots) {
      if (slot.starting) starting += 1;
      if (!slot.bot) {
        if (slot.hasStarted) pendingRetries += 1;
        continue;
      }
      spawned += 1;
      if (slot.bot.isConnected) connected += 1;
      if (slot.bot.isActive) joined += 1;
      const presence = this.readPresence(slot.bot);
      if (presence && Array.isArray(presence.visibleHumanIds) && presence.visibleHumanIds.length > 0) {
        visibleBots += 1;
      } else {
        invisibleBots += 1;
      }
      if (presence && typeof presence.followingPlayerId === 'string' && presence.followingPlayerId.length > 0) {
        followBots += 1;
      }
      const strategy = slot.strategy ?? 'unknown';
      strategies[strategy] = (strategies[strategy] ?? 0) + 1;
    }
    const sortedStrategies: Record<string, number> = {};
    for (const key of Object.keys(strategies).sort()) {
      sortedStrategies[key] = strategies[key];
    }
    const sortedRemovals: Record<string, number> = {};
    for (const key of Object.keys(this.removalsByReason).sort()) {
      sortedRemovals[key] = this.removalsByReason[key];
    }
    const population = this.populationController.snapshot();
    const desired = this.currentDesiredBots();
    const stableDesired = this.humanPlayersProvider
      ? (this.stableScaleDownTarget ?? desired)
      : desired;
    const pendingScaleDownAgeMs = this.pendingScaleDownSince === null
      ? null
      : Math.max(0, now - this.pendingScaleDownSince);
    return {
      uptimeMs: this.started ? Math.max(0, now - this.startTime) : 0,
      targetBots: desired,
      maxBots: this.maxBots,
      desiredBots: desired,
      stableDesiredBots: stableDesired,
      pendingScaleDownTarget: this.pendingScaleDownTarget,
      pendingScaleDownAgeMs,
      humanPlayers: this.humanPlayersProvider ? population.humanPlayers : 0,
      presenceActivePlayers: this.humanPlayersProvider ? population.presenceActivePlayers : null,
      presenceSyntheticPlayers: this.humanPlayersProvider ? population.presenceSyntheticPlayers : null,
      scheduledBots: this.started ? this.scheduledBots(now, stableDesired) : 0,
      pendingDepartures: population.pendingDepartures,
      populationEstimateAvailable: this.humanPlayersProvider ? population.hasEstimate : true,
      populationFailures: population.failures,
      visibleBots,
      invisibleBots,
      followBots,
      removalsByReason: sortedRemovals,
      spawned,
      createdTotal: this.createdTotal,
      connected,
      joined,
      starting,
      pendingRetries,
      errors: this.errorCount,
      restarts: this.restarts,
      disposedBots: this.disposedBots,
      actions: this.actionCount,
      behaviorOutcomes: this.behaviorOutcomes,
      outcomeSuccesses: this.outcomeSuccesses,
      outcomeFailures: this.outcomeFailures,
      profileChanges: this.profileChanges,
      instanceEvents: this.instanceEvents,
      rewardKeysObserved: this.rewardKeysObserved,
      strategies: sortedStrategies,
      pinnedStrategy: this.pinnedStrategy,
    };
  }

  private formatMetrics(now: number): string {
    const m = this.getMetrics(now);
    const strategies = Object.entries(m.strategies)
      .map(([id, count]) => `${id}:${count}`)
      .join(',') || 'none';
    const removals = Object.entries(m.removalsByReason)
      .map(([id, count]) => `${id}:${count}`)
      .join(',') || 'none';
    return (
      `[resident] max=${m.maxBots} desired=${m.desiredBots} stable=${m.stableDesiredBots} ` +
      `pendingTarget=${m.pendingScaleDownTarget ?? 'none'} ` +
      `pendingAgeMs=${m.pendingScaleDownAgeMs ?? 'n/a'} ` +
      `humanPlayers=${m.humanPlayers} ` +
      `presenceActive=${m.presenceActivePlayers ?? 'n/a'} ` +
      `presenceSynthetic=${m.presenceSyntheticPlayers ?? 'n/a'} ` +
      `pending=${m.pendingDepartures} ` +
      `scheduled=${m.scheduledBots} spawned=${m.spawned} ` +
      `connected=${m.connected} joined=${m.joined} starting=${m.starting} retries=${m.pendingRetries} ` +
      `visible=${m.visibleBots} invisible=${m.invisibleBots} follows=${m.followBots} ` +
      `removals={${removals}} errors=${m.errors} restarts=${m.restarts} actions=${m.actions} ` +
      `outcomes=${m.behaviorOutcomes}(ok=${m.outcomeSuccesses},fail=${m.outcomeFailures}) ` +
      `profiles=${m.profileChanges} strategies={${strategies}}` +
      (m.pinnedStrategy ? ` pinned=${m.pinnedStrategy}` : '')
    );
  }

  private log(line: string): void {
    this.logger(line);
  }

  private installSignals(): void {
    const signals: NodeJS.Signals[] = ['SIGINT', 'SIGTERM'];
    for (const signal of signals) {
      const handler = (): void => {
        void this.stop(`signal ${signal}`);
      };
      process.once(signal, handler);
      this.signalHandlers.set(signal, handler);
    }
  }

  private removeSignals(): void {
    for (const [signal, handler] of this.signalHandlers) {
      process.off(signal, handler);
    }
    this.signalHandlers.clear();
  }
}

export function createBareResidentHooks(
  onBehaviorOutcome?: (bot: HeadlessBot, outcome: BotBehaviorOutcome) => void,
): ResidentBotHooks {
  return {
    onConnectedChange: () => {},
    onInstanceObserved: () => {},
    onRewardKeyObserved: () => {},
    onBehaviorOutcome,
  };
}
