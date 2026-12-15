import { appendFileSync, mkdirSync, writeFileSync } from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { performance } from 'node:perf_hooks';
import { HeadlessBot } from './bot.js';
import type { LoadConfig } from './config.js';
import { describeMachine, totalBots, validateConfig } from './config.js';
import { runCapacityChecks, type CapacityCheckReport } from './capacity.js';
import { HttpClient } from './http-client.js';
import { MetricsRegistry } from './metrics.js';
import { MiniGamePairingCoordinator } from './minigames.js';
import { readServerConfigFiles, writeReports, type LoadReportData } from './report.js';
import {
  diffPrometheus,
  parsePrometheusText,
  ServerProcessSampler,
  type PrometheusSnapshot,
} from './server-monitor.js';
import { analyzeSoak, type SoakCheckpoint } from './soak.js';
import { TopologyCache } from './world-cache.js';

interface WalletDto {
  playerId: string;
  galleons: number;
  tickets: number;
  version: number;
}

interface LedgerEntryDto {
  id: string;
  galleonsDelta: number;
  ticketsDelta: number;
  reason: string;
  itemId?: string | null;
  createdAtUtc: string;
}

function toWsUrl(serverUrl: string): string {
  const u = new URL(serverUrl);
  u.protocol = u.protocol === 'https:' ? 'wss:' : 'ws:';
  u.pathname = '/ws';
  u.search = '';
  return u.toString();
}

async function mapWithConcurrency<T, R>(items: T[], limit: number, fn: (item: T) => Promise<R>): Promise<R[]> {
  const results: R[] = new Array(items.length);
  let next = 0;
  const workers = Array.from({ length: Math.min(limit, items.length) }, async () => {
    while (next < items.length) {
      const idx = next++;
      results[idx] = await fn(items[idx]);
    }
  });
  await Promise.all(workers);
  return results;
}

export class LoadRunner {
  private readonly metrics = new MetricsRegistry();
  private readonly topology = new TopologyCache();
  private readonly pairing = new MiniGamePairingCoordinator();
  private readonly bots: HeadlessBot[] = [];
  private readonly http: HttpClient;
  private readonly sampler: ServerProcessSampler;
  private readonly wsBaseUrl: string;
  private readonly checkpoints: SoakCheckpoint[] = [];
  private readonly connectedBots = new Set<number>();
  private readonly joinedBots = new Set<number>();
  private readonly instances = new Map<string, Set<number>>();
  private readonly instanceDistricts = new Map<string, string>();
  private readonly rewardKeys = new Map<string, string>();
  private readonly duplicateRewardKeys = new Set<string>();
  private readonly botMemSamples: Array<{ rss: number; heap: number; external: number }> = [];
  private readonly botCpuSamples: number[] = [];
  private readonly scrapeErrors: string[] = [];
  private readonly instanceCounts = new Map<string, number>();

  private prometheusStart: PrometheusSnapshot | null = null;
  private prometheusEnd: PrometheusSnapshot | null = null;
  private prometheusSteadyStart: PrometheusSnapshot | null = null;
  private prometheusSteadyEnd: PrometheusSnapshot | null = null;
  private steadyPromCaptured = false;
  private prometheusPrev: PrometheusSnapshot | null = null;
  private activePlayersServerPeak = 0;
  private lastTickP95Ms = 0;
  private threadPoolQueuePeak = 0;
  private zeroTickScrapes = 0;
  private simulationStalled = false;
  private readonly stallEvents: Array<{ atMs: number; tickCount: number; missedTicks: number; detail: string }> = [];
  private lastPrometheusScrapeAt = 0;
  private lastProcessSampleAt = 0;
  private lastCheckpointAt = 0;
  private lastBotCpu = process.cpuUsage();
  private lastBotCpuAt = performance.now();
  private runStartHr = 0n;
  private connectedPlayerSeconds = 0;
  private steadyPlayerSeconds = 0;
  private lastIntegralAt = 0;
  private checkpointPath = '';
  private interrupted = false;

  constructor(private readonly config: LoadConfig) {
    validateConfig(config);
    this.http = new HttpClient(config.serverUrl, Math.min(1024, Math.max(64, totalBots(config))));
    this.wsBaseUrl = toWsUrl(config.serverUrl);
    this.sampler = new ServerProcessSampler({
      metricsUrl: config.metricsUrl,
      processMatch: config.serverProcessMatch,
      explicitPid: config.serverPid,
      serverPort: Number(new URL(config.serverUrl).port) || (config.serverUrl.startsWith('https:') ? 443 : 80),
      dockerContainer: config.dockerContainer,
      logicalCores: os.cpus().length,
    });
  }

