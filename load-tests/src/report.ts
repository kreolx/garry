import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import type { CommandReport } from './metrics.js';
import type { CapacityCheckReport } from './capacity.js';
import type { PrometheusDelta, PrometheusSnapshot, ServerProcessSummary } from './server-monitor.js';
import type { SoakAnalysis, SoakCheckpoint } from './soak.js';

export interface SloResult {
  id: string;
  label: string;
  target: string;
  actual: string;
  passed: boolean | null;
  details: string;
}

export interface LoadReportData {
  runId: string;
  mode: string;
  startedAtUtc: string;
  finishedAtUtc: string;
  wallDurationSec: number;
  rampSec: number;
  steadyStateSec: number;
  machine: Record<string, unknown>;
  server: {
    url: string;
    launchMode: string;
    configOverrides: Record<string, string>;
    configFiles: Record<string, unknown>;
    welcomeObserved: Record<string, unknown>;
    processSummary: ServerProcessSummary;
    prometheusStart: PrometheusSnapshot | null;
    prometheusEnd: PrometheusSnapshot | null;
    prometheusDelta: PrometheusDelta | null;
    prometheusSteadyDelta: PrometheusDelta | null;
    prometheusScrapeErrors: string[];
    health: {
      simulationStalled: boolean;
      stallEvents: Array<{ atMs: number; tickCount: number; missedTicks: number; detail: string }>;
      threadPoolQueuePeak: number;
    };
  };
  botConfig: Record<string, unknown>;
  connections: {
    attemptedBots: number;
    authLoginsSucceeded: number;
    wsConnectedTotal: number;
    worldJoinedTotal: number;
    worldReattachedTotal: number;
    peakConnected: number;
    peakJoined: number;
    connectedAtEnd: number;
    instancesObserved: number;
    instancePlayerCounts: Record<string, number>;
    instanceDistricts: Record<string, string>;
  };
  commands: CommandReport[];
  steadyCommands: CommandReport[];
  snapshots: {
    full: number;
    delta: number;
    gapEvents: number;
    missedTicksObserved: number;
    outOfOrder: number;
    duplicates: number;
    selfMissing: number;
    inputAckRegressions: number;
  };
  traffic: {
    connectedPlayerSeconds: number;
    steadyStatePlayerSeconds: number;
    wsOutboundPayloadBytes: number;
    wsInboundPayloadBytes: number;
    wsOutboundFrameBytes: number;
    wsInboundFrameBytes: number;
    httpOutboundBytes: number;
    httpInboundBytes: number;
    chunkInboundPayloadBytes: number;
    avgOutboundBytesPerPlayerSec: number;
    avgInboundBytesPerPlayerSec: number;
    steadyStateOutboundBytesPerPlayerSec: number;
    steadyStateInboundBytesPerPlayerSec: number;
    steadyStateInboundBytesPerPlayerSecExcludingChunks: number;
  };
  diagnostics: {
    counters: Record<string, number>;
    protocolErrorsByCode: Record<string, number>;
    fatalErrorsByCode: Record<string, number>;
    commandFailures: Record<string, number>;
    businessRejections: Record<string, number>;
    httpStatusCounts: Record<string, number>;
    inboundMessageCounts: Record<string, number>;
    outboundMessageCounts: Record<string, number>;
    inboundBytesByType: Record<string, number>;
    errorSamples: unknown[];
    errorSignatures: Record<string, number>;
    duplicateRewardKeys: string[];
    ledgerAudit: Record<string, unknown>;
  };
  capacityChecks: CapacityCheckReport | null;
  soak: {
    analysis: SoakAnalysis;
    checkpoints: SoakCheckpoint[];
  };
  slos: SloResult[];
  overallPassed: boolean;
}

const INTERACTIVE_COMMANDS = new Set([
  'ws.hello',
  'ws.join',
  'ws.chunk',
  'ws.enter_door',
  'ws.exit_interior',
  'ws.interaction',
  'ws.buy_drink',
  'ws.throw_snowball',
  'ws.clear_snow_start',
  'ws.purchase',
  'ws.minigame_join',
  'ws.minigame_join_snap_npc',
  'ws.minigame_join_gobstones',
  'ws.minigame_command',
  'ws.minigame_command_chess',
  'ws.minigame_command_snap',
  'ws.minigame_command_gobstones',
  'ws.ping_pong',
]);

