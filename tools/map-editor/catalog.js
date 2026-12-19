// Справочник мира и шаблонов для локального редактора карты.
// Модуль не зависит от DOM и может быть проверен через `node --check`.

export const TILE_SIZE = 32;
export const CHUNK_TILES = 128;
export const CHUNK_MIN = -4;
export const CHUNK_MAX = 4;
export const CHUNKS_PER_AXIS = 9;
export const WORLD_CHUNKS = CHUNKS_PER_AXIS * CHUNKS_PER_AXIS;

export const TILE_MIN = CHUNK_MIN * CHUNK_TILES; // -512
export const TILE_MAX = (CHUNK_MAX + 1) * CHUNK_TILES - 1; // 639
export const WORLD_TILES = TILE_MAX - TILE_MIN + 1; // 1152
export const CHUNK_PX = CHUNK_TILES * TILE_SIZE; // 4096

export const ROAD_LOCAL_MIN = 62;
export const ROAD_LOCAL_MAX = 65;
export const ROAD_LOCAL_EXCLUSIVE_MAX = ROAD_LOCAL_MAX + 1; // 66
export const ROAD_WIDTH_TILES = ROAD_LOCAL_EXCLUSIVE_MAX - ROAD_LOCAL_MIN; // 4

export const DECOR_EDGE_MARGIN_PX = 32;
export const DECOR_NEIGHBOR_GAP_PX = 4;

export const ZOOM_MIN = 0.5;
export const ZOOM_MAX = 30;

export const BIOME_VILLAGE = 'v';
export const BIOME_FOREST = 'f';
export const BIOME_CASTLE = 'c';

export const BIOME_LABELS = {
  [BIOME_VILLAGE]: 'Зимний Хогсмид',
  [BIOME_FOREST]: 'Чарованный лес',
  [BIOME_CASTLE]: 'Развалины замка',
};

// Строки соответствуют чанкам y = -4..4, символы — чанкам x = -4..4.
// V — город (3x3 в центре), F — лес, C — развалины замка.
export const CHUNK_LAYOUT_ROWS = [
  'FFFCCCFFF',
  'FFFFCFFFF',
  'FFFCCFFFF',
  'FCFVVVFCF',
  'FCFVVVCFF',
  'FFCVVVFCC',
  'FFFFFFFFF',
  'FFFCCCFFF',
  'FFFCCCFFF',
];

export const BUILDING_FACINGS = ['down', 'up', 'left', 'right'];
export const FACING_LABELS = {
  down: 'Вниз',
  up: 'Вверх',
  left: 'Влево',
  right: 'Вправо',
};

export const DEFAULT_NPC_ROLE = 'villager';
export const NPC_ROLE_LABELS = {
  villager: 'Житель',
  spell_teacher: 'Преподаватель',
  barkeeper: 'Трактирщик',
  shopkeeper: 'Продавец',
  patron: 'Посетитель',
  resident: 'Жилец',
};

export function getNpcRoleLabel(role) {
  if (typeof role !== 'string' || !role.trim()) {
    return NPC_ROLE_LABELS[DEFAULT_NPC_ROLE];
  }
  return NPC_ROLE_LABELS[role] || role;
}

export const BUILDING_STYLES = {
  house: { id: 'house', label: 'Дома' },
  inn: { id: 'inn', label: 'Таверны' },
  shop: { id: 'shop', label: 'Магазины' },
};

