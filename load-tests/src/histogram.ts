export interface HistogramSnapshot {
  count: number;
  errors: number;
  timeouts: number;
  sumMs: number;
  minMs: number;
  maxMs: number;
  meanMs: number;
  p50Ms: number;
  p95Ms: number;
  p99Ms: number;
  p999Ms: number;
}

const BUCKET_BOUNDS_MS: number[] = (() => {
  const bounds: number[] = [];
  for (let v = 0.25; v <= 20.0001; v += 0.25) bounds.push(Number(v.toFixed(2)));
  for (let v = 21; v <= 100; v += 1) bounds.push(v);
  for (let v = 105; v <= 500; v += 5) bounds.push(v);
  for (let v = 550; v <= 2000; v += 50) bounds.push(v);
  for (let v = 2500; v <= 10000; v += 500) bounds.push(v);
  for (let v = 15000; v <= 120000; v += 5000) bounds.push(v);
  bounds.push(Number.POSITIVE_INFINITY);
  return bounds;
})();

const OVERFLOW_INDEX = BUCKET_BOUNDS_MS.length - 1;

export class LatencyHistogram {
  private readonly buckets = new BigUint64Array(BUCKET_BOUNDS_MS.length);
  private readonly reservoir: number[] = [];
  private readonly reservoirCap: number;
  private reservoirSeen = 0;
  private randState: number;

  count = 0;
  errors = 0;
  timeouts = 0;
  sumMs = 0;
  minMs = Number.POSITIVE_INFINITY;
  maxMs = 0;

  constructor(reservoirCap = 2048, seed = 0x9e3779b9) {
    this.reservoirCap = reservoirCap;
    this.randState = seed >>> 0 || 1;
  }

  private nextRandom(): number {
    let x = this.randState;
    x ^= x << 13;
    x ^= x >>> 17;
    x ^= x << 5;
    this.randState = x >>> 0;
    return this.randState / 0x1_0000_0000;
  }

  record(latencyMs: number): void {
    if (!Number.isFinite(latencyMs) || latencyMs < 0) {
      return;
    }
    this.count += 1;
    this.sumMs += latencyMs;
    if (latencyMs < this.minMs) this.minMs = latencyMs;
    if (latencyMs > this.maxMs) this.maxMs = latencyMs;

    let lo = 0;
    let hi = OVERFLOW_INDEX;
    while (lo < hi) {
      const mid = (lo + hi) >>> 1;
      if (latencyMs <= BUCKET_BOUNDS_MS[mid]) {
        hi = mid;
      } else {
        lo = mid + 1;
      }
    }
    this.buckets[lo] += 1n;

    this.reservoirSeen += 1;
    if (this.reservoir.length < this.reservoirCap) {
      this.reservoir.push(latencyMs);
    } else {
      const idx = Math.floor(this.nextRandom() * this.reservoirSeen);
      if (idx < this.reservoirCap) {
        this.reservoir[idx] = latencyMs;
      }
    }
  }

  recordError(): void {
    this.errors += 1;
  }

  recordTimeout(): void {
    this.timeouts += 1;
  }

  private bucketQuantile(q: number): number {
    if (this.count === 0) return 0;
    const target = Math.max(1, Math.ceil(q * this.count));
    let cumulative = 0;
    for (let i = 0; i < BUCKET_BOUNDS_MS.length; i += 1) {
      cumulative += Number(this.buckets[i]);
      if (cumulative >= target) {
        return BUCKET_BOUNDS_MS[i];
      }
    }
    return this.maxMs;
  }

  private reservoirQuantile(q: number): number {
    if (this.reservoir.length === 0) return 0;
    const sorted = [...this.reservoir].sort((a, b) => a - b);
    const idx = Math.min(sorted.length - 1, Math.max(0, Math.ceil(q * sorted.length) - 1));
    return sorted[idx];
  }

  snapshot(): HistogramSnapshot {
    const useExact = this.count > 0 && this.reservoirSeen <= this.reservoirCap;
    return {
      count: this.count,
      errors: this.errors,
      timeouts: this.timeouts,
      sumMs: this.sumMs,
      minMs: this.count > 0 ? this.minMs : 0,
      maxMs: this.maxMs,
      meanMs: this.count > 0 ? this.sumMs / this.count : 0,
      p50Ms: useExact ? this.reservoirQuantile(0.5) : this.bucketQuantile(0.5),
      p95Ms: useExact ? this.reservoirQuantile(0.95) : this.bucketQuantile(0.95),
      p99Ms: useExact ? this.reservoirQuantile(0.99) : this.bucketQuantile(0.99),
      p999Ms: useExact ? this.reservoirQuantile(0.999) : this.bucketQuantile(0.999),
    };
  }

  mergeFrom(other: LatencyHistogram): void {
    this.count += other.count;
    this.errors += other.errors;
    this.timeouts += other.timeouts;
    this.sumMs += other.sumMs;
    if (other.count > 0) {
      this.minMs = Math.min(this.minMs, other.minMs);
      this.maxMs = Math.max(this.maxMs, other.maxMs);
    }
    for (let i = 0; i < this.buckets.length; i += 1) {
      this.buckets[i] += other.buckets[i];
    }
    for (const sample of other.reservoir) {
      if (this.reservoir.length < this.reservoirCap) {
        this.reservoir.push(sample);
      } else {
        break;
      }
    }
    this.reservoirSeen += other.reservoirSeen;
  }
}

export function quantileFromSorted(sorted: number[], q: number): number {
  if (sorted.length === 0) return 0;
  const idx = Math.min(sorted.length - 1, Math.max(0, Math.ceil(q * sorted.length) - 1));
  return sorted[idx];
}

export function summarizeValues(values: number[]): { count: number; mean: number; min: number; max: number; p50: number; p95: number; p99: number } {
  if (values.length === 0) {
    return { count: 0, mean: 0, min: 0, max: 0, p50: 0, p95: 0, p99: 0 };
  }
  const sorted = [...values].sort((a, b) => a - b);
  const sum = sorted.reduce((acc, v) => acc + v, 0);
  return {
    count: sorted.length,
    mean: sum / sorted.length,
    min: sorted[0],
    max: sorted[sorted.length - 1],
    p50: quantileFromSorted(sorted, 0.5),
    p95: quantileFromSorted(sorted, 0.95),
    p99: quantileFromSorted(sorted, 0.99),
  };
}
