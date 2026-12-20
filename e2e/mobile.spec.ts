import { devices } from '@playwright/test';
import type { Page } from '@playwright/test';
import {
  test,
  expect,
  openPlayer,
  getDiag,
  saveScreenshot,
  Diagnostics,
  AtmosphereObjectDiagnostics,
} from './helpers';

interface Point {
  x: number;
  y: number;
}

interface AtmosphereSnapshot {
  viewport: { width: number; height: number };
  canvas: {
    width: number;
    height: number;
    clientWidth: number;
    clientHeight: number;
  } | null;
  scene: Diagnostics['scene'];
}

async function readAtmosphereSnapshot(page: Page): Promise<AtmosphereSnapshot> {
  return page.evaluate(() => {
    const canvas = document.querySelector<HTMLCanvasElement>('#game canvas');
    const scene = window.__hogsmeade?.getDiagnostics().scene ?? null;
    return {
      viewport: { width: window.innerWidth, height: window.innerHeight },
      canvas: canvas
        ? {
            width: canvas.width,
            height: canvas.height,
            clientWidth: canvas.clientWidth,
            clientHeight: canvas.clientHeight,
          }
        : null,
      scene,
    };
  });
}

function computeAtmosphereScreenBounds(
  camera: { width: number; height: number; zoom: number },
  object: AtmosphereObjectDiagnostics,
): { left: number; top: number; right: number; bottom: number } {
  // Объекты атмосферы имеют origin(0,0) и scrollFactor(0), камера — origin 0.5.
  const originPx = camera.width * 0.5;
  const originPy = camera.height * 0.5;
  const left = originPx + camera.zoom * (object.x - originPx);
  const top = originPy + camera.zoom * (object.y - originPy);
  const right = left + object.displayWidth * camera.zoom;
  const bottom = top + object.displayHeight * camera.zoom;
  return { left, top, right, bottom };
}

