import { test, expect, openPlayer, getDiag, walkTo, saveScreenshot } from './helpers';

test('карта открывается отдельной иконкой, показывает туман войны и сохраняет исследование', async ({ browser, consoleGuard }) => {
  const player = await openPlayer(browser, consoleGuard, { name: 'Картограф' });
  try {
    const initial = await getDiag(player.page);
    expect(initial.instance?.districtId).toBe('d_0_0');
    expect(Math.floor(initial.self.serverPosition.x / 2048)).toBe(0);
    expect(Math.floor(initial.self.serverPosition.y / 2048)).toBe(0);

    await player.page.getByTestId('hud-map').click();
    await expect(player.page.getByTestId('world-map')).toBeVisible();
    await expect(player.page.getByTestId('world-map-progress')).toHaveText('Исследовано областей: 1 из 45');
    await expect(player.page.getByTestId('world-map')).toHaveAttribute('aria-label', 'Карта мира. Исследовано 1 из 45 областей.');

    const village = player.page.getByTestId('map-region-village');
    await expect(village).toHaveAttribute('data-explored-count', '1');
    await expect(village).toHaveAttribute('data-total', '9');
    await expect(village).toHaveText('Зимний Хогсмид: 1/9');
    await expect(village).toHaveClass(/is-partial/);

    const unexploredRegions = [
      { id: 'forest', name: 'Чарованный лес', total: 17 },
      { id: 'castle', name: 'Развалины замка', total: 19 },
    ] as const;
    for (const region of unexploredRegions) {
      const card = player.page.getByTestId(`map-region-${region.id}`);
      await expect(card).toHaveAttribute('data-explored-count', '0');
      await expect(card).toHaveAttribute('data-total', String(region.total));
      await expect(card).toHaveText(`${region.name}: 0/${region.total}`);
      await expect(card).toHaveClass(/is-fog/);
    }

    await saveScreenshot(player.page, 'map-village-fog');
    await player.page.keyboard.press('Escape');
    await expect(player.page.getByTestId('world-map')).toBeHidden();

    await walkTo(player.page, { x: 848, y: 1000 }, 'yx');
    await walkTo(player.page, { x: 2100, y: 1000 }, 'xy');
    await expect.poll(async () => {
      const { x, y } = (await getDiag(player.page)).self.serverPosition;
      return { chunkX: Math.floor(x / 2048), chunkY: Math.floor(y / 2048) };
    }).toEqual({ chunkX: 1, chunkY: 0 });

    await player.page.getByTestId('hud-map').click();
    await expect(player.page.getByTestId('world-map-progress')).toHaveText('Исследовано областей: 2 из 45');
    await expect(village).toHaveAttribute('data-explored-count', '2');
    await expect(village).toHaveAttribute('data-total', '9');
    await expect(village).toHaveText('Зимний Хогсмид: 2/9');
    await expect(village).toHaveClass(/is-partial/);
    await expect(player.page.getByTestId('map-region-forest')).toHaveAttribute('data-explored-count', '0');
    await expect(player.page.getByTestId('map-region-forest')).toHaveAttribute('data-total', '17');
    await expect(player.page.getByTestId('map-region-forest')).toHaveText('Чарованный лес: 0/17');
    await expect(player.page.getByTestId('map-region-forest')).toHaveClass(/is-fog/);
    await saveScreenshot(player.page, 'map-forest-explored');

    await expect.poll(async () => player.page.evaluate(() => {
      const cache = window.__hogsmeade!.realtimeClient.chunkCache as unknown as {
        peek(x: number, y: number): { descriptor: { biome: string } } | undefined;
      };
      return cache.peek(1, 0)?.descriptor.biome ?? null;
    })).toBe('village');

    const villageChunk = await player.page.evaluate(() => {
      const cache = window.__hogsmeade!.realtimeClient.chunkCache as unknown as {
        peek(x: number, y: number): { descriptor: { biome: string; buildings: unknown[] } } | undefined;
      };
      const chunk = cache.peek(1, 0)?.descriptor;
      return chunk ? { biome: chunk.biome, buildings: chunk.buildings.length } : null;
    });
    expect(villageChunk?.biome).toBe('village');
    expect(villageChunk?.buildings).toBeGreaterThan(0);
    await player.page.keyboard.press('Escape');
    await expect(player.page.getByTestId('world-map')).toBeHidden();

    await player.page.reload();
    await expect.poll(async () => {
      const diag = await getDiag(player.page);
      return diag.status === 'connected' && diag.self.pendingInputs >= 0 && diag.chunks.cached > 0;
    }).toBe(true);
    await player.page.getByTestId('hud-map').click();
    await expect(player.page.getByTestId('world-map-progress')).toHaveText('Исследовано областей: 2 из 45');
    await expect(player.page.getByTestId('map-region-village')).toHaveAttribute('data-explored-count', '2');
    await expect(player.page.getByTestId('map-region-village')).toHaveAttribute('data-total', '9');
    await expect(player.page.getByTestId('map-region-village')).toHaveText('Зимний Хогсмид: 2/9');
    await expect(player.page.getByTestId('map-region-forest')).toHaveAttribute('data-explored-count', '0');
    await expect(player.page.getByTestId('map-region-forest')).toHaveText('Чарованный лес: 0/17');
    await expect(player.page.getByTestId('map-region-forest')).toHaveClass(/is-fog/);
  } finally {
    await player.context.close();
  }
});
