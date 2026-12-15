import { spawn, type ChildProcessByStdio } from 'node:child_process';
import type { Readable } from 'node:stream';
import { readFileSync, readdirSync, existsSync } from 'node:fs';
import os from 'node:os';
import { summarizeValues } from './histogram.js';

export interface PrometheusHistogramDelta {
  count: number;
  sum: number;
  mean: number;
  p50: number;
  p95: number;
  p99: number;
  buckets: Array<{ le: number; cumulative: number }>;
}

export interface PrometheusSnapshot {
  atMs: number;
  timestamp: number;
  activePlayers: number;
  playersJoinedTotal: number;
  playersLeftTotal: number;
  missedTicksTotal: number;
  tickDurationCount: number;
  tickDurationSum: number;
  tickDurationBuckets: Array<{ le: number; cumulative: number }>;
  messagesReceivedByType: Record<string, number>;
  messagesSentByType: Record<string, number>;
  errorsByCode: Record<string, number>;
  purchasesByOutcome: Record<string, number>;
  miniGameEntriesByOutcome: Record<string, number>;
  snowballsThrown: number;
  snowballHits: number;
  processWorkingSetBytes?: number;
  dotnetGcAllocatedBytesTotal?: number;
  dotnetGcCollectionsTotal?: number;
  httpRequestsTotal?: number;
  httpActiveRequests?: number;
  threadPoolQueueLength?: number;
  threadPoolThreadCount?: number;
  gcPauseSecondsTotal?: number;
  lockContentionsTotal?: number;
  rawMetricNames: string[];
}

export interface PrometheusDelta {
  windowSec: number;
  activePlayersStart: number;
  activePlayersEnd: number;
  activePlayersPeak: number;
  playersJoinedDelta: number;
  playersLeftDelta: number;
  missedTicksDelta: number;
  messagesReceivedDelta: number;
  messagesSentDelta: number;
  messagesReceivedByType: Record<string, number>;
  messagesSentByType: Record<string, number>;
  errorsByCode: Record<string, number>;
  purchasesByOutcome: Record<string, number>;
  miniGameEntriesByOutcome: Record<string, number>;
  snowballsThrownDelta: number;
  snowballHitsDelta: number;
  threadPoolQueueLengthEnd?: number;
  threadPoolQueueLengthPeak?: number;
  threadPoolThreadCountEnd?: number;
  gcPauseSecondsDelta?: number;
  lockContentionsDelta?: number;
  tickDuration: PrometheusHistogramDelta | null;
}

export interface ServerProcessSample {
  atMs: number;
  wallSec: number;
  pids: number[];
  processCount: number;
  workingSetBytes: number;
  privateMemoryBytes: number;
  cpuSecondsTotal: number;
  cpuPercentMachine: number;
  cpuPercentSingleCore: number;
  threadCount: number;
  handleCount: number;
  systemCpuPercent?: number;
  systemFreeMemoryBytes?: number;
  source: 'windows-powershell' | 'linux-proc' | 'docker-stats' | 'unavailable';
  error?: string;
}

export interface ServerMonitorOptions {
  metricsUrl: string;
  processMatch: string;
  explicitPid?: number;
  serverPort?: number;
  dockerContainer?: string;
  logicalCores: number;
}

interface RawPromSample {
  name: string;
  labels: Record<string, string>;
  value: number;
}

