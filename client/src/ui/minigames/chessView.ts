import { ChessBoardDto, ChessPieceDto, MiniGameStateDto, MinigameViewDeps, MinigameViewHandle, reasonText } from './types';
import { formatRewardLabel } from './rematchState';
import { button, clear, el, formatDuration } from '../dom';

const GLYPHS: Record<string, Record<string, string>> = {
  white: { king: '♔', queen: '♕', rook: '♖', bishop: '♗', knight: '♘', pawn: '♙' },
  black: { king: '♚', queen: '♛', rook: '♜', bishop: '♝', knight: '♞', pawn: '♟' },
};

const FILES = ['a', 'b', 'c', 'd', 'e', 'f', 'g', 'h'];

export class ChessView implements MinigameViewHandle {
  private readonly deps: MinigameViewDeps;
  private readonly root: HTMLElement;
  private readonly boardEl: HTMLElement;
  private readonly promoSlot: HTMLElement;
  private readonly sideEl: HTMLElement;
  private readonly statusBar: HTMLElement;
  private readonly timerPill: HTMLElement;
  private readonly resultPanel: HTMLElement;

  private state: MiniGameStateDto<ChessBoardDto> | null = null;
  private receivedAtMs = 0;
  private selectedSquare = '';
  private targets = new Set<string>();
  private pendingPromotion: { from: string; to: string } | null = null;
  private lastResultReason = '';

  constructor(container: HTMLElement, deps: MinigameViewDeps) {
    this.deps = deps;
    this.root = el('div', 'arena-layout');
    const top = el('div', 'arena-topbar');
    this.statusBar = el('div', 'chip', 'Загрузка задачи…');
    this.statusBar.dataset.testid = 'chess-status';
    this.timerPill = el('div', 'timer-pill', '1:00');
    top.append(this.statusBar, this.timerPill);

    const layout = el('div', 'chess-layout');
    const boardCol = el('div');
    this.boardEl = el('div', 'chess-board');
    this.boardEl.setAttribute('role', 'grid');
    this.boardEl.setAttribute('aria-label', 'Шахматная доска 8 на 8');
    this.promoSlot = el('div');
    boardCol.append(this.boardEl, this.promoSlot);
    this.sideEl = el('div', 'list');
    layout.append(boardCol, this.sideEl);

    this.resultPanel = el('div', 'result-panel');
    this.resultPanel.dataset.testid = 'chess-result';
    this.resultPanel.hidden = true;

    this.root.append(top, layout, this.resultPanel);
    container.append(this.root);
  }

  update(raw: MiniGameStateDto, receivedAtMs: number): void {
    if (raw.game !== 'wizardChess' || !raw.board || !Array.isArray((raw.board as ChessBoardDto).pieces)) return;
    const state = raw as MiniGameStateDto<ChessBoardDto>;
    const prevHistoryLen = this.state?.board.history.length ?? 0;
    const prevWrong = this.state?.board.wrongAttempts ?? 0;
    this.state = state;
    this.receivedAtMs = receivedAtMs;
    const board = state.board;

    if (board.history.length > prevHistoryLen) this.deps.playSound('chess');
    if (board.wrongAttempts > prevWrong) {
      this.deps.playSound('error');
      this.selectedSquare = '';
      this.targets.clear();
    }
    if (this.selectedSquare && !board.pieces.some((p) => p.square === this.selectedSquare)) {
      this.selectedSquare = '';
      this.targets.clear();
    }

    this.renderBoard();
    this.renderSidebar();
    this.renderStatus();

    if (state.result && state.result.reason !== this.lastResultReason) {
      this.lastResultReason = state.result.reason;
      this.deps.playSound(state.result.winnerId === this.deps.you ? 'win' : 'lose');
    }
  }

  tick(nowMs: number): void {
    const state = this.state;
    if (!state) return;
    const board = state.board;
    if (state.phase === 'active' && !board.paused && board.deadlineMs) {
      const remain = board.deadlineMs - (state.serverTimeMs + Math.max(0, nowMs - this.receivedAtMs));
      this.timerPill.textContent = formatDuration(remain);
      this.timerPill.classList.toggle('timer-pill--urgent', remain < 10_000);
    } else {
      this.timerPill.textContent = formatDuration(board.remainingMs ?? 0);
      this.timerPill.classList.remove('timer-pill--urgent');
    }
  }

  destroy(): void {
    this.root.remove();
  }

