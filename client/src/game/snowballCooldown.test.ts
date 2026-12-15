import { describe, expect, it } from 'vitest';
import { SNOWBALL_COOLDOWN_MS, SnowballCooldown } from './snowballCooldown';

describe('SnowballCooldown', () => {
  it('enforces at least 550ms between throws even when called every animation frame', () => {
    const cooldown = new SnowballCooldown();
    expect(SNOWBALL_COOLDOWN_MS).toBeGreaterThanOrEqual(550);
    expect(cooldown.tryAcquire(1_000)).toBe(true);

    let accepted = 0;
    for (let frame = 1; frame <= 60; frame += 1) {
      if (cooldown.tryAcquire(1_000 + frame * (1000 / 120))) accepted += 1;
    }
    expect(accepted).toBe(0);
    expect(cooldown.tryAcquire(1_549)).toBe(false);
    expect(cooldown.tryAcquire(1_550)).toBe(true);
    expect(cooldown.remainingMs(1_550)).toBe(550);
  });

  it('allows at most 2 throws per second during a 5-second hold', () => {
    const cooldown = new SnowballCooldown();
    let throws = 0;
    for (let ms = 0; ms < 5_000; ms += 8) {
      if (cooldown.tryAcquire(ms)) throws += 1;
    }
    expect(throws).toBeLessThanOrEqual(10);
    expect(throws).toBeGreaterThanOrEqual(8);
  });

  it('backs off further when the server rejects with a cooldown error', () => {
    const cooldown = new SnowballCooldown();
    expect(cooldown.tryAcquire(0)).toBe(true);
    cooldown.notifyServerRejected(540);
    expect(cooldown.canThrow(550)).toBe(false);
    expect(cooldown.canThrow(1_089)).toBe(false);
    expect(cooldown.tryAcquire(1_090)).toBe(true);
  });

  it('resets cleanly on world/session reset', () => {
    const cooldown = new SnowballCooldown();
    cooldown.tryAcquire(100);
    cooldown.reset();
    expect(cooldown.tryAcquire(101)).toBe(true);
  });
});
