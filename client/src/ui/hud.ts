import { ErrorCode } from '../generated/game';
import { worldStore } from '../game/worldStore';
import { InteractionTarget } from '../scenes/WorldScene';
import { AudioManager } from '../audio/audio';
import { button, clear, el, formatNumber, setHidden } from './dom';
import { isFullscreenActive, isFullscreenSupported, toggleFullscreen } from './fullscreen';

export interface HudActions {
  onOpenInventory: () => void;
  onOpenWardrobe: () => void;
  onOpenGames: () => void;
  onOpenMap: () => void;
  onOpenSpells: () => void;
  onOpenMenu: () => void;
  onOpenPayments: () => void;
  paymentsLabel?: string | null;
  paymentsTestId?: string;
  onInteract: () => void;
  onClearPreferredInstance: () => void;
}

export class Hud {
  private readonly root: HTMLElement;
  private readonly audio: AudioManager;
  private readonly actions: HudActions;
  private statusDot!: HTMLElement;
  private statusText!: HTMLElement;
  private healthChip!: HTMLElement;
  private latencyChip!: HTMLElement;
  private instanceChip!: HTMLButtonElement;
  private instanceNotice!: HTMLElement;
  private galleonsText!: HTMLElement;
  private ticketsText!: HTMLElement;
  private spellBarSlots: HTMLButtonElement[] = [];
  private spellIcons: HTMLSpanElement[] = [];
  private spellCooldownOverlays: HTMLDivElement[] = [];
  private cooldownRaf = 0;
  private spellButton?: HTMLButtonElement;
  private fullscreenButton?: HTMLButtonElement;
  private promptBox!: HTMLElement;
  private promptKey!: HTMLElement;
  private promptLabel!: HTMLElement;
  private effectsBox!: HTMLElement;
  private toastStack!: HTMLElement;
  private unsubscribers: Array<() => void> = [];
  private promptButton?: HTMLButtonElement;
  private walletEl: HTMLElement | null = null;
  private paymentButton: HTMLButtonElement | null = null;
  private destroyed = false;
  private lastEffectSignature = '';
  private isTouchMode = false;
  private lastStatusDotClass = '';
  private lastStatusText = '';
  private lastLatencyText = '— ms';
  private lastHealthText = '';
  private lastInstanceChipText = '';
  private lastInstanceNoticeText = '';
  private lastInstanceNoticeHidden: boolean | null = null;
  private lastGalleonsText = '';
  private lastTicketsText = '';
  private downedAtMs: number | null = null;
  private downedOverlay: HTMLElement | null = null;
  private downedCountEl: HTMLElement | null = null;
  private lastDownedCountText = '';
  private readonly onFullscreenChange = (): void => {
    this.refreshFullscreenButton();
  };

  constructor(root: HTMLElement, audio: AudioManager, actions: HudActions) {
    this.root = root;
    this.audio = audio;
    this.actions = actions;
  }