  async run(): Promise<{ jsonPath: string; mdPath: string; report: LoadReportData }> {
    const config = this.config;
    mkdirSync(config.reportDir, { recursive: true });
    this.checkpointPath = path.join(config.reportDir, `${config.runId}.checkpoints.jsonl`);
    writeFileSync(this.checkpointPath, '', 'utf8');

    const onSignal = (): void => {
      if (this.interrupted) return;
      this.interrupted = true;
      console.log('\n[load-tests] Shutdown signal received, stopping bots gracefully...');
    };
    process.once('SIGINT', onSignal);
    process.once('SIGTERM', onSignal);

    this.sampler.start();
    this.runStartHr = process.hrtime.bigint();
    const startedAtUtc = new Date().toISOString();
    const startMs = performance.now();
    this.lastIntegralAt = startMs;
    this.lastPrometheusScrapeAt = startMs - config.metricsIntervalSec * 1000;
    this.lastProcessSampleAt = startMs;
    this.lastCheckpointAt = startMs;

    let capacityReport: CapacityCheckReport | null = null;

    try {
      this.prometheusStart = await this.scrapePrometheus();
      this.prometheusPrev = this.prometheusStart;

      const count = totalBots(config);
      for (let i = 0; i < count; i += 1) {
        this.bots.push(new HeadlessBot(
          i,
          config,
          this.http,
          this.topology,
          this.metrics,
          this.pairing,
          {
            onConnectedChange: (bot, connected) => this.onBotConnected(bot, connected),
            onInstanceObserved: (bot, instanceId, districtId) => this.onInstanceObserved(bot.index, instanceId, districtId),
            onRewardKeyObserved: (bot, key, matchId) => this.onRewardKey(bot, key, matchId),
          },
          this.wsBaseUrl,
        ));
      }

      if (count > 0) {
        console.log(`[load-tests] Starting ${count} bots across ${config.districts} districts (ramp ${config.rampSec}s, duration ${config.durationSec}s)...`);
        await this.rampAndHold(startMs);
      }

      console.log('[load-tests] Main window finished; waiting 1.5s for in-flight economy operations to settle...');
      await new Promise((r) => setTimeout(r, 1500));
      this.prometheusSteadyEnd = await this.scrapePrometheus();
      console.log('[load-tests] Auditing HTTP wallet/ledger consistency...');
      const audit = await this.auditEconomyLedger();

      console.log('[load-tests] Closing bot connections...');
      await Promise.all(this.bots.map((b) => b.dispose()));
      this.http.close();

      if (config.runCapacityChecks && !this.interrupted) {
        if (config.capacityCooldownSec > 0) {
          await new Promise((r) => setTimeout(r, config.capacityCooldownSec * 1000));
        }
        console.log('[load-tests] Running instance capacity & friend-join checks (50 limit, 51st full, overflow, not-found)...');
        const capHttp = new HttpClient(config.serverUrl, 32);
        try {
          capacityReport = await runCapacityChecks(capHttp, this.wsBaseUrl, config.capacityPlayerLimit, undefined, config.runId);
        } finally {
          capHttp.close();
        }
        console.log(`[load-tests] Capacity checks finished: ${capacityReport.passed ? 'PASS' : 'FAIL'}`);
      }

      await new Promise((r) => setTimeout(r, 400));
      this.prometheusEnd = await this.scrapePrometheus();

      const finishedAtUtc = new Date().toISOString();
      const wallSec = Number(process.hrtime.bigint() - this.runStartHr) / 1e9;
      const machine = describeMachine();
      machine.botMemory = summarizeBotMemory(this.botMemSamples);
      machine.botCpu = {
        percentMachineMean: this.botCpuSamples.length > 0
          ? this.botCpuSamples.reduce((a, b) => a + b, 0) / this.botCpuSamples.length
          : 0,
        percentMachinePeak: Math.max(0, ...this.botCpuSamples),
      };

      const promDelta = this.prometheusStart && this.prometheusEnd
        ? diffPrometheus(this.prometheusStart, this.prometheusEnd, this.activePlayersServerPeak)
        : null;
      const promSteadyDelta = this.prometheusSteadyStart && this.prometheusSteadyEnd
        ? diffPrometheus(this.prometheusSteadyStart, this.prometheusSteadyEnd, this.activePlayersServerPeak)
        : null;

      const steadySec = Math.max(0, wallSec - config.rampSec);
      const outBps = this.connectedPlayerSeconds > 0 ? this.metrics.wsOutPayloadBytes / this.connectedPlayerSeconds : 0;
      const inBps = this.connectedPlayerSeconds > 0 ? this.metrics.wsInPayloadBytes / this.connectedPlayerSeconds : 0;
      const steadyOut = this.steadyPlayerSeconds > 0 ? this.metrics.steadyWsOutPayloadBytes / this.steadyPlayerSeconds : 0;
      const steadyIn = this.steadyPlayerSeconds > 0 ? this.metrics.steadyWsInPayloadBytes / this.steadyPlayerSeconds : 0;
      const steadyInNoChunks = this.steadyPlayerSeconds > 0
        ? Math.max(0, this.metrics.steadyWsInPayloadBytes - this.metrics.steadyChunkInPayloadBytes) / this.steadyPlayerSeconds
        : 0;

      const instancePlayerCounts: Record<string, number> = {};
      for (const [id, set] of this.instances) {
        instancePlayerCounts[id] = set.size;
      }

      const pendingReqs = this.bots.reduce((acc, b) => acc + (b as unknown as { pendingRequests: Map<string, unknown> }).pendingRequests.size, 0);
      const pendingInputs = this.bots.reduce((acc, b) => acc + (b as unknown as { pendingInputs: unknown[] }).pendingInputs.length, 0);
      this.metrics.counters.set('final_pending_requests', pendingReqs);
      this.metrics.counters.set('final_pending_inputs', pendingInputs);
      this.metrics.counters.set('eventLoopLagP95Ms', this.metrics.eventLoopLag.snapshot().p95Ms);

      const soakAnalysis = analyzeSoak(this.checkpoints);

      const data: Omit<LoadReportData, 'slos' | 'overallPassed'> = {
        runId: config.runId,
        mode: config.mode,
        startedAtUtc,
        finishedAtUtc,
        wallDurationSec: wallSec,
        rampSec: Math.min(config.rampSec, wallSec),
        steadyStateSec: steadySec,
        machine,
        server: {
          url: config.serverUrl,
          launchMode: config.serverLaunchMode,
          configOverrides: config.serverConfigOverrides,
          configFiles: readServerConfigFiles(),
          welcomeObserved: {
            tickRateHz: this.bots.find((b) => b.welcomed)?.tickRateHz ?? 20,
            snapshotRateHz: this.bots.find((b) => b.welcomed)?.snapshotRateHz ?? 10,
            maxEnvelopeBytes: this.bots.find((b) => b.welcomed)?.maxEnvelopeBytes ?? config.maxEnvelopeBytes,
          },
          processSummary: this.sampler.summarize(),
          prometheusStart: this.prometheusStart,
          prometheusEnd: this.prometheusEnd,
          prometheusDelta: promDelta,
          prometheusSteadyDelta: promSteadyDelta,
          prometheusScrapeErrors: this.scrapeErrors,
          health: {
            simulationStalled: this.simulationStalled,
            stallEvents: this.stallEvents,
            threadPoolQueuePeak: this.threadPoolQueuePeak,
          },
        },
        botConfig: {
          districts: config.districts,
          playersPerDistrict: config.playersPerDistrict,
          totalBots: count,
          durationSec: config.durationSec,
          rampSec: config.rampSec,
          inputHz: config.inputHz,
          seed: config.seed,
          targetP95Ms: config.targetP95Ms,
          targetP99Ms: config.targetP99Ms,
          targetTickP95Ms: config.targetTickP95Ms,
          targetTickP99Ms: config.targetTickP99Ms,
          targetOutboundBytesPerSec: config.targetOutboundBytesPerSec,
          behaviors: {
            movement: config.enableMovement,
            chunks: config.enableChunks,
            snowballs: config.enableSnowballs,
            clearSnow: config.enableClearSnow,
            doors: config.enableDoors,
            interactions: config.enableInteractions,
            economy: config.enableEconomy,
            miniGames: config.enableMiniGames,
            reconnectSampleRate: config.reconnectSampleRate,
            mockPaymentSampleRate: config.mockPaymentSampleRate,
            handoffSampleRate: config.handoffSampleRate,
          },
        },
        connections: {
          attemptedBots: count,
          authLoginsSucceeded: this.metrics.getCounter('auth_login_success'),
          wsConnectedTotal: this.metrics.getCounter('ws_connected_total'),
          worldJoinedTotal: this.metrics.getCounter('world_joined_total'),
          worldReattachedTotal: this.metrics.getCounter('world_reattached_total'),
          peakConnected: this.metrics.peakConnected,
          peakJoined: this.metrics.peakJoined,
          connectedAtEnd: this.connectedBots.size,
          instancesObserved: this.instances.size,
          instancePlayerCounts,
          instanceDistricts: Object.fromEntries(this.instanceDistricts),
        },
        commands: this.metrics.commandReports(),
        steadyCommands: this.metrics.commandReports(true),
        snapshots: {
          full: this.metrics.getCounter('snapshots_full'),
          delta: this.metrics.getCounter('snapshots_delta'),
          gapEvents: this.metrics.getCounter('snapshot_gap_events'),
          missedTicksObserved: this.metrics.getCounter('snapshot_missed_ticks_observed'),
          outOfOrder: this.metrics.getCounter('snapshot_out_of_order'),
          duplicates: this.metrics.getCounter('snapshot_duplicates'),
          selfMissing: this.metrics.getCounter('self_missing_in_snapshot'),
          inputAckRegressions: this.metrics.getCounter('input_ack_regressions'),
        },
        traffic: {
          connectedPlayerSeconds: this.connectedPlayerSeconds,
          steadyStatePlayerSeconds: this.steadyPlayerSeconds,
          wsOutboundPayloadBytes: this.metrics.wsOutPayloadBytes,
          wsInboundPayloadBytes: this.metrics.wsInPayloadBytes,
          wsOutboundFrameBytes: this.metrics.wsOutFrameBytes,
          wsInboundFrameBytes: this.metrics.wsInFrameBytes,
          httpOutboundBytes: this.http.totals.requestBytes,
          httpInboundBytes: this.http.totals.responseBytes,
          chunkInboundPayloadBytes: this.metrics.chunkInPayloadBytes,
          avgOutboundBytesPerPlayerSec: outBps,
          avgInboundBytesPerPlayerSec: inBps,
          steadyStateOutboundBytesPerPlayerSec: steadyOut,
          steadyStateInboundBytesPerPlayerSec: steadyIn,
          steadyStateInboundBytesPerPlayerSecExcludingChunks: steadyInNoChunks,
        },
        diagnostics: {
          counters: this.metrics.snapshotCounters(),
          protocolErrorsByCode: Object.fromEntries(this.metrics.protocolErrorsByCode),
          fatalErrorsByCode: Object.fromEntries(this.metrics.fatalErrorsByCode),
          commandFailures: Object.fromEntries(this.metrics.commandFailures),
          businessRejections: Object.fromEntries(this.metrics.businessRejections),
          httpStatusCounts: Object.fromEntries(this.metrics.httpStatusCounts),
          inboundMessageCounts: Object.fromEntries(this.metrics.inboundMessageCounts),
          outboundMessageCounts: Object.fromEntries(this.metrics.outboundMessageCounts),
          inboundBytesByType: Object.fromEntries(this.metrics.inboundBytesByType),
          errorSamples: this.metrics.errorSamples,
          errorSignatures: Object.fromEntries(this.metrics.seenErrorSignatures),
          duplicateRewardKeys: [...this.duplicateRewardKeys],
          ledgerAudit: audit,
        },
        capacityChecks: capacityReport,
        soak: {
          analysis: soakAnalysis,
          checkpoints: this.checkpoints,
        },
      };

      const written = writeReports(config.reportDir, data);
      this.printConsoleSummary(written.report);
      return written;
    } finally {
      process.off('SIGINT', onSignal);
      process.off('SIGTERM', onSignal);
      for (const bot of this.bots) {
        await bot.dispose();
      }
      this.http.close();
      this.sampler.stop();
    }
  }

