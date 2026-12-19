import type { Route } from '@playwright/test';
import { test, expect, loginPlayer, getDiag, grantViaUi } from './helpers';

interface Deferred<T = void> {
  promise: Promise<T>;
  resolve: (value: T) => void;
  reject: (reason?: unknown) => void;
  readonly settled: boolean;
}

function createDeferred<T = void>(): Deferred<T> {
  let isSettled = false;
  let resolveFn!: (value: T | PromiseLike<T>) => void;
  let rejectFn!: (reason?: unknown) => void;
  const promise = new Promise<T>((resolve, reject) => {
    resolveFn = resolve;
    rejectFn = reject;
  });
  return {
    promise,
    resolve: (value) => {
      isSettled = true;
      resolveFn(value);
    },
    reject: (reason) => {
      isSettled = true;
      rejectFn(reason);
    },
    get settled() {
      return isSettled;
    },
  };
}

// Дедлайн нужен только для быстрого падения при регрессии (например, последовательном
// bootstrap вместо параллельного), а не как sleep-ожидание условия.
async function withDeadline<T>(promise: Promise<T>, timeoutMs: number, message: string): Promise<T> {
  let timer: ReturnType<typeof setTimeout> | undefined;
  try {
    return await Promise.race([
      promise,
      new Promise<never>((_, reject) => {
        timer = setTimeout(() => reject(new Error(message)), timeoutMs);
      }),
    ]);
  } finally {
    if (timer !== undefined) clearTimeout(timer);
  }
}

async function continueSafely(route: Route): Promise<void> {
  try {
    await route.continue();
  } catch {
    // Страница или контекст могут быть закрыты в finally при teardown теста.
  }
}

