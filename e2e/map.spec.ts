import { test, expect, openPlayer, getDiag, saveScreenshot } from './helpers';

test('карта открывается отдельной иконкой и показывает общий обзор мира без текста и тумана', async ({ browser, consoleGuard }) => {
  const player = await openPlayer(browser, consoleGuard, { name: 'Картограф' });
  try {
    const initial = await getDiag(player.page);
    expect(initial.instance?.districtId).toBe('d_0_0');
    expect(Math.floor(initial.self.serverPosition.x / 4096)).toBe(0);
    expect(Math.floor(initial.self.serverPosition.y / 4096)).toBe(0);

    await player.page.getByTestId('hud-map').click();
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