function collectAtmosphereCoverageProblems(snapshot: AtmosphereSnapshot): string[] {
  const problems: string[] = [];
  if (!snapshot.scene) {
    return ['scene diagnostics ещё недоступны'];
  }
  const { camera, atmosphere } = snapshot.scene;
  const { viewport, canvas } = snapshot;

  if (!(camera.width > 0) || !(camera.height > 0) || !(camera.zoom > 0)) {
    problems.push(`Размеры/zoom камеры должны быть положительными: ${JSON.stringify(camera)}`);
  }
  if (Math.abs(camera.width - viewport.width) > 1 || Math.abs(camera.height - viewport.height) > 1) {
    problems.push(`Камера ${camera.width}x${camera.height} не совпадает с viewport ${viewport.width}x${viewport.height}`);
  }

  if (!canvas) {
    problems.push('Канвас #game canvas не найден');
  } else {
    if (!(canvas.width > 0) || !(canvas.height > 0) || !(canvas.clientWidth > 0) || !(canvas.clientHeight > 0)) {
      problems.push(`Размеры канваса и backing store должны быть положительными: ${JSON.stringify(canvas)}`);
    } else {
      if (Math.abs(canvas.clientWidth - camera.width) > 1 || Math.abs(canvas.clientHeight - camera.height) > 1) {
        problems.push(`CSS-размер канваса ${canvas.clientWidth}x${canvas.clientHeight} не совпадает с камерой ${camera.width}x${camera.height}`);
      }
      if (Math.abs(canvas.clientWidth - viewport.width) > 1 || Math.abs(canvas.clientHeight - viewport.height) > 1) {
        problems.push(`CSS-размер канваса ${canvas.clientWidth}x${canvas.clientHeight} не совпадает с viewport ${viewport.width}x${viewport.height}`);
      }
      const backingScaleX = canvas.width / canvas.clientWidth;
      const backingScaleY = canvas.height / canvas.clientHeight;
      if (backingScaleX < 0.99 || backingScaleX > 4 || Math.abs(backingScaleX - backingScaleY) > 0.05) {
        problems.push(`Некорректный масштаб backing store ${backingScaleX}x${backingScaleY}: ${JSON.stringify(canvas)}`);
      }
      if (canvas.width < camera.width - 1 || canvas.height < camera.height - 1) {
        problems.push(`Backing store ${canvas.width}x${canvas.height} меньше камеры ${camera.width}x${camera.height}`);
      }
    }
  }

  if (!atmosphere) {
    problems.push('Диагностика scene.atmosphere отсутствует');
    return problems;
  }
  if (!atmosphere.overlay || !atmosphere.fogFar || !atmosphere.fogNear) {
    problems.push(`Слои атмосферы должны существовать: ${JSON.stringify(atmosphere)}`);
    return problems;
  }
  if (!atmosphere.overlay.visible) problems.push('Тонировка (overlay) должна быть видна на улице');
  if (!atmosphere.fogFar.visible) problems.push('Дальний туман (fogFar) должен быть виден на улице');

  const layers: Array<[string, AtmosphereObjectDiagnostics]> = [
    ['overlay', atmosphere.overlay],
    ['fogFar', atmosphere.fogFar],
  ];
  // На низком качестве графики ближний туман намеренно скрыт; проверяем его границы, только если он видим.
  if (atmosphere.fogNear.visible) {
    layers.push(['fogNear', atmosphere.fogNear]);
  }

  for (const [label, object] of layers) {
    if (!(object.width > 0) || !(object.height > 0) || !(object.displayWidth > 0) || !(object.displayHeight > 0)
      || !(object.scaleX > 0) || !(object.scaleY > 0)) {
      problems.push(`${label}: размеры и масштаб должны быть положительными: ${JSON.stringify(object)}`);
      continue;
    }
    const bounds = computeAtmosphereScreenBounds(camera, object);
    if (Math.abs(bounds.left) > 1
      || Math.abs(bounds.top) > 1
      || Math.abs(bounds.right - camera.width) > 1
      || Math.abs(bounds.bottom - camera.height) > 1) {
      problems.push(
        `${label}: экранные границы [${bounds.left.toFixed(2)}, ${bounds.top.toFixed(2)} .. ${bounds.right.toFixed(2)}, ${bounds.bottom.toFixed(2)}]`
        + ` не покрывают камеру ${camera.width}x${camera.height} (zoom=${camera.zoom}, объект=${JSON.stringify(object)})`,
      );
    }
  }

  return problems;
}

const CHUNK_SIZE_PX = 4096;
const WORLD_CHUNK_MIN = -4;
const WORLD_CHUNK_MAX = 4;
// WorldScene.syncVisibleChunks запрашивает видимые чанки с marginChunks: 2.
const CHUNK_REQUEST_MARGIN = 2;

interface ChunkRequestBounds {
  minChunkX: number;
  minChunkY: number;
  maxChunkX: number;
  maxChunkY: number;
}

function computeChunkRequestBounds(
  center: { x: number; y: number },
  viewWidth: number,
  viewHeight: number,
): ChunkRequestBounds {
  return {
    minChunkX: Math.floor((center.x - viewWidth / 2) / CHUNK_SIZE_PX) - CHUNK_REQUEST_MARGIN,
    minChunkY: Math.floor((center.y - viewHeight / 2) / CHUNK_SIZE_PX) - CHUNK_REQUEST_MARGIN,
    maxChunkX: Math.floor((center.x + viewWidth / 2) / CHUNK_SIZE_PX) + CHUNK_REQUEST_MARGIN,
    maxChunkY: Math.floor((center.y + viewHeight / 2) / CHUNK_SIZE_PX) + CHUNK_REQUEST_MARGIN,
  };
}

function isInChunkBounds(cx: number, cy: number, bounds: ChunkRequestBounds): boolean {
  return cx >= bounds.minChunkX && cx <= bounds.maxChunkX
    && cy >= bounds.minChunkY && cy <= bounds.maxChunkY;
}

