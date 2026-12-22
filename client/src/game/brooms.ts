export interface BroomSpeedDefinition {
  itemId: string;
  priceGalleons: number;
  speedMultiplier: number;
}

export const DEFAULT_BROOM_SPEED_MULTIPLIER = 1.5;

export const BROOM_SPEED_DEFINITIONS: readonly BroomSpeedDefinition[] = Object.freeze([
  Object.freeze({ itemId: 'broom_oak', priceGalleons: 40, speedMultiplier: 1.5 }),
  Object.freeze({ itemId: 'broom_frost', priceGalleons: 75, speedMultiplier: 1.65 }),
  Object.freeze({ itemId: 'broom_emerald', priceGalleons: 100, speedMultiplier: 1.8 }),
  Object.freeze({ itemId: 'broom_nocturne', priceGalleons: 140, speedMultiplier: 2 }),
  Object.freeze({ itemId: 'broom_phoenix', priceGalleons: 200, speedMultiplier: 2.25 }),
]);

const SPEED_MULTIPLIER_BY_NORMALIZED_ID = new Map<string, number>(
  BROOM_SPEED_DEFINITIONS.map((definition) => [
    normalizeBroomKey(definition.itemId),
    definition.speedMultiplier,
  ]),
);

export function getBroomSpeedMultiplier(broomId?: string | null): number {
  if (!broomId) return DEFAULT_BROOM_SPEED_MULTIPLIER;
  return SPEED_MULTIPLIER_BY_NORMALIZED_ID.get(normalizeBroomKey(broomId))
    ?? DEFAULT_BROOM_SPEED_MULTIPLIER;
}

function normalizeBroomKey(value: string): string {
  return value.trim().toLowerCase().replace(/^broom_/, '');
}