  private async rampAndHold(startMs: number): Promise<void> {
    const config = this.config;
    const count = this.bots.length;
    const rampMs = config.rampSec * 1000;
    const durationMs = config.durationSec * 1000;
    const launchInterval = count > 1 ? rampMs / count : 0;
    let launched = 0;

    await new Promise<void>((resolve) => {
      const scheduler = setInterval(() => {
        const now = performance.now();
        const elapsed = now - startMs;

        if (this.interrupted || elapsed >= durationMs) {
          clearInterval(scheduler);
          resolve();
          return;
        }

        const shouldHaveLaunched = rampMs <= 0
          ? count
          : Math.min(count, Math.floor(elapsed / Math.max(1, launchInterval)) + 1);
        while (launched < shouldHaveLaunched) {
          const bot = this.bots[launched++];
          void bot.start();
        }

        for (let i = 0; i < launched; i += 1) {
          this.bots[i].tick(now, config);
        }

        this.metrics.sampleEventLoopLag();
        this.updateIntegrals(now, elapsed >= rampMs);

        if (now - this.lastProcessSampleAt >= config.metricsIntervalSec * 1000) {
          this.lastProcessSampleAt = now;
          void this.sampler.sampleOnce(Date.now() - this.metrics.startedAtMs, this.metrics.elapsedSec());
          this.sampleBotProcess();
        }

        if (!this.steadyPromCaptured && elapsed >= rampMs && this.joinedBots.size > 0) {
          this.steadyPromCaptured = true;
          void this.scrapePrometheus().then((snap) => {
            if (snap) this.prometheusSteadyStart = snap;
          });
        }

        if (now - this.lastPrometheusScrapeAt >= config.metricsIntervalSec * 1000) {
          this.lastPrometheusScrapeAt = now;
          void this.scrapePrometheus().then((snap) => {
            if (snap) {
              if ((snap.threadPoolQueueLength ?? 0) > this.threadPoolQueuePeak) {
                this.threadPoolQueuePeak = snap.threadPoolQueueLength ?? 0;
              }
              if (this.prometheusPrev) {
                const d = diffPrometheus(this.prometheusPrev, snap, this.activePlayersServerPeak);
                if (d.tickDuration) this.lastTickP95Ms = d.tickDuration.p95;
                const tickDelta = snap.tickDurationCount - this.prometheusPrev.tickDurationCount;
                if (tickDelta === 0 && this.joinedBots.size > 0) {
                  this.zeroTickScrapes += 1;
                  if (this.zeroTickScrapes >= 2 && !this.simulationStalled) {
                    this.simulationStalled = true;
                    this.metrics.inc('server_simulation_stalled');
                    const detail = `Simulation tick count frozen at ${snap.tickDurationCount} for >=${(this.zeroTickScrapes * config.metricsIntervalSec)}s with ${this.connectedBots.size} bots connected`;
                    this.stallEvents.push({ atMs: Date.now() - this.metrics.startedAtMs, tickCount: snap.tickDurationCount, missedTicks: snap.missedTicksTotal, detail });
                    this.metrics.addErrorSample({
                      atMs: Date.now() - this.metrics.startedAtMs,
                      botIndex: -1,
                      playerId: 'server',
                      source: 'server.watchdog',
                      code: 'SIMULATION_STALLED',
                      message: detail,
                    });
                    console.warn(`[load-tests] WARNING: ${detail}`);
                  }
                } else if (tickDelta > 0) {
                  this.zeroTickScrapes = 0;
                }
              }
              this.prometheusPrev = snap;
              if (snap.activePlayers > this.activePlayersServerPeak) {
                this.activePlayersServerPeak = snap.activePlayers;
              }
            }
          });
        }

        if (now - this.lastCheckpointAt >= config.checkpointIntervalSec * 1000) {
          this.lastCheckpointAt = now;
          this.recordCheckpoint(now);
        }
      }, 40);
    });
  }

