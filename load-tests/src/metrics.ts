import { LatencyHistogram, type HistogramSnapshot } from './histogram.js';
import { errorCodeName, messageTypeName } from './protocol.js';

export interface ErrorSample {
  atMs: number;
  botIndex: number;
  playerId: string;
  source: string;
  code: string;
  message: string;
  requestId?: string;
  fatal?: boolean;
}

export interface CommandReport extends HistogramSnapshot {
  command: string;
  totalAttempts: number;
  failureRate: number;
}

export class MetricsRegistry {
  readonly startedAtMs = Date.now();
  readonly startedAtHr = process.hrtime.bigint();

  readonly commandLatencies = new Map<string, LatencyHistogram>();
  readonly steadyCommandLatencies = new Map<string, LatencyHistogram>();
  readonly counters = new Map<string, number>();
  readonly protocolErrorsByCode = new Map<string, number>();
  readonly fatalErrorsByCode = new Map<string, number>();
  readonly commandFailures = new Map<string, number>();
  readonly businessRejections = new Map<string, number>();
  readonly httpStatusCounts = new Map<string, number>();
  readonly inboundMessageCounts = new Map<string, number>();
  readonly outboundMessageCounts = new Map<string, number>();
  readonly inboundBytesByType = new Map<string, number>();
  readonly errorSamples: ErrorSample[] = [];
  readonly seenErrorSignatures = new Map<string, number>();

  maxErrorSamples = 300;
  private sampleCounter = 0;

  connectedPlayerSeconds = 0;
  steadyStateConnectedPlayerSeconds = 0;
  peakConnected = 0;
  peakJoined = 0;

  wsOutPayloadBytes = 0;
  wsInPayloadBytes = 0;
  wsOutFrameBytes = 0;
  wsInFrameBytes = 0;
  httpOutBytes = 0;
  httpInBytes = 0;
  chunkInPayloadBytes = 0;

  steadyWsOutPayloadBytes = 0;
  steadyWsInPayloadBytes = 0;
  steadyChunkInPayloadBytes = 0;
  steadyStarted = false;

  readonly eventLoopLag = new LatencyHistogram(4096, 0x12345678);
  private lastLagCheck = process.hrtime.bigint();

  histogram(command: string): LatencyHistogram {
    let h = this.commandLatencies.get(command);
    if (!h) {
      h = new LatencyHistogram(2048, (this.commandLatencies.size + 1) * 0x9e3779b9);
      this.commandLatencies.set(command, h);
    }
    return h;
  }

  recordLatency(command: string, latencyMs: number): void {
    this.histogram(command).record(latencyMs);
    if (this.steadyStarted) {
      let h = this.steadyCommandLatencies.get(command);
      if (!h) {
        h = new LatencyHistogram(2048, (this.steadyCommandLatencies.size + 1) * 0x85ebca6b);
        this.steadyCommandLatencies.set(command, h);
      }
      h.record(latencyMs);
    }
  }

  recordTimeout(command: string, botIndex: number, playerId: string, detail: string, requestId?: string): void {
    this.histogram(command).recordTimeout();
    this.inc('timeouts_total');
    this.inc(`timeout:${command}`);
    this.addErrorSample({
      atMs: Date.now() - this.startedAtMs,
      botIndex,
      playerId,
      source: `timeout:${command}`,
      code: 'TIMEOUT',
      message: detail,
      requestId,
    });
  }

  inc(name: string, delta = 1): void {
    this.counters.set(name, (this.counters.get(name) ?? 0) + delta);
  }

  getCounter(name: string): number {
    return this.counters.get(name) ?? 0;
  }

  recordProtocolError(botIndex: number, playerId: string, code: number, message: string, fatal: boolean, requestId: string): void {
    const codeName = errorCodeName(code);
    this.protocolErrorsByCode.set(codeName, (this.protocolErrorsByCode.get(codeName) ?? 0) + 1);
    if (fatal) {
      this.fatalErrorsByCode.set(codeName, (this.fatalErrorsByCode.get(codeName) ?? 0) + 1);
      this.inc('protocol_fatal_errors');
    }
    this.inc('protocol_errors_total');
    this.commandFailures.set(`protocol:${codeName}`, (this.commandFailures.get(`protocol:${codeName}`) ?? 0) + 1);
    this.addErrorSample({
      atMs: Date.now() - this.startedAtMs,
      botIndex,
      playerId,
      source: 'ws.Error',
      code: codeName,
      message,
      requestId,
      fatal,
    });
  }

