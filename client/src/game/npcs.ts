import { Direction, NpcGender } from '../generated/game';
import type { HeroDirection } from './hero';

export const NPC_MODELS = [
  'aline-frost',
  'mira-thorn',
  'selene-ash',
  'rowan-reeve',
  'elara-gold',
  'bramble-oak',
  'cedric-flint',
  'osric-night',
  'felix-emerald',
  'martin-snow',
] as const;

export const NPC_MODELS_FEMALE = [
  'aline-frost',
  'mira-thorn',
  'selene-ash',
  'elara-gold',
  'rowan-reeve',
] as const;

export const NPC_MODELS_MALE = [
  'cedric-flint',
  'osric-night',
  'felix-emerald',
  'martin-snow',
  'bramble-oak',
] as const;

export type NpcModel = typeof NPC_MODELS[number];

export const TEACHER_NPC_MODELS: Readonly<Record<string, NpcModel>> = {
  village_charms: 'cedric-flint',
  village_tricks: 'mira-thorn',
  village_dueling: 'osric-night',
  forest_creatures: 'bramble-oak',
  forest_growth: 'rowan-reeve',
  forest_combat: 'felix-emerald',
  lake_ice: 'aline-frost',
  lake_water: 'martin-snow',
  lake_dark: 'osric-night',
  mountain_wind: 'felix-emerald',
  mountain_echo: 'selene-ash',
  mountain_healing: 'elara-gold',
  castle_transfiguration: 'mira-thorn',
  castle_illusions: 'martin-snow',
  castle_healing: 'elara-gold',
};

export function npcModelForId(npcId: string, dialogueId?: string, gender?: NpcGender): NpcModel {
  const teacherModel = dialogueId ? TEACHER_NPC_MODELS[dialogueId] : undefined;
  if (teacherModel) return teacherModel;
  let hash = 0x811c9dc5;
  for (let index = 0; index < npcId.length; index += 1) {
    hash = Math.imul(hash ^ npcId.charCodeAt(index), 0x01000193);
  }
  const pool: readonly NpcModel[] = gender === NpcGender.FEMALE
    ? NPC_MODELS_FEMALE
    : gender === NpcGender.MALE
      ? NPC_MODELS_MALE
      : NPC_MODELS;
  return pool[(hash >>> 0) % pool.length];
}

export function npcDirection(direction: Direction): HeroDirection {
  switch (direction) {
    case Direction.LEFT: return 'left';
    case Direction.RIGHT: return 'right';
    case Direction.UP: return 'up';
    default: return 'down';
  }
}

export function npcModelTextureKey(model: NpcModel, direction: HeroDirection): string {
  return `npc-${model}-${direction}-idle`;
}

export function npcTextureKey(npcId: string, direction: HeroDirection, dialogueId?: string, gender?: NpcGender): string {
  return npcModelTextureKey(npcModelForId(npcId, dialogueId, gender), direction);
}

export function npcAssetPath(model: NpcModel, direction: HeroDirection): string {
  return `/npc/${model}/${direction}/idle.png`;
}