export function readServerConfigFiles(): Record<string, unknown> {
  const rootDir = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..');
  const files: Record<string, unknown> = {};
  for (const name of ['appsettings.json', 'appsettings.Development.json']) {
    try {
      files[name] = JSON.parse(readFileSync(path.join(rootDir, 'server', 'Hogsmeade.Server', name), 'utf8'));
    } catch {
      files[name] = { unavailable: true };
    }
  }
  return files;
}

export function buildSlos(data: Omit<LoadReportData, 'slos' | 'overallPassed'>): SloResult[] {
  const cfg = data.botConfig as { targetP95Ms: number; targetP99Ms: number; targetTickP95Ms: number; targetTickP99Ms: number; targetOutboundBytesPerSec: number };
  const slos: SloResult[] = [];

  const usingSteady = data.steadyCommands.length > 0;
  const commandSource = usingSteady ? data.steadyCommands : data.commands;
  const windowLabel = usingSteady ? 'steady-state' : 'all-run';
  const interactive = commandSource.filter((c) => INTERACTIVE_COMMANDS.has(c.command) && c.count > 0);
  const maxP95 = interactive.reduce((m, c) => Math.max(m, c.p95Ms), 0);
  const maxP99 = interactive.reduce((m, c) => Math.max(m, c.p99Ms), 0);
  const worstP95 = interactive.filter((c) => c.p95Ms > cfg.targetP95Ms).map((c) => `${c.command}=${c.p95Ms.toFixed(2)}ms`);
  const worstP99 = interactive.filter((c) => c.p99Ms > cfg.targetP99Ms).map((c) => `${c.command}=${c.p99Ms.toFixed(2)}ms`);

  slos.push({
    id: 'interactive_command_p95',
    label: 'Interactive WS command latency p95',
    target: `< ${cfg.targetP95Ms} ms (excludes tick-aligned input_ack and 1.35s snow-clear hold)`,
    actual: interactive.length > 0 ? `${maxP95.toFixed(2)} ms (worst command)` : 'no samples',
    passed: interactive.length > 0 ? maxP95 < cfg.targetP95Ms : null,
    details: worstP95.length > 0 ? `Above target (${windowLabel}): ${worstP95.join(', ')}` : `${interactive.length} interactive command types measured (${windowLabel})`,
  });

  slos.push({
    id: 'interactive_command_p99',
    label: 'Interactive WS command latency p99',
    target: `< ${cfg.targetP99Ms} ms`,
    actual: interactive.length > 0 ? `${maxP99.toFixed(2)} ms (worst command)` : 'no samples',
    passed: interactive.length > 0 ? maxP99 < cfg.targetP99Ms : null,
    details: worstP99.length > 0 ? `Above target: ${worstP99.join(', ')}` : 'All interactive command p99 within target',
  });

  const tick = data.server.prometheusSteadyDelta?.tickDuration ?? data.server.prometheusDelta?.tickDuration ?? null;
  const tickWindow = data.server.prometheusSteadyDelta?.tickDuration ? 'steady-state' : 'all-run';
  slos.push({
    id: 'server_tick_p95',
    label: 'Server simulation tick duration p95',
    target: `< ${cfg.targetTickP95Ms} ms`,
    actual: tick && tick.count > 0 ? `${tick.p95.toFixed(2)} ms (${tick.count} ticks, ${tickWindow})` : 'not scraped',
    passed: tick && tick.count > 0 ? tick.p95 < cfg.targetTickP95Ms : null,
    details: tick ? `mean=${tick.mean.toFixed(2)}ms, missed_ticks_delta(${tickWindow})=${(tickWindow === 'steady-state' ? data.server.prometheusSteadyDelta : data.server.prometheusDelta)?.missedTicksDelta ?? 0}` : 'Prometheus /metrics unavailable',
  });

  slos.push({
    id: 'server_tick_p99',
    label: 'Server simulation tick duration p99',
    target: `< ${cfg.targetTickP99Ms} ms`,
    actual: tick && tick.count > 0 ? `${tick.p99.toFixed(2)} ms` : 'not scraped',
    passed: tick && tick.count > 0 ? tick.p99 < cfg.targetTickP99Ms : null,
    details: tick ? `max bucket cumulative=${tick.buckets[tick.buckets.length - 1]?.cumulative ?? 0}` : 'Prometheus /metrics unavailable',
  });

  const outBps = data.traffic.avgOutboundBytesPerPlayerSec;
  slos.push({
    id: 'outbound_per_player',
    label: 'Avg outbound WS traffic per connected player',
    target: `<= ${cfg.targetOutboundBytesPerSec} B/s (25 KiB/s; 25000 B/s = ${(25000 / 1024).toFixed(2)} KiB/s)`,
    actual: `${outBps.toFixed(1)} B/s (${(outBps / 1024).toFixed(2)} KiB/s)`,
    passed: data.traffic.connectedPlayerSeconds > 0 ? outBps <= cfg.targetOutboundBytesPerSec && outBps <= 25_000 : null,
    details: `Steady-state outbound=${data.traffic.steadyStateOutboundBytesPerPlayerSec.toFixed(1)} B/s; inbound=${data.traffic.avgInboundBytesPerPlayerSec.toFixed(1)} B/s`,
  });

  const c = data.diagnostics.counters;
  const protocolFatal = c.protocol_fatal_errors ?? 0;
  const decodeErrors = c.decode_errors ?? 0;
  const http5xx = c.http_5xx ?? 0;
  const unexpectedDisc = c.unexpected_disconnects ?? 0;
  const errorsOk = protocolFatal === 0 && decodeErrors === 0 && http5xx === 0;
  slos.push({
    id: 'no_fatal_protocol_or_5xx',
    label: 'No fatal protocol errors, decode errors or HTTP 5xx',
    target: '0 fatal protocol / decode / HTTP 5xx',
    actual: `fatal=${protocolFatal}, decode=${decodeErrors}, http5xx=${http5xx}, unexpectedDisconnects=${unexpectedDisc}`,
    passed: errorsOk,
    details: `Total protocol Error envelopes=${c.protocol_errors_total ?? 0}, HTTP 429=${c.http_429 ?? 0}, timeouts=${c.timeouts_total ?? 0}`,
  });

  const mismatches = c.balance_mismatches ?? 0;
  const dupPay = c.duplicate_payment_credits ?? 0;
  const dupRewards = data.diagnostics.duplicateRewardKeys.length;
  const ledgerMismatch = Number((data.diagnostics.ledgerAudit as { mismatchedBots?: number }).mismatchedBots ?? 0);
  slos.push({
    id: 'economy_integrity',
    label: 'No balance mismatches, duplicate credits/rewards or ledger drift',
    target: '0 mismatches / duplicates',
    actual: `balanceMismatch=${mismatches}, dupPayments=${dupPay}, dupRewards=${dupRewards}, ledgerMismatchBots=${ledgerMismatch}`,
    passed: mismatches === 0 && dupPay === 0 && dupRewards === 0 && ledgerMismatch === 0,
    details: `HTTP ledger audits passed=${(data.diagnostics.ledgerAudit as { auditedBots?: number }).auditedBots ?? 0}`,
  });

  slos.push({
    id: 'server_simulation_live',
    label: 'Server simulation loop live (no tick stall)',
    target: 'Ticks advancing on every scrape',
    actual: data.server.health.simulationStalled ? `STALLED: ${data.server.health.stallEvents[0]?.detail ?? 'frozen'}` : 'Advancing',
    passed: !data.server.health.simulationStalled,
    details: `ThreadPool queue peak=${data.server.health.threadPoolQueuePeak}`,
  });

  if (data.capacityChecks?.enabled) {
    slos.push({
      id: 'capacity_checks',
      label: `${data.capacityChecks.playerLimit + 1}th player / friend join full & available`,
      target: 'All capacity checks pass',
      actual: `${data.capacityChecks.checks.filter((c) => c.passed).length}/${data.capacityChecks.checks.length} passed`,
      passed: data.capacityChecks.passed,
      details: data.capacityChecks.checks.filter((c) => !c.passed).map((c) => `${c.name}: observed ${c.observed}`).join('; ') || 'Full instance rejected, overflow created new instance, friend available/not-found verified',
    });
  }

  if (data.soak.analysis.enabled && data.soak.analysis.totalCheckpoints >= 5) {
    const unbounded = data.soak.analysis.trends.filter((t) => t.classification === 'unbounded_growth_suspected');
    slos.push({
      id: 'soak_memory_queues',
      label: 'Soak memory & queue trend stability',
      target: 'No unbounded linear memory/queue growth',
      actual: unbounded.length > 0 ? `Suspected: ${unbounded.map((t) => t.metric).join(', ')}` : 'Bounded / stable',
      passed: unbounded.length === 0,
      details: data.soak.analysis.summary,
    });
  }

  return slos;
}

