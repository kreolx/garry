import { SNOWBALL_COOLDOWN_MS } from '../config';

export { SNOWBALL_COOLDOWN_MS };
export const SNOWBALL_CLICK_BUFFER_MS = 250;

export class SnowballCooldown {
  private readonly cooldownMs: number;
  private nextAllowedAtMs = Number.NEGATIVE_INFINITY;

  constructor(cooldownMs = SNOWBALL_COOLDOWN_MS) {
    this.cooldownMs = Math.max(SNOWBALL_COOLDOWN_MS, cooldownMs);
  }

  get intervalMs(): number {
    return this.cooldownMs;
  }

  canThrow(nowMs: number): boolean {
    return Number.isFinite(nowMs) && nowMs >= this.nextAllowedAtMs;
  }

  tryAcquire(nowMs: number): boolean {
    if (!this.canThrow(nowMs)) {
      return false;
    }
    this.nextAllowedAtMs = nowMs + this.cooldownMs;
    return true;
  }

  notifyServerRejected(nowMs: number): void {
    if (!Number.isFinite(nowMs)) return;
    this.nextAllowedAtMs = Math.max(this.nextAllowedAtMs, nowMs + this.cooldownMs);
  }

  remainingMs(nowMs: number): number {
    if (!Number.isFinite(nowMs)) return this.cooldownMs;
    return Math.max(0, Math.ceil(this.nextAllowedAtMs - nowMs));
  }

  reset(): void {
    this.nextAllowedAtMs = Number.NEGATIVE_INFINITY;
  }
}
