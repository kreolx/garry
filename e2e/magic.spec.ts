import { test, expect, openPlayer, getDiag, saveScreenshot } from './helpers';

test('книга заклинаний: стартовый снеговик по ЛКМ и возврат к снежку', async ({ browser, consoleGuard }) => {
  const player = await openPlayer(browser, consoleGuard, { name: 'КнигаЗаклинаний' });
  try {
    await expect.poll(async () => (await getDiag(player.page)).magic?.spellCount).toBe(76);
    const initial = await getDiag(player.page);
    expect(initial.magic?.activeWandId).toBe('wand_rowan');
    expect(initial.magic?.learnedSpells).toEqual(['light', 'snowman', 'meditation', 'stupefy', 'episkey', 'protego_maxima']);

    await player.page.getByTestId('hud-spells').click();
    await expect(player.page.locator('.spell-card')).toHaveCount(52);
    await player.page.getByTestId('spell-filter-damage').click();
    await expect(player.page.locator('.spell-card')).toHaveCount(12);
    await player.page.getByTestId('spell-filter-healing').click();
    await expect(player.page.locator('.spell-card')).toHaveCount(8);
    await player.page.getByTestId('spell-filter-protection').click();
    await expect(player.page.locator('.spell-card')).toHaveCount(4);
    await player.page.getByTestId('spell-filter-joke').click();
    await expect(player.page.locator('.spell-card')).toHaveCount(52);
    await player.page.getByTestId('spell-snowman').click();
    await expect.poll(async () => (await getDiag(player.page)).magic?.selectedSpellId).toBe('snowman');
    await player.page.keyboard.press('Escape');

    const beforeCast = await getDiag(player.page);
    const position = beforeCast.self.renderPosition;
    const camera = beforeCast.scene!.camera;
    const target = { x: position.x + 96, y: position.y };
    const click = {
      x: (target.x - camera.scrollX - camera.width / 2) * camera.zoom + camera.width / 2,
      y: (target.y - camera.scrollY - camera.height / 2) * camera.zoom + camera.height / 2,
    };
    await player.page.mouse.click(click.x, click.y);

    await expect.poll(async () => (await getDiag(player.page)).spellEffects.some((effect) => effect.spellId === 'snowman')).toBe(true);
    expect((await getDiag(player.page)).self.snowballsThrown).toBe('0');
    await saveScreenshot(player.page, 'magic-snowman-spellbook');

    await player.page.getByTestId('hud-spells').click();
    await player.page.getByRole('button', { name: 'Без заклинания · снежок' }).click();
    await player.page.keyboard.press('Escape');
    await player.page.mouse.click(click.x, click.y);
    await expect.poll(async () => (await getDiag(player.page)).self.snowballsThrown).toBe('1');
    expect((await getDiag(player.page)).magic?.selectedSpellId).toBe('');
  } finally {
    await player.context.close();
  }
});
