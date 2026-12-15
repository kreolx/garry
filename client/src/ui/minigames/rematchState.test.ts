import { describe, expect, it } from 'vitest';
import { MiniGameKind } from '../../generated/game';
import { formatRewardLabel, getRematchViewModel, getResultRewardTickets, isWaitingCancelReason } from './rematchState';
import { MiniGameStateDto } from './types';

function finishedState(overrides: Partial<MiniGameStateDto> = {}): MiniGameStateDto {
  return {
    v: 1,
    game: 'gobstones',
    matchId: 'mg-1',
    phase: 'finished',
    you: 'p1',
    lastSeq: 3,
    serverTimeMs: 1_000,
    players: [
      { id: 'p1', name: 'Alice', kind: 'human', connected: true, score: 3 },
      { id: 'p2', name: 'Bob', kind: 'human', connected: true, score: 1 },
    ],
    board: {},
    result: {
      reason: 'opponent_cleared',
      winnerId: 'p1',
      isDraw: false,
      scores: { p1: 3, p2: 1 },
      durationMs: 10_000,
      completedAtMs: 2_000,
      isRematch: false,
      rewardIdempotencyKey: 'minigame:mg-1:reward',
      rewards: [
        { playerId: 'p1', tickets: 3, kind: 'winner' },
        { playerId: 'p2', tickets: 1, kind: 'participant' },
      ],
    },
    ...overrides,
  };
}

describe('rematchState helpers', () => {
  it('returns 0 tickets for rematches and never promises rematch rewards', () => {
    const first = finishedState();
    expect(getResultRewardTickets(first.result, 'p1')).toBe(3);
    expect(getResultRewardTickets(first.result, 'p2')).toBe(1);

    const rematch = finishedState({
      isRematch: true,
      result: { ...first.result!, isRematch: true },
    });
    expect(getResultRewardTickets(rematch.result, 'p1')).toBe(0);
    expect(formatRewardLabel(rematch.result, 'p1')).toContain('+0');
  });

  it('models PvP offer, incoming offer and waiting-for-opponent states', () => {
    expect(getRematchViewModel(finishedState(), 'p1', MiniGameKind.GOBSTONES).phase).toBe('offer');
    expect(getRematchViewModel(finishedState(), 'p1', MiniGameKind.GOBSTONES, 'mg-1').phase).toBe('offered-by-me');

    const incoming = finishedState({ rematch: { requestedBy: 'p2', status: 'pending' } });
    const vm = getRematchViewModel(incoming, 'p1', MiniGameKind.GOBSTONES);
    expect(vm.phase).toBe('incoming-offer');
    expect(vm.actionLabel).toContain('Принять реванш');
    expect(vm.statusText).toContain('Bob');
  });

  it('treats solo chess and NPC snap as immediate free retry without PvP wait', () => {
    expect(getRematchViewModel(finishedState({ game: 'wizardChess' }), 'p1', MiniGameKind.WIZARD_CHESS).phase).toBe('retry-solo');
    expect(getRematchViewModel(finishedState({ game: 'explodingSnap', board: { vsNpc: true } }), 'p1', MiniGameKind.EXPLODING_SNAP).phase).toBe('retry-solo');
  });

  it('recognizes waiting cancellation reasons', () => {
    expect(isWaitingCancelReason('cancelled')).toBe(true);
    expect(isWaitingCancelReason('waiting_cancelled')).toBe(true);
    expect(isWaitingCancelReason('opponent_cleared')).toBe(false);
  });
});
