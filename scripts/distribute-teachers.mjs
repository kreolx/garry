// Deterministically distributes the spell-teacher roster over the 3x3 city.
// Existing non-teacher NPCs and every unrelated map property are preserved.
//
// Usage:
//   node scripts/distribute-teachers.mjs          # update custom-map.json
//   node scripts/distribute-teachers.mjs --check  # verify without writing

import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import {
  TILE_SIZE,
  CHUNK_TILES,
  ROAD_LOCAL_MIN,
  ROAD_LOCAL_MAX,
  DECOR_EDGE_MARGIN_PX,
  BUILDING_TEMPLATES_BY_ID,
  DECOR_TEMPLATES_BY_ID,
} from '../tools/map-editor/catalog.js';

const ROOT_DIR = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const MAP_PATH = path.join(ROOT_DIR, 'server', 'Hogsmeade.Server', 'World', 'custom-map.json');
const CHUNK_PX = CHUNK_TILES * TILE_SIZE;

const TEACHERS = [
  { dialogueId: 'village_charms', name: 'Профессор Пухль' },
  { dialogueId: 'village_tricks', name: 'Мадам Лучезарная' },
  { dialogueId: 'village_dueling', name: 'Профессор Дуэлянт' },
  { dialogueId: 'forest_creatures', name: 'Магистр Трюфель' },
  { dialogueId: 'forest_growth', name: 'Профессор Ветвистая' },
  { dialogueId: 'forest_combat', name: 'Профессор Огневик' },
  { dialogueId: 'lake_ice', name: 'Леди Изморозь' },
  { dialogueId: 'lake_water', name: 'Профессор Плесень' },
  { dialogueId: 'lake_dark', name: 'Профессор Теневой' },
  { dialogueId: 'mountain_wind', name: 'Магистр Вихревой' },
  { dialogueId: 'mountain_echo', name: 'Профессор Гулькина' },
  { dialogueId: 'mountain_healing', name: 'Профессор Живица' },
  { dialogueId: 'castle_transfiguration', name: 'Мадам Чашкина' },
  { dialogueId: 'castle_illusions', name: 'Профессор Мираж' },
  { dialogueId: 'castle_healing', name: 'Мадам Милосердие' },
];
const TEACHER_BY_ID = new Map(TEACHERS.map((teacher) => [teacher.dialogueId, teacher]));

// Sorted by y, then x: corners get one, edges get two, and the hub gets three.
const CITY_CHUNKS = [
  { cx: -1, cy: -1, count: 1 },
  { cx: 0, cy: -1, count: 2 },
  { cx: 1, cy: -1, count: 1 },
  { cx: -1, cy: 0, count: 2 },
  { cx: 0, cy: 0, count: 3 },
  { cx: 1, cy: 0, count: 2 },
  { cx: -1, cy: 1, count: 1 },
  { cx: 0, cy: 1, count: 2 },
  { cx: 1, cy: 1, count: 1 },
];
const CITY_KEYS = new Set(CITY_CHUNKS.map(({ cx, cy }) => `${cx},${cy}`));

function isSpellTeacher(npc) {
  return npc !== null && typeof npc === 'object' && npc.role === 'spell_teacher';
}

function clearExistingTeachers(map) {
  let removedChunkNpcs = 0;
  let removedBuildingNpcs = 0;

  for (const [key, chunk] of Object.entries(map.chunks)) {
    if (chunk === null || typeof chunk !== 'object' || Array.isArray(chunk)) {
      throw new Error(`Chunk ${key} is not an object`);
    }

    if (chunk.npcs !== undefined) {
      if (!Array.isArray(chunk.npcs)) {
        throw new Error(`Chunk ${key} has a non-array npcs property`);
      }
      const kept = chunk.npcs.filter((npc) => !isSpellTeacher(npc));
      removedChunkNpcs += chunk.npcs.length - kept.length;
      if (kept.length > 0) {
        chunk.npcs = kept;
      } else {
        delete chunk.npcs;
      }
    }

    if (chunk.buildings === undefined) {
      continue;
    }
    if (!Array.isArray(chunk.buildings)) {
      throw new Error(`Chunk ${key} has a non-array buildings property`);
    }
    for (const building of chunk.buildings) {
      if (building === null || typeof building !== 'object' || building.npcs === undefined) {
        continue;
      }
      if (!Array.isArray(building.npcs)) {
        throw new Error(`A building in chunk ${key} has a non-array npcs property`);
      }
      const kept = building.npcs.filter((npc) => !isSpellTeacher(npc));
      removedBuildingNpcs += building.npcs.length - kept.length;
      if (kept.length > 0) {
        building.npcs = kept;
      } else {
        delete building.npcs;
      }
    }
  }

  return { removedChunkNpcs, removedBuildingNpcs };
}