  mount(): void {
    clear(this.root);
    this.destroyed = false;
    this.walletEl = null;
    this.paymentButton = null;
    this.downedAtMs = null;
    this.downedOverlay = null;
    this.downedCountEl = null;
    this.lastDownedCountText = '';
    const hud = el('div', 'hud');

    const topLeft = el('div', 'hud-top-left');
    const chipRow = el('div', 'hud-chip-row');
    const statusChip = el('div', 'chip');
    statusChip.dataset.testid = 'hud-status';
    this.statusDot = el('span', 'status-dot');
    this.statusText = el('span', '', 'Подключение…');
    statusChip.append(this.statusDot, this.statusText);

    this.healthChip = el('div', 'chip', '❤ —/—');
    this.healthChip.dataset.testid = 'hud-health';

    this.latencyChip = el('div', 'chip hud-latency', '— ms');
    this.instanceChip = button('Экземпляр: …', 'chip chip--button', () => this.showInstanceInfo());
    this.instanceChip.title = 'Нажмите, чтобы скопировать ID экземпляра';
    this.instanceChip.dataset.testid = 'hud-instance';

    const clearInstanceBtn = button('Сменить / без друга', 'chip chip--button', () => this.actions.onClearPreferredInstance());
    clearInstanceBtn.title = 'Войти без предпочитаемого экземпляра';
    clearInstanceBtn.dataset.testid = 'hud-clear-instance';

    chipRow.append(statusChip, this.healthChip, this.latencyChip, this.instanceChip, clearInstanceBtn);
    this.instanceNotice = el('div', 'hud-instance-notice');
    this.instanceNotice.hidden = true;
    topLeft.append(chipRow, this.instanceNotice);

    const topRight = el('div', 'hud-top-right');
    const hudWallet = el('div', 'hud-wallet');
    const wallet = el('div', 'wallet-pill');
    const walletRow = el('div', 'wallet-pill__row');
    const galleons = el('span', 'wallet-pill__item');
    galleons.textContent = '🪙 ';
    this.galleonsText = el('span', '', '—');
    this.galleonsText.dataset.testid = 'hud-galleons';
    galleons.append(this.galleonsText, el('span', 'hint', 'гал.'));
    const tickets = el('span', 'wallet-pill__item');
    tickets.textContent = '🎟 ';
    this.ticketsText = el('span', '', '—');
    this.ticketsText.dataset.testid = 'hud-tickets';
    tickets.append(this.ticketsText, el('span', 'hint', 'бил.'));
    walletRow.append(galleons, tickets);
    wallet.append(walletRow);
    this.walletEl = wallet;
    hudWallet.append(wallet);
    topRight.append(hudWallet);

    const bottom = el('div', 'hud-bottom');
    const spellBar = el('div', 'hud-spellbar');
    spellBar.dataset.testid = 'hud-spellbar';
    this.spellBarSlots = [];
    this.spellIcons = [];
    this.spellCooldownOverlays = [];
    for (let i = 0; i < worldStore.SPELL_BAR_SIZE; i += 1) {
      const index = i;
      let suppressNextClick = false;
      const chooseSlot = (): void => {
        if ((worldStore.spellBar[index] || '') !== '') {
          worldStore.selectBarSlot(index);
        } else {
          this.actions.onOpenSpells();
        }
      };
      const slot = button('', 'hud-spellbar__slot', () => {
        if (suppressNextClick) {
          suppressNextClick = false;
          return;
        }
        chooseSlot();
      });
      slot.addEventListener('pointerdown', (event) => {
        if (event.pointerType === 'mouse') return;
        suppressNextClick = true;
        event.preventDefault();
        event.stopPropagation();
        chooseSlot();
      });
      slot.dataset.testid = `hud-spellbar-slot-${index}`;
      const icon = el('span', 'hud-spellbar__icon');
      const cooldown = el('div', 'hud-spellbar__cooldown');
      slot.append(icon, cooldown);
      this.spellIcons.push(icon);
      this.spellCooldownOverlays.push(cooldown);
      spellBar.append(slot);
      this.spellBarSlots.push(slot);
    }

    let suppressSpellClick = false;
    const openSpells = (): void => this.actions.onOpenSpells();
    this.spellButton = button('', 'btn hud-spell-btn', () => {
      if (suppressSpellClick) {
        suppressSpellClick = false;
        return;
      }
      openSpells();
    });
    this.spellButton.addEventListener('pointerdown', (event) => {
      if (event.pointerType === 'mouse') return;
      suppressSpellClick = true;
      event.preventDefault();
      event.stopPropagation();
      openSpells();
    });
    const spellIcon = el('span', 'hud-nav__icon', '📖');
    spellIcon.setAttribute('aria-hidden', 'true');
    this.spellButton.append(spellIcon);
    this.spellButton.dataset.testid = 'hud-spells';
    this.spellButton.setAttribute('aria-label', 'Книга заклинаний');
    this.spellButton.title = 'Книга заклинаний';
    spellBar.append(this.spellButton);

    const nav = el('div', 'hud-nav');
    const navDefs: Array<[string, string, string, () => void]> = [
      ['🎒', 'Инвентарь', 'hud-inventory', () => this.actions.onOpenInventory()],
      ['🎲', 'Игры', 'hud-games', () => this.actions.onOpenGames()],
      ['🗺️', 'Карта', 'hud-map', () => this.actions.onOpenMap()],
      ['👕', 'Гардероб', 'hud-wardrobe', () => this.actions.onOpenWardrobe()],
      ['⚙️', 'Меню', 'hud-menu', () => this.actions.onOpenMenu()],
    ];
    for (const [icon, label, testId, onClick] of navDefs) {
      const btn = button('', 'btn', onClick);
      const iconSpan = el('span', 'hud-nav__icon', icon);
      iconSpan.setAttribute('aria-hidden', 'true');
      btn.append(iconSpan);
      btn.setAttribute('aria-label', label);
      btn.title = label;
      btn.dataset.testid = testId;
      nav.append(btn);
    }
    if (isFullscreenSupported()) {
      this.fullscreenButton = button('', 'btn hud-fullscreen-btn', () => {
        void toggleFullscreen().then(() => this.refreshFullscreenButton());
      });
      const fullscreenIcon = el('span', 'hud-nav__icon', '⛶');
      fullscreenIcon.setAttribute('aria-hidden', 'true');
      this.fullscreenButton.append(fullscreenIcon);
      this.fullscreenButton.dataset.testid = 'hud-fullscreen';
      nav.append(this.fullscreenButton);
      document.addEventListener('fullscreenchange', this.onFullscreenChange);
      this.refreshFullscreenButton();
    }
    bottom.append(nav);

    this.effectsBox = el('div', 'hud-effects');
    this.promptBox = el('div', 'hud-prompt');
    this.promptBox.dataset.testid = 'hud-prompt';
    this.promptBox.hidden = true;
    this.promptKey = el('span', 'hud-prompt__key', 'E');
    this.promptLabel = el('span', '', '');
    this.promptLabel.dataset.testid = 'hud-prompt-label';
    this.promptButton = button('Действие', 'btn btn--sm btn--primary', () => this.actions.onInteract());
    this.promptButton.dataset.testid = 'hud-prompt-action';
    this.promptBox.append(this.promptKey, this.promptLabel, this.promptButton);

    this.toastStack = el('div', 'toast-stack');

    hud.append(topLeft, topRight, this.effectsBox, spellBar, bottom, this.promptBox, this.toastStack);
    this.root.append(hud);
    if (this.actions.paymentsLabel) {
      this.setPayments(this.actions.paymentsLabel, this.actions.paymentsTestId);
    }

    this.unsubscribers.push(
      worldStore.on('status', () => this.refreshStatus()),
      worldStore.on('instance', () => this.refreshInstance()),
      worldStore.on('wallet', () => this.refreshWallet()),
      worldStore.on('magic', () => this.refreshMagic()),
      worldStore.on('magic-selection', () => this.refreshMagic()),
      worldStore.on('spell-bar', () => this.refreshMagic()),
      worldStore.on('notice', ({ message, tone }) => this.toast(message, tone)),
      worldStore.on('error', (err) => {
        if (err.code === ErrorCode.INSUFFICIENT_FUNDS) {
          this.toast('Недостаточно галлеонов для этой операции.', 'warning');
        } else if (err.code === ErrorCode.INSUFFICIENT_MANA) {
          this.toast('Недостаточно маны для заклинания. Подождите восстановления или используйте еду и зелья.', 'warning');
        } else if (err.code === ErrorCode.INSTANCE_FULL || err.code === ErrorCode.INSTANCE_NOT_FOUND) {
          this.refreshInstance();
          this.toast(worldStore.instanceNotice, 'warning');
        } else if (err.fatal) {
          this.toast(err.message, 'error');
        }
      }),
      worldStore.on('purchase', (result) => {
        if (result.success) {
          this.audio.play('purchase');
          this.toast('Покупка выполнена!', 'success');
        }
      }),
      worldStore.on('action', (result) => {
        const message = result.message.trim();
        if (!message) return;
        if (!/[А-Яа-яЁё]/.test(message)) return;
        const isSnowballRateLimit = result.errorCode === ErrorCode.RATE_LIMITED && /снеж/i.test(message);
        if (isSnowballRateLimit) return;
        if (!result.success) {
          this.toast(message, 'warning');
        } else {
          this.toast(message, 'success');
        }
      }),
    );

    this.refreshStatus();
    this.refreshHealth();
    this.refreshInstance();
    this.refreshWallet();
    this.refreshMagic();
    this.cooldownRaf = requestAnimationFrame(this.cooldownFrame);
  }

