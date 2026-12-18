import {
  TILE_SIZE,
  CHUNK_TILES,
  CHUNK_MIN,
  CHUNK_MAX,
  TILE_MIN,
  TILE_MAX,
  WORLD_TILES,
  CHUNK_PX,
  ROAD_LOCAL_MIN,
  ROAD_LOCAL_EXCLUSIVE_MAX,
  DECOR_EDGE_MARGIN_PX,
  DECOR_NEIGHBOR_GAP_PX,
  ZOOM_MIN,
  ZOOM_MAX,
  BUILDING_FACINGS,
  FACING_LABELS,
  DEFAULT_NPC_ROLE,
  BUILDING_STYLES,
  BUILDING_TEMPLATES,
  DECOR_GROUPS,
  getBuildingTemplate,
  getBuildingTemplateByParts,
  getDecorTemplate,
  getNpcRoleLabel,
  chunkKey,
  parseChunkKey,
  isChunkInWorld,
  chunkForTile,
  worldToChunkLocal,
  isRoadLocalTile,
  isRoadTile,
  isPlayableTile,
  getChunkInfo,
} from './catalog.js';

const DEFAULT_MAP_PATH = 'server/Hogsmeade.Server/World/custom-map.json';

const canvas = document.getElementById('map-canvas');
const canvasWrap = document.getElementById('canvas-wrap');
const ctx = canvas.getContext('2d');

const paletteContent = document.getElementById('palette-content');
const paletteTabs = Array.from(document.querySelectorAll('#palette-tabs [data-tab]'));
const toolButtons = Array.from(document.querySelectorAll('#toolbar [data-tool]'));

const facingSelect = document.getElementById('facing-select');
const undoBtn = document.getElementById('undo-btn');
const redoBtn = document.getElementById('redo-btn');
const saveBtn = document.getElementById('save-btn');
const loadBtn = document.getElementById('load-btn');
const exportBtn = document.getElementById('export-btn');
const importBtn = document.getElementById('import-btn');
const importFile = document.getElementById('import-file');
const newBtn = document.getElementById('new-btn');
const enabledCheckbox = document.getElementById('enabled-checkbox');
const fitBtn = document.getElementById('fit-btn');
const zoomOutBtn = document.getElementById('zoom-out-btn');
const zoomInBtn = document.getElementById('zoom-in-btn');
const zoomLabel = document.getElementById('zoom-label');

const dirtyBadge = document.getElementById('dirty-badge');
const disabledBadge = document.getElementById('disabled-badge');
const statsEl = document.getElementById('stats');
const statusText = document.getElementById('status-text');

const errorBanner = document.getElementById('error-banner');
const errorText = document.getElementById('error-text');
const errorClose = document.getElementById('error-close');

const hoverCoordsEl = document.getElementById('hover-coords');
const hoverChunkEl = document.getElementById('hover-chunk');
const hoverTileEl = document.getElementById('hover-tile');
const previewInfoEl = document.getElementById('preview-info');
const mapPathEl = document.getElementById('map-path');
const mapStatusEl = document.getElementById('map-status');
const customChunksEl = document.getElementById('custom-chunks');

const selectionEmptyEl = document.getElementById('selection-empty');
const selectionDetailsEl = document.getElementById('selection-details');
const selTemplateEl = document.getElementById('sel-template');
const selVariantEl = document.getElementById('sel-variant');
const selNameRowEl = document.getElementById('sel-name-row');
const selNameEl = document.getElementById('sel-name');
const selNpcsRowEl = document.getElementById('sel-npcs-row');
const selNpcsEl = document.getElementById('sel-npcs');
const selSizeEl = document.getElementById('sel-size');
const selCoordsEl = document.getElementById('sel-coords');
const selChunkEl = document.getElementById('sel-chunk');
const selFacingEl = document.getElementById('sel-facing');
const selApproachEl = document.getElementById('sel-approach');
const selDeleteBtn = document.getElementById('sel-delete-btn');

const CHUNK_BASE_COLORS = {
  v: '#5b4133',
  f: '#2c4633',
  c: '#454a54',
};
const HUB_COLOR = '#2d5c40';
const ROAD_COLOR = '#737881';
const PATH_COLOR = '#b8a78c';
const NPC_MARKER_MIN_PX = 10;
const DECOR_AGGREGATE_ZOOM = 1.6;
const DECOR_DETAILED_ZOOM = 4.5;
const DECOR_GROUP_COLORS = {
  nature: '#71b884',
  street: '#e5bc68',
  park: '#d990b7',
  ruins: '#aaa4b8',
};
const NPC_MARKER_COLORS = {
  halo: 'rgba(24, 14, 38, 0.5)',
  body: '#8b5cf6',
  head: '#b79bfa',
  stroke: '#f3d38b',
  labelBg: 'rgba(18, 12, 30, 0.8)',
  labelText: '#f3e8ff',
};

const BUILDING_COLORS = {
  house: {
    fill: '#b8644a',
    roof: '#7d3f2f',
    roofLine: 'rgba(255, 220, 190, 0.22)',
    stroke: '#f0c1a1',
    window: '#ffe6a8',
  },
  inn: {
    fill: '#b8863a',
    roof: '#6f4a1f',
    roofLine: 'rgba(255, 235, 180, 0.25)',
    stroke: '#f0d090',
    window: '#fff0b8',
  },
  shop: {
    fill: '#3f7f8a',
    roof: '#25525b',
    roofLine: 'rgba(200, 245, 255, 0.22)',
    stroke: '#a9dce4',
    window: '#d9f7ff',
  },
};

function createDefaultDoc() {
  return { version: 1, enabled: false, chunks: {} };
}

const state = {
  doc: createDefaultDoc(),
  savedSnapshot: '',
  tool: 'building',
  paletteTab: 'building',
  buildingTemplateId: 'house:0',
  decorTemplateId: 'fir',
  facing: 'down',
  selection: null,
  zoom: 1,
  offsetX: 0,
  offsetY: 0,
  hover: null,
  preview: null,
  dragging: null,
  spacePressed: false,
  undoStack: [],
  redoStack: [],
  mapPath: DEFAULT_MAP_PATH,
  fittedOnce: false,
};

let viewW = 0;
let viewH = 0;
let dpr = 1;
let rafPending = false;
const chunkCountsCache = new WeakMap();

// ---------- Утилиты ----------

function clamp(value, min, max) {
  return Math.min(max, Math.max(min, value));
}

function isPlainObject(value) {
  return value !== null && typeof value === 'object' && !Array.isArray(value);
}

function isFiniteInt(value) {
  return typeof value === 'number' && Number.isFinite(value) && Number.isInteger(value);
}

function escapeHtml(value) {
  return String(value)
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
    .replaceAll("'", '&#39;');
}

function storiesWord(stories) {
  if (stories === 1) {
    return 'этаж';
  }
  return 'этажа';
}

function hasNonEmptyString(value) {
  return typeof value === 'string' && value.trim() !== '';
}

function normalizeNpcFacing(value) {
  if (typeof value !== 'string') {
    return null;
  }
  const facing = value.trim().toLowerCase();
  return BUILDING_FACINGS.includes(facing) ? facing : null;
}

function describeNpc(npc) {
  const role = hasNonEmptyString(npc.role) ? npc.role : DEFAULT_NPC_ROLE;
  const roleLabel = getNpcRoleLabel(role);
  const rolePart = roleLabel === role ? role : `${roleLabel} (${role})`;
  const base = hasNonEmptyString(npc.name) ? `NPC «${npc.name}» · ${rolePart}` : `NPC · ${rolePart}`;
  return hasNonEmptyString(npc.dialogueId) ? `${base} · диалог: ${npc.dialogueId}` : base;
}

function normalizeInteriorNpcForSave(npc) {
  if (!isPlainObject(npc)) {
    return null;
  }
  if (npc.role !== undefined && npc.role !== null && typeof npc.role !== 'string') {
    return null;
  }
  const entry = {
    role: hasNonEmptyString(npc.role) ? npc.role : DEFAULT_NPC_ROLE,
  };
  if (hasNonEmptyString(npc.name)) {
    entry.name = npc.name;
  }
  if (hasNonEmptyString(npc.dialogueId)) {
    entry.dialogueId = npc.dialogueId;
  }
  return entry;
}

function normalizeInteriorNpcsForSave(value) {
  if (!Array.isArray(value)) {
    return [];
  }
  const npcs = [];
  for (const item of value) {
    const entry = normalizeInteriorNpcForSave(item);
    if (entry) {
      npcs.push(entry);
    }
  }
  return npcs;
}

function normalizeInteriorNpcInput(npc, warnings, buildingLabel) {
  if (!isPlainObject(npc)) {
    warnings.push(`Пропущена некорректная запись NPC внутри здания ${buildingLabel}`);
    return null;
  }
  if (npc.role !== undefined && npc.role !== null && typeof npc.role !== 'string') {
    warnings.push(`Пропущен NPC с некорректной ролью внутри здания ${buildingLabel}`);
    return null;
  }
  const entry = {
    role: hasNonEmptyString(npc.role) ? npc.role : DEFAULT_NPC_ROLE,
  };
  if (npc.name !== undefined && npc.name !== null) {
    if (typeof npc.name === 'string') {
      if (hasNonEmptyString(npc.name)) {
        entry.name = npc.name;
      }
    } else {
      warnings.push(`Некорректное имя NPC внутри здания ${buildingLabel} — имя пропущено`);
    }
  }
  if (npc.dialogueId !== undefined && npc.dialogueId !== null) {
    if (typeof npc.dialogueId === 'string') {
      if (hasNonEmptyString(npc.dialogueId)) {
        entry.dialogueId = npc.dialogueId;
      }
    } else {
      warnings.push(`Некорректный dialogueId NPC внутри здания ${buildingLabel} — dialogueId пропущен`);
    }
  }
  return entry;
}

function getBuildingInteriorNpcs(building) {
  return isPlainObject(building) && Array.isArray(building.npcs)
    ? building.npcs.filter((npc) => isPlainObject(npc))
    : [];
}

function rectsOverlap(a, b) {
  return a.left < b.right && a.right > b.left && a.top < b.bottom && a.bottom > b.top;
}

function inflateRect(rect, amount) {
  return {
    left: rect.left - amount,
    right: rect.right + amount,
    top: rect.top - amount,
    bottom: rect.bottom + amount,
  };
}

function pointInRect(px, py, rect) {
  return px >= rect.left && px <= rect.right && py >= rect.top && py <= rect.bottom;
}

function tilesOverlap(a, b) {
  return a.x < b.x + b.w && a.x + a.w > b.x && a.y < b.y + b.h && a.y + a.h > b.y;
}

function tileInTileRect(tx, ty, rect) {
  return tx >= rect.x && tx < rect.x + rect.w && ty >= rect.y && ty < rect.y + rect.h;
}

function tileRectToPx(rect) {
  return {
    left: rect.x * TILE_SIZE,
    top: rect.y * TILE_SIZE,
    right: (rect.x + rect.w) * TILE_SIZE,
    bottom: (rect.y + rect.h) * TILE_SIZE,
  };
}

function tilePxRect(tx, ty) {
  return {
    left: tx * TILE_SIZE,
    top: ty * TILE_SIZE,
    right: (tx + 1) * TILE_SIZE,
    bottom: (ty + 1) * TILE_SIZE,
  };
}

function getChunkPxRect(cx, cy) {
  return {
    left: cx * CHUNK_PX,
    top: cy * CHUNK_PX,
    right: (cx + 1) * CHUNK_PX,
    bottom: (cy + 1) * CHUNK_PX,
  };
}

function getRoadStripsPx(cx, cy) {
  const origin = getChunkPxRect(cx, cy);
  const start = ROAD_LOCAL_MIN * TILE_SIZE;
  const end = ROAD_LOCAL_EXCLUSIVE_MAX * TILE_SIZE;
  return [
    {
      left: origin.left + start,
      right: origin.left + end,
      top: origin.top,
      bottom: origin.bottom,
    },
    {
      left: origin.left,
      right: origin.right,
      top: origin.top + start,
      bottom: origin.top + end,
    },
  ];
}

// ---------- Документ, нормализация, история ----------

function normalizeForSave(doc) {
  const sourceChunks = isPlainObject(doc && doc.chunks) ? doc.chunks : {};
  const parsedKeys = [];
  for (const key of Object.keys(sourceChunks)) {
    const parsed = parseChunkKey(key);
    if (parsed && isChunkInWorld(parsed.cx, parsed.cy)) {
      parsedKeys.push({ key, parsed });
    }
  }
  parsedKeys.sort((a, b) => a.parsed.cy - b.parsed.cy || a.parsed.cx - b.parsed.cx);

  const chunks = {};
  for (const { key, parsed } of parsedKeys) {
    const rawChunk = isPlainObject(sourceChunks[key]) ? sourceChunks[key] : {};
    const buildings = (Array.isArray(rawChunk.buildings) ? rawChunk.buildings : [])
      .filter((item) => isPlainObject(item))
      .map((b) => {
        const entry = {
          template: typeof b.template === 'string' ? b.template : 'house',
          variant: isFiniteInt(b.variant) ? b.variant : 0,
          x: isFiniteInt(b.x) ? b.x : 0,
          y: isFiniteInt(b.y) ? b.y : 0,
          facing: BUILDING_FACINGS.includes(b.facing) ? b.facing : 'down',
        };
        if (hasNonEmptyString(b.name)) {
          entry.name = b.name;
        }
        const interiorNpcs = normalizeInteriorNpcsForSave(b.npcs);
        if (interiorNpcs.length > 0) {
          entry.npcs = interiorNpcs;
        }
        return entry;
      })
      .sort((a, b) => a.y - b.y || a.x - b.x);

    const decor = (Array.isArray(rawChunk.decor) ? rawChunk.decor : [])
      .filter((item) => isPlainObject(item))
      .map((d) => ({
        template: typeof d.template === 'string' ? d.template : '',
        x: isFiniteInt(d.x) ? d.x : 0,
        y: isFiniteInt(d.y) ? d.y : 0,
      }))
      .sort((a, b) => a.y - b.y || a.x - b.x);

    const paths = (Array.isArray(rawChunk.paths) ? rawChunk.paths : [])
      .filter((item) => isPlainObject(item))
      .map((p) => ({
        x: isFiniteInt(p.x) ? p.x : 0,
        y: isFiniteInt(p.y) ? p.y : 0,
      }))
      .sort((a, b) => a.y - b.y || a.x - b.x);

    const npcs = (Array.isArray(rawChunk.npcs) ? rawChunk.npcs : [])
      .filter((item) => isPlainObject(item) && isFiniteInt(item.x) && isFiniteInt(item.y))
      .map((n) => {
        const entry = {
          role: hasNonEmptyString(n.role) ? n.role : DEFAULT_NPC_ROLE,
        };
        if (hasNonEmptyString(n.name)) {
          entry.name = n.name;
        }
        if (hasNonEmptyString(n.dialogueId)) {
          entry.dialogueId = n.dialogueId;
        }
        entry.x = n.x;
        entry.y = n.y;
        const facing = normalizeNpcFacing(n.facing);
        if (facing) {
          entry.facing = facing;
        }
        return entry;
      })
      .sort((a, b) => a.y - b.y || a.x - b.x);

    const chunk = {
      buildings,
      decor,
      paths,
    };
    if (npcs.length > 0) {
      chunk.npcs = npcs;
    }
    chunks[chunkKey(parsed.cx, parsed.cy)] = chunk;
  }

  return {
    version: 1,
    enabled: doc && doc.enabled === true,
    chunks,
  };
}

function serializeDoc(doc) {
  return JSON.stringify(normalizeForSave(doc), null, 2);
}

