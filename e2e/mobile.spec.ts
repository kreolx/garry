import { devices } from '@playwright/test';
import type { Page } from '@playwright/test';
import { test, expect, openPlayer, getDiag, saveScreenshot, Diagnostics } from './helpers';

interface Point {
  x: number;
  y: number;
}

async function centerOf(page: Page, testId: string): Promise<Point> {
  const box = await page.getByTestId(testId).boundingBox();
  if (!box) throw new Error(`Element ${testId} has no bounding box`);
  return { x: box.x + box.width / 2, y: box.y + box.height / 2 };
}

async function holdJoystickUntil(
  page: Page,
  stickTestId: 'touch-move-stick' | 'touch-aim-stick',
  offset: Point,
  predicate: (diag: Diagnostics) => boolean,
  timeoutMs = 12_000,
): Promise<void> {
  const center = await centerOf(page, stickTestId);
  const cdp = await page.context().newCDPSession(page);
  try {
    await cdp.send('Input.dispatchTouchEvent', {
      type: 'touchStart',
      touchPoints: [{ x: center.x, y: center.y, id: 1 }],
    });
    for (let i = 1; i <= 4; i += 1) {
      await cdp.send('Input.dispatchTouchEvent', {
        type: 'touchMove',
        touchPoints: [{ x: center.x + (offset.x * i) / 4, y: center.y + (offset.y * i) / 4, id: 1 }],
      });
    }

    const start = Date.now();
    while (Date.now() - start < timeoutMs) {
      const diag = await getDiag(page);
      if (predicate(diag)) return;
      await page.waitForTimeout(90);
    }
    const diag = await getDiag(page);
    throw new Error(`Joystick ${stickTestId} predicate timed out. Pos: ${JSON.stringify(diag.self.predictedPosition)}`);
  } finally {
    await cdp.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] });
    await cdp.detach();
  }
}

async function assertMobileLayout(page: Page): Promise<void> {
  const report = await page.evaluate(() => {
    const innerW = window.innerWidth;
    const navButtons = Array.from(document.querySelectorAll<HTMLElement>('.hud-nav .btn, .wallet-pill')).map((el) => {
      const r = el.getBoundingClientRect();
      return {
        label: el.dataset.testid ?? el.getAttribute('aria-label') ?? el.textContent?.trim() ?? '',
        left: r.left,
        right: r.right,
        width: r.width,
        height: r.height,
      };
    });
    const touchTargets = Array.from(
      document.querySelectorAll<HTMLElement>('.touch-btn, .joystick, [data-testid^="touch-"]'),
    ).map((el) => {
      const r = el.getBoundingClientRect();
      return {
        testId: el.dataset.testid ?? '',
        label: el.getAttribute('aria-label') ?? el.dataset.testid ?? '',
        left: r.left,
        top: r.top,
        right: r.right,
        bottom: r.bottom,
        width: r.width,
        height: r.height,
      };
    });
    return { innerW, innerH: window.innerHeight, navButtons, touchTargets };
  });

  for (const btn of report.navButtons) {
    expect(btn.left, `Nav ${btn.label} clipped on left`).toBeGreaterThanOrEqual(-0.5);
    expect(btn.right, `Nav ${btn.label} clipped on right (${btn.right} > ${report.innerW})`).toBeLessThanOrEqual(report.innerW + 0.5);
  }
  for (const target of report.touchTargets) {
    expect(target.width, `Touch target ${target.label} width < 44px`).toBeGreaterThanOrEqual(44);
    expect(target.height, `Touch target ${target.label} height < 44px`).toBeGreaterThanOrEqual(44);
    expect(target.left, `Touch target ${target.label} off left edge`).toBeGreaterThanOrEqual(-0.5);
    expect(target.top, `Touch target ${target.label} off top edge`).toBeGreaterThanOrEqual(-0.5);
    expect(target.right, `Touch target ${target.label} off right edge`).toBeLessThanOrEqual(report.innerW + 0.5);
    expect(target.bottom, `Touch target ${target.label} off bottom edge`).toBeLessThanOrEqual(report.innerH + 0.5);
  }

  const sticks = report.touchTargets.filter(
    (t) => t.testId === 'touch-move-stick' || t.testId === 'touch-aim-stick' || t.label.includes('Джойстик'),
  );
  const buttons = report.touchTargets.filter((t) => !sticks.includes(t));
  for (const stick of sticks) {
    for (const btn of buttons) {
      const overlapX = Math.min(stick.right, btn.right) - Math.max(stick.left, btn.left);
      const overlapY = Math.min(stick.bottom, btn.bottom) - Math.max(stick.top, btn.top);
      expect(overlapX > 1 && overlapY > 1, `Overlap between ${stick.label} and ${btn.label}`).toBe(false);
    }
  }
}

async function assertModalWithinViewport(page: Page): Promise<void> {
  const modal = page.locator('.modal-backdrop .modal');
  await expect(modal).toBeVisible();
  const rect = await modal.evaluate((el) => {
    const r = el.getBoundingClientRect();
    return {
      top: r.top,
      bottom: r.bottom,
      left: r.left,
      right: r.right,
      innerW: window.innerWidth,
      innerH: window.innerHeight,
    };
  });

  expect(rect.top, `Modal clipped on top (${rect.top})`).toBeGreaterThanOrEqual(-0.5);
  expect(rect.bottom, `Modal clipped on bottom (${rect.bottom} > ${rect.innerH})`).toBeLessThanOrEqual(rect.innerH + 0.5);
  expect(rect.left, `Modal clipped on left (${rect.left})`).toBeGreaterThanOrEqual(-0.5);
  expect(rect.right, `Modal clipped on right (${rect.right} > ${rect.innerW})`).toBeLessThanOrEqual(rect.innerW + 0.5);
}

