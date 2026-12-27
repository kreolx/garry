import { describe, expect, it } from 'vitest';
import { NpcDescriptor, NpcGender } from '../generated/game';
import { pickInteractionTarget, resolveBarInteraction } from './interactions';

function npc(id: string, role: string, x: number, y: number): NpcDescriptor {
  return { npcId: id, displayName: 'Марта Пенная', role, position: { x, y }, facing: 1, dialogueId: 'dlg', gender: NpcGender.MALE };
}

describe('pickInteractionTarget', () => {
  const player = { target: { type: 'player', id: 'p' }, dist: 5 };
  const loot = { target: { type: 'loot', id: 'l' }, dist: 30 };
  const door = { target: { type: 'door', id: 'd' }, dist: 20 };

  it('prefers loot over a closer player regardless of order', () => {
    expect(pickInteractionTarget([player, loot])?.id).toBe('l');
    expect(pickInteractionTarget([loot, player])?.id).toBe('l');
  });

  it('picks the nearest target among the rest', () => {
    expect(pickInteractionTarget([loot, player, door])?.id).toBe('d');
  });

  it('still offers a duel when only players are nearby', () => {
    const farther = { target: { type: 'player', id: 'p2' }, dist: 9 };
    expect(pickInteractionTarget([farther, player])?.id).toBe('p');
    expect(pickInteractionTarget([])).toBeNull();
  });
});

describe('resolveBarInteraction', () => {
  it('allows buying only within the server 80px NPC interaction range', () => {
    const interior = { npcs: [npc('npc_bar', 'barkeeper', 128, 48)] };
    expect(resolveBarInteraction({ x: 128, y: 128 }, interior).canBuy).toBe(true);
    expect(resolveBarInteraction({ x: 128, y: 127.9 }, interior).canBuy).toBe(true);
    expect(resolveBarInteraction({ x: 128, y: 128.1 }, interior).canBuy).toBe(false);
  });

  it('does not offer a buy action when barkeeper is far or missing', () => {
    const far = resolveBarInteraction({ x: 300, y: 250 }, { npcs: [npc('npc_bar', 'barkeeper', 128, 48)] });
    expect(far.canBuy).toBe(false);
    expect(far.label).toContain('Подойдите ближе');

    const missing = resolveBarInteraction({ x: 128, y: 80 }, { npcs: [npc('npc_patron', 'patron', 128, 80)] });
    expect(missing.canBuy).toBe(false);
    expect(missing.npcId).toBeNull();
  });
});