  private updateIntegrals(now: number, steady: boolean): void {
    const dt = Math.max(0, (now - this.lastIntegralAt) / 1000);
    this.lastIntegralAt = now;
    const connected = this.connectedBots.size;
    this.connectedPlayerSeconds += connected * dt;
    if (steady) {
      if (!this.metrics.steadyStarted) this.metrics.steadyStarted = true;
      this.steadyPlayerSeconds += connected * dt;
    }
    if (connected > this.metrics.peakConnected) this.metrics.peakConnected = connected;
    if (this.joinedBots.size > this.metrics.peakJoined) this.metrics.peakJoined = this.joinedBots.size;
  }

  private onBotConnected(bot: HeadlessBot, connected: boolean): void {
    if (connected) {
      if (!this.connectedBots.has(bot.index)) {
        this.connectedBots.add(bot.index);
        this.metrics.inc('connected_current', 1);
      }
    } else {
      if (this.connectedBots.delete(bot.index)) {
        this.metrics.inc('connected_current', -1);
      }
      this.joinedBots.delete(bot.index);
    }
  }

  private onInstanceObserved(botIndex: number, instanceId: string, districtId: string): void {
    if (botIndex < 0) return;
    this.joinedBots.add(botIndex);
    let set = this.instances.get(instanceId);
    if (!set) {
      set = new Set();
      this.instances.set(instanceId, set);
      this.instanceDistricts.set(instanceId, districtId);
    }
    set.add(botIndex);
    const prev = this.instanceCounts.get(instanceId) ?? 0;
    this.instanceCounts.set(instanceId, prev + 1);
  }

