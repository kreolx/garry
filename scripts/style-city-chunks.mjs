// Deterministically restyles the 8 outer city chunks around the hand-authored
// hub chunk (0,0). Only the 8 chunks listed in CITY_CHUNKS are overwritten;
// all other chunks (including the user's (0,0) hub) are preserved as-is.
//
// Usage:
//   node scripts/style-city-chunks.mjs          # overwrite the 8 city chunks
//   node scripts/style-city-chunks.mjs --check  # verify current file matches generator output

import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import {
  TILE_SIZE,
  CHUNK_TILES,
  CHUNK_PX,
  ROAD_LOCAL_MIN,
  ROAD_LOCAL_MAX,
  DECOR_EDGE_MARGIN_PX,
  DECOR_NEIGHBOR_GAP_PX,
  BUILDING_TEMPLATES,
  DECOR_TEMPLATES_BY_ID,
} from '../tools/map-editor/catalog.js';

const ROOT_DIR = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const MAP_PATH = path.join(ROOT_DIR, 'server', 'Hogsmeade.Server', 'World', 'custom-map.json');

const TILE = TILE_SIZE;
const CHUNK = CHUNK_TILES;
const CHUNK_PX_SIZE = CHUNK_PX;
const EDGE = DECOR_EDGE_MARGIN_PX;
const GAP = DECOR_NEIGHBOR_GAP_PX;
const ROAD_START = ROAD_LOCAL_MIN; // 62
const ROAD_END_EXCL = ROAD_LOCAL_MAX + 1; // 66
const ROAD_START_PX = ROAD_START * TILE; // 1984
const ROAD_WIDTH_PX = (ROAD_END_EXCL - ROAD_START) * TILE; // 128
const QUAD_MAX = ROAD_START - 1; // 61

const CITY_CHUNKS = [
  [-1, -1],
  [0, -1],
  [1, -1],
  [-1, 0],
  [1, 0],
  [-1, 1],
  [0, 1],
  [1, 1],
];
const CITY_KEY_SET = new Set(CITY_CHUNKS.map(([cx, cy]) => `${cx},${cy}`));

const ROAD_RECTS = [
  { x: 0, y: ROAD_START_PX, w: CHUNK_PX_SIZE, h: ROAD_WIDTH_PX },
  { x: ROAD_START_PX, y: 0, w: ROAD_WIDTH_PX, h: CHUNK_PX_SIZE },
];
const INNER = {
  left: EDGE,
  top: EDGE,
  right: CHUNK_PX_SIZE - EDGE,
  bottom: CHUNK_PX_SIZE - EDGE,
};

const QUADRANTS = [
  { id: 0, ox: 0, oy: 0, vertFacing: 'right', horizFacing: 'down', map: (u, v) => ({ lx: u, ly: v }) },
  { id: 1, ox: 66, oy: 0, vertFacing: 'left', horizFacing: 'down', map: (u, v) => ({ lx: QUAD_MAX - u, ly: v }) },
  { id: 2, ox: 0, oy: 66, vertFacing: 'right', horizFacing: 'up', map: (u, v) => ({ lx: u, ly: QUAD_MAX - v }) },
  { id: 3, ox: 66, oy: 66, vertFacing: 'left', horizFacing: 'up', map: (u, v) => ({ lx: QUAD_MAX - u, ly: QUAD_MAX - v }) },
];

const BUILDING_LOOKUP = new Map(BUILDING_TEMPLATES.map((item) => [item.id, item]));

const PATH_ROWS = [12, 24, 25, 26, 37, 47];
const PATH_COLS = [15, 31, 32];

const MAJOR_FEATURE_TYPES = [
  'christmas_tree',
  'gazebo',
  'fountain',
  'christmas_tree',
  'ferris_wheel',
  'ice_rink',
  'market_stall',
  'snow_fort',
];
const MAJOR_SLOTS = [
  [7, 5],
  [23, 5],
  [37, 5],
  [7, 18],
  [23, 18],
  [37, 18],
  [7, 31],
  [23, 31],
  [37, 31],
  [7, 42],
  [23, 42],
  [37, 42],
];
const COMPANION_POOL = ['gift_stack', 'candy_cane', 'snowman', 'sled', 'gift_stack', 'candy_cane'];
const NEAR_OFFSETS = [];
for (let dy = -4; dy <= 4; dy++) {
  for (let dx = -4; dx <= 4; dx++) {
    const ring = Math.max(Math.abs(dx), Math.abs(dy));
    if (ring >= 2 && ring <= 4) {
      NEAR_OFFSETS.push([dx, dy]);
    }
  }
}
NEAR_OFFSETS.sort((a, b) => {
  const ra = Math.hypot(a[0], a[1]);
  const rb = Math.hypot(b[0], b[1]);
  return ra - rb || a[1] - b[1] || a[0] - b[0];
});

const FURNITURE_ROWS = [11, 13, 23, 27, 36, 38, 46, 48];
const ROW_LAMP_U = [1, 8, 14, 16, 23, 30, 33, 39, 45, 53, 58];
const COL_LAMP_V = [1, 11, 18, 27, 31, 38, 42, 48, 54, 60];
const COL_LAMP_U = [14, 16, 30, 33];
const BENCH_ROW_U = [4, 10, 19, 25, 39, 45, 55];
const CURB_POSITIONS = [2, 9, 21, 27, 35, 42, 50, 57];