function rectanglesOverlap(a, b) {
  return (
    a.x < b.x + b.width &&
    a.x + a.width > b.x &&
    a.y < b.y + b.height &&
    a.y + a.height > b.y
  );
}

function tileRectangle(x, y, width = 1, height = 1) {
  return {
    x: x * TILE_SIZE,
    y: y * TILE_SIZE,
    width: width * TILE_SIZE,
    height: height * TILE_SIZE,
  };
}

function createOutdoorFinder(chunk, cx, cy) {
  const buildingRectangles = [];
  const decorRectangles = [];
  const parkAnchors = [];
  const occupiedTiles = new Set();

  for (const npc of chunk.npcs ?? []) {
    if (npc !== null && typeof npc === 'object' && Number.isInteger(npc.x) && Number.isInteger(npc.y)) {
      occupiedTiles.add(`${npc.x},${npc.y}`);
    }
  }

  for (const building of chunk.buildings ?? []) {
    if (building === null || typeof building !== 'object') {
      continue;
    }
    const definition = BUILDING_TEMPLATES_BY_ID[`${building.template}:${building.variant ?? 0}`];
    if (!definition || !Number.isInteger(building.x) || !Number.isInteger(building.y)) {
      continue;
    }
    buildingRectangles.push(tileRectangle(building.x, building.y, definition.width, definition.height));
  }

  for (const decor of chunk.decor ?? []) {
    if (decor === null || typeof decor !== 'object') {
      continue;
    }
    const templateId = typeof decor.template === 'string' ? decor.template.trim().toLowerCase() : '';
    const definition = DECOR_TEMPLATES_BY_ID[templateId];
    if (!definition || !Number.isInteger(decor.x) || !Number.isInteger(decor.y)) {
      continue;
    }
    const centerX = decor.x * TILE_SIZE + TILE_SIZE / 2;
    const centerY = decor.y * TILE_SIZE + TILE_SIZE / 2;
    decorRectangles.push({
      x: centerX - definition.widthPx / 2,
      y: centerY - definition.heightPx / 2,
      width: definition.widthPx,
      height: definition.heightPx,
    });
    if (definition.groupId === 'park') {
      parkAnchors.push({ x: decor.x, y: decor.y });
    }
  }

  const originX = cx * CHUNK_TILES;
  const originY = cy * CHUNK_TILES;
  const originPxX = originX * TILE_SIZE;
  const originPxY = originY * TILE_SIZE;
  const candidates = [];

  for (let ly = 0; ly < CHUNK_TILES; ly++) {
    for (let lx = 0; lx < CHUNK_TILES; lx++) {
      const onRoad =
        (lx >= ROAD_LOCAL_MIN && lx <= ROAD_LOCAL_MAX) ||
        (ly >= ROAD_LOCAL_MIN && ly <= ROAD_LOCAL_MAX);
      if (onRoad) {
        continue;
      }

      const x = originX + lx;
      const y = originY + ly;
      const rectangle = tileRectangle(x, y);
      const insideInnerMargin =
        rectangle.x >= originPxX + DECOR_EDGE_MARGIN_PX &&
        rectangle.y >= originPxY + DECOR_EDGE_MARGIN_PX &&
        rectangle.x + rectangle.width <= originPxX + CHUNK_PX - DECOR_EDGE_MARGIN_PX &&
        rectangle.y + rectangle.height <= originPxY + CHUNK_PX - DECOR_EDGE_MARGIN_PX;
      if (!insideInnerMargin) {
        continue;
      }
      if (
        buildingRectangles.some((other) => rectanglesOverlap(rectangle, other)) ||
        decorRectangles.some((other) => rectanglesOverlap(rectangle, other))
      ) {
        continue;
      }

      let parkDistance = 0;
      if (parkAnchors.length > 0) {
        parkDistance = Number.POSITIVE_INFINITY;
        for (const anchor of parkAnchors) {
          const dx = x - anchor.x;
          const dy = y - anchor.y;
          parkDistance = Math.min(parkDistance, dx * dx + dy * dy);
        }
      }
      candidates.push({ x, y, parkDistance });
    }
  }

  candidates.sort((a, b) => a.parkDistance - b.parkDistance || a.y - b.y || a.x - b.x);

  return () => {
    const tile = candidates.find((candidate) => !occupiedTiles.has(`${candidate.x},${candidate.y}`));
    if (!tile) {
      throw new Error(`No free outdoor fallback tile remains in city chunk (${cx},${cy})`);
    }
    occupiedTiles.add(`${tile.x},${tile.y}`);
    return { x: tile.x, y: tile.y };
  };
}

