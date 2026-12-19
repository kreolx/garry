import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { defaultConfig } from './config.js';
import { HttpClient } from './http-client.js';
import { MetricsRegistry } from './metrics.js';
import { MiniGamePairingCoordinator } from './minigames.js';
import { TopologyCache } from './world-cache.js';
import {
  DevAuthProvider,
  loadPasswordCredentials,
  PasswordAuthProvider,
  type ResidentAuthProvider,
} from './resident/auth.js';
import { AdaptiveStrategyStore } from './resident/adaptive-store.js';
import { createHeadlessBotFactory, toWsUrl } from './resident/bot-factory.js';
import { createDefaultStrategyRegistry } from './resident/strategy-registry.js';
import { ResidentSupervisor } from './resident/supervisor.js';
import type { HumanPlayersProvider } from './resident/population.js';
import {
  BOT_HOST_CONTROL_KEY_ENV,
  createBotHostPresenceClient,
} from './resident/presence.js';
import { mulberry32, setResidentConfigFields, timingSetting } from './resident/types.js';

const AUTH_MODES = ['dev', 'password'] as const;
type AuthMode = typeof AUTH_MODES[number];

const DEFAULT_SERVER = 'http://localhost:8080';
const DEFAULT_LEARNING_FILE = path.resolve(
  path.dirname(fileURLToPath(import.meta.url)),
  '..',
  'reports',
  'resident-learning.json',
);

const VALUE_OPTIONS = new Set([
  'server', 'bots', 'district', 'input-hz', 'ramp', 'seed', 'auth', 'credentials',
  'learning-file', 'learning', 'strategy', 'run-seconds', 'review-interval', 'log-interval',
]);
const BOOLEAN_FLAGS = new Set(['help', 'static-population']);

interface ParsedArgs {
  values: Map<string, string[]>;
  flags: Set<string>;
}

function parseArgs(argv: string[]): ParsedArgs {
  const values = new Map<string, string[]>();
  const flags = new Set<string>();
  for (let i = 0; i < argv.length; i += 1) {
    const arg = argv[i];
    if (!arg.startsWith('--')) {
      throw new Error(`Unexpected argument '${arg}'. Use --help for usage.`);
    }
    const eq = arg.indexOf('=');
    let key: string;
    let inlineValue: string | undefined;
    if (eq >= 0) {
      key = arg.slice(2, eq);
      inlineValue = arg.slice(eq + 1);
    } else {
      key = arg.slice(2);
    }
    if (BOOLEAN_FLAGS.has(key)) {
      if (inlineValue !== undefined) {
        throw new Error(`--${key} does not take a value`);
      }
      flags.add(key);
      continue;
    }
    if (!VALUE_OPTIONS.has(key)) {
      throw new Error(`Unknown option --${key}. Use --help for usage.`);
    }
    let value: string;
    if (inlineValue !== undefined) {
      value = inlineValue;
    } else {
      const next = argv[i + 1];
      if (next === undefined || next.startsWith('--')) {
        throw new Error(`Missing value for --${key}`);
      }
      value = next;
      i += 1;
    }
    const list = values.get(key) ?? [];
    list.push(value);
    values.set(key, list);
  }
  return { values, flags };
}