test.describe('Мобильная эмуляция: гейт поворота, альбомный режим, джойстик, кнопки, магазин', () => {
  test('06: гейт портретной ориентации, сенсорное управление в альбомном режиме, вход в таверну и покупка в магазине', async ({ browser, consoleGuard }) => {
    const a = await openPlayer(browser, consoleGuard, {
      name: 'МобильныйИгрок',
      viewport: { width: 844, height: 390 },
      contextOptions: {
        ...devices['iPhone 13'],
        viewport: { width: 844, height: 390 },
        locale: 'ru-RU',
      },
    });
    try {
      await expect.poll(async () => (await getDiag(a.page)).chunks.cached).toBeGreaterThanOrEqual(3);
      const initialChunks = (await getDiag(a.page)).chunks.keys;
      expect(initialChunks).toContain('0,0');
      expect(initialChunks.every((key) => {
        const [x, y] = key.split(',').map(Number);
        return y === 0 && x >= 0 && x < 4;
      })).toBe(true);

      const gate = a.page.getByTestId('orientation-gate');
      await a.page.evaluate(async () => {
        if (document.fullscreenElement) await document.exitFullscreen();
      });
      await a.page.setViewportSize({ width: 390, height: 844 });
      await a.page.waitForFunction(() => window.innerWidth === 390 && window.innerHeight === 844);
      await expect(gate).toBeVisible();
      await expect(gate).toContainText('Поверните устройство');
      await expect(gate).toContainText('Игра создана для альбомной ориентации');
      await a.page.waitForTimeout(300);
      await saveScreenshot(a.page, '15-mobile-portrait-rotate-gate');

      await a.page.setViewportSize({ width: 844, height: 390 });
      await a.page.waitForFunction(() => window.innerWidth === 844 && window.innerHeight === 390);
      await expect(gate).toBeHidden();
      await expect(a.page.getByTestId('touch-move-stick')).toBeVisible();
      await a.page.waitForTimeout(400);
      await assertMobileLayout(a.page);
      await saveScreenshot(a.page, '15-mobile-landscape-village');

      await a.page.getByTestId('hud-devmock').tap();
      await a.page.getByTestId('dev-grant-galleons').fill('50');
      await a.page.getByTestId('dev-grant-tickets').fill('0');
      await a.page.getByTestId('dev-grant-submit').tap();
      await expect.poll(async () => (await getDiag(a.page)).wallet?.galleons).toBe('50');
      await a.page.keyboard.press('Escape');
      await expect(a.page.getByTestId('dev-grant-submit')).toBeHidden();

      const startX = (await getDiag(a.page)).self.predictedPosition.x;
      await holdJoystickUntil(a.page, 'touch-move-stick', { x: -46, y: 0 }, (d) => d.self.predictedPosition.x <= 372);
      await expect.poll(async () => (await getDiag(a.page)).scene?.input?.joystick).toEqual({ x: 0, y: 0 });
      expect((await getDiag(a.page)).self.predictedPosition.x).toBeLessThan(startX - 200);

      await holdJoystickUntil(a.page, 'touch-move-stick', { x: 0, y: -46 }, (d) => d.self.predictedPosition.y <= 820);
      await expect.poll(async () => (await getDiag(a.page)).interactionTarget?.id).toBe('door_3_3');
      await expect(a.page.getByTestId('touch-interact')).toHaveText('🚪');

      await a.page.getByTestId('touch-throw').tap();
      await expect.poll(async () => (await getDiag(a.page)).self.snowballsThrown).toBe('1');

      await a.page.getByTestId('touch-interact').tap();
      await expect.poll(async () => (await getDiag(a.page)).self.interiorId).toContain('int_');
      await a.page.waitForTimeout(300);
      await assertMobileLayout(a.page);
      await saveScreenshot(a.page, '16-mobile-landscape-interior');

      await a.page.getByTestId('hud-shop').tap();
      const buyBtn = a.page.getByTestId('shop-buy-butterbeer');
      await expect(buyBtn).toBeVisible();
      await assertModalWithinViewport(a.page);
      await assertMobileLayout(a.page);
      await buyBtn.scrollIntoViewIfNeeded();
      await buyBtn.tap();
      await expect.poll(async () => (await getDiag(a.page)).wallet?.galleons).toBe('45');
      await expect(a.page.getByTestId('toast').last()).toContainText(/Куплено: .+ ×1/);
      await saveScreenshot(a.page, '17-mobile-landscape-shop');
      await a.page.getByRole('button', { name: '✕' }).tap();
      await expect(a.page.locator('.modal-backdrop')).toBeHidden();

      const beforeExitX = (await getDiag(a.page)).self.predictedPosition.x;
      await holdJoystickUntil(a.page, 'touch-move-stick', { x: 46, y: 0 }, (d) => d.self.predictedPosition.x >= beforeExitX + 32);
      await holdJoystickUntil(a.page, 'touch-move-stick', { x: -46, y: 0 }, (d) => d.self.predictedPosition.x <= 244);
      await expect.poll(async () => (await getDiag(a.page)).scene?.input?.joystick).toEqual({ x: 0, y: 0 });

      await holdJoystickUntil(a.page, 'touch-move-stick', { x: 0, y: 46 }, (d) => d.self.predictedPosition.y >= 268);
      await expect.poll(async () => (await getDiag(a.page)).interactionTarget?.type).toBe('exit');
      await a.page.getByTestId('touch-interact').tap();
      await expect.poll(async () => (await getDiag(a.page)).self.interiorId).toBe('');
      await a.page.waitForTimeout(300);
      await saveScreenshot(a.page, '18-mobile-landscape-village-return');
    } finally {
      await a.context.close();
    }
  });
});