export function parsePrometheusText(text: string, atMs: number): PrometheusSnapshot {
  const samples: RawPromSample[] = [];
  const metricNames = new Set<string>();

  for (const rawLine of text.split('\n')) {
    const line = rawLine.trim();
    if (!line || line.startsWith('#')) continue;
    const match = /^([a-zA-Z_:][a-zA-Z0-9_:]*)(\{[^}]*\})?\s+([^\s]+)/.exec(line);
    if (!match) continue;
    const name = match[1];
    const value = Number(match[3]);
    if (!Number.isFinite(value)) continue;
    metricNames.add(name);
    const labels: Record<string, string> = {};
    if (match[2]) {
      const labelRegex = /([a-zA-Z_][a-zA-Z0-9_]*)="((?:[^"\\]|\\.)*)"/g;
      let lm: RegExpExecArray | null;
      while ((lm = labelRegex.exec(match[2])) !== null) {
        labels[lm[1]] = lm[2].replace(/\\"/g, '"').replace(/\\\\/g, '\\');
      }
    }
    samples.push({ name, labels, value });
  }

  const sumWhere = (pred: (s: RawPromSample) => boolean): number =>
    samples.reduce((acc, s) => (pred(s) ? acc + s.value : acc), 0);

  const groupByLabel = (prefix: string, labelKey: string): Record<string, number> => {
    const out: Record<string, number> = {};
    for (const s of samples) {
      if (s.name === prefix || s.name === `${prefix}_total`) {
        const key = s.labels[labelKey] ?? 'unknown';
        out[key] = (out[key] ?? 0) + s.value;
      }
    }
    return out;
  };

  const buckets = samples
    .filter((s) => s.name === 'hogsmeade_simulation_tick_duration_milliseconds_bucket')
    .map((s) => ({ le: s.labels.le === '+Inf' ? Number.POSITIVE_INFINITY : Number(s.labels.le), cumulative: s.value }))
    .sort((a, b) => a.le - b.le);

  const findFirst = (names: string[]): number | undefined => {
    for (const s of samples) {
      if (names.includes(s.name)) return s.value;
    }
    return undefined;
  };

  return {
    atMs,
    timestamp: Date.now(),
    activePlayers: sumWhere((s) => s.name === 'hogsmeade_players_active'),
    playersJoinedTotal: sumWhere((s) => s.name === 'hogsmeade_players_joined_total'),
    playersLeftTotal: sumWhere((s) => s.name === 'hogsmeade_players_left_total'),
    missedTicksTotal: sumWhere((s) => s.name === 'hogsmeade_simulation_missed_ticks_total'),
    tickDurationCount: sumWhere((s) => s.name === 'hogsmeade_simulation_tick_duration_milliseconds_count'),
    tickDurationSum: sumWhere((s) => s.name === 'hogsmeade_simulation_tick_duration_milliseconds_sum'),
    tickDurationBuckets: buckets,
    messagesReceivedByType: groupByLabel('hogsmeade_messages_received', 'type'),
    messagesSentByType: groupByLabel('hogsmeade_messages_sent', 'type'),
    errorsByCode: groupByLabel('hogsmeade_errors', 'code'),
    purchasesByOutcome: groupByLabel('hogsmeade_purchases', 'outcome'),
    miniGameEntriesByOutcome: groupByLabel('hogsmeade_minigames_entries', 'outcome'),
    snowballsThrown: sumWhere((s) => s.name === 'hogsmeade_snowballs_thrown_total'),
    snowballHits: sumWhere((s) => s.name === 'hogsmeade_snowballs_hits_total'),
    processWorkingSetBytes: findFirst(['process_working_set_bytes', 'process_resident_memory_bytes']),
    dotnetGcAllocatedBytesTotal: findFirst(['dotnet_gc_memory_allocated_bytes_total']),
    dotnetGcCollectionsTotal: findFirst(['dotnet_num_gc_collections_total', 'dotnet_gc_collections_total']),
    httpRequestsTotal: sumWhere((s) => s.name === 'http_server_request_duration_seconds_count' || s.name === 'http_server_requests_seconds_count'),
    httpActiveRequests: sumWhere((s) => s.name === 'http_server_active_requests'),
    threadPoolQueueLength: findFirst(['dotnet_thread_pool_queue_length_total']),
    threadPoolThreadCount: findFirst(['dotnet_thread_pool_thread_count_total']),
    gcPauseSecondsTotal: findFirst(['dotnet_gc_pause_time_seconds_total']),
    lockContentionsTotal: findFirst(['dotnet_monitor_lock_contentions_total']),
    rawMetricNames: [...metricNames].sort(),
  };
}

function diffRecord(end: Record<string, number>, start: Record<string, number>): Record<string, number> {
  const out: Record<string, number> = {};
  for (const [k, v] of Object.entries(end)) {
    const delta = v - (start[k] ?? 0);
    if (delta !== 0) out[k] = delta;
  }
  return out;
}