  private refreshFullscreenButton(): void {
    if (!this.fullscreenButton) return;
    const label = isFullscreenActive() ? 'Выйти из полноэкранного режима' : 'Во весь экран';
    this.fullscreenButton.setAttribute('aria-label', label);
    this.fullscreenButton.title = label;
  }

  private readonly cooldownFrame = (): void => {
    if (this.destroyed) return;
    const now = performance.now();
    for (let i = 0; i < this.spellBarSlots.length; i += 1) {
      const overlay = this.spellCooldownOverlays[i];
      if (!overlay) continue;
      const spellId = worldStore.spellBar[i] || '';
      const cd = spellId ? worldStore.getSpellCooldown(spellId) : null;
      if (cd && now < cd.endsAt) {
        const total = Math.max(1, cd.endsAt - cd.startedAt);
        const frac = Math.min(1, Math.max(0, (cd.endsAt - now) / total));
        overlay.style.setProperty('--cd', `${frac * 360}deg`);
        overlay.classList.add('is-active');
      } else {
        overlay.classList.remove('is-active');
      }
    }
    this.cooldownRaf = requestAnimationFrame(this.cooldownFrame);
  };

  private refreshMagic(): void {
    const selectedId = worldStore.selectedSpellId;
    const bar = worldStore.spellBar;
    for (let i = 0; i < this.spellBarSlots.length; i += 1) {
      const slot = this.spellBarSlots[i];
      const spellId = bar[i] || '';
      const spell = spellId
        ? worldStore.magic?.spells.find((candidate) => candidate.spellId === spellId && candidate.learned)
        : undefined;
      const isActive = Boolean(spell && spell.spellId === selectedId);
      this.spellIcons[i].textContent = spell ? spell.iconKey : '·';
      slot.classList.toggle('is-active', isActive);
      slot.classList.toggle('is-empty', !spell);
      slot.setAttribute('aria-pressed', String(isActive));
      const label = spell ? `Заклинание: ${spell.name}` : 'Пустая ячейка';
      slot.setAttribute('aria-label', label);
      slot.title = spell ? spell.name : 'Пустая ячейка — открыть книгу заклинаний';
    }
    const selected = worldStore.getSelectedSpell();
    if (this.spellButton) {
      const label = selected ? `Книга заклинаний. Выбрано: ${selected.name}` : 'Книга заклинаний';
      this.spellButton.setAttribute('aria-label', label);
      this.spellButton.title = label;
    }
  }