async function assertInitialChunksValid(page: Page): Promise<void> {
  // Ждём хабовый чанк и чанк игрока независимо от порядка ответов на параллельные запросы.
  await expect.poll(async () => {
    const diag = await getDiag(page);
    const pos = diag.self.predictedPosition;
    const playerKey = `${Math.floor(pos.x / CHUNK_SIZE_PX)},${Math.floor(pos.y / CHUNK_SIZE_PX)}`;
    return diag.chunks.cached >= 3
      && diag.chunks.keys.includes('0,0')
      && diag.chunks.keys.includes(playerKey);
  }, { message: 'Ожидание загрузки хабового чанка 0,0 и чанка игрока' }).toBe(true);

  const snapshot = await page.evaluate(() => {
    const diag = window.__hogsmeade!.getDiagnostics();
    const cache = window.__hogsmeade!.realtimeClient.chunkCache as unknown as {
      peek(cx: number, cy: number): { key: string; descriptor: { chunkX: number; chunkY: number } } | undefined;
    };
    return {
      keys: diag.chunks.keys,
      player: diag.self.predictedPosition,
      camera: diag.scene?.camera ?? null,
      entries: diag.chunks.keys.map((key) => {
        const [cx, cy] = key.split(',').map(Number);
        const entry = Number.isInteger(cx) && Number.isInteger(cy) ? cache.peek(cx, cy) : undefined;
        return {
          key,
          descriptorX: entry?.descriptor.chunkX ?? null,
          descriptorY: entry?.descriptor.chunkY ?? null,
        };
      }),
    };
  });

  const debug = JSON.stringify({
    keys: snapshot.keys,
    player: snapshot.player,
    camera: snapshot.camera,
  });

  expect(snapshot.camera, `Камера недоступна при проверке чанков: ${debug}`).not.toBeNull();
  const camera = snapshot.camera!;
  expect(camera.zoom, `Некорректный zoom камеры: ${debug}`).toBeGreaterThan(0);

  // До инициализации predictor syncVisibleChunks центрируется по камере, после — по игроку;
  // LRU-кэш сохраняет дескрипторы из обеих видимых областей (marginChunks = 2).
  const viewWidth = camera.width / camera.zoom;
  const viewHeight = camera.height / camera.zoom;
  const allowedRegions: Array<[string, ChunkRequestBounds]> = [
    ['player', computeChunkRequestBounds(snapshot.player, viewWidth, viewHeight)],
    [
      'camera',
      computeChunkRequestBounds(
        { x: camera.scrollX + viewWidth / 2, y: camera.scrollY + viewHeight / 2 },
        viewWidth,
        viewHeight,
      ),
    ],
    ['initial-camera', computeChunkRequestBounds({ x: viewWidth / 2, y: viewHeight / 2 }, viewWidth, viewHeight)],
  ];

  for (const entry of snapshot.entries) {
    const match = /^(0|-?[1-9]\d*),(0|-?[1-9]\d*)$/.exec(entry.key);
    expect(match, `Некорректный формат ключа чанка "${entry.key}": ${debug}`).not.toBeNull();
    const cx = Number(match![1]);
    const cy = Number(match![2]);

    expect(
      cx >= WORLD_CHUNK_MIN && cx <= WORLD_CHUNK_MAX && cy >= WORLD_CHUNK_MIN && cy <= WORLD_CHUNK_MAX,
      `Чанк ${entry.key} вне игровых границ мира [${WORLD_CHUNK_MIN}..${WORLD_CHUNK_MAX}]: ${debug}`,
    ).toBe(true);

    const matchedRegion = allowedRegions.find(([, bounds]) => isInChunkBounds(cx, cy, bounds))?.[0];
    expect(
      matchedRegion,
      `Чанк ${entry.key} вне видимой области запроса (margin=${CHUNK_REQUEST_MARGIN}): ${debug}`,
    ).toBeDefined();

    expect(
      { x: entry.descriptorX, y: entry.descriptorY },
      `Координаты дескриптора чанка ${entry.key} не совпадают с ключом: ${debug}`,
    ).toEqual({ x: cx, y: cy });
  }
}