function histogramQuantileFromDelta(
  endBuckets: Array<{ le: number; cumulative: number }>,
  startBuckets: Array<{ le: number; cumulative: number }>,
  totalCount: number,
  q: number,
): number {
  if (totalCount <= 0 || endBuckets.length === 0) return 0;
  const startMap = new Map(startBuckets.map((b) => [b.le, b.cumulative]));
  const target = q * totalCount;
  let prevLe = 0;
  let prevCum = 0;
  for (const bucket of endBuckets) {
    const deltaCum = Math.max(0, bucket.cumulative - (startMap.get(bucket.le) ?? 0));
    if (deltaCum >= target) {
      if (!Number.isFinite(bucket.le)) {
        return prevLe;
      }
      const inBucket = deltaCum - prevCum;
      const fraction = inBucket > 0 ? (target - prevCum) / inBucket : 0;
      return prevLe + (bucket.le - prevLe) * Math.max(0, Math.min(1, fraction));
    }
    prevLe = Number.isFinite(bucket.le) ? bucket.le : prevLe;
    prevCum = deltaCum;
  }
  return prevLe;
}

export function diffPrometheus(start: PrometheusSnapshot, end: PrometheusSnapshot, activePeak: number): PrometheusDelta {
  const windowSec = Math.max(0.001, (end.atMs - start.atMs) / 1000);
  const countDelta = end.tickDurationCount - start.tickDurationCount;
  const sumDelta = end.tickDurationSum - start.tickDurationSum;
  const tickDuration: PrometheusHistogramDelta | null = countDelta > 0
    ? {
        count: countDelta,
        sum: sumDelta,
        mean: sumDelta / countDelta,
        p50: histogramQuantileFromDelta(end.tickDurationBuckets, start.tickDurationBuckets, countDelta, 0.5),
        p95: histogramQuantileFromDelta(end.tickDurationBuckets, start.tickDurationBuckets, countDelta, 0.95),
        p99: histogramQuantileFromDelta(end.tickDurationBuckets, start.tickDurationBuckets, countDelta, 0.99),
        buckets: end.tickDurationBuckets.map((b) => ({
          le: b.le,
          cumulative: Math.max(0, b.cumulative - (start.tickDurationBuckets.find((s) => s.le === b.le)?.cumulative ?? 0)),
        })),
      }
    : null;

  return {
    windowSec,
    activePlayersStart: start.activePlayers,
    activePlayersEnd: end.activePlayers,
    activePlayersPeak: activePeak,
    playersJoinedDelta: end.playersJoinedTotal - start.playersJoinedTotal,
    playersLeftDelta: end.playersLeftTotal - start.playersLeftTotal,
    missedTicksDelta: end.missedTicksTotal - start.missedTicksTotal,
    messagesReceivedDelta: sumValues(diffRecord(end.messagesReceivedByType, start.messagesReceivedByType)),
    messagesSentDelta: sumValues(diffRecord(end.messagesSentByType, start.messagesSentByType)),
    messagesReceivedByType: diffRecord(end.messagesReceivedByType, start.messagesReceivedByType),
    messagesSentByType: diffRecord(end.messagesSentByType, start.messagesSentByType),
    errorsByCode: diffRecord(end.errorsByCode, start.errorsByCode),
    purchasesByOutcome: diffRecord(end.purchasesByOutcome, start.purchasesByOutcome),
    miniGameEntriesByOutcome: diffRecord(end.miniGameEntriesByOutcome, start.miniGameEntriesByOutcome),
    snowballsThrownDelta: end.snowballsThrown - start.snowballsThrown,
    snowballHitsDelta: end.snowballHits - start.snowballHits,
    threadPoolQueueLengthEnd: end.threadPoolQueueLength,
    threadPoolThreadCountEnd: end.threadPoolThreadCount,
    gcPauseSecondsDelta: end.gcPauseSecondsTotal !== undefined && start.gcPauseSecondsTotal !== undefined
      ? end.gcPauseSecondsTotal - start.gcPauseSecondsTotal
      : undefined,
    lockContentionsDelta: end.lockContentionsTotal !== undefined && start.lockContentionsTotal !== undefined
      ? end.lockContentionsTotal - start.lockContentionsTotal
      : undefined,
    tickDuration,
  };
}

