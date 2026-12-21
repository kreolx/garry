import { test, expect, openPlayer, getDiag, grantViaUi, openShopViaBarkeeper } from './helpers';
import type { Page } from '@playwright/test';

interface BroomHeroView {
  playerId: string;
  broomTexture: string;
  broomVisible: boolean;
  shadowAlpha: number;
  animation: string;
}

async function heroView(page: Page, playerId: string): Promise<BroomHeroView> {
  const diag = await getDiag(page);
  const scene = diag.scene as { heroPlayers: BroomHeroView[] };
  const view = scene.heroPlayers.find((candidate) => candidate.playerId === playerId);
  if (!view) throw new Error('Hero view is missing');
  return view;
}

test('метла только из магазина: покупка, надевание, полёт и смена модели', async ({ browser, consoleGuard }) => {
  const player = await openPlayer(browser, consoleGuard, { name: 'Метловик' });
  try {
    const inventory = await player.page.request.get('/api/economy/inventory');
    const items = await inventory.json() as Array<{ itemId: string }>;
    expect(items.filter((item) => item.itemId.startsWith('broom_'))).toEqual([]);
    await player.page.keyboard.press('f');
    await expect.poll(async () => (await getDiag(player.page)).scene).toMatchObject({ broomActive: false });

    await grantViaUi(player.page, 1000, 0);
    await openShopViaBarkeeper(player.page);
    await expect(player.page.locator('img[src="/icons/brooms/broom_oak.png"]')).toBeVisible();
    await player.page.getByTestId('shop-buy-broom_oak').click();
    await player.page.getByTestId('shop-buy-broom_frost').click();
    await player.page.keyboard.press('Escape');
    await player.page.getByTestId('hud-inventory').click();
    await player.page.getByTestId('inventory-equip-broom_oak').click();
    await player.page.keyboard.press('Escape');

    const playerId = (await getDiag(player.page)).playerId;
    await player.page.keyboard.press('f');
    await expect.poll(async () => (await getDiag(player.page)).scene).toMatchObject({ broomActive: true });
    await expect.poll(async () => (await heroView(player.page, playerId)).broomTexture).toContain('broom-oak');
    await expect.poll(async () => (await heroView(player.page, playerId)).broomVisible).toBe(true);
    await expect.poll(async () => (await heroView(player.page, playerId)).shadowAlpha).toBeLessThan(1);
    await expect.poll(async () => (await heroView(player.page, playerId)).animation).toContain('-broom');

    await player.page.keyboard.press('f');
    await player.page.getByTestId('hud-inventory').click();
    await player.page.getByTestId('inventory-equip-broom_frost').click();
    await player.page.keyboard.press('Escape');
    await player.page.keyboard.press('f');
    await expect.poll(async () => (await heroView(player.page, playerId)).broomTexture).toContain('broom-frost');
    await expect.poll(async () => (await heroView(player.page, playerId)).broomVisible).toBe(true);
  } finally {
    await player.context.close();
  }
});
