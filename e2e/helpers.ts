import { expect, Page, Browser, BrowserContext, test as base } from '@playwright/test';
import path from 'node:path';

const e2eDir = __dirname;
const runId = Date.now().toString(36);
let playerSequence = 0;
export const screenshotsDir = path.join(e2eDir, 'artifacts', 'screenshots');

export interface MiniGameStateShape {
  game: 'gobstones' | 'explodingSnap' | 'wizardChess';
  matchId: string;
  phase: 'waiting' | 'active' | 'finished';
  lastSeq: number;
  serverTimeMs: number;
  players: Array<{ id: string; name: string; kind: string; connected: boolean; score: number }>;
  turn?: { playerId: string; number: number; deadlineMs?: number; remainingMs?: number } | null;
  board: Record<string, unknown> & {
    balls?: Array<{ id: string; ownerId: string; x: number; y: number; vx: number; vy: number; moving: boolean }>;
    ballsMoving?: boolean;
    turnsPlayed?: number;
    cards?: Array<{ id: string; index: number; state: 'hidden' | 'revealed' | 'matched'; face?: string; matchedBy?: string }>;
    flippedIds?: string[];
    resolveAtMs?: number;
    deckSize?: number;
    vsNpc?: boolean;
    puzzleId?: string;
    playerColor?: 'white' | 'black';
    pieces?: Array<{ id: string; type: string; color: string; square: string }>;
    history?: Array<{ uci: string }>;
    wrongAttempts?: number;
  };
  result?: {
    reason: string;
    winnerId?: string | null;
    isDraw: boolean;
    scores: Record<string, number>;
    rewards: Array<{ playerId: string; tickets: number; kind: string }>;
  } | null;
}

export interface AtmosphereObjectDiagnostics {
  x: number;
  y: number;
  width: number;
  height: number;
  displayWidth: number;
  displayHeight: number;
  scaleX: number;
  scaleY: number;
  visible: boolean;
}

export interface AtmosphereDiagnostics {
  overlay: AtmosphereObjectDiagnostics | null;
  fogFar: AtmosphereObjectDiagnostics | null;
  fogNear: AtmosphereObjectDiagnostics | null;
}

export interface Diagnostics {
  status: string;
  statusMessage: string;
  playerId: string;
  displayName: string;
  instance: {
    districtId: string;
    instanceId: string;
    originChunkX: number;
    originChunkY: number;
    worldSeed: string;
    generatorVersion: number;
  } | null;
  serverTick: string;
  latencyMs: number;
  self: {
    serverPosition: { x: number; y: number };
    predictedPosition: { x: number; y: number };
    renderPosition: { x: number; y: number };
    interiorId: string;
    seatId: string;
    direction: number;
    moving: boolean;
    snowballHits: string;
    snowballsThrown: string;
    pendingInputs: number;
    health?: { current: number; max: number } | null;
  };
  players: Array<{
    playerId: string;
    displayName: string;
    x: number;
    y: number;
    interiorId: string;
    seatId: string;
    moving: boolean;
    snowballHits: string;
    snowballsThrown: string;
    healthCurrent?: number;
    healthMax?: number;
  }>;
  latestPlayers: Array<{
    playerId: string;
    displayName: string;
    x: number;
    y: number;
    interiorId: string;
    seatId: string;
    moving: boolean;
    snowballHits: string;
    snowballsThrown: string;
    healthCurrent?: number;
    healthMax?: number;
  }>;
  snowballs: Array<{ snowballId: string; ownerPlayerId: string; x: number; y: number }>;
  enemies: Array<{
    enemyId: string;
    kind: string;
    x: number;
    y: number;
    healthCurrent: number;
    healthMax: number;
    direction: number;
    animation: number;
    animationStartedServerTick: string;
  }>;
  chunks: {
    cached: number;
    pending: number;
    hits: number;
    misses: number;
    evictions: number;
    keys: string[];
  };
  interiors: string[];
  wallet: { galleons: string; tickets: string; version: string } | null;
  catalog: Array<{ itemId: string; priceGalleons: string }>;
  magic: {
    activeWandId: string;
    selectedSpellId: string;
    learnedSpells: string[];
    spellCount: number;
  } | null;
  spellEffects: Array<{
    effectId: string;
    spellId: string;
    ownerPlayerId: string;
    targetPlayerId: string;
    x: number;
    y: number;
  }>;
  interactionTarget: { type: string; id: string; label: string } | null;
  minigame: {
    matchId: string;
    gameKind: number;
    stateSeq: string;
    state: MiniGameStateShape | null;
    end: { reason: string; result: MiniGameStateShape['result'] } | null;
  } | null;
  duel?: {
    challenge: {
      challengeId: string;
      challengerPlayerId: string;
      challengerDisplayName: string;
      expiresAtUnixMs: string;
    } | null;
    active: {
      duelId: string;
      opponentPlayerId: string;
      opponentDisplayName: string;
    } | null;
    leaderboard: {
      self: {
        playerId: string;
        displayName: string;
        rating: number;
        wins: number;
        losses: number;
        rank: number;
      } | null;
      topCount: number;
    } | null;
  };
  lastError: { code: number; message: string; fatal: boolean; at: number } | null;
  scene: {
    renderer: {
      type: string;
      maxTextureSize: number | null;
      probeMaxTextureSize: number | null;
      requested: string;
      probe: { ok: boolean; reason: string } | null;
      fallback: boolean;
    } | null;
    camera: { scrollX: number; scrollY: number; zoom: number; width: number; height: number };
    atmosphere: AtmosphereDiagnostics | null;
    pointer: { x: number; y: number; worldX: number; worldY: number } | null;
    aim: { worldX: number; worldY: number; active: boolean } | null;
    input: {
      enabled: boolean;
      clearHeld: boolean;
      interactQueued: boolean;
      throwQueued: boolean;
      mouseThrowHeld?: boolean;
      snowballCooldownRemainingMs?: number;
      selectedSpellId?: string;
      spellCooldownRemainingMs?: number;
      joystick: { x: number; y: number };
      keysDown: string[];
      lastSentAgeMs: number | null;
    } | null;
    visibility: string;
  } | null;
}

