import { MiniGameStateDto, MinigameViewDeps, MinigameViewHandle, reasonText, SnapBoardDto } from './types';
import { formatRewardLabel } from './rematchState';
import { clear, el, formatDuration } from '../dom';

const FACE_META: Record<string, { icon: string; label: string }> = {
  phoenix: { icon: '🔥', label: 'Феникс' },
  dragon: { icon: '🐉', label: 'Дракон' },
  unicorn: { icon: '🦄', label: 'Единорог' },
  cauldron: { icon: '⚗️', label: 'Котёл' },
  wand: { icon: '🪄', label: 'Палочка' },
  snitch: { icon: '✨', label: 'Снитч' },
  broomstick: { icon: '🧹', label: 'Метла' },
  exploding: { icon: '💥', label: 'Взрыв!' },
};

export function snapFaceMeta(face: string): { icon: string; label: string } {
  return FACE_META[face] ?? { icon: '❔', label: 'Волшебная карта' };
}

export class SnapView implements MinigameViewHandle {
  private readonly deps: MinigameViewDeps;
  private readonly root: HTMLElement;
  private readonly grid: HTMLElement;
  private readonly statusBar: HTMLElement;
  private readonly turnTimer: HTMLElement;
  private readonly overallTimer: HTMLElement;
  private readonly infoBar: HTMLElement;
  private readonly overlay: HTMLElement;

  private state: MiniGameStateDto<SnapBoardDto> | null = null;
  private receivedAtMs = 0;
  private cardButtons = new Map<string, HTMLButtonElement>();
  private cardSignatures = new Map<string, string>();
  private resultSoundPlayed = false;

  constructor(container: HTMLElement, deps: MinigameViewDeps) {
    this.deps = deps;
    this.root = el('div', 'arena-layout');
    const top = el('div', 'arena-topbar');
    this.statusBar = el('div', 'chip', 'Загрузка колоды…');
    this.statusBar.dataset.testid = 'snap-status';
    const timers = el('div', 'hud-chip-row');
    this.turnTimer = el('div', 'timer-pill', '0:10');
    this.overallTimer = el('div', 'timer-pill', '1:30');
    timers.append(this.turnTimer, this.overallTimer);
    top.append(this.statusBar, timers);

    this.grid = el('div', 'snap-grid');
    this.grid.dataset.testid = 'snap-grid';
    this.infoBar = el('div', 'hint', 'Переверните две карты за 10 секунд. Пара приносит +1 очко и ещё один ход; взрывная пара — минус 2 очка.');

    this.overlay = el('div', 'result-panel');
    this.overlay.dataset.testid = 'snap-result';
    this.overlay.hidden = true;

    this.root.append(top, this.grid, this.infoBar, this.overlay);
    container.append(this.root);
  }

