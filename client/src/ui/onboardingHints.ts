import { button, el } from './dom';

export interface OnboardingHintTarget {
  testId: string;
  label: string;
}

interface ResolvedHint {
  target: OnboardingHintTarget;
  element: HTMLElement;
}

const CALLOUT_GAP = 14;
const CALLOUT_MARGIN = 12;

/**
 * First-entry coachmark overlay: dims the screen and walks the player through
 * HUD buttons one at a time. Targets that are missing or invisible (for example
 * the fullscreen toggle on unsupported browsers) are skipped automatically.
 */
export class OnboardingHints {
  private readonly root: HTMLElement;
  private readonly targets: OnboardingHintTarget[];
  private onComplete?: () => void;
  private overlay: HTMLElement | null = null;
  private highlight: HTMLElement | null = null;
  private callout: HTMLElement | null = null;
  private calloutLabel: HTMLElement | null = null;
  private calloutArrow: HTMLElement | null = null;
  private calloutButton: HTMLButtonElement | null = null;
  private counter: HTMLElement | null = null;
  private resolved: ResolvedHint[] = [];
  private index = 0;
  private started = false;

  constructor(root: HTMLElement, targets: OnboardingHintTarget[], onComplete?: () => void) {
    this.root = root;
    this.targets = targets;
    this.onComplete = onComplete;
  }

  start(onComplete?: () => void): void {
    if (onComplete) this.onComplete = onComplete;
    if (this.started) return;
    this.started = true;
    this.resolved = this.resolveTargets();
    if (this.resolved.length === 0) {
      this.finish();
      return;
    }
    this.index = 0;
    this.overlay = el('div', 'onboarding-hints');
    this.overlay.dataset.testid = 'onboarding-hints';

    this.highlight = el('div', 'onboarding-hints__highlight');
    this.callout = el('div', 'onboarding-hints__callout');
    this.callout.setAttribute('role', 'dialog');
    this.calloutArrow = el('div', 'onboarding-hints__arrow');
    const body = el('div', 'onboarding-hints__body');
    this.counter = el('div', 'onboarding-hints__step');
    this.calloutLabel = el('div', 'onboarding-hints__label');
    body.append(this.counter, this.calloutLabel);
    const actions = el('div', 'onboarding-hints__actions');
    this.calloutButton = button('Далее', 'btn btn--sm btn--primary', () => this.next());
    this.calloutButton.dataset.testid = 'onboarding-hints-next';
    actions.append(this.calloutButton);
    this.callout.append(this.calloutArrow, body, actions);

    this.overlay.append(this.highlight, this.callout);
    this.root.append(this.overlay);
    window.addEventListener('resize', this.handleResize);
    this.renderCurrent();
  }

  destroy(): void {
    window.removeEventListener('resize', this.handleResize);
    this.overlay?.remove();
    this.overlay = null;
    this.highlight = null;
    this.callout = null;
    this.calloutLabel = null;
    this.calloutArrow = null;
    this.calloutButton = null;
    this.counter = null;
    this.resolved = [];
    this.started = false;
  }

  private resolveTargets(): ResolvedHint[] {
    const result: ResolvedHint[] = [];
    for (const target of this.targets) {
      const element = this.findTarget(target.testId);
      if (!element) continue;
      const rect = element.getBoundingClientRect();
      if (rect.width <= 0 || rect.height <= 0) continue;
      result.push({ target, element });
    }
    return result;
  }

  private findTarget(testId: string): HTMLElement | null {
    const selector = `[data-testid="${testId.replace(/"/g, '\\"')}"]`;
    const node = document.querySelector(selector);
    return node instanceof HTMLElement ? node : null;
  }

  private readonly handleResize = (): void => {
    this.renderCurrent();
  };

  private next(): void {
    this.index += 1;
    while (this.index < this.resolved.length) {
      const current = this.resolved[this.index];
      if (current.element.isConnected) break;
      this.index += 1;
    }
    if (this.index >= this.resolved.length) {
      this.finish();
      return;
    }
    this.renderCurrent();
  }

  private finish(): void {
    const callback = this.onComplete;
    this.destroy();
    callback?.();
  }

  private renderCurrent(): void {
    if (!this.overlay || !this.highlight || !this.callout) return;
    let current = this.resolved[this.index];
    if (!current) {
      this.finish();
      return;
    }
    if (!current.element.isConnected) {
      // Target vanished (for example HUD rebuilt): try to re-resolve or skip.
      const replacement = this.findTarget(current.target.testId);
      if (!replacement) {
        this.next();
        return;
      }
      current = { target: current.target, element: replacement };
      this.resolved[this.index] = current;
    }
    const rect = current.element.getBoundingClientRect();
    if (rect.width <= 0 || rect.height <= 0) {
      this.next();
      return;
    }

    const padding = 6;
    const left = Math.max(0, rect.left - padding);
    const top = Math.max(0, rect.top - padding);
    const width = Math.min(window.innerWidth - left, rect.width + padding * 2);
    const height = Math.min(window.innerHeight - top, rect.height + padding * 2);

    Object.assign(this.highlight.style, {
      left: `${left}px`,
      top: `${top}px`,
      width: `${width}px`,
      height: `${height}px`,
    });

    if (this.calloutLabel) this.calloutLabel.textContent = current.target.label;
    if (this.counter) this.counter.textContent = `${this.index + 1} / ${this.resolved.length}`;
    const isLast = this.index === this.resolved.length - 1;
    if (this.calloutButton) this.calloutButton.textContent = isLast ? 'Понятно' : 'Далее';

    this.callout.classList.remove('onboarding-hints__callout--above', 'onboarding-hints__callout--below');
    this.callout.style.visibility = 'hidden';
    this.callout.style.left = '0px';
    this.callout.style.top = '0px';

    const viewportWidth = window.innerWidth;
    const viewportHeight = window.innerHeight;
    const calloutRect = this.callout.getBoundingClientRect();
    const calloutWidth = calloutRect.width || Math.min(300, viewportWidth - CALLOUT_MARGIN * 2);
    const calloutHeight = calloutRect.height || 120;

    const fitsBelow = top + height + CALLOUT_GAP + calloutHeight <= viewportHeight - CALLOUT_MARGIN;
    const placeAbove = !fitsBelow && top - CALLOUT_GAP - calloutHeight >= CALLOUT_MARGIN;

    let calloutLeft = left + width / 2 - calloutWidth / 2;
    calloutLeft = Math.min(Math.max(CALLOUT_MARGIN, calloutLeft), viewportWidth - CALLOUT_MARGIN - calloutWidth);
    const calloutTop = placeAbove
      ? Math.max(CALLOUT_MARGIN, top - CALLOUT_GAP - calloutHeight)
      : Math.min(viewportHeight - CALLOUT_MARGIN - calloutHeight, top + height + CALLOUT_GAP);

    this.callout.classList.add(placeAbove ? 'onboarding-hints__callout--above' : 'onboarding-hints__callout--below');
    this.callout.style.left = `${Math.max(0, calloutLeft)}px`;
    this.callout.style.top = `${Math.max(0, calloutTop)}px`;
    if (this.calloutArrow) {
      const targetCenter = left + width / 2;
      const arrowLeft = Math.min(Math.max(16, targetCenter - Math.max(0, calloutLeft) - 7), calloutWidth - 30);
      this.calloutArrow.style.left = `${arrowLeft}px`;
    }
    this.callout.style.visibility = 'visible';
  }
}
