import { devices } from '@playwright/test';
import type { CDPSession, Locator, Page } from '@playwright/test';
import { test, expect, openPlayer, getDiag, saveScreenshot } from './helpers';

async function readMapPixels(canvas: Locator): Promise<string> {
  return canvas.evaluate((element) => {
    const source = element as HTMLCanvasElement;
    if (source.width === 0 || source.height === 0) return '';
    const off = document.createElement('canvas');
    off.width = source.width;
    off.height = source.height;
    const ctx = off.getContext('2d', { willReadFrequently: true });
    if (!ctx) throw new Error('2d probe context unavailable');
    ctx.drawImage(source, 0, 0);
    return off.toDataURL('image/png');
  });
}

async function waitForAnimationFrames(page: Page, count = 2): Promise<void> {
  await page.evaluate(async (frames) => {
    for (let i = 0; i < frames; i += 1) {
      await new Promise<void>((resolve) => requestAnimationFrame(() => resolve()));
    }
  }, count);
}

async function waitForStableMapFrame(page: Page, canvas: Locator): Promise<string> {
  await expect(canvas).toBeVisible();
  let stableFrame = '';
  await expect.poll(async () => {
    await waitForAnimationFrames(page, 2);
    const first = await readMapPixels(canvas);
    await page.waitForTimeout(100);
    await waitForAnimationFrames(page, 2);
    const second = await readMapPixels(canvas);
    if (!second || first !== second) return false;
    stableFrame = second;
    return true;
  }, { timeout: 10_000 }).toBe(true);
  return stableFrame;
}

test('карта открывается отдельной иконкой и показывает общий обзор мира без текста и тумана', async ({ browser, consoleGuard }) => {
  const player = await openPlayer(browser, consoleGuard, { name: 'Картограф' });
  try {
    const initial = await getDiag(player.page);
    expect(initial.instance?.districtId).toBe('d_0_0');
    expect(Math.floor(initial.self.serverPosition.x / 4096)).toBe(0);
    expect(Math.floor(initial.self.serverPosition.y / 4096)).toBe(0);

    const overviewResponse = player.page.waitForResponse(
      (response) => response.url().includes('/api/world/map') && response.ok(),
    );
    await player.page.getByTestId('hud-map').click();
    await overviewResponse;
    const mapCanvas = player.page.getByTestId('world-map');
    const modal = player.page.getByRole('dialog', { name: 'Карта мира' });
    const closeButton = player.page.getByRole('button', { name: 'Закрыть карту' });
    await expect(mapCanvas).toBeVisible();
    await expect(closeButton).toBeVisible();

    // Текстовый прогресс, карточки регионов, легенда и сводка удалены.
    await expect(player.page.getByTestId('world-map-progress')).toHaveCount(0);
    await expect(player.page.locator('[data-testid^="map-region-"]')).toHaveCount(0);
    await expect(modal.getByText(/Исследовано/)).toHaveCount(0);
    await expect(modal.locator('.world-map-legend')).toHaveCount(0);
    await expect(modal.locator('.map-summary')).toHaveCount(0);
    await expect(modal).toHaveText('✕');

    const overview = await player.page.evaluate(async () => {
      const response = await fetch('/api/world/map', { credentials: 'same-origin' });
      if (!response.ok) throw new Error(`World map request failed: ${response.status}`);
      return response.json() as Promise<{
        version: number;
        cellTiles: number;
        tileMin: number;
        tileSize: number;
        buildings: number[][];
        trees: number[][];
        ruins: number[][];
      }>;
    });
    expect(overview).toMatchObject({
      version: 1,
      cellTiles: 8,
      tileMin: -512,
      tileSize: 1152,
    });
    expect(overview.buildings.length).toBeGreaterThan(0);
    expect(overview.trees.length).toBeGreaterThan(0);
    expect(overview.ruins.length).toBeGreaterThan(0);

    // Дороги, здания, деревья, руины и маркер игрока дают на canvas больше пяти цветов.
    await expect.poll(async () => mapCanvas.evaluate((element) => {
      const source = element as HTMLCanvasElement;
      if (source.width === 0 || source.height === 0) return 0;
      const off = document.createElement('canvas');
      off.width = source.width;
      off.height = source.height;
      const ctx = off.getContext('2d', { willReadFrequently: true });
      if (!ctx) return 0;
      ctx.drawImage(source, 0, 0);
      const { data } = ctx.getImageData(0, 0, off.width, off.height);
      const colors = new Set<number>();
      for (let i = 0; i < data.length; i += 4) {
        if (data[i + 3] === 0) continue;
        colors.add(((data[i] >> 4) << 8) | ((data[i + 1] >> 4) << 4) | (data[i + 2] >> 4));
      }
      return colors.size;
    })).toBeGreaterThan(5);

    await saveScreenshot(player.page, 'map-world-overview');

    // Панорамирование: ЛКМ не двигает камеру, ПКМ сдвигает вид, а повторные рендеры сохраняют сдвиг.
    const beforeLeftDrag = await waitForStableMapFrame(player.page, mapCanvas);
    const box = await mapCanvas.boundingBox();
    if (!box) throw new Error('World map canvas has no bounding box');
    const dragStartX = box.x + box.width * 0.5;
    const dragStartY = box.y + box.height * 0.55;

    await player.page.mouse.move(dragStartX, dragStartY);
    await player.page.mouse.down({ button: 'left' });
    await player.page.mouse.move(dragStartX + 72, dragStartY + 48, { steps: 4 });
    await player.page.mouse.up({ button: 'left' });
    await waitForAnimationFrames(player.page, 2);
    expect(await readMapPixels(mapCanvas)).toBe(beforeLeftDrag);

    await player.page.mouse.move(dragStartX, dragStartY);
    await player.page.mouse.down({ button: 'right' });
    await player.page.mouse.move(dragStartX + 96, dragStartY + 64, { steps: 4 });
    await player.page.mouse.up({ button: 'right' });
    await waitForAnimationFrames(player.page, 2);
    const afterRightDrag = await readMapPixels(mapCanvas);
    expect(afterRightDrag).not.toBe(beforeLeftDrag);

    await player.page.waitForTimeout(200);
    await waitForAnimationFrames(player.page, 2);
    expect(await readMapPixels(mapCanvas)).toBe(afterRightDrag);

    await player.page.keyboard.press('Escape');
    await expect(mapCanvas).toBeHidden();

    await player.page.getByTestId('hud-map').click();
    await expect(mapCanvas).toBeVisible();
    await expect(closeButton).toBeVisible();

    await closeButton.click();
    await expect(mapCanvas).toBeHidden();
  } finally {
    await player.context.close();
  }
});