  private onRewardKey(bot: HeadlessBot, key: string, matchId: string): void {
    if (!key) return;
    const existing = this.rewardKeys.get(key);
    if (existing && existing !== matchId) {
      this.duplicateRewardKeys.add(key);
      this.metrics.inc('duplicate_reward_keys');
      this.metrics.addErrorSample({
        atMs: Date.now() - this.metrics.startedAtMs,
        botIndex: bot.index,
        playerId: bot.playerId,
        source: 'ws.MiniGameEnd',
        code: 'DUPLICATE_REWARD_KEY',
        message: `Reward idempotency key ${key} reused across matches ${existing} and ${matchId}`,
      });
    } else {
      this.rewardKeys.set(key, matchId);
    }
  }

  private async scrapePrometheus(): Promise<PrometheusSnapshot | null> {
    try {
      const url = new URL(this.config.metricsUrl);
      const res = await this.http.request<string>('GET', `${url.pathname}${url.search}`, {
        timeoutMs: 5000,
      });
      if (res.statusCode !== 200 || typeof res.body !== 'string') {
        this.scrapeErrors.push(`HTTP ${res.statusCode} from ${this.config.metricsUrl}`);
        return null;
      }
      return parsePrometheusSafe(res.rawBody);
    } catch (err) {
      this.scrapeErrors.push(describeError(err));
      return null;
    }
  }

