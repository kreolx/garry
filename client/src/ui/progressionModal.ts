import type { ProgressionState, ProgressionSpellChoice } from '../generated/game';
import { getActiveProgressionOffer, isInDanger, progressionCategoryLabel } from '../game/progression';
import { ProgressionChoiceSession } from '../game/progressionChoice';
import { isDownedPlayerState } from '../game/survival';
import { worldStore } from '../game/worldStore';
import { realtimeClient } from '../net/connection';
import { button, el } from './dom';

export class ProgressionModal {
  private readonly root: HTMLElement;
  private readonly unsubscribers: Array<() => void> = [];
  private readonly session = new ProgressionChoiceSession();
  private backdrop: HTMLElement | null = null;
  private modal: HTMLElement | null = null;
  private badge: HTMLButtonElement | null = null;
  private choiceButtons: HTMLButtonElement[] = [];
  private confirmButton: HTMLButtonElement | null = null;
  private confirmationText: HTMLElement | null = null;
  private offerKey = '';
  private destroyed = false;

  constructor(root: HTMLElement) {
    this.root = root;
    this.unsubscribers.push(
      worldStore.on('progression', (state) => this.handleProgression(state)),
      worldStore.on('error', (error) => this.handleServerError(error)),
    );
    this.handleProgression(worldStore.progression);
  }

  get isOpen(): boolean {
    return this.modal !== null;
  }

  destroy(): void {
    this.destroyed = true;
    for (const unsubscribe of this.unsubscribers) unsubscribe();
    this.unsubscribers.length = 0;
    this.session.clear();
    this.offerKey = '';
    this.removeModal();
    this.removeBadge();
  }

  /** Hides the dialog without choosing; the offer stays pending behind a badge. */
  postpone(): void {
    if (!this.modal || this.session.isPending) return;
    this.removeModal();
    this.showBadge(worldStore.progression?.level ?? 0);
  }

  private handleProgression(state: ProgressionState | null): void {
    if (this.destroyed) return;
    const offer = getActiveProgressionOffer(state);
    if (!offer || !state) {
      this.offerKey = '';
      this.session.clear();
      this.removeModal();
      this.removeBadge();
      return;
    }

    const nextKey = this.buildOfferKey(state);
    if (nextKey !== this.offerKey || (!this.modal && !this.badge)) {
      this.offerKey = nextKey;
      this.session.begin(offer.offerId);
      if (this.isPlayerInDanger()) {
        this.removeModal();
        this.showBadge(state.level);
      } else {
        this.openOffer();
      }
      return;
    }
    // Durable idempotent offer: a fresh authoritative state for the same
    // pending offer (e.g. after reconnect) must leave the dialog retryable.
    if (this.session.isPending) {
      this.clearPending();
    }
  }

  private isPlayerInDanger(): boolean {
    return isInDanger({
      position: realtimeClient.predictor.renderPosition,
      downed: isDownedPlayerState(worldStore.selfState),
      inDuel: worldStore.activeDuel !== null,
      indoors: worldStore.interiorId !== '',
      enemies: worldStore.enemies.values(),
    });
  }

  private openOffer(): void {
    const state = worldStore.progression;
    const offer = getActiveProgressionOffer(state);
    if (this.destroyed || !state || !offer) return;
    this.removeBadge();
    this.render(state, offer.offerId, offer.choices);
  }

  private showBadge(level: number): void {
    this.removeBadge();
    const label = level > 0 ? `✨ Новый уровень ${level}: выбрать заклинание` : '✨ Новый уровень: выбрать заклинание';
    const badge = button(label, 'btn btn--primary progression-badge', () => this.openOffer());
    badge.dataset.testid = 'progression-badge';
    this.badge = badge;
    this.root.append(badge);
  }

  private removeBadge(): void {
    this.badge?.remove();
    this.badge = null;
  }

  private render(state: ProgressionState, offerId: string, choices: ProgressionSpellChoice[]): void {
    this.removeModal();

    const backdrop = el('div', 'modal-backdrop progression-backdrop');
    const modal = el('div', 'modal modal--lg progression-modal');
    modal.dataset.testid = 'progression-choice-modal';
    modal.setAttribute('role', 'dialog');
    modal.setAttribute('aria-modal', 'true');

    const titleId = 'progression-modal-title';
    const titleText = state.level > 0
      ? `✨ Новый уровень ${state.level}! Выберите одно заклинание`
      : '✨ Новый уровень! Выберите одно заклинание';
    modal.setAttribute('aria-label', titleText);
    modal.setAttribute('aria-labelledby', titleId);
    modal.setAttribute('aria-describedby', 'progression-modal-hint');

    const header = el('div', 'modal__header');
    const title = el('h2', 'modal__title', titleText);
    title.id = titleId;
    header.append(title);

    const body = el('div', 'modal__body');
    const hint = el('p', 'progression-modal__hint', 'Выберите одно заклинание в награду за новый уровень. Выбор окончательный.');
    hint.id = 'progression-modal-hint';

    const grid = el('div', 'progression-choices');
    grid.setAttribute('role', 'group');
    grid.setAttribute('aria-label', 'Доступные заклинания');

    this.choiceButtons = [];
    for (const choice of choices) {
      const card = this.buildChoiceCard(offerId, choice);
      this.choiceButtons.push(card);
      grid.append(card);
    }

    const confirm = el('div', 'progression-confirm');
    const confirmation = el('p', 'progression-confirm__status');
    confirmation.dataset.testid = 'progression-choice-confirmation';
    confirmation.setAttribute('aria-live', 'polite');

    const confirmButton = button(
      'Подтвердить выбор',
      'btn btn--primary progression-confirm__button',
      () => this.confirmChoice(),
    );
    confirmButton.dataset.testid = 'progression-confirm-button';
    confirmButton.disabled = true;

    const laterButton = button('Позже', 'btn btn--ghost', () => this.postpone());
    laterButton.dataset.testid = 'progression-later-button';

    confirm.append(confirmation, laterButton, confirmButton);

    body.append(hint, grid, confirm);
    modal.append(header, body);
    backdrop.append(modal);

    this.backdrop = backdrop;
    this.modal = modal;
    this.confirmButton = confirmButton;
    this.confirmationText = confirmation;
    this.root.append(backdrop);

    this.updateSelectionPresentation();

    if (typeof this.choiceButtons[0]?.focus === 'function') {
      this.choiceButtons[0].focus();
    }
  }