function printHelp(): void {
  console.log(`Winter Hogsmeade persistent adaptive resident bots

Usage:
  node load-tests/dist/resident-cli.js [options]
  npm --prefix load-tests run resident -- [options]

Options:
  --server <url>              Server base URL (default ${DEFAULT_SERVER}; docker: http://server:8080)
  --bots <n>                  Maximum resident bots; dynamic desired = max(0, bots - humans) (default 50)
  --district <id>             District id, d_<x>_<y> (default d_0_0)
  --input-hz <hz>             Movement InputCommand rate, (0, 30] (default 10)
  --ramp <sec>                Staggered ramp-up duration (default 60)
  --seed <n>                  Deterministic seed for ramp/backoff/exploration (default 20261214)
  --auth <dev|password>       Auth mode (default password; dev must be explicit)
  --credentials <file>        JSON password credentials: [{login,password,displayName?}] (required for password)
  --learning-file <file>      Adaptive learning JSON file (default ${DEFAULT_LEARNING_FILE})
  --learning <file>           Backwards-compatible alias for --learning-file
  --strategy <id>             Pin all bots to one registered strategy for diagnostics
                              (explore, social, duel, minigame, chores; default: adaptive;
                              duel = combat-ready/training profile, useful for readiness/incoming-response smoke)
  --run-seconds <sec>         Optional finite smoke-test duration; default runs until SIGINT/SIGTERM
  --review-interval <sec>     Adaptive profile review interval (default 60)
  --log-interval <sec>        Periodic metrics log interval (default 30)
  --static-population         Explicitly disable dynamic human-aware population (fixed --bots)
  --help                      Show this help

Notes:
  - Password credentials are secrets and are never logged or written to learning files.
  - Password mode requires at least one distinct credential per target bot; startup fails
    clearly if the credentials file has fewer entries than --bots.
  - In dev mode HeadlessBot uses the existing dev-login path; there is no silent fallback
    from password to dev auth.
  - Economy/payment mocks, reconnect and handoff are disabled for residents by default;
    all profiles keep enableDuels=true and force enableOutgoingDuels=false so every resident
    answers incoming duels. Player follow is enabled safely on all resident configs;
    only the explore profile opts into a small bounded handoff sample rate.
  - Population is dynamic by default: the host calls the protected internal
    POST /internal/bot-host/presence endpoint with Bearer BOT_HOST_CONTROL_KEY and
    maintains desired = max(0, --bots - humanPlayers), pruning excess joined bots
    with visibility/interaction/duel-preserving priority and scale-down debounce.
    BOT_HOST_CONTROL_KEY must match server BotHost:ControlKey and is never logged.
    Pass --static-population to run with a fixed --bots population instead.
  - Only players initiate duels. Bots never challenge each other or humans; the duel profile
    is a combat-ready/training profile (fast accepts) and does not initiate challenges.
  - --strategy pins only selection: outcome recording and learning persistence remain active;
    duel outcomes from accepted player challenges (including spell stats) are still learned.
`);
}

function getLast(args: ParsedArgs, key: string): string | undefined {
  const list = args.values.get(key);
  return list?.[list.length - 1];
}

function parseNumber(raw: string, option: string): number {
  const trimmed = raw.trim();
  if (!trimmed) throw new Error(`--${option} must not be empty`);
  const n = Number(trimmed);
  if (!Number.isFinite(n)) throw new Error(`--${option} must be a finite number (got '${raw}')`);
  return n;
}

function parseInteger(raw: string, option: string): number {
  const n = parseNumber(raw, option);
  if (!Number.isInteger(n)) throw new Error(`--${option} must be an integer (got '${raw}')`);
  return n;
}

interface CliOptions {
  serverUrl: string;
  bots: number;
  district: string;
  inputHz: number;
  rampSec: number;
  seed: number;
  authMode: AuthMode;
  credentialsPath?: string;
  learningFile: string;
  strategy?: string;
  runSeconds?: number;
  reviewIntervalSec: number;
  logIntervalSec: number;
  staticPopulation: boolean;
}

