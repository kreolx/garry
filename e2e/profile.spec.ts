import { test, expect, getDiag } from './helpers';

test('первый вход создаёт модель и факультет, повторный вход пропускает настройку', async ({ browser, consoleGuard }) => {
  const context = await browser.newContext({ viewport: { width: 1280, height: 800 } });
  const page = await context.newPage();
  const uniqueName = `Новый-${Date.now()}`;
  consoleGuard.watch(page, 'Первый вход');
  try {
    await page.goto('/');
    await page.getByTestId('auth-name').fill(uniqueName);
    await page.getByTestId('auth-login').click();
    await expect(page.getByTestId('profile-setup')).toBeVisible();
    await expect(page.locator('[data-testid^="profile-faculty-"]')).toHaveCount(4);
    await page.getByTestId('profile-name').fill(uniqueName);
    await page.getByTestId('profile-gender-male').click();
    await page.getByTestId('profile-faculty-slytherin').click();
    await expect(page.getByTestId('profile-house-spells')).toContainText('Сектумсемпра');
    await expect(page.getByTestId('profile-house-spells')).toContainText('Змеиный заслон');
    await expect(page.getByTestId('profile-house-spells')).toContainText('Вульнера Санентур');
    await page.getByTestId('profile-submit').click();

    await page.waitForFunction(() => {
      const h = window.__hogsmeade;
      return h?.getDiagnostics().status === 'connected' && h.getDiagnostics().chunks.cached > 0;
    }, undefined, { timeout: 30_000 });
    const diag = await getDiag(page);
    expect(diag.displayName).toBe(uniqueName);
    expect(diag.magic?.learnedSpells).toEqual(expect.arrayContaining([
      'sectumsempra',
      'serpens_ward',
      'vulnera_sanentur',
    ]));
    const scene = diag.scene as {
      heroPlayers: Array<{ playerId: string; baseTexture: string; robeTexture: string; hatTexture: string }>;
    };
    const hero = scene.heroPlayers.find((candidate) => candidate.playerId === diag.playerId)!;
    expect(hero.baseTexture).toContain('hero-male-base');
    expect(hero.robeTexture).toContain('hero-male-robe-emerald');
    expect(hero.hatTexture).toContain('hero-male-hat-forest');

    const conflict = await page.request.put('/api/account/profile/', {
      data: { displayName: 'Слизеринец', gender: 'male', faculty: 'gryffindor' },
    });
    expect(conflict.status()).toBe(409);

    await page.reload();
    await page.waitForFunction(() => {
      const h = window.__hogsmeade;
      return h?.getDiagnostics().status === 'connected' && h.getDiagnostics().chunks.cached > 0;
    }, undefined, { timeout: 30_000 });
    await expect(page.getByTestId('profile-setup')).toHaveCount(0);
  } finally {
    await context.close();
  }
});
