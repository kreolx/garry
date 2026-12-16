import { ErrorCode } from '../generated/game';
import { worldStore } from '../game/worldStore';
import { InteractionTarget } from '../scenes/WorldScene';
import { AudioManager } from '../audio/audio';
import { button, clear, el, formatNumber, setHidden } from './dom';

export interface HudActions {
  onOpenShop: () => void;
  onOpenInventory: () => void;
  onOpenWardrobe: () => void;
  onOpenGames: () => void;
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
  private latencyChip!: HTMLElement;
  private instanceChip!: HTMLButtonElement;
  private instanceNotice!: HTMLElement;
  private galleonsText!: HTMLElement;
  private ticketsText!: HTMLElement;
  private manaText!: HTMLElement;
  private manaBarFill!: HTMLElement;
  private spellButton?: HTMLButtonElement;
  private promptBox!: HTMLElement;
  private promptKey!: HTMLElement;
  private promptLabel!: HTMLElement;
  private effectsBox!: HTMLElement;
  private toastStack!: HTMLElement;
  private unsubscribers: Array<() => void> = [];
  private promptButton?: HTMLButtonElement;
  private lastEffectSignature = '';
  private isTouchMode = false;
  private lastStatusDotClass = '';
  private lastStatusText = '';
  private lastLatencyText = '— ms';
  private lastInstanceChipText = '';
  private lastInstanceNoticeText = '';
  private lastInstanceNoticeHidden: boolean | null = null;
  private lastGalleonsText = '';
  private lastTicketsText = '';
  private lastManaText = '';
  private lastManaWidth = '';

  constructor(root: HTMLElement, audio: AudioManager, actions: HudActions) {
    this.root = root;
    this.audio = audio;
    this.actions = actions;
  }