function parseCliOptions(argv: string[]): CliOptions | null {
  const args = parseArgs(argv);
  if (args.flags.has('help')) {
    printHelp();
    return null;
  }

  for (const key of ['server', 'bots', 'district', 'input-hz', 'ramp', 'seed', 'auth', 'learning-file', 'learning', 'strategy', 'run-seconds', 'review-interval', 'log-interval']) {
    const list = args.values.get(key);
    if (list && list.length > 1) {
      throw new Error(`--${key} was provided more than once`);
    }
  }
  if (args.values.has('learning-file') && args.values.has('learning')) {
    throw new Error('Use only one of --learning-file or its alias --learning');
  }

  const serverRaw = getLast(args, 'server') ?? DEFAULT_SERVER;
  let parsedUrl: URL;
  try {
    parsedUrl = new URL(serverRaw);
  } catch {
    throw new Error(`--server must be a valid URL (got '${serverRaw}')`);
  }
  if (parsedUrl.protocol !== 'http:' && parsedUrl.protocol !== 'https:') {
    throw new Error('--server must use http:// or https://');
  }
  if (parsedUrl.username || parsedUrl.password) {
    throw new Error('--server must not contain credentials in the URL');
  }
  if (!parsedUrl.hostname) throw new Error('--server must include a hostname');
  const serverUrl = serverRaw.replace(/\/+$/, '');

  const bots = parseInteger(getLast(args, 'bots') ?? '50', 'bots');
  if (bots <= 0) throw new Error('--bots must be a positive integer');
  if (bots > 10_000) throw new Error('--bots must be <= 10000');

  const district = getLast(args, 'district') ?? 'd_0_0';
  if (!/^d_\d+_\d+$/.test(district)) {
    throw new Error(`--district must match d_<x>_<y> (got '${district}')`);
  }

  const inputHz = parseNumber(getLast(args, 'input-hz') ?? '10', 'input-hz');
  if (!(inputHz > 0 && inputHz <= 30)) {
    throw new Error('--input-hz must be in (0, 30]');
  }

  const rampSec = parseNumber(getLast(args, 'ramp') ?? '60', 'ramp');
  if (rampSec < 0) throw new Error('--ramp must be >= 0');

  const seed = parseInteger(getLast(args, 'seed') ?? '20261214', 'seed');
  if (!Number.isSafeInteger(seed)) throw new Error('--seed must be a safe integer');

  const authRaw = getLast(args, 'auth') ?? 'password';
  if (!AUTH_MODES.includes(authRaw as AuthMode)) {
    throw new Error(`--auth must be one of: ${AUTH_MODES.join(', ')}`);
  }
  const authMode = authRaw as AuthMode;
  const credentialsRaw = getLast(args, 'credentials');
  if (authMode === 'password' && (credentialsRaw === undefined || credentialsRaw.trim() === '')) {
    throw new Error('--credentials <file> is required when --auth password (the default)');
  }
  if (authMode === 'dev' && credentialsRaw !== undefined && credentialsRaw.trim() === '') {
    throw new Error('--credentials must not be empty when provided');
  }

  const learningRaw = getLast(args, 'learning-file') ?? getLast(args, 'learning');
  if (learningRaw !== undefined && learningRaw.trim() === '') {
    throw new Error('--learning-file must not be empty');
  }
  const learningFile = learningRaw === undefined
    ? DEFAULT_LEARNING_FILE
    : path.resolve(learningRaw.trim());

  const strategyRaw = getLast(args, 'strategy');
  let strategy: string | undefined;
  if (strategyRaw !== undefined) {
    strategy = strategyRaw.trim();
    if (!strategy) throw new Error('--strategy must not be empty');
  }

  let runSeconds: number | undefined;
  const runRaw = getLast(args, 'run-seconds');
  if (runRaw !== undefined) {
    runSeconds = parseNumber(runRaw, 'run-seconds');
    if (!(runSeconds > 0)) throw new Error('--run-seconds must be > 0');
  }

  const reviewIntervalSec = parseNumber(
    getLast(args, 'review-interval') ?? '60',
    'review-interval',
  );
  if (!(reviewIntervalSec > 0)) throw new Error('--review-interval must be > 0');

  const logIntervalSec = parseNumber(getLast(args, 'log-interval') ?? '30', 'log-interval');
  if (!(logIntervalSec > 0)) throw new Error('--log-interval must be > 0');

  return {
    serverUrl,
    bots,
    district,
    inputHz,
    rampSec,
    seed,
    authMode,
    credentialsPath: credentialsRaw ? path.resolve(credentialsRaw.trim()) : undefined,
    learningFile,
    strategy,
    runSeconds,
    reviewIntervalSec,
    logIntervalSec,
    staticPopulation: args.flags.has('static-population'),
  };
}

