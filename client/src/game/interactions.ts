import { BARKEEPER_INTERACTION_RANGE_PX } from '../config';
import { InteriorDescriptor } from '../generated/game';
import { vec2OrZero, Vec2Like } from './math';

export interface BarInteractionResult {
  canBuy: boolean;
  npcId: string | null;
  label: string;
}

/**
 * Picks what the interact key acts on: the nearest door, NPC or loot. A duel
 * challenge is only offered when nothing else is in reach, otherwise a player
 * standing nearby would steal the key from the loot under your feet.
 */
export function pickInteractionTarget<T extends { type: string }>(
  candidates: ReadonlyArray<{ target: T; dist: number }>,
): T | null {
  let best: { target: T; dist: number } | null = null;
  for (const candidate of candidates) {
    if (best) {
      const bestIsPlayer = best.target.type === 'player';
      const candidateIsPlayer = candidate.target.type === 'player';
      if (candidateIsPlayer && !bestIsPlayer) continue;
      if (candidateIsPlayer === bestIsPlayer && candidate.dist >= best.dist) continue;
    }
    best = candidate;
  }
  return best?.target ?? null;
}

export function resolveBarInteraction(
  playerPos: Vec2Like,
  interior: Pick<InteriorDescriptor, 'npcs'>,
  rangePx = BARKEEPER_INTERACTION_RANGE_PX,
): BarInteractionResult {
  const server = interior.npcs.find((npc) => npc.role === 'barkeeper' || npc.role === 'shopkeeper');
  if (!server) {
    return { canBuy: false, npcId: null, label: 'Бармен сейчас недоступен' };
  }
  const npcPos = vec2OrZero(server.position);
  const distance = Math.hypot(npcPos.x - playerPos.x, npcPos.y - playerPos.y);
  if (distance <= rangePx) {
    return {
      canBuy: true,
      npcId: server.npcId,
      label: 'Заказать сливочное пиво (5 галлеонов)',
    };
  }
  return {
    canBuy: false,
    npcId: server.npcId,
    label: `Подойдите ближе к ${server.displayName}, чтобы заказать пиво`,
  };
}
