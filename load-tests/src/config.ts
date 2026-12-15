import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

export type LoadMode = 'self-test' | 'short' | 'stress' | 'soak' | 'capacity' | 'custom';

export interface RangeSec {
  min: number;
  max: number;
}

export interface LoadConfig {
  mode: LoadMode;
  serverUrl: string;
  metricsUrl: string;
  districts: number;
  playersPerDistrict: number;
  durationSec: number;
  rampSec: number;
  inputHz: number;
  seed: number;
  requestTimeoutMs: number;
  handshakeTimeoutMs: number;
  maxEnvelopeBytes: number;
  expectedSnapshotRateHz: number;
  districtGridColumns: number;

  enableMovement: boolean;
  enableChunks: boolean;
  enableSnowballs: boolean;
  enableClearSnow: boolean;
  enableDoors: boolean;
  enableInteractions: boolean;
  enableEconomy: boolean;
  enableMiniGames: boolean;
  enableReconnect: boolean;
  reconnectSampleRate: number;
  mockPaymentSampleRate: number;
  handoffSampleRate: number;
  snowballIntervalSec: RangeSec;
  clearSnowIntervalSec: RangeSec;
  doorIntervalSec: RangeSec;
  purchaseIntervalSec: RangeSec;
  miniGameIntervalSec: RangeSec;
  chunkRefreshSec: number;

  runCapacityChecks: boolean;
  capacityPlayerLimit: number;
  capacityCooldownSec: number;

  serverPid?: number;
  serverProcessMatch: string;
  dockerContainer?: string;
  metricsIntervalSec: number;
  checkpointIntervalSec: number;
  soakMinDurationSec: number;
  allowShortSoak: boolean;

  targetP95Ms: number;
  targetP99Ms: number;
  targetTickP95Ms: number;
  targetTickP99Ms: number;
  targetOutboundBytesPerSec: number;

  reportDir: string;
  runId: string;
  serverLaunchMode: 'external' | 'single-ip-load-profile';
  serverConfigOverrides: Record<string, string>;
}

export const DEFAULT_CAPACITY = 50;

export function defaultConfig(mode: LoadMode = 'custom'): LoadConfig {
  const presets: Record<Exclude<LoadMode, 'custom'>, Partial<LoadConfig>> = {
    'self-test': {
      districts: 2,
      playersPerDistrict: 4,
      durationSec: 30,
      rampSec: 4,
      inputHz: 10,
      reconnectSampleRate: 0.25,
      mockPaymentSampleRate: 0.5,
      handoffSampleRate: 0,
      snowballIntervalSec: { min: 1.5, max: 3.0 },
      clearSnowIntervalSec: { min: 4, max: 8 },
      doorIntervalSec: { min: 4, max: 8 },
      purchaseIntervalSec: { min: 5, max: 9 },
      miniGameIntervalSec: { min: 3, max: 6 },
      runCapacityChecks: true,
    },
    short: {
      districts: 4,
      playersPerDistrict: 10,
      durationSec: 45,
      rampSec: 15,
      inputHz: 15,
      runCapacityChecks: true,
    },
    stress: {
      districts: 20,
      playersPerDistrict: 50,
      durationSec: 90,
      rampSec: 30,
      inputHz: 15,
      runCapacityChecks: true,
    },
    soak: {
      districts: 20,
      playersPerDistrict: 50,
      durationSec: 3600,
      rampSec: 60,
      inputHz: 15,
      runCapacityChecks: true,
      mockPaymentSampleRate: 0.01,
    },
    capacity: {
      districts: 1,
      playersPerDistrict: 0,
      durationSec: 5,
      rampSec: 0,
      runCapacityChecks: true,
    },
  };

  const preset = mode === 'custom' ? {} : presets[mode];
  const base: LoadConfig = {
    mode,
    serverUrl: 'http://localhost:8080',
    metricsUrl: '',
    districts: 20,
    playersPerDistrict: 50,
    durationSec: 60,
    rampSec: 15,
    inputHz: 15,
    seed: 20261214,
    requestTimeoutMs: 10_000,
    handshakeTimeoutMs: 12_000,
    maxEnvelopeBytes: 16 * 1024,
    expectedSnapshotRateHz: 10,
    districtGridColumns: 5,

    enableMovement: true,
    enableChunks: true,
    enableSnowballs: true,
    enableClearSnow: true,
    enableDoors: true,
    enableInteractions: true,
    enableEconomy: true,
    enableMiniGames: true,
    enableReconnect: true,
    reconnectSampleRate: 0.02,
    mockPaymentSampleRate: 0.02,
    handoffSampleRate: 0.01,
    snowballIntervalSec: { min: 1.5, max: 4.5 },
    clearSnowIntervalSec: { min: 12, max: 30 },
    doorIntervalSec: { min: 20, max: 50 },
    purchaseIntervalSec: { min: 25, max: 60 },
    miniGameIntervalSec: { min: 20, max: 50 },
    chunkRefreshSec: 30,

    runCapacityChecks: false,
    capacityPlayerLimit: DEFAULT_CAPACITY,
    capacityCooldownSec: 5,

    serverProcessMatch: 'Hogsmeade.Server',
    metricsIntervalSec: 5,
    checkpointIntervalSec: 60,
    soakMinDurationSec: 3600,
    allowShortSoak: false,

    targetP95Ms: 25,
    targetP99Ms: 50,
    targetTickP95Ms: 25,
    targetTickP99Ms: 50,
    targetOutboundBytesPerSec: 25 * 1024,

    reportDir: path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', 'reports'),
    runId: '',
    serverLaunchMode: 'external',
    serverConfigOverrides: {},
  };

  const merged = { ...base, ...preset, mode };
  merged.metricsUrl = `${merged.serverUrl.replace(/\/$/, '')}/metrics`;
  return merged;
}