declare global {
  interface Window {
    __hogsmeade?: {
      getDiagnostics(): Diagnostics;
      realtimeClient: {
        predictor: { isInitialized: boolean };
        chunkCache: {
          getCollidersNear(x: number, y: number, r: number, out: unknown[]): Array<{ colliderId: string; bounds: unknown }>;
        };
      };
    };
  }
}

export class ConsoleGuard {
  private readonly problems: string[] = [];
  private readonly ignoredErrors: Array<(url: string, text: string) => boolean> = [];

  watch(page: Page, label: string): void {
    page.on('pageerror', (error) => {
      this.problems.push(`[${label}] pageerror: ${error.message}`);
    });
    page.on('console', (msg) => {
      if (msg.type() !== 'error') return;
      const url = msg.location().url ?? '';
      const text = msg.text();
      if (url.includes('/api/auth/session') && text.includes('401')) {
        return;
      }
      if (this.ignoredErrors.some((ignore) => ignore(url, text))) {
        return;
      }
      this.problems.push(`[${label}] console.error: ${text} (${url})`);
    });
  }

  /**
   * Временно игнорирует ожидаемые console.error (например, намеренно упавшие
   * bootstrap-запросы). Возвращает идемпотентную функцию снятия фильтра.
   */
  ignoreConsoleErrors(predicate: (url: string, text: string) => boolean): () => void {
    this.ignoredErrors.push(predicate);
    let active = true;
    return () => {
      if (!active) return;
      active = false;
      const index = this.ignoredErrors.indexOf(predicate);
      if (index >= 0) this.ignoredErrors.splice(index, 1);
    };
  }

  assertClean(): void {
    expect(this.problems, `Unexpected browser console/page errors:\n${this.problems.join('\n')}`).toEqual([]);
  }
}

export const test = base.extend<{ consoleGuard: ConsoleGuard }>({
  consoleGuard: async ({}, use) => {
    const guard = new ConsoleGuard();
    await use(guard);
    guard.assertClean();
  },
});

export { expect };

export async function getDiag(page: Page): Promise<Diagnostics> {
  return page.evaluate(() => {
    if (!window.__hogsmeade) throw new Error('window.__hogsmeade is not exposed');
    return window.__hogsmeade.getDiagnostics();
  });
}

