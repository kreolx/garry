import {
  test,
  expect,
  openPlayer,
  getDiag,
  walkTo,
  grantViaUi,
  saveScreenshot,
  Diagnostics,
} from './helpers';
import type { Page } from '@playwright/test';

async function waitForWallet(page: Page, galleons: string, tickets?: string): Promise<void> {
  await expect.poll(async () => {
    const w = (await getDiag(page)).wallet;
    return w ? { g: w.galleons, t: w.tickets } : null;
  }).toEqual(tickets === undefined ? expect.objectContaining({ g: galleons }) : { g: galleons, t: tickets });
}

async function snapMemory(page: Page, memory: Map<string, string>): Promise<Diagnostics> {
  const diag = await getDiag(page);
  const cards = diag.minigame?.state?.board.cards ?? [];
  for (const card of cards) {
    if (card.state === 'hidden') {
      expect(card.face, `Hidden card ${card.id} must not expose its face`).toBeUndefined();
    } else if (card.face) {
      memory.set(card.id, card.face);
    }
  }
  return diag;
}

function pickSnapPair(
  cards: Array<{ id: string; state: string; face?: string }> | undefined,
  memory: Map<string, string>,
): [string, string] | null {
  const list = cards ?? [];
  const hidden = list.filter((c) => c.state === 'hidden');
  if (hidden.length < 2) return null;

  const byFace = new Map<string, string[]>();
  for (const card of hidden) {
    const face = memory.get(card.id);
    if (!face) continue;
    const bucket = byFace.get(face) ?? [];
    bucket.push(card.id);
    byFace.set(face, bucket);
  }

  for (const [face, ids] of byFace) {
    if (ids.length >= 2 && face !== 'exploding') {
      return [ids[0], ids[1]];
    }
  }
  for (const ids of byFace.values()) {
    if (ids.length >= 2) {
      return [ids[0], ids[1]];
    }
  }

  const known = hidden.find((c) => memory.has(c.id));
  const unknown = hidden.filter((c) => !memory.has(c.id));
  if (known && unknown.length > 0) {
    const matching = unknown.find((c) => memory.get(c.id) === memory.get(known.id));
    return [known.id, (matching ?? unknown[0]).id];
  }
  if (unknown.length >= 2) {
    return [unknown[0].id, unknown[1].id];
  }
  return [hidden[0].id, hidden[1].id];
}