function normalizeDocInput(raw) {
  if (!isPlainObject(raw)) {
    throw new Error('Корень документа должен быть JSON-объектом.');
  }
  if (raw.version !== undefined && raw.version !== 1) {
    throw new Error(`Поддерживается только version: 1 (получено: ${String(raw.version)}).`);
  }
  if (raw.enabled !== undefined && typeof raw.enabled !== 'boolean') {
    throw new Error('Поле enabled должно быть true или false.');
  }
  if (!isPlainObject(raw.chunks)) {
    throw new Error('Поле chunks должно быть объектом.');
  }

  const warnings = [];
  const chunks = {};

  for (const [key, rawChunk] of Object.entries(raw.chunks)) {
    const parsed = parseChunkKey(key);
    if (!parsed) {
      warnings.push(`Пропущен чанк с некорректным ключом «${key}»`);
      continue;
    }
    if (!isChunkInWorld(parsed.cx, parsed.cy)) {
      warnings.push(`Пропущен чанк вне границ мира: ${key}`);
      continue;
    }
    if (!isPlainObject(rawChunk)) {
      throw new Error(`Чанк "${key}" должен быть объектом.`);
    }
    for (const field of ['buildings', 'decor', 'paths', 'npcs']) {
      if (rawChunk[field] !== undefined && !Array.isArray(rawChunk[field])) {
        throw new Error(`chunks["${key}"].${field} должен быть массивом.`);
      }
    }

    const chunk = { buildings: [], decor: [], paths: [], npcs: [] };

    for (const b of rawChunk.buildings || []) {
      if (
        !isPlainObject(b) ||
        typeof b.template !== 'string' ||
        !isFiniteInt(b.x) ||
        !isFiniteInt(b.y)
      ) {
        warnings.push(`Пропущена некорректная запись здания в чанке ${key}`);
        continue;
      }
      const variant = b.variant === undefined ? 0 : b.variant;
      if (!isFiniteInt(variant)) {
        warnings.push(`Пропущено здание с некорректным variant в чанке ${key}`);
        continue;
      }
      const facing = b.facing === undefined ? 'down' : b.facing;
      if (!BUILDING_FACINGS.includes(facing)) {
        warnings.push(`Пропущено здание с некорректным facing в чанке ${key}`);
        continue;
      }
      if (!getBuildingTemplateByParts(b.template, variant)) {
        warnings.push(`Пропущен неизвестный шаблон здания «${b.template}:${variant}» в чанке ${key}`);
        continue;
      }
      const entry = { template: b.template, variant, x: b.x, y: b.y, facing };
      const buildingLabel = `в (${b.x}, ${b.y}) чанка ${key}`;
      if (b.name !== undefined && b.name !== null) {
        if (typeof b.name === 'string') {
          if (hasNonEmptyString(b.name)) {
            entry.name = b.name;
          }
        } else {
          warnings.push(`Некорректное название здания ${buildingLabel} — название пропущено`);
        }
      }
      if (b.npcs !== undefined && b.npcs !== null) {
        if (!Array.isArray(b.npcs)) {
          warnings.push(`Поле npcs здания ${buildingLabel} должно быть массивом — NPC внутри пропущены`);
        } else {
          const interiorNpcs = [];
          for (const n of b.npcs) {
            const npcEntry = normalizeInteriorNpcInput(n, warnings, buildingLabel);
            if (npcEntry) {
              interiorNpcs.push(npcEntry);
            }
          }
          if (interiorNpcs.length > 0) {
            entry.npcs = interiorNpcs;
          }
        }
      }
      chunk.buildings.push(entry);
    }

    for (const d of rawChunk.decor || []) {
      if (
        !isPlainObject(d) ||
        typeof d.template !== 'string' ||
        !isFiniteInt(d.x) ||
        !isFiniteInt(d.y)
      ) {
        warnings.push(`Пропущена некорректная запись декора в чанке ${key}`);
        continue;
      }
      if (!getDecorTemplate(d.template)) {
        warnings.push(`Пропущен неизвестный шаблон декора «${d.template}» в чанке ${key}`);
        continue;
      }
      chunk.decor.push({ template: d.template, x: d.x, y: d.y });
    }

    for (const p of rawChunk.paths || []) {
      if (!isPlainObject(p) || !isFiniteInt(p.x) || !isFiniteInt(p.y)) {
        warnings.push(`Пропущена некорректная запись дорожки в чанке ${key}`);
        continue;
      }
      chunk.paths.push({ x: p.x, y: p.y });
    }

    for (const n of rawChunk.npcs || []) {
      if (!isPlainObject(n) || !isFiniteInt(n.x) || !isFiniteInt(n.y)) {
        warnings.push(`Пропущена некорректная запись NPC в чанке ${key}`);
        continue;
      }
      if (n.role !== undefined && n.role !== null && typeof n.role !== 'string') {
        warnings.push(`Пропущен NPC с некорректной ролью в (${n.x}, ${n.y}) чанка ${key}`);
        continue;
      }
      const entry = {
        role: hasNonEmptyString(n.role) ? n.role : DEFAULT_NPC_ROLE,
      };
      if (n.name !== undefined && n.name !== null) {
        if (typeof n.name === 'string') {
          if (hasNonEmptyString(n.name)) {
            entry.name = n.name;
          }
        } else {
          warnings.push(`Некорректное имя NPC в (${n.x}, ${n.y}) чанка ${key} — имя пропущено`);
        }
      }
      if (n.dialogueId !== undefined && n.dialogueId !== null) {
        if (typeof n.dialogueId === 'string') {
          if (hasNonEmptyString(n.dialogueId)) {
            entry.dialogueId = n.dialogueId;
          }
        } else {
          warnings.push(`Некорректный dialogueId NPC в (${n.x}, ${n.y}) чанка ${key} — dialogueId пропущен`);
        }
      }
      entry.x = n.x;
      entry.y = n.y;
      if (n.facing !== undefined && n.facing !== null) {
        if (typeof n.facing === 'string') {
          if (hasNonEmptyString(n.facing)) {
            const facing = normalizeNpcFacing(n.facing);
            if (facing) {
              entry.facing = facing;
            } else {
              warnings.push(`Некорректный facing NPC в (${n.x}, ${n.y}) чанка ${key} — facing пропущен`);
            }
          }
        } else {
          warnings.push(`Некорректный facing NPC в (${n.x}, ${n.y}) чанка ${key} — facing пропущен`);
        }
      }
      chunk.npcs.push(entry);
    }

    chunks[chunkKey(parsed.cx, parsed.cy)] = chunk;
  }

  return {
    doc: {
      version: 1,
      enabled: raw.enabled === true,
      chunks,
    },
    warnings,
  };
}

function ensureChunk(doc, cx, cy) {
  const key = chunkKey(cx, cy);
  let chunk = doc.chunks[key];
  if (!isPlainObject(chunk)) {
    chunk = { buildings: [], decor: [], paths: [], npcs: [] };
    doc.chunks[key] = chunk;
  }
  if (!Array.isArray(chunk.buildings)) {
    chunk.buildings = [];
  }
  if (!Array.isArray(chunk.decor)) {
    chunk.decor = [];
  }
  if (!Array.isArray(chunk.paths)) {
    chunk.paths = [];
  }
  if (!Array.isArray(chunk.npcs)) {
    chunk.npcs = [];
  }
  return chunk;
}

function getChunkBuildings(doc, cx, cy) {
  const chunk = doc.chunks[chunkKey(cx, cy)];
  return chunk && Array.isArray(chunk.buildings) ? chunk.buildings : [];
}

function getChunkDecor(doc, cx, cy) {
  const chunk = doc.chunks[chunkKey(cx, cy)];
  return chunk && Array.isArray(chunk.decor) ? chunk.decor : [];
}

function getChunkPaths(doc, cx, cy) {
  const chunk = doc.chunks[chunkKey(cx, cy)];
  return chunk && Array.isArray(chunk.paths) ? chunk.paths : [];
}

function getChunkNpcs(doc, cx, cy) {
  const chunk = doc.chunks[chunkKey(cx, cy)];
  return chunk && Array.isArray(chunk.npcs) ? chunk.npcs : [];
}

function getChunkCounts(chunk) {
  if (!isPlainObject(chunk)) {
    return { buildings: 0, decor: 0, paths: 0, npcs: 0 };
  }
  const buildings = Array.isArray(chunk.buildings) ? chunk.buildings : null;
  const decor = Array.isArray(chunk.decor) ? chunk.decor : null;
  const paths = Array.isArray(chunk.paths) ? chunk.paths : null;
  const npcs = Array.isArray(chunk.npcs) ? chunk.npcs : null;
  const cached = chunkCountsCache.get(chunk);
  if (
    cached &&
    cached.buildingItems === buildings &&
    cached.decorItems === decor &&
    cached.pathItems === paths &&
    cached.npcItems === npcs &&
    cached.buildings === (buildings ? buildings.length : 0) &&
    cached.decor === (decor ? decor.length : 0) &&
    cached.paths === (paths ? paths.length : 0) &&
    cached.npcs === (npcs ? npcs.length : 0)
  ) {
    return cached.counts;
  }
  const counts = {
    buildings: buildings ? buildings.length : 0,
    decor: decor ? decor.length : 0,
    paths: paths ? paths.length : 0,
    npcs: npcs ? npcs.length : 0,
  };
  chunkCountsCache.set(chunk, {
    buildingItems: buildings,
    decorItems: decor,
    pathItems: paths,
    npcItems: npcs,
    ...counts,
    counts,
  });
  return counts;
}

function findNpcsAtTile(doc, tx, ty) {
  if (!isPlayableTile(tx, ty)) {
    return [];
  }
  const chunk = chunkForTile(tx, ty);
  if (!isChunkInWorld(chunk.cx, chunk.cy)) {
    return [];
  }
  return getChunkNpcs(doc, chunk.cx, chunk.cy).filter(
    (npc) => isPlainObject(npc) && npc.x === tx && npc.y === ty,
  );
}

function pushHistory() {
  state.undoStack.push(serializeDoc(state.doc));
  if (state.undoStack.length > 50) {
    state.undoStack.shift();
  }
  state.redoStack.length = 0;
  updateToolbarState();
}

function undo() {
  if (!state.undoStack.length) {
    return;
  }
  if (state.dragging) {
    finishDrag();
  }
  state.redoStack.push(serializeDoc(state.doc));
  if (state.redoStack.length > 50) {
    state.redoStack.shift();
  }
  const snapshot = state.undoStack.pop();
  state.doc = JSON.parse(snapshot);
  refreshUi();
  setStatus('Действие отменено', 'info');
}

function redo() {
  if (!state.redoStack.length) {
    return;
  }
  if (state.dragging) {
    finishDrag();
  }
  state.undoStack.push(serializeDoc(state.doc));
  if (state.undoStack.length > 50) {
    state.undoStack.shift();
  }
  const snapshot = state.redoStack.pop();
  state.doc = JSON.parse(snapshot);
  refreshUi();
  setStatus('Действие повторено', 'info');
}

function isDirty() {
  return serializeDoc(state.doc) !== state.savedSnapshot;
}

// ---------- Геометрия зданий и декора ----------

function getBuildingFootprint(building) {
  const tpl = getBuildingTemplateByParts(building.template, building.variant);
  if (!tpl) {
    return null;
  }
  return {
    tpl,
    x: building.x,
    y: building.y,
    w: tpl.width,
    h: tpl.height,
  };
}

function doorApproachForBuilding(building, footprint) {
  const rect = footprint || getBuildingFootprint(building);
  if (!rect) {
    return null;
  }
  const facing = BUILDING_FACINGS.includes(building.facing) ? building.facing : 'down';
  const halfW = Math.floor(rect.w / 2);
  const halfH = Math.floor(rect.h / 2);
  switch (facing) {
    case 'up':
      return { x: rect.x + halfW, y: rect.y - 1 };
    case 'left':
      return { x: rect.x - 1, y: rect.y + halfH };
    case 'right':
      return { x: rect.x + rect.w, y: rect.y + halfH };
    case 'down':
    default:
      return { x: rect.x + halfW, y: rect.y + rect.h };
  }
}

function doorApproachTile(building) {
  return doorApproachForBuilding(building, null);
}

function getDecorBox(template, tileX, tileY) {
  const centerX = (tileX + 0.5) * TILE_SIZE;
  const centerY = (tileY + 0.5) * TILE_SIZE;
  return {
    left: centerX - template.widthPx / 2,
    right: centerX + template.widthPx / 2,
    top: centerY - template.heightPx / 2,
    bottom: centerY + template.heightPx / 2,
  };
}

function decorContainsTile(decor, tx, ty) {
  const tpl = getDecorTemplate(decor.template);
  if (!tpl) {
    return decor.x === tx && decor.y === ty;
  }
  const box = getDecorBox(tpl, decor.x, decor.y);
  const px = (tx + 0.5) * TILE_SIZE;
  const py = (ty + 0.5) * TILE_SIZE;
  return pointInRect(px, py, box) || (decor.x === tx && decor.y === ty);
}

function buildingContainsTile(building, tx, ty) {
  const fp = getBuildingFootprint(building);
  if (!fp) {
    return building.x === tx && building.y === ty;
  }
  return tileInTileRect(tx, ty, fp);
}

// ---------- Выбранное здание ----------

function selectionKeyForBuilding(chunkKeyValue, building) {
  return {
    chunkKey: chunkKeyValue,
    x: building.x,
    y: building.y,
    template: building.template,
    variant: building.variant,
  };
}

function resolveSelection() {
  const selection = state.selection;
  if (!selection) {
    return null;
  }
  const chunk = state.doc.chunks[selection.chunkKey];
  if (!isPlainObject(chunk) || !Array.isArray(chunk.buildings)) {
    state.selection = null;
    return null;
  }
  const building = chunk.buildings.find(
    (item) =>
      isPlainObject(item) &&
      item.x === selection.x &&
      item.y === selection.y &&
      item.template === selection.template &&
      item.variant === selection.variant,
  );
  if (!building) {
    state.selection = null;
    return null;
  }
  return { chunkKey: selection.chunkKey, chunk, building };
}

function syncSelectionWithDoc() {
  const selected = resolveSelection();
  if (!selected) {
    state.selection = null;
    return null;
  }
  const facing = BUILDING_FACINGS.includes(selected.building.facing) ? selected.building.facing : 'down';
  state.facing = facing;
  return selected;
}

function findBuildingAtScreen(sx, sy) {
  const z = state.zoom;
  const { fx, fy } = screenToWorldTilePos(sx, sy);
  const tx = Math.floor(fx);
  const ty = Math.floor(fy);
  if (!isPlayableTile(tx, ty)) {
    return null;
  }
  const { cx, cy } = chunkForTile(tx, ty);
  const key = chunkKey(cx, cy);
  const chunk = state.doc.chunks[key];
  if (!isPlainObject(chunk) || !Array.isArray(chunk.buildings)) {
    return null;
  }
  for (let i = chunk.buildings.length - 1; i >= 0; i -= 1) {
    const building = chunk.buildings[i];
    if (!isPlainObject(building)) {
      continue;
    }
    const tpl = getBuildingTemplateByParts(building.template, building.variant);
    if (!tpl) {
      continue;
    }
    const rx = state.offsetX + (building.x - TILE_MIN) * z;
    const ry = state.offsetY + (building.y - TILE_MIN) * z;
    const rw = tpl.width * z;
    const rh = tpl.height * z;
    const drawW = Math.max(rw, 4);
    const drawH = Math.max(rh, 4);
    const buildingCx = rx + rw / 2;
    const buildingCy = ry + rh / 2;
    const rect = {
      left: buildingCx - drawW / 2,
      right: buildingCx + drawW / 2,
      top: buildingCy - drawH / 2,
      bottom: buildingCy + drawH / 2,
    };
    if (pointInRect(sx, sy, rect)) {
      return { chunkKey: key, building, tpl };
    }
  }
  return null;
}

function validateFacingChange(doc, chunkKeyValue, building, newFacing) {
  if (!BUILDING_FACINGS.includes(newFacing)) {
    return { ok: false, reason: 'неизвестный фасад' };
  }
  const footprint = getBuildingFootprint(building);
  if (!footprint) {
    return { ok: false, reason: 'неизвестный шаблон здания' };
  }
  const parsedChunk = parseChunkKey(chunkKeyValue);
  if (!parsedChunk) {
    return { ok: false, reason: 'не удалось определить чанк здания' };
  }
  const approach = doorApproachForBuilding({ ...building, facing: newFacing }, footprint);
  if (!approach) {
    return { ok: false, reason: 'не удалось определить подход к двери' };
  }
  const approachChunk = chunkForTile(approach.x, approach.y);
  if (
    !isPlayableTile(approach.x, approach.y) ||
    approachChunk.cx !== parsedChunk.cx ||
    approachChunk.cy !== parsedChunk.cy
  ) {
    return { ok: false, reason: 'подход к двери должен находиться в том же чанке' };
  }
  if (isRoadTile(approach.x, approach.y)) {
    return { ok: false, reason: 'подход к двери выходит на дорогу' };
  }

  const buildings = getChunkBuildings(doc, parsedChunk.cx, parsedChunk.cy);
  for (const other of buildings) {
    if (other === building) {
      continue;
    }
    const otherFp = getBuildingFootprint(other);
    if (otherFp && tileInTileRect(approach.x, approach.y, otherFp)) {
      return { ok: false, reason: 'подход к двери занят другим зданием' };
    }
    const otherApproach = doorApproachForBuilding(other, otherFp);
    if (otherApproach && otherApproach.x === approach.x && otherApproach.y === approach.y) {
      return { ok: false, reason: 'подход к двери уже занят другим зданием' };
    }
  }

  const approachPx = {
    x: (approach.x + 0.5) * TILE_SIZE,
    y: (approach.y + 0.5) * TILE_SIZE,
  };
  for (const decor of getChunkDecor(doc, parsedChunk.cx, parsedChunk.cy)) {
    const decorTpl = getDecorTemplate(decor.template);
    if (!decorTpl) {
      if (decor.x === approach.x && decor.y === approach.y) {
        return { ok: false, reason: 'подход к двери занят декором' };
      }
      continue;
    }
    const decorBox = getDecorBox(decorTpl, decor.x, decor.y);
    if (
      pointInRect(approachPx.x, approachPx.y, decorBox) ||
      (decor.x === approach.x && decor.y === approach.y)
    ) {
      return { ok: false, reason: 'подход к двери занят декором' };
    }
  }

  return { ok: true, reason: '', approach };
}

// ---------- Валидация размещения ----------

