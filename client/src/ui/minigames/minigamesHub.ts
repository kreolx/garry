import { ErrorCode, MiniGameKind, MiniGameState } from '../../generated/game';
import { RealtimeError, realtimeClient } from '../../net/connection';
import { IdempotencyController, isRetryableOperationError } from '../../net/idempotency';
import { worldStore } from '../../game/worldStore';
import { AudioManager } from '../../audio/audio';
import { button, clear, el, formatNumber } from '../dom';
import { ChessView } from './chessView';
import { GobstonesView } from './gobstonesView';
import { SnapView } from './snapView';
import { MINI_GAME_META, MiniGameStateDto, MinigameViewHandle } from './types';
import { getRematchViewModel, isWaitingCancelReason } from './rematchState';

export class MinigamesHub {
  private readonly root: HTMLElement;
  private readonly audio: AudioManager;
  private readonly operations = new IdempotencyController();
  private backdrop: HTMLElement | null = null;
  private body: HTMLElement | null = null;
  private footer: HTMLElement | null = null;
  private view: MinigameViewHandle | null = null;
  private rafId = 0;
  private lastMatchId = '';
  private lastGameKind: MiniGameKind = MiniGameKind.UNSPECIFIED;
  private lastSeq = 0n;
  private activeJoin: { scope: string; kind: MiniGameKind } | null = null;
  private leavePending = false;
  private leaveMatchId = '';
  private leaveForfeit = false;
  private leaveRequestedSeq: bigint | null = null;
  private leftMatchId = '';
  private forfeitConfirmPending = false;
  private rematchPending = false;
  private rematchOfferedFor = '';
  private readonly joinButtons = new Map<HTMLButtonElement, string>();
  private readonly unsubscribers: Array<() => void> = [];

  constructor(root: HTMLElement, audio: AudioManager) {
    this.root = root;
    this.audio = audio;

    this.unsubscribers.push(
      worldStore.on('minigame-state', (session) => {
        if (session.matchId === this.leftMatchId) {
          // Опоздавший пуш по только что покинутому матчу (in-flight duplicate) не должен
          // возвращать клиента в завершённый матч — сессия уже очищена в completeLeave.
          // connection.onMiniGameState мог уже пересоздать сессию за этот матч — убираем её,
          // но только если она именно за покинутый матч, чтобы не стереть новый матч.
          if (worldStore.minigame && worldStore.minigame.matchId === this.leftMatchId) {
            worldStore.clearMinigame();
          }
          return;
        }
        if (this.leavePending && session.matchId === this.leaveMatchId) {
          const parsedLeave = parseState(session.state?.stateJson);
          const terminal = parsedLeave && parsedLeave.phase !== 'waiting'
            && (parsedLeave.phase === 'finished' || parsedLeave.phase === 'cancelled' || isWaitingCancelReason(parsedLeave.result?.reason));
          const confirmedBySeq = this.leaveRequestedSeq === null
            || BigInt(parsedLeave?.lastSeq ?? 0) >= this.leaveRequestedSeq
            || parsedLeave?.result != null;
          if (terminal && confirmedBySeq) {
            this.completeLeave();
            return;
          }
          // Промежуточное (устаревшее active/waiting) состояние не отменяет ожидание leave:
          // leavePending сохраняется до терминального состояния, ошибки или таймаута.
        }
        if (session.matchId !== this.rematchOfferedFor && session.state?.stateJson.includes('"phase":"active"')) {
          this.rematchOfferedFor = '';
        }
        if (!this.backdrop) return;
        this.showMatch(session.matchId, session.gameKind);
        const parsed = parseState(session.state?.stateJson);
        if (parsed && this.view) {
          if (session.matchId !== this.lastMatchId) {
            this.lastMatchId = session.matchId;
            this.lastSeq = BigInt(parsed.lastSeq ?? 0);
          } else if (BigInt(parsed.lastSeq ?? 0) > this.lastSeq) {
            this.lastSeq = BigInt(parsed.lastSeq ?? 0);
          }
          this.view.update(parsed, performance.now());
        }
        if (this.backdrop) this.renderMatchFooter();
      }),
      worldStore.on('minigame-end', (session) => {
        if (session.matchId === this.leftMatchId) {
          // Опоздавший MiniGameEnd за покинутый матч: убираем мусорную сессию только если
          // она именно за этот матч, чтобы не стереть уже начатый новый матч.
          if (worldStore.minigame && worldStore.minigame.matchId === this.leftMatchId) {
            worldStore.clearMinigame();
          }
          return;
        }
        if (this.leavePending && session.matchId === this.leaveMatchId) {
          this.completeLeave();
          return;
        }
        if (this.view && session.state) {
          const parsed = parseState(session.state.stateJson);
          if (parsed) this.view.update(parsed, performance.now());
        }
        if (this.backdrop) this.renderMatchFooter();
      }),
      worldStore.on('error', (err) => {
        if (this.leavePending) {
          const forfeit = this.leaveForfeit;
          this.leavePending = false;
          this.leaveForfeit = false;
          this.leaveRequestedSeq = null;
          this.renderMatchFooter();
          worldStore.emit('notice', { message: err.message || (forfeit ? 'Не удалось завершить матч.' : 'Не удалось отменить ожидание.'), tone: 'warning' });
          return;
        }
        if (this.rematchPending) {
          this.rematchPending = false;
          this.renderMatchFooter();
        }
        if (this.activeJoin) return;
        if (err.code === ErrorCode.INSUFFICIENT_FUNDS) {
          worldStore.emit('notice', { message: 'Недостаточно галлеонов для входа в мини-игру.', tone: 'warning' });
        }
      }),
    );
  }