test.describe('Экономика, идемпотентность и мини-игры против живого сервера', () => {
  test('04: dev grant, сливочное пиво у бармена, дубликаты с одним ключом идемпотентности и Wizard Chess / Exploding Snap', async ({ browser, consoleGuard }) => {
    const a = await openPlayer(browser, consoleGuard, { name: 'Эконом' });
    try {
      await grantViaUi(a.page, 100, 0);
      await waitForWallet(a.page, '100', '0');

      const grantKey = crypto.randomUUID();
      const grantResults = await a.page.evaluate(async (key) => {
        const init: RequestInit = {
          method: 'POST',
          headers: { 'Content-Type': 'application/json', 'Idempotency-Key': key },
          body: JSON.stringify({ galleons: 50, tickets: 0, idempotencyKey: key }),
          credentials: 'same-origin',
        };
        const [r1, r2] = await Promise.all([
          fetch('/api/economy/dev/grant', init),
          fetch('/api/economy/dev/grant', init),
        ]);
        const [b1, b2] = await Promise.all([r1.json(), r2.json()]);
        return [
          { status: r1.status, galleons: Number(b1.wallet?.galleons), ledgerEntryId: String(b1.ledgerEntryId) },
          { status: r2.status, galleons: Number(b2.wallet?.galleons), ledgerEntryId: String(b2.ledgerEntryId) },
        ];
      }, grantKey);
      expect(grantResults[0].status).toBe(200);
      expect(grantResults[1].status).toBe(200);
      expect(grantResults[0].galleons).toBe(150);
      expect(grantResults[1].galleons).toBe(150);
      expect(grantResults[0].ledgerEntryId).toBe(grantResults[1].ledgerEntryId);

      await a.page.getByTestId('hud-inventory').click();
      await expect(a.page.getByTestId('economy-modal-title')).toHaveText('Инвентарь');
      await waitForWallet(a.page, '150', '0');
      await a.page.keyboard.press('Escape');

      await walkTo(a.page, { x: 368, y: 816 }, 'xy');
      await expect.poll(async () => (await getDiag(a.page)).interactionTarget?.id).toBe('door_3_3');
      await a.page.keyboard.press('e');
      await expect.poll(async () => (await getDiag(a.page)).self.interiorId).toContain('int_');

      await walkTo(a.page, { x: 240, y: 160 }, 'yx', 4);
      await walkTo(a.page, { x: 144, y: 112 }, 'yx', 4);
      await walkTo(a.page, { x: 144, y: 80 }, 'direct', 4);
      await expect.poll(async () => (await getDiag(a.page)).interactionTarget?.type).toBe('npc');
      await a.page.keyboard.press('e');

      const buyBeerBtn = a.page.getByRole('button', { name: '🍺 Сливочное пиво (5 гал.)' });
      await expect(buyBeerBtn).toBeVisible();
      await buyBeerBtn.click();
      await expect(a.page.locator('.dialogue-box__text')).toContainText('Вот ваше сливочное пиво!');
      await waitForWallet(a.page, '145');
      await saveScreenshot(a.page, '08-desktop-butterbeer-barkeeper');
      await a.page.getByRole('button', { name: 'Закрыть', exact: true }).click();

      const purchaseKey = crypto.randomUUID();
      const results = await a.page.evaluate(async (key) => {
        const client = (window as unknown as { __hogsmeade: { realtimeClient: { requestPurchase(id: string, qty: number, k: string): Promise<{ success: boolean; ledgerEntryId: string }> } } }).__hogsmeade.realtimeClient;
        const [r1, r2] = await Promise.all([
          client.requestPurchase('butterbeer', 1, key),
          client.requestPurchase('butterbeer', 1, key),
        ]);
        return [
          { success: r1.success, ledgerEntryId: r1.ledgerEntryId },
          { success: r2.success, ledgerEntryId: r2.ledgerEntryId },
        ];
      }, purchaseKey);
      expect(results[0].success).toBe(true);
      expect(results[1].success).toBe(true);
      expect(results[0].ledgerEntryId).toBe(results[1].ledgerEntryId);
      await waitForWallet(a.page, '140');

      const economyState = await a.page.evaluate(async () => {
        const [inventory, ledger] = await Promise.all([
          fetch('/api/economy/inventory', { credentials: 'same-origin' }).then((r) => r.json()) as Promise<Array<{ itemId: string; quantity: number }>>,
          fetch('/api/economy/ledger?limit=50', { credentials: 'same-origin' }).then((r) => r.json()) as Promise<Array<{ reason: string; itemId?: string; galleonsDelta: number }>>,
        ]);
        return {
          butterbeerQty: inventory.find((i) => i.itemId === 'butterbeer')?.quantity ?? 0,
          beerPurchases: ledger.filter((l) => l.itemId === 'butterbeer' && l.galleonsDelta < 0).length,
        };
      });
      expect(economyState.butterbeerQty).toBe(2);
      expect(economyState.beerPurchases).toBe(2);

      await a.page.bringToFront();
      await a.page.getByTestId('hud-games').click();
      await a.page.getByTestId('chess-puzzle').selectOption('puzzle:back-rank-mate');
      await a.page.getByTestId('chess-join').click();

      await expect.poll(async () => {
        const s = (await getDiag(a.page)).minigame?.state;
        return s?.game === 'wizardChess' ? s.board.puzzleId : null;
      }).toBe('back-rank-mate');
      await waitForWallet(a.page, '138');
      await expect(a.page.locator('[data-square="d1"]')).toBeVisible();
      const boardGeometry = await a.page.evaluate(() => {
        const boardEl = document.querySelector('.chess-board');
        if (!boardEl) throw new Error('.chess-board not found');
        const boardRect = boardEl.getBoundingClientRect();
        const squares = Array.from(document.querySelectorAll('.chess-square')).map((el) => {
          const r = el.getBoundingClientRect();
          return {
            square: el.getAttribute('data-square') ?? '',
            width: r.width,
            height: r.height,
          };
        });
        return {
          board: { width: boardRect.width, height: boardRect.height },
          squares,
        };
      });
      expect(boardGeometry.squares, 'Wizard Chess board must contain exactly 64 squares').toHaveLength(64);
      const [firstSquare] = boardGeometry.squares;
      if (!firstSquare) throw new Error('Wizard Chess board has no squares');
      expect(
        Math.abs(boardGeometry.board.width - boardGeometry.board.height),
        `Chess board must be square: ${boardGeometry.board.width}x${boardGeometry.board.height}`,
      ).toBeLessThanOrEqual(1);
      for (const cell of boardGeometry.squares) {
        expect(cell.width, `Square ${cell.square} width must be positive`).toBeGreaterThan(10);
        expect(cell.height, `Square ${cell.square} height must be positive`).toBeGreaterThan(10);
        expect(
          Math.abs(cell.width - firstSquare.width),
          `Square ${cell.square} width ${cell.width} differs from first square width ${firstSquare.width}`,
        ).toBeLessThanOrEqual(0.5);
        expect(
          Math.abs(cell.height - firstSquare.height),
          `Square ${cell.square} height ${cell.height} differs from first square height ${firstSquare.height}`,
        ).toBeLessThanOrEqual(0.5);
        expect(
          Math.abs(cell.width - cell.height),
          `Square ${cell.square} must be square: ${cell.width}x${cell.height}`,
        ).toBeLessThanOrEqual(0.5);
      }
      await saveScreenshot(a.page, '09-desktop-minigame-chess-board');

      await a.page.locator('[data-square="d1"]').click();
      await expect(a.page.locator('[data-square="d8"]')).toHaveClass(/chess-square--target|chess-square--capture/);
      await a.page.locator('[data-square="d8"]').click();

      await expect.poll(async () => (await getDiag(a.page)).minigame?.state?.phase).toBe('finished');
      await expect(a.page.getByTestId('chess-result')).toBeVisible();
      await expect(a.page.getByTestId('chess-result')).toContainText('Мат! Задача решена');
      await waitForWallet(a.page, '138', '2');
      await saveScreenshot(a.page, '10-desktop-minigame-chess-solved');
      await a.page.getByRole('button', { name: 'Закрыть мини-игры' }).click();

      await a.page.getByTestId('hud-games').click();
      await a.page.getByRole('button', { name: '← В лобби' }).click();
      await a.page.getByTestId('snap-deck').selectOption('16');
      await a.page.getByTestId('snap-npc').click();

      await expect.poll(async () => {
        const s = (await getDiag(a.page)).minigame?.state;
        return s?.game === 'explodingSnap' && s.phase === 'active'
          ? { vsNpc: s.board.vsNpc, deckSize: s.board.deckSize }
          : null;
      }).toEqual({ vsNpc: true, deckSize: 16 });
      await waitForWallet(a.page, '135', '2');
      await saveScreenshot(a.page, '11-desktop-minigame-snap-start');

      const memory = new Map<string, string>();
      for (let step = 0; step < 90; step += 1) {
        const diag = await snapMemory(a.page, memory);
        const state = diag.minigame?.state;
        if (!state || state.phase === 'finished') break;

        const myTurn = state.turn?.playerId === diag.playerId;
        const resolving = (state.board.resolveAtMs ?? 0) > state.serverTimeMs + 150;
        if (!myTurn || resolving || (state.board.flippedIds?.length ?? 0) >= 2) {
          await a.page.waitForTimeout(220);
          continue;
        }

        const pair = pickSnapPair(state.board.cards, memory);
        if (!pair) break;

        const first = a.page.locator(`.snap-card[data-card-id="${pair[0]}"]`);
        await expect(first).toBeEnabled({ timeout: 5_000 });
        await first.click();
        await a.page.waitForTimeout(140);
        await snapMemory(a.page, memory);

        const second = a.page.locator(`.snap-card[data-card-id="${pair[1]}"]`);
        if (await second.isEnabled()) {
          await second.click();
        }
        await a.page.waitForTimeout(260);
      }

      await expect.poll(async () => (await getDiag(a.page)).minigame?.state?.phase, { timeout: 30_000 }).toBe('finished');
      await expect(a.page.getByTestId('snap-result')).toBeVisible();
      const finalDiag = await getDiag(a.page);
      const snapResult = finalDiag.minigame?.state?.result;
      expect(snapResult?.reason === 'all_pairs_matched' || snapResult?.reason === 'time_limit').toBe(true);
      expect(snapResult?.rewards.find((r) => r.playerId === finalDiag.playerId)?.tickets ?? 0).toBeGreaterThan(0);
      await saveScreenshot(a.page, '12-desktop-minigame-snap-finished');
    } finally {
      await a.context.close();
    }
  });

  test('05: Gobstones 1v1 двумя игроками через canvas drag до победы и начисления билетов', async ({ browser, consoleGuard }) => {
    const a = await openPlayer(browser, consoleGuard, { name: 'ГобА' });
    const instanceId = (await getDiag(a.page)).instance!.instanceId;
    const b = await openPlayer(browser, consoleGuard, { name: 'ГобБ', instanceId });
    try {
      await grantViaUi(a.page, 50, 0);
      await grantViaUi(b.page, 50, 0);
      const idA = (await getDiag(a.page)).playerId;
      const idB = (await getDiag(b.page)).playerId;

      const tableId = `e2e-gob-${Date.now()}`;
      for (const p of [a.page, b.page]) {
        await p.bringToFront();
        await p.getByTestId('hud-games').click();
        await p.getByTestId('gobstones-table').fill(tableId);
        await p.getByTestId('gobstones-join').click();
      }

      await expect.poll(async () => (await getDiag(a.page)).minigame?.state?.phase).toBe('active');
      await expect.poll(async () => (await getDiag(b.page)).minigame?.state?.phase).toBe('active');
      await waitForWallet(a.page, '45');
      await waitForWallet(b.page, '45');
      await saveScreenshot(a.page, '13-desktop-minigame-gobstones-pvp');

      let lastTurns = -1;
      for (let step = 0; step < 120; step += 1) {
        const diagA = await getDiag(a.page);
        const state = diagA.minigame?.state;
        if (!state || state.phase === 'finished') break;

        if (state.board.ballsMoving || !state.turn) {
          await a.page.waitForTimeout(200);
          continue;
        }

        const activeId = state.turn.playerId;
        const activePage = activeId === idA ? a.page : b.page;
        const passivePage = activeId === idA ? b.page : a.page;
        const ownBall = state.board.balls?.find((ball) => ball.ownerId === activeId);
        if (!ownBall) {
          await activePage.waitForTimeout(200);
          continue;
        }

        await activePage.bringToFront();
        const canvas = activePage.getByTestId('gobstones-canvas');
        const box = await canvas.boundingBox();
        if (!box) throw new Error('Gobstones canvas has no bounding box');

        const corners = [
          { x: 0, y: 0 },
          { x: 800, y: 0 },
          { x: 0, y: 400 },
          { x: 800, y: 400 },
        ];
        corners.sort((c1, c2) => Math.hypot(c1.x - ownBall.x, c1.y - ownBall.y) - Math.hypot(c2.x - ownBall.x, c2.y - ownBall.y));
        const pocket = corners[0];
        const len = Math.hypot(pocket.x - ownBall.x, pocket.y - ownBall.y) || 1;
        const dragDist = 220;
        const targetTableX = ownBall.x + ((pocket.x - ownBall.x) / len) * dragDist;
        const targetTableY = ownBall.y + ((pocket.y - ownBall.y) / len) * dragDist;

        const toClient = (tx: number, ty: number) => ({
          x: box.x + (tx / 800) * box.width,
          y: box.y + ((ty + 30) / 460) * box.height,
        });
        const from = toClient(ownBall.x, ownBall.y);
        const to = toClient(targetTableX, targetTableY);

        await activePage.mouse.move(from.x, from.y);
        await activePage.mouse.down();
        await activePage.mouse.move(to.x, to.y, { steps: 6 });
        await activePage.mouse.up();

        const expectedTurns = (state.board.turnsPlayed ?? lastTurns) + 1;
        try {
          await expect.poll(async () => {
            const s = (await getDiag(passivePage)).minigame?.state;
            return s?.phase === 'finished' || (s?.board.turnsPlayed ?? 0) >= expectedTurns;
          }, { timeout: 30_000 }).toBe(true);
        } catch (error) {
          const diagA = await getDiag(a.page);
          const diagB = await getDiag(b.page);
          throw new Error(`Gobstones turn ${expectedTurns} did not complete. A=${JSON.stringify({
            err: diagA.lastError,
            state: diagA.minigame?.state,
          })} B_err=${JSON.stringify(diagB.lastError)}`, { cause: error });
        }
        lastTurns = expectedTurns;
      }

      await expect.poll(async () => (await getDiag(a.page)).minigame?.state?.phase, { timeout: 15_000 }).toBe('finished');
      await expect.poll(async () => (await getDiag(b.page)).minigame?.state?.phase, { timeout: 15_000 }).toBe('finished');

      const finalA = await getDiag(a.page);
      const finalB = await getDiag(b.page);
      const result = finalA.minigame?.state?.result;
      expect(result).toBeTruthy();
      const winnerId = result!.winnerId!;
      expect([idA, idB]).toContain(winnerId);
      expect(result!.rewards.find((r) => r.playerId === winnerId)?.tickets).toBe(3);
      const loserId = winnerId === idA ? idB : idA;
      expect(result!.rewards.find((r) => r.playerId === loserId)?.tickets).toBe(1);

      const winnerPage = winnerId === idA ? a.page : b.page;
      const loserPage = winnerId === idA ? b.page : a.page;
      await waitForWallet(winnerPage, '45', '3');
      await waitForWallet(loserPage, '45', '1');
      await winnerPage.bringToFront();
      await saveScreenshot(winnerPage, '14-desktop-minigame-gobstones-finished');
    } finally {
      await a.context.close();
      await b.context.close();
    }
  });
});