function validateBuildingPlacement(doc, candidate) {
  const tpl = getBuildingTemplateByParts(candidate.template, candidate.variant);
  if (!tpl) {
    return { ok: false, reason: 'неизвестный шаблон здания' };
  }
  if (!isPlayableTile(candidate.x, candidate.y)) {
    return { ok: false, reason: 'здание вне границ мира' };
  }

  const chunk = chunkForTile(candidate.x, candidate.y);
  if (!isChunkInWorld(chunk.cx, chunk.cy)) {
    return { ok: false, reason: 'чанк вне границ мира' };
  }

  const originX = chunk.cx * CHUNK_TILES;
  const originY = chunk.cy * CHUNK_TILES;
  const tileRect = {
    x: candidate.x,
    y: candidate.y,
    w: tpl.width,
    h: tpl.height,
  };

  if (
    tileRect.x < originX ||
    tileRect.y < originY ||
    tileRect.x + tileRect.w - 1 >= originX + CHUNK_TILES ||
    tileRect.y + tileRect.h - 1 >= originY + CHUNK_TILES
  ) {
    return { ok: false, reason: 'здание должно целиком помещаться в один чанк' };
  }

  for (let ty = tileRect.y; ty < tileRect.y + tileRect.h; ty += 1) {
    for (let tx = tileRect.x; tx < tileRect.x + tileRect.w; tx += 1) {
      if (isRoadTile(tx, ty)) {
        return { ok: false, reason: 'нельзя строить на дороге' };
      }
    }
  }

  const buildings = getChunkBuildings(doc, chunk.cx, chunk.cy);
  const decors = getChunkDecor(doc, chunk.cx, chunk.cy);

  const existingApproaches = [];
  for (const existing of buildings) {
    const fp = getBuildingFootprint(existing);
    if (!fp) {
      continue;
    }
    if (tilesOverlap(tileRect, fp)) {
      return { ok: false, reason: 'пересечение с существующим зданием' };
    }
    const approach = doorApproachForBuilding(existing, fp);
    if (approach) {
      existingApproaches.push(approach);
    }
  }

  for (const approach of existingApproaches) {
    if (tileInTileRect(approach.x, approach.y, tileRect)) {
      return { ok: false, reason: 'перекрывает подход к двери другого здания' };
    }
  }

  const footprintPx = tileRectToPx(tileRect);
  for (const decor of decors) {
    const decorTpl = getDecorTemplate(decor.template);
    if (!decorTpl) {
      continue;
    }
    const decorBox = getDecorBox(decorTpl, decor.x, decor.y);
    if (rectsOverlap(footprintPx, decorBox)) {
      return { ok: false, reason: 'пересечение с декором' };
    }
  }

  const candidateForDoor = { ...candidate, facing: BUILDING_FACINGS.includes(candidate.facing) ? candidate.facing : 'down' };
  const approach = doorApproachTile(candidateForDoor);
  if (!approach) {
    return { ok: false, reason: 'не удалось определить подход к двери' };
  }
  const approachChunk = chunkForTile(approach.x, approach.y);
  if (!isPlayableTile(approach.x, approach.y) || approachChunk.cx !== chunk.cx || approachChunk.cy !== chunk.cy) {
    return { ok: false, reason: 'подход к двери должен находиться в том же чанке' };
  }
  if (isRoadTile(approach.x, approach.y)) {
    return { ok: false, reason: 'подход к двери выходит на дорогу' };
  }

  for (const existing of buildings) {
    const fp = getBuildingFootprint(existing);
    if (fp && tileInTileRect(approach.x, approach.y, fp)) {
      return { ok: false, reason: 'подход к двери занят другим зданием' };
    }
  }
  for (const existingApproach of existingApproaches) {
    if (existingApproach.x === approach.x && existingApproach.y === approach.y) {
      return { ok: false, reason: 'подход к двери уже занят другим зданием' };
    }
  }

  const approachPx = {
    x: (approach.x + 0.5) * TILE_SIZE,
    y: (approach.y + 0.5) * TILE_SIZE,
  };
  for (const decor of decors) {
    const decorTpl = getDecorTemplate(decor.template);
    if (!decorTpl) {
      continue;
    }
    const decorBox = getDecorBox(decorTpl, decor.x, decor.y);
    if (
      pointInRect(approachPx.x, approachPx.y, decorBox) ||
      (decor.x === approach.x && decor.y === approach.y)
    ) {
      return { ok: false, reason: 'подход к двери занят декором' };
    }
  }

  return {
    ok: true,
    reason: '',
    approach,
    chunk: { cx: chunk.cx, cy: chunk.cy },
    rect: tileRect,
  };
}

function validateDecorPlacement(doc, candidate) {
  const tpl = getDecorTemplate(candidate.template);
  if (!tpl) {
    return { ok: false, reason: 'неизвестный шаблон декора' };
  }
  if (!isPlayableTile(candidate.x, candidate.y)) {
    return { ok: false, reason: 'декор вне границ мира' };
  }

  const chunk = chunkForTile(candidate.x, candidate.y);
  if (!isChunkInWorld(chunk.cx, chunk.cy)) {
    return { ok: false, reason: 'чанк вне границ мира' };
  }

  const box = getDecorBox(tpl, candidate.x, candidate.y);
  const chunkPx = getChunkPxRect(chunk.cx, chunk.cy);
  const margin = DECOR_EDGE_MARGIN_PX;
  if (
    box.left < chunkPx.left + margin ||
    box.right > chunkPx.right - margin ||
    box.top < chunkPx.top + margin ||
    box.bottom > chunkPx.bottom - margin
  ) {
    return { ok: false, reason: 'декор должен помещаться в чанк с отступом 32 px от краёв' };
  }

  for (const strip of getRoadStripsPx(chunk.cx, chunk.cy)) {
    if (rectsOverlap(box, strip)) {
      return { ok: false, reason: 'декор пересекает дорогу' };
    }
  }

  const buildings = getChunkBuildings(doc, chunk.cx, chunk.cy);
  for (const building of buildings) {
    const fp = getBuildingFootprint(building);
    if (!fp) {
      continue;
    }
    const fpPx = inflateRect(tileRectToPx(fp), DECOR_NEIGHBOR_GAP_PX);
    if (rectsOverlap(box, fpPx)) {
      return { ok: false, reason: 'слишком близко к зданию (нужен зазор 4 px)' };
    }
    const approach = doorApproachForBuilding(building, fp);
    if (approach) {
      const approachPx = inflateRect(tilePxRect(approach.x, approach.y), DECOR_NEIGHBOR_GAP_PX);
      if (rectsOverlap(box, approachPx)) {
        return { ok: false, reason: 'декор перекрывает подход к двери' };
      }
    }
  }

  const decors = getChunkDecor(doc, chunk.cx, chunk.cy);
  for (const existing of decors) {
    const existingTpl = getDecorTemplate(existing.template);
    if (!existingTpl) {
      if (existing.x === candidate.x && existing.y === candidate.y) {
        return { ok: false, reason: 'слишком близко к другому декору (нужен зазор 4 px)' };
      }
      continue;
    }
    const existingBox = inflateRect(getDecorBox(existingTpl, existing.x, existing.y), DECOR_NEIGHBOR_GAP_PX);
    if (rectsOverlap(box, existingBox)) {
      return { ok: false, reason: 'слишком близко к другому декору (нужен зазор 4 px)' };
    }
  }

  return { ok: true, reason: '', box, chunk: { cx: chunk.cx, cy: chunk.cy } };
}

function validatePathPlacement(doc, tx, ty) {
  if (!isPlayableTile(tx, ty)) {
    return { ok: false, reason: 'дорожка вне границ мира' };
  }
  if (isRoadTile(tx, ty)) {
    return { ok: false, reason: 'нельзя класть дорожку на дорогу' };
  }
  const chunk = chunkForTile(tx, ty);
  if (!isChunkInWorld(chunk.cx, chunk.cy)) {
    return { ok: false, reason: 'чанк вне границ мира' };
  }
  for (const building of getChunkBuildings(doc, chunk.cx, chunk.cy)) {
    if (buildingContainsTile(building, tx, ty)) {
      return { ok: false, reason: 'нельзя класть дорожку под здание' };
    }
  }
  if (getChunkPaths(doc, chunk.cx, chunk.cy).some((p) => p.x === tx && p.y === ty)) {
    return { ok: false, reason: 'дорожка уже есть', duplicate: true };
  }
  return { ok: true, reason: '', cx: chunk.cx, cy: chunk.cy };
}

function findEraserTarget(doc, tx, ty) {
  if (!isPlayableTile(tx, ty)) {
    return null;
  }
  const chunk = chunkForTile(tx, ty);
  if (!isChunkInWorld(chunk.cx, chunk.cy)) {
    return null;
  }
  const key = chunkKey(chunk.cx, chunk.cy);
  const data = doc.chunks[key];
  if (!data) {
    return null;
  }

  const decors = Array.isArray(data.decor) ? data.decor : [];
  for (let i = decors.length - 1; i >= 0; i -= 1) {
    const decor = decors[i];
    const tpl = getDecorTemplate(decor.template);
    if (!tpl) {
      if (decor.x === tx && decor.y === ty) {
        return { type: 'decor', chunkKey: key, collection: 'decor', index: i, item: decor, tpl: null };
      }
      continue;
    }
    const box = getDecorBox(tpl, decor.x, decor.y);
    const px = (tx + 0.5) * TILE_SIZE;
    const py = (ty + 0.5) * TILE_SIZE;
    if (pointInRect(px, py, box) || (decor.x === tx && decor.y === ty)) {
      return { type: 'decor', chunkKey: key, collection: 'decor', index: i, item: decor, tpl };
    }
  }

  const buildings = Array.isArray(data.buildings) ? data.buildings : [];
  for (let i = buildings.length - 1; i >= 0; i -= 1) {
    const building = buildings[i];
    const tpl = getBuildingTemplateByParts(building.template, building.variant);
    if (!tpl) {
      if (building.x === tx && building.y === ty) {
        return { type: 'building', chunkKey: key, collection: 'buildings', index: i, item: building, tpl: null };
      }
      continue;
    }
    if (tx >= building.x && tx < building.x + tpl.width && ty >= building.y && ty < building.y + tpl.height) {
      return { type: 'building', chunkKey: key, collection: 'buildings', index: i, item: building, tpl };
    }
  }

  const paths = Array.isArray(data.paths) ? data.paths : [];
  for (let i = paths.length - 1; i >= 0; i -= 1) {
    if (paths[i].x === tx && paths[i].y === ty) {
      return { type: 'path', chunkKey: key, collection: 'paths', index: i, item: paths[i], tpl: null };
    }
  }

  return null;
}

// ---------- UI: статус, баннер, палитра ----------

function setStatus(message, type = 'info') {
  statusText.textContent = message;
  statusText.dataset.type = type;
}

function showBanner(message) {
  errorText.textContent = message;
  errorBanner.classList.remove('hidden');
}

function hideBanner() {
  errorBanner.classList.add('hidden');
}

function updateDirtyBadge() {
  const dirty = isDirty();
  dirtyBadge.textContent = dirty ? 'Не сохранено' : 'Нет изменений';
  dirtyBadge.classList.toggle('is-dirty', dirty);
  document.title = `${dirty ? '● ' : ''}Редактор карты Хогсмида`;
}

function updateStats() {
  let chunks = 0;
  let buildings = 0;
  let decor = 0;
  let paths = 0;
  let npcs = 0;
  for (const chunk of Object.values(state.doc.chunks)) {
    if (!isPlainObject(chunk)) {
      continue;
    }
    chunks += 1;
    buildings += Array.isArray(chunk.buildings) ? chunk.buildings.length : 0;
    decor += Array.isArray(chunk.decor) ? chunk.decor.length : 0;
    paths += Array.isArray(chunk.paths) ? chunk.paths.length : 0;
    npcs += Array.isArray(chunk.npcs) ? chunk.npcs.length : 0;
  }
  statsEl.textContent = `Чанков: ${chunks} · Зданий: ${buildings} · Декор: ${decor} · Дорожки: ${paths} · NPC: ${npcs}`;
}

function updateMapInfo() {
  mapPathEl.textContent = state.mapPath;
  const chunkCount = Object.keys(state.doc.chunks).length;
  mapStatusEl.textContent = `Ручных чанков: ${chunkCount} · ${state.doc.enabled ? 'карта включена' : 'карта отключена'}`;
}

function updateToolbarState() {
  for (const btn of toolButtons) {
    const active = btn.dataset.tool === state.tool;
    btn.classList.toggle('active', active);
    btn.setAttribute('aria-pressed', active ? 'true' : 'false');
  }
  paletteTabs.forEach((tab) => {
    const active = tab.dataset.tab === state.paletteTab;
    tab.classList.toggle('active', active);
    tab.setAttribute('aria-selected', active ? 'true' : 'false');
  });
  facingSelect.value = state.facing;
  enabledCheckbox.checked = state.doc.enabled;
  disabledBadge.classList.toggle('hidden', state.doc.enabled);
  undoBtn.disabled = state.undoStack.length === 0;
  redoBtn.disabled = state.redoStack.length === 0;
  zoomLabel.textContent = `${state.zoom.toFixed(2)} px/тайл`;
}

function updatePaletteActive() {
  paletteContent.querySelectorAll('[data-building-id]').forEach((btn) => {
    btn.classList.toggle(
      'active',
      state.tool === 'building' && btn.dataset.buildingId === state.buildingTemplateId,
    );
  });
  paletteContent.querySelectorAll('[data-decor-id]').forEach((btn) => {
    btn.classList.toggle('active', state.tool === 'decor' && btn.dataset.decorId === state.decorTemplateId);
  });
  paletteContent.querySelectorAll('[data-select-tool]').forEach((btn) => {
    btn.classList.toggle('active', btn.dataset.selectTool === state.tool);
  });
}

function renderPalette() {
  const tab = state.paletteTab;
  if (tab === 'building') {
    const groupDefs = [
      { style: 'house', label: BUILDING_STYLES.house.label },
      { style: 'inn', label: BUILDING_STYLES.inn.label },
      { style: 'shop', label: BUILDING_STYLES.shop.label },
    ];
    let html = '';
    for (const group of groupDefs) {
      const templates = BUILDING_TEMPLATES.filter((tpl) => tpl.template === group.style);
      html += `<div class="palette-group"><div class="palette-group-title">${escapeHtml(group.label)}</div><div class="palette-list">`;
      for (const tpl of templates) {
        html += `<button type="button" class="palette-item" data-building-id="${escapeHtml(tpl.id)}">
          <span class="item-name">${escapeHtml(tpl.name)}</span>
          <span class="item-meta">${tpl.width}×${tpl.height} · ${tpl.stories} ${storiesWord(tpl.stories)}</span>
        </button>`;
      }
      html += '</div></div>';
    }
    paletteContent.innerHTML = html;
  } else if (tab === 'decor') {
    let html = '';
    for (const group of DECOR_GROUPS) {
      html += `<div class="palette-group"><div class="palette-group-title">${escapeHtml(group.label)}</div><div class="palette-list">`;
      for (const item of group.items) {
        html += `<button type="button" class="palette-item" data-decor-id="${escapeHtml(item.id)}">
          <span class="item-name">${escapeHtml(item.label)}</span>
          <span class="item-meta">${item.widthPx}×${item.heightPx} px</span>
        </button>`;
      }
      html += '</div></div>';
    }
    paletteContent.innerHTML = html;
  } else if (tab === 'path') {
    paletteContent.innerHTML = `<div class="palette-info">
      <p>Рисуйте мощёные дорожки по свободным тайлам. Зажмите ЛКМ и ведите курсор, чтобы красить несколько тайлов подряд.</p>
      <ul>
        <li>Нельзя класть на дорогу и под здание.</li>
        <li>Подход к двери здания разрешён.</li>
        <li>Отмена всего штриха — <kbd>Ctrl+Z</kbd>.</li>
      </ul>
      <button type="button" class="palette-item tool-choice" data-select-tool="path">
        <span class="item-name">Инструмент «Дорожка»</span>
        <span class="item-meta">ЛКМ — рисовать</span>
      </button>
    </div>`;
  } else if (tab === 'select') {
    paletteContent.innerHTML = `<div class="palette-info">
      <p>Кликните по размещённому зданию, чтобы выбрать его. Выбранное здание подсвечивается, а его вход и подход к двери показываются на карте.</p>
      <ul>
        <li>Смена фасада в списке «Фасад» меняет сторону входа выбранного здания.</li>
        <li>Клавиша <kbd>R</kbd> переключает фасад по кругу: вниз → вправо → вверх → влево.</li>
        <li>Фундамент не поворачивается — меняется только сторона фасада и подхода к двери.</li>
        <li>Если в JSON задано название здания, оно показывается в инспекторе и сохраняется при смене фасада.</li>
        <li>NPC внутри здания и dialogueId из JSON показываются в инспекторе и сохраняются, но правятся в JSON-файле.</li>
        <li>Клик по пустому месту снимает выбор.</li>
      </ul>
      <button type="button" class="palette-item tool-choice" data-select-tool="select">
        <span class="item-name">Инструмент «Выбрать»</span>
        <span class="item-meta">ЛКМ — выбрать здание</span>
      </button>
    </div>`;
  } else {
    paletteContent.innerHTML = `<div class="palette-info">
      <p>Ластик удаляет верхний объект под курсором: сначала декор, затем здание, затем дорожку.</p>
      <ul>
        <li>Зажмите ЛКМ и ведите курсор, чтобы удалять подряд.</li>
        <li>NPC на карте отображаются для справки и не удаляются ластиком.</li>
        <li>Пустой ручной чанк сохраняется как переопределение — вернуть генерацию можно в панели справа.</li>
      </ul>
      <button type="button" class="palette-item tool-choice" data-select-tool="eraser">
        <span class="item-name">Инструмент «Ластик»</span>
        <span class="item-meta">ЛКМ — удалять</span>
      </button>
    </div>`;
  }
  updatePaletteActive();
}

function renderCustomChunks() {
  const entries = Object.keys(state.doc.chunks)
    .map((key) => ({ key, parsed: parseChunkKey(key) }))
    .filter((entry) => entry.parsed && isChunkInWorld(entry.parsed.cx, entry.parsed.cy))
    .sort((a, b) => a.parsed.cy - b.parsed.cy || a.parsed.cx - b.parsed.cx);

  if (!entries.length) {
    customChunksEl.innerHTML = '<div class="empty-note">Ручных чанков пока нет — весь мир генерируется процедурно.</div>';
    return;
  }

  let html = '';
  for (const { key, parsed } of entries) {
    const chunk = state.doc.chunks[key];
    const info = getChunkInfo(parsed.cx, parsed.cy);
    const buildings = chunk && Array.isArray(chunk.buildings) ? chunk.buildings.length : 0;
    const decor = chunk && Array.isArray(chunk.decor) ? chunk.decor.length : 0;
    const paths = chunk && Array.isArray(chunk.paths) ? chunk.paths.length : 0;
    const npcs = chunk && Array.isArray(chunk.npcs) ? chunk.npcs.length : 0;
    const meta = info ? info.biomeLabel : '';
    const tags = [];
    if (info && info.isHub) {
      tags.push('хаб');
    }
    if (info && info.isBorder) {
      tags.push('граница');
    }
    const result = `<div class="chunk-row">
      <div class="chunk-head">
        <span class="chunk-key">${escapeHtml(key)}</span>
        <span class="chunk-biome">${escapeHtml(meta)}${tags.length ? ` · ${escapeHtml(tags.join(' · '))}` : ''}</span>
      </div>
      <div class="chunk-counts">Здания: ${buildings} · Декор: ${decor} · Дорожки: ${paths} · NPC: ${npcs}</div>
      <button type="button" class="btn-small danger-ghost" data-restore-chunk="${escapeHtml(key)}">Вернуть процедурную генерацию</button>
    </div>`;
    html += result;
  }
  customChunksEl.innerHTML = html;
}

function setTool(tool) {
  if (!['select', 'building', 'decor', 'path', 'eraser'].includes(tool)) {
    return;
  }
  const tabForTool = {
    select: 'select',
    building: 'building',
    decor: 'decor',
    path: 'path',
    eraser: 'eraser',
  };
  if (tool !== 'select' && state.selection) {
    state.selection = null;
  }
  const nextTab = tabForTool[tool];
  state.tool = tool;
  if (state.paletteTab !== nextTab) {
    state.paletteTab = nextTab;
    renderPalette();
  }
  updateToolbarState();
  renderSelectionInfo();
  updatePaletteActive();
  updatePreviewAndInspector();
  updateCursor();
  scheduleDraw();
}