  get isOpen(): boolean {
    return this.backdrop !== null;
  }

  open(): void {
    if (this.backdrop) return;
    this.audio.unlock();
    const backdrop = el('div', 'modal-backdrop');
    const modal = el('div', 'modal modal--lg');
    modal.setAttribute('role', 'dialog');
    modal.setAttribute('aria-modal', 'true');

    const header = el('div', 'modal__header');
    header.append(el('h2', 'modal__title', 'Мини-игры Хогсмида'));
    const closeBtn = button('✕', 'btn btn--sm btn--ghost', () => this.close());
    closeBtn.setAttribute('aria-label', 'Закрыть мини-игры');
    header.append(closeBtn);

    this.body = el('div', 'modal__body');
    this.footer = el('div', 'modal__footer');

    modal.append(header, this.body, this.footer);
    backdrop.append(modal);
    backdrop.addEventListener('pointerdown', (e) => {
      if (e.target === backdrop) this.close();
    });

    this.backdrop = backdrop;
    this.root.append(backdrop);
    this.startLoop();

    if (worldStore.minigame && worldStore.minigame.state) {
      this.showMatch(worldStore.minigame.matchId, worldStore.minigame.gameKind);
      const parsed = parseState(worldStore.minigame.state.stateJson);
      if (parsed) this.view?.update(parsed, performance.now());
    } else {
      this.renderHub();
    }
  }

  openMatch(): void {
    this.open();
    if (worldStore.minigame) {
      this.showMatch(worldStore.minigame.matchId, worldStore.minigame.gameKind);
      const parsed = parseState(worldStore.minigame.state?.stateJson);
      if (parsed) this.view?.update(parsed, performance.now());
    }
  }

  close(): void {
    this.backdrop?.remove();
    this.backdrop = null;
    this.body = null;
    this.footer = null;
    this.view?.destroy();
    this.view = null;
    if (this.rafId) {
      cancelAnimationFrame(this.rafId);
      this.rafId = 0;
    }
  }

  private renderHub(): void {
    if (!this.body || !this.footer) return;
    this.view?.destroy();
    this.view = null;
    clear(this.body);
    clear(this.footer);

    const wallet = worldStore.wallet;
    const balance = el('div', 'info-text');
    balance.style.marginBottom = '14px';
    balance.textContent = wallet
      ? `Ваш баланс: ${formatNumber(wallet.galleons)} галлеонов · ${formatNumber(wallet.tickets)} билетов. Взнос списывается один раз за первый матч. Реванш бесплатный, без награды; в PvP требует согласия обоих игроков.`
      : 'Подключение к кошельку…';
    this.body.append(balance);

    const hasUnfinished = Boolean(worldStore.minigame && !worldStore.minigame.end
      && !worldStore.minigame.state?.stateJson.includes('"phase":"finished"')
      && !worldStore.minigame.state?.stateJson.includes('"phase":"waiting"')
      && !worldStore.minigame.state?.stateJson.includes('"phase":"cancelled"'));
    if (hasUnfinished && worldStore.minigame) {
      const active = el('div', 'game-card');
      active.style.marginBottom = '14px';
      const meta = MINI_GAME_META[worldStore.minigame.gameKind];
      active.append(
        el('h3', 'game-card__title', `Активный матч: ${meta?.title ?? 'Мини-игра'}`),
        el('div', 'hint', `Матч ${worldStore.minigame.matchId}. Состояние сохраняется на сервере при reconnect.`),
      );
      active.append(button('▶ Продолжить матч', 'btn btn--primary', () => this.openMatch()));
      this.body.append(active);
    }

    const grid = el('div', 'games-grid');
    grid.append(
      this.buildGobstonesCard(),
      this.buildSnapCard(),
      this.buildChessCard(),
    );
    if (hasUnfinished) {
      for (const btn of this.joinButtons.keys()) {
        btn.disabled = true;
        btn.title = 'Сначала завершите или отмените текущий матч';
      }
    }
    this.body.append(grid);

    this.footer.append(button('Закрыть', 'btn btn--ghost', () => this.close()));
  }

