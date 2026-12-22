import type { PlayerState } from '../generated/game';

export function isDownedPlayerState(
  state: Pick<PlayerState, 'healthCurrent' | 'healthMax'> | null | undefined,
): boolean {
  if (!state) return false;
  const { healthCurrent, healthMax } = state;
  if (!Number.isFinite(healthMax) || !Number.isFinite(healthCurrent)) return false;
  if (healthMax <= 0) return false;
  return healthCurrent <= 0;
}
