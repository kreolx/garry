import { test, expect, openPlayer, getDiag, walkTo, saveScreenshot } from './helpers';

test('карта открывается отдельной иконкой, показывает туман войны и сохраняет исследование', async ({ browser, consoleGuard }) => {
  const player = await openPlayer(browser, consoleGuard, { name: 'Картограф' });
  try {
    const initial = await getDiag(player.page);
    expect(initial.instance?.districtId).toBe('d_0_0');
    expect(Math.floor(initial.self.serverPosition.x / 4096)).toBe(0);
    expect(Math.floor(initial.self.serverPosition.y / 4096)).toBe(0);

    await player.page.getByTestId('hud-map').click();
    await expect(player.page.getByTestId('world-map')).toBeVisible();
    await expect(player.page.getByTestId('world-map-progress')).toHaveText('Исследовано областей: 1 из 81');
    await expect(player.page.getByTestId('world-map')).toHaveAttribute('aria-label', 'Карта мира. Исследовано 1 из 81 областей.');

    const village = player.page.getByTestId('map-region-village');
    await expect(village).toHaveAttribute('data-explored-count', '1');
    await expect(village).toHaveAttribute('data-total', '9');
    await expect(village).toHaveText('Зимний Хогсмид: 1/9');
    await expect(village).toHaveClass(/is-partial/);

    const unexploredRegions = [
      { id: 'forest', name: 'Чарованный лес', total: 53 },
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

    // Walk onto the horizontal road lane north of the plaza tree, then east into village chunk (1,0).
    await walkTo(player.page, { x: 4500, y: 2032 }, 'yx');
    await expect.poll(async () => {
      const { x, y } = (await getDiag(player.page)).self.serverPosition;
      return { chunkX: Math.floor(x / 4096), chunkY: Math.floor(y / 4096) };
    }).toEqual({ chunkX: 1, chunkY: 0 });

    await player.page.getByTestId('hud-map').click();
    await expect(player.page.getByTestId('world-map-progress')).toHaveText('Исследовано областей: 2 из 81');
    await expect(player.page.getByTestId('world-map')).toHaveAttribute('aria-label', 'Карта мира. Исследовано 2 из 81 областей.');
    await expect(village).toHaveAttribute('data-explored-count', '2');
    await expect(village).toHaveAttribute('data-total', '9');
    await expect(village).toHaveText('Зимний Хогсмид: 2/9');
    await expect(village).toHaveClass(/is-partial/);
    await expect(player.page.getByTestId('map-region-forest')).toHaveAttribute('data-explored-count', '0');
    await expect(player.page.getByTestId('map-region-forest')).toHaveAttribute('data-total', '53');
    await expect(player.page.getByTestId('map-region-forest')).toHaveText('Чарованный лес: 0/53');
    await expect(player.page.getByTestId('map-region-forest')).toHaveClass(/is-fog/);
    await saveScreenshot(player.page, 'map-second-village-explored');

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
    await expect(player.page.getByTestId('world-map-progress')).toHaveText('Исследовано областей: 2 из 81');
    await expect(player.page.getByTestId('map-region-village')).toHaveAttribute('data-explored-count', '2');
    await expect(player.page.getByTestId('map-region-village')).toHaveAttribute('data-total', '9');
    await expect(player.page.getByTestId('map-region-village')).toHaveText('Зимний Хогсмид: 2/9');
    await expect(player.page.getByTestId('map-region-forest')).toHaveAttribute('data-explored-count', '0');
    await expect(player.page.getByTestId('map-region-forest')).toHaveAttribute('data-total', '53');
    await expect(player.page.getByTestId('map-region-forest')).toHaveText('Чарованный лес: 0/53');
    await expect(player.page.getByTestId('map-region-forest')).toHaveClass(/is-fog/);
  } finally {
    await player.context.close();
  }
});