  private buildGobstonesCard(): HTMLElement {
    const meta = MINI_GAME_META[MiniGameKind.GOBSTONES];
    const card = el('div', 'game-card');
    card.append(el('h3', 'game-card__title', `${meta.icon} ${meta.title}`));
    const tags = el('div', 'game-card__meta');
    tags.append(el('span', 'chip chip--gold', `Взнос: ${meta.fee} гал.`), el('span', 'chip', meta.reward));
    card.append(tags, el('p', 'game-card__desc', meta.description));

    const tableInput = el('input', 'input') as HTMLInputElement;
    tableInput.type = 'text';
    tableInput.placeholder = 'ID стола (пусто = matchmaking)';
    tableInput.setAttribute('aria-label', 'ID стола «Гобстоуны»');
    tableInput.dataset.testid = 'gobstones-table';
    card.append(tableInput);

    const joinBtn = button('Войти за 5 гал.', 'btn btn--primary', () => {
      void this.joinGame(MiniGameKind.GOBSTONES, tableInput.value.trim(), joinBtn);
    });
    joinBtn.dataset.testid = 'gobstones-join';
    this.joinButtons.set(joinBtn, 'Войти за 5 гал.');
    card.append(joinBtn);
    return card;
  }

  private buildSnapCard(): HTMLElement {
    const meta = MINI_GAME_META[MiniGameKind.EXPLODING_SNAP];
    const card = el('div', 'game-card');
    card.append(el('h3', 'game-card__title', `${meta.icon} ${meta.title}`));
    const tags = el('div', 'game-card__meta');
    tags.append(el('span', 'chip chip--gold', `Взнос: ${meta.fee} гал.`), el('span', 'chip', meta.reward));
    card.append(tags, el('p', 'game-card__desc', meta.description));

    const modeRow = el('div', 'shop-card__actions');
    const deckSelect = el('select', 'select') as HTMLSelectElement;
    deckSelect.style.width = '130px';
    deckSelect.innerHTML = '<option value="12">12 карт (6 пар)</option><option value="16">16 карт (8 пар)</option>';
    deckSelect.dataset.testid = 'snap-deck';
    const tableInput = el('input', 'input') as HTMLInputElement;
    tableInput.type = 'text';
    tableInput.placeholder = 'ID стола PvP (пусто = авто)';
    tableInput.dataset.testid = 'snap-table';
    modeRow.append(deckSelect, tableInput);
    card.append(modeRow);

    const pvpBtn = button('PvP за 3 гал.', 'btn btn--primary', () => {
      void this.joinGame(MiniGameKind.EXPLODING_SNAP, tableInput.value.trim(), pvpBtn);
    });
    pvpBtn.dataset.testid = 'snap-pvp';
    this.joinButtons.set(pvpBtn, 'PvP за 3 гал.');
    const npcBtn = button('🤖 Против NPC', 'btn btn--ghost', () => {
      const deck = deckSelect.value === '16' ? 16 : 12;
      const tableId = deck === 16 ? 'npc:16' : 'npc';
      void this.joinGame(MiniGameKind.EXPLODING_SNAP, tableId, npcBtn);
    });
    npcBtn.dataset.testid = 'snap-npc';
    this.joinButtons.set(npcBtn, '🤖 Против NPC');
    const row = el('div', 'shop-card__actions');
    row.append(pvpBtn, npcBtn);
    card.append(row);
    return card;
  }