  mount(): void {
    clear(this.root);
    const hud = el('div', 'hud');

    const topLeft = el('div', 'hud-top-left');
    const chipRow = el('div', 'hud-chip-row');
    const statusChip = el('div', 'chip');
    statusChip.dataset.testid = 'hud-status';
    this.statusDot = el('span', 'status-dot');
    this.statusText = el('span', '', 'Подключение…');
    statusChip.append(this.statusDot, this.statusText);

    this.latencyChip = el('div', 'chip hud-latency', '— ms');
    this.instanceChip = button('Экземпляр: …', 'chip chip--button', () => this.showInstanceInfo());
    this.instanceChip.title = 'Нажмите, чтобы скопировать ID экземпляра';
    this.instanceChip.dataset.testid = 'hud-instance';

    const clearInstanceBtn = button('Сменить / без друга', 'chip chip--button', () => this.actions.onClearPreferredInstance());
    clearInstanceBtn.title = 'Войти без предпочитаемого экземпляра';
    clearInstanceBtn.dataset.testid = 'hud-clear-instance';

    chipRow.append(statusChip, this.latencyChip, this.instanceChip, clearInstanceBtn);
    this.instanceNotice = el('div', 'hud-instance-notice');
    this.instanceNotice.hidden = true;
    topLeft.append(chipRow, this.instanceNotice);

    const topRight = el('div', 'hud-top-right');
    const manaPill = el('div', 'mana-pill');
    manaPill.dataset.testid = 'hud-mana';
    manaPill.title = 'Мана: расходуется на заклинания и восстанавливается со временем';
    this.manaText = el('span', 'mana-pill__value', '⚡ —');
    const manaBar = el('div', 'mana-bar');
    manaBar.dataset.testid = 'hud-mana-bar';
    this.manaBarFill = el('div', 'mana-bar__fill');
    manaBar.append(this.manaBarFill);
    manaPill.append(this.manaText, manaBar);

    const wallet = el('div', 'wallet-pill');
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
    wallet.append(galleons, tickets);

    const nav = el('div', 'hud-nav');
    const navDefs: Array<[string, string, () => void]> = [
      ['🛒 Магазин', 'hud-shop', () => this.actions.onOpenShop()],
      ['🎒 Инвентарь', 'hud-inventory', () => this.actions.onOpenInventory()],
      ['👕 Гардероб', 'hud-wardrobe', () => this.actions.onOpenWardrobe()],
      ['🎲 Игры', 'hud-games', () => this.actions.onOpenGames()],
      ['📖 Заклинания', 'hud-spells', () => this.actions.onOpenSpells()],
    ];
    if (this.actions.paymentsLabel) {
      navDefs.push([
        this.actions.paymentsLabel,
        this.actions.paymentsTestId ?? 'hud-payments',
        () => this.actions.onOpenPayments(),
      ]);
    }
    navDefs.push(['⚙️ Меню', 'hud-menu', () => this.actions.onOpenMenu()]);
    for (const [label, testId, onClick] of navDefs) {
      const [icon, text] = splitNavLabel(label);
      const btn = button('', 'btn btn--sm', onClick);
      const iconSpan = el('span', 'hud-nav__icon', icon);
      iconSpan.setAttribute('aria-hidden', 'true');
      const textSpan = el('span', 'hud-nav__text', text);
      btn.append(iconSpan, textSpan);
      btn.setAttribute('aria-label', label);
      btn.title = label;
      btn.dataset.testid = testId;
      if (testId === 'hud-spells') this.spellButton = btn;
      nav.append(btn);
    }
    topRight.append(manaPill, wallet, nav);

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

    hud.append(topLeft, topRight, this.effectsBox, this.promptBox, this.toastStack);
    this.root.append(hud);

    this.unsubscribers.push(
      worldStore.on('status', () => this.refreshStatus()),
      worldStore.on('instance', () => this.refreshInstance()),
      worldStore.on('wallet', () => this.refreshWallet()),
      worldStore.on('magic', () => this.refreshMagic()),
      worldStore.on('mana', () => this.refreshMana()),
      worldStore.on('magic-selection', () => this.refreshMagic()),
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
    this.refreshInstance();
    this.refreshWallet();
    this.refreshMana();
    this.refreshMagic();
  }

  private refreshMagic(): void {
    if (!this.spellButton) return;
    const spell = worldStore.getSelectedSpell();
    const label = spell ? `${spell.iconKey} ${spell.name}` : '📖 Заклинания';
    const [icon, text] = splitNavLabel(label);
    clear(this.spellButton);
    this.spellButton.append(
      el('span', 'hud-nav__icon', icon),
      el('span', 'hud-nav__text', text),
    );
    this.spellButton.setAttribute('aria-label', spell ? `Книга заклинаний. Выбрано: ${spell.name}` : 'Книга заклинаний');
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
    this.refreshMana();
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

  private refreshMana(): void {
    const view = worldStore.getManaView();
    const text = view ? `⚡ ${formatNumber(Math.floor(view.currentMana))}/${formatNumber(Math.round(view.maxMana))}` : '⚡ —';
    if (text !== this.lastManaText) {
      this.lastManaText = text;
      this.manaText.textContent = text;
    }
    const percent = view && view.maxMana > 0
      ? Math.min(100, Math.max(0, (view.currentMana / view.maxMana) * 100))
      : 0;
    const width = `${percent.toFixed(1)}%`;
    if (width !== this.lastManaWidth) {
      this.lastManaWidth = width;
      this.manaBarFill.style.width = width;
      this.manaBarFill.classList.toggle('mana-bar__fill--low', percent > 0 && percent < 25);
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
    for (const u of this.unsubscribers) u();
    this.unsubscribers = [];
    setHidden(this.root, true);
    clear(this.root);
  }
}

function splitNavLabel(label: string): [string, string] {
  const trimmed = label.trim();
  const spaceIndex = trimmed.indexOf(' ');
  if (spaceIndex > 0) {
    return [trimmed.slice(0, spaceIndex), trimmed.slice(spaceIndex + 1).trim()];
  }
  return ['', trimmed];
}
