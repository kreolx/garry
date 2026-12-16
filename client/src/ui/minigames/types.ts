import { MiniGameKind } from '../../generated/game';

export interface MiniGamePlayerDto {
  id: string;
  name: string;
  kind: 'human' | 'npc';
  connected: boolean;
  score: number;
}

export interface MiniGameTurnDto {
  playerId: string;
  number: number;
  deadlineMs?: number;
  remainingMs?: number;
}

export interface MiniGameRewardDto {
  playerId: string;
  tickets: number;
  kind: string;
}

export interface MiniGameResultDto {
  reason: string;
  winnerId?: string | null;
  isDraw: boolean;
  scores: Record<string, number>;
  durationMs: number;
  completedAtMs: number;
  isRematch: boolean;
  rewardIdempotencyKey: string;
  rewards: MiniGameRewardDto[];
}

export interface MiniGameRematchMetaDto {
  requestedBy?: string;
  offeredBy?: string;
  acceptedBy?: string[];
  status?: string;
}

export interface MiniGameStateDto<TBoard = unknown> {
  v: number;
  game: 'gobstones' | 'explodingSnap' | 'wizardChess';
  matchId: string;
  phase: 'waiting' | 'active' | 'finished' | 'cancelled';
  you?: string;
  lastSeq: number;
  serverTimeMs: number;
  players: MiniGamePlayerDto[];
  turn?: MiniGameTurnDto | null;
  board: TBoard;
  result?: MiniGameResultDto | null;
  isRematch?: boolean;
  rematch?: MiniGameRematchMetaDto | null;
}

export interface GobstonesBallDto {
  id: string;
  ownerId: string;
  x: number;
  y: number;
  vx: number;
  vy: number;
  moving: boolean;
}

export interface GobstonesRemovedBallDto {
  id: string;
  ownerId: string;
  creditedPlayerId?: string;
  turnNumber: number;
}

export interface GobstonesBoardDto {
  width: number;
  height: number;
  ballRadius: number;
  pocketRadius: number;
  minShotSpeed: number;
  maxShotSpeed: number;
  maxTurns: number;
  turnsPlayed: number;
  ballsMoving: boolean;
  balls: GobstonesBallDto[];
  removedBalls: GobstonesRemovedBallDto[];
  timeouts: Record<string, number>;
}

export interface SnapCardDto {
  id: string;
  index: number;
  state: 'hidden' | 'revealed' | 'matched';
  face?: string;
  matchedBy?: string;
}

export interface SnapBoardDto {
  deckSize: number;
  pairsTotal: number;
  pairsMatched: number;
  vsNpc: boolean;
  endsAtMs?: number;
  overallRemainingMs?: number;
  cards: SnapCardDto[];
  flippedIds: string[];
  resolveAtMs?: number;
}

export interface ChessPieceDto {
  id: string;
  type: 'king' | 'queen' | 'rook' | 'bishop' | 'knight' | 'pawn';
  color: 'white' | 'black';
  square: string;
}

export interface ChessHistoryDto {
  from: string;
  to: string;
  color: 'white' | 'black';
  uci: string;
}

export interface ChessBoardDto {
  puzzleId: string;
  title: string;
  description: string;
  playerColor: 'white' | 'black';
  orientation: 'white' | 'black';
  maxMoves: number;
  movesUsed: number;
  wrongAttempts: number;
  maxWrongAttempts: number;
  deadlineMs?: number;
  remainingMs?: number;
  paused: boolean;
  pieces: ChessPieceDto[];
  history: ChessHistoryDto[];
  inCheck: boolean;
  status: string;
}

export interface MinigameViewHandle {
  update(state: MiniGameStateDto, receivedAtMs: number): void;
  tick(nowMs: number): void;
  destroy(): void;
}

export interface MinigameViewDeps {
  matchId: string;
  you: string;
  sendCommand: (command: Record<string, unknown>) => boolean;
  playSound: (name: 'ui' | 'error' | 'flip' | 'explode' | 'chess' | 'win' | 'lose' | 'throw' | 'impact' | 'purchase' | 'gobstone') => void;
  requestRematch: () => void;
  onExit: () => void;
}

export const MINI_GAME_META: Record<number, { title: string; icon: string; fee: number; reward: string; description: string }> = {
  [MiniGameKind.GOBSTONES]: {
    title: 'Гобстоуны',
    icon: '🪄',
    fee: 5,
    reward: 'Победа: 3 билета · Участие: 1 билет',
    description: 'Дуэль 1 на 1 на столе 800×400. Загоните шары соперника в угловые лунки. У вас 3 шара и 30 ходов; второй просроченный ход — поражение.',
  },
  [MiniGameKind.EXPLODING_SNAP]: {
    title: 'Взрывающаяся шашка',
    icon: '🃏',
    fee: 3,
    reward: 'Победа: 3 билета · Участие: 1 билет',
    description: 'Найдите все пары за 90 секунд. Обычная пара даёт +1 очко и дополнительный ход, взрывная — минус 2 очка. Доступны PvP и соло против NPC.',
  },
  [MiniGameKind.WIZARD_CHESS]: {
    title: 'Шахматы волшебников',
    icon: '♞',
    fee: 2,
    reward: 'Решённая задача: 2 билета',
    description: 'Тактические задачи с нотацией UCI: поставьте мат за ограниченное число ходов. Легальный, но не решающий ход считается ошибкой (максимум 3).',
  },
};

export function reasonText(reason: string): string {
  switch (reason) {
    case 'opponent_cleared': return 'Выбиты все шары соперника';
    case 'mutual_clear': return 'Одновременно выбиты все шары';
    case 'turn_limit': return 'Закончились ходы — результат по очкам';
    case 'turn_timeout_forfeit': return 'Превышен лимит таймаутов хода';
    case 'disconnect_forfeit': return 'Игрок не вернулся вовремя';
    case 'both_disconnected': return 'Оба игрока отключились';
    case 'all_pairs_matched': return 'Все пары найдены';
    case 'time_limit': return 'Время вышло';
    case 'puzzle_solved': return 'Задача решена — мат!';
    case 'puzzle_timeout': return 'Время на задачу истекло';
    case 'wrong_move_limit': return 'Исчерпаны попытки (3 ошибки)';
    case 'disconnect_abandoned': return 'Задача прервана из-за долгого отключения';
    case 'forfeit': return 'Игрок сдался';
    case 'rematch_expired': return 'Время ожидания реванша истекло';
    case 'cancelled':
    case 'canceled':
    case 'waiting_cancelled':
    case 'lobby_closed': return 'Ожидание матча отменено';
    case 'left':
    case 'player_left': return 'Игрок покинул лобби';
    default: return 'Матч завершён';
  }
}
