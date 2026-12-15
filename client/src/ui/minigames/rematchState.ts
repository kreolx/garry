import { MiniGameKind } from '../../generated/game';
import { MiniGameResultDto, MiniGameStateDto } from './types';

const WAITING_CANCEL_REASONS = new Set([
  'cancelled',
  'canceled',
  'left',
  'player_left',
  'waiting_cancelled',
  'lobby_closed',
  'opponent_left',
  'rematch_expired',
]);

export function isWaitingCancelReason(reason: string | undefined | null): boolean {
  return Boolean(reason && WAITING_CANCEL_REASONS.has(reason));
}

export function getResultRewardTickets(result: MiniGameResultDto | null | undefined, you: string): number {
  if (!result || result.isRematch) return 0;
  return result.rewards.find((grant) => grant.playerId === you)?.tickets ?? 0;
}

export function formatRewardLabel(result: MiniGameResultDto | null | undefined, you: string): string {
  if (result?.isRematch) return 'Реванш без награды (+0 билетов)';
  const tickets = getResultRewardTickets(result, you);
  return `Награда: +${tickets} билетов`;
}

export type RematchPhase = 'none' | 'offer' | 'offered-by-me' | 'incoming-offer' | 'retry-solo';

export interface RematchViewModel {
  phase: RematchPhase;
  isRematch: boolean;
  isPvp: boolean;
  isFinished: boolean;
  actionLabel: string;
  statusText: string;
}

export function getRematchViewModel(
  state: MiniGameStateDto | null,
  you: string,
  gameKind: MiniGameKind,
  localOfferedMatchId = '',
): RematchViewModel {
  if (!state || state.phase !== 'finished') {
    return {
      phase: 'none',
      isRematch: Boolean(state?.isRematch),
      isPvp: false,
      isFinished: false,
      actionLabel: '',
      statusText: '',
    };
  }

  const board = (state.board ?? {}) as { vsNpc?: boolean; isRematch?: boolean; rematch?: MiniGameStateDto['rematch'] };
  const isRematch = Boolean(state.isRematch ?? board.isRematch ?? state.result?.isRematch);
  const humans = state.players.filter((p) => p.kind === 'human');
  const isPvp = gameKind !== MiniGameKind.WIZARD_CHESS && !board.vsNpc && humans.length >= 2;
  const meta = state.rematch ?? board.rematch ?? null;
  const requestedBy = meta?.requestedBy ?? meta?.offeredBy ?? '';
  const status = meta?.status ?? '';

  if (!isPvp) {
    return {
      phase: 'retry-solo',
      isRematch,
      isPvp: false,
      isFinished: true,
      actionLabel: gameKind === MiniGameKind.WIZARD_CHESS ? '🔄 Новая задача (без взноса)' : '🔄 Реванш с NPC (без награды)',
      statusText: isRematch ? 'Повторная игра не приносит билетов.' : 'Повторная игра бесплатна; награды за реванш не начисляются.',
    };
  }

  const opponent = humans.find((p) => p.id !== you);
  const opponentName = opponent?.name ?? 'Соперник';
  const offeredByMe = requestedBy === you
    || (!requestedBy && localOfferedMatchId === state.matchId && status !== 'opponent_offered');
  const offeredByOpponent = (Boolean(requestedBy) && requestedBy !== you) || status === 'opponent_offered';

  if (offeredByOpponent && !offeredByMe) {
    return {
      phase: 'incoming-offer',
      isRematch,
      isPvp: true,
      isFinished: true,
      actionLabel: '✅ Принять реванш (без награды)',
      statusText: `${opponentName} предлагает реванш. Взнос не списывается, билеты не начисляются.`,
    };
  }

  if (offeredByMe) {
    return {
      phase: 'offered-by-me',
      isRematch,
      isPvp: true,
      isFinished: true,
      actionLabel: '⏳ Ожидание принятия соперником…',
      statusText: `Вы предложили реванш. Матч начнётся, когда ${opponentName} тоже нажмёт «Реванш / принять». Награда: 0 билетов.`,
    };
  }

  return {
    phase: 'offer',
    isRematch,
    isPvp: true,
    isFinished: true,
    actionLabel: '🔄 Реванш / принять (без награды)',
    statusText: 'Для реванша нужно согласие обоих игроков. Взнос не списывается, билеты не начисляются.',
  };
}