async function assertAtmosphereCoversViewport(page: Page, stage: string): Promise<void> {
  await expect.poll(
    async () => collectAtmosphereCoverageProblems(await readAtmosphereSnapshot(page)),
    { timeout: 10_000, message: `Покрытие атмосферой экрана (${stage})` },
  ).toEqual([]);
}

async function centerOf(page: Page, testId: string): Promise<Point> {
  const box = await page.getByTestId(testId).boundingBox();
  if (!box) throw new Error(`Element ${testId} has no bounding box`);
  return { x: box.x + box.width / 2, y: box.y + box.height / 2 };
}

async function holdJoystickUntil(
  page: Page,
  stickTestId: 'touch-move-stick' | 'touch-aim-stick',
  offset: Point,
  predicate: (diag: Diagnostics) => boolean,
  timeoutMs = 12_000,
): Promise<void> {
  const center = await centerOf(page, stickTestId);
  const cdp = await page.context().newCDPSession(page);
  try {
    await cdp.send('Input.dispatchTouchEvent', {
      type: 'touchStart',
      touchPoints: [{ x: center.x, y: center.y, id: 1 }],
    });
    for (let i = 1; i <= 4; i += 1) {
      await cdp.send('Input.dispatchTouchEvent', {
        type: 'touchMove',
        touchPoints: [{ x: center.x + (offset.x * i) / 4, y: center.y + (offset.y * i) / 4, id: 1 }],
      });
    }

    const start = Date.now();
    while (Date.now() - start < timeoutMs) {
      const diag = await getDiag(page);
      if (predicate(diag)) return;
      await page.waitForTimeout(90);
    }
    const diag = await getDiag(page);
    throw new Error(`Joystick ${stickTestId} predicate timed out. Pos: ${JSON.stringify(diag.self.predictedPosition)}`);
  } finally {
    await cdp.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] });
    await cdp.detach();
  }
}

interface InteriorNavTargets {
  keeper: Point;
  exit: Point;
}

// Позиции бармена и выхода читаем из живого состояния интерьера, чтобы не зависеть от варианта таверны.
async function readInteriorNavTargets(page: Page): Promise<InteriorNavTargets> {
  const snapshot = await page.evaluate(() => {
    const { worldStore } = (window as unknown as {
      __hogsmeade: {
        worldStore: {
          currentInterior: {
            widthTiles: number;
            heightTiles: number;
            npcs: Array<{ role: string; position?: { x: number; y: number } }>;
            exits: Array<{ position?: { x: number; y: number } }>;
          } | null;
        };
      };
    }).__hogsmeade;
    const interior = worldStore.currentInterior;
    if (!interior) return null;
    const keeper = interior.npcs.find((npc) => npc.role === 'barkeeper' || npc.role === 'shopkeeper')?.position;
    const exit = interior.exits[0]?.position;
    return {
      keeper: keeper ? { x: keeper.x, y: keeper.y } : null,
      // Запасной вариант: выход всегда в центре нижней стены (тайл 32px, толщина стены 8px).
      exit: exit
        ? { x: exit.x, y: exit.y }
        : { x: Math.floor(interior.widthTiles / 2) * 32 + 16, y: interior.heightTiles * 32 - 4 },
    };
  });
  return {
    keeper: snapshot?.keeper ?? { x: 144, y: 48 },
    exit: snapshot?.exit ?? { x: 272, y: 348 },
  };
}