  private sampleBotProcess(): void {
    const mem = process.memoryUsage();
    this.botMemSamples.push({ rss: mem.rss, heap: mem.heapUsed, external: mem.external });
    const now = performance.now();
    const cpu = process.cpuUsage();
    const dtSec = Math.max(0.001, (now - this.lastBotCpuAt) / 1000);
    const usedSec = (cpu.user - this.lastBotCpu.user + (cpu.system - this.lastBotCpu.system)) / 1e6;
    this.botCpuSamples.push((usedSec / dtSec / Math.max(1, os.cpus().length)) * 100);
    this.lastBotCpu = cpu;
    this.lastBotCpuAt = now;
  }

  private recordCheckpoint(now: number): void {
    const latestProc = this.sampler.getSamples()[this.sampler.getSamples().length - 1];
    const mem = process.memoryUsage();
    const pendingReqs = this.bots.reduce((acc, b) => acc + (b as unknown as { pendingRequests: Map<string, unknown> }).pendingRequests.size, 0);
    const pendingInputs = this.bots.reduce((acc, b) => acc + (b as unknown as { pendingInputs: unknown[] }).pendingInputs.length, 0);
    const prevProm = this.prometheusPrev;
    const missedTotal = prevProm?.missedTicksTotal ?? 0;
    const prevCheckpoint = this.checkpoints[this.checkpoints.length - 1];
    const missedDelta = prevCheckpoint ? missedTotal - prevCheckpoint.missedTicksServerTotal : missedTotal;
    const elapsedSec = (now - (this.runStartHr ? Number(process.hrtime.bigint() - this.runStartHr) / 1e6 : now)) / 1000;

    const cp: SoakCheckpoint = {
      minute: Math.round((this.metrics.elapsedSec() / 60) * 100) / 100,
      atMs: Date.now(),
      elapsedSec: this.metrics.elapsedSec(),
      connectedPlayers: this.connectedBots.size,
      joinedPlayers: this.joinedBots.size,
      serverWorkingSetMiB: (latestProc?.workingSetBytes ?? 0) / (1024 * 1024),
      serverPrivateMiB: (latestProc?.privateMemoryBytes ?? 0) / (1024 * 1024),
      serverCpuPercentMachine: latestProc?.cpuPercentMachine ?? 0,
      serverProcessCount: latestProc?.processCount ?? 0,
      botRssMiB: mem.rss / (1024 * 1024),
      botHeapUsedMiB: mem.heapUsed / (1024 * 1024),
      botExternalMiB: mem.external / (1024 * 1024),
      botArrayBuffersMiB: mem.arrayBuffers / (1024 * 1024),
      botPendingRequests: pendingReqs,
      botPendingInputs: pendingInputs,
      botEventLoopLagP95Ms: this.metrics.eventLoopLag.snapshot().p95Ms,
      missedTicksServerTotal: missedTotal,
      missedTicksServerDelta: missedDelta,
      tickDurationServerP95Ms: this.lastTickP95Ms,
      snapshotMissedTicksObservedTotal: this.metrics.getCounter('snapshot_missed_ticks_observed'),
      errorsTotal: this.metrics.getCounter('protocol_errors_total') + this.metrics.getCounter('command_failures_total'),
      timeoutsTotal: this.metrics.getCounter('timeouts_total'),
      balanceMismatchesTotal: this.metrics.getCounter('balance_mismatches'),
      outboundBytesPerPlayerSec: this.connectedPlayerSeconds > 0 ? this.metrics.wsOutPayloadBytes / this.connectedPlayerSeconds : 0,
      inboundBytesPerPlayerSec: this.connectedPlayerSeconds > 0 ? this.metrics.wsInPayloadBytes / this.connectedPlayerSeconds : 0,
    };
    this.checkpoints.push(cp);
    appendFileSync(this.checkpointPath, `${JSON.stringify(cp)}\n`, 'utf8');
    void elapsedSec;
    console.log(
      `[load-tests] t=${fmtSec(cp.elapsedSec)}s connected=${cp.connectedPlayers}/${this.bots.length} ` +
      `srvWS=${cp.serverWorkingSetMiB.toFixed(1)}MiB srvCPU=${cp.serverCpuPercentMachine.toFixed(1)}% ` +
      `botHeap=${cp.botHeapUsedMiB.toFixed(1)}MiB pending=${cp.botPendingRequests} ` +
      `missedTicks=${cp.missedTicksServerTotal} errs=${cp.errorsTotal} timeouts=${cp.timeoutsTotal}`,
    );
  }