  private buildChoiceCard(offerId: string, choice: ProgressionSpellChoice): HTMLButtonElement {
    const name = choice.name || choice.spellId;
    const iconKey = choice.iconKey || '✨';
    const card = button('', 'progression-choice', () => this.selectChoice(offerId, choice.spellId));
    card.dataset.testid = `progression-choice-${choice.spellId}`;
    card.disabled = this.session.isPending;
    card.setAttribute('aria-pressed', 'false');
    card.setAttribute('aria-label', choice.description ? `${name}. ${choice.description}` : name);

    const icon = el('span', 'progression-choice__icon', iconKey);
    icon.setAttribute('aria-hidden', 'true');
    const content = el('span', 'progression-choice__content');
    const category = progressionCategoryLabel(choice.category);
    if (category) {
      content.append(el('span', 'progression-choice__category', category));
    }
    content.append(el('span', 'progression-choice__name', name));
    if (choice.description) {
      content.append(el('span', 'progression-choice__description', choice.description));
    }
    card.append(icon, content);
    return card;
  }

  private selectChoice(offerId: string, spellId: string): void {
    if (this.destroyed || this.session.isPending) return;
    const state = worldStore.progression;
    if (!state || !state.offerId || state.offerId !== offerId) return;
    const availableSpellIds = state.spellChoices.map((choice) => choice.spellId);
    if (!this.session.select(offerId, spellId, availableSpellIds)) return;

    this.updateSelectionPresentation();
  }

  private confirmChoice(): void {
    if (this.destroyed) return;
    const request = this.session.confirm();
    if (!request) return;

    this.updatePendingPresentation();
    realtimeClient.selectProgressionSpell(request.offerId, request.spellId);
  }

  private updateSelectionPresentation(): void {
    const selectedSpellId = this.session.selectedSpellId;
    for (const card of this.choiceButtons) {
      const cardSpellId = card.dataset.testid?.replace(/^progression-choice-/, '') ?? '';
      const isSelected = Boolean(selectedSpellId) && cardSpellId === selectedSpellId;
      card.classList.toggle('is-selected', isSelected);
      card.setAttribute('aria-pressed', isSelected ? 'true' : 'false');
      card.disabled = this.session.isPending;
    }

    if (this.confirmButton) {
      this.confirmButton.disabled = this.session.isPending || !selectedSpellId;
    }

    if (this.confirmationText) {
      if (selectedSpellId) {
        const name = this.getSpellName(selectedSpellId);
        this.confirmationText.textContent = `Выбранное заклинание: ${name}. Выбор окончательный — после подтверждения изменить его нельзя.`;
        this.confirmationText.classList.add('is-selected');
      } else {
        this.confirmationText.textContent = 'Сначала выберите заклинание, затем нажмите «Подтвердить выбор».';
        this.confirmationText.classList.remove('is-selected');
      }
    }
  }

  private updatePendingPresentation(): void {
    for (const card of this.choiceButtons) card.disabled = true;
    if (this.confirmButton) this.confirmButton.disabled = true;
    if (this.modal) {
      this.modal.classList.add('is-pending');
      this.modal.setAttribute('aria-busy', 'true');
    }
  }

  private getSpellName(spellId: string): string {
    const state = worldStore.progression;
    const choice = state?.spellChoices.find((item) => item.spellId === spellId);
    return choice?.name || spellId;
  }

  private handleServerError(error: { fatal: boolean }): void {
    if (this.destroyed || !this.session.isPending || error.fatal) return;
    const state = worldStore.progression;
    if (!state || !state.offerId || state.offerId !== this.session.pendingOfferId) return;
    this.clearPending();
  }

  private clearPending(): void {
    this.session.clearPending();
    this.updateSelectionPresentation();
    if (this.modal) {
      this.modal.classList.remove('is-pending');
      this.modal.removeAttribute('aria-busy');
    }
  }

  private buildOfferKey(state: ProgressionState): string {
    const choices = state.spellChoices
      .map((choice) => `${choice.spellId}\u001f${choice.name}\u001f${choice.description}\u001f${choice.iconKey}\u001f${choice.category}`)
      .join('\u001e');
    return `${state.offerId}\u001d${state.level}\u001d${choices}`;
  }

  private removeModal(): void {
    this.backdrop?.remove();
    this.backdrop = null;
    this.modal = null;
    this.choiceButtons = [];
    this.confirmButton = null;
    this.confirmationText = null;
  }
}