  setPayments(label: string | null, testId = 'hud-payments'): void {
    if (this.destroyed || !this.walletEl) return;
    if (!label) {
      this.paymentButton?.remove();
      this.paymentButton = null;
      return;
    }
    if (!this.paymentButton || this.paymentButton.parentElement !== this.walletEl) {
      this.paymentButton?.remove();
      this.paymentButton = button('Пополнить баланс', 'wallet-topup-link', () => this.actions.onOpenPayments());
      this.walletEl.append(this.paymentButton);
    }
    this.paymentButton.dataset.testid = testId || 'hud-payments';
  }

  setTouchMode(isTouch: boolean): void {
    this.isTouchMode = isTouch;
    if (this.promptButton) this.promptButton.hidden = !isTouch;
    this.promptKey.hidden = isTouch;
  }

  setPrompt(target: InteractionTarget | null): void {
    if (!target) {
      this.promptBox.hidden = true;
      return;
    }
    const informational = target.type === 'info';
    this.promptBox.hidden = false;
    this.promptLabel.textContent = target.label;
    this.promptKey.hidden = this.isTouchMode || informational;
    if (this.promptButton) this.promptButton.hidden = !this.isTouchMode || informational;
    this.promptKey.textContent = 'E';
  }

  toast(message: string, tone: 'info' | 'success' | 'warning' | 'error' = 'info', durationMs = 4200): void {
    if (!message) return;
    const node = el('div', `toast toast--${tone}`, message);
    node.dataset.testid = 'toast';
    this.toastStack.append(node);
    while (this.toastStack.childElementCount > 4) {
      this.toastStack.firstElementChild?.remove();
    }
    setTimeout(() => {
      node.style.opacity = '0';
      setTimeout(() => node.remove(), 250);
    }, durationMs);
  }