  update(raw: MiniGameStateDto, receivedAtMs: number): void {
    if (raw.game !== 'explodingSnap' || !raw.board || !Array.isArray((raw.board as SnapBoardDto).cards)) return;
    const state = raw as MiniGameStateDto<SnapBoardDto>;
    this.state = state;
    this.receivedAtMs = receivedAtMs;
    const board = state.board;

    if (this.cardButtons.size !== board.cards.length) {
      clear(this.grid);
      this.cardButtons.clear();
      this.cardSignatures.clear();
      for (const card of board.cards) {
        const btn = el('button', 'snap-card') as HTMLButtonElement;
        btn.type = 'button';
        btn.setAttribute('aria-label', `Карта ${card.index + 1}`);
        btn.dataset.cardId = card.id;
        btn.innerHTML = '<div class="snap-card__inner"><div class="snap-card__back">❄</div><div class="snap-card__face"></div></div>';
        btn.addEventListener('click', () => this.flip(card.id));
        this.grid.append(btn);
        this.cardButtons.set(card.id, btn);
      }
    }

    const resolving = (board.resolveAtMs ?? 0) > state.serverTimeMs;
    for (const card of board.cards) {
      const btn = this.cardButtons.get(card.id);
      if (!btn) continue;
      // Never expose hidden faces in DOM attributes or markup.
      const safeFace = card.state === 'hidden' ? '' : card.face ?? '';
      const signature = `${card.state}:${safeFace}:${card.matchedBy ?? ''}`;
      if (this.cardSignatures.get(card.id) !== signature) {
        const prev = this.cardSignatures.get(card.id);
        this.cardSignatures.set(card.id, signature);
        btn.classList.toggle('is-flipped', card.state === 'revealed');
        btn.classList.toggle('is-matched', card.state === 'matched');
        const faceEl = btn.querySelector<HTMLElement>('.snap-card__face');
        if (faceEl) {
          faceEl.className = 'snap-card__face';
          clear(faceEl);
          if (card.state !== 'hidden' && safeFace) {
            const meta = snapFaceMeta(safeFace);
            faceEl.classList.add(safeFace === 'exploding' ? 'snap-card__face--exploding' : 'snap-card__face--matched');
            faceEl.innerHTML = `<span class="snap-card__emoji">${meta.icon}</span><span>${meta.label}</span>`;
          }
        }
        if (prev && card.state === 'revealed') this.deps.playSound(safeFace === 'exploding' ? 'explode' : 'flip');
      }
      const canFlip = state.phase === 'active'
        && state.turn?.playerId === this.deps.you
        && card.state === 'hidden'
        && board.flippedIds.length < 2
        && !resolving;
      btn.disabled = !canFlip;
    }

    const myTurn = state.turn?.playerId === this.deps.you;
    if (state.phase === 'waiting') {
      this.statusBar.textContent = 'Ожидание соперника для PvP… (можно отменить внизу)';
    } else if (state.phase === 'active') {
      const actor = state.players.find((p) => p.id === state.turn?.playerId);
      this.statusBar.textContent = `${myTurn ? 'Ваш ход' : `Ход: ${actor?.name ?? 'NPC'}`} · Пары: ${board.pairsMatched}/${board.pairsTotal}${resolving ? ' · Карты закрываются…' : ''}`;
    } else if (state.phase === 'finished') {
      this.statusBar.textContent = `Матч завершён · Пары: ${board.pairsMatched}/${board.pairsTotal}`;
    }

    this.renderScoresAndResult();
  }

  tick(nowMs: number): void {
    const state = this.state;
    if (!state) return;
    const elapsed = Math.max(0, nowMs - this.receivedAtMs);
    const serverNow = state.serverTimeMs + elapsed;

    if (state.phase === 'active' && state.turn?.deadlineMs) {
      const remain = state.turn.deadlineMs - serverNow;
      this.turnTimer.textContent = formatDuration(remain);
      this.turnTimer.classList.toggle('timer-pill--urgent', remain < 3500 && state.turn.playerId === this.deps.you);
    } else {
      this.turnTimer.textContent = '—';
      this.turnTimer.classList.remove('timer-pill--urgent');
    }

    if (state.phase === 'active' && state.board.endsAtMs) {
      const remain = state.board.endsAtMs - serverNow;
      this.overallTimer.textContent = `Всего: ${formatDuration(remain)}`;
      this.overallTimer.classList.toggle('timer-pill--urgent', remain < 15_000);
    }
  }

  destroy(): void {
    this.root.remove();
  }

  private flip(cardId: string): void {
    const state = this.state;
    if (!state || state.phase !== 'active' || state.turn?.playerId !== this.deps.you) return;
    if (state.board.flippedIds.length >= 2) return;
    if ((state.board.resolveAtMs ?? 0) > state.serverTimeMs + (performance.now() - this.receivedAtMs)) return;
    this.deps.sendCommand({ type: 'flip', cardId });
  }

  private renderScoresAndResult(): void {
    const state = this.state;
    if (!state) return;
    const result = state.phase === 'finished' ? state.result : null;
    const scoresText = state.players
      .map((p) => `${p.name}: ${result?.scores[p.id] ?? p.score}`)
      .join(' · ');
    this.infoBar.textContent = result
      ? `Итоговый счёт — ${scoresText}`
      : `${scoresText} · Пары дают +1 и повторный ход, взрывная пара −2.`;

    if (result) {
      const won = result.winnerId === this.deps.you;
      clear(this.overlay);
      this.overlay.append(
        el('h3', 'result-panel__title', result.isDraw ? 'Ничья' : won ? 'Победа!' : 'Поражение'),
        el('p', '', `${reasonText(result.reason)} · Счёт: ${scoresText} · ${formatRewardLabel(result, this.deps.you)}`),
      );
      this.overlay.hidden = false;
      if (!this.resultSoundPlayed) {
        this.resultSoundPlayed = true;
        this.deps.playSound(won ? 'win' : result.isDraw ? 'ui' : 'lose');
      }
    } else {
      this.overlay.hidden = true;
    }
  }
}

export { reasonText };