export function totalBots(config: LoadConfig): number {
  return config.districts * config.playersPerDistrict;
}

export function districtIdForIndex(config: LoadConfig, index: number): string {
  const cols = Math.max(1, config.districtGridColumns);
  const dx = index % cols;
  const dy = Math.floor(index / cols);
  return `d_${dx}_${dy}`;
}

export function validateConfig(config: LoadConfig): void {
  if (!Number.isInteger(config.districts) || config.districts < 0) {
    throw new Error('districts must be a non-negative integer');
  }
  if (!Number.isInteger(config.playersPerDistrict) || config.playersPerDistrict < 0) {
    throw new Error('playersPerDistrict must be a non-negative integer');
  }
  if (totalBots(config) === 0 && !config.runCapacityChecks) {
    throw new Error('total bots is 0 and capacity checks are disabled; nothing to run');
  }
  if (!(config.durationSec > 0)) {
    throw new Error('durationSec must be > 0');
  }
  if (config.rampSec < 0 || config.rampSec > config.durationSec) {
    throw new Error('rampSec must be within [0, durationSec]');
  }
  if (!(config.inputHz > 0 && config.inputHz <= 30)) {
    throw new Error('inputHz must be in (0, 30] to respect the server 30 Hz input limit');
  }
  if (config.mode === 'soak' && config.durationSec < config.soakMinDurationSec && !config.allowShortSoak) {
    throw new Error(
      `Soak mode requires durationSec >= ${config.soakMinDurationSec}s (got ${config.durationSec}s). ` +
      'Pass --duration 3600 or higher, or --allow-short-soak only for pipeline debugging.',
    );
  }
}

export function describeMachine(): Record<string, unknown> {
  const cpus = os.cpus();
  return {
    hostname: os.hostname(),
    osType: os.type(),
    osPlatform: process.platform,
    osRelease: os.release(),
    osArch: os.arch(),
    cpuModel: cpus[0]?.model ?? 'unknown',
    cpuCoresLogical: cpus.length,
    cpuSpeedMHz: cpus[0]?.speed ?? 0,
    totalMemoryBytes: os.totalmem(),
    nodeVersion: process.version,
    pid: process.pid,
  };
}