// ---------- Инспектор и предпросмотр ----------

function describeTileContent(tx, ty) {
  if (!isPlayableTile(tx, ty)) {
    return '—';
  }
  const local = worldToChunkLocal(tx, ty);
  const chunk = state.doc.chunks[chunkKey(local.cx, local.cy)];
  const tags = [];
  if (isRoadLocalTile(local.lx, local.ly)) {
    tags.push('дорога');
  }
  if (chunk) {
    if (Array.isArray(chunk.paths) && chunk.paths.some((p) => p.x === tx && p.y === ty)) {
      tags.push('дорожка');
    }
    if (Array.isArray(chunk.decor) && chunk.decor.some((d) => decorContainsTile(d, tx, ty))) {
      tags.push('декор');
    }
    if (Array.isArray(chunk.buildings) && chunk.buildings.some((b) => buildingContainsTile(b, tx, ty))) {
      tags.push('здание');
    }
    if (Array.isArray(chunk.npcs)) {
      for (const npc of chunk.npcs) {
        if (isPlainObject(npc) && npc.x === tx && npc.y === ty) {
          tags.push(describeNpc(npc));
        }
      }
    }
  }
  return tags.length ? tags.join(' · ') : 'свободный тайл';
}

function computePreview() {
  const hover = state.hover;
  if (!hover || !hover.inside) {
    return null;
  }
  const tx = hover.tx;
  const ty = hover.ty;

  if (state.tool === 'building') {
    const tpl = getBuildingTemplate(state.buildingTemplateId);
    if (!tpl) {
      return null;
    }
    const candidate = {
      template: tpl.template,
      variant: tpl.variant,
      x: tx,
      y: ty,
      facing: state.facing,
    };
    const res = validateBuildingPlacement(state.doc, candidate);
    return { tool: 'building', tpl, candidate, res };
  }

  if (state.tool === 'decor') {
    const tpl = getDecorTemplate(state.decorTemplateId);
    if (!tpl) {
      return null;
    }
    const candidate = { template: tpl.id, x: tx, y: ty };
    const res = validateDecorPlacement(state.doc, candidate);
    return { tool: 'decor', tpl, candidate, res };
  }

  if (state.tool === 'path') {
    const res = validatePathPlacement(state.doc, tx, ty);
    return { tool: 'path', tx, ty, res };
  }

  if (state.tool === 'eraser') {
    const target = findEraserTarget(state.doc, tx, ty);
    return { tool: 'eraser', target };
  }

  if (state.tool === 'select') {
    const target = findBuildingAtScreen(hover.sx, hover.sy);
    return { tool: 'select', target };
  }

  return null;
}

function eraserTargetLabel(target) {
  if (!target) {
    return null;
  }
  if (target.type === 'decor') {
    const tpl = target.tpl || getDecorTemplate(target.item.template);
    return `декор «${tpl ? tpl.label : target.item.template}»`;
  }
  if (target.type === 'building') {
    const tpl = target.tpl || getBuildingTemplateByParts(target.item.template, target.item.variant);
    return `здание «${tpl ? tpl.name : target.item.template}»`;
  }
  if (target.type === 'path') {
    return 'дорожку';
  }
  return null;
}

function renderHoverInfo() {
  const hover = state.hover;
  if (!hover) {
    hoverCoordsEl.textContent = '—';
    hoverChunkEl.textContent = '—';
    hoverTileEl.textContent = '—';
    return;
  }

  hoverCoordsEl.textContent = hover.inside
    ? `x: ${hover.tx}, y: ${hover.ty}`
    : `x: ${hover.tx}, y: ${hover.ty} (вне мира)`;

  if (!hover.inside) {
    hoverChunkEl.textContent = '—';
    hoverTileEl.textContent = '—';
    return;
  }

  const local = worldToChunkLocal(hover.tx, hover.ty);
  const info = getChunkInfo(local.cx, local.cy);
  const key = chunkKey(local.cx, local.cy);
  const isCustom = Object.prototype.hasOwnProperty.call(state.doc.chunks, key);
  const parts = [`${local.cx},${local.cy}`, info ? info.biomeLabel : '—'];
  if (info && info.isHub) {
    parts.push('хаб');
  }
  if (info && info.isBorder) {
    parts.push('граница (телепорт)');
  }
  parts.push(isCustom ? 'ручной чанк' : 'процедурный чанк');
  hoverChunkEl.textContent = parts.join(' · ');
  hoverTileEl.textContent = describeTileContent(hover.tx, hover.ty);
}

function renderPreviewInfo() {
  previewInfoEl.classList.remove('ok', 'bad', 'warn');
  const hover = state.hover;
  if (!hover || !hover.inside) {
    previewInfoEl.textContent = 'Наведите курсор на игровой мир (координаты от -512 до 639 по обеим осям).';
    return;
  }

  const preview = state.preview;
  const tileNpcs = findNpcsAtTile(state.doc, hover.tx, hover.ty);
  let text = '—';
  let tone = '';

  if (preview) {
    if (preview.tool === 'building') {
      const { tpl, candidate, res } = preview;
      const base = `${tpl.name} (${tpl.width}×${tpl.height}, ${tpl.stories} ${storiesWord(tpl.stories)}), фасад: ${FACING_LABELS[candidate.facing]}`;
      if (res.ok) {
        tone = 'ok';
        text = `${base} — можно разместить. Подход к двери: (${res.approach.x}, ${res.approach.y}).`;
      } else {
        tone = 'bad';
        text = `${base} — нельзя: ${res.reason}.`;
      }
    } else if (preview.tool === 'decor') {
      const { tpl, candidate, res } = preview;
      const base = `${tpl.label} (${tpl.widthPx}×${tpl.heightPx} px), тайл (${candidate.x}, ${candidate.y})`;
      if (res.ok) {
        tone = 'ok';
        text = `${base} — можно разместить.`;
      } else {
        tone = 'bad';
        text = `${base} — нельзя: ${res.reason}.`;
      }
    } else if (preview.tool === 'path') {
      if (preview.res.ok) {
        tone = 'ok';
        text = `Дорожка (${preview.tx}, ${preview.ty}) — можно рисовать.`;
      } else if (preview.res.duplicate) {
        tone = 'warn';
        text = `Дорожка (${preview.tx}, ${preview.ty}) — уже существует.`;
      } else {
        tone = 'bad';
        text = `Дорожка (${preview.tx}, ${preview.ty}) — нельзя: ${preview.res.reason}.`;
      }
    } else if (preview.tool === 'eraser') {
      if (preview.target) {
        tone = 'warn';
        text = `Под курсором: ${eraserTargetLabel(preview.target)} — будет удалено.`;
      } else if (tileNpcs.length) {
        tone = 'warn';
        text = 'Зданий, декора и дорожек под курсором нет — ластик не удаляет NPC.';
      } else {
        text = 'Под курсором нет объекта для удаления.';
      }
    } else if (preview.tool === 'select') {
      if (preview.target) {
        const { building, tpl } = preview.target;
        const facing = BUILDING_FACINGS.includes(building.facing) ? building.facing : 'down';
        const customName = hasNonEmptyString(building.name) ? `, название: «${building.name}»` : '';
        const interiorCount = getBuildingInteriorNpcs(building).length;
        const interiorPart = interiorCount > 0 ? `, NPC внутри: ${interiorCount}` : '';
        tone = 'ok';
        text = `Здание «${tpl.name}»${customName} (${tpl.width}×${tpl.height}), фасад: ${FACING_LABELS[facing]}${interiorPart} — ЛКМ выбрать.`;
      } else {
        text = 'Кликните по зданию, чтобы выбрать его и изменить фасад.';
      }
    }
  }

  if (tileNpcs.length) {
    const npcText = tileNpcs.map(describeNpc).join('; ');
    text += `${text && text !== '—' ? ' ' : ''}${npcText} (NPC только для просмотра).`;
  }
  if (tone) {
    previewInfoEl.classList.add(tone);
  }
  previewInfoEl.textContent = text;
}

function renderSelectionInfo() {
  const selected = resolveSelection();
  if (!selected) {
    selectionEmptyEl.classList.remove('hidden');
    selectionDetailsEl.classList.add('hidden');
    selDeleteBtn.disabled = true;
    return;
  }
  const { building, chunkKey: key } = selected;
  const tpl = getBuildingTemplateByParts(building.template, building.variant);
  const facing = BUILDING_FACINGS.includes(building.facing) ? building.facing : 'down';
  const approach = doorApproachForBuilding(building, getBuildingFootprint(building));
  const hasName = hasNonEmptyString(building.name);
  const interiorNpcs = getBuildingInteriorNpcs(building);
  const hasInteriorNpcs = interiorNpcs.length > 0;
  selectionEmptyEl.classList.add('hidden');
  selectionDetailsEl.classList.remove('hidden');
  selDeleteBtn.disabled = false;
  selTemplateEl.textContent = tpl ? tpl.name : building.template;
  selVariantEl.textContent = String(building.variant);
  selNameRowEl.classList.toggle('hidden', !hasName);
  selNameEl.textContent = hasName ? building.name : '—';
  selNpcsRowEl.classList.toggle('hidden', !hasInteriorNpcs);
  selNpcsEl.textContent = hasInteriorNpcs
    ? `${interiorNpcs.length}: ${interiorNpcs.map(describeNpc).join('; ')}`
    : '—';
  selSizeEl.textContent = tpl ? `${tpl.width}×${tpl.height} тайлов` : '—';
  selCoordsEl.textContent = `x: ${building.x}, y: ${building.y}`;
  selChunkEl.textContent = key;
  selFacingEl.textContent = `${FACING_LABELS[facing] || facing} (${facing})`;
  selApproachEl.textContent = approach ? `(${approach.x}, ${approach.y})` : '—';
}

function updatePreviewAndInspector() {
  state.preview = computePreview();
  renderHoverInfo();
  renderPreviewInfo();
  renderSelectionInfo();
  scheduleDraw();
}

function refreshUi() {
  syncSelectionWithDoc();
  updateToolbarState();
  updateDirtyBadge();
  updateStats();
  updatePaletteActive();
  renderCustomChunks();
  updateMapInfo();
  renderSelectionInfo();
  updatePreviewAndInspector();
  scheduleDraw();
}

// ---------- Действия редактирования ----------

function placeBuildingAtHover() {
  const hover = state.hover;
  if (!hover || !hover.inside) {
    return;
  }
  const tpl = getBuildingTemplate(state.buildingTemplateId);
  if (!tpl) {
    return;
  }
  const candidate = {
    template: tpl.template,
    variant: tpl.variant,
    x: hover.tx,
    y: hover.ty,
    facing: state.facing,
  };
  const res = validateBuildingPlacement(state.doc, candidate);
  if (!res.ok) {
    setStatus(`Нельзя разместить здание: ${res.reason}`, 'error');
    return;
  }
  pushHistory();
  const chunk = ensureChunk(state.doc, res.chunk.cx, res.chunk.cy);
  chunk.buildings.push(candidate);
  const footprint = tileRectToPx({
    x: candidate.x,
    y: candidate.y,
    w: tpl.width,
    h: tpl.height,
  });
  chunk.paths = chunk.paths.filter((p) => {
    const tile = tilePxRect(p.x, p.y);
    return !rectsOverlap(tile, footprint);
  });
  setStatus(`Здание «${tpl.name}» размещено в (${candidate.x}, ${candidate.y})`, 'success');
  refreshUi();
}

function updateStateFacing(value) {
  if (!BUILDING_FACINGS.includes(value)) {
    return;
  }
  state.facing = value;
  facingSelect.value = value;
  updatePreviewAndInspector();
  scheduleDraw();
}

function setSelectedBuildingFacing(newFacing) {
  const selected = resolveSelection();
  if (!selected) {
    return false;
  }
  if (!BUILDING_FACINGS.includes(newFacing)) {
    return false;
  }
  const { building, chunkKey: key } = selected;
  const currentFacing = BUILDING_FACINGS.includes(building.facing) ? building.facing : 'down';
  if (newFacing === currentFacing) {
    state.facing = currentFacing;
    facingSelect.value = currentFacing;
    return true;
  }
  const res = validateFacingChange(state.doc, key, building, newFacing);
  if (!res.ok) {
    state.facing = currentFacing;
    facingSelect.value = currentFacing;
    setStatus(`Нельзя изменить фасад: ${res.reason}`, 'error');
    return false;
  }
  pushHistory();
  building.facing = newFacing;
  state.facing = newFacing;
  refreshUi();
  setStatus(
    `Фасад здания изменён: ${FACING_LABELS[newFacing]} · подход к двери (${res.approach.x}, ${res.approach.y})`,
    'success',
  );
  return true;
}

function deleteSelectedBuilding() {
  const selected = resolveSelection();
  if (!selected) {
    setStatus('Здание не выбрано', 'info');
    return;
  }
  const index = selected.chunk.buildings.indexOf(selected.building);
  if (index < 0) {
    state.selection = null;
    refreshUi();
    return;
  }
  pushHistory();
  selected.chunk.buildings.splice(index, 1);
  state.selection = null;
  refreshUi();
  setStatus('Выбранное здание удалено', 'info');
}

function cycleFacing() {
  const order = ['down', 'right', 'up', 'left'];
  const selected = resolveSelection();
  if (selected) {
    const current = BUILDING_FACINGS.includes(selected.building.facing) ? selected.building.facing : 'down';
    const next = order[(order.indexOf(current) + 1) % order.length];
    setSelectedBuildingFacing(next);
    return;
  }
  const current = BUILDING_FACINGS.includes(state.facing) ? state.facing : 'down';
  const next = order[(order.indexOf(current) + 1) % order.length];
  state.facing = next;
  facingSelect.value = next;
  updatePreviewAndInspector();
  scheduleDraw();
  setStatus(`Фасад для размещения: ${FACING_LABELS[next]}`, 'info');
}

function handleSelectClick(event) {
  const { sx, sy } = eventToCanvasPoint(event);
  const hit = findBuildingAtScreen(sx, sy);
  if (!hit) {
    state.selection = null;
    const hover = state.hover;
    if (hover && hover.inside) {
      setStatus(`Выбор снят · под курсором: ${describeTileContent(hover.tx, hover.ty)}`, 'info');
    } else {
      setStatus('Выбор снят', 'info');
    }
    refreshUi();
    return;
  }
  state.selection = selectionKeyForBuilding(hit.chunkKey, hit.building);
  state.facing = BUILDING_FACINGS.includes(hit.building.facing) ? hit.building.facing : 'down';
  refreshUi();
  const customName = hasNonEmptyString(hit.building.name) ? ` «${hit.building.name}»` : '';
  setStatus(
    `Выбрано здание «${hit.tpl.name}»${customName} в (${hit.building.x}, ${hit.building.y}) · фасад: ${FACING_LABELS[state.facing]}`,
    'info',
  );
}

function placeDecorAtHover() {
  const hover = state.hover;
  if (!hover || !hover.inside) {
    return;
  }
  const tpl = getDecorTemplate(state.decorTemplateId);
  if (!tpl) {
    return;
  }
  const candidate = { template: tpl.id, x: hover.tx, y: hover.ty };
  const res = validateDecorPlacement(state.doc, candidate);
  if (!res.ok) {
    setStatus(`Нельзя разместить декор: ${res.reason}`, 'error');
    return;
  }
  pushHistory();
  const chunk = ensureChunk(state.doc, res.chunk.cx, res.chunk.cy);
  chunk.decor.push(candidate);
  setStatus(`Декор «${tpl.label}» размещён в (${candidate.x}, ${candidate.y})`, 'success');
  refreshUi();
}

function attemptPaintPath(tx, ty, fromPointerDown) {
  const drag = state.dragging;
  if (!drag || drag.type !== 'stroke' || drag.kind !== 'path') {
    return false;
  }
  const res = validatePathPlacement(state.doc, tx, ty);
  if (!res.ok) {
    if (fromPointerDown && !res.duplicate) {
      setStatus(`Нельзя положить дорожку: ${res.reason}`, 'error');
    }
    return false;
  }
  if (!drag.changed) {
    pushHistory();
    drag.changed = true;
  }
  const chunk = ensureChunk(state.doc, res.cx, res.cy);
  chunk.paths.push({ x: tx, y: ty });
  drag.added += 1;
  scheduleDraw();
  return true;
}

function attemptEraseAt(tx, ty, fromPointerDown) {
  const drag = state.dragging;
  if (!drag || drag.type !== 'stroke' || drag.kind !== 'eraser') {
    return false;
  }
  const target = findEraserTarget(state.doc, tx, ty);
  if (!target) {
    if (fromPointerDown) {
      if (findNpcsAtTile(state.doc, tx, ty).length) {
        setStatus('Ластик не удаляет NPC — измените список NPC в JSON-файле карты', 'info');
      } else {
        setStatus('Под курсором нет объекта для удаления', 'info');
      }
    }
    return false;
  }
  if (!drag.changed) {
    pushHistory();
    drag.changed = true;
  }
  const chunk = state.doc.chunks[target.chunkKey];
  if (chunk && Array.isArray(chunk[target.collection])) {
    chunk[target.collection].splice(target.index, 1);
  }
  drag.removed += 1;
  scheduleDraw();
  return true;
}

function tileLine(x0, y0, x1, y1) {
  const tiles = [];
  const dx = Math.abs(x1 - x0);
  const dy = -Math.abs(y1 - y0);
  const sx = x0 < x1 ? 1 : -1;
  const sy = y0 < y1 ? 1 : -1;
  let err = dx + dy;
  let x = x0;
  let y = y0;
  while (true) {
    tiles.push({ x, y });
    if (x === x1 && y === y1) {
      break;
    }
    const e2 = 2 * err;
    if (e2 >= dy) {
      err += dy;
      x += sx;
    }
    if (e2 <= dx) {
      err += dx;
      y += sy;
    }
  }
  return tiles;
}

// ---------- Файловые операции ----------