function distributeTeachers(map) {
  const placements = [];
  let rosterIndex = 0;

  for (const { cx, cy, count } of CITY_CHUNKS) {
    const key = `${cx},${cy}`;
    const chunk = map.chunks[key];
    if (chunk === null || typeof chunk !== 'object' || !Array.isArray(chunk.buildings)) {
      throw new Error(`Missing or malformed city chunk ${key}`);
    }

    const sortedBuildings = chunk.buildings
      .map((building, index) => ({ building, index }))
      .filter(({ building }) => building !== null && typeof building === 'object')
      .sort(
        (a, b) =>
          (a.building.y ?? 0) - (b.building.y ?? 0) ||
          (a.building.x ?? 0) - (b.building.x ?? 0) ||
          a.index - b.index,
      );
    const candidates = ['inn', 'house'].flatMap((template) =>
      sortedBuildings.filter(({ building }) => building.template === template),
    );
    let findOutdoorTile;

    for (let slot = 0; slot < count; slot++) {
      const teacher = TEACHERS[rosterIndex++];
      const candidate = candidates[slot];

      if (candidate) {
        const { building } = candidate;
        if ((building.npcs ?? []).some(isSpellTeacher)) {
          throw new Error(`Building ${building.template}@${building.x},${building.y} already has a teacher`);
        }
        building.npcs = [
          ...(building.npcs ?? []),
          { role: 'spell_teacher', name: teacher.name, dialogueId: teacher.dialogueId },
        ];
        placements.push({
          key,
          teacher,
          location: `${building.template}@${building.x},${building.y}`,
          template: building.template,
        });
        continue;
      }

      findOutdoorTile ??= createOutdoorFinder(chunk, cx, cy);
      const { x, y } = findOutdoorTile();
      chunk.npcs ??= [];
      chunk.npcs.push({
        role: 'spell_teacher',
        name: teacher.name,
        dialogueId: teacher.dialogueId,
        x,
        y,
        facing: 'down',
      });
      placements.push({ key, teacher, location: `outdoor@${x},${y}`, template: 'outdoor' });
    }
  }

  if (rosterIndex !== TEACHERS.length) {
    throw new Error(`Assigned ${rosterIndex} teachers instead of ${TEACHERS.length}`);
  }
  return placements;
}

function validateDistribution(map, placements) {
  const teacherEntries = [];
  const rosterReferences = [];

  for (const [key, chunk] of Object.entries(map.chunks)) {
    for (const npc of chunk.npcs ?? []) {
      if (npc === null || typeof npc !== 'object') {
        continue;
      }
      if (isSpellTeacher(npc)) {
        teacherEntries.push({ npc, key });
      }
      if (TEACHER_BY_ID.has(npc.dialogueId)) {
        rosterReferences.push({ npc, key });
      }
    }

    for (const building of chunk.buildings ?? []) {
      if (building === null || typeof building !== 'object') {
        continue;
      }
      let buildingTeacherCount = 0;
      for (const npc of building.npcs ?? []) {
        if (npc === null || typeof npc !== 'object') {
          continue;
        }
        if (isSpellTeacher(npc)) {
          teacherEntries.push({ npc, key });
          buildingTeacherCount++;
        }
        if (TEACHER_BY_ID.has(npc.dialogueId)) {
          rosterReferences.push({ npc, key });
        }
      }
      if (buildingTeacherCount > 1) {
        throw new Error(`More than one teacher in ${building.template}@${building.x},${building.y}`);
      }
    }
  }

  if (teacherEntries.length !== TEACHERS.length) {
    throw new Error(`Map contains ${teacherEntries.length} spell teachers instead of ${TEACHERS.length}`);
  }
  for (const entry of teacherEntries) {
    if (!CITY_KEYS.has(entry.key)) {
      throw new Error(`Teacher ${entry.npc.dialogueId ?? '<unknown>'} is outside the city in chunk ${entry.key}`);
    }
  }
  for (const teacher of TEACHERS) {
    const references = rosterReferences.filter(({ npc }) => npc.dialogueId === teacher.dialogueId);
    if (references.length !== 1) {
      throw new Error(`Teacher dialogueId ${teacher.dialogueId} occurs ${references.length} times`);
    }
    const { npc, key } = references[0];
    if (npc.role !== 'spell_teacher' || npc.name !== teacher.name) {
      throw new Error(`Teacher ${teacher.dialogueId} has the wrong role or name in chunk ${key}`);
    }
  }

  for (const { cx, cy, count } of CITY_CHUNKS) {
    const key = `${cx},${cy}`;
    const actual = placements.filter((placement) => placement.key === key).length;
    if (actual !== count) {
      throw new Error(`City chunk ${key} received ${actual} teachers instead of ${count}`);
    }
  }
}