  private async auditEconomyLedger(): Promise<Record<string, unknown>> {
    const candidates = this.bots.filter((b) => b.everJoined && b.cookie).slice(0, 12);
    let audited = 0;
    let mismatched = 0;
    let duplicateEntries = 0;
    const details: Array<Record<string, unknown>> = [];

    await mapWithConcurrency(candidates, 6, async (bot) => {
      try {
        const [walletRes, ledgerRes] = await Promise.all([
          this.http.request<WalletDto>('GET', '/api/economy/wallet', { cookie: bot.cookie, timeoutMs: 8000 }),
          this.http.request<LedgerEntryDto[]>('GET', '/api/economy/ledger?limit=200', { cookie: bot.cookie, timeoutMs: 8000 }),
        ]);
        if (walletRes.statusCode !== 200 || ledgerRes.statusCode !== 200 || !Array.isArray(ledgerRes.body)) {
          mismatched += 1;
          details.push({ bot: bot.index, error: `HTTP wallet=${walletRes.statusCode} ledger=${ledgerRes.statusCode}` });
          return;
        }
        const ids = new Set<string>();
        let sumG = 0;
        let sumT = 0;
        for (const entry of ledgerRes.body) {
          if (ids.has(entry.id)) duplicateEntries += 1;
          ids.add(entry.id);
          sumG += Number(entry.galleonsDelta);
          sumT += Number(entry.ticketsDelta);
        }
        const w = walletRes.body;
        const ok = sumG === Number(w.galleons) && sumT === Number(w.tickets);
        if (!ok) {
          mismatched += 1;
          this.metrics.inc('ledger_sum_mismatches');
        }
        if (bot.unconfirmedRewardTickets > 0 && Number(w.tickets) < bot.expectedFinalTickets) {
          mismatched += 1;
          this.metrics.inc('missing_minigame_rewards');
          this.metrics.addErrorSample({
            atMs: Date.now() - this.metrics.startedAtMs,
            botIndex: bot.index,
            playerId: bot.playerId,
            source: 'http.ledger_audit',
            code: 'MISSING_MINIGAME_REWARD',
            message: `Expected >=${bot.expectedFinalTickets} tickets after settle window, HTTP wallet has ${w.tickets} (unconfirmed=${bot.unconfirmedRewardTickets})`,
          });
        }
        if (BigInt(w.version) === bot.wallet.version && (Number(w.galleons) !== bot.wallet.galleons || Number(w.tickets) !== bot.wallet.tickets)) {
          this.metrics.inc('ws_http_wallet_mismatches');
        }
        audited += 1;
        details.push({
          bot: bot.index,
          playerId: bot.playerId,
          walletGalleons: Number(w.galleons),
          walletTickets: Number(w.tickets),
          walletVersion: w.version,
          wsGalleons: bot.wallet.galleons,
          wsTickets: bot.wallet.tickets,
          expectedFinalTickets: bot.expectedFinalTickets,
          unconfirmedRewardTickets: bot.unconfirmedRewardTickets,
          ledgerEntries: ledgerRes.body.length,
          sumGalleonsDelta: sumG,
          sumTicketsDelta: sumT,
          ok,
        });
      } catch (err) {
        mismatched += 1;
        details.push({ bot: bot.index, error: String(err) });
      }
    });

    return {
      auditedBots: audited,
      mismatchedBots: mismatched,
      duplicateLedgerEntries: duplicateEntries,
      sample: details,
    };
  }

