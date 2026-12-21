import { Direction, NpcGender, type NpcDescriptor } from '../generated/game';
import { VILLAGE_SPAWN } from './worldTopology';

export const TUTORIAL_DONE_FLAG = 'hogsmeade.tutorialDone';
export const HINTS_SEEN_FLAG = 'hogsmeade.hintsSeen';

export const GUIDE_ROLE = 'guide';

export interface TutorialStep {
  title: string;
  text: string;
}

export const TUTORIAL_STEPS: readonly TutorialStep[] = [
  {
    title: 'Учителя и заклинания',
    text: 'В Хогсмиде живут профессора, у которых можно выучить новые заклинания. Загляните к ним — и ваша волшебная книга пополнится боевыми и лечебными чарами.',
  },
  {
    title: 'Лавки и таверны',
    text: 'В лавках и тавернах есть всё, что нужно юному волшебнику: палочки, мётлы, зелья и сливочное пиво. Поговорите с торговцами и хозяевами таверн — они покажут свои товары.',
  },
  {
    title: 'Чарованный лес',
    text: 'В лесу водятся страшные твари, и без подготовки туда лучше не ходить. Но именно с них выпадают редкие трофеи, а за победу над ними начисляется рейтинг в школе.',
  },
  {
    title: 'Дуэли',
    text: 'Другого волшебника можно вызвать на дуэль и проверить, кто сильнее. Победитель зарабатывает галлеоны и повышает свой рейтинг в школе.',
  },
];

export const GUIDE_NPC: NpcDescriptor = {
  npcId: 'npc_tutorial_guide',
  displayName: 'Староста Хогсмида',
  role: GUIDE_ROLE,
  dialogueId: 'dlg_tutorial_guide',
  facing: Direction.DOWN,
  gender: NpcGender.MALE,
  position: { x: VILLAGE_SPAWN.x + 96, y: VILLAGE_SPAWN.y + 64 },
};

export function isTutorialDone(): boolean {
  try {
    return globalThis.localStorage?.getItem(TUTORIAL_DONE_FLAG) === '1';
  } catch {
    return false;
  }
}

export function markTutorialDone(): void {
  try {
    globalThis.localStorage?.setItem(TUTORIAL_DONE_FLAG, '1');
  } catch {
    // Storage may be unavailable (private mode, disabled cookies); ignore.
  }
}

export function areHintsSeen(): boolean {
  try {
    return globalThis.localStorage?.getItem(HINTS_SEEN_FLAG) === '1';
  } catch {
    return false;
  }
}

export function markHintsSeen(): void {
  try {
    globalThis.localStorage?.setItem(HINTS_SEEN_FLAG, '1');
  } catch {
    // Storage may be unavailable (private mode, disabled cookies); ignore.
  }
}