function printDiffSummary(actual, expected) {
  const actualLines = actual.split('\n');
  const expectedLines = expected.split('\n');
  let prefix = 0;
  while (prefix < actualLines.length && prefix < expectedLines.length && actualLines[prefix] === expectedLines[prefix]) {
    prefix++;
  }
  let suffix = 0;
  while (
    suffix < actualLines.length - prefix &&
    suffix < expectedLines.length - prefix &&
    actualLines[actualLines.length - 1 - suffix] === expectedLines[expectedLines.length - 1 - suffix]
  ) {
    suffix++;
  }
  const removed = actualLines.length - prefix - suffix;
  const added = expectedLines.length - prefix - suffix;

  console.error('--check failed: custom-map.json does not match the deterministic teacher distribution.');
  console.error(
    `Diff summary: first difference at line ${prefix + 1}; differing span -${removed} +${added} lines; ` +
      `size ${Buffer.byteLength(actual, 'utf8')} -> ${Buffer.byteLength(expected, 'utf8')} bytes.`,
  );
  if (removed > 0) {
    console.error(`  actual: ${actualLines[prefix]?.slice(0, 180) ?? '<end of file>'}`);
  }
  if (added > 0) {
    console.error(`  expected: ${expectedLines[prefix]?.slice(0, 180) ?? '<end of file>'}`);
  }
}

function printSummary(placements, removed, outputText, checkMode) {
  console.log('Spell teacher distribution:');
  for (const { cx, cy, count } of CITY_CHUNKS) {
    const key = `${cx},${cy}`;
    console.log(`  (${key}): ${count}`);
    for (const placement of placements.filter((item) => item.key === key)) {
      console.log(
        `    ${placement.teacher.dialogueId} — ${placement.teacher.name} -> ${placement.location}`,
      );
    }
  }

  const inns = placements.filter((placement) => placement.template === 'inn').length;
  const houses = placements.filter((placement) => placement.template === 'house').length;
  const outdoor = placements.filter((placement) => placement.template === 'outdoor').length;
  console.log(
    `Total: ${placements.length} teachers (inns=${inns}, houses=${houses}, outdoor=${outdoor}); ` +
      `removed previous chunk/building teachers=${removed.removedChunkNpcs}/${removed.removedBuildingNpcs}.`,
  );
  console.log(
    `${checkMode ? 'Checked' : 'Wrote'} ${path.relative(ROOT_DIR, MAP_PATH)} ` +
      `(${Buffer.byteLength(outputText, 'utf8')} bytes).`,
  );
}

function main() {
  const checkMode = process.argv.includes('--check');
  const raw = fs.readFileSync(MAP_PATH, 'utf8');
  const map = JSON.parse(raw);
  if (map === null || typeof map !== 'object' || map.chunks === null || typeof map.chunks !== 'object') {
    throw new Error('custom-map.json has an unexpected structure');
  }
  if (CITY_CHUNKS.reduce((sum, chunk) => sum + chunk.count, 0) !== TEACHERS.length) {
    throw new Error('City chunk counts do not match the teacher roster');
  }

  const version = map.version;
  const enabled = map.enabled;
  const removed = clearExistingTeachers(map);
  const placements = distributeTeachers(map);
  if (map.version !== version || map.enabled !== enabled) {
    throw new Error('Top-level version/enabled changed unexpectedly');
  }
  validateDistribution(map, placements);

  const outputText = `${JSON.stringify(map, null, 2)}\n`;
  validateDistribution(JSON.parse(outputText), placements);

  if (checkMode) {
    if (raw === outputText) {
      console.log('--check passed: custom-map.json matches the deterministic teacher distribution.');
    } else {
      printDiffSummary(raw, outputText);
      process.exitCode = 1;
    }
  } else {
    fs.writeFileSync(MAP_PATH, outputText, 'utf8');
  }

  printSummary(placements, removed, outputText, checkMode);
}

main();
