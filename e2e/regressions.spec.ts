import { test, expect, openPlayer, getDiag, walkTo, grantViaUi, openShop } from './helpers';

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
      const holdStartedAt = Date.now();
      await a.page.mouse.down();
      for (let i = 0; i < 6; i += 1) {
        await a.page.mouse.move(x + 40 + i * 8, y - 30, { steps: 2 });
        await a.page.waitForTimeout(280);
      }
      await a.page.mouse.up();
      const holdMs = Date.now() - holdStartedAt;
      await a.page.waitForTimeout(350);

      const diag = await getDiag(a.page);
      const holdThrows = BigInt(diag.self.snowballsThrown) - beforeHold;
      expect(holdThrows).toBeGreaterThanOrEqual(2n);
      // Предел считаем по фактическому удержанию: на медленной машине оно длиннее номинальных 1,7 с.
      expect(holdThrows).toBeLessThanOrEqual(BigInt(Math.floor(holdMs / 550) + 1));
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
      await openShop(a.page);
      await expect(a.page.getByTestId('shop-buy-butterbeer')).toBeVisible();

      await a.page.getByTestId('shop-qty-butterbeer').fill('1');
      await a.page.getByTestId('shop-buy-butterbeer').click();
      await expect(a.page.getByTestId('toast').filter({ hasText: 'Недостаточно галлеонов' }).first()).toBeVisible();

      await a.page.keyboard.press('Escape');
      await grantViaUi(a.page, 30, 0);

      await openShop(a.page);
      await a.page.getByTestId('shop-qty-butterbeer').fill('2');
      await a.page.getByTestId('shop-buy-butterbeer').click();
      await expect(a.page.getByTestId('toast').filter({ hasText: 'Куплено: Сливочное пиво ×2' }).first()).toBeVisible();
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

  test('R5: активный матч (Snap vs NPC) — двухшаговая сдача, forfeit, гонка устаревшего active и возврат в лобби', async ({ browser, consoleGuard }) => {
    const a = await openPlayer(browser, consoleGuard, { name: 'СдачаSnap' });
    try {
      await grantViaUi(a.page, 10, 0);
      const sentCommands: Array<{ seq: string; json: string }> = [];
      await a.page.exposeFunction('__recordMiniCommand', (seq: string, json: string) => sentCommands.push({ seq, json }));
      await a.page.evaluate(() => {
        const client = (window as unknown as { __hogsmeade: { realtimeClient: { sendMiniGameCommand(id: string, seq: bigint, json: string): boolean } } }).__hogsmeade.realtimeClient;
        const original = client.sendMiniGameCommand.bind(client);
        client.sendMiniGameCommand = (id: string, seq: bigint, json: string) => {
          (window as unknown as { __recordMiniCommand(s: string, j: string): void }).__recordMiniCommand(String(seq), json);
          return original(id, seq, json);
        };
      });

      await a.page.getByTestId('hud-games').click();
      await a.page.getByTestId('snap-deck').selectOption('12');
      await a.page.getByTestId('snap-npc').click();
      await expect.poll(async () => {
        const s = (await getDiag(a.page)).minigame?.state;
        return s?.game === 'explodingSnap' && s.phase === 'active' ? s.board.vsNpc : null;
      }).toBe(true);
      await expect.poll(async () => (await getDiag(a.page)).wallet?.galleons).toBe('7');

      const forfeitBtn = a.page.getByTestId('minigame-forfeit');
      await expect(forfeitBtn).toBeVisible();
      await expect(forfeitBtn).toBeEnabled();

      // Первый клик — только подтверждение, команда leave ещё не отправлена.
      await forfeitBtn.click();
      await expect(a.page.getByTestId('minigame-forfeit')).toContainText('Точно сдаться?');
      expect(sentCommands.some((c) => JSON.parse(c.json).type === 'leave')).toBe(false);

      // Детерминированно сохраняем ACTIVE-снимок ДО отправки leave: сервер ещё не знает о сдаче,
      // поэтому фаза гарантированно active, а lastSeq — до command_seq leave.
      const staleSnapshot = await a.page.evaluate(() => {
        const m = (window as unknown as { __hogsmeade: { worldStore: { minigame: { matchId: string; gameKind: number; state: { stateJson: string } } | null } } }).__hogsmeade.worldStore.minigame;
        if (!m) throw new Error('minigame session missing before surrender');
        return { matchId: m.matchId, gameKind: m.gameKind, stateJson: m.state.stateJson };
      });
      const staleParsed = JSON.parse(staleSnapshot.stateJson) as { phase?: string; lastSeq?: number };
      expect(staleParsed.phase).toBe('active');

      // Захватываем итоговый результат заранее: после выхода в лобби сессия очищается.
      await a.page.evaluate(() => {
        const h = (window as unknown as { __hogsmeade: { worldStore: { on(event: string, listener: (session: unknown) => void): void } } }).__hogsmeade;
        (window as unknown as { __forfeitResult: unknown }).__forfeitResult = null;
        const capture = (session: unknown) => {
          try {
            const state = (session as { state?: { stateJson?: string } } | null)?.state?.stateJson;
            const parsed = state ? JSON.parse(state) as { phase?: string; result?: unknown } : null;
            if (parsed?.phase === 'finished' && parsed.result) {
              (window as unknown as { __forfeitResult: unknown }).__forfeitResult = parsed.result;
            }
          } catch {
            // ignore parse errors
          }
        };
        h.worldStore.on('minigame-state', capture);
        h.worldStore.on('minigame-end', capture);
      });

      // Второй клик отправляет leave; затем реэмитим сохранённый устаревший active-снимок —
      // pending-ожидание не должно сбрасываться на промежуточном состоянии.
      await a.page.getByTestId('minigame-forfeit').click();
      await expect.poll(() => sentCommands.some((c) => JSON.parse(c.json).type === 'leave')).toBe(true);
      const leaveSeq = BigInt(sentCommands.find((c) => JSON.parse(c.json).type === 'leave')!.seq);
      expect(staleParsed.lastSeq ?? 0).toBeLessThan(Number(leaveSeq));
      await a.page.evaluate(({ matchId, gameKind, stateJson }) => {
        const { worldStore } = (window as unknown as { __hogsmeade: { worldStore: { emit(event: string, session: unknown): void } } }).__hogsmeade;
        worldStore.emit('minigame-state', { matchId, gameKind, state: { stateJson }, end: null, updatedAt: performance.now() });
      }, staleSnapshot);

      // Сервер завершает матч с forfeit; хаб автоматически возвращается в лобби.
      await expect.poll(() => a.page.evaluate(() => {
        const r = (window as unknown as { __forfeitResult?: { reason?: string } | null }).__forfeitResult;
        return r?.reason ?? null;
      })).toBe('forfeit');
      await expect.poll(() => a.page.evaluate(() => {
        const r = (window as unknown as { __forfeitResult?: { winnerId?: string | null } | null }).__forfeitResult;
        return r?.winnerId ?? null;
      })).toBeNull();
      await expect(a.page.getByTestId('gobstones-join')).toBeVisible();
      await expect(a.page.getByTestId('toast').filter({ hasText: 'Вы сдались: матч завершился вашим поражением, взнос не возвращается.' })).toBeVisible();
      await expect(a.page.getByTestId('minigame-forfeit')).toBeHidden();
      await expect.poll(async () => (await getDiag(a.page)).minigame).toBeNull();

      // Взнос активного матча не возвращается; участнику начисляется билет существующим путём.
      await expect.poll(async () => (await getDiag(a.page)).wallet?.galleons).toBe('7');
      await expect.poll(async () => (await getDiag(a.page)).wallet?.tickets).toBe('1');

      // После выхода в лобби можно начать другую игру.
      await a.page.getByTestId('chess-puzzle').selectOption('puzzle:back-rank-mate');
      await a.page.getByTestId('chess-join').click();
      await expect.poll(async () => {
        const s = (await getDiag(a.page)).minigame?.state;
        return s?.game === 'wizardChess' && s.phase === 'active' ? s.board.puzzleId : null;
      }).toBe('back-rank-mate');
      const chessMatchId = (await getDiag(a.page)).minigame!.matchId;
      expect(chessMatchId).not.toBe(staleSnapshot.matchId);

      // Поздние пуши за старый matchId не должны ломать или вытеснять новый матч.
      await a.page.evaluate(({ matchId, gameKind, stateJson }) => {
        const { worldStore } = (window as unknown as { __hogsmeade: { worldStore: { emit(event: string, session: unknown): void } } }).__hogsmeade;
        worldStore.emit('minigame-state', { matchId, gameKind, state: { stateJson }, end: null, updatedAt: performance.now() });
        worldStore.emit('minigame-end', { matchId, gameKind, state: null, end: { reason: 'forfeit' }, updatedAt: performance.now() });
      }, staleSnapshot);
      await expect.poll(async () => (await getDiag(a.page)).minigame?.matchId ?? null).toBe(chessMatchId);
      await expect(a.page.locator('[data-square="d1"]')).toBeVisible();

      // Новый матч остаётся играбельным: решаем задачу ходом ладьи d1-d8.
      await a.page.locator('[data-square="d1"]').click();
      await a.page.locator('[data-square="d8"]').click();
      await expect.poll(async () => (await getDiag(a.page)).minigame?.state?.result?.reason ?? null).toBe('puzzle_solved');
    } finally {
      await a.context.close();
    }
  });
});
