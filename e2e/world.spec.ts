import { test, expect, openPlayer, getDiag, walkTo, grantViaUi, saveScreenshot, findDeepSnowTile, loginPlayer } from './helpers';

test.describe('Живой мир: два браузерных контекста и реальный /ws', () => {
  test('01: вход двух игроков, взаимное движение, граница чанка, дескриптор и общий вход в таверну', async ({ browser, consoleGuard }) => {
    const a = await openPlayer(browser, consoleGuard, { name: 'Алёна' });
    const instanceId = (await getDiag(a.page)).instance!.instanceId;
    const b = await openPlayer(browser, consoleGuard, { name: 'Борис', instanceId });
    try {
      const diagA0 = await getDiag(a.page);
      const diagB0 = await getDiag(b.page);

      expect(diagA0.status).toBe('connected');
      expect(diagB0.status).toBe('connected');
      expect(diagA0.playerId).not.toBe(diagB0.playerId);
      expect(diagA0.instance?.instanceId).toBeTruthy();
      expect(diagB0.instance?.instanceId).toBe(diagA0.instance?.instanceId);
      expect(diagA0.chunks.keys).toContain('0,0');

      await expect.poll(async () => (await getDiag(b.page)).latestPlayers.some((p) => p.playerId === diagA0.playerId)).toBe(true);
      await expect.poll(async () => (await getDiag(a.page)).latestPlayers.some((p) => p.playerId === diagB0.playerId)).toBe(true);

      await a.page.bringToFront();
      const startX = diagA0.self.predictedPosition.x;
      await a.page.keyboard.down('a');
      await a.page.waitForTimeout(700);
      await a.page.keyboard.up('a');

      await expect.poll(async () => (await getDiag(a.page)).self.predictedPosition.x).toBeLessThan(startX - 50);
      await expect.poll(async () => (await getDiag(b.page)).latestPlayers.find((p) => p.playerId === diagA0.playerId)?.x ?? startX)
        .toBeLessThan(startX - 45);

      await b.page.bringToFront();
      const startBY = diagB0.self.predictedPosition.y;
      await b.page.keyboard.down('s');
      await b.page.waitForTimeout(600);
      await b.page.keyboard.up('s');
      await expect.poll(async () => (await getDiag(b.page)).self.predictedPosition.y).toBeGreaterThan(startBY + 40);
      await expect.poll(async () => (await getDiag(a.page)).latestPlayers.find((p) => p.playerId === diagB0.playerId)?.y ?? startBY)
        .toBeGreaterThan(startBY + 35);

      await saveScreenshot(a.page, '01-desktop-village-two-players');

      await walkTo(a.page, { x: 848, y: 1000 }, 'yx');
      await walkTo(a.page, { x: 2100, y: 1000 }, 'xy');

      const crossed = await getDiag(a.page);
      expect(crossed.instance?.districtId).toBe('d_0_0');
      expect(crossed.self.serverPosition.x).toBeGreaterThan(2048);
      expect(Math.floor(crossed.self.serverPosition.x / 2048)).toBe(1);
      expect(crossed.chunks.keys).toContain('1,0');
      expect(crossed.chunks.keys).toContain('0,0');
      expect(crossed.lastError).toBeNull();

      const eastDescriptor = await a.page.evaluate(() => {
        const entry = window.__hogsmeade!.realtimeClient.chunkCache as unknown as {
          peek(cx: number, cy: number): { descriptor: { chunkX: number; chunkY: number; worldSeed: string | bigint; roads: unknown[]; snowDeltas: Array<{ chunkX?: number; chunkY?: number }> } } | undefined;
        };
        const chunk = entry.peek(1, 0)?.descriptor;
        return chunk
          ? {
              chunkX: chunk.chunkX,
              chunkY: chunk.chunkY,
              worldSeed: String(chunk.worldSeed),
              roads: chunk.roads.length,
              snowChunksValid: chunk.snowDeltas.every((d) => d.chunkX === 1 && d.chunkY === 0),
            }
          : null;
      });
      expect(eastDescriptor).not.toBeNull();
      expect(eastDescriptor?.chunkX).toBe(1);
      expect(eastDescriptor?.chunkY).toBe(0);
      expect(eastDescriptor?.worldSeed).toBe(crossed.instance?.worldSeed);
      expect(eastDescriptor?.roads).toBeGreaterThan(0);
      expect(eastDescriptor?.snowChunksValid).toBe(true);
      await saveScreenshot(a.page, '02-desktop-chunk-boundary-east');

      await walkTo(a.page, { x: 368, y: 1000 }, 'xy');
      await walkTo(a.page, { x: 368, y: 816 }, 'xy');
      await walkTo(b.page, { x: 848, y: 1000 }, 'yx');
      await walkTo(b.page, { x: 368, y: 816 }, 'xy');

      await a.page.bringToFront();
      await expect.poll(async () => (await getDiag(a.page)).interactionTarget?.id).toBe('door_3_3');
      await a.page.keyboard.press('e');
      await expect.poll(async () => (await getDiag(a.page)).self.interiorId).not.toBe('');

      const interiorA = (await getDiag(a.page)).self.interiorId;
      expect(interiorA).toContain('int_');

      await b.page.bringToFront();
      await expect.poll(async () => (await getDiag(b.page)).interactionTarget?.id).toBe('door_3_3');
      await b.page.keyboard.press('e');
      await expect.poll(async () => (await getDiag(b.page)).self.interiorId).toBe(interiorA);

      await expect.poll(async () => (await getDiag(a.page)).latestPlayers.find((p) => p.playerId === diagB0.playerId)?.interiorId)
        .toBe(interiorA);

      await walkTo(a.page, { x: 240, y: 160 }, 'yx', 4);
      await walkTo(a.page, { x: 144, y: 112 }, 'yx', 4);
      await walkTo(a.page, { x: 144, y: 80 }, 'direct', 4);
      await walkTo(b.page, { x: 240, y: 160 }, 'yx', 4);
      await walkTo(b.page, { x: 200, y: 112 }, 'yx', 4);

      await a.page.bringToFront();
      await expect.poll(async () => (await getDiag(a.page)).interactionTarget?.type).toBe('npc');
      const prompt = a.page.getByTestId('hud-prompt');
      await expect(prompt).toBeVisible();
      await expect(prompt).toContainText('пиво');
      await saveScreenshot(a.page, '03-desktop-interior-tavern');

      const inside = await getDiag(a.page);
      expect(inside.lastError).toBeNull();
      expect(inside.self.pendingInputs).toBeLessThanOrEqual(1);
    } finally {
      await a.context.close();
      await b.context.close();
    }
  });

  test('02: снежки между двумя игроками со счётчиками и видимость расчистки снега вторым клиентом', async ({ browser, consoleGuard }) => {
    const a = await openPlayer(browser, consoleGuard, { name: 'СнежокА' });
    const instanceId = (await getDiag(a.page)).instance!.instanceId;
    const b = await openPlayer(browser, consoleGuard, { name: 'СнежокБ', instanceId });
    try {
      const diagA = await getDiag(a.page);
      const diagB = await getDiag(b.page);

      await walkTo(b.page, { x: 848, y: 1120 }, 'xy');
      await a.page.bringToFront();
      await a.page.waitForTimeout(600);

      const bOnA = (await getDiag(a.page)).players.find((p) => p.playerId === diagB.playerId);
      expect(bOnA).toBeDefined();
      expect(Math.hypot(bOnA!.x - 848, bOnA!.y - 1120)).toBeLessThan(30);

      const cam = (await getDiag(a.page)).scene!.camera;
      const clickX = (bOnA!.x - cam.scrollX - cam.width / 2) * cam.zoom + cam.width / 2;
      const clickY = (bOnA!.y - cam.scrollY - cam.height / 2) * cam.zoom + cam.height / 2;

      await a.page.mouse.move(clickX, clickY);
      await a.page.waitForTimeout(120);
      const aimed = (await getDiag(a.page)).scene!.aim!;
      expect(Math.hypot(aimed.worldX - bOnA!.x, aimed.worldY - bOnA!.y)).toBeLessThan(6);
      await a.page.mouse.down();
      await a.page.waitForTimeout(80);
      await a.page.mouse.up();
      await expect.poll(async () => (await getDiag(a.page)).self.snowballsThrown).toBe('1');
      await expect.poll(async () => (await getDiag(a.page)).self.snowballHits, { timeout: 5_000 }).toBe('1');
      await expect.poll(async () => (await getDiag(b.page)).latestPlayers.find((p) => p.playerId === diagA.playerId)?.snowballHits)
        .toBe('1');
      await saveScreenshot(b.page, '04-desktop-snowball-counters');

      const tile = await findDeepSnowTile(a.page);
      await walkTo(a.page, { x: tile.standX, y: tile.standY }, 'xy');
      await a.page.keyboard.down('s');
      await a.page.waitForTimeout(30);
      await a.page.keyboard.up('s');
      await a.page.waitForTimeout(180);

      const snowBefore = await b.page.evaluate(({ cx, cy, lx, ly }) => {
        const cache = window.__hogsmeade!.realtimeClient.chunkCache as unknown as {
          getSnowDelta(cx: number, cy: number, lx: number, ly: number, now: number): { state: number } | undefined;
        };
        return cache.getSnowDelta(cx, cy, lx, ly, Date.now())?.state ?? 1;
      }, { cx: tile.chunkX, cy: tile.chunkY, lx: tile.localX, ly: tile.localY });
      expect(snowBefore).toBe(1);

      const clearCam = (await getDiag(a.page)).scene!.camera;
      const clearX = (tile.centerX - clearCam.scrollX - clearCam.width / 2) * clearCam.zoom + clearCam.width / 2;
      const clearY = (tile.centerY - clearCam.scrollY - clearCam.height / 2) * clearCam.zoom + clearCam.height / 2;
      const hitsCanvas = await a.page.evaluate(({ x, y }) => document.elementFromPoint(x, y)?.tagName === 'CANVAS', { x: clearX, y: clearY });
      expect(hitsCanvas).toBe(true);

      await a.page.mouse.move(clearX, clearY);
      await a.page.waitForTimeout(120);
      const clearAim = (await getDiag(a.page)).scene!.aim!;
      expect(Math.hypot(clearAim.worldX - tile.centerX, clearAim.worldY - tile.centerY)).toBeLessThan(12);

      const thrownBeforeClear = BigInt((await getDiag(a.page)).self.snowballsThrown);
      await a.page.mouse.down({ button: 'right' });
      await a.page.waitForTimeout(250);
      await saveScreenshot(a.page, '05-desktop-clear-snow-hold');
      await a.page.waitForTimeout(1_250);
      await a.page.mouse.up({ button: 'right' });

      await expect.poll(async () => {
        return b.page.evaluate(({ cx, cy, lx, ly }) => {
          const cache = window.__hogsmeade!.realtimeClient.chunkCache as unknown as {
            getSnowDelta(cx: number, cy: number, lx: number, ly: number, now: number): { state: number; chunkX?: number; chunkY?: number } | undefined;
          };
          const delta = cache.getSnowDelta(cx, cy, lx, ly, Date.now());
          return delta ? { state: delta.state, chunkX: delta.chunkX, chunkY: delta.chunkY } : null;
        }, { cx: tile.chunkX, cy: tile.chunkY, lx: tile.localX, ly: tile.localY });
      }).toEqual({ state: 3, chunkX: tile.chunkX, chunkY: tile.chunkY });

      await expect.poll(async () => (await getDiag(a.page)).wallet?.tickets).toBe('1');
      expect(BigInt((await getDiag(a.page)).self.snowballsThrown)).toBe(thrownBeforeClear);
      await saveScreenshot(b.page, '06-desktop-snow-cleared-visible-to-peer');
    } finally {
      await a.context.close();
      await b.context.close();
    }
  });

  test('03: reconnect после обрыва WS продолжает мир и мини-игру без дубликатов и повторного списания', async ({ browser, consoleGuard }) => {
    const a = await openPlayer(browser, consoleGuard, { name: 'РеконнектА' });
    const instanceId = (await getDiag(a.page)).instance!.instanceId;
    const b = await openPlayer(browser, consoleGuard, { name: 'РеконнектБ', instanceId });
    try {
      await grantViaUi(a.page, 50, 0);
      await grantViaUi(b.page, 50, 0);

      const tableId = `e2e-reconnect-${Date.now()}`;
      for (const p of [a.page, b.page]) {
        await p.bringToFront();
        await p.getByTestId('hud-games').click();
        await p.getByTestId('gobstones-table').fill(tableId);
        await p.getByTestId('gobstones-join').click();
      }

      await expect.poll(async () => (await getDiag(a.page)).minigame?.state?.phase).toBe('active');
      await expect.poll(async () => (await getDiag(b.page)).minigame?.state?.phase).toBe('active');

      const before = await getDiag(a.page);
      const matchId = before.minigame!.matchId;
      expect(before.wallet?.galleons).toBe('45');

      await a.page.evaluate(() => {
        const client = window.__hogsmeade!.realtimeClient as unknown as { socket: WebSocket | null };
        client.socket?.close(4000, 'e2e simulated network drop');
      });

      await expect.poll(async () => (await getDiag(a.page)).status, { timeout: 5_000 }).toBe('reconnecting');
      await expect.poll(async () => (await getDiag(a.page)).status, { timeout: 15_000 }).toBe('connected');

      await expect.poll(async () => (await getDiag(a.page)).latestPlayers.length).toBeGreaterThanOrEqual(2);
      const after = await getDiag(a.page);
      expect(after.playerId).toBe(before.playerId);
      expect(after.instance?.instanceId).toBe(before.instance?.instanceId);
      expect(Math.hypot(after.self.serverPosition.x - before.self.serverPosition.x, after.self.serverPosition.y - before.self.serverPosition.y))
        .toBeLessThan(24);
      expect(after.wallet?.galleons).toBe('45');
      expect(after.minigame?.matchId).toBe(matchId);

      await expect.poll(async () => {
        const diagB = await getDiag(b.page);
        return diagB.latestPlayers.filter((p) => p.playerId === after.playerId).length;
      }).toBe(1);

      await a.page.bringToFront();
      await expect(a.page.getByTestId('gobstones-canvas')).toBeVisible();
      await expect(a.page.getByTestId('gobstones-status')).toContainText(/Ход|Ваш ход/);
      await saveScreenshot(a.page, '07-desktop-reconnect-minigame-resumed');
    } finally {
      await a.context.close();
      await b.context.close();
    }
  });

  test('04: page.reload в reconnect grace — сервер принимает движение с seq=1, очередь входов ограничена', async ({ browser, consoleGuard }) => {
    const a = await openPlayer(browser, consoleGuard, { name: 'РелоадА' });
    try {
      // Набираем input seq >> 1, чтобы reload начинал нумерацию с единицы «под» старым серверным счётчиком.
      await walkTo(a.page, { x: 848, y: 1000 }, 'yx');
      const before = await getDiag(a.page);
      expect(before.status).toBe('connected');
      const playerId = before.playerId;

      await a.page.reload();

      // Приложение само входит по cookie и reattach-ит сессию в пределах reconnect grace.
      await a.page.waitForFunction(() => {
        const h = window.__hogsmeade;
        if (!h) return false;
        const d = h.getDiagnostics();
        return d.status === 'connected' && d.instance !== null && h.realtimeClient.predictor.isInitialized;
      }, undefined, { timeout: 30_000 });

      const after = await getDiag(a.page);
      expect(after.playerId).toBe(playerId);
      expect(after.instance?.instanceId).toBe(before.instance?.instanceId);

      // Движение после reload: серверная позиция обязана меняться сразу, а не ждать,
      // пока seq перешагнёт старое значение (регрессия «движение зависло после reload»).
      const startX = after.self.predictedPosition.x;
      const serverStartX = after.self.serverPosition.x;
      await a.page.bringToFront();
      await a.page.keyboard.down('a');
      await a.page.waitForTimeout(800);
      await a.page.keyboard.up('a');

      await expect.poll(async () => (await getDiag(a.page)).self.predictedPosition.x).toBeLessThan(startX - 40);
      await expect.poll(async () => (await getDiag(a.page)).self.serverPosition.x, { timeout: 5_000 })
        .toBeLessThan(serverStartX - 30);

      // Входы подтверждаются сервером: очередь нераспознанных входов после остановки ограничена.
      await a.page.waitForTimeout(400);
      await expect.poll(async () => (await getDiag(a.page)).self.pendingInputs).toBeLessThanOrEqual(2);
      expect((await getDiag(a.page)).lastError).toBeNull();
      await saveScreenshot(a.page, '08-desktop-reload-movement-resumed');
    } finally {
      await a.context.close();
    }
  });

  test('05: вторая вкладка с тем же аккаунтом заменяет первую без ping-pong reconnect', async ({ browser, consoleGuard }) => {
    const name = `ОбщийАкк-${Date.now().toString(36)}`;
    const contextA = await browser.newContext({ viewport: { width: 1280, height: 800 }, locale: 'ru-RU' });
    const pageA = await contextA.newPage();
    consoleGuard.watch(pageA, 'TabA');
    const contextB = await browser.newContext({ viewport: { width: 1280, height: 800 }, locale: 'ru-RU' });
    const pageB = await contextB.newPage();
    consoleGuard.watch(pageB, 'TabB');
    try {
      await loginPlayer(pageA, name);
      const diagA = await getDiag(pageA);
      expect(diagA.status).toBe('connected');

      // Тот же аккаунт во второй вкладке: сервер закрывает первое соединение
      // code=1000 reason='Replaced by a newer connection'.
      await loginPlayer(pageB, name);
      const diagB = await getDiag(pageB);
      expect(diagB.status).toBe('connected');
      expect(diagB.playerId).toBe(diagA.playerId);

      // Первая вкладка показывает понятную ошибку и не пытается переподключиться.
      await expect.poll(async () => (await getDiag(pageA)).status, { timeout: 10_000 }).toBe('error');
      const replacedA = await getDiag(pageA);
      expect(replacedA.statusMessage).toContain('другой вкладки');
      await saveScreenshot(pageA, '09-desktop-replaced-by-newer-tab');

      // Ping-pong нет: auto-reconnect старой вкладки не выбивает новую сессию.
      await pageB.waitForTimeout(4_000);
      expect((await getDiag(pageB)).status).toBe('connected');
      expect((await getDiag(pageA)).status).toBe('error');

      // Новая вкладка полноценно играет: сервер принимает её движение.
      await pageB.bringToFront();
      const serverStartX = (await getDiag(pageB)).self.serverPosition.x;
      await pageB.keyboard.down('a');
      await pageB.waitForTimeout(600);
      await pageB.keyboard.up('a');
      await expect.poll(async () => (await getDiag(pageB)).self.serverPosition.x).toBeLessThan(serverStartX - 20);
    } finally {
      await contextA.close();
      await contextB.close();
    }
  });
});
