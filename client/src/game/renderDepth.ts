// Mirrors Hogsmeade.Server.Modules.Realtime.SimulationBackgroundService.ClampToWorldBounds.
export const WORLD_Y_BOUND = 1_000_000;

// Maximum absolute offset added to world Y for entities, glows and particles
// (currently snowballs +200, chimney smoke +300, burst particles +500).
export const WORLD_DEPTH_MAX_OFFSET = 1_000;

// Strictly below any world-depth derived from y in [-WORLD_Y_BOUND, WORLD_Y_BOUND].
export const WORLD_GROUND_DEPTH = -10_000_000;

// Above any world entity/particle depth (aim ring, clear tile indicator).
export const WORLD_OVERLAY_DEPTH = 2_000_000;

// Screen-space snowfall above world overlays.
export const WORLD_FLAKE_DEPTH = 2_100_000;

/**
 * Computes a Phaser render depth for a world-space object from its world Y
 * and an optional sorting offset. Preserves y-sorting across the entire map,
 * including negative world coordinates, while staying between
 * WORLD_GROUND_DEPTH and WORLD_OVERLAY_DEPTH.
 */
export function worldDepth(y: number, offset = 0): number {
  return y + offset;
}