export async function openPlayer(
  browser: Browser,
  guard: ConsoleGuard,
  options: {
    name: string;
    gender?: 'female' | 'male';
    instanceId?: string;
    renderer?: string;
    initScript?: Parameters<Page['addInitScript']>[0];
    contextOptions?: Parameters<Browser['newContext']>[0];
    viewport?: { width: number; height: number };
  },
): Promise<{ context: BrowserContext; page: Page }> {
  const context = await browser.newContext({
    viewport: options.viewport ?? { width: 1280, height: 800 },
    locale: 'ru-RU',
    ...options.contextOptions,
  });
  const page = await context.newPage();
  if (options.initScript) {
    await page.addInitScript(options.initScript);
  }
  const uniqueName = `${options.name.slice(0, 40)}-${runId}-${++playerSequence}`;
  guard.watch(page, options.name);
  try {
    await loginPlayer(page, uniqueName, options.instanceId, options.renderer, options.gender);
  } catch (error) {
    await context.close();
    throw error;
  }
  return { context, page };
}

export async function loginPlayer(page: Page, name: string, instanceId?: string, renderer?: string, gender: 'female' | 'male' = 'female'): Promise<void> {
  await page.bringToFront();
  const url = renderer ? `/?renderer=${encodeURIComponent(renderer)}` : '/';
  if (instanceId !== undefined) {
    await page.addInitScript((value) => {
      try {
        localStorage.setItem('hogsmeade.preferredInstance', value);
      } catch {
        // Ignore storage access errors (e.g. restricted contexts).
      }
    }, instanceId);
  }
  await page.goto(url);
  await expect(page.getByTestId('auth-name')).toBeVisible();
  await page.getByTestId('auth-name').fill(name);
  await page.getByTestId('auth-login').click();
  await page.waitForFunction(() => {
    if (document.querySelector('[data-testid="profile-submit"]')) return true;
    const h = window.__hogsmeade;
    return h?.getDiagnostics().status === 'connected';
  }, undefined, { timeout: 30_000 });
  const profileSubmit = page.getByTestId('profile-submit');
  if (await profileSubmit.isVisible()) {
    await page.getByTestId('profile-name').fill(name);
    await page.getByTestId(`profile-gender-${gender}`).click();
    await page.getByTestId('profile-faculty-gryffindor').click();
    await profileSubmit.click();
  }
  await page.waitForFunction(() => {
    const h = window.__hogsmeade;
    if (!h) return false;
    const d = h.getDiagnostics();
    return d.status === 'connected'
      && d.instance !== null
      && d.wallet !== null
      && d.chunks.cached > 0
      && h.realtimeClient.predictor.isInitialized;
  }, undefined, { timeout: 30_000 });
}

export async function walkTo(
  page: Page,
  target: { x: number; y: number },
  order: 'xy' | 'yx' | 'direct' = 'xy',
  tolerance = 6,
): Promise<void> {
  await page.bringToFront();
  if (order === 'direct') {
    await walkAxes(page, target, tolerance);
    return;
  }
  if (order === 'xy') {
    await walkAxes(page, { x: target.x }, tolerance);
    await walkAxes(page, { y: target.y }, tolerance);
  } else {
    await walkAxes(page, { y: target.y }, tolerance);
    await walkAxes(page, { x: target.x }, tolerance);
  }
}