  update(): void {
    const now = performance.now();
    worldStore.pruneEffects(now);
    const signature = worldStore.activeEffects.map((e) => `${e.key}:${Math.ceil((e.expiresAt - now) / 1000)}`).join('|');
    if (signature !== this.lastEffectSignature) {
      this.lastEffectSignature = signature;
      clear(this.effectsBox);
      for (const effect of worldStore.activeEffects) {
        const remain = Math.max(0, Math.ceil((effect.expiresAt - now) / 1000));
        this.effectsBox.append(el('div', 'effect-badge', `${effect.text} (${remain}с)`));
      }
    }
    if (worldStore.status === 'connected' && worldStore.latencyMs > 0) {
      const latencyText = `${worldStore.latencyMs} ms`;
      if (latencyText !== this.lastLatencyText) {
        this.lastLatencyText = latencyText;
        this.latencyChip.textContent = latencyText;
      }
    }
    this.refreshHealth();
    this.updateDownedOverlay(now);
  }

  private ensureDownedOverlay(): void {
    if (this.downedOverlay) return;
    const overlay = el('div');
    overlay.dataset.testid = 'hud-downed';
    Object.assign(overlay.style, {
      position: 'fixed',
      inset: '0',
      display: 'none',
      flexDirection: 'column',
      alignItems: 'center',
      justifyContent: 'center',
      gap: '10px',
      background: 'rgba(15, 23, 42, 0.72)',
      color: '#fef2f2',
      zIndex: '1000',
      pointerEvents: 'none',
      textAlign: 'center',
      fontFamily: 'system-ui, sans-serif',
    });
    const title = el('div', '', 'Вас ранило');
    title.style.fontSize = '42px';
    title.style.fontWeight = '800';
    title.style.textShadow = '0 4px 18px rgba(0, 0, 0, 0.65)';
    const count = el('div', '', 'Телепортация через 3');
    count.dataset.testid = 'hud-downed-count';
    count.style.fontSize = '20px';
    count.style.color = '#fecaca';
    overlay.append(title, count);
    this.root.append(overlay);
    this.downedOverlay = overlay;
    this.downedCountEl = count;
  }

  private updateDownedOverlay(now: number): void {
    const self = worldStore.selfState;
    const hasHealth = Boolean(self && Number.isFinite(self.healthMax) && self.healthMax > 0);
    const downed = hasHealth && (self?.healthCurrent ?? 0) <= 0;
    if (!downed) {
      this.downedAtMs = null;
      if (this.downedOverlay) this.downedOverlay.style.display = 'none';
      return;
    }
    if (this.downedAtMs === null) {
      this.downedAtMs = now;
      this.ensureDownedOverlay();
    }
    const overlay = this.downedOverlay;
    if (!overlay) return;
    overlay.style.display = 'flex';
    const elapsed = now - this.downedAtMs;
    const remaining = Math.max(1, Math.ceil((3000 - elapsed) / 1000));
    const countText = `Телепортация через ${remaining}`;
    if (this.lastDownedCountText !== countText) {
      this.lastDownedCountText = countText;
      if (this.downedCountEl) this.downedCountEl.textContent = countText;
    }
  }

