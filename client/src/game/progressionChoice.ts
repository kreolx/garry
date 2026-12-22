export interface ProgressionChoiceRequest {
  offerId: string;
  spellId: string;
}

export class ProgressionChoiceSession {
  private currentOfferId = '';
  private selectedSpellIdValue = '';
  private pending = false;
  private pendingOfferIdValue = '';

  get selectedSpellId(): string {
    return this.selectedSpellIdValue;
  }

  get isPending(): boolean {
    return this.pending;
  }

  get pendingOfferId(): string {
    return this.pendingOfferIdValue;
  }

  begin(offerId: string): void {
    this.currentOfferId = offerId;
    this.selectedSpellIdValue = '';
    this.pending = false;
    this.pendingOfferIdValue = '';
  }

  select(offerId: string, spellId: string, availableSpellIds: readonly string[]): boolean {
    if (this.pending) return false;
    if (!offerId || !this.currentOfferId || offerId !== this.currentOfferId) return false;
    if (!spellId) return false;
    if (!Array.isArray(availableSpellIds) || !availableSpellIds.includes(spellId)) return false;

    this.selectedSpellIdValue = spellId;
    return true;
  }

  confirm(): ProgressionChoiceRequest | null {
    if (this.pending) return null;
    if (!this.currentOfferId || !this.selectedSpellIdValue) return null;

    this.pending = true;
    this.pendingOfferIdValue = this.currentOfferId;
    return { offerId: this.currentOfferId, spellId: this.selectedSpellIdValue };
  }

  clearPending(): void {
    this.pending = false;
    this.pendingOfferIdValue = '';
  }

  clear(): void {
    this.currentOfferId = '';
    this.selectedSpellIdValue = '';
    this.pending = false;
    this.pendingOfferIdValue = '';
  }
}
