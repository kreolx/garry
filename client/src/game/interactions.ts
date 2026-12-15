import { BARKEEPER_INTERACTION_RANGE_PX } from '../config';
import { InteriorDescriptor } from '../generated/game';
import { vec2OrZero, Vec2Like } from './math';

export interface BarInteractionResult {
  canBuy: boolean;
  npcId: string | null;
  label: string;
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