async function assertMobileLayout(page: Page): Promise<void> {
  const report = await page.evaluate(() => {
    const innerW = window.innerWidth;
    const navButtons = Array.from(document.querySelectorAll<HTMLElement>('.hud-nav .btn, .wallet-pill')).map((el) => {
      const r = el.getBoundingClientRect();
      return {
        label: el.dataset.testid ?? el.getAttribute('aria-label') ?? el.textContent?.trim() ?? '',
        left: r.left,
        right: r.right,
        width: r.width,
        height: r.height,
      };
    });
    const touchTargets = Array.from(
      document.querySelectorAll<HTMLElement>('.touch-btn, .joystick, [data-testid^="touch-"]'),
    ).map((el) => {
      const r = el.getBoundingClientRect();
      return {
        testId: el.dataset.testid ?? '',
        label: el.getAttribute('aria-label') ?? el.dataset.testid ?? '',
        left: r.left,
        top: r.top,
        right: r.right,
        bottom: r.bottom,
        width: r.width,
        height: r.height,
      };
    });
    return { innerW, innerH: window.innerHeight, navButtons, touchTargets };
  });

  for (const btn of report.navButtons) {
    expect(btn.left, `Nav ${btn.label} clipped on left`).toBeGreaterThanOrEqual(-0.5);
    expect(btn.right, `Nav ${btn.label} clipped on right (${btn.right} > ${report.innerW})`).toBeLessThanOrEqual(report.innerW + 0.5);
  }
  for (const target of report.touchTargets) {
    expect(target.width, `Touch target ${target.label} width < 44px`).toBeGreaterThanOrEqual(44);
    expect(target.height, `Touch target ${target.label} height < 44px`).toBeGreaterThanOrEqual(44);
    expect(target.left, `Touch target ${target.label} off left edge`).toBeGreaterThanOrEqual(-0.5);
    expect(target.top, `Touch target ${target.label} off top edge`).toBeGreaterThanOrEqual(-0.5);
    expect(target.right, `Touch target ${target.label} off right edge`).toBeLessThanOrEqual(report.innerW + 0.5);
    expect(target.bottom, `Touch target ${target.label} off bottom edge`).toBeLessThanOrEqual(report.innerH + 0.5);
  }

  const sticks = report.touchTargets.filter(
    (t) => t.testId === 'touch-move-stick' || t.testId === 'touch-aim-stick' || t.label.includes('Джойстик'),
  );
  const buttons = report.touchTargets.filter((t) => !sticks.includes(t));
  for (const stick of sticks) {
    for (const btn of buttons) {
      const overlapX = Math.min(stick.right, btn.right) - Math.max(stick.left, btn.left);
      const overlapY = Math.min(stick.bottom, btn.bottom) - Math.max(stick.top, btn.top);
      expect(overlapX > 1 && overlapY > 1, `Overlap between ${stick.label} and ${btn.label}`).toBe(false);
    }
  }
}

async function assertModalWithinViewport(page: Page): Promise<void> {
  const modal = page.locator('.modal-backdrop .modal');
  await expect(modal).toBeVisible();
  const rect = await modal.evaluate((el) => {
    const r = el.getBoundingClientRect();
    return {
      top: r.top,
      bottom: r.bottom,
      left: r.left,
      right: r.right,
      innerW: window.innerWidth,
      innerH: window.innerHeight,
    };
  });

  expect(rect.top, `Modal clipped on top (${rect.top})`).toBeGreaterThanOrEqual(-0.5);
  expect(rect.bottom, `Modal clipped on bottom (${rect.bottom} > ${rect.innerH})`).toBeLessThanOrEqual(rect.innerH + 0.5);
  expect(rect.left, `Modal clipped on left (${rect.left})`).toBeGreaterThanOrEqual(-0.5);
  expect(rect.right, `Modal clipped on right (${rect.right} > ${rect.innerW})`).toBeLessThanOrEqual(rect.innerW + 0.5);
}

