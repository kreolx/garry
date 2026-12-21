import { describe, expect, it } from 'vitest';
import { existsSync, readFileSync } from 'node:fs';
import path from 'node:path';
import { Direction, NpcGender } from '../generated/game';
import { HERO_DIRECTIONS } from './hero';
import {
  NPC_MODELS,
  NPC_MODELS_FEMALE,
  NPC_MODELS_MALE,
  npcAssetPath,
  npcDirection,
  npcModelForId,
  npcModelTextureKey,
  npcTextureKey,
} from './npcs';

describe('NPC models', () => {
  it('provides ten distinct professor models', () => {
    expect(NPC_MODELS).toHaveLength(10);
    expect(new Set(NPC_MODELS).size).toBe(10);
  });

  it('assigns a stable model to each NPC independently of its role', () => {
    const first = npcModelForId('teacher-charms');
    expect(npcModelForId('teacher-charms')).toBe(first);
    expect(npcTextureKey('teacher-charms', 'left')).toBe(npcModelTextureKey(first, 'left'));
    const assigned = new Set(Array.from({ length: 100 }, (_, index) => npcModelForId(`npc-${index}`)));
    expect(assigned.size).toBeGreaterThan(5);
  });

  it('assigns female professor models by teacher dialogue id', () => {
    const femaleTeachers = {
      village_tricks: 'mira-thorn',
      forest_growth: 'rowan-reeve',
      lake_ice: 'aline-frost',
      mountain_echo: 'selene-ash',
      mountain_healing: 'elara-gold',
      castle_transfiguration: 'mira-thorn',
      castle_healing: 'elara-gold',
    } as const;
    for (const [dialogueId, model] of Object.entries(femaleTeachers)) {
      const npcId = `npc_teacher_${dialogueId}_0_0`;
      expect(npcModelForId(npcId, dialogueId)).toBe(model);
      expect(npcTextureKey(npcId, 'down', dialogueId)).toBe(npcModelTextureKey(model, 'down'));
    }
  });

  it('keeps teacher models consistent with the requested gender', () => {
    for (const [dialogueId, model] of Object.entries({
      village_tricks: 'mira-thorn',
      forest_growth: 'rowan-reeve',
      lake_ice: 'aline-frost',
      mountain_echo: 'selene-ash',
      mountain_healing: 'elara-gold',
      castle_transfiguration: 'mira-thorn',
      castle_healing: 'elara-gold',
    })) {
      const npcId = `npc_teacher_${dialogueId}_0_0`;
      expect(npcModelForId(npcId, dialogueId, NpcGender.FEMALE)).toBe(model);
    }
    for (const [dialogueId, model] of Object.entries({
      village_charms: 'cedric-flint',
      village_dueling: 'osric-night',
      forest_creatures: 'bramble-oak',
      forest_combat: 'felix-emerald',
      lake_water: 'martin-snow',
      mountain_wind: 'felix-emerald',
      castle_illusions: 'martin-snow',
    })) {
      const npcId = `npc_teacher_${dialogueId}_0_0`;
      expect(npcModelForId(npcId, dialogueId, NpcGender.MALE)).toBe(model);
    }
  });

  it('picks only female models for female NPCs across a sample of ids', () => {
    for (let index = 0; index < 100; index += 1) {
      const model = npcModelForId(`npc-x-${index}`, undefined, NpcGender.FEMALE);
      expect(NPC_MODELS_FEMALE).toContain(model);
    }
    expect(new Set(Array.from({ length: 100 }, (_, index) => npcModelForId(`npc-x-${index}`, undefined, NpcGender.FEMALE))).size).toBeGreaterThan(1);
  });

  it('picks only male models for male NPCs across a sample of ids', () => {
    for (let index = 0; index < 100; index += 1) {
      const model = npcModelForId(`npc-x-${index}`, undefined, NpcGender.MALE);
      expect(NPC_MODELS_MALE).toContain(model);
    }
    expect(new Set(Array.from({ length: 100 }, (_, index) => npcModelForId(`npc-x-${index}`, undefined, NpcGender.MALE))).size).toBeGreaterThan(1);
  });

  it('uses the generated directional idle sheets', () => {
    expect(npcDirection(Direction.LEFT)).toBe('left');
    expect(npcDirection(Direction.RIGHT)).toBe('right');
    expect(npcDirection(Direction.UP)).toBe('up');
    expect(npcDirection(Direction.DOWN)).toBe('down');
    expect(npcAssetPath('aline-frost', 'down')).toBe('/npc/aline-frost/down/idle.png');
    expect(npcModelTextureKey('aline-frost', 'down')).toBe('npc-aline-frost-down-idle');
  });

  it('ships eight frames in every direction for all ten professors', () => {
    for (const model of NPC_MODELS) {
      for (const direction of HERO_DIRECTIONS) {
        const url = npcAssetPath(model, direction);
        const file = path.resolve('public', url.slice(1));
        expect(existsSync(file), file).toBe(true);
        const png = readFileSync(file);
        expect(png.readUInt32BE(16), file).toBe(96 * 8);
        expect(png.readUInt32BE(20), file).toBe(96);
      }
    }
  });
});
