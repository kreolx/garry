import { defaultConfig, validateConfig, type LoadConfig, type LoadMode } from './config.js';
import { LoadRunner } from './runner.js';

const MODES: LoadMode[] = ['self-test', 'short', 'stress', 'soak', 'capacity', 'custom'];

interface ParsedArgs {
  values: Map<string, string[]>;
  flags: Set<string>;
}

function parseArgs(argv: string[]): ParsedArgs {
  const values = new Map<string, string[]>();
  const flags = new Set<string>();
  for (let i = 0; i < argv.length; i += 1) {
    const arg = argv[i];
    if (!arg.startsWith('--')) continue;
    const eq = arg.indexOf('=');
    if (eq >= 0) {
      const key = arg.slice(2, eq);
      const val = arg.slice(eq + 1);
      const list = values.get(key) ?? [];
      list.push(val);
      values.set(key, list);
    } else {
      const key = arg.slice(2);
      const next = argv[i + 1];
      if (next !== undefined && !next.startsWith('--') && !BOOLEAN_FLAGS.has(key)) {
        const list = values.get(key) ?? [];
        list.push(next);
        values.set(key, list);
        i += 1;
      } else {
        flags.add(key);
      }
    }
  }
  return { values, flags };
}

const BOOLEAN_FLAGS = new Set([
  'help', 'no-capacity-check', 'no-doors', 'no-snowballs', 'no-clear-snow', 'no-economy',
  'no-minigames', 'no-movement', 'no-chunks', 'no-reconnect', 'no-interactions',
  'allow-short-soak', 'no-fail-on-slo',
]);

function printHelp(): void {
  console.log(`Winter Hogsmeade headless protocol load generator (Node 22 + binary WebSocket + HttpOnly dev auth)

Usage:
  node load-tests/dist/cli.js --mode <self-test|short|stress|soak|capacity> [options]
  npm run load:self-test | load:short | load:stress | load:soak | load:capacity

Options:
  --server <url>                 Server base URL (default http://localhost:8080)
  --metrics-url <url>            Prometheus endpoint (default <server>/metrics)
  --districts <n>                Number of districts (stress/soak default: 20)
  --players-per-district <n>     Players per district (stress/soak default: 50 -> 1000 bots)
  --duration <sec>               Total measured wall duration incl. ramp (stress: 90, soak: 3600)
  --ramp <sec>                   Ramp-up window within duration (stress: 30, soak: 60)
  --input-hz <hz>                Movement InputCommand rate per bot, 1..30 (default 15)
  --seed <n>                     Deterministic PRNG seed (default 20261214)
  --server-pid <pid>             Explicit server PID for CPU/RAM sampling
  --process-match <substr>       Process command-line substring (default Hogsmeade.Server)
  --docker-container <name>      Sample server resources via docker stats
  --metrics-interval <sec>       Prometheus & process sample interval (default 5)
  --checkpoint-interval <sec>    Soak checkpoint interval (default 60)
  --reconnect-rate <0..1>        Fraction of bots doing periodic abrupt reconnects (default 0.02)
  --mock-payment-rate <0..1>     Fraction of bots doing mock payment + replay check (default 0.02)
  --handoff-rate <0..1>          Fraction of bots walking across district borders (default 0.01)
  --capacity-limit <n>           Expected World:InstancePlayerLimit (default 50)
  --no-capacity-check            Skip 51st player / friend-join checks
  --no-doors | --no-snowballs | --no-clear-snow | --no-economy | --no-minigames
  --no-movement | --no-chunks | --no-reconnect | --no-interactions
  --allow-short-soak             Permit soak duration < 3600s (pipeline debugging only)
  --server-launch-mode <mode>    external (default) | single-ip-load-profile
  --server-config <K=V>          Record server env override in report (repeatable)
  --report-dir <dir>             Output directory (default load-tests/reports)
  --run-id <id>                  Report file base name
  --no-fail-on-slo               Exit 0 even when SLO checks fail
  --help                         Show this help
`);
}