  private buildChessCard(): HTMLElement {
    const meta = MINI_GAME_META[MiniGameKind.WIZARD_CHESS];
    const card = el('div', 'game-card');
    card.append(el('h3', 'game-card__title', `${meta.icon} ${meta.title}`));
    const tags = el('div', 'game-card__meta');
    tags.append(el('span', 'chip chip--gold', `Взнос: ${meta.fee} гал.`), el('span', 'chip', meta.reward));
    card.append(tags, el('p', 'game-card__desc', meta.description));

    const puzzleSelect = el('select', 'select') as HTMLSelectElement;
    puzzleSelect.innerHTML = [
      '<option value="">Случайная задача (выбор сервера)</option>',
      '<option value="puzzle:back-rank-mate">Мат на последней горизонтали (1 ход, 45с)</option>',
      '<option value="puzzle:scholars-mate-finish">Финал школьного мата (2 хода, 60с)</option>',
      '<option value="puzzle:fools-mate-trap">Ловушка дурацкого мата (3 хода, 90с)</option>',
      '<option value="puzzle:knight-deflection">Королевское отвлечение (2 хода, 60с)</option>',
    ].join('');
    puzzleSelect.dataset.testid = 'chess-puzzle';
    card.append(puzzleSelect);

    const joinBtn = button('Решать за 2 гал.', 'btn btn--primary', () => {
      void this.joinGame(MiniGameKind.WIZARD_CHESS, puzzleSelect.value, joinBtn);
    });
    joinBtn.dataset.testid = 'chess-join';
    this.joinButtons.set(joinBtn, 'Решать за 2 гал.');
    card.append(joinBtn);
    return card;
  }

  private async joinGame(kind: MiniGameKind, tableId: string, btn: HTMLButtonElement): Promise<void> {
    if (this.activeJoin) return;
    const scope = `minigame:join:${kind}:${tableId}`;
    if (this.operations.isPending(scope)) return;

    this.activeJoin = { scope, kind };
    this.setJoinButtonsPending(true, btn);
    try {
      const outcome = await this.operations.run(
        scope,
        (key) => realtimeClient.joinMiniGameAsync(kind, key, tableId),
        isRetryableOperationError,
      );
      if (outcome.ok) {
        this.enterMatchFromState(outcome.value);
      } else {
        const insufficient = outcome.error instanceof RealtimeError && outcome.error.code === ErrorCode.INSUFFICIENT_FUNDS;
        const message = insufficient
          ? 'Недостаточно галлеонов для входа в мини-игру.'
          : outcome.error instanceof Error ? outcome.error.message : 'Не удалось войти в мини-игру.';
        worldStore.emit('notice', { message, tone: insufficient || outcome.retryable ? 'warning' : 'error' });
      }
    } finally {
      this.activeJoin = null;
      this.setJoinButtonsPending(false);
    }
  }

  private enterMatchFromState(state: MiniGameState): void {
    if (!this.backdrop) this.open();
    this.showMatch(state.matchId, state.gameKind);
    const parsed = parseState(state.stateJson);
    if (parsed && this.view) {
      this.lastSeq = BigInt(parsed.lastSeq ?? 0);
      this.view.update(parsed, performance.now());
    }
  }

  private setJoinButtonsPending(pending: boolean, activeBtn?: HTMLButtonElement): void {
    for (const [btn, label] of this.joinButtons) {
      btn.disabled = pending;
      btn.textContent = pending ? (btn === activeBtn ? 'Ожидание сервера…' : '…') : label;
    }
  }

  private showMatch(matchId: string, kind: MiniGameKind): void {
    if (!this.body || !this.footer) return;
    if (this.view && this.lastMatchId === matchId && this.lastGameKind === kind) {
      this.renderMatchFooter();
      return;
    }
    this.view?.destroy();
    clear(this.body);
    this.lastMatchId = matchId;
    this.lastGameKind = kind;
    this.lastSeq = 0n;
    this.forfeitConfirmPending = false;

    const deps = {
      matchId,
      you: worldStore.playerId,
      sendCommand: (command: Record<string, unknown>): boolean => {
        this.lastSeq += 1n;
        const sent = realtimeClient.sendMiniGameCommand(matchId, this.lastSeq, JSON.stringify(command));
        if (!sent) {
          worldStore.emit('notice', { message: 'Нет соединения для отправки хода.', tone: 'error' });
        }
        return sent;
      },
      playSound: (name: Parameters<AudioManager['play']>[0]) => this.audio.play(name),
      requestRematch: () => this.requestRematch(kind, matchId),
      onExit: () => this.renderHub(),
    };

    if (kind === MiniGameKind.GOBSTONES) {
      this.view = new GobstonesView(this.body, deps);
    } else if (kind === MiniGameKind.EXPLODING_SNAP) {
      this.view = new SnapView(this.body, deps);
    } else if (kind === MiniGameKind.WIZARD_CHESS) {
      this.view = new ChessView(this.body, deps);
    }
    this.renderMatchFooter();
  }