  private renderBoard(): void {
    const state = this.state;
    if (!state) return;
    const board = state.board;
    const black = board.orientation === 'black';
    const files = black ? [...FILES].reverse() : FILES;
    const ranks = black ? [1, 2, 3, 4, 5, 6, 7, 8] : [8, 7, 6, 5, 4, 3, 2, 1];

    clear(this.boardEl);
    const kingInCheck = board.inCheck
      ? board.pieces.find((p) => p.type === 'king' && (board.status === 'puzzle_solved' ? p.color !== board.playerColor : p.color === board.playerColor))?.square
      : '';

    for (let r = 0; r < 8; r += 1) {
      for (let f = 0; f < 8; f += 1) {
        const file = files[f];
        const rank = ranks[r];
        const square = `${file}${rank}`;
        const isLight = (FILES.indexOf(file) + rank) % 2 === 1;
        const cell = el('button', `chess-square ${isLight ? 'chess-square--light' : 'chess-square--dark'}`) as HTMLButtonElement;
        cell.type = 'button';
        cell.setAttribute('role', 'gridcell');
        cell.setAttribute('aria-label', `Клетка ${square}`);
        cell.dataset.square = square;
        if (square === this.selectedSquare) cell.classList.add('chess-square--selected');
        if (square === kingInCheck) cell.classList.add('chess-square--check');

        const piece = board.pieces.find((p) => p.square === square);
        if (this.targets.has(square)) {
          cell.classList.add(piece ? 'chess-square--capture' : 'chess-square--target');
        }

        if (piece) {
          const glyph = el('span', `chess-piece chess-piece--${piece.color}`, GLYPHS[piece.color][piece.type]);
          cell.append(glyph);
        }
        if (r === 7) cell.append(el('span', 'chess-coord chess-coord--file', file));
        if (f === 0) cell.append(el('span', 'chess-coord chess-coord--rank', String(rank)));

        cell.addEventListener('click', () => this.onSquareClick(square));
        this.boardEl.append(cell);
      }
    }

    clear(this.promoSlot);
    if (this.pendingPromotion) {
      const promo = el('div', 'info-text');
      promo.style.marginTop = '8px';
      promo.append(el('div', '', 'Выберите фигуру для превращения пешки:'));
      const row = el('div', 'shop-card__actions');
      row.style.marginTop = '6px';
      for (const [code, label] of [['q', '♕ Ферзь'], ['r', '♖ Ладья'], ['b', '♗ Слон'], ['n', '♘ Конь']] as const) {
        row.append(button(label, 'btn btn--sm btn--primary', () => {
          const move = this.pendingPromotion;
          this.pendingPromotion = null;
          if (move) {
            this.deps.sendCommand({ type: 'move', from: move.from, to: move.to, promotion: code });
          }
          this.selectedSquare = '';
          this.targets.clear();
          this.renderBoard();
        }));
      }
      this.promoSlot.append(promo);
    }
  }

  private renderSidebar(): void {
    const state = this.state;
    if (!state) return;
    const board = state.board;
    clear(this.sideEl);

    const info = el('div', 'game-card');
    info.append(
      el('h3', 'game-card__title', board.title),
      el('p', 'game-card__desc', board.description),
      el('div', 'chip', `Ходы: ${board.movesUsed}/${board.maxMoves} · Ошибки: ${board.wrongAttempts}/${board.maxWrongAttempts}`),
      el('div', 'chip', `Играете за: ${board.playerColor === 'white' ? 'белых ♔' : 'чёрных ♚'}${board.paused ? ' · ⏸ Пауза' : ''}`),
    );
    this.sideEl.append(info);

    const historyCard = el('div', 'game-card');
    historyCard.append(el('h3', 'game-card__title', 'История ходов'));
    if (board.history.length === 0) {
      historyCard.append(el('div', 'hint', 'Ходов пока нет. Нажмите на свою фигуру, затем на клетку назначения.'));
    } else {
      for (const h of board.history.slice(-10)) {
        historyCard.append(el('div', 'hint', `${h.color === 'white' ? '♔' : '♚'} ${h.uci}`));
      }
    }
    this.sideEl.append(historyCard);
  }

  private renderStatus(): void {
    const state = this.state;
    if (!state) return;
    const board = state.board;
    if (state.phase === 'finished') {
      this.statusBar.textContent = board.status === 'puzzle_solved' ? 'Задача решена!' : 'Задача не решена';
    } else if (board.paused) {
      this.statusBar.textContent = 'Пауза (переподключение)…';
    } else if (board.inCheck && board.status !== 'puzzle_solved') {
      this.statusBar.textContent = 'Шах! Защитите короля';
    } else {
      this.statusBar.textContent = 'Ваш ход';
    }

    if (state.phase === 'finished' && state.result && this.resultPanel.hidden) {
      const r = state.result;
      clear(this.resultPanel);
      this.resultPanel.append(
        el('h3', 'result-panel__title', r.reason === 'puzzle_solved' ? 'Мат! Задача решена' : 'Попробуйте ещё раз'),
        el('p', '', `${reasonText(r.reason)} · ${formatRewardLabel(r, this.deps.you)}`),
      );
      this.resultPanel.hidden = false;
    } else if (state.phase !== 'finished') {
      this.resultPanel.hidden = true;
    }
  }