async function main(): Promise<void> {
  const opts = parseCliOptions(process.argv.slice(2));
  if (!opts) return;

  const controlKey = process.env[BOT_HOST_CONTROL_KEY_ENV]?.trim() ?? '';
  if (!opts.staticPopulation && controlKey.length === 0) {
    throw new Error(
      `${BOT_HOST_CONTROL_KEY_ENV} is required for dynamic population. Set it to the same value ` +
      'as server BotHost:ControlKey (never logged), or pass --static-population for a fixed ' +
      '--bots population.',
    );
  }

  const registry = createDefaultStrategyRegistry();
  if (opts.strategy !== undefined && !registry.has(opts.strategy)) {
    throw new Error(
      `Unknown --strategy '${opts.strategy}'. Registered strategies: ${registry.ids().join(', ')}`,
    );
  }

  const config = defaultConfig('custom');
  config.serverUrl = opts.serverUrl;
  config.metricsUrl = `${opts.serverUrl}/metrics`;
  config.seed = opts.seed;
  config.inputHz = opts.inputHz;
  config.rampSec = opts.rampSec;
  config.districts = 1;
  config.playersPerDistrict = opts.bots;
  config.districtGridColumns = 1;
  config.enableEconomy = false;
  config.mockPaymentSampleRate = 0;
  config.enableReconnect = false;
  config.reconnectSampleRate = 0;
  config.handoffSampleRate = 0;

  const http = new HttpClient(opts.serverUrl, Math.min(1024, Math.max(64, opts.bots)));
  let authProvider: ResidentAuthProvider | undefined;
  try {
    if (opts.authMode === 'dev') {
      authProvider = new DevAuthProvider(opts.bots);
    } else {
      const credentials = loadPasswordCredentials(opts.credentialsPath!);
      authProvider = new PasswordAuthProvider({
        credentials,
        botCount: opts.bots,
        http,
        timeoutMs: config.handshakeTimeoutMs,
      });
    }

    const botDisplayNames = Array.from(
      { length: opts.bots },
      (_, index) => authProvider!.identityFor(index).displayName,
    );
    setResidentConfigFields(config, {
      enableDuels: true,
      enableOutgoingDuels: false,
      duelChallengeIntervalSec: timingSetting(60, 120),
      duelAcceptDelaySec: timingSetting(0.4, 1.2),
      botDisplayNames,
      districtIdOverride: opts.district,
      enablePlayerFollow: true,
      playerFollowChance: 0.5,
      playerFollowDurationSec: timingSetting(15, 40),
      playerFollowDistancePx: 160,
      playerFollowLostTimeoutSec: 8,
    });

    const store = new AdaptiveStrategyStore({
      filePath: opts.learningFile,
      rng: mulberry32((opts.seed ^ 0x9e3779b1) >>> 0),
      onWarning: (message) => console.warn(`[resident] learning: ${message}`),
    });

    const factory = createHeadlessBotFactory({
      http,
      topology: new TopologyCache(),
      metrics: new MetricsRegistry(),
      pairing: new MiniGamePairingCoordinator(),
      wsBaseUrl: toWsUrl(opts.serverUrl),
    });

    const humanPlayersProvider: HumanPlayersProvider | undefined = opts.staticPopulation
      ? undefined
      : createBotHostPresenceClient({
        http,
        controlKey,
        timeoutMs: 3_000,
      });

    const supervisor = new ResidentSupervisor({
      config,
      maxBots: opts.bots,
      humanPlayersProvider,
      rampSec: opts.rampSec,
      seed: opts.seed,
      inputHz: opts.inputHz,
      district: opts.district,
      auth: authProvider,
      strategyStore: store,
      registry,
      botFactory: factory,
      pinnedStrategy: opts.strategy,
      runSeconds: opts.runSeconds,
      strategyReviewIntervalSec: opts.reviewIntervalSec,
      metricsLogIntervalSec: opts.logIntervalSec,
    });

    console.log(
      `[resident] maxBots=${opts.bots} ` +
      (opts.staticPopulation
        ? 'dynamicPopulation=false staticPopulation=true '
        : 'dynamicPopulation=true humanPlayersSource=protected-presence-api ') +
      `server=${opts.serverUrl} ` +
      `district=${opts.district} inputHz=${opts.inputHz} ramp=${opts.rampSec}s seed=${opts.seed} ` +
      `auth=${authProvider.describe()} strategy=${opts.strategy ?? 'adaptive'} ` +
      `learning=${opts.learningFile}` +
      (opts.runSeconds !== undefined ? ` runSeconds=${opts.runSeconds}` : ' (infinite until signal)'),
    );

    const summary = await supervisor.run();
    console.log(
      `[resident] final: created=${summary.createdTotal} disposed=${summary.disposedBots} ` +
      `spawned=${summary.spawned} connected=${summary.connected} joined=${summary.joined} ` +
      `desired=${summary.desiredBots} humanPlayers=${summary.humanPlayers} ` +
      `presenceActive=${summary.presenceActivePlayers ?? 'n/a'} ` +
      `presenceSynthetic=${summary.presenceSyntheticPlayers ?? 'n/a'} ` +
      `errors=${summary.errors} restarts=${summary.restarts} ` +
      `actions=${summary.actions} outcomes=${summary.behaviorOutcomes}`,
    );
  } finally {
    http.close();
  }
}

main().catch((err) => {
  console.error('[resident] Fatal error:', err instanceof Error ? err.message : String(err));
  process.exitCode = 2;
});