  private printConsoleSummary(report: LoadReportData): void {
    console.log('\n================ LOAD TEST SUMMARY ================');
    console.log(`Run ID:        ${report.runId} (${report.mode})`);
    console.log(`Wall time:     ${report.wallDurationSec.toFixed(1)}s`);
    console.log(`Bots / Joined: ${report.connections.attemptedBots} / ${report.connections.worldJoinedTotal} (peak connected ${report.connections.peakConnected}, instances ${report.connections.instancesObserved})`);
    console.log(`Missed ticks:  server=${report.server.prometheusDelta?.missedTicksDelta ?? 'n/a'}, client-observed gaps=${report.snapshots.missedTicksObserved}`);
    console.log(`Traffic/player:${report.traffic.avgOutboundBytesPerPlayerSec.toFixed(1)} B/s out, ${report.traffic.avgInboundBytesPerPlayerSec.toFixed(1)} B/s in`);
    for (const cmd of report.commands) {
      if (cmd.count > 0 || cmd.errors > 0 || cmd.timeouts > 0) {
        console.log(`  ${cmd.command.padEnd(30)} n=${String(cmd.count).padStart(6)} p50=${cmd.p50Ms.toFixed(1).padStart(7)}ms p95=${cmd.p95Ms.toFixed(1).padStart(7)}ms p99=${cmd.p99Ms.toFixed(1).padStart(7)}ms err=${cmd.errors} to=${cmd.timeouts}`);
      }
    }
    console.log('SLOs:');
    for (const slo of report.slos) {
      const mark = slo.passed === null ? 'N/A ' : slo.passed ? 'PASS' : 'FAIL';
      console.log(`  [${mark}] ${slo.label}: ${slo.actual} (target ${slo.target})`);
    }
    console.log(`Overall: ${report.overallPassed ? 'PASS' : 'FAIL'}`);
  }
}

function summarizeBotMemory(samples: Array<{ rss: number; heap: number; external: number }>): Record<string, unknown> {
  const toMiB = (arr: number[]): number[] => arr.map((v) => v / (1024 * 1024));
  const stats = (arr: number[]): Record<string, number> => {
    if (arr.length === 0) return { first: 0, mean: 0, p95: 0, max: 0, last: 0 };
    const sorted = [...arr].sort((a, b) => a - b);
    return {
      first: arr[0],
      mean: arr.reduce((a, b) => a + b, 0) / arr.length,
      p95: sorted[Math.min(sorted.length - 1, Math.ceil(0.95 * sorted.length) - 1)],
      max: sorted[sorted.length - 1],
      last: arr[arr.length - 1],
    };
  };
  return {
    rssMiB: stats(toMiB(samples.map((s) => s.rss))),
    heapUsedMiB: stats(toMiB(samples.map((s) => s.heap))),
    externalMiB: stats(toMiB(samples.map((s) => s.external))),
  };
}

function fmtSec(sec: number): string {
  return sec.toFixed(0).padStart(4, ' ');
}

function parsePrometheusSafe(raw: string): PrometheusSnapshot {
  return parsePrometheusText(raw, Date.now());
}

function describeError(err: unknown): string {
  if (err instanceof AggregateError) {
    const inner = err.errors.map((e) => (e instanceof Error ? `${e.name}: ${e.message}` : String(e))).join('; ');
    return `${err.message || 'AggregateError'} [${inner}]`;
  }
  return err instanceof Error ? `${err.name}: ${err.message}` : String(err);
}
