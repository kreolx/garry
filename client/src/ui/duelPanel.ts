import { AudioManager } from '../audio/audio';
import {
  DuelEventKind,
  type DuelChallenge,
  type DuelEvent,
  type DuelLeaderboard,
  type DuelRankEntry,
} from '../generated/game';
import { worldStore } from '../game/worldStore';
import { realtimeClient } from '../net/connection';
import { button, clear, el } from './dom';

const CHALLENGE_HINT = 'Отказ не накладывает штрафов. Вызов действует 30 секунд.';
const RESULT_AUTO_CLOSE_MS = 8000;
const HEALTH_REFRESH_MS = 250;
const MAX_TIMEOUT_MS = 2_147_483_647;

export class DuelPanel {
  private readonly root: HTMLElement;
  private readonly audio?: AudioManager;
  private readonly unsubscribers: Array<() => void> = [];

  private challengeBackdrop: HTMLElement | null = null;
  private challengeTimer = 0;
  private banner: HTMLElement | null = null;
  private bannerHealth: HTMLElement | null = null;
  private bannerHealthTimer = 0;
  private resultBackdrop: HTMLElement | null = null;
  private resultTimer = 0;
  private leaderboardBackdrop: HTMLElement | null = null;
  private leaderboardBody: HTMLElement | null = null;

  constructor(root: HTMLElement, audio?: AudioManager) {
    this.root = root;
    this.audio = audio;
    this.unsubscribers.push(
      worldStore.on('duel-challenge', (challenge) => this.handleChallenge(challenge)),
      worldStore.on('duel-state', (duel) => this.handleDuelState(duel)),
      worldStore.on('duel-event', (event) => this.handleDuelEvent(event)),
      worldStore.on('duel-leaderboard', (leaderboard) => this.handleLeaderboard(leaderboard)),
    );

    if (worldStore.duelChallenge) {
      this.handleChallenge(worldStore.duelChallenge);
    }
    if (worldStore.activeDuel) {
      this.handleDuelState(worldStore.activeDuel);
    }
  }

  get isLeaderboardOpen(): boolean {
    return this.leaderboardBackdrop !== null;
  }

  get isResultOpen(): boolean {
    return this.resultBackdrop !== null;
  }

  /** Challenge modal requires an explicit choice and is intentionally excluded. */
  get isModalOpen(): boolean {
    return this.isLeaderboardOpen || this.isResultOpen;
  }

  openLeaderboard(): void {
    if (this.leaderboardBackdrop) return;
    realtimeClient.requestDuelLeaderboard();

    const backdrop = el('div', 'modal-backdrop');
    const modal = el('div', 'modal modal--sm duel-leaderboard-modal');
    modal.setAttribute('role', 'dialog');
    modal.setAttribute('aria-modal', 'true');
    modal.setAttribute('aria-label', 'Мировой рейтинг дуэлянтов');

    const header = el('div', 'modal__header');
    header.append(el('h2', 'modal__title', '🏆 Мировой рейтинг дуэлянтов'));
    const closeButton = button('✕', 'btn btn--sm btn--ghost', () => this.closeLeaderboard());
    closeButton.dataset.testid = 'duel-leaderboard-close';
    closeButton.setAttribute('aria-label', 'Закрыть рейтинг');
    header.append(closeButton);

    const body = el('div', 'modal__body');
    const list = el('div', 'duel-leaderboard');
    list.dataset.testid = 'duel-leaderboard';
    body.append(list);

    modal.append(header, body);
    backdrop.append(modal);
    backdrop.addEventListener('pointerdown', (event) => {
      if (event.target === backdrop) this.closeLeaderboard();
    });

    this.leaderboardBackdrop = backdrop;
    this.leaderboardBody = list;
    this.root.append(backdrop);
    this.renderLeaderboard();
  }

  closeLeaderboard(): void {
    this.leaderboardBackdrop?.remove();
    this.leaderboardBackdrop = null;
    this.leaderboardBody = null;
  }

  closeTopModal(): boolean {
    if (this.resultBackdrop) {
      this.closeResultModal();
      return true;
    }
    if (this.leaderboardBackdrop) {
      this.closeLeaderboard();
      return true;
    }
    return false;
  }

  destroy(): void {
    for (const unsubscribe of this.unsubscribers) unsubscribe();
    this.unsubscribers.length = 0;
    this.closeChallengeModal();
    this.stopDuelBanner();
    this.closeResultModal();
    this.closeLeaderboard();
  }

  private handleChallenge(challenge: DuelChallenge | null): void {
    if (!challenge) {
      this.closeChallengeModal();
      return;
    }
    this.renderChallenge(challenge);
  }

