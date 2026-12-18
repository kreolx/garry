// Deterministically mirrors the hand-authored top-left quadrant (q0) of hub
// chunk (0,0) into the remaining three quadrants (q1 top-right, q2 bottom-left,
// q3 bottom-right). Only chunk (0,0) is modified; every other chunk is
// preserved byte-for-byte after the JSON round-trip.
//
// Usage:
//   node scripts/style-hub-quadrants.mjs          # rewrite chunk (0,0) quadrants
//   node scripts/style-hub-quadrants.mjs --check  # verify current file matches generator output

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
  BUILDING_TEMPLATES_BY_ID,
  DECOR_TEMPLATES_BY_ID,
} from '../tools/map-editor/catalog.js';

const ROOT_DIR = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const MAP_PATH = path.join(ROOT_DIR, 'server', 'Hogsmeade.Server', 'World', 'custom-map.json');

const TILE = TILE_SIZE;
const CHUNK = CHUNK_TILES;
const HALF = CHUNK / 2; // 64
const CHUNK_PX_SIZE = CHUNK_PX;
const EDGE = DECOR_EDGE_MARGIN_PX; // 32
const GAP = DECOR_NEIGHBOR_GAP_PX; // 4
const ROAD_START = ROAD_LOCAL_MIN; // 62
const ROAD_END_EXCL = ROAD_LOCAL_MAX + 1; // 66
const ROAD_START_PX = ROAD_START * TILE; // 1984
const ROAD_WIDTH_PX = (ROAD_END_EXCL - ROAD_START) * TILE; // 128

const CHUNK_KEY = '0,0';
const HUB_CHUNK_X = 0;
const HUB_CHUNK_Y = 0;
const ORIGIN_TILE_X = HUB_CHUNK_X * CHUNK;
const ORIGIN_TILE_Y = HUB_CHUNK_Y * CHUNK;
const ORIGIN_PX_X = ORIGIN_TILE_X * TILE;
const ORIGIN_PX_Y = ORIGIN_TILE_Y * TILE;

const INNER = {
  left: ORIGIN_PX_X + EDGE,
  top: ORIGIN_PX_Y + EDGE,
  right: ORIGIN_PX_X + CHUNK_PX_SIZE - EDGE,
  bottom: ORIGIN_PX_Y + CHUNK_PX_SIZE - EDGE,
};

const ROAD_RECTS = [
  { x: ORIGIN_PX_X, y: ORIGIN_PX_Y + ROAD_START_PX, w: CHUNK_PX_SIZE, h: ROAD_WIDTH_PX },
  { x: ORIGIN_PX_X + ROAD_START_PX, y: ORIGIN_PX_Y, w: ROAD_WIDTH_PX, h: CHUNK_PX_SIZE },
];

const QUADRANTS = [
  { id: 1, mirrorX: true, mirrorY: false },
  { id: 2, mirrorX: false, mirrorY: true },
  { id: 3, mirrorX: true, mirrorY: true },
];

// q1 keeps the hub shop previously authored at (112,53) instead of the mirrored
// q0 inn slot (mirrored inn footprint is x=109..126, y=49..60).
const SPECIAL_Q1_SHOP = {
  template: 'shop',
  variant: 3,
  x: 112,
  y: 53,
  facing: 'down',
  name: 'Снежная ярмарка',
};

function getBuildingTemplate(template, variant) {
  const item = BUILDING_TEMPLATES_BY_ID[`${template}:${variant}`];
  if (!item) {
    throw new Error(`Unknown building template ${template}:${variant}`);
  }
  return item;
}