async function walkAxes(page: Page, target: { x?: number; y?: number }, tolerance: number, depth = 0): Promise<void> {
  const start = Date.now();
  const held = new Set<string>();
  let lastX = Number.POSITIVE_INFINITY;
  let lastY = Number.POSITIVE_INFINITY;
  let lastProgressAt = Date.now();

  const releaseAll = async () => {
    for (const key of Array.from(held)) {
      await page.keyboard.up(key);
      held.delete(key);
    }
  };

  try {
    while (Date.now() - start < 25_000) {
      const diag = await getDiag(page);
      const pos = diag.self.predictedPosition;
      const dx = target.x === undefined ? 0 : target.x - pos.x;
      const dy = target.y === undefined ? 0 : target.y - pos.y;
      const wanted = new Set<string>();
      if (target.x !== undefined && Math.abs(dx) > tolerance) wanted.add(dx > 0 ? 'd' : 'a');
      if (target.y !== undefined && Math.abs(dy) > tolerance) wanted.add(dy > 0 ? 's' : 'w');

      if (wanted.size === 0) {
        await releaseAll();
        await page.waitForTimeout(90);
        const settled = (await getDiag(page)).self.predictedPosition;
        const stillDx = target.x === undefined ? 0 : Math.abs(target.x - settled.x);
        const stillDy = target.y === undefined ? 0 : Math.abs(target.y - settled.y);
        if (stillDx <= tolerance && stillDy <= tolerance) {
          return;
        }
        lastX = settled.x;
        lastY = settled.y;
        lastProgressAt = Date.now();
        continue;
      }

      const maxDiff = Math.max(target.x === undefined ? 0 : Math.abs(dx), target.y === undefined ? 0 : Math.abs(dy));
      if (maxDiff <= 36) {
        await releaseAll();
        const fineKey = Array.from(wanted)[0];
        await page.keyboard.down(fineKey);
        await page.waitForTimeout(32);
        await page.keyboard.up(fineKey);
        await page.waitForTimeout(85);
        const finePos = (await getDiag(page)).self.predictedPosition;
        if (Math.hypot(finePos.x - lastX, finePos.y - lastY) > 0.5) {
          lastX = finePos.x;
          lastY = finePos.y;
          lastProgressAt = Date.now();
        }
        continue;
      }

      for (const key of Array.from(held)) {
        if (!wanted.has(key)) {
          await page.keyboard.up(key);
          held.delete(key);
        }
      }
      for (const key of wanted) {
        if (!held.has(key)) {
          await page.keyboard.down(key);
          held.add(key);
        }
      }

      if (Math.hypot(pos.x - lastX, pos.y - lastY) > 1.5) {
        lastX = pos.x;
        lastY = pos.y;
        lastProgressAt = Date.now();
      } else if (Date.now() - lastProgressAt > 1_400) {
        if (depth === 0) {
          await releaseAll();
          const sidestepY = target.x !== undefined && target.y === undefined;
          const detour = sidestepY ? pos.y + 40 : pos.x + 40;
          await walkAxes(page, sidestepY ? { y: detour } : { x: detour }, 6, 1);
          lastX = Number.POSITIVE_INFINITY;
          lastY = Number.POSITIVE_INFINITY;
          lastProgressAt = Date.now();
          continue;
        }
        const colliders = await page.evaluate(({ x, y }) => {
          const out: Array<{ colliderId: string; bounds: unknown }> = [];
          window.__hogsmeade!.realtimeClient.chunkCache.getCollidersNear(x, y, 24, out);
          return out.map((c) => ({ id: c.colliderId, bounds: c.bounds }));
        }, pos);
        throw new Error(`Movement stalled at (${pos.x.toFixed(1)}, ${pos.y.toFixed(1)}) toward ${JSON.stringify(target)}. Nearby colliders: ${JSON.stringify(colliders)}`);
      }

      await page.waitForTimeout(70);
    }
    const diag = await getDiag(page);
    throw new Error(`Movement timed out toward ${JSON.stringify(target)}. State: ${JSON.stringify({
      pos: diag.self.predictedPosition,
      serverPos: diag.self.serverPosition,
      pendingInputs: diag.self.pendingInputs,
      status: diag.status,
      lastError: diag.lastError,
      input: diag.scene?.input,
    })}`);
  } finally {
    await releaseAll();
  }
}

export async function grantViaUi(page: Page, galleons: number, tickets: number): Promise<void> {
  await page.bringToFront();
  const before = await getDiag(page);
  const prevGalleons = BigInt(before.wallet?.galleons ?? '0');
  const prevTickets = BigInt(before.wallet?.tickets ?? '0');

  await page.getByTestId('hud-devmock').click();
  await expect(page.getByTestId('dev-grant-submit')).toBeVisible();
  await page.getByTestId('dev-grant-galleons').fill(String(galleons));
  await page.getByTestId('dev-grant-tickets').fill(String(tickets));
  await page.getByTestId('dev-grant-submit').click();

  await expect.poll(async () => {
    const d = await getDiag(page);
    return { g: d.wallet?.galleons, t: d.wallet?.tickets };
  }).toEqual({
    g: (prevGalleons + BigInt(galleons)).toString(),
    t: (prevTickets + BigInt(tickets)).toString(),
  });

  await page.keyboard.press('Escape');
  await expect(page.getByTestId('dev-grant-submit')).toBeHidden();
}

