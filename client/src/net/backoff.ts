export const MAX_RECONNECT_DELAY_MS = 15_000;
export const BASE_RECONNECT_DELAY_MS = 600;

export function computeReconnectDelayMs(attempt: number, random: () => number = Math.random): number {
  const safeAttempt = Number.isFinite(attempt) ? Math.max(0, Math.floor(attempt)) : 0;
  const exponential = Math.min(MAX_RECONNECT_DELAY_MS, BASE_RECONNECT_DELAY_MS * 2 ** Math.min(safeAttempt, 5));
  const jitter = 0.8 + Math.min(1, Math.max(0, random())) * 0.4;
  return Math.round(exponential * jitter);
}
