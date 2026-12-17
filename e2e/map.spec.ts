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
    await expect(player.page.getByTestId('world-map-progress')).toHaveText('Исследовано областей: 1 из 4');
    await expect(player.page.getByTestId('map-chunk-0')).toHaveAttribute('data-explored', 'true');
    for (const chunkX of [1, 2, 3]) {
      await expect(player.page.getByTestId(`map-chunk-${chunkX}`)).toHaveAttribute('data-explored', 'false');
      await expect(player.page.getByTestId(`map-chunk-${chunkX}`)).toHaveText('Неизвестная область');
    }
    await saveScreenshot(player.page, 'map-village-fog');
    await player.page.keyboard.press('Escape');
    await expect(player.page.getByTestId('world-map')).toBeHidden();

    await walkTo(player.page, { x: 848, y: 1000 }, 'yx');
    await walkTo(player.page, { x: 2100, y: 1000 }, 'xy');
    await expect.poll(async () => Math.floor((await getDiag(player.page)).self.serverPosition.x / 2048)).toBe(1);

    await player.page.getByTestId('hud-map').click();
    await expect(player.page.getByTestId('world-map-progress')).toHaveText('Исследовано областей: 2 из 4');
    await expect(player.page.getByTestId('map-chunk-1')).toHaveAttribute('data-explored', 'true');
    await expect(player.page.getByTestId('map-chunk-1')).toHaveText('Чарованный лес');
    await expect(player.page.getByTestId('map-chunk-2')).toHaveAttribute('data-explored', 'false');
    await saveScreenshot(player.page, 'map-forest-explored');

    const forest = await player.page.evaluate(() => {
      const cache = window.__hogsmeade!.realtimeClient.chunkCache as unknown as {
        peek(x: number, y: number): { descriptor: { biome: string; buildings: unknown[]; decor: Array<{ templateId: string }> } } | undefined;
      };
      const chunk = cache.peek(1, 0)?.descriptor;
      return chunk ? { biome: chunk.biome, buildings: chunk.buildings.length, firs: chunk.decor.filter((d) => d.templateId === 'fir').length } : null;
    });
    expect(forest?.biome).toBe('forest');
    expect(forest?.buildings).toBe(0);
    expect(forest?.firs).toBeGreaterThanOrEqual(30);
    await player.page.keyboard.press('Escape');

    await player.page.reload();
    await expect.poll(async () => {
      const diag = await getDiag(player.page);
      return diag.status === 'connected' && diag.self.pendingInputs >= 0 && diag.chunks.cached > 0;
    }).toBe(true);
    await player.page.getByTestId('hud-map').click();
    await expect(player.page.getByTestId('world-map-progress')).toHaveText('Исследовано областей: 2 из 4');
    await expect(player.page.getByTestId('map-chunk-1')).toHaveAttribute('data-explored', 'true');
  } finally {
    await player.context.close();
  }
});
