import { describe, expect, it } from 'vitest';
import { isWaitingCancelReason } from './rematchState';
import { reasonText } from './types';

describe('reasonText', () => {
  it('translates the forfeit and rematch-expiry reasons', () => {
    expect(reasonText('forfeit')).toBe('Игрок сдался');
    expect(reasonText('rematch_expired')).toBe('Время ожидания реванша истекло');
  });

  it('translates the Gobstones game end reasons', () => {
    expect(reasonText('opponent_cleared')).toBe('Выбиты все шары соперника');
    expect(reasonText('mutual_clear')).toBe('Одновременно выбиты все шары');
    expect(reasonText('turn_limit')).toBe('Закончились ходы — результат по очкам');
    expect(reasonText('turn_timeout_forfeit')).toBe('Превышен лимит таймаутов хода');
    expect(reasonText('disconnect_forfeit')).toBe('Игрок не вернулся вовремя');
    expect(reasonText('both_disconnected')).toBe('Оба игрока отключились');
  });

  it('keeps translating known game reasons', () => {
    expect(reasonText('puzzle_solved')).toBe('Задача решена — мат!');
    expect(reasonText('cancelled')).toBe('Ожидание матча отменено');
    expect(reasonText('lobby_closed')).toBe('Ожидание матча отменено');
  });

  it('falls back to a generic Russian label instead of a raw reason code', () => {
    expect(reasonText('some_future_reason')).toBe('Матч завершён');
    expect(reasonText('custom_english_code')).not.toContain('custom_english_code');
  });
});

describe('isWaitingCancelReason', () => {
  it('recognizes waiting-lobby cancellation reasons including rematch expiry', () => {
    expect(isWaitingCancelReason('cancelled')).toBe(true);
    expect(isWaitingCancelReason('rematch_expired')).toBe(true);
    expect(isWaitingCancelReason('forfeit')).toBe(false);
    expect(isWaitingCancelReason('opponent_cleared')).toBe(false);
    expect(isWaitingCancelReason(undefined)).toBe(false);
    expect(isWaitingCancelReason(null)).toBe(false);
  });
});
