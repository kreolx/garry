import { beforeEach, describe, expect, it, vi } from 'vitest';
import { DuelChallenge, DuelEvent, DuelEventKind, DuelLeaderboard } from '../generated/game';
import { WorldStore } from './worldStore';

function challenge(overrides: Partial<DuelChallenge> = {}): DuelChallenge {
  return DuelChallenge.create({
    challengeId: 'duelch-1',
    challengerPlayerId: 'player-1',
    challengerDisplayName: 'Гарри Поттер',
    expiresAtUnixMs: 1_800_000_000_000n,
    ...overrides,
  });
}

function duelEvent(kind: DuelEventKind, overrides: Partial<DuelEvent> = {}): DuelEvent {
  return DuelEvent.create({
    kind,
    duelId: 'duel-1',
    opponentPlayerId: 'player-2',
    opponentDisplayName: 'Драко Малфой',
    ...overrides,
  });
}

describe('duel state in WorldStore', () => {
  let store: WorldStore;

  beforeEach(() => {
    store = new WorldStore();
  });

  it('starts with empty duel state', () => {
    expect(store.duelChallenge).toBeNull();
    expect(store.activeDuel).toBeNull();
    expect(store.duelLeaderboard).toBeNull();
    expect(store.lastDuelEvent).toBeNull();
  });

  it('stores and emits incoming duel challenge until it is cleared', () => {
    const listener = vi.fn();
    const unsubscribe = store.on('duel-challenge', listener);
    const incoming = challenge();

    store.setDuelChallenge(incoming);

    expect(store.duelChallenge).toBe(incoming);
    expect(listener).toHaveBeenCalledTimes(1);
    expect(listener).toHaveBeenLastCalledWith(incoming);

    store.setDuelChallenge(null);

    expect(store.duelChallenge).toBeNull();
    expect(listener).toHaveBeenCalledTimes(2);
    expect(listener).toHaveBeenLastCalledWith(null);

    unsubscribe();
    store.setDuelChallenge(incoming);
    expect(listener).toHaveBeenCalledTimes(2);
  });

  it('starts active duel on STARTED, clears pending challenge and emits events', () => {
    store.setDuelChallenge(challenge());
    const challengeListener = vi.fn();
    const stateListener = vi.fn();
    const eventListener = vi.fn();
    store.on('duel-challenge', challengeListener);
    store.on('duel-state', stateListener);
    store.on('duel-event', eventListener);

    const started = duelEvent(DuelEventKind.STARTED);
    store.applyDuelEvent(started);

    const expectedActive = {
      duelId: 'duel-1',
      opponentPlayerId: 'player-2',
      opponentDisplayName: 'Драко Малфой',
    };
    expect(store.duelChallenge).toBeNull();
    expect(store.activeDuel).toEqual(expectedActive);
    expect(store.lastDuelEvent).toBe(started);
    expect(challengeListener).toHaveBeenCalledTimes(1);
    expect(challengeListener).toHaveBeenCalledWith(null);
    expect(stateListener).toHaveBeenCalledTimes(1);
    expect(stateListener).toHaveBeenCalledWith(expectedActive);
    expect(eventListener).toHaveBeenCalledTimes(1);
    expect(eventListener).toHaveBeenCalledWith(started);
  });

  it('sets and replaces active duel via setActiveDuel and emits duel-state', () => {
    const stateListener = vi.fn();
    store.on('duel-state', stateListener);
    const active = { duelId: 'duel-1', opponentPlayerId: 'player-2', opponentDisplayName: 'Драко Малфой' };

    store.setActiveDuel(active);
    expect(store.activeDuel).toEqual(active);
    expect(stateListener).toHaveBeenLastCalledWith(active);

    store.setActiveDuel(null);
    expect(store.activeDuel).toBeNull();
    expect(stateListener).toHaveBeenLastCalledWith(null);
    expect(stateListener).toHaveBeenCalledTimes(2);
  });

  it('clears matching active duel on ENDED and stores result event', () => {
    store.applyDuelEvent(duelEvent(DuelEventKind.STARTED));
    const stateListener = vi.fn();
    const eventListener = vi.fn();
    store.on('duel-state', stateListener);
    store.on('duel-event', eventListener);

    const ended = duelEvent(DuelEventKind.ENDED, {
      winnerPlayerId: 'player-1',
      winnerDisplayName: 'Гарри Поттер',
      loserPlayerId: 'player-2',
      loserDisplayName: 'Драко Малфой',
      galleonsReward: 5n,
      ratingDelta: 25,
      yourRating: 1025,
      message: 'Победа в дуэли!',
    });
    store.applyDuelEvent(ended);

    expect(store.activeDuel).toBeNull();
    expect(store.lastDuelEvent).toBe(ended);
    expect(stateListener).toHaveBeenCalledTimes(1);
    expect(stateListener).toHaveBeenCalledWith(null);
    expect(eventListener).toHaveBeenCalledTimes(1);
    expect(eventListener).toHaveBeenCalledWith(ended);
  });

  it.each([
    { kind: DuelEventKind.ENDED, name: 'ENDED' },
    { kind: DuelEventKind.DECLINED, name: 'DECLINED' },
    { kind: DuelEventKind.CANCELLED, name: 'CANCELLED' },
    { kind: DuelEventKind.EXPIRED, name: 'EXPIRED' },
  ])('keeps current active duel when $name arrives for a different duelId', ({ kind }) => {
    store.applyDuelEvent(duelEvent(DuelEventKind.STARTED, { duelId: 'duel-current' }));
    const stateListener = vi.fn();
    const eventListener = vi.fn();
    store.on('duel-state', stateListener);
    store.on('duel-event', eventListener);

    const stale = duelEvent(kind, { duelId: 'duel-stale' });
    store.applyDuelEvent(stale);

    expect(store.activeDuel).toEqual({
      duelId: 'duel-current',
      opponentPlayerId: 'player-2',
      opponentDisplayName: 'Драко Малфой',
    });
    expect(store.lastDuelEvent).toBe(stale);
    expect(stateListener).not.toHaveBeenCalled();
    expect(eventListener).toHaveBeenCalledWith(stale);
  });

  it.each([
    { kind: DuelEventKind.DECLINED, name: 'DECLINED' },
    { kind: DuelEventKind.CANCELLED, name: 'CANCELLED' },
    { kind: DuelEventKind.EXPIRED, name: 'EXPIRED' },
  ])('clears matching active duel and pending challenge on $name', ({ kind }) => {
    store.setDuelChallenge(challenge());
    store.applyDuelEvent(duelEvent(DuelEventKind.STARTED));
    // Re-create a pending challenge to verify terminal events also dismiss stale prompts.
    store.setDuelChallenge(challenge({ challengeId: 'duelch-stale' }));
    const challengeListener = vi.fn();
    const stateListener = vi.fn();
    const eventListener = vi.fn();
    store.on('duel-challenge', challengeListener);
    store.on('duel-state', stateListener);
    store.on('duel-event', eventListener);

    const terminal = duelEvent(kind, { message: 'Дуэль завершена без боя.' });
    store.applyDuelEvent(terminal);

    expect(store.activeDuel).toBeNull();
    expect(store.duelChallenge).toBeNull();
    expect(store.lastDuelEvent).toBe(terminal);
    expect(stateListener).toHaveBeenCalledTimes(1);
    expect(stateListener).toHaveBeenCalledWith(null);
    expect(challengeListener).toHaveBeenCalledTimes(1);
    expect(challengeListener).toHaveBeenCalledWith(null);
    expect(eventListener).toHaveBeenCalledTimes(1);
    expect(eventListener).toHaveBeenCalledWith(terminal);
  });

  it('clears pending challenge on DECLINED/EXPIRED even when no active duel exists', () => {
    store.setDuelChallenge(challenge());
    const stateListener = vi.fn();
    store.on('duel-state', stateListener);

    store.applyDuelEvent(duelEvent(DuelEventKind.DECLINED));

    expect(store.duelChallenge).toBeNull();
    expect(store.activeDuel).toBeNull();
    expect(stateListener).not.toHaveBeenCalled();
  });

  it('stores and emits duel leaderboard with top and self entries', () => {
    const listener = vi.fn();
    const unsubscribe = store.on('duel-leaderboard', listener);
    const leaderboard = DuelLeaderboard.create({
      top: [
        { playerId: 'player-1', displayName: 'Гарри Поттер', rating: 1025, wins: 1, losses: 0, rank: 1 },
        { playerId: 'player-2', displayName: 'Драко Малфой', rating: 1000, wins: 0, losses: 1, rank: 2 },
      ],
      self: { playerId: 'player-2', displayName: 'Драко Малфой', rating: 1000, wins: 0, losses: 1, rank: 2 },
    });

    store.setDuelLeaderboard(leaderboard);

    expect(store.duelLeaderboard).toBe(leaderboard);
    expect(store.duelLeaderboard?.top).toHaveLength(2);
    expect(store.duelLeaderboard?.self?.rating).toBe(1000);
    expect(listener).toHaveBeenCalledTimes(1);
    expect(listener).toHaveBeenCalledWith(leaderboard);

    unsubscribe();
    store.setDuelLeaderboard(DuelLeaderboard.create({ top: [] }));
    expect(listener).toHaveBeenCalledTimes(1);
  });
});