const SMALL_ROWS = [2, 9, 16, 20, 29, 34, 41, 45, 57];
const SMALL_COLS = [1, 4, 9, 12, 18, 21, 26, 29, 35, 40, 46, 52, 58];
const SMALL_POOL = ['snowman', 'gift_stack', 'candy_cane', 'snowdrift', 'sled', 'cart'];
const ROW5_SLOT_TEMPLATES = ['gift_stack', 'snowman', 'sled', 'candy_cane'];

const FIR_ATTEMPTS = 190;

function mix32(value) {
  let x = value >>> 0;
  x = Math.imul(x ^ (x >>> 16), 0x7feb352d) >>> 0;
  x = Math.imul(x ^ (x >>> 15), 0x846ca68b) >>> 0;
  x ^= x >>> 16;
  return x >>> 0;
}

function hashSeed(...values) {
  let h = 0x9e3779b9;
  for (const value of values) {
    h = mix32((h ^ Math.imul((value | 0) + 0x7f4a7c15, 0x85ebca6b)) >>> 0) >>> 0;
  }
  return h >>> 0;
}

function mulberry32(seed) {
  let a = seed >>> 0;
  return () => {
    a = (a + 0x6d2b79f5) >>> 0;
    let t = a;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

function shuffled(source, rng) {
  const result = [...source];
  for (let i = result.length - 1; i > 0; i--) {
    const j = Math.floor(rng() * (i + 1));
    [result[i], result[j]] = [result[j], result[i]];
  }
  return result;
}

function inflate(box, amount) {
  return {
    x: box.x - amount,
    y: box.y - amount,
    w: box.w + amount * 2,
    h: box.h + amount * 2,
  };
}

function intersects(a, b) {
  return (
    a.w > 0 &&
    a.h > 0 &&
    b.w > 0 &&
    b.h > 0 &&
    a.x < b.x + b.w &&
    a.x + a.w > b.x &&
    a.y < b.y + b.h &&
    a.y + a.h > b.y
  );
}

function tileRect(lx, ly, w = 1, h = 1) {
  return { x: lx * TILE, y: ly * TILE, w: w * TILE, h: h * TILE };
}

function isRoadLocalTile(lx, ly) {
  const roadX = lx >= ROAD_START && lx < ROAD_END_EXCL;
  const roadY = ly >= ROAD_START && ly < ROAD_END_EXCL;
  return roadX || roadY;
}

function isInsideChunkLocal(lx, ly) {
  return Number.isInteger(lx) && Number.isInteger(ly) && lx >= 0 && lx < CHUNK && ly >= 0 && ly < CHUNK;
}

function localTileKey(lx, ly) {
  return ly * CHUNK + lx;
}

function getBuildingTemplate(template, variant) {
  return BUILDING_LOOKUP.get(`${template}:${variant}`) || null;
}

function getDecorSize(template) {
  const item = DECOR_TEMPLATES_BY_ID[template];
  if (!item) {
    throw new Error(`Unknown decor template: ${template}`);
  }
  return { w: item.widthPx, h: item.heightPx };
}

function boxInsideInner(box) {
  return (
    box.x >= INNER.left &&
    box.y >= INNER.top &&
    box.x + box.w <= INNER.right &&
    box.y + box.h <= INNER.bottom
  );
}

function intersectsRoad(box) {
  return ROAD_RECTS.some((road) => intersects(box, road));
}

function boxOverlapsPathTile(box, pathTileSet) {
  if (pathTileSet.size === 0) {
    return false;
  }
  const tx0 = Math.max(0, Math.floor(box.x / TILE));
  const tx1 = Math.min(CHUNK - 1, Math.ceil((box.x + box.w) / TILE) - 1);
  const ty0 = Math.max(0, Math.floor(box.y / TILE));
  const ty1 = Math.min(CHUNK - 1, Math.ceil((box.y + box.h) / TILE) - 1);
  for (let ty = ty0; ty <= ty1; ty++) {
    for (let tx = tx0; tx <= tx1; tx++) {
      if (pathTileSet.has(localTileKey(tx, ty))) {
        return true;
      }
    }
  }
  return false;
}

function getDoorAndApproach(facing, fx, fy, w, h) {
  const halfW = Math.floor(w / 2);
  const halfH = Math.floor(h / 2);
  switch (facing) {
    case 'down':
      return {
        door: { x: fx + halfW, y: fy + h - 1 },
        approach: { x: fx + halfW, y: fy + h },
      };
    case 'up':
      return {
        door: { x: fx + halfW, y: fy },
        approach: { x: fx + halfW, y: fy - 1 },
      };
    case 'right':
      return {
        door: { x: fx + w - 1, y: fy + halfH },
        approach: { x: fx + w, y: fy + halfH },
      };
    case 'left':
      return {
        door: { x: fx, y: fy + halfH },
        approach: { x: fx - 1, y: fy + halfH },
      };
    default:
      throw new Error(`Unknown facing: ${facing}`);
  }
}

function computeBuildingSlot(q, slot, templateDef) {
  const w = templateDef.width;
  const h = templateDef.height;
  let uMin;
  let uMax;
  let vMin;
  let vMax;

  if (slot.side === 'V') {
    vMin = slot.vStart;
    vMax = vMin + h - 1;
    if (vMax > 46) {
      return { fits: false };
    }
    uMin = QUAD_MAX - w; // 61 - w
    uMax = QUAD_MAX - 1; // 60
  } else if (slot.name === 'H1') {
    uMin = 1;
    uMax = w;
    vMin = QUAD_MAX - h; // 61 - h
    vMax = QUAD_MAX - 1; // 60
  } else {
    uMin = QUAD_MAX - w;
    uMax = QUAD_MAX - 1;
    vMin = QUAD_MAX - h;
    vMax = QUAD_MAX - 1;
  }

  if (uMin < 0 || vMin < 0 || uMax > QUAD_MAX || vMax > QUAD_MAX) {
    return { fits: false };
  }

  const p1 = q.map(uMin, vMin);
  const p2 = q.map(uMax, vMax);
  const lxMin = Math.min(p1.lx, p2.lx);
  const lxMax = Math.max(p1.lx, p2.lx);
  const lyMin = Math.min(p1.ly, p2.ly);
  const lyMax = Math.max(p1.ly, p2.ly);
  const fx = q.ox + lxMin;
  const fy = q.oy + lyMin;
  const wTiles = lxMax - lxMin + 1;
  const hTiles = lyMax - lyMin + 1;
  if (wTiles !== w || hTiles !== h) {
    throw new Error(`Canonical mapping mismatch for ${slot.name}`);
  }
  return {
    fits: true,
    fx,
    fy,
    w,
    h,
    facing: slot.side === 'V' ? q.vertFacing : q.horizFacing,
    uMin,
    uMax,
    vMin,
    vMax,
  };
}

function buildCityChunk(cx, cy, chunkIndex, counters) {
  const chunkOriginX = cx * CHUNK;
  const chunkOriginY = cy * CHUNK;

  const protectedZones = [];
  const pathTileSet = new Set();
  const footprintTiles = new Set();
  const paths = [];
  const buildings = [];
  const decor = [];
  const autoSigns = [];

  const stats = {
    rejectedDecor: 0,
    rejectReasons: { bounds: 0, road: 0, protected: 0, path: 0, outside: 0 },
    pathRemovedBuilding: 0,
    pathRemovedRoad: 0,
    buildingSkipped: 0,
    autoSigns: 0,
    quadrants: [],
  };

  function canPlaceServerBox(box, checkPaths) {
    if (!boxInsideInner(box)) {
      return 'bounds';
    }
    if (intersectsRoad(box)) {
      return 'road';
    }
    for (const zone of protectedZones) {
      if (intersects(box, zone)) {
        return 'protected';
      }
    }
    if (checkPaths && boxOverlapsPathTile(box, pathTileSet)) {
      return 'path';
    }
    return null;
  }

  function tryPlaceSign(sx, sy) {
    if (!isInsideChunkLocal(sx, sy)) {
      return false;
    }
    const size = getDecorSize('sign');
    const box = {
      x: sx * TILE + TILE / 2 - size.w / 2,
      y: sy * TILE + TILE / 2 - size.h / 2,
      w: size.w,
      h: size.h,
    };
    const reason = canPlaceServerBox(box, false);
    if (reason) {
      return false;
    }
    protectedZones.push(inflate(box, GAP));
    autoSigns.push({ lx: sx, ly: sy });
    return true;
  }

  // ---------------------------------------------------------------------
  // 1) Buildings (server places them first, including automatic inn/shop signs)
  // ---------------------------------------------------------------------
  const parity = Math.abs(cx + cy) % 2;
  const innQuadrant = parity === 0 ? 0 : 2;
  const shopQuadrant = parity === 0 ? 3 : 1;
  const buildingSlots = [
    { side: 'V', name: 'V1', vStart: 1 },
    { side: 'V', name: 'V2', vStart: 30 },
    { side: 'H', name: 'H1' },
    { side: 'H', name: 'H2' },
  ];

  for (const q of QUADRANTS) {
    for (const slot of buildingSlots) {
      let templateName = 'house';
      if (slot.name === 'H1' && q.id === innQuadrant) {
        templateName = 'inn';
      } else if (slot.name === 'H1' && q.id === shopQuadrant) {
        templateName = 'shop';
      }

      let variant;
      if (templateName === 'house') {
        variant = (counters.house * 3 + 1) % 8;
      } else if (templateName === 'inn') {
        variant = (counters.inn * 3 + 1) % 4;
      } else {
        variant = (counters.shop * 3 + 2) % 4;
      }

      const templateDef = getBuildingTemplate(templateName, variant);
      if (!templateDef) {
        throw new Error(`Missing building template ${templateName}:${variant}`);
      }
      const geom = computeBuildingSlot(q, slot, templateDef);
      if (!geom.fits) {
        stats.buildingSkipped++;
        continue;
      }

      const { fx, fy, w, h, facing } = geom;
      if (fx < 0 || fy < 0 || fx + w > CHUNK || fy + h > CHUNK) {
        stats.buildingSkipped++;
        continue;
      }

      let touchesRoad = false;
      for (let ty = fy; ty < fy + h && !touchesRoad; ty++) {
        for (let tx = fx; tx < fx + w; tx++) {
          if (isRoadLocalTile(tx, ty)) {
            touchesRoad = true;
            break;
          }
        }
      }
      if (touchesRoad) {
        stats.buildingSkipped++;
        continue;
      }

      const footprint = tileRect(fx, fy, w, h);
      if (protectedZones.some((zone) => intersects(footprint, zone))) {
        stats.buildingSkipped++;
        continue;
      }

      const { door, approach } = getDoorAndApproach(facing, fx, fy, w, h);
      if (!isInsideChunkLocal(approach.x, approach.y) || isRoadLocalTile(approach.x, approach.y)) {
        stats.buildingSkipped++;
        continue;
      }
      const approachBox = tileRect(approach.x, approach.y);
      if (protectedZones.some((zone) => intersects(approachBox, zone))) {
        stats.buildingSkipped++;
        continue;
      }

      buildings.push({
        template: templateName,
        variant,
        x: chunkOriginX + fx,
        y: chunkOriginY + fy,
        facing,
      });

      for (let ty = fy; ty < fy + h; ty++) {
        for (let tx = fx; tx < fx + w; tx++) {
          footprintTiles.add(localTileKey(tx, ty));
        }
      }

      protectedZones.push(inflate(footprint, GAP));
      protectedZones.push(inflate(tileRect(door.x, door.y), GAP));
      protectedZones.push(inflate(approachBox, GAP));

      if (templateName === 'inn' || templateName === 'shop') {
        const horizontalFacing = facing === 'down' || facing === 'up';
        const primary = horizontalFacing
          ? { x: approach.x + 1, y: approach.y }
          : { x: approach.x, y: approach.y + 1 };
        const alternate = horizontalFacing
          ? { x: approach.x - 1, y: approach.y }
          : { x: approach.x, y: approach.y - 1 };
        if (tryPlaceSign(primary.x, primary.y) || tryPlaceSign(alternate.x, alternate.y)) {
          stats.autoSigns++;
        }
      }

      counters[templateName]++;
    }
  }

  // ---------------------------------------------------------------------
  // 2) Paths (formal garden grid replicated in every quadrant)
  // ---------------------------------------------------------------------
  const seenPaths = new Set();

  function addPathTile(q, u, v) {
    const mapped = q.map(u, v);
    const lx = q.ox + mapped.lx;
    const ly = q.oy + mapped.ly;
    if (!isInsideChunkLocal(lx, ly)) {
      return;
    }
    if (isRoadLocalTile(lx, ly)) {
      stats.pathRemovedRoad++;
      return;
    }
    if (footprintTiles.has(localTileKey(lx, ly))) {
      stats.pathRemovedBuilding++;
      return;
    }
    const gx = chunkOriginX + lx;
    const gy = chunkOriginY + ly;
    const key = `${gx},${gy}`;
    if (seenPaths.has(key)) {
      return;
    }
    seenPaths.add(key);
    paths.push({ x: gx, y: gy });
    pathTileSet.add(localTileKey(lx, ly));
  }

  for (const q of QUADRANTS) {
    for (const v of PATH_ROWS) {
      for (let u = 0; u <= QUAD_MAX; u++) {
        addPathTile(q, u, v);
      }
    }
    for (const u of PATH_COLS) {
      for (let v = 0; v <= QUAD_MAX; v++) {
        addPathTile(q, u, v);
      }
    }
  }
  paths.sort((a, b) => a.y - b.y || a.x - b.x);

  // ---------------------------------------------------------------------
  // 3) Decor (validated with the same rules the server uses)
  // ---------------------------------------------------------------------
  function tryPlaceDecor(q, template, u, v, quiet = false) {
    const reject = (reason) => {
      if (!quiet) {
        stats.rejectedDecor++;
        stats.rejectReasons[reason]++;
      }
      return false;
    };

    if (u < 0 || u > QUAD_MAX || v < 0 || v > QUAD_MAX) {
      return reject('outside');
    }
    const size = getDecorSize(template);
    const mapped = q.map(u, v);
    const lx = q.ox + mapped.lx;
    const ly = q.oy + mapped.ly;
    if (!isInsideChunkLocal(lx, ly)) {
      return reject('outside');
    }
    const box = {
      x: lx * TILE + TILE / 2 - size.w / 2,
      y: ly * TILE + TILE / 2 - size.h / 2,
      w: size.w,
      h: size.h,
    };
    const reason = canPlaceServerBox(box, true);
    if (reason) {
      return reject(reason);
    }

    decor.push({ template, x: chunkOriginX + lx, y: chunkOriginY + ly });
    protectedZones.push(inflate(box, GAP));
    return true;
  }

  for (const q of QUADRANTS) {
    const qStats = {
      id: q.id,
      byTemplate: {},
      features: 0,
      companions: 0,
      furniture: 0,
      small: 0,
      firs: 0,
      total: 0,
      rejected: 0,
    };
    const seed = hashSeed(cx, cy, q.id, 0xdec0);
    const rng = mulberry32(hashSeed(cx, cy, q.id, 0xfea7));
    const place = (template, u, v, group) => {
      const ok = tryPlaceDecor(q, template, u, v);
      if (ok) {
        qStats.byTemplate[template] = (qStats.byTemplate[template] || 0) + 1;
        if (group) {
          qStats[group]++;
        }
        qStats.total++;
      }
      return ok;
    };

    // 3a) Major feature / attraction slots.
    const featureOrder = shuffled(MAJOR_FEATURE_TYPES, mulberry32(hashSeed(cx, cy, q.id, 0x1111)));
    const placedFeatures = [];
    for (let i = 0; i < MAJOR_SLOTS.length; i++) {
      const [u, v] = MAJOR_SLOTS[i];
      const template = featureOrder[i % featureOrder.length];
      if (place(template, u, v, 'features')) {
        placedFeatures.push({ u, v, template, slotIndex: i });
      }
    }

    // 3b) Small gift/candy/snowman clusters near major attractions (2-4 tiles).
    for (const feature of placedFeatures) {
      const companionCount = rng() < 0.55 ? 2 : 1;
      for (let c = 0; c < companionCount; c++) {
        const template =
          COMPANION_POOL[(feature.slotIndex * 2 + c + ciOffset(chunkIndex) + q.id + Math.floor(rng() * 3)) % COMPANION_POOL.length];
        let placed = false;
        const start = Math.floor(rng() * NEAR_OFFSETS.length);
        for (let k = 0; k < NEAR_OFFSETS.length && !placed; k++) {
          const [dx, dy] = NEAR_OFFSETS[(start + k) % NEAR_OFFSETS.length];
          const u = feature.u + dx;
          const v = feature.v + dy;
          if (u < 0 || u > QUAD_MAX || v < 0 || v > QUAD_MAX) {
            continue;
          }
          if (tryPlaceDecor(q, template, u, v)) {
            qStats.byTemplate[template] = (qStats.byTemplate[template] || 0) + 1;
            qStats.companions++;
            qStats.total++;
            placed = true;
          }
        }
      }
    }

    // 3c) Path-side furniture: lamps along horizontal path rows.
    let lampIndex = 0;
    for (let r = 0; r < FURNITURE_ROWS.length; r++) {
      const v = FURNITURE_ROWS[r];
      const rot = (r * 2 + q.id * 3 + chunkIndex * 5 + (seed % 11)) % 11;
      const bases = [0, 3, 5, 8];
      for (const base of bases) {
        const u = ROW_LAMP_U[(base + rot) % ROW_LAMP_U.length];
        const template = (lampIndex++ + seed) % 4 === 0 ? 'lamp' : 'festive_lamp';
        if (place(template, u, v, 'furniture')) {
          // tracked in byTemplate
        }
      }
    }

    // 3d) Lamps along vertical path columns.
    for (let c = 0; c < COL_LAMP_U.length; c++) {
      const u = COL_LAMP_U[c];
      const rot = (c * 2 + q.id * 2 + chunkIndex * 3 + (seed % 10)) % 10;
      const bases = [1, 4, 7];
      for (const base of bases) {
        const v = COL_LAMP_V[(base + rot) % COL_LAMP_V.length];
        const template = (lampIndex++ + seed) % 4 === 0 ? 'lamp' : 'festive_lamp';
        place(template, u, v, 'furniture');
      }
    }

    // 3e) Benches along horizontal path rows.
    for (let r = 0; r < FURNITURE_ROWS.length; r++) {
      const v = FURNITURE_ROWS[r];
      const count = r % 2 === 0 ? 2 : 1;
      const rot = (r * 3 + q.id * 2 + chunkIndex * 4 + (seed % 7)) % 7;
      const bases = [1, 4];
      for (let k = 0; k < count; k++) {
        const u = BENCH_ROW_U[(bases[k] + rot) % BENCH_ROW_U.length];
        place('bench', u, v, 'furniture');
      }
    }

    // 3f) Festive lamps along road curb gaps (v=61 and u=61 canonical edges).
    {
      const rot = (q.id * 2 + chunkIndex * 3 + (seed % 8)) % 8;
      const bases = [0, 2, 5];
      for (const base of bases) {
        const u = CURB_POSITIONS[(base + rot) % CURB_POSITIONS.length];
        place('festive_lamp', u, QUAD_MAX, 'furniture');
      }
    }
    {
      const rot = (q.id * 3 + chunkIndex * 2 + 3 + (seed % 8)) % 8;
      const bases = [1, 3, 6];
      for (const base of bases) {
        const v = CURB_POSITIONS[(base + rot) % CURB_POSITIONS.length];
        place('festive_lamp', QUAD_MAX, v, 'furniture');
      }
    }

    // 3g) Small park decor rows inside plots.
    for (let r = 0; r < SMALL_ROWS.length; r++) {
      for (let c = 0; c < SMALL_COLS.length; c++) {
        const h = hashSeed(cx, cy, q.id, 0x5a11, r, c) % 100;
        if (h >= 54) {
          continue;
        }
        const template = SMALL_POOL[(r * 5 + c * 3 + chunkIndex + q.id * 2 + (h >> 4)) % SMALL_POOL.length];
        place(template, SMALL_COLS[c], SMALL_ROWS[r], 'small');
      }
    }

    // 3h) Small cluster at the canonical row-5 slot (30,54), which is too close
    // to the vertical path at u=31/32 for the wide attractions.
    {
      const idx = (chunkIndex + q.id + (seed & 3)) % ROW5_SLOT_TEMPLATES.length;
      place(ROW5_SLOT_TEMPLATES[idx], 30, 54, 'small');
      if (rng() < 0.6) {
        place(ROW5_SLOT_TEMPLATES[(idx + 1) % ROW5_SLOT_TEMPLATES.length], 29, 56, 'small');
      }
    }

    // 3i) Fir trees: deterministic random attempts across the quadrant.
    const firRng = mulberry32(hashSeed(cx, cy, q.id, 0xf1f1));
    for (let i = 0; i < FIR_ATTEMPTS; i++) {
      const u = Math.floor(firRng() * (QUAD_MAX + 1));
      const v = Math.floor(firRng() * (QUAD_MAX + 1));
      if (tryPlaceDecor(q, 'fir', u, v)) {
        qStats.byTemplate.fir = (qStats.byTemplate.fir || 0) + 1;
        qStats.firs++;
        qStats.total++;
      }
    }

    qStats.rejected = stats.rejectedDecor;
    stats.quadrants.push(qStats);
  }

  return {
    chunk: { buildings, decor, paths },
    stats,
    autoSigns,
  };
}

function ciOffset(chunkIndex) {
  return chunkIndex * 2 + 1;
}

// ---------------------------------------------------------------------
// Independent replay check: validates generated chunk data exactly the way
// the server's GenerateCustomChunk / TryPlaceAtTile / CanPlace would.
// ---------------------------------------------------------------------
function verifyGeneratedChunk(chunk, cx, cy, label) {
  const fail = (message) => {
    throw new Error(`[${label}] ${message}`);
  };
  if (!Array.isArray(chunk.buildings) || !Array.isArray(chunk.decor) || !Array.isArray(chunk.paths)) {
    fail('chunk arrays missing');
  }

  const originX = cx * CHUNK;
  const originY = cy * CHUNK;
  const protectedZones = [];
  const footprintTiles = new Set();
  const autoSignCount = { count: 0 };

  const canPlaceServer = (box) => {
    if (!boxInsideInner(box)) {
      return false;
    }
    if (intersectsRoad(box)) {
      return false;
    }
    return !protectedZones.some((zone) => intersects(box, zone));
  };

  const replaySign = (sx, sy) => {
    if (!isInsideChunkLocal(sx, sy)) {
      return false;
    }
    const size = getDecorSize('sign');
    const box = {
      x: sx * TILE + TILE / 2 - size.w / 2,
      y: sy * TILE + TILE / 2 - size.h / 2,
      w: size.w,
      h: size.h,
    };
    if (!canPlaceServer(box)) {
      return false;
    }
    protectedZones.push(inflate(box, GAP));
    autoSignCount.count++;
    return true;
  };

  // Buildings
  const quadrantBuildingCounts = [0, 0, 0, 0];
  for (const building of chunk.buildings) {
    const templateDef = getBuildingTemplate(building.template, building.variant);
    if (!templateDef) {
      fail(`unknown building ${building.template}:${building.variant}`);
    }
    const fx = building.x - originX;
    const fy = building.y - originY;
    const w = templateDef.width;
    const h = templateDef.height;
    if (fx < 0 || fy < 0 || fx + w > CHUNK || fy + h > CHUNK) {
      fail(`building outside chunk ${building.template}:${building.variant}`);
    }
    let touchesRoad = false;
    for (let ty = fy; ty < fy + h && !touchesRoad; ty++) {
      for (let tx = fx; tx < fx + w; tx++) {
        if (isRoadLocalTile(tx, ty)) {
          touchesRoad = true;
          break;
        }
      }
    }
    if (touchesRoad) {
      fail(`building touches road ${building.template}:${building.variant}`);
    }
    const footprint = tileRect(fx, fy, w, h);
    if (protectedZones.some((zone) => intersects(footprint, zone))) {
      fail(`building overlaps protected zone ${building.template}:${building.variant}`);
    }
    const { door, approach } = getDoorAndApproach(building.facing, fx, fy, w, h);
    if (!isInsideChunkLocal(approach.x, approach.y) || isRoadLocalTile(approach.x, approach.y)) {
      fail(`building approach invalid ${building.template}:${building.variant}`);
    }
    const approachBox = tileRect(approach.x, approach.y);
    if (protectedZones.some((zone) => intersects(approachBox, zone))) {
      fail(`building approach overlaps protected zone ${building.template}:${building.variant}`);
    }
    for (let ty = fy; ty < fy + h; ty++) {
      for (let tx = fx; tx < fx + w; tx++) {
        footprintTiles.add(localTileKey(tx, ty));
      }
    }
    protectedZones.push(inflate(footprint, GAP));
    protectedZones.push(inflate(tileRect(door.x, door.y), GAP));
    protectedZones.push(inflate(approachBox, GAP));
    if (building.template === 'inn' || building.template === 'shop') {
      const horizontalFacing = building.facing === 'down' || building.facing === 'up';
      const primary = horizontalFacing
        ? { x: approach.x + 1, y: approach.y }
        : { x: approach.x, y: approach.y + 1 };
      const alternate = horizontalFacing
        ? { x: approach.x - 1, y: approach.y }
        : { x: approach.x, y: approach.y - 1 };
      if (!replaySign(primary.x, primary.y)) {
        replaySign(alternate.x, alternate.y);
      }
    }
    const qid = (fx >= 66 ? 1 : 0) + (fy >= 66 ? 2 : 0);
    quadrantBuildingCounts[qid]++;
  }

  if (chunk.buildings.length !== 16) {
    fail(`expected 16 buildings, got ${chunk.buildings.length}`);
  }
  const innCount = chunk.buildings.filter((b) => b.template === 'inn').length;
  const shopCount = chunk.buildings.filter((b) => b.template === 'shop').length;
  if (innCount < 1 || shopCount < 1) {
    fail(`expected at least 1 inn and 1 shop, got inn=${innCount} shop=${shopCount}`);
  }
  for (const qid of [0, 1, 2, 3]) {
    if (quadrantBuildingCounts[qid] !== 4) {
      fail(`quadrant ${qid} building count ${quadrantBuildingCounts[qid]} != 4`);
    }
  }

  // Paths
  const pathSet = new Set();
  const pathQuadrantCounts = [0, 0, 0, 0];
  for (const pathItem of chunk.paths) {
    if (!Number.isInteger(pathItem.x) || !Number.isInteger(pathItem.y)) {
      fail('non-integer path coordinate');
    }
    const lx = pathItem.x - originX;
    const ly = pathItem.y - originY;
    if (!isInsideChunkLocal(lx, ly)) {
      fail(`path outside chunk at (${pathItem.x},${pathItem.y})`);
    }
    if (isRoadLocalTile(lx, ly)) {
      fail(`path on road at (${pathItem.x},${pathItem.y})`);
    }
    if (footprintTiles.has(localTileKey(lx, ly))) {
      fail(`path inside building footprint at (${pathItem.x},${pathItem.y})`);
    }
    const key = `${pathItem.x},${pathItem.y}`;
    if (pathSet.has(key)) {
      fail(`duplicate path at (${pathItem.x},${pathItem.y})`);
    }
    pathSet.add(key);
    const qid = (lx >= 66 ? 1 : 0) + (ly >= 66 ? 2 : 0);
    pathQuadrantCounts[qid]++;
  }
  for (const qid of [0, 1, 2, 3]) {
    if (pathQuadrantCounts[qid] < 450 || pathQuadrantCounts[qid] > 600) {
      fail(`quadrant ${qid} path count ${pathQuadrantCounts[qid]} outside 450..600`);
    }
  }

  const localPathTileSet = new Set();
  for (const pathItem of chunk.paths) {
    localPathTileSet.add(localTileKey(pathItem.x - originX, pathItem.y - originY));
  }

  // Decor
  const decorQuadrantCounts = [0, 0, 0, 0];
  const firQuadrantCounts = [0, 0, 0, 0];
  const templateTotals = {};
  for (const decorItem of chunk.decor) {
    const templateId = typeof decorItem.template === 'string' ? decorItem.template.trim().toLowerCase() : '';
    const size = getDecorSize(templateId);
    const lx = decorItem.x - originX;
    const ly = decorItem.y - originY;
    if (!isInsideChunkLocal(lx, ly)) {
      fail(`decor outside chunk at (${decorItem.x},${decorItem.y})`);
    }
    const box = {
      x: lx * TILE + TILE / 2 - size.w / 2,
      y: ly * TILE + TILE / 2 - size.h / 2,
      w: size.w,
      h: size.h,
    };
    if (!canPlaceServer(box)) {
      fail(`decor rejected by server rules: ${templateId} at (${decorItem.x},${decorItem.y})`);
    }
    if (boxOverlapsPathTile(box, localPathTileSet)) {
      fail(`decor overlaps path tile: ${templateId} at (${decorItem.x},${decorItem.y})`);
    }
    protectedZones.push(inflate(box, GAP));

    const qid = (lx >= 66 ? 1 : 0) + (ly >= 66 ? 2 : 0);
    decorQuadrantCounts[qid]++;
    if (templateId === 'fir') {
      firQuadrantCounts[qid]++;
    }
    templateTotals[templateId] = (templateTotals[templateId] || 0) + 1;
  }

  for (const qid of [0, 1, 2, 3]) {
    if (decorQuadrantCounts[qid] < 180 || decorQuadrantCounts[qid] > 350) {
      fail(`quadrant ${qid} decor count ${decorQuadrantCounts[qid]} outside 180..350`);
    }
    if (firQuadrantCounts[qid] < 100 || firQuadrantCounts[qid] > 150) {
      fail(`quadrant ${qid} fir count ${firQuadrantCounts[qid]} outside 100..150`);
    }
  }
  for (const majorType of MAJOR_FEATURE_TYPES) {
    if (!templateTotals[majorType] || templateTotals[majorType] < 1) {
      fail(`missing major attraction type ${majorType}`);
    }
  }
  if (chunk.paths.length < 1800 || chunk.paths.length > 2400) {
    fail(`chunk path total ${chunk.paths.length} outside expected 4x quadrant range`);
  }
  if (chunk.decor.length < 800 || chunk.decor.length > 1400) {
    fail(`chunk decor total ${chunk.decor.length} outside expected 4x quadrant range`);
  }

  return {
    buildings: chunk.buildings.length,
    inns: innCount,
    shops: shopCount,
    paths: chunk.paths.length,
    pathQuadrantCounts,
    decor: chunk.decor.length,
    decorQuadrantCounts,
    firQuadrantCounts,
    templateTotals,
    autoSigns: autoSignCount.count,
  };
}

// ---------------------------------------------------------------------
// Main
// ---------------------------------------------------------------------
function main() {
  const checkMode = process.argv.includes('--check');
  const raw = fs.readFileSync(MAP_PATH, 'utf8');
  const map = JSON.parse(raw);

  if (!map || typeof map !== 'object' || !map.chunks || typeof map.chunks !== 'object') {
    throw new Error('custom-map.json has an unexpected structure');
  }

  const versionBefore = map.version;
  const enabledBefore = map.enabled;
  const untouchedSnapshots = new Map();
  for (const [key, chunk] of Object.entries(map.chunks)) {
    if (!CITY_KEY_SET.has(key)) {
      untouchedSnapshots.set(key, JSON.stringify(chunk));
    }
  }

  const counters = { house: 0, inn: 0, shop: 0 };
  const generated = new Map();
  const chunkReports = [];

  let globalHouseVariants = new Set();
  let globalInnVariants = new Set();
  let globalShopVariants = new Set();

  CITY_CHUNKS.forEach(([cx, cy], chunkIndex) => {
    const key = `${cx},${cy}`;
    const result = buildCityChunk(cx, cy, chunkIndex, counters);
    generated.set(key, result);
    const validation = verifyGeneratedChunk(result.chunk, cx, cy, key);
    for (const building of result.chunk.buildings) {
      if (building.template === 'house') {
        globalHouseVariants.add(building.variant);
      } else if (building.template === 'inn') {
        globalInnVariants.add(building.variant);
      } else if (building.template === 'shop') {
        globalShopVariants.add(building.variant);
      }
    }
    chunkReports.push({ key, cx, cy, result, validation });
  });

  if (globalHouseVariants.size !== 8) {
    throw new Error(`House variants coverage incomplete: ${[...globalHouseVariants].sort().join(',')}`);
  }
  for (let v = 0; v < 4; v++) {
    if (!globalInnVariants.has(v)) {
      throw new Error(`Inn variant ${v} missing across city chunks`);
    }
    if (!globalShopVariants.has(v)) {
      throw new Error(`Shop variant ${v} missing across city chunks`);
    }
  }

  // Apply only the 8 generated chunks.
  for (const [key, result] of generated) {
    map.chunks[key] = result.chunk;
  }

  // Verify untouched chunks and top-level flags.
  if (map.version !== versionBefore || map.enabled !== enabledBefore) {
    throw new Error('version/enabled changed unexpectedly');
  }
  for (const [key, snapshot] of untouchedSnapshots) {
    if (JSON.stringify(map.chunks[key]) !== snapshot) {
      throw new Error(`Untouched chunk ${key} changed during generation`);
    }
  }
  if (JSON.stringify(map.chunks['0,0']) !== untouchedSnapshots.get('0,0')) {
    throw new Error("User's hub chunk (0,0) was modified");
  }
  if (Object.keys(map.chunks).length !== untouchedSnapshots.size + CITY_CHUNKS.length) {
    throw new Error('Unexpected chunk count change');
  }

  const outputText = `${JSON.stringify(map, null, 2)}\n`;

  if (checkMode) {
    const normalizedInput = `${JSON.stringify(JSON.parse(raw), null, 2)}\n`;
    if (normalizedInput !== outputText) {
      console.error('--check failed: custom-map.json does not match deterministic generator output.');
      process.exit(1);
    }
    console.log('--check passed: custom-map.json matches deterministic generator output.');
  } else {
    fs.writeFileSync(MAP_PATH, outputText, 'utf8');
  }

  console.log('');
  console.log('City chunk generation summary:');
  let totalDecor = 0;
  let totalPaths = 0;
  const allTemplates = {};
  for (const report of chunkReports) {
    const { key, result, validation } = report;
    totalDecor += validation.decor;
    totalPaths += validation.paths;
    for (const [template, count] of Object.entries(validation.templateTotals)) {
      allTemplates[template] = (allTemplates[template] || 0) + count;
    }
    const qSummary = validation.decorQuadrantCounts
      .map((count, qid) => `q${qid}:${count} (firs ${validation.firQuadrantCounts[qid]})`)
      .join(', ');
    console.log(
      `  (${key}): buildings=${validation.buildings} (inn=${validation.inns}, shop=${validation.shops}, autoSigns=${validation.autoSigns}) ` +
        `paths=${validation.paths} [${validation.pathQuadrantCounts.join('/')}] ` +
        `decor=${validation.decor} [${qSummary}] ` +
        `candidatesRejected=${result.stats.rejectedDecor}`,
    );
  }
  console.log('');
  console.log(`Total city chunks: ${chunkReports.length}`);
  console.log(`Total paths: ${totalPaths}`);
  console.log(`Total decor: ${totalDecor}`);
  console.log(
    'Decor template totals: ' +
      Object.entries(allTemplates)
        .sort((a, b) => b[1] - a[1] || a[0].localeCompare(b[0]))
        .map(([template, count]) => `${template}=${count}`)
        .join(', '),
  );
  console.log(
    `Variant coverage: houses=${[...globalHouseVariants].sort((a, b) => a - b).join(',')}; ` +
      `inns=${[...globalInnVariants].sort((a, b) => a - b).join(',')}; ` +
      `shops=${[...globalShopVariants].sort((a, b) => a - b).join(',')}`,
  );
  console.log(`Untouched chunks verified unchanged: ${untouchedSnapshots.size} (including hub (0,0))`);
  if (!checkMode) {
    console.log(`Wrote ${MAP_PATH} (${Buffer.byteLength(outputText, 'utf8')} bytes)`);
  }
}

main();