  private renderChallenge(challenge: DuelChallenge): void {
    this.closeChallengeModal();

    const backdrop = el('div', 'modal-backdrop');
    const modal = el('div', 'modal modal--sm duel-challenge-modal');
    modal.setAttribute('role', 'dialog');
    modal.setAttribute('aria-modal', 'true');
    modal.setAttribute('aria-label', 'Вызов на дуэль');
    modal.dataset.testid = 'duel-challenge';

    const header = el('div', 'modal__header');
    header.append(el('h2', 'modal__title', '⚔️ Вызов на дуэль'));

    const body = el('div', 'modal__body');
    body.append(
      el('p', 'duel-challenge__text', `${challenge.challengerDisplayName} вызывает вас на дуэль!`),
      el('div', 'hint', CHALLENGE_HINT),
    );

    const actions = el('div', 'duel-actions');
    const acceptButton = button('Принять', 'btn btn--primary', () => {
      realtimeClient.sendDuelResponse(challenge.challengeId, true);
      worldStore.setDuelChallenge(null);
      this.closeChallengeModal();
    });
    acceptButton.dataset.testid = 'duel-accept';
    const declineButton = button('Отказаться', 'btn btn--ghost', () => {
      realtimeClient.sendDuelResponse(challenge.challengeId, false);
      worldStore.setDuelChallenge(null);
      this.closeChallengeModal();
    });
    declineButton.dataset.testid = 'duel-decline';
    actions.append(acceptButton, declineButton);
    body.append(actions);

    modal.append(header, body);
    backdrop.append(modal);
    // Backdrop click intentionally does not close the challenge: the player must choose.

    this.challengeBackdrop = backdrop;
    this.root.append(backdrop);

    const delay = Math.max(0, Number(challenge.expiresAtUnixMs) - Date.now());
    this.challengeTimer = window.setTimeout(() => {
      this.challengeTimer = 0;
      if (worldStore.duelChallenge?.challengeId === challenge.challengeId) {
        worldStore.setDuelChallenge(null);
      }
      this.closeChallengeModal();
    }, Math.min(delay, MAX_TIMEOUT_MS));
  }

  private closeChallengeModal(): void {
    if (this.challengeTimer) {
      window.clearTimeout(this.challengeTimer);
      this.challengeTimer = 0;
    }
    this.challengeBackdrop?.remove();
    this.challengeBackdrop = null;
  }

  private handleDuelState(duel: { duelId: string; opponentPlayerId: string; opponentDisplayName: string } | null): void {
    if (!duel) {
      this.stopDuelBanner();
      return;
    }
    this.startDuelBanner(duel);
  }

  private startDuelBanner(duel: { duelId: string; opponentPlayerId: string; opponentDisplayName: string }): void {
    this.stopDuelBanner();

    const banner = el('div', 'duel-banner');
    banner.dataset.testid = 'duel-banner';
    banner.setAttribute('role', 'status');
    banner.append(el('div', 'duel-banner__title', `⚔️ Дуэль с ${duel.opponentDisplayName}`));
    const health = el('span', 'duel-banner__health');
    health.dataset.testid = 'duel-health';
    banner.append(health);

    this.banner = banner;
    this.bannerHealth = health;
    this.root.append(banner);
    this.updateBannerHealth(duel);
    this.bannerHealthTimer = window.setInterval(() => this.updateBannerHealth(duel), HEALTH_REFRESH_MS);
  }

  private updateBannerHealth(duel: { opponentPlayerId: string; opponentDisplayName: string }): void {
    if (!this.bannerHealth) return;
    const self = worldStore.selfState;
    const opponent = worldStore.players.get(duel.opponentPlayerId);
    const own = formatHealth(self?.healthCurrent, self?.healthMax);
    const opp = formatHealth(opponent?.healthCurrent, opponent?.healthMax);
    this.bannerHealth.textContent = `Вы: ❤ ${own} · ${duel.opponentDisplayName}: ❤ ${opp}`;
  }

  private stopDuelBanner(): void {
    if (this.bannerHealthTimer) {
      window.clearInterval(this.bannerHealthTimer);
      this.bannerHealthTimer = 0;
    }
    this.banner?.remove();
    this.banner = null;
    this.bannerHealth = null;
  }