async function loadConfig() {
  try {
    const res = await fetch('/api/config', { cache: 'no-store' });
    if (!res.ok) {
      return;
    }
    const data = await res.json();
    if (data && typeof data.mapPath === 'string' && data.mapPath.trim()) {
      state.mapPath = data.mapPath;
      mapPathEl.textContent = state.mapPath;
    }
  } catch {
    // Конфигурация необязательна: остаётся путь по умолчанию.
  }
}

async function loadFromServer({ initial = false } = {}) {
  if (!initial && isDirty()) {
    const confirmed = window.confirm('Несохранённые изменения будут потеряны. Загрузить карту с диска?');
    if (!confirmed) {
      return;
    }
  }
  try {
    const res = await fetch('/api/map', { cache: 'no-store' });
    if (!res.ok) {
      throw new Error(`HTTP ${res.status}`);
    }
    const raw = await res.json();
    const { doc, warnings } = normalizeDocInput(raw);
    state.doc = doc;
    state.savedSnapshot = serializeDoc(doc);
    state.undoStack.length = 0;
    state.redoStack.length = 0;
    state.dragging = null;
    state.selection = null;
    hideBanner();
    refreshUi();
    if (warnings.length) {
      const shown = warnings.slice(0, 3).join('; ');
      const tail = warnings.length > 3 ? ` и ещё ${warnings.length - 3}` : '';
      showBanner(`Карта загружена с предупреждениями: ${shown}${tail}.`);
      setStatus('Карта загружена с предупреждениями', 'warning');
    } else {
      setStatus(initial ? 'Карта загружена с сервера' : 'Карта загружена с диска', 'success');
    }
    if (initial) {
      fitView();
    }
    updateCursor();
  } catch (error) {
    if (initial) {
      const doc = createDefaultDoc();
      state.doc = doc;
      state.savedSnapshot = serializeDoc(doc);
      state.undoStack.length = 0;
      state.redoStack.length = 0;
      state.selection = null;
      refreshUi();
      fitView();
      showBanner(
        `Не удалось загрузить карту с сервера (${error.message}). Запущен ли локальный сервер редактора? Доступны импорт/экспорт JSON; сохранение заработает после запуска «npm run map:editor».`,
      );
      setStatus('Ошибка загрузки карты — открыта пустая карта', 'error');
    } else {
      showBanner(`Не удалось загрузить карту: ${error.message}`);
      setStatus('Ошибка загрузки карты', 'error');
    }
  }
}

async function saveToServer() {
  if (state.dragging) {
    finishDrag();
  }
  const payload = normalizeForSave(state.doc);
  saveBtn.disabled = true;
  setStatus('Сохранение на диск…', 'info');
  try {
    const res = await fetch('/api/map', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload),
    });
    let data = null;
    try {
      data = await res.json();
    } catch {
      data = null;
    }
    if (!res.ok || !data || data.ok !== true) {
      const reason = data && data.error ? data.error : `HTTP ${res.status}`;
      throw new Error(reason);
    }
    state.doc = payload;
    if (typeof data.path === 'string' && data.path.trim()) {
      state.mapPath = data.path;
    }
    state.savedSnapshot = serializeDoc(state.doc);
    hideBanner();
    refreshUi();
    setStatus(`Сохранено: ${state.mapPath} · сервер прочитает карту при следующем запуске`, 'success');
  } catch (error) {
    showBanner(`Не удалось сохранить карту: ${error.message}`);
    setStatus('Ошибка сохранения карты', 'error');
  } finally {
    saveBtn.disabled = false;
  }
}

function exportJson() {
  const text = `${serializeDoc(state.doc)}\n`;
  const blob = new Blob([text], { type: 'application/json' });
  const url = URL.createObjectURL(blob);
  const link = document.createElement('a');
  link.href = url;
  link.download = 'custom-map.json';
  document.body.appendChild(link);
  link.click();
  link.remove();
  window.setTimeout(() => URL.revokeObjectURL(url), 1000);
  setStatus('Файл custom-map.json экспортирован', 'info');
}

async function importJsonFile(file) {
  try {
    const text = await file.text();
    let raw;
    try {
      raw = JSON.parse(text.replace(/^\uFEFF/, ''));
    } catch (error) {
      throw new Error(`некорректный JSON: ${error.message}`);
    }
    const { doc, warnings } = normalizeDocInput(raw);
    if (isDirty()) {
      const confirmed = window.confirm(
        'Заменить текущую карту импортированным файлом? Несохранённые изменения будут потеряны.',
      );
      if (!confirmed) {
        return;
      }
    }
    state.doc = doc;
    state.undoStack.length = 0;
    state.redoStack.length = 0;
    state.dragging = null;
    state.selection = null;
    hideBanner();
    refreshUi();
    if (warnings.length) {
      const shown = warnings.slice(0, 3).join('; ');
      const tail = warnings.length > 3 ? ` и ещё ${warnings.length - 3}` : '';
      showBanner(`Импорт выполнен с предупреждениями: ${shown}${tail}.`);
      setStatus(`Импортировано чанков: ${Object.keys(doc.chunks).length} (с предупреждениями)`, 'warning');
    } else {
      setStatus(
        `Импортировано чанков: ${Object.keys(doc.chunks).length}. Не забудьте сохранить карту на диск.`,
        'success',
      );
    }
  } catch (error) {
    showBanner(`Ошибка импорта: ${error.message}`);
    setStatus('Ошибка импорта', 'error');
  }
}

function createNewMap() {
  if (!window.confirm('Очистить все ручные чанки? Все размещённые объекты будут удалены.')) {
    return;
  }
  if (state.dragging) {
    finishDrag();
  }
  pushHistory();
  state.doc = { version: 1, enabled: state.doc.enabled, chunks: {} };
  state.selection = null;
  hideBanner();
  refreshUi();
  setStatus('Ручные чанки очищены', 'info');
}

// ---------- Камера и координаты ----------

function screenToWorldTilePos(sx, sy) {
  return {
    fx: (sx - state.offsetX) / state.zoom + TILE_MIN,
    fy: (sy - state.offsetY) / state.zoom + TILE_MIN,
  };
}

function worldPxToScreen(px, py) {
  return {
    x: state.offsetX + (px / TILE_SIZE - TILE_MIN) * state.zoom,
    y: state.offsetY + (py / TILE_SIZE - TILE_MIN) * state.zoom,
  };
}

function tileToScreenRect(tx, ty, tw = 1, th = 1) {
  return {
    x: state.offsetX + (tx - TILE_MIN) * state.zoom,
    y: state.offsetY + (ty - TILE_MIN) * state.zoom,
    w: tw * state.zoom,
    h: th * state.zoom,
  };
}

function chunkScreenRect(cx, cy) {
  return tileToScreenRect(cx * CHUNK_TILES, cy * CHUNK_TILES, CHUNK_TILES, CHUNK_TILES);
}

function updateZoomLabel() {
  zoomLabel.textContent = `${state.zoom.toFixed(2)} px/тайл`;
}

function fitView() {
  if (viewW <= 0 || viewH <= 0) {
    return;
  }
  const padding = 18;
  const zx = (viewW - padding * 2) / WORLD_TILES;
  const zy = (viewH - padding * 2) / WORLD_TILES;
  state.zoom = clamp(Math.min(zx, zy), ZOOM_MIN, ZOOM_MAX);
  state.offsetX = (viewW - WORLD_TILES * state.zoom) / 2;
  state.offsetY = (viewH - WORLD_TILES * state.zoom) / 2;
  updateZoomLabel();
  updatePreviewAndInspector();
  scheduleDraw();
}

function zoomAt(sx, sy, factor) {
  const oldZoom = state.zoom;
  const newZoom = clamp(oldZoom * factor, ZOOM_MIN, ZOOM_MAX);
  if (newZoom === oldZoom) {
    return;
  }
  const relX = (sx - state.offsetX) / oldZoom;
  const relY = (sy - state.offsetY) / oldZoom;
  state.zoom = newZoom;
  state.offsetX = sx - relX * newZoom;
  state.offsetY = sy - relY * newZoom;
  updateZoomLabel();
  scheduleDraw();
}

function resizeCanvas() {
  const rect = canvasWrap.getBoundingClientRect();
  const oldW = viewW;
  const oldH = viewH;
  viewW = Math.max(1, Math.floor(rect.width));
  viewH = Math.max(1, Math.floor(rect.height));
  dpr = Math.max(1, window.devicePixelRatio || 1);
  const targetW = Math.round(viewW * dpr);
  const targetH = Math.round(viewH * dpr);
  if (canvas.width !== targetW || canvas.height !== targetH) {
    canvas.width = targetW;
    canvas.height = targetH;
  }
  if (!state.fittedOnce) {
    state.fittedOnce = true;
    fitView();
  } else if (oldW > 0 && oldH > 0) {
    state.offsetX += (viewW - oldW) / 2;
    state.offsetY += (viewH - oldH) / 2;
  }
  scheduleDraw();
}

// ---------- Отрисовка ----------

function scheduleDraw() {
  if (rafPending) {
    return;
  }
  rafPending = true;
  window.requestAnimationFrame(() => {
    rafPending = false;
    draw();
  });
}

function drawDecorCountBadge(context, cr, count) {
  const label = `Д${count}`;
  context.save();
  context.font = '600 10px system-ui, -apple-system, "Segoe UI", sans-serif';
  context.textAlign = 'left';
  context.textBaseline = 'middle';
  const width = Math.ceil(context.measureText(label).width) + 20;
  const x = cr.x + 4;
  const y = cr.y + cr.h - 19;
  if (x + width >= 0 && x <= viewW && y + 15 >= 0 && y <= viewH) {
    context.fillStyle = 'rgba(8, 10, 14, 0.72)';
    context.fillRect(x, y, width, 15);
    context.fillStyle = '#9fc5a8';
    context.fillRect(x + 5, y + 5, 5, 5);
    context.fillStyle = '#e8edf5';
    context.fillText(label, x + 14, y + 8);
  }
  context.restore();
}