  private renderMatchFooter(): void {
    if (!this.footer) return;
    clear(this.footer);
    const session = worldStore.minigame;
    const parsed = parseState(session?.state?.stateJson);

    if (parsed?.phase === 'waiting') {
      this.footer.append(el('span', 'hint', 'Взнос возвращается или не списывается повторно при отмене ожидания.'));
      const tableId = parsed.matchId;
      const copyBtn = button('📋 Скопировать ID стола', 'btn', () => { void this.copyTableId(tableId); });
      copyBtn.title = tableId;
      copyBtn.dataset.testid = 'minigame-copy-table';
      this.footer.append(copyBtn);
      this.footer.append(button('← В лобби', 'btn btn--ghost', () => this.renderHub()));
      const leaveBtn = button(this.leavePending ? 'Отмена…' : '✕ Отмена ожидания', 'btn btn--danger', () => {
        void this.cancelWaiting();
      });
      leaveBtn.disabled = this.leavePending;
      leaveBtn.dataset.testid = 'minigame-leave';
      this.footer.append(leaveBtn);
      return;
    }

    const finished = Boolean(session?.end || parsed?.phase === 'finished');
    this.footer.append(button('← В лобби', 'btn btn--ghost', () => this.renderHub()));
    if (parsed?.phase === 'active') {
      const surrenderBtn = button(
        this.leavePending ? 'Сдаёмся…' : this.forfeitConfirmPending ? 'Точно сдаться? Взнос не вернётся' : '🏳 Сдаться и выйти',
        'btn btn--danger',
        () => { void this.surrenderActive(); },
      );
      surrenderBtn.disabled = this.leavePending;
      surrenderBtn.dataset.testid = 'minigame-forfeit';
      this.footer.append(surrenderBtn);
    }
    if (finished && session) {
      const vm = getRematchViewModel(parsed, worldStore.playerId, session.gameKind, this.rematchOfferedFor);
      if (vm.statusText) {
        const note = el('div', 'hint', vm.statusText);
        note.style.flexBasis = '100%';
        this.footer.append(note);
      }
      if (vm.phase !== 'none') {
        const rematchBtn = button(
          this.rematchPending ? 'Отправка…' : vm.actionLabel,
          'btn btn--primary',
          () => { void this.requestRematch(session.gameKind, session.matchId); },
        );
        rematchBtn.disabled = this.rematchPending || vm.phase === 'offered-by-me';
        rematchBtn.dataset.testid = 'minigame-rematch-accept';
        this.footer.append(rematchBtn);
      }
    }
  }

  private async copyTableId(tableId: string): Promise<void> {
    try {
      await navigator.clipboard.writeText(tableId);
      worldStore.emit('notice', { message: 'ID стола скопирован. Друг вставляет его в поле «ID стола».', tone: 'success' });
    } catch {
      worldStore.emit('notice', { message: `ID стола: ${tableId}`, tone: 'info' });
    }
  }

  private async cancelWaiting(): Promise<void> {
    const session = worldStore.minigame;
    if (!session || this.leavePending) return;
    this.leavePending = true;
    this.leaveForfeit = false;
    this.leaveMatchId = session.matchId;
    this.renderMatchFooter();

    this.lastSeq += 1n;
    this.leaveRequestedSeq = this.lastSeq;
    const sent = realtimeClient.sendMiniGameCommand(session.matchId, this.lastSeq, JSON.stringify({ type: 'leave' }));
    if (!sent) {
      this.leavePending = false;
      this.leaveRequestedSeq = null;
      this.renderMatchFooter();
      worldStore.emit('notice', { message: 'Нет соединения для отмены ожидания.', tone: 'error' });
      return;
    }

    const matchId = session.matchId;
    setTimeout(() => {
      if (!this.leavePending || this.leaveMatchId !== matchId || this.leaveRequestedSeq === null) return;
      const current = parseState(worldStore.minigame?.state?.stateJson);
      if (current && BigInt(current.lastSeq) >= this.leaveRequestedSeq && (current.phase === 'finished' || current.phase === 'cancelled')) {
        this.completeLeave();
      } else {
        this.leavePending = false;
        this.leaveRequestedSeq = null;
        this.renderMatchFooter();
        worldStore.emit('notice', { message: 'Сервер ещё не подтвердил отмену ожидания.', tone: 'warning' });
      }
    }, 5_000);
  }