function sumValues(rec: Record<string, number>): number {
  return Object.values(rec).reduce((a, b) => a + b, 0);
}

interface ProcStat {
  pid: number;
  cpuSeconds: number;
  rssBytes: number;
  threads: number;
}

export interface ServerProcessSummary {
  source: string;
  samplesCollected: number;
  validSamples: number;
  processCountMax: number;
  pidsObserved: number[];
  workingSetMiB: { first: number; last: number; peak: number; mean: number; p95: number };
  privateMemoryMiB: { first: number; last: number; peak: number; mean: number; p95: number };
  cpuPercentMachine: { mean: number; p95: number; max: number };
  threadsLast: number;
  handlesLast: number;
  errors: string[];
}

export class ServerProcessSampler {
  private readonly options: ServerMonitorOptions;
  private psProcess: ChildProcessByStdio<null, Readable, Readable> | null = null;
  private psBuffer = '';
  private linuxPrev = new Map<number, { cpuSeconds: number; wallSec: number }>();
  private samples: ServerProcessSample[] = [];
  readonly errors: string[] = [];

  constructor(options: ServerMonitorOptions) {
    this.options = options;
  }

  getSamples(): readonly ServerProcessSample[] {
    return this.samples;
  }

  async discoverPids(): Promise<number[]> {
    if (this.options.explicitPid && this.options.explicitPid > 0) {
      return [this.options.explicitPid];
    }
    if (process.platform === 'win32') {
      const match = this.options.processMatch.replace(/'/g, "''");
      const port = this.options.serverPort ?? 0;
      const script = port > 0
        ? `$conn = Get-NetTCPConnection -LocalPort ${port} -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1; if ($conn) { $conn.OwningProcess }`
        : [
            `$match = '${match}'`,
            'Get-CimInstance Win32_Process |',
            'Where-Object { ($_.Name -eq "dotnet.exe" -or $_.Name -eq "Hogsmeade.Server.exe") -and $_.CommandLine -and $_.CommandLine -like "*$match*" -and $_.CommandLine -notlike "*ReSharperHost*" } |',
            'Select-Object -ExpandProperty ProcessId',
          ].join(' ');
      const out = await runPowerShellOnce(script);
      return out.split(/\r?\n/).map((s) => Number(s.trim())).filter((n) => Number.isInteger(n) && n > 0);
    }
    if (process.platform === 'linux') {
      const pids: number[] = [];
      for (const entry of readdirSync('/proc')) {
        if (!/^\d+$/.test(entry)) continue;
        const pid = Number(entry);
        try {
          const cmd = readFileSync(`/proc/${pid}/cmdline`, 'utf8').replace(/\0/g, ' ');
          if (cmd.includes(this.options.processMatch)) pids.push(pid);
        } catch {
          // process exited
        }
      }
      return pids;
    }
    return [];
  }

  start(): void {
    if (this.options.dockerContainer) {
      return;
    }
    if (process.platform === 'win32') {
      this.startPowerShellLoop();
    }
  }

  async sampleOnce(atMs: number, wallSec: number): Promise<ServerProcessSample> {
    if (this.options.dockerContainer) {
      return this.sampleDocker(atMs, wallSec);
    }
    if (process.platform === 'linux') {
      return this.sampleLinux(atMs, wallSec);
    }
    if (process.platform === 'win32') {
      return this.sampleWindows(atMs, wallSec);
    }
    const sample: ServerProcessSample = {
      atMs, wallSec, pids: [], processCount: 0, workingSetBytes: 0, privateMemoryBytes: 0,
      cpuSecondsTotal: 0, cpuPercentMachine: 0, cpuPercentSingleCore: 0, threadCount: 0, handleCount: 0,
      source: 'unavailable', error: `Unsupported platform ${process.platform}`,
    };
    this.samples.push(sample);
    return sample;
  }

  private startPowerShellLoop(): void {
    const match = this.options.processMatch.replace(/'/g, "''");
    const explicit = this.options.explicitPid ?? 0;
    const port = this.options.serverPort ?? 0;
    const cores = Math.max(1, this.options.logicalCores);
    const script = `
$ErrorActionPreference = 'SilentlyContinue'
$match = '${match}'
$explicitPid = ${explicit}
$port = ${port}
$cores = ${cores}
$resolvedPid = $explicitPid
$prevCpu = @{}
$prevWall = [Diagnostics.Stopwatch]::StartNew()
while ($true) {
  $sw = [Diagnostics.Stopwatch]::StartNew()
  if ($resolvedPid -le 0 -and $port -gt 0) {
    $conn = Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($conn) { $resolvedPid = [int]$conn.OwningProcess }
  }
  if ($resolvedPid -gt 0) {
    $procs = @(Get-Process -Id $resolvedPid -ErrorAction SilentlyContinue)
  } else {
    $cims = @(Get-CimInstance Win32_Process | Where-Object { ($_.Name -eq 'dotnet.exe' -or $_.Name -eq 'Hogsmeade.Server.exe') -and $_.CommandLine -and $_.CommandLine -like "*$match*" -and $_.CommandLine -notlike "*ReSharperHost*" })
    $ids = @($cims | ForEach-Object { $_.ProcessId })
    $procs = if ($ids.Count -gt 0) { @(Get-Process -Id $ids -ErrorAction SilentlyContinue) } else { @() }
  }
  $ws = [int64]0; $priv = [int64]0; $cpu = [double]0; $threads = 0; $handles = 0
  $pids = @()
  foreach ($p in $procs) {
    $pids += $p.Id
    $ws += $p.WorkingSet64
    $priv += $p.PrivateMemorySize64
    $cpu += $p.CPU
    $threads += $p.Threads.Count
    $handles += $p.HandleCount
  }
  $os = Get-CimInstance Win32_OperatingSystem
  $freeBytes = [int64]$os.FreePhysicalMemory * 1024
  $elapsed = [Math]::Max(0.001, ($sw.Elapsed.TotalSeconds))
  $key = ($pids -join ',')
  $cpuPct = 0.0
  if ($prevCpu.ContainsKey($key)) {
    $dt = [Math]::Max(0.001, ($prevWall.Elapsed.TotalSeconds - $prevCpu[$key].Wall))
    $dc = $cpu - $prevCpu[$key].Cpu
    if ($dc -ge 0) { $cpuPct = ($dc / $dt) / $cores * 100.0 }
  }
  $prevCpu[$key] = @{ Cpu = $cpu; Wall = $prevWall.Elapsed.TotalSeconds }
  $obj = @{
    pids = $pids
    processCount = $pids.Count
    workingSetBytes = $ws
    privateMemoryBytes = $priv
    cpuSecondsTotal = $cpu
    cpuPercentMachine = [Math]::Round($cpuPct, 2)
    cpuPercentSingleCore = [Math]::Round($cpuPct * $cores, 2)
    threadCount = $threads
    handleCount = $handles
    systemFreeMemoryBytes = $freeBytes
    error = $(if ($pids.Count -eq 0) { 'No matching dotnet Hogsmeade.Server process found' } else { $null })
  }
  [Console]::Out.WriteLine(($obj | ConvertTo-Json -Compress))
  Start-Sleep -Milliseconds 2000
}
`;
    try {
      const child = spawn('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', script], {
        stdio: ['ignore', 'pipe', 'pipe'],
        windowsHide: true,
      });
      this.psProcess = child;
      child.stdout.setEncoding('utf8');
      child.stdout.on('data', (chunk: string) => {
        this.psBuffer += chunk;
        let idx: number;
        while ((idx = this.psBuffer.indexOf('\n')) >= 0) {
          const line = this.psBuffer.slice(0, idx).trim();
          this.psBuffer = this.psBuffer.slice(idx + 1);
          if (line) this.latestPsLine = line;
        }
      });
      child.stderr.on('data', (chunk: Buffer) => {
        const msg = chunk.toString('utf8').trim();
        if (msg) this.errors.push(msg.slice(0, 300));
      });
      child.on('error', (err) => {
        this.errors.push(`PowerShell sampler error: ${err.message}`);
        this.psProcess = null;
      });
      child.on('exit', () => {
        this.psProcess = null;
      });
    } catch (err) {
      this.errors.push(`Failed to start PowerShell sampler: ${String(err)}`);
    }
  }

  private latestPsLine = '';

  private async sampleWindows(atMs: number, wallSec: number): Promise<ServerProcessSample> {
    if (!this.psProcess && !this.latestPsLine) {
      await new Promise((r) => setTimeout(r, 300));
    }
    let parsed: Record<string, unknown> | null = null;
    if (this.latestPsLine) {
      try {
        parsed = JSON.parse(this.latestPsLine) as Record<string, unknown>;
      } catch {
        parsed = null;
      }
    }
    const sample: ServerProcessSample = {
      atMs,
      wallSec,
      pids: Array.isArray(parsed?.pids) ? (parsed.pids as number[]) : [],
      processCount: Number(parsed?.processCount ?? 0),
      workingSetBytes: Number(parsed?.workingSetBytes ?? 0),
      privateMemoryBytes: Number(parsed?.privateMemoryBytes ?? 0),
      cpuSecondsTotal: Number(parsed?.cpuSecondsTotal ?? 0),
      cpuPercentMachine: Number(parsed?.cpuPercentMachine ?? 0),
      cpuPercentSingleCore: Number(parsed?.cpuPercentSingleCore ?? 0),
      threadCount: Number(parsed?.threadCount ?? 0),
      handleCount: Number(parsed?.handleCount ?? 0),
      systemFreeMemoryBytes: parsed?.systemFreeMemoryBytes !== undefined ? Number(parsed.systemFreeMemoryBytes) : undefined,
      source: 'windows-powershell',
      error: typeof parsed?.error === 'string' ? parsed.error : (!parsed ? 'PowerShell sampler not ready' : undefined),
    };
    this.samples.push(sample);
    return sample;
  }

  private async sampleLinux(atMs: number, wallSec: number): Promise<ServerProcessSample> {
    const pids = await this.discoverPids();
    let rss = 0;
    let cpuSeconds = 0;
    let threads = 0;
    let cpuPct = 0;
    for (const pid of pids) {
      try {
        const stat = readFileSync(`/proc/${pid}/stat`, 'utf8');
        const closeParen = stat.lastIndexOf(')');
        const fields = stat.slice(closeParen + 2).trim().split(/\s+/);
        const utime = Number(fields[11]) / 100;
        const stime = Number(fields[12]) / 100;
        const numThreads = Number(fields[17]);
        const rssPages = Number(fields[21]);
        const total = utime + stime;
        cpuSeconds += total;
        threads += numThreads;
        rss += rssPages * 4096;
        const prev = this.linuxPrev.get(pid);
        if (prev && wallSec > prev.wallSec) {
          cpuPct += ((total - prev.cpuSeconds) / (wallSec - prev.wallSec) / Math.max(1, this.options.logicalCores)) * 100;
        }
        this.linuxPrev.set(pid, { cpuSeconds: total, wallSec });
      } catch {
        // process exited
      }
    }
    const sample: ServerProcessSample = {
      atMs, wallSec, pids, processCount: pids.length, workingSetBytes: rss, privateMemoryBytes: rss,
      cpuSecondsTotal: cpuSeconds, cpuPercentMachine: cpuPct, cpuPercentSingleCore: cpuPct * this.options.logicalCores,
      threadCount: threads, handleCount: 0, source: 'linux-proc',
      error: pids.length === 0 ? 'No matching Hogsmeade.Server process found in /proc' : undefined,
    };
    this.samples.push(sample);
    return sample;
  }

  private async sampleDocker(atMs: number, wallSec: number): Promise<ServerProcessSample> {
    const container = this.options.dockerContainer!;
    return new Promise<ServerProcessSample>((resolve) => {
      const child = spawn('docker', ['stats', '--no-stream', '--format', '{{json .}}', container], {
        stdio: ['ignore', 'pipe', 'pipe'],
        windowsHide: true,
      });
      let out = '';
      child.stdout.on('data', (c: Buffer) => { out += c.toString('utf8'); });
      child.on('error', (err) => {
        const sample: ServerProcessSample = {
          atMs, wallSec, pids: [], processCount: 0, workingSetBytes: 0, privateMemoryBytes: 0,
          cpuSecondsTotal: 0, cpuPercentMachine: 0, cpuPercentSingleCore: 0, threadCount: 0, handleCount: 0,
          source: 'docker-stats', error: err.message,
        };
        this.samples.push(sample);
        resolve(sample);
      });
      child.on('close', () => {
        const memMatch = /"MemUsage"\s*:\s*"([0-9.]+)([KMGTP]i?B)\s*\/\s*([0-9.]+)([KMGTP]i?B)"/.exec(out);
        const cpuMatch = /"CPUPerc"\s*:\s*"([0-9.]+)%"/.exec(out);
        const toBytes = (val: number, unit: string): number => {
          const u = unit.toUpperCase();
          const mult = u.startsWith('K') ? 1024 : u.startsWith('M') ? 1024 ** 2 : u.startsWith('G') ? 1024 ** 3 : u.startsWith('T') ? 1024 ** 4 : 1;
          return val * mult;
        };
        const ws = memMatch ? toBytes(Number(memMatch[1]), memMatch[2]) : 0;
        const cpuSingle = cpuMatch ? Number(cpuMatch[1]) : 0;
        const sample: ServerProcessSample = {
          atMs, wallSec, pids: [], processCount: out.trim() ? 1 : 0, workingSetBytes: ws, privateMemoryBytes: ws,
          cpuSecondsTotal: 0, cpuPercentMachine: cpuSingle / Math.max(1, this.options.logicalCores),
          cpuPercentSingleCore: cpuSingle, threadCount: 0, handleCount: 0, source: 'docker-stats',
          error: ws === 0 ? `Could not parse docker stats output for ${container}` : undefined,
        };
        this.samples.push(sample);
        resolve(sample);
      });
    });
  }

  summarize(): ServerProcessSummary {
    const valid = this.samples.filter((s) => s.processCount > 0);
    const ws = valid.map((s) => s.workingSetBytes / (1024 * 1024));
    const priv = valid.map((s) => s.privateMemoryBytes / (1024 * 1024));
    const cpu = valid.map((s) => s.cpuPercentMachine);
    const wsStats = summarizeValues(ws);
    const privStats = summarizeValues(priv);
    const cpuStats = summarizeValues(cpu);
    return {
      source: valid[0]?.source ?? this.samples[0]?.source ?? 'unavailable',
      samplesCollected: this.samples.length,
      validSamples: valid.length,
      processCountMax: Math.max(0, ...this.samples.map((s) => s.processCount)),
      pidsObserved: [...new Set(this.samples.flatMap((s) => s.pids))],
      workingSetMiB: {
        first: ws[0] ?? 0,
        last: ws[ws.length - 1] ?? 0,
        peak: wsStats.max,
        mean: wsStats.mean,
        p95: wsStats.p95,
      },
      privateMemoryMiB: {
        first: priv[0] ?? 0,
        last: priv[priv.length - 1] ?? 0,
        peak: privStats.max,
        mean: privStats.mean,
        p95: privStats.p95,
      },
      cpuPercentMachine: {
        mean: cpuStats.mean,
        p95: cpuStats.p95,
        max: cpuStats.max,
      },
      threadsLast: valid[valid.length - 1]?.threadCount ?? 0,
      handlesLast: valid[valid.length - 1]?.handleCount ?? 0,
      errors: [...new Set(this.samples.map((s) => s.error).filter((e): e is string => !!e))],
    };
  }

  stop(): void {
    if (this.psProcess) {
      try {
        this.psProcess.kill();
      } catch {
        // ignore
      }
      this.psProcess = null;
    }
  }
}

function runPowerShellOnce(script: string): Promise<string> {
  return new Promise((resolve) => {
    const child = spawn('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', script], {
      stdio: ['ignore', 'pipe', 'pipe'],
      windowsHide: true,
    });
    let out = '';
    child.stdout.on('data', (c: Buffer) => { out += c.toString('utf8'); });
    child.on('error', () => resolve(''));
    child.on('close', () => resolve(out));
  });
}

export function detectDockerServerContainer(): string | undefined {
  if (!existsSync('/var/run/docker.sock') && process.platform !== 'win32') return undefined;
  return undefined;
}

export function machineCpuSummary(): { model: string; logicalCores: number } {
  const cpus = os.cpus();
  return { model: cpus[0]?.model ?? 'unknown', logicalCores: cpus.length };
}