function drawDecorIcon(context, id, cx, cy, w, h) {
  const hw = w / 2;
  const hh = h / 2;
  const minDim = Math.min(w, h);
  context.save();
  context.lineJoin = 'round';

  switch (id) {
    case 'fir': {
      context.fillStyle = '#2f7d4a';
      context.strokeStyle = '#a7e3b7';
      context.lineWidth = 1;
      context.beginPath();
      context.moveTo(cx, cy - hh);
      context.lineTo(cx + hw, cy + hh * 0.42);
      context.lineTo(cx + hw * 0.52, cy + hh * 0.42);
      context.lineTo(cx + hw * 0.82, cy + hh);
      context.lineTo(cx - hw * 0.82, cy + hh);
      context.lineTo(cx - hw * 0.52, cy + hh * 0.42);
      context.lineTo(cx - hw, cy + hh * 0.42);
      context.closePath();
      context.fill();
      context.stroke();
      break;
    }
    case 'snowdrift': {
      context.fillStyle = '#dbe8f2';
      context.strokeStyle = '#8fb0c9';
      context.lineWidth = 1;
      context.beginPath();
      context.ellipse(cx, cy, hw, hh * 0.85, 0, 0, Math.PI * 2);
      context.fill();
      context.stroke();
      break;
    }
    case 'snowman': {
      context.fillStyle = '#f2f7fb';
      context.strokeStyle = '#9fb4c8';
      context.lineWidth = 1;
      const lower = Math.max(2, Math.min(hw, hh) * 0.82);
      const upper = lower * 0.68;
      context.beginPath();
      context.arc(cx, cy + hh * 0.32, lower, 0, Math.PI * 2);
      context.fill();
      context.stroke();
      context.beginPath();
      context.arc(cx, cy - hh * 0.25, upper, 0, Math.PI * 2);
      context.fill();
      context.stroke();
      break;
    }
    case 'bench': {
      context.fillStyle = '#a9743f';
      context.strokeStyle = '#e2b27c';
      context.lineWidth = 1;
      context.fillRect(cx - hw, cy - hh * 0.28, w, Math.max(2, h * 0.34));
      context.strokeRect(cx - hw + 0.5, cy - hh * 0.28 + 0.5, Math.max(1, w - 1), Math.max(1, h * 0.34 - 1));
      context.beginPath();
      context.moveTo(cx - hw * 0.7, cy + hh * 0.2);
      context.lineTo(cx - hw * 0.7, cy + hh);
      context.moveTo(cx + hw * 0.7, cy + hh * 0.2);
      context.lineTo(cx + hw * 0.7, cy + hh);
      context.stroke();
      break;
    }
    case 'lamp': {
      const r = Math.max(2, minDim * 0.3);
      context.fillStyle = 'rgba(255, 215, 106, 0.22)';
      context.beginPath();
      context.arc(cx, cy, r * 1.7, 0, Math.PI * 2);
      context.fill();
      context.fillStyle = '#ffd76a';
      context.strokeStyle = '#7a5a12';
      context.lineWidth = 1;
      context.beginPath();
      context.arc(cx, cy, r, 0, Math.PI * 2);
      context.fill();
      context.stroke();
      break;
    }
    case 'festive_lamp': {
      const r = Math.max(2, minDim * 0.26);
      context.strokeStyle = '#ffbf47';
      context.lineWidth = 1.2;
      context.beginPath();
      for (let i = 0; i < 8; i += 1) {
        const angle = (Math.PI / 4) * i;
        const inner = r * 1.35;
        const outer = r * 1.95;
        context.moveTo(cx + Math.cos(angle) * inner, cy + Math.sin(angle) * inner);
        context.lineTo(cx + Math.cos(angle) * outer, cy + Math.sin(angle) * outer);
      }
      context.stroke();
      context.fillStyle = '#ffcf5c';
      context.strokeStyle = '#8a5a12';
      context.beginPath();
      context.arc(cx, cy, r, 0, Math.PI * 2);
      context.fill();
      context.stroke();
      break;
    }
    case 'cart': {
      context.fillStyle = '#9b6a3a';
      context.strokeStyle = '#e0b27d';
      context.lineWidth = 1;
      context.fillRect(cx - hw, cy - hh * 0.65, w, hh * 0.95);
      context.strokeRect(cx - hw + 0.5, cy - hh * 0.65 + 0.5, Math.max(1, w - 1), Math.max(1, hh * 0.95 - 1));
      context.fillStyle = '#4b3624';
      const wheelR = Math.max(1.2, minDim * 0.14);
      context.beginPath();
      context.arc(cx - hw * 0.55, cy + hh * 0.55, wheelR, 0, Math.PI * 2);
      context.arc(cx + hw * 0.55, cy + hh * 0.55, wheelR, 0, Math.PI * 2);
      context.fill();
      break;
    }
    case 'sign': {
      context.fillStyle = '#d9b17a';
      context.strokeStyle = '#fff1cf';
      context.lineWidth = 1;
      const bw = Math.max(4, w * 0.85);
      const bh = Math.max(4, h * 0.62);
      context.fillRect(cx - bw / 2, cy - hh, bw, bh);
      context.strokeRect(cx - bw / 2 + 0.5, cy - hh + 0.5, Math.max(1, bw - 1), Math.max(1, bh - 1));
      context.beginPath();
      context.moveTo(cx, cy - hh + bh);
      context.lineTo(cx, cy + hh);
      context.stroke();
      break;
    }
    case 'fountain': {
      const r = Math.max(3, minDim * 0.46);
      context.fillStyle = '#3f7fc4';
      context.strokeStyle = '#a9d4ff';
      context.lineWidth = 1.2;
      context.beginPath();
      context.arc(cx, cy, r, 0, Math.PI * 2);
      context.fill();
      context.stroke();
      context.strokeStyle = 'rgba(210, 240, 255, 0.75)';
      context.beginPath();
      context.arc(cx, cy, r * 0.58, 0, Math.PI * 2);
      context.stroke();
      context.fillStyle = 'rgba(220, 245, 255, 0.8)';
      context.beginPath();
      context.arc(cx, cy, Math.max(1, r * 0.16), 0, Math.PI * 2);
      context.fill();
      break;
    }
    case 'carousel': {
      const r = Math.max(3, minDim * 0.46);
      context.fillStyle = '#d8a23a';
      context.strokeStyle = '#ffe1a1';
      context.lineWidth = 1.2;
      context.beginPath();
      context.arc(cx, cy, r, 0, Math.PI * 2);
      context.fill();
      context.stroke();
      context.strokeStyle = 'rgba(150, 45, 45, 0.75)';
      for (let i = 0; i < 6; i += 1) {
        const angle = (Math.PI / 3) * i;
        context.beginPath();
        context.moveTo(cx, cy);
        context.lineTo(cx + Math.cos(angle) * r, cy + Math.sin(angle) * r);
        context.stroke();
      }
      context.fillStyle = '#fff3c9';
      context.beginPath();
      context.arc(cx, cy, Math.max(1.2, r * 0.2), 0, Math.PI * 2);
      context.fill();
      break;
    }
    case 'ferris_wheel': {
      const r = Math.max(3, minDim * 0.44);
      context.strokeStyle = '#f2c14e';
      context.lineWidth = Math.max(1.2, minDim * 0.1);
      context.beginPath();
      context.arc(cx, cy - hh * 0.08, r, 0, Math.PI * 2);
      context.stroke();
      context.lineWidth = 1;
      context.beginPath();
      for (let i = 0; i < 4; i += 1) {
        const angle = (Math.PI / 4) * i;
        context.moveTo(cx - Math.cos(angle) * r, cy - hh * 0.08 - Math.sin(angle) * r);
        context.lineTo(cx + Math.cos(angle) * r, cy - hh * 0.08 + Math.sin(angle) * r);
      }
      context.stroke();
      context.fillStyle = '#ffe6a8';
      context.beginPath();
      context.arc(cx, cy - hh * 0.08, Math.max(1.2, r * 0.16), 0, Math.PI * 2);
      context.fill();
      break;
    }
    case 'christmas_tree': {
      context.fillStyle = '#2f8f53';
      context.strokeStyle = '#b8f0cb';
      context.lineWidth = 1;
      context.beginPath();
      context.moveTo(cx, cy - hh);
      context.lineTo(cx + hw, cy + hh);
      context.lineTo(cx - hw, cy + hh);
      context.closePath();
      context.fill();
      context.stroke();
      context.fillStyle = '#ffd54a';
      context.beginPath();
      context.arc(cx, cy - hh * 0.92, Math.max(1.4, minDim * 0.13), 0, Math.PI * 2);
      context.fill();
      break;
    }
    case 'ice_rink': {
      context.fillStyle = 'rgba(140, 215, 255, 0.72)';
      context.strokeStyle = '#d7f2ff';
      context.lineWidth = 1.2;
      context.beginPath();
      context.ellipse(cx, cy, hw, hh, 0, 0, Math.PI * 2);
      context.fill();
      context.stroke();
      context.strokeStyle = 'rgba(255, 255, 255, 0.65)';
      context.beginPath();
      context.ellipse(cx, cy, hw * 0.62, hh * 0.55, 0, 0, Math.PI * 2);
      context.stroke();
      break;
    }
    case 'gazebo': {
      context.fillStyle = '#c9a06a';
      context.strokeStyle = '#ffe3b8';
      context.lineWidth = 1;
      context.beginPath();
      context.moveTo(cx, cy - hh);
      context.lineTo(cx + hw, cy - hh * 0.15);
      context.lineTo(cx + hw * 0.78, cy + hh);
      context.lineTo(cx - hw * 0.78, cy + hh);
      context.lineTo(cx - hw, cy - hh * 0.15);
      context.closePath();
      context.fill();
      context.stroke();
      context.fillStyle = '#7f5a35';
      context.fillRect(cx - hw * 0.55, cy + hh * 0.05, Math.max(2, w * 0.22), hh * 0.82);
      break;
    }
    case 'market_stall': {
      context.fillStyle = '#c94f4f';
      context.strokeStyle = '#ffd2c9';
      context.lineWidth = 1;
      context.fillRect(cx - hw, cy - hh, w, Math.max(3, hh * 0.72));
      context.strokeRect(cx - hw + 0.5, cy - hh + 0.5, Math.max(1, w - 1), Math.max(1, hh * 0.72 - 1));
      context.fillStyle = '#f6efe2';
      const stripeW = Math.max(2, w / 5);
      for (let i = 1; i < 5; i += 2) {
        context.fillRect(cx - hw + i * stripeW, cy - hh, Math.min(stripeW, w - i * stripeW), Math.max(3, hh * 0.72));
      }
      context.fillStyle = '#8b5a32';
      context.fillRect(cx - hw * 0.9, cy - hh * 0.05, w * 0.9, hh * 0.72);
      break;
    }
    case 'gift_stack': {
      const boxW = Math.max(3, w * 0.38);
      const boxH = Math.max(3, h * 0.38);
      context.strokeStyle = 'rgba(255, 255, 255, 0.75)';
      context.lineWidth = 1;
      context.fillStyle = '#c94f4f';
      context.fillRect(cx - hw, cy + hh - boxH, boxW, boxH);
      context.strokeRect(cx - hw + 0.5, cy + hh - boxH + 0.5, Math.max(1, boxW - 1), Math.max(1, boxH - 1));
      context.fillStyle = '#3f9a78';
      context.fillRect(cx, cy + hh - boxH * 1.05, boxW, boxH * 1.05);
      context.strokeRect(cx + 0.5, cy + hh - boxH * 1.05 + 0.5, Math.max(1, boxW - 1), Math.max(1, boxH * 1.05 - 1));
      context.fillStyle = '#e2b13c';
      context.fillRect(cx - hw * 0.55, cy - hh, boxW, boxH);
      context.strokeRect(cx - hw * 0.55 + 0.5, cy - hh + 0.5, Math.max(1, boxW - 1), Math.max(1, boxH - 1));
      break;
    }
    case 'candy_cane': {
      context.strokeStyle = '#ff7676';
      context.lineWidth = Math.max(1.6, minDim * 0.2);
      context.beginPath();
      context.moveTo(cx - hw * 0.2, cy + hh);
      context.lineTo(cx - hw * 0.2, cy - hh * 0.2);
      context.arc(cx + hw * 0.2, cy - hh * 0.2, hw * 0.4, Math.PI, 0);
      context.stroke();
      context.strokeStyle = '#fff5f5';
      context.lineWidth = 1;
      context.setLineDash([2, 2]);
      context.beginPath();
      context.moveTo(cx - hw * 0.2, cy + hh);
      context.lineTo(cx - hw * 0.2, cy - hh * 0.2);
      context.arc(cx + hw * 0.2, cy - hh * 0.2, hw * 0.4, Math.PI, 0);
      context.stroke();
      context.setLineDash([]);
      break;
    }
    case 'snow_fort': {
      context.fillStyle = 'rgba(225, 240, 252, 0.85)';
      context.strokeStyle = '#a9c9e2';
      context.lineWidth = 1;
      context.fillRect(cx - hw, cy - hh * 0.6, w, hh * 1.5);
      context.strokeRect(cx - hw + 0.5, cy - hh * 0.6 + 0.5, Math.max(1, w - 1), Math.max(1, hh * 1.5 - 1));
      context.fillStyle = 'rgba(225, 240, 252, 0.9)';
      const blocks = 4;
      const blockW = w / blocks;
      for (let i = 0; i < blocks; i += 2) {
        context.fillRect(cx - hw + i * blockW, cy - hh, blockW, hh * 0.5);
      }
      break;
    }
    case 'sled': {
      context.strokeStyle = '#d95a5a';
      context.lineWidth = 1.4;
      context.beginPath();
      context.moveTo(cx - hw, cy + hh * 0.2);
      context.lineTo(cx + hw * 0.65, cy + hh * 0.2);
      context.quadraticCurveTo(cx + hw, cy + hh * 0.2, cx + hw, cy - hh * 0.25);
      context.moveTo(cx - hw * 0.75, cy + hh * 0.2);
      context.lineTo(cx - hw * 0.75, cy + hh * 0.75);
      context.moveTo(cx + hw * 0.45, cy + hh * 0.2);
      context.lineTo(cx + hw * 0.45, cy + hh * 0.75);
      context.moveTo(cx - hw, cy + hh * 0.75);
      context.lineTo(cx + hw * 0.45, cy + hh * 0.75);
      context.stroke();
      break;
    }
    case 'rubble': {
      context.fillStyle = '#8e939b';
      context.strokeStyle = '#d2d7de';
      context.lineWidth = 1;
      context.beginPath();
      context.moveTo(cx - hw, cy + hh * 0.7);
      context.lineTo(cx - hw * 0.45, cy - hh * 0.6);
      context.lineTo(cx + hw * 0.15, cy - hh * 0.15);
      context.lineTo(cx + hw * 0.65, cy - hh * 0.8);
      context.lineTo(cx + hw, cy + hh * 0.7);
      context.closePath();
      context.fill();
      context.stroke();
      break;
    }
    case 'castle_tower': {
      const bw = Math.max(4, w * 0.72);
      const bh = Math.max(4, h * 0.86);
      const x = cx - bw / 2;
      const y = cy - bh / 2;
      context.fillStyle = '#8f949d';
      context.strokeStyle = '#d8dde5';
      context.lineWidth = 1;
      context.fillRect(x, y + bh * 0.18, bw, bh * 0.82);
      context.strokeRect(x + 0.5, y + bh * 0.18 + 0.5, Math.max(1, bw - 1), Math.max(1, bh * 0.82 - 1));
      const merlon = bw / 5;
      for (let i = 0; i < 5; i += 2) {
        context.fillRect(x + i * merlon, y, merlon, bh * 0.22);
      }
      context.fillStyle = '#30343c';
      context.fillRect(cx - bw * 0.1, cy - bh * 0.05, Math.max(2, bw * 0.2), Math.max(2, bh * 0.26));
      break;
    }
    case 'castle_wall': {
      const bw = Math.max(4, w * 0.94);
      const bh = Math.max(4, h * 0.72);
      const x = cx - bw / 2;
      const y = cy - bh / 2 + hh * 0.1;
      context.fillStyle = '#878c95';
      context.strokeStyle = '#d8dde5';
      context.lineWidth = 1;
      context.fillRect(x, y + bh * 0.22, bw, bh * 0.78);
      context.strokeRect(x + 0.5, y + bh * 0.22 + 0.5, Math.max(1, bw - 1), Math.max(1, bh * 0.78 - 1));
      const merlon = bw / 8;
      for (let i = 0; i < 8; i += 2) {
        context.fillRect(x + i * merlon, y, merlon, bh * 0.24);
      }
      context.strokeStyle = 'rgba(40, 44, 52, 0.55)';
      context.beginPath();
      context.moveTo(x, y + bh * 0.6);
      context.lineTo(x + bw, y + bh * 0.6);
      context.stroke();
      break;
    }
    default: {
      context.fillStyle = '#9aa3b2';
      context.strokeStyle = '#e3e8f0';
      context.lineWidth = 1;
      context.beginPath();
      context.arc(cx, cy, Math.max(2, minDim * 0.4), 0, Math.PI * 2);
      context.fill();
      context.stroke();
    }
  }
  context.restore();
}

function drawFacingMarker(context, facing, x, y, w, h, cx, cy) {
  const minDim = Math.min(w, h);
  const dotR = Math.max(1.4, Math.min(3.2, minDim * 0.14));
  const inset = Math.max(2, Math.min(6, minDim * 0.22));
  let mx = cx;
  let my = cy;
  if (facing === 'down') {
    mx = cx;
    my = y + h - inset;
  } else if (facing === 'up') {
    mx = cx;
    my = y + inset;
  } else if (facing === 'left') {
    mx = x + inset;
    my = cy;
  } else {
    mx = x + w - inset;
    my = cy;
  }
  context.fillStyle = '#ffe08a';
  context.strokeStyle = 'rgba(30, 20, 8, 0.9)';
  context.lineWidth = 1;
  context.beginPath();
  context.arc(mx, my, dotR, 0, Math.PI * 2);
  context.fill();
  context.stroke();

  if (minDim >= 15) {
    const s = Math.max(3, Math.min(6.5, minDim * 0.22));
    context.save();
    context.translate(cx, cy);
    if (facing === 'down') {
      context.rotate(Math.PI / 2);
    } else if (facing === 'up') {
      context.rotate(-Math.PI / 2);
    } else if (facing === 'left') {
      context.rotate(Math.PI);
    }
    context.beginPath();
    context.moveTo(s, 0);
    context.lineTo(-s * 0.7, -s * 0.7);
    context.lineTo(-s * 0.7, s * 0.7);
    context.closePath();
    context.fillStyle = 'rgba(255, 240, 190, 0.85)';
    context.fill();
    context.restore();
  }
}

function drawNpcMarker(context, npc, cx, cy, size, z) {
  const colors = NPC_MARKER_COLORS;
  const headR = Math.max(1.6, size * 0.19);
  const headY = cy - size * 0.2;

  context.save();
  context.lineJoin = 'round';
  context.lineCap = 'round';

  context.fillStyle = colors.halo;
  context.beginPath();
  context.arc(cx, cy, size * 0.55, 0, Math.PI * 2);
  context.fill();

  context.fillStyle = colors.body;
  context.strokeStyle = colors.stroke;
  context.lineWidth = Math.max(1, size * 0.08);
  context.beginPath();
  context.moveTo(cx - size * 0.34, cy + size * 0.34);
  context.quadraticCurveTo(cx - size * 0.3, cy + size * 0.02, cx - size * 0.12, cy - size * 0.02);
  context.lineTo(cx + size * 0.12, cy - size * 0.02);
  context.quadraticCurveTo(cx + size * 0.3, cy + size * 0.02, cx + size * 0.34, cy + size * 0.34);
  context.closePath();
  context.fill();
  context.stroke();

  context.fillStyle = colors.head;
  context.beginPath();
  context.arc(cx, headY, headR, 0, Math.PI * 2);
  context.fill();
  context.stroke();

  const facing = normalizeNpcFacing(npc.facing) || 'down';
  const dirX = facing === 'left' ? -1 : facing === 'right' ? 1 : 0;
  const dirY = facing === 'up' ? -1 : facing === 'down' ? 1 : 0;
  context.fillStyle = colors.stroke;
  context.beginPath();
  context.arc(cx + dirX * headR * 0.8, headY + dirY * headR * 0.8, Math.max(0.9, size * 0.06), 0, Math.PI * 2);
  context.fill();

  if (z >= 12) {
    const label = hasNonEmptyString(npc.name) ? npc.name : getNpcRoleLabel(npc.role);
    context.font = '500 10px system-ui, -apple-system, "Segoe UI", sans-serif';
    context.textAlign = 'left';
    context.textBaseline = 'middle';
    const tw = context.measureText(label).width;
    const ly = cy + size * 0.5 + 9;
    if (ly < viewH - 2) {
      const lx = Math.max(2, Math.min(viewW - tw - 8, cx - tw / 2));
      context.fillStyle = colors.labelBg;
      context.fillRect(lx - 3, ly - 7, tw + 6, 14);
      context.fillStyle = colors.labelText;
      context.fillText(label, lx, ly);
    }
  }

  context.restore();
}

function drawBuilding(context, building, tpl, rx, ry, rw, rh, z) {
  const drawW = Math.max(rw, 4);
  const drawH = Math.max(rh, 4);
  const cx = rx + rw / 2;
  const cy = ry + rh / 2;
  const x = cx - drawW / 2;
  const y = cy - drawH / 2;
  const colors = BUILDING_COLORS[tpl.template] || BUILDING_COLORS.house;

  context.fillStyle = colors.fill;
  context.fillRect(x, y, drawW, drawH);

  if (drawW >= 10 && drawH >= 7) {
    const roofH = drawH * 0.36;
    context.fillStyle = colors.roof;
    context.fillRect(x, y, drawW, roofH);

    if (drawW >= 22) {
      context.save();
      context.beginPath();
      context.rect(x, y, drawW, roofH);
      context.clip();
      context.strokeStyle = colors.roofLine;
      context.lineWidth = 1;
      context.beginPath();
      const step = Math.max(5, Math.min(9, drawW / 10));
      for (let lx = x - roofH; lx < x + drawW + roofH; lx += step) {
        context.moveTo(lx, y + roofH);
        context.lineTo(lx + roofH, y);
      }
      context.stroke();
      context.restore();
    }

    if (drawW >= 18 && drawH >= 16) {
      const rows = tpl.stories;
      const cols = Math.max(2, Math.min(6, Math.floor(drawW / 14)));
      const wallTop = y + roofH + 2;
      const wallH = drawH - roofH - 4;
      context.fillStyle = colors.window;
      for (let row = 0; row < rows; row += 1) {
        for (let col = 0; col < cols; col += 1) {
          const cellW = drawW / cols;
          const cellH = wallH / rows;
          const ws = Math.max(2, Math.min(4, Math.min(cellW, cellH) * 0.35));
          const wx = x + (col + 0.5) * cellW - ws / 2;
          const wy = wallTop + (row + 0.5) * cellH - ws / 2;
          context.fillRect(wx, wy, ws, ws);
        }
      }
    }
  }

  context.strokeStyle = colors.stroke;
  context.lineWidth = drawW >= 10 ? 1.5 : 1;
  context.strokeRect(x + 0.5, y + 0.5, Math.max(1, drawW - 1), Math.max(1, drawH - 1));

  const facing = BUILDING_FACINGS.includes(building.facing) ? building.facing : 'down';
  drawFacingMarker(context, facing, x, y, drawW, drawH, cx, cy);

  if (drawW >= 56 && drawH >= 24) {
    const label = tpl.name;
    context.save();
    context.font = '600 11px system-ui, -apple-system, "Segoe UI", sans-serif';
    context.textAlign = 'left';
    context.textBaseline = 'middle';
    const tw = context.measureText(label).width;
    context.fillStyle = 'rgba(10, 13, 18, 0.76)';
    context.fillRect(cx - tw / 2 - 5, cy - 9, tw + 10, 18);
    context.fillStyle = '#f2f5fa';
    context.fillText(label, cx - tw / 2, cy + 0.5);
    context.restore();
  }

  const approach = doorApproachTile(building);
  if (approach && z >= 2) {
    const sr = tileToScreenRect(approach.x, approach.y, 1, 1);
    if (sr.x + sr.w > 0 && sr.x < viewW && sr.y + sr.h > 0 && sr.y < viewH) {
      context.save();
      context.fillStyle = 'rgba(255, 224, 138, 0.18)';
      context.fillRect(sr.x, sr.y, sr.w, sr.h);
      context.strokeStyle = 'rgba(255, 214, 120, 0.68)';
      context.lineWidth = 1;
      context.setLineDash([Math.max(2, z * 0.25), Math.max(2, z * 0.25)]);
      context.strokeRect(sr.x + 0.5, sr.y + 0.5, Math.max(1, sr.w - 1), Math.max(1, sr.h - 1));
      context.restore();
    }
  }
}