test.describe('Устойчивость к сети: параллельный bootstrap, повтор входа и неблокирующие настройки', () => {
  test('01: при старте /api/auth/config и /api/auth/session уходят параллельно и вызываются ровно один раз', async ({ browser, consoleGuard }) => {
    const context = await browser.newContext({ viewport: { width: 1280, height: 800 }, locale: 'ru-RU' });
    const page = await context.newPage();
    consoleGuard.watch(page, 'auth-parallel-bootstrap');

    const configGate = createDeferred();
    const sessionGate = createDeferred();
    const configArrived = createDeferred();
    const sessionArrived = createDeferred();
    let configCalls = 0;
    let sessionCalls = 0;

    try {
      await page.route('**/api/auth/config', async (route) => {
        configCalls += 1;
        configArrived.resolve();
        await configGate.promise;
        await continueSafely(route);
      });
      await page.route('**/api/auth/session', async (route) => {
        sessionCalls += 1;
        sessionArrived.resolve();
        await sessionGate.promise;
        await continueSafely(route);
      });

      await page.goto('/', { waitUntil: 'domcontentloaded' });

      // Пока оба гейта закрыты, оба запроса обязаны дойти до перехватчиков.
      // При последовательном await getAuthConfig() -> getSession() второй запрос не наступит.
      await withDeadline(
        Promise.all([configArrived.promise, sessionArrived.promise]),
        10_000,
        'Оба bootstrap-запроса (/api/auth/config и /api/auth/session) должны стартовать параллельно до ответа backend',
      );
      expect(configGate.settled).toBe(false);
      expect(sessionGate.settled).toBe(false);
      expect(configCalls).toBe(1);
      expect(sessionCalls).toBe(1);

      configGate.resolve();
      sessionGate.resolve();

      await expect(page.getByTestId('auth-name')).toBeVisible();
      await expect(page.getByTestId('auth-login')).toBeVisible();
      await expect(page.getByTestId('auth-retry')).toBeHidden();
      expect(configCalls).toBe(1);
      expect(sessionCalls).toBe(1);
      consoleGuard.assertClean();
    } finally {
      configGate.resolve();
      sessionGate.resolve();
      await context.close();
    }
  });

  test('02: при сетевом сбое bootstrap виден auth-retry, а повторная попытка открывает вход без перезагрузки страницы', async ({ browser, consoleGuard }) => {
    const context = await browser.newContext({ viewport: { width: 1280, height: 800 }, locale: 'ru-RU' });
    const page = await context.newPage();
    consoleGuard.watch(page, 'auth-retry-bootstrap');

    let failBootstrap = true;
    // Chromium пишет console.error «Failed to load resource ... 503» на намеренно упавшие
    // запросы первой попытки; фильтр снимается ДО клика retry, чтобы сбой повтора был пойман.
    const stopIgnoringBootstrapErrors = consoleGuard.ignoreConsoleErrors((url, text) => (
      failBootstrap
      && (url.includes('/api/auth/config') || url.includes('/api/auth/session'))
      && text.includes('Failed to load resource')
    ));

    let mainFrameNavigations = 0;
    page.on('framenavigated', (frame) => {
      if (frame === page.mainFrame()) mainFrameNavigations += 1;
    });
    let configRequests = 0;
    let sessionRequests = 0;
    page.on('request', (request) => {
      const pathname = new URL(request.url()).pathname;
      if (pathname === '/api/auth/config') configRequests += 1;
      if (pathname === '/api/auth/session') sessionRequests += 1;
    });

    try {
      await page.route('**/api/auth/config', async (route) => {
        if (!failBootstrap) {
          await continueSafely(route);
          return;
        }
        await route.fulfill({
          status: 503,
          contentType: 'application/json',
          body: JSON.stringify({ message: 'Controlled bootstrap outage' }),
        });
      });
      await page.route('**/api/auth/session', async (route) => {
        if (!failBootstrap) {
          await continueSafely(route);
          return;
        }
        await route.fulfill({
          status: 503,
          contentType: 'application/json',
          body: JSON.stringify({ message: 'Controlled bootstrap outage' }),
        });
      });

      await page.goto('/', { waitUntil: 'domcontentloaded' });
      const retryButton = page.getByTestId('auth-retry');
      await expect(retryButton).toBeVisible();
      await expect(retryButton).toBeEnabled();
      expect(mainFrameNavigations).toBe(1);
      // При полном сбое известных результатов нет, поэтому AuthScreen может выполнить
      // собственную попытку до показа retry; фиксируем счётчики перед повтором.
      expect(configRequests).toBeGreaterThanOrEqual(1);
      expect(sessionRequests).toBeGreaterThanOrEqual(1);
      const configBeforeRetry = configRequests;
      const sessionBeforeRetry = sessionRequests;

      const bootMarker = await page.evaluate(() => {
        const marker = `auth-retry-${Date.now()}`;
        (window as unknown as Record<string, unknown>).__authRetryMarker = marker;
        return { marker, timeOrigin: performance.timeOrigin };
      });

      // Чиним сеть и убираем маршруты: повторный запрос должен пройти на реальный backend.
      failBootstrap = false;
      await page.unroute('**/api/auth/config');
      await page.unroute('**/api/auth/session');
      stopIgnoringBootstrapErrors();

      await retryButton.click();

      await expect(page.getByTestId('auth-name')).toBeVisible();
      await expect(page.getByTestId('auth-login')).toBeVisible();
      await expect(retryButton).toBeHidden();

      expect(configRequests).toBe(configBeforeRetry + 1);
      expect(sessionRequests).toBe(sessionBeforeRetry + 1);
      expect(mainFrameNavigations).toBe(1);
      const afterRetry = await page.evaluate(() => ({
        marker: (window as unknown as Record<string, unknown>).__authRetryMarker ?? null,
        timeOrigin: performance.timeOrigin,
      }));
      expect(afterRetry).toEqual(bootMarker);
      consoleGuard.assertClean();
    } finally {
      failBootstrap = false;
      stopIgnoringBootstrapErrors();
      await context.close();
    }
  });

  test('03: подключение, predictor и чанки готовы, пока /api/account/settings и /api/payments/capabilities ещё удерживаются', async ({ browser, consoleGuard }) => {
    const context = await browser.newContext({ viewport: { width: 1280, height: 800 }, locale: 'ru-RU' });
    const page = await context.newPage();
    consoleGuard.watch(page, 'noncritical-startup-gates');

    const settingsGate = createDeferred();
    const capabilitiesGate = createDeferred();
    const settingsArrived = createDeferred();
    const capabilitiesArrived = createDeferred();
    let settingsCalls = 0;
    let capabilitiesCalls = 0;

    try {
      await page.route('**/api/account/settings', async (route) => {
        if (route.request().method() !== 'GET') {
          await continueSafely(route);
          return;
        }
        settingsCalls += 1;
        settingsArrived.resolve();
        await settingsGate.promise;
        await continueSafely(route);
      });
      await page.route('**/api/payments/capabilities', async (route) => {
        capabilitiesCalls += 1;
        capabilitiesArrived.resolve();
        await capabilitiesGate.promise;
        await continueSafely(route);
      });

      // loginPlayer дожидается status=connected, instance, wallet, chunks>0 и predictor.isInitialized.
      await loginPlayer(page, `СетеваяУстойчивость-${Date.now()}`);

      await withDeadline(
        Promise.all([settingsArrived.promise, capabilitiesArrived.promise]),
        10_000,
        'После входа должны стартовать /api/account/settings и /api/payments/capabilities',
      );
      expect(settingsGate.settled).toBe(false);
      expect(capabilitiesGate.settled).toBe(false);

      const heldDiag = await getDiag(page);
      expect(heldDiag.status).toBe('connected');
      expect(heldDiag.instance).not.toBeNull();
      expect(heldDiag.wallet).not.toBeNull();
      expect(heldDiag.chunks.cached).toBeGreaterThan(0);
      expect(heldDiag.lastError?.fatal ?? false).toBe(false);
      expect(await page.evaluate(() => window.__hogsmeade?.realtimeClient.predictor.isInitialized ?? false)).toBe(true);
      await expect(page.locator('#game canvas')).toBeVisible();
      await expect(page.getByTestId('hud-devmock')).toBeHidden();

      settingsGate.resolve();
      capabilitiesGate.resolve();

      await expect(page.getByTestId('hud-devmock')).toBeVisible();
      await grantViaUi(page, 25, 0);
      expect((await getDiag(page)).wallet?.galleons).toBe('25');
      await expect(page.getByTestId('hud-galleons')).toHaveText('25');
      expect(settingsCalls).toBe(1);
      expect(capabilitiesCalls).toBe(1);
      consoleGuard.assertClean();
    } finally {
      settingsGate.resolve();
      capabilitiesGate.resolve();
      await context.close();
    }
  });
});