export async function openShopViaBarkeeper(page: Page): Promise<void> {
  await page.bringToFront();
  // Enter the tavern if the player is still outdoors.
  if (!(await getDiag(page)).self.interiorId) {
    await walkTo(page, { x: 368, y: 816 }, 'xy');
    await expect.poll(async () => (await getDiag(page)).interactionTarget?.id).toBe('door_3_3');
    await page.keyboard.press('e');
    await expect.poll(async () => (await getDiag(page)).self.interiorId).toContain('int_');
  }
  // Approach the barkeeper NPC near the top of the tavern interior.
  await walkTo(page, { x: 240, y: 160 }, 'yx', 4);
  await walkTo(page, { x: 144, y: 112 }, 'yx', 4);
  await walkTo(page, { x: 144, y: 80 }, 'direct', 4);
  await expect.poll(async () => (await getDiag(page)).interactionTarget?.type).toBe('npc');
  await page.keyboard.press('e');
  await page.getByTestId('dialogue-open-shop').click();
}

export interface SnowTileTarget {
  chunkX: number;
  chunkY: number;
  localX: number;
  localY: number;
  centerX: number;
  centerY: number;
  standX: number;
  standY: number;
}

export async function findDeepSnowTile(page: Page): Promise<SnowTileTarget> {
  return page.evaluate(() => {
    const cache = window.__hogsmeade!.realtimeClient.chunkCache as unknown as {
      peek(cx: number, cy: number): {
        descriptor: {
          chunkX: number;
          chunkY: number;
          buildings: Array<{ footprint?: { x: number; y: number; width: number; height: number } }>;
          doors: Array<{ approachTile?: { x: number; y: number } }>;
          collisions: Array<{ bounds?: { x: number; y: number; width: number; height: number } }>;
        };
      } | undefined;
      getSnowDelta(cx: number, cy: number, lx: number, ly: number, now: number): { state: number } | undefined;
      getCollidersNear(x: number, y: number, r: number, out: Array<{ bounds?: { x: number; y: number; width: number; height: number } }>): unknown;
    };
    const entry = cache.peek(0, 0);
    if (!entry) throw new Error('Chunk 0,0 is not loaded');
    const d = entry.descriptor;
    const now = Date.now();

    for (let ly = 34; ly <= 38; ly += 1) {
      for (let lx = 18; lx <= 29; lx += 1) {
        const gx = lx;
        const gy = ly;
        const cx = gx * 32 + 16;
        const cy = gy * 32 + 16;
        const inBuilding = d.buildings.some((b) => {
          const f = b.footprint;
          return f && cx >= f.x && cx < f.x + f.width && cy >= f.y && cy < f.y + f.height;
        });
        if (inBuilding) continue;
        if (d.doors.some((door) => door.approachTile?.x === gx && door.approachTile?.y === gy)) continue;
        const hitCollision = d.collisions.some((c) => {
          const r = c.bounds;
          if (!r) return false;
          return r.x < gx * 32 + 30 && r.x + r.width > gx * 32 + 2 && r.y < gy * 32 + 30 && r.y + r.height > gy * 32 + 2;
        });
        if (hitCollision) continue;
        if ((cache.getSnowDelta(0, 0, lx, ly, now)?.state ?? 1) !== 1) continue;

        const standX = cx;
        const standY = cy - 40;
        const standColliders: Array<{ bounds?: { x: number; y: number; width: number; height: number } }> = [];
        cache.getCollidersNear(standX, standY, 12, standColliders);
        const standBlocked = standColliders.some((c) => {
          const r = c.bounds;
          if (!r) return false;
          const nx = Math.max(r.x, Math.min(standX, r.x + r.width));
          const ny = Math.max(r.y, Math.min(standY, r.y + r.height));
          return Math.hypot(standX - nx, standY - ny) < 11;
        });
        if (standBlocked) continue;

        return { chunkX: 0, chunkY: 0, localX: lx, localY: ly, centerX: cx, centerY: cy, standX, standY };
      }
    }
    throw new Error('No deep snow tile found near spawn');
  });
}

export async function saveScreenshot(page: Page, name: string): Promise<string> {
  const file = path.join(screenshotsDir, `${name}.png`);
  await page.screenshot({ path: file });
  return file;
}
