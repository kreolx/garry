import { test, expect, openPlayer, getDiag, walkTo, grantViaUi } from './helpers';

test.describe('Регрессии аудита клиента (запуск после завершения soak)', () => {
  test('R1: одиночный клик даёт один снежок, удержание ЛКМ ограничено cooldown 550мс без fatal rate limit', async ({ browser, consoleGuard }) => {
    const a = await openPlayer(browser, consoleGuard, { name: 'Кулдаун' });
    try {
      await a.page.bringToFront();
      const canvas = a.page.locator('#game canvas');
      const box = await canvas.boundingBox();
      if (!box) throw new Error('Game canvas missing');

      const x = box.x + box.width * 0.65;
      const y = box.y + box.height * 0.45;
      const before = BigInt((await getDiag(a.page)).self.snowballsThrown);

      await a.page.mouse.move(x, y);
      await a.page.mouse.click(x, y);
      await a.page.waitForTimeout(350);
      const afterClick = BigInt((await getDiag(a.page)).self.snowballsThrown);
      expect(afterClick - before).toBe(1n);

      await a.page.waitForTimeout(400);
      const beforeHold = BigInt((await getDiag(a.page)).self.snowballsThrown);
      await a.page.mouse.move(x + 40, y - 30);
      await a.page.mouse.down();
      for (let i = 0; i < 6; i += 1) {
        await a.page.mouse.move(x + 40 + i * 8, y - 30, { steps: 2 });
        await a.page.waitForTimeout(280);
      }
      await a.page.mouse.up();
      await a.page.waitForTimeout(350);

      const diag = await getDiag(a.page);
      const holdThrows = BigInt(diag.self.snowballsThrown) - beforeHold;
      expect(holdThrows).toBeGreaterThanOrEqual(2n);
      expect(holdThrows).toBeLessThanOrEqual(4n);
      expect(diag.status).toBe('connected');
      expect(diag.lastError?.fatal ?? false).toBe(false);
      expect(diag.scene?.input?.mouseThrowHeld).toBe(false);
    } finally {
      await a.context.close();
    }
  });

  test('R2: терминальный 402 ротирует ключ покупки, новая quantity не конфликтует по идемпотентности', async ({ browser, consoleGuard }) => {
    const a = await openPlayer(browser, consoleGuard, { name: 'Идемпотент' });
    try {
      await a.page.bringToFront();
      await a.page.getByTestId('hud-shop').click();
      await expect(a.page.getByTestId('shop-buy-butterbeer')).toBeVisible();

      await a.page.getByTestId('shop-qty-butterbeer').fill('1');
      await a.page.getByTestId('shop-buy-butterbeer').click();
      await expect(a.page.getByTestId('toast').filter({ hasText: 'Недостаточно галлеонов' }).first()).toBeVisible();

      await a.page.keyboard.press('Escape');
      await grantViaUi(a.page, 30, 0);

      await a.page.getByTestId('hud-shop').click();
      await a.page.getByTestId('shop-qty-butterbeer').fill('2');
      await a.page.getByTestId('shop-buy-butterbeer').click();
      await expect(a.page.getByTestId('toast').filter({ hasText: 'Куплено: Butterbeer ×2' }).first()).toBeVisible();
      await expect.poll(async () => (await getDiag(a.page)).wallet?.galleons).toBe('20');
      await expect(a.page.getByTestId('toast').filter({ hasText: 'идемпотентности' })).toHaveCount(0);
    } finally {
      await a.context.close();
    }
  });

  test('R3: у барной стойки вне 80px от бармена нет ложного affordance покупки', async ({ browser, consoleGuard }) => {
    const a = await openPlayer(browser, consoleGuard, { name: 'БарПроверка' });
    try {
      await walkTo(a.page, { x: 368, y: 816 }, 'xy');
      await expect.poll(async () => (await getDiag(a.page)).interactionTarget?.id).toBe('door_3_3');
      await a.page.keyboard.press('e');
      await expect.poll(async () => (await getDiag(a.page)).self.interiorId).toContain('int_');

      const spots = await a.page.evaluate(() => {
        const { worldStore } = (window as unknown as {
          __hogsmeade: { worldStore: { currentInterior: { npcs: Array<{ role: string; position?: { x: number; y: number } }>; decor: Array<{ templateId: string; position?: { x: number; y: number } }> } | null } };
        }).__hogsmeade;
        const interior = worldStore.currentInterior;
        if (!interior) return null;
        const keeper = interior.npcs.find((n) => n.role === 'barkeeper')?.position;
        const counters = interior.decor.filter((d) => d.templateId === 'bar_counter' && d.position);
        if (!keeper || counters.length === 0) return null;
        let farSpot: { x: number; y: number } | null = null;
        for (const c of counters) {
          const p = c.position!;
          const dist = Math.hypot(p.x - keeper.x, p.y - keeper.y);
          if (dist > 100) {
            farSpot = { x: p.x, y: p.y + 36 };
            break;
          }
        }
        return {
          keeper: { x: keeper.x, y: keeper.y },
          nearKeeper: { x: keeper.x, y: keeper.y + 48 },
          farSpot,
        };
      });

      if (spots?.farSpot) {
        await walkTo(a.page, spots.farSpot, 'direct', 8);
        await a.page.waitForTimeout(200);
        const diagFar = await getDiag(a.page);
        const distToKeeper = Math.hypot(diagFar.self.predictedPosition.x - spots.keeper.x, diagFar.self.predictedPosition.y - spots.keeper.y);
        if (distToKeeper > 80) {
          expect(diagFar.interactionTarget?.type).not.toBe('bar');
        }
      }

      await walkTo(a.page, spots?.nearKeeper ?? { x: 128, y: 96 }, 'direct', 8);
      await expect.poll(async () => (await getDiag(a.page)).interactionTarget?.type).toMatch(/^(npc|bar)$/);
    } finally {
      await a.context.close();
    }
  });

  test('R4: ожидание PvP показывает «Отмена ожидания» и отправляет MiniGameCommand {type:leave}', async ({ browser, consoleGuard }) => {
    const a = await openPlayer(browser, consoleGuard, { name: 'ОтменаPvP' });
    try {
      await grantViaUi(a.page, 10, 0);
      const sentCommands: string[] = [];
      await a.page.exposeFunction('__recordMiniCommand', (json: string) => sentCommands.push(json));
      await a.page.evaluate(() => {
        const client = (window as unknown as { __hogsmeade: { realtimeClient: { sendMiniGameCommand(id: string, seq: bigint, json: string): boolean } } }).__hogsmeade.realtimeClient;
        const original = client.sendMiniGameCommand.bind(client);
        client.sendMiniGameCommand = (id: string, seq: bigint, json: string) => {
          (window as unknown as { __recordMiniCommand(j: string): void }).__recordMiniCommand(json);
          return original(id, seq, json);
        };
      });

      await a.page.getByTestId('hud-games').click();
      await a.page.getByTestId('gobstones-table').fill(`e2e-leave-${Date.now()}`);
      await a.page.getByTestId('gobstones-join').click();
      await expect.poll(async () => (await getDiag(a.page)).minigame?.state?.phase).toBe('waiting');

      const leaveBtn = a.page.getByTestId('minigame-leave');
      await expect(leaveBtn).toBeVisible();
      await expect(leaveBtn).toBeEnabled();
      await leaveBtn.click();
      await expect.poll(() => sentCommands.some((json) => JSON.parse(json).type === 'leave')).toBe(true);
    } finally {
      await a.context.close();
    }
  });
});
