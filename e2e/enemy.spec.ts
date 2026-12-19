import { test, expect, openPlayer, getDiag } from './helpers';

test('на месте появления игрока нет проверочной линейки врагов', async ({ browser, consoleGuard }) => {
  const player = await openPlayer(browser, consoleGuard, { name: 'Следопыт' });
  try {
    const diag = await getDiag(player.page);
    expect(diag.enemies).toEqual([]);
  } finally {
    await player.context.close();
  }
});
