import { test, expect, openPlayer, getDiag, grantViaUi, openShopViaBarkeeper } from './helpers';
import type { Page } from '@playwright/test';

interface HeroView {
  playerId: string;
  baseTexture: string;
  robeTexture: string;
  hatTexture: string;
  wandTexture: string;
  shadowVisible: boolean;
  animation: string;
}

async function heroView(page: Page): Promise<HeroView> {
  const diag = await getDiag(page);
  const scene = diag.scene as { heroPlayers: HeroView[] };
  const view = scene.heroPlayers.find((candidate) => candidate.playerId === diag.playerId);
  if (!view) throw new Error('Local hero view is missing');
  return view;
}

test('женская модель отображается независимыми слоями', async ({ browser, consoleGuard }) => {
  const player = await openPlayer(browser, consoleGuard, { name: 'Героиня' });
  try {
    await expect.poll(async () => (await heroView(player.page)).baseTexture).toContain('hero-female-base');
    const initial = await heroView(player.page);
    expect(initial.robeTexture).toContain('hero-female-robe-festive_burgundy');
    expect(initial.hatTexture).toContain('hero-female-hat-burgundy');
    expect(initial.wandTexture).toContain('hero-female-wand-rowan');
    expect(initial.shadowVisible).toBe(true);
  } finally {
    await player.context.close();
  }
});

test('пустой фоновый ввод не включает ходьбу на месте', async ({ browser, consoleGuard }) => {
  const player = await openPlayer(browser, consoleGuard, { name: 'Наблюдатель' });
  try {
    await player.page.keyboard.down('w');
    await player.page.waitForTimeout(150);
    await player.page.keyboard.up('w');
    await expect.poll(async () => (await heroView(player.page)).animation).toContain('-up-idle');

    const animations = new Set<string>();
    const deadline = Date.now() + 1800;
    while (Date.now() < deadline) {
      animations.add((await heroView(player.page)).animation);
      await player.page.waitForTimeout(20);
    }
    expect([...animations].filter((key) => key.endsWith('-walk'))).toEqual([]);
  } finally {
    await player.context.close();
  }
});

test('мужская модель отображается независимыми слоями', async ({ browser, consoleGuard }) => {
  const player = await openPlayer(browser, consoleGuard, { name: 'Герой', gender: 'male' });
  try {
    await expect.poll(async () => (await heroView(player.page)).baseTexture).toContain('hero-male-base');
    const initial = await heroView(player.page);
    expect(initial.robeTexture).toContain('hero-male-robe-festive_burgundy');
    expect(initial.hatTexture).toContain('hero-male-hat-burgundy');
    expect(initial.wandTexture).toContain('hero-male-wand-rowan');
    expect(initial.shadowVisible).toBe(true);
  } finally {
    await player.context.close();
  }
});

test('мантия, колпак и активная палочка меняют слои женской модели', async ({ browser, consoleGuard }) => {
  const player = await openPlayer(browser, consoleGuard, { name: 'Стилист' });
  try {
    await grantViaUi(player.page, 2000, 0);
    await player.page.getByTestId('hud-wardrobe').click();
    await player.page.getByTestId('wardrobe-buy-robe_plum').click();
    await player.page.getByTestId('wardrobe-equip-robe_plum').click();
    await player.page.getByTestId('wardrobe-buy-hat_snow').click();
    await player.page.getByTestId('wardrobe-equip-hat_snow').click();
    await player.page.getByTestId('wardrobe-close').click();
    await expect.poll(async () => (await heroView(player.page)).robeTexture).toContain('hero-female-robe-plum');
    await expect.poll(async () => (await heroView(player.page)).hatTexture).toContain('hero-female-hat-snow');

    await openShopViaBarkeeper(player.page);
    await player.page.getByTestId('shop-buy-wand_elder').click();
    await expect.poll(async () => (await getDiag(player.page)).magic?.activeWandId).toBe('wand_elder');
    await player.page.keyboard.press('Escape');
    await expect.poll(async () => (await heroView(player.page)).wandTexture).toContain('hero-female-wand-elder');
  } finally {
    await player.context.close();
  }
});