  private handleDuelEvent(event: DuelEvent): void {
    switch (event.kind) {
      case DuelEventKind.STARTED:
        this.closeChallengeModal();
        this.closeResultModal();
        this.audio?.play('click');
        break;
      case DuelEventKind.ENDED:
        this.showResultModal(event);
        break;
      case DuelEventKind.DECLINED:
        worldStore.emit('notice', {
          message: event.message || 'Вызов на дуэль отклонён.',
          tone: 'info',
        });
        break;
      case DuelEventKind.CANCELLED:
        worldStore.emit('notice', {
          message: event.message || 'Вызов на дуэль отменён.',
          tone: 'warning',
        });
        break;
      case DuelEventKind.EXPIRED:
        worldStore.emit('notice', {
          message: event.message || 'Вызов на дуэль истёк.',
          tone: 'info',
        });
        break;
      default:
        break;
    }
  }

  private showResultModal(event: DuelEvent): void {
    this.closeResultModal();
    const won = event.winnerPlayerId === worldStore.playerId;

    const backdrop = el('div', 'modal-backdrop');
    const modal = el('div', 'modal modal--sm duel-result');
    modal.setAttribute('role', 'dialog');
    modal.setAttribute('aria-modal', 'true');
    modal.setAttribute('aria-label', won ? 'Победа в дуэли' : 'Поражение в дуэли');
    modal.dataset.testid = 'duel-result';

    const header = el('div', 'modal__header');
    header.append(el('h2', 'modal__title', won ? '⚔️ Победа!' : '💔 Поражение'));

    const body = el('div', 'modal__body');
    const message = event.message || (won ? 'Вы победили в дуэли!' : 'Вы проиграли дуэль.');
    body.append(el('p', 'duel-result__message', message));

    const ratingLine = `Ваш рейтинг: ${event.yourRating}${won ? ` · +${event.galleonsReward.toString()} гал.` : ''}`;
    body.append(el('div', 'duel-result__details', ratingLine));

    const actions = el('div', 'duel-actions');
    const closeButton = button('Закрыть', 'btn btn--primary', () => this.closeResultModal());
    closeButton.dataset.testid = 'duel-result-close';
    actions.append(closeButton);
    body.append(actions);

    modal.append(header, body);
    backdrop.append(modal);
    backdrop.addEventListener('pointerdown', (clickEvent) => {
      if (clickEvent.target === backdrop) this.closeResultModal();
    });

    this.resultBackdrop = backdrop;
    this.root.append(backdrop);
    this.audio?.play(won ? 'win' : 'lose');

    this.resultTimer = window.setTimeout(() => {
      this.resultTimer = 0;
      this.closeResultModal();
    }, RESULT_AUTO_CLOSE_MS);
  }

  private closeResultModal(): void {
    if (this.resultTimer) {
      window.clearTimeout(this.resultTimer);
      this.resultTimer = 0;
    }
    this.resultBackdrop?.remove();
    this.resultBackdrop = null;
  }

  private handleLeaderboard(leaderboard: DuelLeaderboard): void {
    if (!this.leaderboardBody) return;
    this.renderLeaderboard(leaderboard);
  }

  private renderLeaderboard(leaderboard: DuelLeaderboard | null = worldStore.duelLeaderboard): void {
    const body = this.leaderboardBody;
    if (!body) return;
    clear(body);

    if (!leaderboard) {
      body.append(el('div', 'hint', 'Загрузка…'));
      return;
    }

    const list = el('div', 'duel-rank-list');
    if (leaderboard.top.length === 0) {
      list.append(el('div', 'hint', 'Пока нет дуэлянтов.'));
    } else {
      for (const entry of leaderboard.top) {
        list.append(this.buildRankRow(entry));
      }
    }
    body.append(list);

    const selfRow = el('div', 'duel-self-row');
    selfRow.dataset.testid = 'duel-self-rating';
    const self = leaderboard.self;
    selfRow.textContent = self
      ? `Ваше место: #${self.rank} — ${self.rating} очков (побед: ${self.wins}, поражений: ${self.losses})`
      : 'Ваше место: —';
    body.append(selfRow);
  }

  private buildRankRow(entry: DuelRankEntry): HTMLElement {
    const isSelf = entry.playerId === worldStore.playerId;
    const row = el('div', `duel-rank-row${isSelf ? ' is-self' : ''}`);
    row.dataset.testid = `duel-rank-${entry.rank}`;
    row.textContent = `#${entry.rank} ${entry.displayName} — ${entry.rating} очков (побед: ${entry.wins}, поражений: ${entry.losses})`;
    return row;
  }
}

function formatHealth(current: number | undefined, max: number | undefined): string {
  const maxValue = typeof max === 'number' && Number.isFinite(max) && max > 0 ? max : 100;
  const currentValue = typeof current === 'number' && Number.isFinite(current)
    ? Math.min(maxValue, Math.max(0, current))
    : maxValue;
  return `${Math.round(currentValue)}/${Math.round(maxValue)}`;
}
