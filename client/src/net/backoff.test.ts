import { describe, expect, it } from 'vitest';
import { BASE_RECONNECT_DELAY_MS, computeReconnectDelayMs, MAX_RECONNECT_DELAY_MS } from './backoff';

describe('computeReconnectDelayMs', () => {
  it('grows exponentially and caps at 15s with jitter bounds', () => {
    expect(computeReconnectDelayMs(0, () => 0)).toBe(Math.round(BASE_RECONNECT_DELAY_MS * 0.8));
    expect(computeReconnectDelayMs(1, () => 0)).toBe(Math.round(BASE_RECONNECT_DELAY_MS * 2 * 0.8));
    expect(computeReconnectDelayMs(3, () => 1)).toBe(Math.round(BASE_RECONNECT_DELAY_MS * 8 * 1.2));
    expect(computeReconnectDelayMs(20, () => 1)).toBe(Math.round(MAX_RECONNECT_DELAY_MS * 1.2));
    expect(computeReconnectDelayMs(-5, () => 0.5)).toBe(BASE_RECONNECT_DELAY_MS);
  });
});