function buildConfig(args: ParsedArgs): LoadConfig {
  const get = (key: string): string | undefined => args.values.get(key)?.[args.values.get(key)!.length - 1];
  const num = (key: string, fallback: number): number => {
    const raw = get(key);
    if (raw === undefined) return fallback;
    const n = Number(raw);
    if (!Number.isFinite(n)) throw new Error(`Invalid numeric value for --${key}: ${raw}`);
    return n;
  };

  const modeRaw = get('mode') ?? 'short';
  if (!MODES.includes(modeRaw as LoadMode)) {
    throw new Error(`Unknown mode '${modeRaw}'. Expected one of: ${MODES.join(', ')}`);
  }
  const mode = modeRaw as LoadMode;
  const config = defaultConfig(mode);

  if (get('server')) config.serverUrl = get('server')!.replace(/\/$/, '');
  config.metricsUrl = get('metrics-url') ?? `${config.serverUrl}/metrics`;
  config.districts = num('districts', config.districts);
  config.playersPerDistrict = num('players-per-district', config.playersPerDistrict);
  config.durationSec = num('duration', config.durationSec);
  config.rampSec = num('ramp', config.rampSec);
  config.inputHz = num('input-hz', config.inputHz);
  config.seed = num('seed', config.seed);
  config.serverPid = get('server-pid') ? num('server-pid', 0) : undefined;
  config.serverProcessMatch = get('process-match') ?? config.serverProcessMatch;
  config.dockerContainer = get('docker-container') ?? config.dockerContainer;
  config.metricsIntervalSec = num('metrics-interval', config.metricsIntervalSec);
  config.checkpointIntervalSec = num('checkpoint-interval', config.checkpointIntervalSec);
  config.reconnectSampleRate = num('reconnect-rate', config.reconnectSampleRate);
  config.mockPaymentSampleRate = num('mock-payment-rate', config.mockPaymentSampleRate);
  config.handoffSampleRate = num('handoff-rate', config.handoffSampleRate);
  config.capacityPlayerLimit = num('capacity-limit', config.capacityPlayerLimit);
  config.runCapacityChecks = !args.flags.has('no-capacity-check') && (config.runCapacityChecks || mode === 'capacity');

  config.enableDoors = !args.flags.has('no-doors');
  config.enableSnowballs = !args.flags.has('no-snowballs');
  config.enableClearSnow = !args.flags.has('no-clear-snow');
  config.enableEconomy = !args.flags.has('no-economy');
  config.enableMiniGames = !args.flags.has('no-minigames');
  config.enableMovement = !args.flags.has('no-movement');
  config.enableChunks = !args.flags.has('no-chunks');
  config.enableReconnect = !args.flags.has('no-reconnect');
  config.enableInteractions = !args.flags.has('no-interactions');
  config.allowShortSoak = args.flags.has('allow-short-soak');

  config.serverLaunchMode = get('server-launch-mode') === 'single-ip-load-profile'
    || process.env.HOGSMEADE_LOAD_SERVER_PROFILE === 'single-ip-load-profile'
    ? 'single-ip-load-profile'
    : 'external';

  for (const entry of args.values.get('server-config') ?? []) {
    const idx = entry.indexOf('=');
    if (idx > 0) {
      config.serverConfigOverrides[entry.slice(0, idx)] = entry.slice(idx + 1);
    }
  }

  if (get('report-dir')) config.reportDir = get('report-dir')!;
  const stamp = new Date().toISOString().replace(/[-:]/g, '').replace(/\..+/, '').replace('T', '-');
  config.runId = get('run-id') ?? `${mode}-${config.districts}x${config.playersPerDistrict}-${stamp}`;

  validateConfig(config);
  return config;
}

async function main(): Promise<void> {
  const args = parseArgs(process.argv.slice(2));
  if (args.flags.has('help')) {
    printHelp();
    return;
  }
  const config = buildConfig(args);
  const runner = new LoadRunner(config);
  const { jsonPath, mdPath, report } = await runner.run();
  console.log(`\nReports written:\n  JSON: ${jsonPath}\n  MD:   ${mdPath}`);
  if (!report.overallPassed && !args.flags.has('no-fail-on-slo')) {
    process.exitCode = 1;
  }
}

main().catch((err) => {
  console.error('[load-tests] Fatal error:', err instanceof Error ? err.stack ?? err.message : String(err));
  process.exitCode = 2;
});