  private async surrenderActive(): Promise<void> {
    const session = worldStore.minigame;
    if (!session || this.leavePending) return;
    if (!this.forfeitConfirmPending) {
      this.forfeitConfirmPending = true;
      this.renderMatchFooter();
      return;
    }

    this.forfeitConfirmPending = false;
    this.leavePending = true;
    this.leaveForfeit = true;
    this.leaveMatchId = session.matchId;
    this.renderMatchFooter();

    this.lastSeq += 1n;
    this.leaveRequestedSeq = this.lastSeq;
    const sent = realtimeClient.sendMiniGameCommand(session.matchId, this.lastSeq, JSON.stringify({ type: 'leave' }));
    if (!sent) {
      this.leavePending = false;
      this.leaveForfeit = false;
      this.leaveRequestedSeq = null;
      this.renderMatchFooter();
      worldStore.emit('notice', { message: 'Нет соединения для отправки команды.', tone: 'error' });
      return;
    }

    const matchId = session.matchId;
    setTimeout(() => {
      if (!this.leavePending || this.leaveMatchId !== matchId || this.leaveRequestedSeq === null) return;
      const current = parseState(worldStore.minigame?.state?.stateJson);
      if (current && BigInt(current.lastSeq) >= this.leaveRequestedSeq && (current.phase === 'finished' || current.phase === 'cancelled')) {
        this.completeLeave();
      } else {
        this.leavePending = false;
        this.leaveForfeit = false;
        this.leaveRequestedSeq = null;
        this.renderMatchFooter();
        worldStore.emit('notice', { message: 'Сервер ещё не подтвердил завершение матча.', tone: 'warning' });
      }
    }, 5_000);
  }

  private completeLeave(): void {
    let message = 'Ожидание матча отменено.';
    if (this.leaveForfeit) {
      const session = worldStore.minigame;
      const parsed = parseState(session?.state?.stateJson);
      const humanCount = parsed?.players.filter((p) => p.kind === 'human').length ?? 0;
      const isPvp = session !== null && session.gameKind !== MiniGameKind.WIZARD_CHESS && humanCount >= 2;
      message = isPvp
        ? 'Вы сдались: матч завершён в пользу соперника, взнос не возвращается.'
        : 'Вы сдались: матч завершился вашим поражением, взнос не возвращается.';
    }
    this.leavePending = false;
    this.leaveForfeit = false;
    this.leaveRequestedSeq = null;
    this.leftMatchId = this.leaveMatchId;
    this.leaveMatchId = '';
    worldStore.clearMinigame();
    worldStore.emit('notice', { message, tone: 'info' });
    this.renderHub();
  }

  private async requestRematch(kind: MiniGameKind, previousMatchId: string): Promise<void> {
    if (this.rematchPending) return;
    this.rematchPending = true;
    this.renderMatchFooter();
    const scope = `rematch:${previousMatchId}`;
    try {
      const outcome = await this.operations.run(
        scope,
        (key) => realtimeClient.joinMiniGameAsync(kind, key, previousMatchId),
        isRetryableOperationError,
      );
      if (outcome.ok) {
        this.rematchOfferedFor = previousMatchId;
        if (outcome.value.matchId !== previousMatchId) {
          this.enterMatchFromState(outcome.value);
        }
      } else {
        const message = outcome.error instanceof Error ? outcome.error.message : 'Не удалось запросить реванш.';
        worldStore.emit('notice', { message, tone: 'warning' });
      }
    } finally {
      this.rematchPending = false;
      this.renderMatchFooter();
    }
  }

  private startLoop(): void {
    const loop = () => {
      if (!this.backdrop) return;
      this.view?.tick(performance.now());
      this.rafId = requestAnimationFrame(loop);
    };
    this.rafId = requestAnimationFrame(loop);
  }

  destroy(): void {
    for (const u of this.unsubscribers) u();
    this.unsubscribers.length = 0;
    this.close();
    clear(this.root);
  }
}

function parseState(json?: string): MiniGameStateDto | null {
  if (!json) return null;
  try {
    return JSON.parse(json) as MiniGameStateDto;
  } catch {
    return null;
  }
}