function drawSelectionOverlay(context) {
  const selected = resolveSelection();
  if (!selected) {
    return;
  }
  const { building } = selected;
  const tpl = getBuildingTemplateByParts(building.template, building.variant);
  if (!tpl) {
    return;
  }
  const z = state.zoom;
  const rx = state.offsetX + (building.x - TILE_MIN) * z;
  const ry = state.offsetY + (building.y - TILE_MIN) * z;
  const rw = tpl.width * z;
  const rh = tpl.height * z;
  const drawW = Math.max(rw, 4);
  const drawH = Math.max(rh, 4);
  const cx = rx + rw / 2;
  const cy = ry + rh / 2;
  const x = cx - drawW / 2;
  const y = cy - drawH / 2;

  context.save();
  context.fillStyle = 'rgba(224, 160, 76, 0.14)';
  context.fillRect(x, y, drawW, drawH);
  context.strokeStyle = 'rgba(10, 12, 16, 0.85)';
  context.lineWidth = 5;
  context.strokeRect(x, y, drawW, drawH);
  context.strokeStyle = '#ffd37a';
  context.lineWidth = 2.5;
  context.strokeRect(x, y, drawW, drawH);

  const approach = doorApproachTile(building);
  if (approach) {
    const ar = tileToScreenRect(approach.x, approach.y, 1, 1);
    context.fillStyle = 'rgba(255, 224, 138, 0.38)';
    context.fillRect(ar.x, ar.y, ar.w, ar.h);
    context.strokeStyle = 'rgba(10, 12, 16, 0.85)';
    context.lineWidth = 3;
    context.strokeRect(ar.x + 1.5, ar.y + 1.5, Math.max(1, ar.w - 3), Math.max(1, ar.h - 3));
    context.strokeStyle = '#ffe08a';
    context.lineWidth = 1.8;
    context.strokeRect(ar.x + 1.5, ar.y + 1.5, Math.max(1, ar.w - 3), Math.max(1, ar.h - 3));

    const acx = ar.x + ar.w / 2;
    const acy = ar.y + ar.h / 2;
    const dx = acx - cx;
    const dy = acy - cy;
    const len = Math.hypot(dx, dy);
    if (len > 0.01) {
      const ux = dx / len;
      const uy = dy / len;
      context.strokeStyle = 'rgba(10, 12, 16, 0.85)';
      context.lineWidth = 4.5;
      context.beginPath();
      context.moveTo(cx, cy);
      context.lineTo(acx, acy);
      context.stroke();
      context.strokeStyle = '#ffe08a';
      context.lineWidth = 2;
      context.beginPath();
      context.moveTo(cx, cy);
      context.lineTo(acx, acy);
      context.stroke();

      const head = Math.max(5, Math.min(10, z * 0.45));
      const nx = -uy;
      const ny = ux;
      const bx = acx - ux * head;
      const by = acy - uy * head;
      context.fillStyle = '#ffe08a';
      context.strokeStyle = 'rgba(10, 12, 16, 0.85)';
      context.lineWidth = 1.5;
      context.beginPath();
      context.moveTo(acx, acy);
      context.lineTo(bx + nx * head * 0.55, by + ny * head * 0.55);
      context.lineTo(bx - nx * head * 0.55, by - ny * head * 0.55);
      context.closePath();
      context.fill();
      context.stroke();
    }
  }
  context.restore();
}

function drawGhost(context) {
  const preview = state.preview;
  if (!preview) {
    return;
  }
  const z = state.zoom;

  if (preview.tool === 'building' && preview.candidate && preview.tpl) {
    const { candidate, tpl, res } = preview;
    const r = tileToScreenRect(candidate.x, candidate.y, tpl.width, tpl.height);
    const ok = Boolean(res && res.ok);
    context.save();
    context.fillStyle = ok ? 'rgba(72, 187, 120, 0.3)' : 'rgba(229, 62, 62, 0.3)';
    context.fillRect(r.x, r.y, r.w, r.h);
    context.strokeStyle = ok ? '#68d391' : '#fc8181';
    context.lineWidth = 2;
    context.setLineDash([6, 4]);
    context.strokeRect(r.x + 1, r.y + 1, Math.max(0, r.w - 2), Math.max(0, r.h - 2));
    context.setLineDash([]);
    const approach = res && res.approach ? res.approach : doorApproachTile(candidate);
    if (approach) {
      const ar = tileToScreenRect(approach.x, approach.y, 1, 1);
      context.fillStyle = ok ? 'rgba(255, 224, 138, 0.35)' : 'rgba(252, 129, 129, 0.3)';
      context.fillRect(ar.x, ar.y, ar.w, ar.h);
      context.strokeStyle = ok ? '#ffe08a' : '#fc8181';
      context.lineWidth = 1.5;
      context.strokeRect(ar.x + 0.5, ar.y + 0.5, Math.max(1, ar.w - 1), Math.max(1, ar.h - 1));
    }
    context.restore();
    return;
  }

  if (preview.tool === 'decor' && preview.candidate && preview.tpl) {
    const { candidate, tpl, res } = preview;
    const ok = Boolean(res && res.ok);
    const center = worldPxToScreen((candidate.x + 0.5) * TILE_SIZE, (candidate.y + 0.5) * TILE_SIZE);
    const bw = (tpl.widthPx / TILE_SIZE) * z;
    const bh = (tpl.heightPx / TILE_SIZE) * z;
    const drawW = Math.max(bw, 4);
    const drawH = Math.max(bh, 4);
    context.save();
    context.fillStyle = ok ? 'rgba(72, 187, 120, 0.22)' : 'rgba(229, 62, 62, 0.22)';
    context.fillRect(center.x - drawW / 2, center.y - drawH / 2, drawW, drawH);
    context.strokeStyle = ok ? '#68d391' : '#fc8181';
    context.lineWidth = 2;
    context.setLineDash([5, 3]);
    context.strokeRect(
      center.x - drawW / 2 + 0.5,
      center.y - drawH / 2 + 0.5,
      Math.max(1, drawW - 1),
      Math.max(1, drawH - 1),
    );
    context.setLineDash([]);
    const markerScale = Math.max(1, 10 / Math.max(bw, bh, 0.0001));
    context.globalAlpha = 0.8;
    drawDecorIcon(context, tpl.id, center.x, center.y, bw * markerScale, bh * markerScale);
    context.restore();
    return;
  }

  if (preview.tool === 'path') {
    const r = tileToScreenRect(preview.tx, preview.ty, 1, 1);
    const ok = Boolean(preview.res && preview.res.ok);
    const duplicate = Boolean(preview.res && preview.res.duplicate);
    context.save();
    context.fillStyle = ok
      ? 'rgba(72, 187, 120, 0.45)'
      : duplicate
        ? 'rgba(255, 214, 120, 0.35)'
        : 'rgba(229, 62, 62, 0.4)';
    context.fillRect(r.x, r.y, r.w, r.h);
    context.strokeStyle = ok ? '#68d391' : duplicate ? '#ffd878' : '#fc8181';
    context.lineWidth = 1.5;
    context.strokeRect(r.x + 0.5, r.y + 0.5, Math.max(1, r.w - 1), Math.max(1, r.h - 1));
    context.restore();
    return;
  }

  if (preview.tool === 'eraser' && preview.target) {
    const target = preview.target;
    let rect = null;
    if (target.type === 'path') {
      rect = tileToScreenRect(target.item.x, target.item.y, 1, 1);
    } else if (target.type === 'building') {
      const tpl = target.tpl || getBuildingTemplateByParts(target.item.template, target.item.variant);
      if (tpl) {
        rect = tileToScreenRect(target.item.x, target.item.y, tpl.width, tpl.height);
      }
    } else if (target.type === 'decor') {
      const tpl = target.tpl || getDecorTemplate(target.item.template);
      if (tpl) {
        const center = worldPxToScreen((target.item.x + 0.5) * TILE_SIZE, (target.item.y + 0.5) * TILE_SIZE);
        const bw = Math.max((tpl.widthPx / TILE_SIZE) * z, 4);
        const bh = Math.max((tpl.heightPx / TILE_SIZE) * z, 4);
        rect = { x: center.x - bw / 2, y: center.y - bh / 2, w: bw, h: bh };
      } else {
        rect = tileToScreenRect(target.item.x, target.item.y, 1, 1);
      }
    }
    if (rect) {
      context.save();
      context.fillStyle = 'rgba(229, 62, 62, 0.18)';
      context.fillRect(rect.x, rect.y, rect.w, rect.h);
      context.strokeStyle = '#fc8181';
      context.lineWidth = 2;
      context.setLineDash([5, 3]);
      context.strokeRect(rect.x + 1, rect.y + 1, Math.max(0, rect.w - 2), Math.max(0, rect.h - 2));
      context.restore();
    }
  }
}

function draw() {
  if (viewW <= 0 || viewH <= 0) {
    return;
  }
  const z = state.zoom;
  ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  ctx.clearRect(0, 0, viewW, viewH);
  ctx.fillStyle = '#0b0e13';
  ctx.fillRect(0, 0, viewW, viewH);

  const visibleChunks = [];
  const worldScreenX = state.offsetX;
  const worldScreenY = state.offsetY;
  const worldScreenSize = WORLD_TILES * z;
  const visMinTileX = Math.max(TILE_MIN, Math.floor((0 - state.offsetX) / z + TILE_MIN));
  const visMaxTileX = Math.min(TILE_MAX, Math.floor((viewW - state.offsetX) / z + TILE_MIN));
  const visMinTileY = Math.max(TILE_MIN, Math.floor((0 - state.offsetY) / z + TILE_MIN));
  const visMaxTileY = Math.min(TILE_MAX, Math.floor((viewH - state.offsetY) / z + TILE_MIN));

  for (let cy = CHUNK_MIN; cy <= CHUNK_MAX; cy += 1) {
    for (let cx = CHUNK_MIN; cx <= CHUNK_MAX; cx += 1) {
      const cr = chunkScreenRect(cx, cy);
      if (cr.x + cr.w < 0 || cr.x > viewW || cr.y + cr.h < 0 || cr.y > viewH) {
        continue;
      }
      const info = getChunkInfo(cx, cy);
      if (!info) {
        continue;
      }
      const key = chunkKey(cx, cy);
      visibleChunks.push({ cx, cy, info, cr, key, chunk: state.doc.chunks[key] });

      ctx.fillStyle = info.isHub ? HUB_COLOR : CHUNK_BASE_COLORS[info.biome] || '#3a3f49';
      ctx.fillRect(cr.x, cr.y, cr.w, cr.h);

      // Неброский шахматный рисунок местности.
      ctx.save();
      ctx.beginPath();
      ctx.rect(cr.x, cr.y, cr.w, cr.h);
      ctx.clip();
      const blockPx = 16 * z;
      if (blockPx >= 1) {
        for (let by = 0; by < 8; by += 1) {
          for (let bx = 0; bx < 8; bx += 1) {
            const px = cr.x + bx * blockPx;
            const py = cr.y + by * blockPx;
            if (px + blockPx < 0 || px > viewW || py + blockPx < 0 || py > viewH) {
              continue;
            }
            const gx = cx * 8 + bx;
            const gy = cy * 8 + by;
            if ((gx + gy) & 1) {
              ctx.fillStyle = 'rgba(255, 255, 255, 0.035)';
              ctx.fillRect(px, py, blockPx + 0.5, blockPx + 0.5);
            }
          }
        }
      }
      if (info.isBorder) {
        ctx.fillStyle = 'rgba(224, 126, 48, 0.17)';
        ctx.fillRect(cr.x, cr.y, cr.w, cr.h);
      }
      ctx.restore();

      // Фиксированные дороги: локальные полосы 62..65.
      if (z > 0) {
        const roadStart = ROAD_LOCAL_MIN * z;
        const roadWidth = 4 * z;
        ctx.fillStyle = ROAD_COLOR;
        ctx.fillRect(cr.x, cr.y + roadStart, cr.w, roadWidth);
        ctx.fillRect(cr.x + roadStart, cr.y, roadWidth, cr.h);
        if (roadWidth >= 5) {
          ctx.strokeStyle = 'rgba(20, 24, 30, 0.45)';
          ctx.lineWidth = 1;
          ctx.strokeRect(cr.x, cr.y + roadStart, cr.w, roadWidth);
          ctx.strokeRect(cr.x + roadStart, cr.y, roadWidth, cr.h);
          const centerX = cr.x + (ROAD_LOCAL_MIN + 2) * z;
          const centerY = cr.y + (ROAD_LOCAL_MIN + 2) * z;
          ctx.save();
          ctx.strokeStyle = 'rgba(255, 255, 255, 0.22)';
          ctx.lineWidth = Math.max(1, z * 0.06);
          const dash = Math.max(4, z * 0.8);
          ctx.setLineDash([dash, dash]);
          ctx.beginPath();
          ctx.moveTo(cr.x, centerY);
          ctx.lineTo(cr.x + cr.w, centerY);
          ctx.moveTo(centerX, cr.y);
          ctx.lineTo(centerX, cr.y + cr.h);
          ctx.stroke();
          ctx.restore();
        }
      }
    }
  }

  // Дорожки.
  for (const vc of visibleChunks) {
    const chunk = vc.chunk;
    if (!chunk || !Array.isArray(chunk.paths)) {
      continue;
    }
    for (const p of chunk.paths) {
      if (!isPlainObject(p) || !Number.isFinite(p.x) || !Number.isFinite(p.y)) {
        continue;
      }
      if (
        p.x < visMinTileX - 1 ||
        p.x > visMaxTileX + 1 ||
        p.y < visMinTileY - 1 ||
        p.y > visMaxTileY + 1
      ) {
        continue;
      }
      const px = state.offsetX + (p.x - TILE_MIN) * z;
      const py = state.offsetY + (p.y - TILE_MIN) * z;
      if (px + z < 0 || px > viewW || py + z < 0 || py > viewH) {
        continue;
      }
      ctx.fillStyle = PATH_COLOR;
      ctx.fillRect(px, py, z + 0.35, z + 0.35);
      if (z >= 6) {
        ctx.strokeStyle = 'rgba(84, 68, 46, 0.5)';
        ctx.lineWidth = 1;
        ctx.strokeRect(px + 0.5, py + 0.5, Math.max(1, z - 1), Math.max(1, z - 1));
        if (z >= 12) {
          ctx.fillStyle = 'rgba(108, 90, 66, 0.55)';
          ctx.beginPath();
          ctx.arc(px + z * 0.35, py + z * 0.4, Math.max(1, z * 0.07), 0, Math.PI * 2);
          ctx.arc(px + z * 0.68, py + z * 0.65, Math.max(1, z * 0.06), 0, Math.PI * 2);
          ctx.fill();
        }
      }
    }
  }

  // Сетка тайлов при достаточном масштабе.
  if (z >= 5) {
    const clipX = Math.max(0, worldScreenX);
    const clipY = Math.max(0, worldScreenY);
    const clipX2 = Math.min(viewW, worldScreenX + worldScreenSize);
    const clipY2 = Math.min(viewH, worldScreenY + worldScreenSize);
    if (clipX2 > clipX && clipY2 > clipY) {
      ctx.save();
      ctx.beginPath();
      ctx.rect(clipX, clipY, clipX2 - clipX, clipY2 - clipY);
      ctx.clip();
      ctx.strokeStyle = 'rgba(255, 255, 255, 0.08)';
      ctx.lineWidth = 1;
      ctx.beginPath();
      for (let tx = visMinTileX; tx <= visMaxTileX + 1; tx += 1) {
        const sx = Math.round(state.offsetX + (tx - TILE_MIN) * z) + 0.5;
        ctx.moveTo(sx, clipY);
        ctx.lineTo(sx, clipY2);
      }
      for (let ty = visMinTileY; ty <= visMaxTileY + 1; ty += 1) {
        const sy = Math.round(state.offsetY + (ty - TILE_MIN) * z) + 0.5;
        ctx.moveTo(clipX, sy);
        ctx.lineTo(clipX2, sy);
      }
      ctx.stroke();
      ctx.restore();
    }
  }

  // Здания.
  for (const vc of visibleChunks) {
    const chunk = vc.chunk;
    if (!chunk || !Array.isArray(chunk.buildings)) {
      continue;
    }
    for (const building of chunk.buildings) {
      if (!isPlainObject(building)) {
        continue;
      }
      const tpl = getBuildingTemplateByParts(building.template, building.variant);
      if (!tpl) {
        continue;
      }
      const rx = state.offsetX + (building.x - TILE_MIN) * z;
      const ry = state.offsetY + (building.y - TILE_MIN) * z;
      const rw = tpl.width * z;
      const rh = tpl.height * z;
      if (rx + rw < -20 || rx > viewW + 20 || ry + rh < -20 || ry > viewH + 20) {
        continue;
      }
      drawBuilding(ctx, building, tpl, rx, ry, rw, rh, z);
    }
  }

  // Декор: на обзорном масштабе — счётчики, затем дешёвые точки, крупно — иконки.
  const decorLod = z < DECOR_AGGREGATE_ZOOM ? 0 : z < DECOR_DETAILED_ZOOM ? 1 : 2;
  const decorDotSize = clamp(z * 0.65, 1.5, 3);
  for (const vc of visibleChunks) {
    const chunk = vc.chunk;
    if (!chunk || !Array.isArray(chunk.decor)) {
      continue;
    }
    if (decorLod === 0) {
      const counts = getChunkCounts(chunk);
      if (counts.decor > 0) {
        drawDecorCountBadge(ctx, vc.cr, counts.decor);
      }
      continue;
    }
    for (const decor of chunk.decor) {
      if (!isPlainObject(decor) || !Number.isFinite(decor.x) || !Number.isFinite(decor.y)) {
        continue;
      }
      if (
        decorLod === 1 &&
        (decor.x < visMinTileX - 1 ||
          decor.x > visMaxTileX + 1 ||
          decor.y < visMinTileY - 1 ||
          decor.y > visMaxTileY + 1)
      ) {
        continue;
      }
      const tpl = getDecorTemplate(decor.template);
      if (!tpl) {
        continue;
      }
      const centerX = state.offsetX + (decor.x + 0.5 - TILE_MIN) * z;
      const centerY = state.offsetY + (decor.y + 0.5 - TILE_MIN) * z;
      if (decorLod === 1) {
        const halfDot = decorDotSize / 2;
        if (
          centerX + halfDot < 0 ||
          centerX - halfDot > viewW ||
          centerY + halfDot < 0 ||
          centerY - halfDot > viewH
        ) {
          continue;
        }
        ctx.fillStyle = DECOR_GROUP_COLORS[tpl.groupId] || '#b8c0cc';
        ctx.fillRect(centerX - halfDot, centerY - halfDot, decorDotSize, decorDotSize);
        continue;
      }
      const actualW = (tpl.widthPx / TILE_SIZE) * z;
      const actualH = (tpl.heightPx / TILE_SIZE) * z;
      const markerScale = Math.max(1, 10 / Math.max(actualW, actualH, 0.0001));
      const markerW = actualW * markerScale;
      const markerH = actualH * markerScale;
      const half = Math.max(markerW, markerH, actualW, actualH) / 2 + 2;
      if (centerX + half < 0 || centerX - half > viewW || centerY + half < 0 || centerY - half > viewH) {
        continue;
      }

      ctx.save();
      ctx.strokeStyle = 'rgba(255, 255, 255, 0.25)';
      ctx.lineWidth = 1;
      ctx.setLineDash([3, 2]);
      ctx.strokeRect(
        centerX - actualW / 2 + 0.5,
        centerY - actualH / 2 + 0.5,
        Math.max(1, actualW - 1),
        Math.max(1, actualH - 1),
      );
      ctx.restore();

      drawDecorIcon(ctx, tpl.id, centerX, centerY, markerW, markerH);

      if (z >= 12) {
        ctx.save();
        ctx.font = '500 10px system-ui, -apple-system, "Segoe UI", sans-serif';
        ctx.textAlign = 'left';
        ctx.textBaseline = 'middle';
        const label = tpl.label;
        const tw = ctx.measureText(label).width;
        const ly = centerY + Math.max(actualH, markerH) / 2 + 10;
        if (ly < viewH - 2) {
          const lx = Math.max(2, Math.min(viewW - tw - 8, centerX - tw / 2));
          ctx.fillStyle = 'rgba(10, 13, 18, 0.72)';
          ctx.fillRect(lx - 3, ly - 7, tw + 6, 14);
          ctx.fillStyle = '#e8edf5';
          ctx.fillText(label, lx, ly);
        }
        ctx.restore();
      }
    }
  }

  // NPC (только для просмотра, ластиком не удаляются).
  const npcMarkerSize = Math.max(NPC_MARKER_MIN_PX, z * 0.72);
  for (const vc of visibleChunks) {
    const chunk = vc.chunk;
    if (!chunk || !Array.isArray(chunk.npcs)) {
      continue;
    }
    for (const npc of chunk.npcs) {
      if (!isPlainObject(npc) || !Number.isFinite(npc.x) || !Number.isFinite(npc.y)) {
        continue;
      }
      const centerX = state.offsetX + (npc.x + 0.5 - TILE_MIN) * z;
      const centerY = state.offsetY + (npc.y + 0.5 - TILE_MIN) * z;
      const half = npcMarkerSize * 0.75 + 4;
      if (centerX + half < 0 || centerX - half > viewW || centerY + half < 0 || centerY - half > viewH) {
        continue;
      }
      drawNpcMarker(ctx, npc, centerX, centerY, npcMarkerSize, z);
    }
  }

  // Границы чанков и подписи координат.
  for (const vc of visibleChunks) {
    const { info, cr } = vc;
    if (info.isBorder) {
      ctx.strokeStyle = 'rgba(240, 150, 70, 0.85)';
      ctx.lineWidth = 2;
    } else if (info.isHub) {
      ctx.strokeStyle = 'rgba(130, 220, 160, 0.8)';
      ctx.lineWidth = 1.5;
    } else {
      ctx.strokeStyle = 'rgba(255, 255, 255, 0.18)';
      ctx.lineWidth = 1;
    }
    ctx.strokeRect(cr.x + 0.5, cr.y + 0.5, Math.max(0, cr.w - 1), Math.max(0, cr.h - 1));

    const label = `(${vc.cx},${vc.cy})`;
    ctx.save();
    ctx.font = '600 11px system-ui, -apple-system, "Segoe UI", sans-serif';
    ctx.textAlign = 'left';
    ctx.textBaseline = 'middle';
    const tw = ctx.measureText(label).width;
    const lx = cr.x + 4;
    const ly = cr.y + 4;
    if (lx + tw + 8 <= cr.x + cr.w && ly + 16 <= cr.y + cr.h) {
      ctx.fillStyle = 'rgba(8, 10, 14, 0.6)';
      ctx.fillRect(lx, ly, tw + 8, 16);
      ctx.fillStyle = info.isHub ? '#c9f7d9' : info.isBorder ? '#ffd2a6' : '#e8edf5';
      ctx.fillText(label, lx + 4, ly + 8.5);
    }
    ctx.restore();
  }

  // Граница мира.
  ctx.strokeStyle = 'rgba(232, 194, 122, 0.85)';
  ctx.lineWidth = 2;
  ctx.strokeRect(worldScreenX + 1, worldScreenY + 1, Math.max(0, worldScreenSize - 2), Math.max(0, worldScreenSize - 2));

  drawSelectionOverlay(ctx);

  // Подсветка тайла под курсором и призрак размещаемого объекта.
  if (state.hover && state.hover.inside && !state.spacePressed && !(state.dragging && state.dragging.type === 'pan')) {
    const hr = tileToScreenRect(state.hover.tx, state.hover.ty, 1, 1);
    ctx.save();
    ctx.strokeStyle = 'rgba(255, 255, 255, 0.5)';
    ctx.lineWidth = 1;
    ctx.strokeRect(hr.x + 0.5, hr.y + 0.5, Math.max(1, hr.w - 1), Math.max(1, hr.h - 1));
    ctx.restore();
  }
  drawGhost(ctx);
}