export const BUILDING_TEMPLATES = [
  // Дома: 1 этаж — варианты 0..3, 2 этажа — 4..7.
  { id: 'house:0', template: 'house', variant: 0, name: 'Дом 1', width: 9, height: 7, stories: 1, facing: 'down' },
  { id: 'house:1', template: 'house', variant: 1, name: 'Дом 2', width: 10, height: 7, stories: 1, facing: 'down' },
  { id: 'house:2', template: 'house', variant: 2, name: 'Дом 3', width: 11, height: 8, stories: 1, facing: 'down' },
  { id: 'house:3', template: 'house', variant: 3, name: 'Дом 4', width: 12, height: 8, stories: 1, facing: 'down' },
  { id: 'house:4', template: 'house', variant: 4, name: 'Дом 5', width: 11, height: 9, stories: 2, facing: 'down' },
  { id: 'house:5', template: 'house', variant: 5, name: 'Дом 6', width: 12, height: 9, stories: 2, facing: 'down' },
  { id: 'house:6', template: 'house', variant: 6, name: 'Дом 7', width: 13, height: 10, stories: 2, facing: 'down' },
  { id: 'house:7', template: 'house', variant: 7, name: 'Дом 8', width: 14, height: 10, stories: 2, facing: 'down' },

  // Таверны: все двухэтажные.
  { id: 'inn:0', template: 'inn', variant: 0, name: 'Таверна 1', width: 16, height: 11, stories: 2, facing: 'down' },
  { id: 'inn:1', template: 'inn', variant: 1, name: 'Таверна 2', width: 17, height: 11, stories: 2, facing: 'down' },
  { id: 'inn:2', template: 'inn', variant: 2, name: 'Таверна 3', width: 15, height: 11, stories: 2, facing: 'down' },
  { id: 'inn:3', template: 'inn', variant: 3, name: 'Таверна 4', width: 18, height: 12, stories: 2, facing: 'down' },

  // Магазины.
  { id: 'shop:0', template: 'shop', variant: 0, name: 'Магазин 1', width: 13, height: 9, stories: 1, facing: 'down' },
  { id: 'shop:1', template: 'shop', variant: 1, name: 'Магазин 2', width: 12, height: 9, stories: 1, facing: 'down' },
  { id: 'shop:2', template: 'shop', variant: 2, name: 'Магазин 3', width: 14, height: 10, stories: 2, facing: 'down' },
  { id: 'shop:3', template: 'shop', variant: 3, name: 'Магазин 4', width: 12, height: 8, stories: 1, facing: 'down' },
];

export const BUILDING_TEMPLATES_BY_ID = Object.fromEntries(
  BUILDING_TEMPLATES.map((template) => [template.id, template]),
);

export function getBuildingTemplate(id) {
  return BUILDING_TEMPLATES_BY_ID[id] || null;
}

export function getBuildingTemplateByParts(template, variant = 0) {
  return BUILDING_TEMPLATES_BY_ID[`${template}:${variant}`] || null;
}

const DECOR_GROUP_DEFINITIONS = [
  {
    id: 'nature',
    label: 'Ели/природа',
    items: [
      { id: 'fir', label: 'Ель', widthPx: 18, heightPx: 18 },
      { id: 'snowdrift', label: 'Сугроб', widthPx: 24, heightPx: 16 },
      { id: 'snowman', label: 'Снеговик', widthPx: 18, heightPx: 16 },
    ],
  },
  {
    id: 'street',
    label: 'Улица',
    items: [
      { id: 'bench', label: 'Скамейка', widthPx: 28, heightPx: 14 },
      { id: 'lamp', label: 'Фонарь', widthPx: 10, heightPx: 10 },
      { id: 'festive_lamp', label: 'Праздничный фонарь', widthPx: 12, heightPx: 12 },
      { id: 'cart', label: 'Повозка', widthPx: 26, heightPx: 18 },
      { id: 'sign', label: 'Вывеска', widthPx: 10, heightPx: 10 },
    ],
  },
  {
    id: 'park',
    label: 'Парки/аттракционы',
    items: [
      { id: 'fountain', label: 'Фонтан', widthPx: 72, heightPx: 72 },
      { id: 'carousel', label: 'Карусель', widthPx: 84, heightPx: 84 },
      { id: 'ferris_wheel', label: 'Колесо обозрения', widthPx: 84, heightPx: 56 },
      { id: 'christmas_tree', label: 'Большая ёлка', widthPx: 46, heightPx: 34 },
      { id: 'ice_rink', label: 'Каток', widthPx: 150, heightPx: 84 },
      { id: 'gazebo', label: 'Беседка', widthPx: 76, heightPx: 64 },
      { id: 'market_stall', label: 'Праздничный прилавок', widthPx: 60, heightPx: 42 },
      { id: 'gift_stack', label: 'Подарки', widthPx: 30, heightPx: 22 },
      { id: 'candy_cane', label: 'Леденец', widthPx: 12, heightPx: 12 },
      { id: 'snow_fort', label: 'Снежная крепость', widthPx: 60, heightPx: 40 },
      { id: 'sled', label: 'Санки', widthPx: 28, heightPx: 16 },
    ],
  },
  {
    id: 'ruins',
    label: 'Руины',
    items: [
      { id: 'rubble', label: 'Обломки', widthPx: 20, heightPx: 14 },
      { id: 'castle_tower', label: 'Башня', widthPx: 42, heightPx: 42 },
      { id: 'castle_wall', label: 'Стена замка', widthPx: 64, heightPx: 20 },
    ],
  },
];

