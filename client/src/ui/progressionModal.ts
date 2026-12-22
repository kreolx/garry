import type { ProgressionState, ProgressionSpellChoice } from '../generated/game';
import { getActiveProgressionOffer } from '../game/progression';
import { worldStore } from '../game/worldStore';
import { realtimeClient } from '../net/connection';
import { button, el } from './dom';

export class ProgressionModal {
  private readonly root: HTMLElement;
  private readonly unsubscribers: Array<() => void> = [];
  private backdrop: HTMLElement | null = null;
  private modal: HTMLElement | null = null;
  private choiceButtons: HTMLButtonElement[] = [];
  private offerKey = '';
  private pending = false;
  private pendingOfferId = '';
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
    this.pending = false;
    this.pendingOfferId = '';
    this.offerKey = '';
    this.removeModal();
  }

  private handleProgression(state: ProgressionState | null): void {
    if (this.destroyed) return;
    const offer = getActiveProgressionOffer(state);
    if (!offer || !state) {
      this.offerKey = '';
      this.pending = false;
      this.pendingOfferId = '';
      this.removeModal();
      return;
    }

    const nextKey = this.buildOfferKey(state);
    if (nextKey !== this.offerKey || !this.modal) {
      this.offerKey = nextKey;
      this.pending = false;
      this.pendingOfferId = '';
      this.render(state, offer.offerId, offer.choices);
      return;
    }
    // Durable idempotent offer: a fresh authoritative state for the same
    // pending offer (e.g. after reconnect) must leave the dialog retryable.
    if (this.pending) {
      this.clearPending();
    }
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

    body.append(hint, grid);
    modal.append(header, body);
    backdrop.append(modal);

    this.backdrop = backdrop;
    this.modal = modal;
    this.root.append(backdrop);

    if (typeof this.choiceButtons[0]?.focus === 'function') {
      this.choiceButtons[0].focus();
    }
  }

  private buildChoiceCard(offerId: string, choice: ProgressionSpellChoice): HTMLButtonElement {
    const name = choice.name || choice.spellId;
    const iconKey = choice.iconKey || '✨';
    const card = button('', 'progression-choice', () => this.choose(offerId, choice.spellId));
    card.dataset.testid = `progression-choice-${choice.spellId}`;
    card.disabled = this.pending;
    card.setAttribute('aria-label', choice.description ? `${name}. ${choice.description}` : name);

    const icon = el('span', 'progression-choice__icon', iconKey);
    icon.setAttribute('aria-hidden', 'true');
    const content = el('span', 'progression-choice__content');
    if (choice.category) {
      content.append(el('span', 'progression-choice__category', choice.category));
    }
    content.append(el('span', 'progression-choice__name', name));
    if (choice.description) {
      content.append(el('span', 'progression-choice__description', choice.description));
    }
    card.append(icon, content);
    return card;
  }

  private choose(offerId: string, spellId: string): void {
    if (this.destroyed || this.pending) return;
    const state = worldStore.progression;
    if (!state || !state.offerId || state.offerId !== offerId) return;
    if (!state.spellChoices.some((choice) => choice.spellId === spellId)) return;

    this.pending = true;
    this.pendingOfferId = offerId;
    for (const card of this.choiceButtons) card.disabled = true;
    if (this.modal) {
      this.modal.classList.add('is-pending');
      this.modal.setAttribute('aria-busy', 'true');
    }
    realtimeClient.selectProgressionSpell(offerId, spellId);
  }

  private handleServerError(error: { fatal: boolean }): void {
    if (this.destroyed || !this.pending || error.fatal) return;
    const state = worldStore.progression;
    if (!state || !state.offerId || state.offerId !== this.pendingOfferId) return;
    this.clearPending();
  }

  private clearPending(): void {
    this.pending = false;
    this.pendingOfferId = '';
    for (const card of this.choiceButtons) card.disabled = false;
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
  }
}