// ---------- Взаимодействие с canvas ----------

function eventToCanvasPoint(event) {
  const rect = canvas.getBoundingClientRect();
  return {
    sx: event.clientX - rect.left,
    sy: event.clientY - rect.top,
  };
}

function hoverFromEvent(event) {
  const { sx, sy } = eventToCanvasPoint(event);
  const { fx, fy } = screenToWorldTilePos(sx, sy);
  const tx = Math.floor(fx);
  const ty = Math.floor(fy);
  return { sx, sy, tx, ty, inside: isPlayableTile(tx, ty) };
}

function updateHoverFromEvent(event) {
  const previous = state.hover;
  const next = hoverFromEvent(event);
  state.hover = next;
  const tileChanged =
    !previous ||
    previous.tx !== next.tx ||
    previous.ty !== next.ty ||
    previous.inside !== next.inside;
  if (tileChanged || state.tool === 'select') {
    updatePreviewAndInspector();
  }
  return state.hover;
}

function updateCursor() {
  let cursor = 'default';
  if (state.dragging && state.dragging.type === 'pan') {
    cursor = 'grabbing';
  } else if (state.spacePressed) {
    cursor = 'grab';
  } else if (state.tool === 'eraser') {
    cursor = 'cell';
  } else if (state.tool === 'select') {
    cursor = 'pointer';
  } else if (state.tool === 'building' || state.tool === 'decor' || state.tool === 'path') {
    cursor = 'crosshair';
  }
  canvas.style.cursor = cursor;
}

function releasePointer(pointerId) {
  if (pointerId !== undefined && pointerId !== null && canvas.hasPointerCapture(pointerId)) {
    try {
      canvas.releasePointerCapture(pointerId);
    } catch {
      // Игнорируем: захват мог быть уже потерян.
    }
  }
}

function finishDrag() {
  const drag = state.dragging;
  if (!drag) {
    return;
  }
  state.dragging = null;
  releasePointer(drag.pointerId);
  updateCursor();
  if (drag.type === 'stroke' && drag.changed) {
    refreshUi();
    if (drag.kind === 'path') {
      setStatus(`Дорожек добавлено: ${drag.added}`, 'success');
    } else {
      setStatus(`Удалено объектов: ${drag.removed}`, 'info');
    }
  } else {
    scheduleDraw();
  }
}

function cancelCurrentDrag() {
  const drag = state.dragging;
  if (!drag) {
    return;
  }
  state.dragging = null;
  releasePointer(drag.pointerId);
  if (drag.type === 'pan') {
    state.offsetX = drag.startOffsetX;
    state.offsetY = drag.startOffsetY;
    updatePreviewAndInspector();
    setStatus('Панорамирование отменено', 'info');
  } else if (drag.type === 'stroke' && drag.changed && state.undoStack.length) {
    const snapshot = state.undoStack.pop();
    state.doc = JSON.parse(snapshot);
    refreshUi();
    setStatus('Действие отменено', 'info');
  } else {
    scheduleDraw();
  }
  updateCursor();
}

function onPointerDown(event) {
  if (event.button === 2 || event.button === 1 || (event.button === 0 && state.spacePressed)) {
    event.preventDefault();
    if (state.dragging) {
      finishDrag();
    }
    updateHoverFromEvent(event);
    state.dragging = {
      type: 'pan',
      pointerId: event.pointerId,
      startSx: event.clientX,
      startSy: event.clientY,
      startOffsetX: state.offsetX,
      startOffsetY: state.offsetY,
    };
    try {
      canvas.setPointerCapture(event.pointerId);
    } catch {
      // Захват не критичен.
    }
    updateCursor();
    scheduleDraw();
    return;
  }

  if (event.button !== 0) {
    return;
  }

  event.preventDefault();
  const hover = updateHoverFromEvent(event);
  if (state.tool === 'building') {
    placeBuildingAtHover();
    return;
  }
  if (state.tool === 'decor') {
    placeDecorAtHover();
    return;
  }
  if (state.tool === 'select') {
    handleSelectClick(event);
    return;
  }
  if (!hover.inside) {
    if (state.tool === 'path') {
      setStatus('Нельзя рисовать дорожку вне границ мира', 'error');
    }
    return;
  }
  if (state.tool === 'path') {
    state.dragging = {
      type: 'stroke',
      kind: 'path',
      pointerId: event.pointerId,
      changed: false,
      added: 0,
      lastTx: hover.tx,
      lastTy: hover.ty,
    };
    try {
      canvas.setPointerCapture(event.pointerId);
    } catch {
      // Захват не критичен.
    }
    attemptPaintPath(hover.tx, hover.ty, true);
    updateCursor();
    return;
  }
  if (state.tool === 'eraser') {
    state.dragging = {
      type: 'stroke',
      kind: 'eraser',
      pointerId: event.pointerId,
      changed: false,
      removed: 0,
      lastCell: `${hover.tx},${hover.ty}`,
    };
    try {
      canvas.setPointerCapture(event.pointerId);
    } catch {
      // Захват не критичен.
    }
    attemptEraseAt(hover.tx, hover.ty, true);
    updateCursor();
  }
}

function onPointerMove(event) {
  const drag = state.dragging;
  if (drag && drag.type === 'pan') {
    const dx = event.clientX - drag.startSx;
    const dy = event.clientY - drag.startSy;
    state.offsetX = drag.startOffsetX + dx;
    state.offsetY = drag.startOffsetY + dy;
    updateHoverFromEvent(event);
    scheduleDraw();
    return;
  }

  const hover = updateHoverFromEvent(event);
  if (!drag || drag.type !== 'stroke' || drag.pointerId !== event.pointerId) {
    return;
  }

  if (drag.kind === 'path') {
    if (!hover.inside) {
      drag.lastTx = null;
      drag.lastTy = null;
      return;
    }
    if (drag.lastTx === null || drag.lastTy === null) {
      drag.lastTx = hover.tx;
      drag.lastTy = hover.ty;
      attemptPaintPath(hover.tx, hover.ty, false);
      return;
    }
    if (drag.lastTx === hover.tx && drag.lastTy === hover.ty) {
      return;
    }
    const line = tileLine(drag.lastTx, drag.lastTy, hover.tx, hover.ty);
    for (let i = 1; i < line.length; i += 1) {
      attemptPaintPath(line[i].x, line[i].y, false);
    }
    drag.lastTx = hover.tx;
    drag.lastTy = hover.ty;
    return;
  }

  if (drag.kind === 'eraser') {
    if (!hover.inside) {
      return;
    }
    const cell = `${hover.tx},${hover.ty}`;
    if (drag.lastCell === cell) {
      return;
    }
    drag.lastCell = cell;
    attemptEraseAt(hover.tx, hover.ty, false);
  }
}

function onPointerUp(event) {
  if (state.dragging && state.dragging.pointerId === event.pointerId) {
    finishDrag();
  }
  if (canvas.contains(event.target) || (event.clientX !== undefined && event.clientY !== undefined)) {
    const rect = canvas.getBoundingClientRect();
    if (
      event.clientX >= rect.left &&
      event.clientX <= rect.right &&
      event.clientY >= rect.top &&
      event.clientY <= rect.bottom
    ) {
      updateHoverFromEvent(event);
    }
  }
}

function onPointerCancel(event) {
  if (state.dragging && state.dragging.pointerId === event.pointerId) {
    cancelCurrentDrag();
  }
}

function onWheel(event) {
  event.preventDefault();
  const { sx, sy } = eventToCanvasPoint(event);
  const factor = Math.exp(-event.deltaY * 0.0015);
  zoomAt(sx, sy, factor);
}

function isEditableTarget(target) {
  if (!(target instanceof Element)) {
    return false;
  }
  const tag = target.tagName;
  return tag === 'INPUT' || tag === 'SELECT' || tag === 'TEXTAREA' || target.isContentEditable;
}

// ---------- Привязка событий ----------

canvas.addEventListener('pointerdown', onPointerDown);
canvas.addEventListener('pointermove', onPointerMove);
canvas.addEventListener('pointerup', onPointerUp);
canvas.addEventListener('pointercancel', onPointerCancel);
canvas.addEventListener('pointerleave', () => {
  if (!state.dragging) {
    state.hover = null;
    updatePreviewAndInspector();
    scheduleDraw();
  }
});
canvas.addEventListener('contextmenu', (event) => event.preventDefault());
canvas.addEventListener('wheel', onWheel, { passive: false });

for (const btn of toolButtons) {
  btn.addEventListener('click', () => setTool(btn.dataset.tool));
}

paletteTabs.forEach((tab) => {
  tab.addEventListener('click', () => setTool(tab.dataset.tab));
});

paletteContent.addEventListener('click', (event) => {
  const btn = event.target instanceof Element ? event.target.closest('button') : null;
  if (!btn) {
    return;
  }
  if (btn.dataset.buildingId) {
    state.buildingTemplateId = btn.dataset.buildingId;
    setTool('building');
    return;
  }
  if (btn.dataset.decorId) {
    state.decorTemplateId = btn.dataset.decorId;
    setTool('decor');
    return;
  }
  if (btn.dataset.selectTool) {
    setTool(btn.dataset.selectTool);
  }
});

customChunksEl.addEventListener('click', (event) => {
  const btn = event.target instanceof Element ? event.target.closest('[data-restore-chunk]') : null;
  if (!btn) {
    return;
  }
  const key = btn.dataset.restoreChunk;
  if (!key || !state.doc.chunks[key]) {
    return;
  }
  const confirmed = window.confirm(
    `Удалить ручные данные чанка ${key}? Чанк вернётся к процедурной генерации (дороги останутся).`,
  );
  if (!confirmed) {
    return;
  }
  if (state.dragging) {
    finishDrag();
  }
  pushHistory();
  delete state.doc.chunks[key];
  if (state.selection && state.selection.chunkKey === key) {
    state.selection = null;
  }
  refreshUi();
  setStatus(`Чанк ${key} возвращён к процедурной генерации`, 'info');
});

facingSelect.addEventListener('change', () => {
  const value = facingSelect.value;
  if (!BUILDING_FACINGS.includes(value)) {
    facingSelect.value = state.facing;
    return;
  }
  const selected = resolveSelection();
  if (selected) {
    setSelectedBuildingFacing(value);
    return;
  }
  updateStateFacing(value);
});

selDeleteBtn.addEventListener('click', deleteSelectedBuilding);

undoBtn.addEventListener('click', undo);
redoBtn.addEventListener('click', redo);
saveBtn.addEventListener('click', () => {
  saveToServer();
});
loadBtn.addEventListener('click', () => {
  loadFromServer({ initial: false });
});
exportBtn.addEventListener('click', exportJson);
importBtn.addEventListener('click', () => importFile.click());
importFile.addEventListener('change', async () => {
  const file = importFile.files && importFile.files[0];
  if (file) {
    await importJsonFile(file);
  }
  importFile.value = '';
});
newBtn.addEventListener('click', createNewMap);
enabledCheckbox.addEventListener('change', () => {
  if (state.doc.enabled === enabledCheckbox.checked) {
    return;
  }
  pushHistory();
  state.doc.enabled = enabledCheckbox.checked;
  refreshUi();
  setStatus(state.doc.enabled ? 'Ручные чанки включены' : 'Ручные чанки отключены', 'info');
});
errorClose.addEventListener('click', hideBanner);

fitBtn.addEventListener('click', () => {
  fitView();
});
zoomOutBtn.addEventListener('click', () => {
  zoomAt(viewW / 2, viewH / 2, 1 / 1.25);
});
zoomInBtn.addEventListener('click', () => {
  zoomAt(viewW / 2, viewH / 2, 1.25);
});

window.addEventListener('keydown', (event) => {
  if (event.code === 'Space') {
    if (!isEditableTarget(event.target)) {
      event.preventDefault();
      if (!state.spacePressed) {
        state.spacePressed = true;
        updateCursor();
      }
    }
    return;
  }

  if (event.key === 'Escape') {
    cancelCurrentDrag();
    return;
  }

  if (
    !event.repeat &&
    !event.ctrlKey &&
    !event.metaKey &&
    !event.altKey &&
    !isEditableTarget(event.target) &&
    event.key.toLowerCase() === 'r'
  ) {
    event.preventDefault();
    cycleFacing();
    return;
  }

  if (event.ctrlKey || event.metaKey) {
    const key = event.key.toLowerCase();
    if (key === 's') {
      event.preventDefault();
      saveToServer();
      return;
    }
    if (isEditableTarget(event.target)) {
      return;
    }
    if (key === 'z') {
      event.preventDefault();
      if (event.shiftKey) {
        redo();
      } else {
        undo();
      }
      return;
    }
    if (key === 'y') {
      event.preventDefault();
      redo();
    }
  }
});

window.addEventListener('keyup', (event) => {
  if (event.code === 'Space' && state.spacePressed) {
    state.spacePressed = false;
    updateCursor();
  }
});

window.addEventListener('blur', () => {
  if (state.spacePressed) {
    state.spacePressed = false;
    updateCursor();
  }
});

window.addEventListener('beforeunload', (event) => {
  if (isDirty()) {
    event.preventDefault();
    event.returnValue = '';
  }
});

const resizeObserver = new ResizeObserver(() => {
  resizeCanvas();
});
resizeObserver.observe(canvasWrap);

// ---------- Инициализация ----------

async function init() {
  state.savedSnapshot = serializeDoc(state.doc);
  renderPalette();
  updateToolbarState();
  updateDirtyBadge();
  updateStats();
  updateMapInfo();
  renderCustomChunks();
  updateCursor();
  resizeCanvas();
  scheduleDraw();

  await loadConfig();
  await loadFromServer({ initial: true });
  updatePreviewAndInspector();
  scheduleDraw();
}

init();
