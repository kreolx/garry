import { test, expect, openPlayer, getDiag, walkTo, saveScreenshot } from './helpers';

test.describe('Дуэли: вызов, отклонение, принятие и мировой рейтинг', () => {
  test('два игрока рядом: вызов на дуэль, отказ, повторный вызов, принятие и таблица лидеров', async ({ browser, consoleGuard }) => {
    const a = await openPlayer(browser, consoleGuard, { name: 'ДуэлянтА' });
    const instanceId = (await getDiag(a.page)).instance!.instanceId;
    const b = await openPlayer(browser, consoleGuard, { name: 'ДуэлянтБ', instanceId });
    try {
      const diagA0 = await getDiag(a.page);
      const diagB0 = await getDiag(b.page);
      expect(diagA0.status).toBe('connected');
      expect(diagB0.status).toBe('connected');
      expect(diagA0.playerId).not.toBe(diagB0.playerId);
      expect(diagB0.instance?.instanceId).toBe(instanceId);

      await expect.poll(async () => (await getDiag(a.page)).latestPlayers.some((p) => p.playerId === diagB0.playerId)).toBe(true);
      await expect.poll(async () => (await getDiag(b.page)).latestPlayers.some((p) => p.playerId === diagA0.playerId)).toBe(true);

      // Игроки появляются в одной точке спавна района; если снапшоты развели их дальше,
      // подводим A вплотную к B в пределах радиуса взаимодействия.
      const peerOnA = (await getDiag(a.page)).latestPlayers.find((p) => p.playerId === diagB0.playerId)!;
      const selfA = (await getDiag(a.page)).self.predictedPosition;
      if (Math.hypot(peerOnA.x - selfA.x, peerOnA.y - selfA.y) > 32) {
        await walkTo(a.page, { x: peerOnA.x + 24, y: peerOnA.y }, 'direct', 8);
      }

      await a.page.bringToFront();
      await expect.poll(async () => {
        const target = (await getDiag(a.page)).interactionTarget;
        return target?.type === 'player' && target.id === diagB0.playerId ? target.label : null;
      }).toBe(`Вызвать на дуэль: ${diagB0.displayName}`);
      const promptA = a.page.getByTestId('hud-prompt');
      await expect(promptA).toBeVisible();
      await expect(promptA).toContainText('Вызвать на дуэль');
      await saveScreenshot(a.page, 'duel-01-challenge-prompt');

      // 1) Первый вызов: B отклоняет, A получает уведомление, дуэль не начинается.
      await a.page.keyboard.press('e');
      await expect(b.page.getByTestId('duel-challenge')).toBeVisible();
      await expect(b.page.getByTestId('duel-challenge')).toContainText(`${diagA0.displayName} вызывает вас на дуэль!`);
      await expect.poll(async () => (await getDiag(b.page)).duel?.challenge?.challengerPlayerId).toBe(diagA0.playerId);
      await saveScreenshot(b.page, 'duel-02-incoming-challenge');

      await b.page.bringToFront();
      await b.page.getByTestId('duel-decline').click();
      await expect(b.page.getByTestId('duel-challenge')).toBeHidden();
      await expect.poll(async () => (await getDiag(b.page)).duel?.challenge).toBeNull();
      await expect(a.page.getByTestId('toast').filter({ hasText: /отклонил вызов на дуэль/i })).toBeVisible();
      expect((await getDiag(a.page)).duel?.active).toBeNull();
      expect((await getDiag(b.page)).duel?.active).toBeNull();

      // 2) Повторный вызов: B принимает, у обоих появляется баннер активной дуэли с HP.
      await a.page.bringToFront();
      await expect.poll(async () => {
        const target = (await getDiag(a.page)).interactionTarget;
        return target?.type === 'player' && target.id === diagB0.playerId ? target.id : null;
      }).toBe(diagB0.playerId);
      await a.page.keyboard.press('e');

      await expect(b.page.getByTestId('duel-challenge')).toBeVisible();
      await b.page.bringToFront();
      await b.page.getByTestId('duel-accept').click();
      await expect(b.page.getByTestId('duel-challenge')).toBeHidden();

      await expect.poll(async () => (await getDiag(a.page)).duel?.active?.opponentPlayerId).toBe(diagB0.playerId);
      await expect.poll(async () => (await getDiag(b.page)).duel?.active?.opponentPlayerId).toBe(diagA0.playerId);
      await expect(a.page.getByTestId('duel-banner')).toBeVisible();
      await expect(b.page.getByTestId('duel-banner')).toBeVisible();
      await expect(a.page.getByTestId('duel-health')).toContainText('Вы: ❤');
      await expect(a.page.getByTestId('duel-health')).toContainText(diagB0.displayName);
      await expect(b.page.getByTestId('duel-health')).toContainText(diagA0.displayName);
      await saveScreenshot(b.page, 'duel-03-active-banner');

      // 3) Мировой рейтинг дуэлянтов открывается из меню HUD у обоих игроков.
      for (const [player, expectedSelfId] of [[a, diagA0.playerId], [b, diagB0.playerId]] as const) {
        await player.page.bringToFront();
        await player.page.getByTestId('hud-menu').click();
        await player.page.getByTestId('menu-leaderboard').click();

        await expect(player.page.getByRole('dialog', { name: 'Мировой рейтинг дуэлянтов' })).toBeVisible();
        await expect(player.page.getByTestId('duel-leaderboard')).toBeVisible();
        await expect(player.page.getByTestId('duel-rank-1')).toBeVisible();
        await expect(player.page.getByTestId('duel-self-rating')).toBeVisible();
        await expect(player.page.getByTestId('duel-self-rating')).toContainText('Ваше место: #');
        await expect.poll(async () => (await getDiag(player.page)).duel?.leaderboard?.self?.playerId).toBe(expectedSelfId);
        await saveScreenshot(player.page, player === a ? 'duel-04-leaderboard-a' : 'duel-05-leaderboard-b');

        await player.page.getByTestId('duel-leaderboard-close').click();
        await expect(player.page.getByTestId('duel-leaderboard')).toBeHidden();
      }

      expect((await getDiag(a.page)).lastError).toBeNull();
      expect((await getDiag(b.page)).lastError).toBeNull();
    } finally {
      await a.context.close();
      await b.context.close();
    }
  });
});