  private onSquareClick(square: string): void {
    const state = this.state;
    if (!state || state.phase !== 'active' || state.board.paused) return;
    const board = state.board;

    if (this.selectedSquare && this.targets.has(square)) {
      const piece = board.pieces.find((p) => p.square === this.selectedSquare);
      if (piece?.type === 'pawn' && (square[1] === '8' || square[1] === '1')) {
        this.pendingPromotion = { from: this.selectedSquare, to: square };
        this.renderBoard();
        return;
      }
      this.deps.sendCommand({ type: 'move', from: this.selectedSquare, to: square });
      this.selectedSquare = '';
      this.targets.clear();
      this.renderBoard();
      return;
    }

    const piece = board.pieces.find((p) => p.square === square);
    if (piece && piece.color === board.playerColor) {
      this.selectedSquare = square;
      this.targets = computeGeometricTargets(piece, board.pieces);
    } else {
      this.selectedSquare = '';
      this.targets.clear();
    }
    this.renderBoard();
  }
}

export function computeGeometricTargets(piece: ChessPieceDto, pieces: readonly ChessPieceDto[]): Set<string> {
  const targets = new Set<string>();
  const fromFile = FILES.indexOf(piece.square[0]);
  const fromRank = Number(piece.square[1]);
  const occupied = new Map(pieces.map((p) => [p.square, p]));

  const canLand = (file: number, rank: number): boolean => {
    if (file < 0 || file >= 8 || rank < 1 || rank > 8) return false;
    const target = occupied.get(`${FILES[file]}${rank}`);
    if (target && target.color === piece.color) return false;
    if (target && target.type === 'king') return false;
    return true;
  };

  const addSlide = (df: number, dr: number) => {
    for (let step = 1; step < 8; step += 1) {
      const f = fromFile + df * step;
      const r = fromRank + dr * step;
      if (f < 0 || f >= 8 || r < 1 || r > 8) break;
      const sq = `${FILES[f]}${r}`;
      const target = occupied.get(sq);
      if (!target) {
        targets.add(sq);
        continue;
      }
      if (target.color !== piece.color && target.type !== 'king') targets.add(sq);
      break;
    }
  };

  switch (piece.type) {
    case 'pawn': {
      const dir = piece.color === 'white' ? 1 : -1;
      const startRank = piece.color === 'white' ? 2 : 7;
      const one = `${piece.square[0]}${fromRank + dir}`;
      if (fromRank + dir >= 1 && fromRank + dir <= 8 && !occupied.has(one)) {
        targets.add(one);
        const two = `${piece.square[0]}${fromRank + dir * 2}`;
        if (fromRank === startRank && !occupied.has(two)) targets.add(two);
      }
      for (const df of [-1, 1]) {
        const f = fromFile + df;
        const r = fromRank + dir;
        if (f < 0 || f >= 8 || r < 1 || r > 8) continue;
        const sq = `${FILES[f]}${r}`;
        const target = occupied.get(sq);
        if (target && target.color !== piece.color && target.type !== 'king') targets.add(sq);
      }
      break;
    }
    case 'knight':
      for (const [df, dr] of [[-2, -1], [-2, 1], [-1, -2], [-1, 2], [1, -2], [1, 2], [2, -1], [2, 1]]) {
        if (canLand(fromFile + df, fromRank + dr)) targets.add(`${FILES[fromFile + df]}${fromRank + dr}`);
      }
      break;
    case 'bishop':
      addSlide(1, 1); addSlide(1, -1); addSlide(-1, 1); addSlide(-1, -1);
      break;
    case 'rook':
      addSlide(1, 0); addSlide(-1, 0); addSlide(0, 1); addSlide(0, -1);
      break;
    case 'queen':
      addSlide(1, 1); addSlide(1, -1); addSlide(-1, 1); addSlide(-1, -1);
      addSlide(1, 0); addSlide(-1, 0); addSlide(0, 1); addSlide(0, -1);
      break;
    case 'king':
      for (let df = -1; df <= 1; df += 1) {
        for (let dr = -1; dr <= 1; dr += 1) {
          if ((df !== 0 || dr !== 0) && canLand(fromFile + df, fromRank + dr)) {
            targets.add(`${FILES[fromFile + df]}${fromRank + dr}`);
          }
        }
      }
      break;
  }
  return targets;
}
