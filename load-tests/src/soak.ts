export interface SoakCheckpoint {
  minute: number;
  atMs: number;
  elapsedSec: number;
  connectedPlayers: number;
  joinedPlayers: number;
  serverWorkingSetMiB: number;
  serverPrivateMiB: number;
  serverCpuPercentMachine: number;
  serverProcessCount: number;
  botRssMiB: number;
  botHeapUsedMiB: number;
  botExternalMiB: number;
  botArrayBuffersMiB: number;
  botPendingRequests: number;
  botPendingInputs: number;
  botEventLoopLagP95Ms: number;
  missedTicksServerTotal: number;
  missedTicksServerDelta: number;
  tickDurationServerP95Ms: number;
  snapshotMissedTicksObservedTotal: number;
  errorsTotal: number;
  timeoutsTotal: number;
  balanceMismatchesTotal: number;
  outboundBytesPerPlayerSec: number;
  inboundBytesPerPlayerSec: number;
}

export interface TrendAnalysis {
  metric: string;
  unit: string;
  samples: number;
  firstValue: number;
  lastValue: number;
  minValue: number;
  maxValue: number;
  slopePerMinute: number;
  slopePerHour: number;
  r2: number;
  classification: 'stable_or_bounded' | 'gradual_growth_watch' | 'unbounded_growth_suspected' | 'insufficient_data';
  reason: string;
}

export interface SoakAnalysis {
  enabled: boolean;
  durationSec: number;
  checkpointIntervalSec: number;
  totalCheckpoints: number;
  warmupMinutesSkipped: number;
  trends: TrendAnalysis[];
  summary: string;
}

export function linearRegression(xs: number[], ys: number[]): { slope: number; intercept: number; r2: number } {
  const n = Math.min(xs.length, ys.length);
  if (n < 2) return { slope: 0, intercept: ys[0] ?? 0, r2: 0 };
  let sumX = 0;
  let sumY = 0;
  for (let i = 0; i < n; i += 1) {
    sumX += xs[i];
    sumY += ys[i];
  }
  const meanX = sumX / n;
  const meanY = sumY / n;
  let sxx = 0;
  let sxy = 0;
  let syy = 0;
  for (let i = 0; i < n; i += 1) {
    const dx = xs[i] - meanX;
    const dy = ys[i] - meanY;
    sxx += dx * dx;
    sxy += dx * dy;
    syy += dy * dy;
  }
  const slope = sxx > 1e-12 ? sxy / sxx : 0;
  const intercept = meanY - slope * meanX;
  const r2 = sxx > 1e-12 && syy > 1e-12 ? (sxy * sxy) / (sxx * syy) : 0;
  return { slope, intercept, r2 };
}

function classifyMemory(metric: string, points: Array<{ tMin: number; value: number }>, growthThresholdMiBPerHour: number): TrendAnalysis {
  const values = points.map((p) => p.value);
  const first = values[0] ?? 0;
  const last = values[values.length - 1] ?? 0;
  if (points.length < 5) {
    return {
      metric,
      unit: 'MiB',
      samples: points.length,
      firstValue: first,
      lastValue: last,
      minValue: Math.min(...values, 0),
      maxValue: Math.max(...values, 0),
      slopePerMinute: 0,
      slopePerHour: 0,
      r2: 0,
      classification: 'insufficient_data',
      reason: `Need >=5 post-warmup checkpoints for trend analysis, got ${points.length}`,
    };
  }
  const reg = linearRegression(points.map((p) => p.tMin), values);
  const slopePerHour = reg.slope * 60;
  const relativeGrowth = first > 0 ? (last - first) / first : 0;
  const maxValue = Math.max(...values);
  const minValue = Math.min(...values);

  let classification: TrendAnalysis['classification'] = 'stable_or_bounded';
  let reason = `Slope ${slopePerHour.toFixed(2)} MiB/h (R²=${reg.r2.toFixed(2)}), Δ=${(last - first).toFixed(1)} MiB`;
  if (slopePerHour > growthThresholdMiBPerHour && reg.r2 >= 0.6 && relativeGrowth > 0.10) {
    classification = 'unbounded_growth_suspected';
    reason = `Consistent linear growth: +${slopePerHour.toFixed(2)} MiB/h (R²=${reg.r2.toFixed(2)}), +${(relativeGrowth * 100).toFixed(1)}% over window`;
  } else if (slopePerHour > growthThresholdMiBPerHour * 0.2 && reg.r2 >= 0.4 && relativeGrowth > 0.05) {
    classification = 'gradual_growth_watch';
    reason = `Moderate upward trend: +${slopePerHour.toFixed(2)} MiB/h (R²=${reg.r2.toFixed(2)}), +${(relativeGrowth * 100).toFixed(1)}% over window`;
  } else if (maxValue - minValue <= Math.max(16, first * 0.08)) {
    reason = `Plateau/bounded: range ${(maxValue - minValue).toFixed(1)} MiB, slope ${slopePerHour.toFixed(2)} MiB/h (R²=${reg.r2.toFixed(2)})`;
  }

  return {
    metric,
    unit: 'MiB',
    samples: points.length,
    firstValue: first,
    lastValue: last,
    minValue,
    maxValue,
    slopePerMinute: reg.slope,
    slopePerHour,
    r2: reg.r2,
    classification,
    reason,
  };
}