function fmt(n: number, digits = 2): string {
  if (!Number.isFinite(n)) return 'n/a';
  return n.toLocaleString('en-US', { minimumFractionDigits: digits, maximumFractionDigits: digits });
}

function fmtInt(n: number): string {
  return Math.round(n).toLocaleString('en-US');
}

function fmtBytes(bytes: number): string {
  if (bytes >= 1024 ** 3) return `${fmt(bytes / 1024 ** 3)} GiB`;
  if (bytes >= 1024 ** 2) return `${fmt(bytes / 1024 ** 2)} MiB`;
  if (bytes >= 1024) return `${fmt(bytes / 1024)} KiB`;
  return `${fmtInt(bytes)} B`;
}

export function renderMarkdown(data: LoadReportData): string {
  const lines: string[] = [];
  const c = data.diagnostics.counters;
  const prom = data.server.prometheusDelta;
  const proc = data.server.processSummary;

  lines.push(`# Winter Hogsmeade Load Test Report — ${data.runId}`);
  lines.push('');
  lines.push(`- **Mode:** \`${data.mode}\` | **Overall SLO:** ${data.overallPassed ? '**PASS**' : '**FAIL / SEE DETAILS**'}`);
  lines.push(`- **UTC window:** ${data.startedAtUtc} → ${data.finishedAtUtc}`);
  lines.push(`- **Wall duration:** ${fmt(data.wallDurationSec)} s (ramp ${fmt(data.rampSec)} s, steady-state ${fmt(data.steadyStateSec)} s)`);
  lines.push(`- **Server:** \`${data.server.url}\` (${data.server.launchMode})`);
  lines.push('');

  lines.push('## 1. Target SLO Evaluation (measured)');
  lines.push('');
  lines.push('| Check | Target | Actual | Result | Details |');
  lines.push('|---|---|---|---|---|');
  for (const slo of data.slos) {
    const status = slo.passed === null ? 'N/A' : slo.passed ? 'PASS' : 'FAIL';
    lines.push(`| ${slo.label} | ${slo.target} | ${slo.actual} | **${status}** | ${slo.details.replace(/\|/g, '/')} |`);
  }
  lines.push('');

  lines.push('## 2. Environment & Server Configuration');
  lines.push('');
  const m = data.machine as Record<string, string | number>;
  lines.push(`- **Host OS:** ${m.osType} ${m.osRelease} (${m.osPlatform}/${m.osArch}), hostname \`${m.hostname}\``);
  lines.push(`- **CPU:** ${m.cpuModel}, ${m.cpuCoresLogical} logical cores @ ${m.cpuSpeedMHz} MHz`);
  lines.push(`- **Host RAM:** ${fmtBytes(Number(m.totalMemoryBytes))} total; Node.js ${m.nodeVersion} (generator PID ${m.pid})`);
  lines.push(`- **Server process(es):** source=\`${proc.source}\`, max count=${proc.processCountMax}, PIDs=[${proc.pidsObserved.join(', ')}], threads(last)=${proc.threadsLast}, handles(last)=${proc.handlesLast}`);
  if (Object.keys(data.server.configOverrides).length > 0) {
    lines.push(`- **Server env overrides applied for single-host load:** \`${JSON.stringify(data.server.configOverrides)}\``);
  } else {
    lines.push('- **Server env overrides:** none (external server as-is)');
  }
  const dev = data.server.configFiles['appsettings.Development.json'] as Record<string, unknown> | undefined;
  const base = data.server.configFiles['appsettings.json'] as Record<string, unknown> | undefined;
  lines.push(`- **Server appsettings:** World=${JSON.stringify(base?.World ?? {})}, DevAuth=${JSON.stringify(dev?.DevAuth ?? base?.DevAuth ?? {})}, DevEconomy=${JSON.stringify(dev?.DevEconomy ?? {})}, MockPayments=${JSON.stringify(dev?.MockPayments ?? base?.MockPayments ?? {})}`);
  lines.push(`- **Welcome observed:** ${JSON.stringify(data.server.welcomeObserved)}`);
  lines.push('');

  lines.push('## 3. Bot Scenario & Connectivity');
  lines.push('');
  const bc = data.botConfig as Record<string, unknown>;
  lines.push(`- **Topology:** ${bc.districts} districts × ${bc.playersPerDistrict} players = **${data.connections.attemptedBots} bots**; input rate **${bc.inputHz} Hz** (server cap 30 Hz)`);
  lines.push(`- **Auth:** HttpOnly \`hogsmeade_session\` cookie via \`POST /api/auth/dev-login\` (no browser, no tokens in URL)`);
  lines.push(`- **Logins OK:** ${data.connections.authLoginsSucceeded} | **WS connects:** ${data.connections.wsConnectedTotal} | **World joins:** ${data.connections.worldJoinedTotal} | **Reattaches:** ${data.connections.worldReattachedTotal}`);
  lines.push(`- **Peak connected / joined:** ${data.connections.peakConnected} / ${data.connections.peakJoined} | **Connected at end:** ${data.connections.connectedAtEnd}`);
  lines.push(`- **Distinct instances observed:** ${data.connections.instancesObserved}`);
  lines.push(`- **Behaviors:** ${JSON.stringify(bc.behaviors)}`);
  lines.push('');

  lines.push('## 4. Per-Command Latency — Steady-State (client send → server response)');
  lines.push('');
  if (data.steadyCommands.length > 0) {
    lines.push('| Command | Samples | p50 (ms) | p95 (ms) | p99 (ms) | Max (ms) | Mean (ms) |');
    lines.push('|---|---:|---:|---:|---:|---:|---:|');
    for (const cmd of data.steadyCommands) {
      lines.push(`| \`${cmd.command}\` | ${fmtInt(cmd.count)} | ${fmt(cmd.p50Ms)} | ${fmt(cmd.p95Ms)} | ${fmt(cmd.p99Ms)} | ${fmt(cmd.maxMs)} | ${fmt(cmd.meanMs)} |`);
    }
  } else {
    lines.push('No steady-state samples recorded.');
  }
  lines.push('');
  lines.push('### All-Run Latency (including ramp-up & cold start, with errors/timeouts)');
  lines.push('');
  lines.push('| Command | Samples | p50 (ms) | p95 (ms) | p99 (ms) | Max (ms) | Mean (ms) | Errors | Timeouts |');
  lines.push('|---|---:|---:|---:|---:|---:|---:|---:|---:|');
  for (const cmd of data.commands) {
    lines.push(`| \`${cmd.command}\` | ${fmtInt(cmd.count)} | ${fmt(cmd.p50Ms)} | ${fmt(cmd.p95Ms)} | ${fmt(cmd.p99Ms)} | ${fmt(cmd.maxMs)} | ${fmt(cmd.meanMs)} | ${cmd.errors} | ${cmd.timeouts} |`);
  }
  lines.push('');
  lines.push('> Note: `ws.input_ack` measures `InputCommand` → `Snapshot.lastProcessedInputSeq` and includes the 20 Hz simulation tick (up to 50 ms) + 10 Hz snapshot cadence (up to 100 ms). `ws.clear_snow_complete` includes the intentional 0.5 s hold-to-clear duration.');
  lines.push('');

  lines.push('## 5. Server Tick & Prometheus Metrics');
  lines.push('');
  if (prom) {
    lines.push(`- **Prometheus window:** ${fmt(prom.windowSec)} s (scraped at start and end of run)`);
    lines.push(`- **Active players (server gauge):** start=${prom.activePlayersStart}, end=${prom.activePlayersEnd}, peak=${prom.activePlayersPeak}`);
    lines.push(`- **Players joined / left (server counters):** +${prom.playersJoinedDelta} / -${prom.playersLeftDelta}`);
    lines.push(`- **Simulation missed ticks (server counter):** **${prom.missedTicksDelta}**`);
    if (prom.tickDuration) {
      lines.push(`- **Tick duration (server histogram):** count=${fmtInt(prom.tickDuration.count)}, mean=${fmt(prom.tickDuration.mean)} ms, p50=${fmt(prom.tickDuration.p50)} ms, p95=${fmt(prom.tickDuration.p95)} ms, p99=${fmt(prom.tickDuration.p99)} ms`);
    }
    lines.push(`- **Server messages received / sent:** ${fmtInt(prom.messagesReceivedDelta)} / ${fmtInt(prom.messagesSentDelta)}`);
    lines.push(`- **Server snowballs thrown / hits:** ${prom.snowballsThrownDelta} / ${prom.snowballHitsDelta}`);
    lines.push(`- **Server purchases by outcome:** ${JSON.stringify(prom.purchasesByOutcome)}`);
    lines.push(`- **Server minigame entries by outcome:** ${JSON.stringify(prom.miniGameEntriesByOutcome)}`);
    lines.push(`- **Server errors by code:** ${JSON.stringify(prom.errorsByCode)}`);
    lines.push(`- **.NET ThreadPool:** queue(peak)=${data.server.health.threadPoolQueuePeak}, threads(end)=${prom.threadPoolThreadCountEnd ?? 'n/a'}, GC pause total Δ=${fmt(prom.gcPauseSecondsDelta ?? 0, 3)} s, lock contentions Δ=${prom.lockContentionsDelta ?? 0}`);
    lines.push(`- **Simulation watchdog:** ${data.server.health.simulationStalled ? `**STALLED** — ${data.server.health.stallEvents.map((e) => e.detail).join('; ')}` : 'healthy (ticks advancing)'}`);
    const sp = data.server.prometheusSteadyDelta;
    if (sp?.tickDuration) {
      lines.push(`- **Steady-state server window (${fmt(sp.windowSec)} s):** ticks=${fmtInt(sp.tickDuration.count)}, tick mean=${fmt(sp.tickDuration.mean)} ms, p50=${fmt(sp.tickDuration.p50)} ms, p95=${fmt(sp.tickDuration.p95)} ms, p99=${fmt(sp.tickDuration.p99)} ms, missed_ticks=${sp.missedTicksDelta}`);
    }
  } else {
    lines.push('- Prometheus `/metrics` was not available for both start and end scrapes.');
  }
  if (data.server.prometheusScrapeErrors.length > 0) {
    lines.push(`- Scrape errors: ${data.server.prometheusScrapeErrors.slice(0, 5).join('; ')}`);
  }
  lines.push('');

  lines.push('## 6. Server & Generator Resources');
  lines.push('');
  lines.push('| Metric | First | Mean | p95 | Peak | Last |');
  lines.push('|---|---:|---:|---:|---:|---:|');
  if (proc.workingSetMiB) {
    lines.push(`| Server Working Set (MiB) | ${fmt(proc.workingSetMiB.first)} | ${fmt(proc.workingSetMiB.mean)} | ${fmt(proc.workingSetMiB.p95)} | ${fmt(proc.workingSetMiB.peak)} | ${fmt(proc.workingSetMiB.last)} |`);
    lines.push(`| Server Private Memory (MiB) | ${fmt(proc.privateMemoryMiB.first)} | ${fmt(proc.privateMemoryMiB.mean)} | ${fmt(proc.privateMemoryMiB.p95)} | ${fmt(proc.privateMemoryMiB.peak)} | ${fmt(proc.privateMemoryMiB.last)} |`);
    lines.push(`| Server CPU (% of whole machine) | — | ${fmt(proc.cpuPercentMachine.mean)} | ${fmt(proc.cpuPercentMachine.p95)} | ${fmt(proc.cpuPercentMachine.max)} | — |`);
  }
  const botCpu = data.machine.botCpu as Record<string, number> | undefined;
  const botMem = data.machine.botMemory as Record<string, Record<string, number>> | undefined;
  if (botMem?.rssMiB) {
    lines.push(`| Bot Generator RSS (MiB) | ${fmt(botMem.rssMiB.first)} | ${fmt(botMem.rssMiB.mean)} | ${fmt(botMem.rssMiB.p95)} | ${fmt(botMem.rssMiB.max)} | ${fmt(botMem.rssMiB.last)} |`);
    lines.push(`| Bot Generator Heap Used (MiB) | ${fmt(botMem.heapUsedMiB.first)} | ${fmt(botMem.heapUsedMiB.mean)} | ${fmt(botMem.heapUsedMiB.p95)} | ${fmt(botMem.heapUsedMiB.max)} | ${fmt(botMem.heapUsedMiB.last)} |`);
  }
  lines.push('');
  if (botCpu) {
    lines.push(`- **Bot generator CPU:** ${fmt(botCpu.percentMachineMean)}% of machine (avg), event-loop lag p95=${fmt(c.eventLoopLagP95Ms ?? 0)} ms`);
  }
  lines.push('');

  lines.push('## 7. Traffic & Snapshots / AOI');
  lines.push('');
  const t = data.traffic;
  lines.push(`- **Connected player-seconds:** ${fmt(t.connectedPlayerSeconds, 1)} (steady-state: ${fmt(t.steadyStatePlayerSeconds, 1)})`);
  lines.push(`- **WS outbound payload:** ${fmtBytes(t.wsOutboundPayloadBytes)} (${fmt(t.avgOutboundBytesPerPlayerSec)} B/player-s; steady-state ${fmt(t.steadyStateOutboundBytesPerPlayerSec)} B/player-s)`);
  lines.push(`- **WS inbound payload:** ${fmtBytes(t.wsInboundPayloadBytes)} (${fmt(t.avgInboundBytesPerPlayerSec)} B/player-s; steady-state ${fmt(t.steadyStateInboundBytesPerPlayerSec)} B/player-s, excl. chunks ${fmt(t.steadyStateInboundBytesPerPlayerSecExcludingChunks)} B/player-s)`);
  lines.push(`- **Chunk descriptors inbound:** ${fmtBytes(t.chunkInboundPayloadBytes)} | **HTTP total (req+resp):** ${fmtBytes(t.httpOutboundBytes + t.httpInboundBytes)}`);
  lines.push(`- **Snapshots:** full=${fmtInt(data.snapshots.full)}, delta=${fmtInt(data.snapshots.delta)}`);
  lines.push(`- **Client-observed snapshot gaps:** events=${data.snapshots.gapEvents}, missed snapshot ticks=${data.snapshots.missedTicksObserved}, out-of-order=${data.snapshots.outOfOrder}, duplicates=${data.snapshots.duplicates}, self-missing=${data.snapshots.selfMissing}, input-ack-regressions=${data.snapshots.inputAckRegressions}`);
  lines.push('');

  lines.push('## 8. Errors, Rejections & Economy Integrity');
  lines.push('');
  lines.push(`- **Protocol \`Error\` envelopes by code:** ${JSON.stringify(data.diagnostics.protocolErrorsByCode)}`);
  lines.push(`- **Command failures (non-success \`ActionResult\`/\`PurchaseResult\`/\`Error\`):** ${JSON.stringify(data.diagnostics.commandFailures)}`);
  lines.push(`- **Expected business rejections:** ${JSON.stringify(data.diagnostics.businessRejections)}`);
  lines.push(`- **HTTP status counts:** ${JSON.stringify(data.diagnostics.httpStatusCounts)}`);
  lines.push(`- **Balance mismatches:** ${c.balance_mismatches ?? 0} | **Stale wallet versions:** ${c.stale_wallet_versions ?? 0} | **Duplicate payment credits:** ${c.duplicate_payment_credits ?? 0} | **Duplicate reward keys:** ${data.diagnostics.duplicateRewardKeys.length}`);
  lines.push(`- **Mini-games started:** ${Object.entries(c).filter(([k]) => k.startsWith('minigame_started:')).map(([k, v]) => `${k.split(':')[1]}=${v}`).join(', ') || 'none'}`);
  lines.push(`- **Mini-games ended:** ${Object.entries(c).filter(([k]) => k.startsWith('minigame_ended:')).map(([k, v]) => `${k.split(':')[1]}=${v}`).join(', ') || 'none'} | **Chess solved:** ${c.chess_puzzles_solved ?? 0}`);
  lines.push(`- **HTTP ledger audit:** ${JSON.stringify(data.diagnostics.ledgerAudit)}`);
  if (data.diagnostics.errorSamples.length > 0) {
    lines.push('');
    lines.push('### Sampled Error Diagnostics (up to 20)');
    lines.push('');
    for (const sample of data.diagnostics.errorSamples.slice(0, 20) as Array<Record<string, unknown>>) {
      lines.push(`- \`[${sample.source}]\` bot=${sample.botIndex} code=\`${sample.code}\` req=${sample.requestId ?? '-'}: ${String(sample.message).slice(0, 220)}`);
    }
  }
  lines.push('');

  if (data.capacityChecks?.enabled) {
    lines.push('## 9. Instance Capacity & Friend-Join Checks');
    lines.push('');
    lines.push(`District \`${data.capacityChecks.districtId}\`, player limit ${data.capacityChecks.playerLimit}: **${data.capacityChecks.passed ? 'PASS' : 'FAIL'}**`);
    lines.push('');
    lines.push('| Check | Expected | Observed | Result |');
    lines.push('|---|---|---|---|');
    for (const check of data.capacityChecks.checks) {
      lines.push(`| ${check.name} | ${check.expected ?? '-'} | ${check.observed ?? '-'} | ${check.passed ? 'PASS' : 'FAIL'} |`);
    }
    if (Object.keys(data.capacityChecks.upgradeRejections).length > 0) {
      lines.push(`\nWS upgrade HTTP rejections during capacity checks: ${JSON.stringify(data.capacityChecks.upgradeRejections)}`);
    }
    lines.push('');
  }

  if (data.soak.analysis.enabled && data.soak.checkpoints.length > 0) {
    lines.push('## 10. Soak Checkpoints & Trend Analysis');
    lines.push('');
    lines.push(`**Summary:** ${data.soak.analysis.summary}`);
    lines.push('');
    lines.push('| Metric | First | Last | Min | Max | Slope / hour | R² | Classification |');
    lines.push('|---|---:|---:|---:|---:|---:|---:|---|');
    for (const tr of data.soak.analysis.trends) {
      lines.push(`| \`${tr.metric}\` | ${fmt(tr.firstValue)} | ${fmt(tr.lastValue)} | ${fmt(tr.minValue)} | ${fmt(tr.maxValue)} | ${fmt(tr.slopePerHour)} ${tr.unit}/h | ${fmt(tr.r2)} | ${tr.classification} |`);
    }
    lines.push('');
    lines.push('### Per-Minute Checkpoints');
    lines.push('');
    lines.push('| Min | Connected | Srv WS MiB | Srv Priv MiB | Srv CPU % | Bot Heap MiB | Pending Req | Missed Ticks Δ | Tick p95 ms | Errors | Out B/s |');
    lines.push('|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|');
    for (const cp of data.soak.checkpoints) {
      lines.push(`| ${cp.minute} | ${cp.connectedPlayers} | ${fmt(cp.serverWorkingSetMiB, 1)} | ${fmt(cp.serverPrivateMiB, 1)} | ${fmt(cp.serverCpuPercentMachine, 1)} | ${fmt(cp.botHeapUsedMiB, 1)} | ${cp.botPendingRequests} | ${cp.missedTicksServerDelta} | ${fmt(cp.tickDurationServerP95Ms)} | ${cp.errorsTotal} | ${fmt(cp.outboundBytesPerPlayerSec, 0)} |`);
    }
    lines.push('');
  }

  lines.push('---');
  lines.push(`Generated by \`@hogsmeade/load-tests\` from real protocol measurements. No synthetic or estimated values.`);
  lines.push('');
  return lines.join('\n');
}

export function writeReports(reportDir: string, data: Omit<LoadReportData, 'slos' | 'overallPassed'>): { jsonPath: string; mdPath: string; report: LoadReportData } {
  mkdirSync(reportDir, { recursive: true });
  const slos = buildSlos(data);
  const overallPassed = slos.every((s) => s.passed !== false);
  const report: LoadReportData = { ...data, slos, overallPassed };
  const jsonPath = path.join(reportDir, `${data.runId}.json`);
  const mdPath = path.join(reportDir, `${data.runId}.md`);
  writeFileSync(jsonPath, `${JSON.stringify(report, jsonReplacer, 2)}\n`, 'utf8');
  writeFileSync(mdPath, renderMarkdown(report), 'utf8');
  writeFileSync(path.join(reportDir, 'latest.json'), `${JSON.stringify(report, jsonReplacer, 2)}\n`, 'utf8');
  writeFileSync(path.join(reportDir, 'latest.md'), renderMarkdown(report), 'utf8');
  return { jsonPath, mdPath, report };
}

function jsonReplacer(_key: string, value: unknown): unknown {
  return typeof value === 'bigint' ? value.toString() : value;
}