  recordCommandFailure(command: string, code: number | string, message: string, botIndex: number, playerId: string, requestId?: string, expected = false): void {
    const codeName = typeof code === 'number' ? errorCodeName(code) : code;
    const key = `${command}:${codeName}`;
    if (expected) {
      this.businessRejections.set(key, (this.businessRejections.get(key) ?? 0) + 1);
      this.inc('business_rejections_total');
      return;
    }
    this.histogram(command).recordError();
    this.commandFailures.set(key, (this.commandFailures.get(key) ?? 0) + 1);
    this.inc('command_failures_total');
    this.addErrorSample({
      atMs: Date.now() - this.startedAtMs,
      botIndex,
      playerId,
      source: command,
      code: codeName,
      message,
      requestId,
    });
  }

  recordHttpStatus(endpoint: string, status: number): void {
    const key = String(status);
    this.httpStatusCounts.set(key, (this.httpStatusCounts.get(key) ?? 0) + 1);
    if (status >= 500) this.inc('http_5xx');
    if (status === 429) this.inc('http_429');
    if (status === 401 || status === 403) this.inc('http_auth_failures');
  }

  recordInbound(type: number, payloadBytes: number, frameBytes = 0): void {
    const name = messageTypeName(type);
    this.inboundMessageCounts.set(name, (this.inboundMessageCounts.get(name) ?? 0) + 1);
    this.inboundBytesByType.set(name, (this.inboundBytesByType.get(name) ?? 0) + payloadBytes);
    this.wsInPayloadBytes += payloadBytes;
    this.wsInFrameBytes += frameBytes;
    if (this.steadyStarted) this.steadyWsInPayloadBytes += payloadBytes;
    if (type === 15) {
      this.chunkInPayloadBytes += payloadBytes;
      if (this.steadyStarted) this.steadyChunkInPayloadBytes += payloadBytes;
    }
  }

  recordOutbound(type: number, payloadBytes: number, frameBytes: number): void {
    const name = messageTypeName(type);
    this.outboundMessageCounts.set(name, (this.outboundMessageCounts.get(name) ?? 0) + 1);
    this.wsOutPayloadBytes += payloadBytes;
    this.wsOutFrameBytes += frameBytes;
    if (this.steadyStarted) this.steadyWsOutPayloadBytes += payloadBytes;
  }

  addErrorSample(sample: ErrorSample): void {
    this.sampleCounter += 1;
    const signature = `${sample.source}|${sample.code}|${sample.message.slice(0, 100)}`;
    const count = (this.seenErrorSignatures.get(signature) ?? 0) + 1;
    this.seenErrorSignatures.set(signature, count);
    if (count > 5 && this.errorSamples.length >= 50) {
      return;
    }
    if (this.errorSamples.length < this.maxErrorSamples) {
      this.errorSamples.push(sample);
    }
  }

  sampleEventLoopLag(): void {
    const now = process.hrtime.bigint();
    const elapsedMs = Number(now - this.lastLagCheck) / 1e6;
    this.lastLagCheck = now;
    if (elapsedMs > 100) {
      this.eventLoopLag.record(Math.max(0, elapsedMs - 100));
    }
  }

  commandReports(steadyOnly = false): CommandReport[] {
    const reports: CommandReport[] = [];
    const source = steadyOnly ? this.steadyCommandLatencies : this.commandLatencies;
    for (const [command, histogram] of source) {
      const snap = histogram.snapshot();
      const attempts = snap.count + snap.errors + snap.timeouts;
      reports.push({
        command,
        ...snap,
        totalAttempts: attempts,
        failureRate: attempts > 0 ? (snap.errors + snap.timeouts) / attempts : 0,
      });
    }
    reports.sort((a, b) => a.command.localeCompare(b.command));
    return reports;
  }

  elapsedSec(): number {
    return Number(process.hrtime.bigint() - this.startedAtHr) / 1e9;
  }

  snapshotCounters(): Record<string, number> {
    return Object.fromEntries([...this.counters.entries()].sort(([a], [b]) => a.localeCompare(b)));
  }
}