test('на сенсорном экране в альбомной ориентации карта открывается и сдвигается однопальцевым свайпом', async ({ browser, consoleGuard }) => {
  const player = await openPlayer(browser, consoleGuard, {
    name: 'СенсорныйКартограф',
    viewport: { width: 844, height: 390 },
    contextOptions: {
      ...devices['iPhone 13'],
      viewport: { width: 844, height: 390 },
      screen: { width: 844, height: 390 },
      locale: 'ru-RU',
    },
  });
  let cdp: CDPSession | null = null;
  try {
    await expect(player.page.getByTestId('orientation-gate')).toBeHidden();
    const mapButton = player.page.getByTestId('hud-map');
    await expect(mapButton).toBeVisible();
    await expect(mapButton).toBeInViewport();

    const overviewResponse = player.page.waitForResponse(
      (response) => response.url().includes('/api/world/map') && response.ok(),
    );
    await mapButton.tap();
    await overviewResponse;

    const mapCanvas = player.page.getByTestId('world-map');
    const modal = player.page.getByRole('dialog', { name: 'Карта мира' });
    await expect(mapCanvas).toBeVisible();
    await expect(modal).toBeInViewport();

    // Первый жест на touch-устройстве может включить fullscreen — выходим для стабильного viewport.
    await player.page.waitForTimeout(150);
    await player.page.evaluate(async () => {
      if (document.fullscreenElement) await document.exitFullscreen();
    });
    await waitForAnimationFrames(player.page, 2);
    await expect(player.page.getByTestId('orientation-gate')).toBeHidden();

    const beforeSwipe = await waitForStableMapFrame(player.page, mapCanvas);
    const box = await mapCanvas.boundingBox();
    if (!box) throw new Error('World map canvas has no bounding box');
    const startX = box.x + box.width * 0.45;
    const startY = box.y + box.height * 0.55;
    const deltaX = box.width * 0.2;
    const deltaY = box.height * 0.12;

    cdp = await player.page.context().newCDPSession(player.page);
    try {
      await cdp.send('Input.dispatchTouchEvent', {
        type: 'touchStart',
        touchPoints: [{ x: startX, y: startY, id: 1 }],
      });
      for (let step = 1; step <= 5; step += 1) {
        await cdp.send('Input.dispatchTouchEvent', {
          type: 'touchMove',
          touchPoints: [{ x: startX + (deltaX * step) / 5, y: startY + (deltaY * step) / 5, id: 1 }],
        });
      }
    } finally {
      if (cdp) {
        await cdp.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] });
        await cdp.detach();
        cdp = null;
      }
    }

    await waitForAnimationFrames(player.page, 2);
    const afterSwipe = await readMapPixels(mapCanvas);
    expect(afterSwipe).not.toBe(beforeSwipe);
    await expect(mapCanvas).toBeVisible();
    await expect(modal).toHaveText('✕');
  } finally {
    if (cdp) await cdp.detach();
    await player.context.close();
  }
});