function getDecorSize(templateId) {
  const item = DECOR_TEMPLATES_BY_ID[templateId];
  if (!item) {
    throw new Error(`Unknown decor template: ${templateId}`);
  }
  return { w: item.widthPx, h: item.heightPx };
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

function tileRect(globalTileX, globalTileY, w = 1, h = 1) {
  return { x: globalTileX * TILE, y: globalTileY * TILE, w: w * TILE, h: h * TILE };
}

function isInsideChunkLocal(lx, ly) {
  return Number.isInteger(lx) && Number.isInteger(ly) && lx >= 0 && lx < CHUNK && ly >= 0 && ly < CHUNK;
}

function isRoadLocalTile(lx, ly) {
  const roadX = lx >= ROAD_START && lx < ROAD_END_EXCL;
  const roadY = ly >= ROAD_START && ly < ROAD_END_EXCL;
  return roadX || roadY;
}

function quadrantOfTile(lx, ly) {
  if (lx >= HALF && ly >= HALF) {
    return 3;
  }
  if (lx >= HALF) {
    return 1;
  }
  if (ly >= HALF) {
    return 2;
  }
  return 0;
}

function isQ0Item(item) {
  return item.x < HALF && item.y < HALF;
}

function transformFacing(facing, mirrorX, mirrorY) {
  let result = facing;
  if (mirrorX) {
    if (result === 'left') {
      result = 'right';
    } else if (result === 'right') {
      result = 'left';
    }
  }
  if (mirrorY) {
    if (result === 'up') {
      result = 'down';
    } else if (result === 'down') {
      result = 'up';
    }
  }
  return result;
}

function transformBuilding(building, mirrorX, mirrorY) {
  const template = getBuildingTemplate(building.template, building.variant);
  const x = mirrorX ? CHUNK - building.x - template.width : building.x;
  const y = mirrorY ? CHUNK - building.y - template.height : building.y;
  return {
    template: building.template,
    variant: building.variant,
    x,
    y,
    facing: transformFacing(building.facing, mirrorX, mirrorY),
  };
}

function transformTileX(x, mirrorX) {
  return mirrorX ? CHUNK - 1 - x : x;
}

function transformTileY(y, mirrorY) {
  return mirrorY ? CHUNK - 1 - y : y;
}

function sortBuildingsDeterministic(list) {
  return [...list].sort((a, b) => a.y - b.y || a.x - b.x);
}

// Server ChunkGenerator.GetDoorAndApproach (integers mirror C# int division).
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

// ---------------------------------------------------------------------
// Server custom-generation simulation.
// Replays GenerateCustomChunk / PlaceBuildingAt / TryPlaceAtTile / CanPlace
// for chunk (0,0): buildings (with auto inn/shop signs), then paths, then decor.
// ---------------------------------------------------------------------
function createServerSimulation() {
  const protectedZones = [];
  const autoSigns = [];
  const rejectedBuildings = [];
  const rejectedPaths = [];
  const rejectedDecor = [];

  function canPlace(box) {
    if (
      box.x < INNER.left ||
      box.y < INNER.top ||
      box.x + box.w > INNER.right ||
      box.y + box.h > INNER.bottom
    ) {
      return 'bounds';
    }
    if (ROAD_RECTS.some((road) => intersects(box, road))) {
      return 'road';
    }
    for (const zone of protectedZones) {
      if (intersects(box, zone)) {
        return 'protected';
      }
    }
    return null;
  }

  function tryPlaceAtTile(templateId, lx, ly) {
    if (!isInsideChunkLocal(lx, ly)) {
      return { ok: false, reason: 'outside' };
    }
    const size = getDecorSize(templateId);
    const cx = (ORIGIN_TILE_X + lx) * TILE + TILE / 2;
    const cy = (ORIGIN_TILE_Y + ly) * TILE + TILE / 2;
    const box = {
      x: cx - size.w / 2,
      y: cy - size.h / 2,
      w: size.w,
      h: size.h,
    };
    const reason = canPlace(box);
    if (reason) {
      return { ok: false, reason };
    }
    protectedZones.push(inflate(box, GAP));
    return { ok: true, box };
  }

  function placeBuildings(buildings) {
    for (const building of buildings) {
      const template = getBuildingTemplate(building.template, building.variant);
      const w = template.width;
      const h = template.height;
      const fx = building.x - ORIGIN_TILE_X;
      const fy = building.y - ORIGIN_TILE_Y;

      const reject = (reason) => {
        rejectedBuildings.push({
          template: building.template,
          variant: building.variant,
          x: building.x,
          y: building.y,
          facing: building.facing,
          reason,
        });
      };

      if (fx < 0 || fy < 0 || fx + w > CHUNK || fy + h > CHUNK) {
        reject('bounds');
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
        reject('road');
        continue;
      }

      const footprint = tileRect(ORIGIN_TILE_X + fx, ORIGIN_TILE_Y + fy, w, h);
      if (protectedZones.some((zone) => intersects(footprint, zone))) {
        reject('protected-footprint');
        continue;
      }

      const { door, approach } = getDoorAndApproach(building.facing, fx, fy, w, h);
      if (!isInsideChunkLocal(approach.x, approach.y) || isRoadLocalTile(approach.x, approach.y)) {
        reject('approach');
        continue;
      }

      const approachBox = tileRect(ORIGIN_TILE_X + approach.x, ORIGIN_TILE_Y + approach.y);
      if (protectedZones.some((zone) => intersects(approachBox, zone))) {
        reject('protected-approach');
        continue;
      }

      // PlaceBuildingAt protected zones (custom buildings pass includeRoadCorridor=false).
      protectedZones.push(inflate(footprint, GAP));
      protectedZones.push(inflate(tileRect(ORIGIN_TILE_X + door.x, ORIGIN_TILE_Y + door.y), GAP));
      protectedZones.push(inflate(approachBox, GAP));

      if (building.template === 'inn' || building.template === 'shop') {
        const horizontalFacing = building.facing === 'down' || building.facing === 'up';
        const primary = horizontalFacing
          ? { x: approach.x + 1, y: approach.y }
          : { x: approach.x, y: approach.y + 1 };
        const alternate = horizontalFacing
          ? { x: approach.x - 1, y: approach.y }
          : { x: approach.x, y: approach.y - 1 };
        let used = primary;
        let result = tryPlaceAtTile('sign', primary.x, primary.y);
        if (!result.ok) {
          used = alternate;
          result = tryPlaceAtTile('sign', alternate.x, alternate.y);
        }
        autoSigns.push({
          buildingTemplate: building.template,
          buildingX: building.x,
          buildingY: building.y,
          buildingFacing: building.facing,
          lx: used.x,
          ly: used.y,
          placed: result.ok,
          reason: result.reason ?? null,
        });
      }
    }
  }

  function placePaths(paths) {
    const seen = new Set();
    for (const pathItem of paths) {
      const lx = pathItem.x - ORIGIN_TILE_X;
      const ly = pathItem.y - ORIGIN_TILE_Y;
      if (!isInsideChunkLocal(lx, ly) || isRoadLocalTile(lx, ly)) {
        rejectedPaths.push({ ...pathItem, reason: 'bounds-or-road' });
        continue;
      }
      if (!seen.has(`${pathItem.x},${pathItem.y}`)) {
        seen.add(`${pathItem.x},${pathItem.y}`);
      }
      // Duplicates are silently ignored by the server path loop.
    }
  }

  function placeDecor(decorEntries) {
    for (const entry of decorEntries) {
      const templateId = typeof entry.template === 'string' ? entry.template.trim().toLowerCase() : '';
      let size;
      try {
        size = getDecorSize(templateId);
      } catch {
        rejectedDecor.push({ ...entry, reason: 'unknown-template' });
        continue;
      }
      const lx = entry.x - ORIGIN_TILE_X;
      const ly = entry.y - ORIGIN_TILE_Y;
      if (!isInsideChunkLocal(lx, ly)) {
        rejectedDecor.push({ ...entry, reason: 'outside' });
        continue;
      }
      const cx = (ORIGIN_TILE_X + lx) * TILE + TILE / 2;
      const cy = (ORIGIN_TILE_Y + ly) * TILE + TILE / 2;
      const box = {
        x: cx - size.w / 2,
        y: cy - size.h / 2,
        w: size.w,
        h: size.h,
      };
      const reason = canPlace(box);
      if (reason) {
        rejectedDecor.push({ ...entry, reason });
        continue;
      }
      protectedZones.push(inflate(box, GAP));
    }
  }

  return {
    placeBuildings,
    placePaths,
    placeDecor,
    autoSigns,
    rejectedBuildings,
    rejectedPaths,
    rejectedDecor,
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

  const chunk = map.chunks[CHUNK_KEY];
  if (!chunk || !Array.isArray(chunk.buildings) || !Array.isArray(chunk.decor) || !Array.isArray(chunk.paths)) {
    throw new Error(`Missing or malformed hub chunk ${CHUNK_KEY}`);
  }

  const untouchedSnapshots = new Map();
  for (const [key, value] of Object.entries(map.chunks)) {
    if (key !== CHUNK_KEY) {
      untouchedSnapshots.set(key, JSON.stringify(value));
    }
  }

  // -------------------------------------------------------------------
  // 1) Snapshot q0 (top-left quadrant) without modifying it.
  // -------------------------------------------------------------------
  const q0Buildings = chunk.buildings.filter(isQ0Item);
  const q0Decor = chunk.decor.filter(isQ0Item);
  const q0Paths = chunk.paths.filter(isQ0Item);

  if (q0Buildings.length === 0 || q0Decor.length === 0 || q0Paths.length === 0) {
    throw new Error('Hub chunk q0 snapshot is empty');
  }
  for (const building of q0Buildings) {
    const template = getBuildingTemplate(building.template, building.variant);
    if (
      building.x < 0 ||
      building.y < 0 ||
      building.x + template.width > HALF ||
      building.y + template.height > HALF
    ) {
      throw new Error(
        `q0 building ${building.template}:${building.variant} at (${building.x},${building.y}) does not fit inside q0`,
      );
    }
  }

  // -------------------------------------------------------------------
  // 2) Build transformed q1/q2/q3 copies of q0.
  // -------------------------------------------------------------------
  const targetBuildingsByQuadrant = new Map();
  for (const quadrant of QUADRANTS) {
    const copied = q0Buildings.map((building) => transformBuilding(building, quadrant.mirrorX, quadrant.mirrorY));
    if (quadrant.id === 1) {
      let replaced = 0;
      for (let i = 0; i < copied.length; i++) {
        const building = copied[i];
        if (building.template === 'inn' && building.x === 109 && building.y === 49) {
          copied[i] = {
            template: SPECIAL_Q1_SHOP.template,
            variant: SPECIAL_Q1_SHOP.variant,
            x: SPECIAL_Q1_SHOP.x,
            y: SPECIAL_Q1_SHOP.y,
            facing: SPECIAL_Q1_SHOP.facing,
            name: SPECIAL_Q1_SHOP.name,
          };
          replaced++;
        }
      }
      if (replaced !== 1) {
        throw new Error(`Expected to replace exactly one mirrored q0 inn in q1, replaced ${replaced}`);
      }
      const shopTemplate = getBuildingTemplate(SPECIAL_Q1_SHOP.template, SPECIAL_Q1_SHOP.variant);
      if (
        SPECIAL_Q1_SHOP.x < 0 ||
        SPECIAL_Q1_SHOP.y < 0 ||
        SPECIAL_Q1_SHOP.x + shopTemplate.width > CHUNK ||
        SPECIAL_Q1_SHOP.y + shopTemplate.height > CHUNK
      ) {
        throw new Error('Special q1 shop footprint is outside the chunk');
      }
    }
    for (const building of copied) {
      const template = getBuildingTemplate(building.template, building.variant);
      if (
        building.x < 0 ||
        building.y < 0 ||
        building.x + template.width > CHUNK ||
        building.y + template.height > CHUNK
      ) {
        throw new Error(`Transformed building ${building.template}:${building.variant} is outside the chunk`);
      }
      const qid = quadrantOfTile(building.x, building.y);
      if (qid !== quadrant.id) {
        throw new Error(
          `Transformed building ${building.template}:${building.variant} at (${building.x},${building.y}) landed in q${qid}, expected q${quadrant.id}`,
        );
      }
    }
    targetBuildingsByQuadrant.set(quadrant.id, sortBuildingsDeterministic(copied));
  }

  const targetDecorByQuadrant = new Map();
  for (const quadrant of QUADRANTS) {
    targetDecorByQuadrant.set(
      quadrant.id,
      q0Decor.map((entry) => ({
        template: entry.template,
        x: transformTileX(entry.x, quadrant.mirrorX),
        y: transformTileY(entry.y, quadrant.mirrorY),
      })),
    );
  }

  const targetPathsByQuadrant = new Map();
  const seenPathKeys = new Set(q0Paths.map((entry) => `${entry.x},${entry.y}`));
  for (const quadrant of QUADRANTS) {
    const mapped = [];
    for (const entry of q0Paths) {
      const x = transformTileX(entry.x, quadrant.mirrorX);
      const y = transformTileY(entry.y, quadrant.mirrorY);
      if (!isInsideChunkLocal(x, y)) {
        throw new Error(`Transformed path at (${x},${y}) is outside the chunk`);
      }
      const qid = quadrantOfTile(x, y);
      if (qid !== quadrant.id) {
        throw new Error(`Transformed path at (${x},${y}) landed in q${qid}, expected q${quadrant.id}`);
      }
      const key = `${x},${y}`;
      if (seenPathKeys.has(key)) {
        continue;
      }
      seenPathKeys.add(key);
      mapped.push({ x, y });
    }
    targetPathsByQuadrant.set(quadrant.id, mapped);
  }

  // -------------------------------------------------------------------
  // 3) Simulate server custom generation in final output order and drop
  //    any mirrored decor from q1/q2/q3 that the server would reject.
  // -------------------------------------------------------------------
  const candidateBuildings = [...q0Buildings];
  for (const quadrant of QUADRANTS) {
    candidateBuildings.push(...targetBuildingsByQuadrant.get(quadrant.id));
  }
  const candidatePaths = [...q0Paths];
  for (const quadrant of QUADRANTS) {
    candidatePaths.push(...targetPathsByQuadrant.get(quadrant.id));
  }

  const candidateDecorByQuadrant = new Map();
  for (const quadrant of QUADRANTS) {
    candidateDecorByQuadrant.set(
      quadrant.id,
      targetDecorByQuadrant.get(quadrant.id).map((entry) => ({ ...entry, quadrant: quadrant.id })),
    );
  }
  const candidateDecor = [...q0Decor];
  for (const quadrant of QUADRANTS) {
    candidateDecor.push(...candidateDecorByQuadrant.get(quadrant.id));
  }

  const sim = createServerSimulation();
  sim.placeBuildings(candidateBuildings);
  if (sim.rejectedBuildings.length > 0) {
    throw new Error(
      `Server simulation rejected buildings: ${JSON.stringify(sim.rejectedBuildings)}`,
    );
  }
  sim.placePaths(candidatePaths);
  if (sim.rejectedPaths.length > 0) {
    throw new Error(`Server simulation rejected paths: ${JSON.stringify(sim.rejectedPaths)}`);
  }
  sim.placeDecor(candidateDecor);

  const rejectedDecorSet = new Set(
    sim.rejectedDecor.map((entry) => `${entry.quadrant ?? 0}:${entry.template}:${entry.x}:${entry.y}`),
  );
  const removedTargetDecor = [];
  const q0RejectedDecor = [];
  for (const entry of sim.rejectedDecor) {
    const qid = quadrantOfTile(entry.x, entry.y);
    if (qid === 0) {
      q0RejectedDecor.push({ ...entry, quadrant: 0 });
    } else {
      removedTargetDecor.push({ ...entry, quadrant: qid });
    }
  }

  const finalBuildings = [...q0Buildings];
  for (const quadrant of QUADRANTS) {
    finalBuildings.push(...targetBuildingsByQuadrant.get(quadrant.id));
  }

  const finalPaths = [...q0Paths];
  for (const quadrant of QUADRANTS) {
    finalPaths.push(...targetPathsByQuadrant.get(quadrant.id));
  }

  const acceptedTargetDecorByQuadrant = new Map();
  for (const quadrant of QUADRANTS) {
    const accepted = [];
    for (const entry of candidateDecorByQuadrant.get(quadrant.id)) {
      const key = `${entry.quadrant}:${entry.template}:${entry.x}:${entry.y}`;
      if (rejectedDecorSet.has(key)) {
        continue;
      }
      accepted.push({ template: entry.template, x: entry.x, y: entry.y });
    }
    acceptedTargetDecorByQuadrant.set(quadrant.id, accepted);
  }

  const finalDecor = [...q0Decor];
  for (const quadrant of QUADRANTS) {
    finalDecor.push(...acceptedTargetDecorByQuadrant.get(quadrant.id));
  }

  // -------------------------------------------------------------------
  // 4) Independent replay check of the final chunk data.
  // -------------------------------------------------------------------
  const replay = createServerSimulation();
  replay.placeBuildings(finalBuildings);
  if (replay.rejectedBuildings.length > 0) {
    throw new Error(`Final replay rejected buildings: ${JSON.stringify(replay.rejectedBuildings)}`);
  }
  replay.placePaths(finalPaths);
  if (replay.rejectedPaths.length > 0) {
    throw new Error(`Final replay rejected paths: ${JSON.stringify(replay.rejectedPaths)}`);
  }
  replay.placeDecor(finalDecor);
  for (const entry of replay.rejectedDecor) {
    const qid = quadrantOfTile(entry.x - ORIGIN_TILE_X, entry.y - ORIGIN_TILE_Y);
    if (qid !== 0) {
      throw new Error(
        `Final replay rejected target decor in q${qid}: ${entry.template} at (${entry.x},${entry.y}) (${entry.reason})`,
      );
    }
  }
  if (replay.autoSigns.some((sign) => !sign.placed)) {
    throw new Error(`Final replay failed to place an automatic inn/shop sign: ${JSON.stringify(replay.autoSigns)}`);
  }

  const finalQuadrantCounts = [0, 1, 2, 3].map((qid) => ({
    id: qid,
    buildings: finalBuildings.filter((b) => quadrantOfTile(b.x, b.y) === qid).length,
    decor: finalDecor.filter((d) => quadrantOfTile(d.x, d.y) === qid).length,
    paths: finalPaths.filter((p) => quadrantOfTile(p.x, p.y) === qid).length,
  }));
  for (const count of finalQuadrantCounts) {
    if (count.buildings !== q0Buildings.length) {
      throw new Error(`q${count.id} building count ${count.buildings} != q0 ${q0Buildings.length}`);
    }
    if (count.decor > q0Decor.length) {
      throw new Error(`q${count.id} decor count ${count.decor} exceeds q0 ${q0Decor.length}`);
    }
    if (count.paths !== q0Paths.length) {
      throw new Error(`q${count.id} path count ${count.paths} != q0 ${q0Paths.length}`);
    }
  }
  if (q0RejectedDecor.length !== replay.rejectedDecor.filter((entry) => quadrantOfTile(entry.x, entry.y) === 0).length) {
    throw new Error('q0 rejected decor count changed between simulations');
  }

  // q0 prefix must be byte-for-byte identical to the original snapshot.
  if (JSON.stringify(finalBuildings.slice(0, q0Buildings.length)) !== JSON.stringify(q0Buildings)) {
    throw new Error('q0 buildings changed unexpectedly');
  }
  if (JSON.stringify(finalDecor.slice(0, q0Decor.length)) !== JSON.stringify(q0Decor)) {
    throw new Error('q0 decor changed unexpectedly');
  }
  if (JSON.stringify(finalPaths.slice(0, q0Paths.length)) !== JSON.stringify(q0Paths)) {
    throw new Error('q0 paths changed unexpectedly');
  }

  // -------------------------------------------------------------------
  // 5) Apply to hub chunk only and verify every other chunk is untouched.
  // -------------------------------------------------------------------
  chunk.buildings = finalBuildings;
  chunk.decor = finalDecor;
  chunk.paths = finalPaths;

  if (map.version !== versionBefore || map.enabled !== enabledBefore) {
    throw new Error('version/enabled changed unexpectedly');
  }
  for (const [key, snapshot] of untouchedSnapshots) {
    if (JSON.stringify(map.chunks[key]) !== snapshot) {
      throw new Error(`Untouched chunk ${key} changed during generation`);
    }
  }
  if (Object.keys(map.chunks).length !== untouchedSnapshots.size + 1) {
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

  // -------------------------------------------------------------------
  // 6) Report
  // -------------------------------------------------------------------
  console.log('');
  console.log('Hub chunk (0,0) quadrant mirror summary:');
  for (const count of finalQuadrantCounts) {
    console.log(
      `  q${count.id}: buildings=${count.buildings} decor=${count.decor} paths=${count.paths}`,
    );
  }
  console.log(`  q0 rejected decor kept unchanged: ${q0RejectedDecor.length}`);
  if (q0RejectedDecor.length > 0) {
    for (const entry of q0RejectedDecor) {
      console.log(`    q0 kept reject: ${entry.template} at (${entry.x},${entry.y}) [${entry.reason}]`);
    }
  }
  console.log(`  mirrored decor removed (server rejects): ${removedTargetDecor.length}`);
  for (const entry of removedTargetDecor) {
    console.log(`    q${entry.quadrant} removed: ${entry.template} at (${entry.x},${entry.y}) [${entry.reason}]`);
  }
  console.log(`  auto inn/shop signs: ${replay.autoSigns.length}`);
  for (const sign of replay.autoSigns) {
    console.log(
      `    ${sign.buildingTemplate} at (${sign.buildingX},${sign.buildingY}) -> sign (${sign.lx},${sign.ly})`,
    );
  }
  console.log(`  untouched chunks verified unchanged: ${untouchedSnapshots.size}`);
  if (!checkMode) {
    console.log(`Wrote ${MAP_PATH} (${Buffer.byteLength(outputText, 'utf8')} bytes)`);
  }
}

main();