  private refreshHealth(): void {
    const self = worldStore.selfState;
    let healthText = '❤ —/—';
    if (self && Number.isFinite(self.healthMax) && self.healthMax > 0) {
      const clamped = Math.min(self.healthMax, Math.max(0, self.healthCurrent ?? 0));
      healthText = `❤ ${Math.floor(clamped)}/${Math.round(self.healthMax)}`;
    }
    if (healthText !== this.lastHealthText) {
      this.lastHealthText = healthText;
      this.healthChip.textContent = healthText;
    }
  }

  private refreshStatus(): void {
    const { status, statusMessage } = worldStore;
    const ok = status === 'connected';
    const warn = status === 'reconnecting' || status === 'connecting' || status === 'joining' || status === 'transferring';
    const dotClass = `status-dot ${ok ? 'status-dot--ok' : warn ? 'status-dot--warn' : 'status-dot--err'}`;
    if (dotClass !== this.lastStatusDotClass) {
      this.lastStatusDotClass = dotClass;
      this.statusDot.className = dotClass;
    }
    const label = ok
      ? `В сети · ${worldStore.connectedPlayers || 1} игр.`
      : statusMessage || 'Нет соединения';
    if (label !== this.lastStatusText) {
      this.lastStatusText = label;
      this.statusText.textContent = label;
    }
  }

  private refreshInstance(): void {
    const inst = worldStore.instance;
    const chipText = inst ? `📍 ${inst.instanceId}` : '📍 Нет экземпляра';
    if (chipText !== this.lastInstanceChipText) {
      this.lastInstanceChipText = chipText;
      this.instanceChip.textContent = chipText;
    }
    let noticeText = '';
    let noticeHidden = true;
    if (worldStore.instanceNotice) {
      noticeHidden = false;
      noticeText = worldStore.instanceNotice;
    } else if (worldStore.preferredInstanceId && inst && inst.instanceId !== worldStore.preferredInstanceId) {
      noticeHidden = false;
      noticeText = `Запрошенный экземпляр «${worldStore.preferredInstanceId}» недоступен или отличается от назначенного «${inst.instanceId}».`;
    }
    if (noticeHidden !== this.lastInstanceNoticeHidden) {
      this.lastInstanceNoticeHidden = noticeHidden;
      this.instanceNotice.hidden = noticeHidden;
    }
    if (!noticeHidden && noticeText !== this.lastInstanceNoticeText) {
      this.lastInstanceNoticeText = noticeText;
      this.instanceNotice.textContent = noticeText;
    }
  }

  private refreshWallet(): void {
    const galleons = worldStore.wallet ? formatNumber(worldStore.wallet.galleons) : '—';
    if (galleons !== this.lastGalleonsText) {
      this.lastGalleonsText = galleons;
      this.galleonsText.textContent = galleons;
    }
    const tickets = worldStore.wallet ? formatNumber(worldStore.wallet.tickets) : '—';
    if (tickets !== this.lastTicketsText) {
      this.lastTicketsText = tickets;
      this.ticketsText.textContent = tickets;
    }
  }

  private async showInstanceInfo(): Promise<void> {
    const inst = worldStore.instance;
    if (!inst) return;
    try {
      await navigator.clipboard.writeText(inst.instanceId);
      this.toast(`ID экземпляра «${inst.instanceId}» скопирован. Передайте его другу для совместной игры!`, 'success');
    } catch {
      this.toast(`ID вашего экземпляра: ${inst.instanceId} (район ${inst.districtId}).`, 'info', 7000);
    }
  }

  destroy(): void {
    this.destroyed = true;
    for (const u of this.unsubscribers) u();
    this.unsubscribers = [];
    document.removeEventListener('fullscreenchange', this.onFullscreenChange);
    setHidden(this.root, true);
    clear(this.root);
    this.paymentButton = null;
    this.walletEl = null;
    if (this.cooldownRaf) cancelAnimationFrame(this.cooldownRaf);
    this.cooldownRaf = 0;
    this.spellIcons = [];
    this.spellCooldownOverlays = [];
    this.spellBarSlots = [];
    this.spellButton = undefined;
    this.downedAtMs = null;
    this.downedOverlay = null;
    this.downedCountEl = null;
    this.lastDownedCountText = '';
  }
}
