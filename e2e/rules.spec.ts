import { expect, loginPlayer, test } from './helpers';

const offerHeading = 'Публичная оферта о заключении договора возмездного оказания услуг';

test('страница /rules доступна напрямую и по ссылке на экране входа', async ({ page, consoleGuard }) => {
  consoleGuard.watch(page, 'rules-auth');

  await page.goto('/rules');
  await expect(page).toHaveTitle('Оферта — Зимний Хогсмид');
  await expect(page.getByRole('heading', { name: offerHeading })).toBeVisible();
  await expect(page.locator('body')).not.toContainText('{{');

  await page.goto('/');
  const rulesLink = page.getByTestId('auth-rules');
  await expect(rulesLink).toBeVisible();
  await expect(rulesLink).toHaveAttribute('href', '/rules');
  await expect(rulesLink).toHaveAttribute('target', '_blank');

  const popupPromise = page.waitForEvent('popup');
  await rulesLink.click();
  const rulesPage = await popupPromise;
  await expect(rulesPage.getByRole('heading', { name: offerHeading })).toBeVisible();
  await rulesPage.close();
});

test('ссылка на правила доступна в модальном меню', async ({ browser, consoleGuard }) => {
  const context = await browser.newContext({ viewport: { width: 1280, height: 800 }, locale: 'ru-RU' });
  const page = await context.newPage();
  consoleGuard.watch(page, 'rules-menu');
  try {
    await loginPlayer(page, `Правила-меню-${Date.now()}`);
    await page.getByTestId('hud-menu').click();
    const rulesLink = page.getByTestId('menu-rules');
    await expect(rulesLink).toBeVisible();
    await expect(rulesLink).toHaveAttribute('href', '/rules');

    const popupPromise = page.waitForEvent('popup');
    await rulesLink.click();
    const rulesPage = await popupPromise;
    await expect(rulesPage.getByRole('heading', { name: offerHeading })).toBeVisible();
    await rulesPage.close();
  } finally {
    await context.close();
  }
});

test('ЮKassa требует согласия с правилами перед созданием заказа', async ({ browser, consoleGuard }) => {
  const context = await browser.newContext({ viewport: { width: 1280, height: 800 }, locale: 'ru-RU' });
  const page = await context.newPage();
  consoleGuard.watch(page, 'rules-yookassa');
  let orderRequests = 0;

  try {
    await page.route('**/api/payments/capabilities', (route) => route.fulfill({
      json: {
        vkVotesEnabled: false,
        vkVotesRequiresMiniApp: true,
        yookassaEnabled: true,
        yookassaRequiresStandalone: true,
      },
    }));
    await page.route('**/api/payments/packages', (route) => route.fulfill({
      json: [{
        packageId: 'rules_test',
        title: 'Тестовый пакет',
        description: 'Проверка согласия с правилами',
        galleonsAmount: 100,
        amountMinorUnits: 10000,
        currency: 'RUB',
      }],
    }));
    await page.route('**/api/payments/orders', (route) => {
      orderRequests += 1;
      return route.fulfill({
        json: {
          success: true,
          errorCode: 0,
          order: {
            orderId: 'rules-test-order',
            playerId: 'rules-test-player',
            packageId: 'rules_test',
            provider: 'yookassa',
            status: 'pending',
            galleonsAmount: 100,
            amountMinorUnits: 10000,
            currency: 'RUB',
            createdAtUtc: new Date().toISOString(),
            isReplay: false,
          },
        },
      });
    });

    await loginPlayer(page, `Правила-оплата-${Date.now()}`);
    await page.getByTestId('hud-yookassa').click();

    const consent = page.getByTestId('yookassa-rules-accepted');
    const buyButton = page.getByTestId('yookassa-buy-rules_test');
    await expect(consent).toBeVisible();
    await expect(consent).not.toBeChecked();
    await expect(buyButton).toBeDisabled();
    await expect(page.getByTestId('yookassa-rules')).toHaveAttribute('href', '/rules');
    expect(orderRequests).toBe(0);

    const popupPromise = page.waitForEvent('popup');
    await page.getByTestId('yookassa-rules').click();
    const rulesPage = await popupPromise;
    await expect(rulesPage.getByRole('heading', { name: offerHeading })).toBeVisible();
    await rulesPage.close();
    await expect(consent).not.toBeChecked();
    await expect(buyButton).toBeDisabled();

    await consent.check();
    await expect(buyButton).toBeEnabled();
    await consent.uncheck();
    await expect(buyButton).toBeDisabled();
    expect(orderRequests).toBe(0);

    await consent.check();
    await buyButton.click();
    await expect.poll(() => orderRequests).toBe(1);
  } finally {
    await context.close();
  }
});