test.describe('Мобильная эмуляция: гейт поворота, альбомный режим, джойстик, кнопки, магазин', () => {
  test('06: гейт портретной ориентации, сенсорное управление в альбомном режиме, вход в таверну и покупка в магазине', async ({ browser, consoleGuard }) => {
    const a = await openPlayer(browser, consoleGuard, {
      name: 'МобильныйИгрок',
      viewport: { width: 844, height: 390 },
      contextOptions: {
        ...devices['iPhone 13'],
        viewport: { width: 844, height: 390 },
        locale: 'ru-RU',
      },
    });
    try {
      await assertInitialChunksValid(a.page);
      await assertAtmosphereCoversViewport(a.page, 'при первичной загрузке в альбомном режиме');

      const gate = a.page.getByTestId('orientation-gate');
      await a.page.evaluate(async () => {
        if (document.fullscreenElement) await document.exitFullscreen();
      });
      await a.page.setViewportSize({ width: 390, height: 844 });
      await a.page.waitForFunction(() => window.innerWidth === 390 && window.innerHeight === 844);
      await expect(gate).toBeVisible();
      await expect(gate).toContainText('Поверните устройство');
      await expect(gate).toContainText('Игра создана для альбомной ориентации');
      await a.page.waitForTimeout(300);
      await saveScreenshot(a.page, '15-mobile-portrait-rotate-gate');

      await a.page.setViewportSize({ width: 844, height: 390 });
      await a.page.waitForFunction(() => window.innerWidth === 844 && window.innerHeight === 390);
      await expect(gate).toBeHidden();
      await expect(a.page.getByTestId('touch-move-stick')).toBeVisible();
      await a.page.waitForTimeout(400);
      await assertMobileLayout(a.page);
      await assertAtmosphereCoversViewport(a.page, 'после поворота из портретного в альбомный режим');
      await saveScreenshot(a.page, '15-mobile-landscape-village');

      await a.page.getByTestId('hud-devmock').tap();
      await a.page.getByTestId('dev-grant-galleons').fill('50');
      await a.page.getByTestId('dev-grant-tickets').fill('0');
      await a.page.getByTestId('dev-grant-submit').tap();
      await expect.poll(async () => (await getDiag(a.page)).wallet?.galleons).toBe('50');
      await a.page.keyboard.press('Escape');
      await expect(a.page.getByTestId('dev-grant-submit')).toBeHidden();

      const startX = (await getDiag(a.page)).self.predictedPosition.x;
      await holdJoystickUntil(a.page, 'touch-move-stick', { x: -46, y: 0 }, (d) => d.self.predictedPosition.x <= 372);
      await expect.poll(async () => (await getDiag(a.page)).scene?.input?.joystick).toEqual({ x: 0, y: 0 });
      expect((await getDiag(a.page)).self.predictedPosition.x).toBeLessThan(startX - 200);

      await holdJoystickUntil(a.page, 'touch-move-stick', { x: 0, y: -46 }, (d) => d.self.predictedPosition.y <= 820);
      await expect.poll(async () => (await getDiag(a.page)).interactionTarget?.id).toBe('door_3_3');
      await expect(a.page.getByTestId('touch-interact')).toHaveText('🚪');

      await a.page.getByTestId('touch-throw').tap();
      await expect.poll(async () => (await getDiag(a.page)).self.snowballsThrown).toBe('1');

      await a.page.getByTestId('touch-interact').tap();
      await expect.poll(async () => (await getDiag(a.page)).self.interiorId).toContain('int_');
      await a.page.waitForTimeout(300);
      await assertMobileLayout(a.page);
      await saveScreenshot(a.page, '16-mobile-landscape-interior');

      const navToKeeper = await readInteriorNavTargets(a.page);
      const keeper = navToKeeper.keeper;
      const keeperApproachY = keeper.y + 32;
      const nearKeeper = (d: Diagnostics): boolean => {
        const pos = d.self.predictedPosition;
        return d.interactionTarget?.type === 'npc'
          || Math.hypot(pos.x - keeper.x, pos.y - keeper.y) <= 40;
      };

      // Выравниваемся по X на свободной горизонтали ниже мебели, затем поднимаемся к бармену
      // через проём между стойками (медленный джойстик, чтобы не проскочить узкий проём).
      const beforeKeeperX = (await getDiag(a.page)).self.predictedPosition.x;
      if (beforeKeeperX > keeper.x + 6) {
        await holdJoystickUntil(
          a.page,
          'touch-move-stick',
          { x: -23, y: 0 },
          (d) => d.self.predictedPosition.x <= keeper.x + 6 || nearKeeper(d),
        );
      } else if (beforeKeeperX < keeper.x - 6) {
        await holdJoystickUntil(
          a.page,
          'touch-move-stick',
          { x: 23, y: 0 },
          (d) => d.self.predictedPosition.x >= keeper.x - 6 || nearKeeper(d),
        );
      }
      await holdJoystickUntil(
        a.page,
        'touch-move-stick',
        { x: 0, y: -46 },
        (d) => d.self.predictedPosition.y <= keeperApproachY || nearKeeper(d),
      );
      await expect.poll(async () => (await getDiag(a.page)).scene?.input?.joystick).toEqual({ x: 0, y: 0 });
      await expect.poll(async () => (await getDiag(a.page)).interactionTarget?.type).toBe('npc');

      await a.page.getByTestId('touch-interact').tap();
      const openShopBtn = a.page.getByTestId('dialogue-open-shop');
      await expect(openShopBtn).toBeVisible();
      await openShopBtn.tap();

      const buyBtn = a.page.getByTestId('shop-buy-butterbeer');
      await expect(buyBtn).toBeVisible();
      await assertModalWithinViewport(a.page);
      await assertMobileLayout(a.page);
      await buyBtn.scrollIntoViewIfNeeded();
      await buyBtn.tap();
      await expect.poll(async () => (await getDiag(a.page)).wallet?.galleons).toBe('45');
      await expect(a.page.getByTestId('toast').last()).toContainText(/Куплено: .+ ×1/);
      await saveScreenshot(a.page, '17-mobile-landscape-shop');
      await a.page.getByRole('button', { name: '✕' }).tap();
      await expect(a.page.locator('.modal-backdrop')).toBeHidden();

      const navToExit = await readInteriorNavTargets(a.page);
      const exit = navToExit.exit;
      const exitApproachY = exit.y - 32;
      const nearExit = (d: Diagnostics): boolean => {
        const pos = d.self.predictedPosition;
        return d.interactionTarget?.type === 'exit'
          || Math.hypot(pos.x - exit.x, pos.y - exit.y) <= 40;
      };

      // Возвращаемся от бармена вниз тем же проёмом, затем выравниваемся по X к выходу.
      await holdJoystickUntil(
        a.page,
        'touch-move-stick',
        { x: 0, y: 46 },
        (d) => d.self.predictedPosition.y >= exitApproachY || nearExit(d),
      );
      const beforeExitX = (await getDiag(a.page)).self.predictedPosition.x;
      if (beforeExitX < exit.x - 8) {
        await holdJoystickUntil(
          a.page,
          'touch-move-stick',
          { x: 46, y: 0 },
          (d) => d.self.predictedPosition.x >= exit.x - 8 || nearExit(d),
        );
      } else if (beforeExitX > exit.x + 8) {
        await holdJoystickUntil(
          a.page,
          'touch-move-stick',
          { x: -46, y: 0 },
          (d) => d.self.predictedPosition.x <= exit.x + 8 || nearExit(d),
        );
      }
      await expect.poll(async () => (await getDiag(a.page)).scene?.input?.joystick).toEqual({ x: 0, y: 0 });
      await expect.poll(async () => (await getDiag(a.page)).interactionTarget?.type).toBe('exit');
      await a.page.getByTestId('touch-interact').tap();
      await expect.poll(async () => (await getDiag(a.page)).self.interiorId).toBe('');
      await a.page.waitForTimeout(300);
      await assertAtmosphereCoversViewport(a.page, 'после выхода из таверны в деревню');
      await saveScreenshot(a.page, '18-mobile-landscape-village-return');
    } finally {
      await a.context.close();
    }
  });
});