export function analyzeSoak(checkpoints: SoakCheckpoint[], warmupMinutes = 2): SoakAnalysis {
  const lastMinute = checkpoints[checkpoints.length - 1]?.minute ?? 0;
  const intervalSec = checkpoints.length >= 2 ? checkpoints[1].elapsedSec - checkpoints[0].elapsedSec : 60;
  const post = checkpoints.filter((c) => c.minute >= warmupMinutes);
  const durationSec = checkpoints[checkpoints.length - 1]?.elapsedSec ?? 0;

  if (checkpoints.length === 0) {
    return {
      enabled: false,
      durationSec,
      checkpointIntervalSec: intervalSec,
      totalCheckpoints: 0,
      warmupMinutesSkipped: warmupMinutes,
      trends: [],
      summary: 'No checkpoints recorded',
    };
  }

  const toPoints = (pick: (c: SoakCheckpoint) => number): Array<{ tMin: number; value: number }> =>
    post.map((c) => ({ tMin: c.elapsedSec / 60, value: pick(c) }));

  const trends: TrendAnalysis[] = [
    classifyMemory('server.working_set', toPoints((c) => c.serverWorkingSetMiB), 5),
    classifyMemory('server.private_memory', toPoints((c) => c.serverPrivateMiB), 5),
    classifyMemory('bot.heap_used', toPoints((c) => c.botHeapUsedMiB), 20),
    classifyMemory('bot.rss', toPoints((c) => c.botRssMiB), 30),
  ];

  const pendingPoints = toPoints((c) => c.botPendingRequests);
  if (pendingPoints.length >= 5) {
    const reg = linearRegression(pendingPoints.map((p) => p.tMin), pendingPoints.map((p) => p.value));
    const last = pendingPoints[pendingPoints.length - 1].value;
    const max = Math.max(...pendingPoints.map((p) => p.value));
    const queueGrowth = reg.slope > 2 && reg.r2 >= 0.6 && last > 50;
    trends.push({
      metric: 'bot.pending_requests',
      unit: 'requests',
      samples: pendingPoints.length,
      firstValue: pendingPoints[0].value,
      lastValue: last,
      minValue: Math.min(...pendingPoints.map((p) => p.value)),
      maxValue: max,
      slopePerMinute: reg.slope,
      slopePerHour: reg.slope * 60,
      r2: reg.r2,
      classification: queueGrowth ? 'unbounded_growth_suspected' : 'stable_or_bounded',
      reason: queueGrowth
        ? `Pending request queue growing +${reg.slope.toFixed(2)}/min (R²=${reg.r2.toFixed(2)})`
        : `Pending requests bounded (max=${max}, slope=${reg.slope.toFixed(2)}/min)`,
    });
  }

  const missedDelta = post.length > 0 ? post[post.length - 1].missedTicksServerTotal - post[0].missedTicksServerTotal : 0;
  const unbounded = trends.filter((t) => t.classification === 'unbounded_growth_suspected').map((t) => t.metric);
  const watch = trends.filter((t) => t.classification === 'gradual_growth_watch').map((t) => t.metric);

  let summary: string;
  if (lastMinute < warmupMinutes + 3) {
    summary = `Short run (${lastMinute} min): trend detection requires a longer soak (>=30 min recommended, >=60 min standard). Missed server ticks in window: ${missedDelta}.`;
  } else if (unbounded.length > 0) {
    summary = `UNBOUNDED GROWTH SUSPECTED in: ${unbounded.join(', ')}. Missed server ticks in window: ${missedDelta}.`;
  } else if (watch.length > 0) {
    summary = `Gradual growth watch: ${watch.join(', ')}. Missed server ticks in window: ${missedDelta}.`;
  } else {
    summary = `Memory and queues stable/bounded across ${post.length} post-warmup checkpoints. Missed server ticks in window: ${missedDelta}.`;
  }

  return {
    enabled: true,
    durationSec,
    checkpointIntervalSec: intervalSec,
    totalCheckpoints: checkpoints.length,
    warmupMinutesSkipped: warmupMinutes,
    trends,
    summary,
  };
}