export const DECOR_GROUPS = DECOR_GROUP_DEFINITIONS.map((group) => ({
  id: group.id,
  label: group.label,
  items: group.items.map((item) => ({
    ...item,
    template: item.id,
    groupId: group.id,
    groupLabel: group.label,
  })),
}));

export const DECOR_TEMPLATES = DECOR_GROUPS.flatMap((group) => group.items);

export const DECOR_TEMPLATES_BY_ID = Object.fromEntries(
  DECOR_TEMPLATES.map((template) => [template.id, template]),
);

export function getDecorTemplate(id) {
  return DECOR_TEMPLATES_BY_ID[id] || null;
}

export function chunkKey(cx, cy) {
  return `${cx},${cy}`;
}

export function parseChunkKey(key) {
  if (typeof key !== 'string') {
    return null;
  }
  const match = /^(-?\d+),(-?\d+)$/.exec(key.trim());
  if (!match) {
    return null;
  }
  return { cx: Number(match[1]), cy: Number(match[2]) };
}

export function isChunkInWorld(cx, cy) {
  return (
    Number.isInteger(cx) &&
    Number.isInteger(cy) &&
    cx >= CHUNK_MIN &&
    cx <= CHUNK_MAX &&
    cy >= CHUNK_MIN &&
    cy <= CHUNK_MAX
  );
}

export function chunkForTile(tx, ty) {
  return {
    cx: Math.floor(tx / CHUNK_TILES),
    cy: Math.floor(ty / CHUNK_TILES),
  };
}

export function worldToChunkLocal(tx, ty) {
  const cx = Math.floor(tx / CHUNK_TILES);
  const cy = Math.floor(ty / CHUNK_TILES);
  return {
    cx,
    cy,
    lx: tx - cx * CHUNK_TILES,
    ly: ty - cy * CHUNK_TILES,
  };
}

export function localToWorldTile(cx, cy, lx, ly) {
  return {
    x: cx * CHUNK_TILES + lx,
    y: cy * CHUNK_TILES + ly,
  };
}

export function isRoadLocalTile(lx, ly) {
  if (lx < 0 || lx >= CHUNK_TILES || ly < 0 || ly >= CHUNK_TILES) {
    return false;
  }
  const horizontal = ly >= ROAD_LOCAL_MIN && ly <= ROAD_LOCAL_MAX;
  const vertical = lx >= ROAD_LOCAL_MIN && lx <= ROAD_LOCAL_MAX;
  return horizontal || vertical;
}

export function isRoadTile(tx, ty) {
  const { lx, ly } = worldToChunkLocal(tx, ty);
  return isRoadLocalTile(lx, ly);
}

export function isPlayableTile(tx, ty) {
  return (
    Number.isInteger(tx) &&
    Number.isInteger(ty) &&
    tx >= TILE_MIN &&
    tx <= TILE_MAX &&
    ty >= TILE_MIN &&
    ty <= TILE_MAX
  );
}

export function getChunkBiome(cx, cy) {
  if (!isChunkInWorld(cx, cy)) {
    return null;
  }
  const row = CHUNK_LAYOUT_ROWS[cy - CHUNK_MIN];
  const symbol = row[cx - CHUNK_MIN];
  return symbol ? symbol.toLowerCase() : null;
}

export function getChunkInfo(cx, cy) {
  if (!isChunkInWorld(cx, cy)) {
    return null;
  }
  const biome = getChunkBiome(cx, cy);
  const isHub = cx === 0 && cy === 0;
  const isBorder = cx === CHUNK_MIN || cx === CHUNK_MAX || cy === CHUNK_MIN || cy === CHUNK_MAX;
  return {
    cx,
    cy,
    key: chunkKey(cx, cy),
    biome,
    biomeLabel: BIOME_LABELS[biome] || 'Неизвестно',
    isHub,
    isBorder,
    isVillage: biome === BIOME_VILLAGE,
    isBorderTeleport: isBorder,
  };
}
