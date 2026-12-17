import { api, ApiError, PaymentOrderDto, PaymentPackageDto } from '../net/http';
import { IdempotencyController, isRetryableHttpStatus } from '../net/idempotency';
import { worldStore } from '../game/worldStore';
import { AudioManager } from '../audio/audio';
import { button, clear, createRulesLink, el, formatNumber } from './dom';

const PENDING_ORDER_KEY = 'hogsmeade.pendingYooKassaOrder';

type OrderSyncResult =
  | { kind: 'synced'; order: PaymentOrderDto }
  | { kind: 'not-found' }
  | { kind: 'error'; error: unknown };

export class YooKassaModal {
  private readonly root: HTMLElement;
  private readonly audio: AudioManager;
  private readonly operations = new IdempotencyController();
  private backdrop: HTMLElement | null = null;
  private body: HTMLElement | null = null;
  private packages: PaymentPackageDto[] = [];
  private currentOrder: PaymentOrderDto | null = null;
  private rulesAccepted = false;
  private refreshing = false;
  private resumePendingOrderActive = false;
  private readonly announcedOrderTransitions = new Set<string>();

  constructor(root: HTMLElement, audio: AudioManager) {
    this.root = root;
    this.audio = audio;
  }

  get isOpen(): boolean {
    return this.backdrop !== null;
  }

  resumePendingOrder(): void {
    if (this.resumePendingOrderActive) return;
    const pendingOrderId = readPendingOrderId();
    if (!pendingOrderId) return;

    this.resumePendingOrderActive = true;
    void this.pollPendingOrder(pendingOrderId).finally(() => {
      this.resumePendingOrderActive = false;
    });
  }

  open(): void {
    if (this.backdrop) return;
    this.rulesAccepted = false;
    const backdrop = el('div', 'modal-backdrop');
    const modal = el('div', 'modal modal--sm');
    modal.setAttribute('role', 'dialog');
    modal.setAttribute('aria-modal', 'true');
    modal.setAttribute('aria-label', 'Оплата галлеонов через ЮKassa');

    const header = el('div', 'modal__header');
    header.append(el('h2', 'modal__title', '💳 Оплата через ЮKassa'));
    header.append(button('✕', 'btn btn--sm btn--ghost', () => this.close()));

    this.body = el('div', 'modal__body');
    modal.append(header, this.body);
    backdrop.append(modal);
    backdrop.addEventListener('pointerdown', (e) => {
      if (e.target === backdrop) this.close();
    });
    this.backdrop = backdrop;
    this.root.append(backdrop);
    void this.render();
  }

  close(): void {
    this.backdrop?.remove();
    this.backdrop = null;
    this.body = null;
  }

  private async render(): Promise<void> {
    if (!this.body) return;
    if (!this.currentOrder) {
      const pendingOrderId = readPendingOrderId();
      if (pendingOrderId) {
        await this.syncOrderFromServer(pendingOrderId);
        if (!this.body) return;
      }
    }
    clear(this.body);
    this.body.append(el('div', 'dev-mock-banner', 'ОПЛАТА КАРТОЙ / ЮKASSA · ТОЛЬКО ПРИ ПРЯМОМ ОТКРЫТИИ ИГРЫ (НЕ В VK)'));

    if (this.currentOrder) {
      const panel = el('div', 'game-card');
      panel.style.marginBottom = '14px';
      panel.append(
        el('h3', 'game-card__title', 'Текущий заказ'),
        el('div', 'hint', `Заказ: ${this.currentOrder.orderId}`),
        el('div', '', `${this.currentOrder.galleonsAmount} галлеонов · Статус: ${statusLabel(this.currentOrder.status)}`),
      );
      const refreshBtn = button('Обновить статус', 'btn btn--ghost', () => {
        void this.refreshOrder(this.currentOrder!.orderId);
      });
      refreshBtn.style.marginTop = '10px';
      refreshBtn.disabled = this.refreshing;
      panel.append(refreshBtn);
      this.body.append(panel);
    }

    const wallet = worldStore.wallet;
    const balance = el('div', 'info-text');
    balance.style.marginBottom = '14px';
    balance.textContent = wallet
      ? `Текущий баланс: ${formatNumber(wallet.galleons)} галлеонов · ${formatNumber(wallet.tickets)} билетов`
      : 'Баланс загружается…';
    this.body.append(balance);

    if (this.packages.length === 0) {
      try {
        this.packages = await api.getPaymentPackages();
      } catch (error) {
        if (!this.body) return;
        this.body.append(el('div', 'error-text', describeError(error, 'Каталог платежей недоступен.')));
        return;
      }
      if (!this.body) return;
    }

    const grid = el('div', 'shop-grid');
    for (const pkg of this.packages) {
      const card = el('div', 'shop-card');
      const price = (pkg.amountMinorUnits / 100).toFixed(2);
      card.append(
        el('h3', 'shop-card__title', pkg.title),
        el('p', 'shop-card__desc', `${pkg.galleonsAmount} галлеонов · ${price} ${pkg.currency}`),
      );
      const buyBtn = button(`Купить за ${price} ${pkg.currency}`, 'btn btn--primary', () => void this.buy(pkg, buyBtn));
      buyBtn.dataset.testid = `yookassa-buy-${pkg.packageId}`;
      buyBtn.dataset.packageId = pkg.packageId;
      buyBtn.disabled = !this.rulesAccepted;
      card.append(buyBtn);
      grid.append(card);
    }

    const consentLabel = el('label', 'rules-consent');
    const consentInput = el('input') as HTMLInputElement;
    consentInput.type = 'checkbox';
    consentInput.checked = this.rulesAccepted;
    consentInput.dataset.testid = 'yookassa-rules-accepted';
    const consentText = el('span');
    const rulesLink = createRulesLink('rules-link', 'правилами игры и публичной офертой');
    rulesLink.dataset.testid = 'yookassa-rules';
    consentText.append('Я ознакомлен(а) с ', rulesLink, ' и принимаю их условия.');
    consentLabel.append(consentInput, consentText);
    consentInput.addEventListener('change', () => {
      this.rulesAccepted = consentInput.checked;
      for (const buyButton of grid.querySelectorAll<HTMLButtonElement>('button[data-package-id]')) {
        const packageId = buyButton.dataset.packageId!;
        buyButton.disabled = !this.rulesAccepted || this.operations.isPending(`yookassa:${packageId}`);
      }
    });
    this.body.append(consentLabel, grid);

    const note = el('div', 'hint');
    note.style.marginTop = '12px';
    note.textContent = 'Оплата через ЮKassa подтверждается сервером по уведомлению ЮKassa (webhook). Галлеоны начисляются на баланс только после проверки платежа и возврата в игру.';
    this.body.append(note);
  }

  private async buy(pkg: PaymentPackageDto, buyBtn: HTMLButtonElement): Promise<void> {
    if (!this.rulesAccepted) return;
    const price = (pkg.amountMinorUnits / 100).toFixed(2);
    const defaultLabel = `Купить за ${price} ${pkg.currency}`;
    buyBtn.disabled = true;
    buyBtn.textContent = 'Создание заказа…';

    const outcome = await this.operations.run(`yookassa:${pkg.packageId}`, async (key) => {
      const result = await api.createPaymentOrder(pkg.packageId, key, 'yookassa');
      if (!result.success || !result.order) {
        const errorCode = result.errorCode;
        const status = errorCode === 12 || errorCode === '12' ? 403 : 400;
        throw new ApiError(status, result.message || 'Не удалось создать заказ.', errorCode);
      }
      return result.order;
    }, (err) => err instanceof ApiError && isRetryableHttpStatus(err.status));

    if (!outcome.ok) {
      buyBtn.disabled = !this.rulesAccepted;
      buyBtn.textContent = defaultLabel;
      worldStore.emit('notice', {
        message: describeError(outcome.error, 'Оплата через ЮKassa недоступна.'),
        tone: 'error',
      });
      return;
    }

    const order = outcome.value;
    this.currentOrder = order;

    if (order.confirmationUrl) {
      savePendingOrderId(order.orderId);
      window.location.assign(order.confirmationUrl);
      return;
    }

    buyBtn.disabled = !this.rulesAccepted;
    buyBtn.textContent = defaultLabel;
    worldStore.emit('notice', {
      message: 'Сервер не вернул ссылку на оплату ЮKassa. Проверьте статус заказа.',
      tone: 'error',
    });
    await this.render();
  }

  private async refreshOrder(orderId: string): Promise<void> {
    if (this.refreshing) return;
    this.refreshing = true;
    try {
      await this.syncOrderFromServer(orderId);
    } finally {
      this.refreshing = false;
    }
    await this.render();
  }

  private async pollPendingOrder(orderId: string): Promise<void> {
    for (let attempt = 0; attempt < 30; attempt += 1) {
      if (readPendingOrderId() !== orderId) return;

      const result = await this.syncOrderFromServer(orderId, false);
      if (result.kind === 'not-found') return;
      if (result.kind === 'error') {
        if (result.error instanceof ApiError) {
          if (result.error.status === 401 || result.error.status === 403) return;
          if (!isRetryableHttpStatus(result.error.status)) return;
        }
      } else {
        if (this.backdrop !== null) {
          await this.render();
        }
        if (result.order.status !== 'pending') return;
      }

      if (readPendingOrderId() !== orderId) return;
      if (attempt < 29) {
        await new Promise<void>(resolve => window.setTimeout(resolve, 2000));
      }
    }
  }

  private async syncOrderFromServer(orderId: string, emitErrorNotice = true): Promise<OrderSyncResult> {
    try {
      const order = await api.getPaymentOrder(orderId);
      const previous = this.currentOrder?.orderId === order.orderId ? this.currentOrder : null;
      this.currentOrder = order;

      if (order.status === 'completed') {
        clearPendingOrderId();
        const announcementKey = `${order.orderId}:${order.status}`;
        if (previous?.status !== 'completed' && !this.announcedOrderTransitions.has(announcementKey)) {
          this.announcedOrderTransitions.add(announcementKey);
          this.audio.play('purchase');
          try {
            const wallet = await api.getWallet();
            worldStore.updateWallet({
              galleons: BigInt(wallet.galleons),
              tickets: BigInt(wallet.tickets),
              version: BigInt(wallet.version),
              updatedServerTick: BigInt(wallet.updatedServerTick ?? 0),
            });
          } catch {
            // Wallet will sync over WebSocket WalletBalance.
          }
          worldStore.emit('notice', {
            message: `Платёж подтверждён сервером! Начислено ${order.galleonsAmount} галлеонов.`,
            tone: 'success',
          });
        }
        return { kind: 'synced', order };
      }

      if (order.status === 'refunded' || order.status === 'cancelled' || order.status === 'failed') {
        clearPendingOrderId();
        const announcementKey = `${order.orderId}:${order.status}`;
        if (previous?.status !== order.status && !this.announcedOrderTransitions.has(announcementKey)) {
          this.announcedOrderTransitions.add(announcementKey);
          worldStore.emit('notice', { message: `Заказ ${statusLabel(order.status).toLowerCase()}.`, tone: 'info' });
        }
      }
      return { kind: 'synced', order };
    } catch (error) {
      if (error instanceof ApiError && error.status === 404) {
        clearPendingOrderId();
        if (this.currentOrder?.orderId === orderId) {
          this.currentOrder = null;
        }
        return { kind: 'not-found' };
      }
      if (emitErrorNotice) {
        worldStore.emit('notice', { message: describeError(error), tone: 'error' });
      }
      return { kind: 'error', error };
    }
  }

  destroy(): void {
    this.close();
    clear(this.root);
  }
}

function readPendingOrderId(): string | null {
  try {
    const value = localStorage.getItem(PENDING_ORDER_KEY);
    return value && value.trim() ? value.trim() : null;
  } catch {
    return null;
  }
}

function savePendingOrderId(orderId: string): void {
  try {
    localStorage.setItem(PENDING_ORDER_KEY, orderId);
  } catch {
    // Storage may be unavailable (private mode); redirect still works.
  }
}

function clearPendingOrderId(): void {
  try {
    localStorage.removeItem(PENDING_ORDER_KEY);
  } catch {
    // Ignore storage errors.
  }
}

function statusLabel(status: string): string {
  switch (status) {
    case 'pending': return 'Ожидает оплаты';
    case 'completed': return 'Оплачен';
    case 'failed': return 'Ошибка';
    case 'cancelled': return 'Отменён';
    case 'refunded': return 'Возвращён';
    default: return status;
  }
}

function isMeaningfulMessage(message: string | null | undefined): message is string {
  if (!message) return false;
  const trimmed = message.trim();
  if (!trimmed) return false;
  return !/^HTTP \d+\b/.test(trimmed);
}

function describeError(error: unknown, fallback?: string): string {
  if (error instanceof ApiError) {
    const isProviderRestricted =
      error.status === 403 || error.code === 12 || error.code === '12';
    if (isProviderRestricted) {
      return 'Оплата через ЮKassa доступна только при прямом открытии игры, не внутри VK Mini App.';
    }
    if (error.status === 503) {
      return 'Оплата через ЮKassa отключена или не настроена на сервере.';
    }
    if (error.status === 401) {
      return 'Сессия истекла. Войдите заново.';
    }
    if (error.status === 502) {
      return isMeaningfulMessage(error.message)
        ? error.message
        : 'Не удалось создать платёж в ЮKassa. Попробуйте позже.';
    }
    if (error.status === 404 && fallback) return fallback;
    if (isMeaningfulMessage(error.message)) return error.message;
    return `Не удалось создать заказ.${error.status ? ` (HTTP ${error.status})` : ''}`;
  }
  return error instanceof Error ? error.message : 'Неизвестная ошибка.';
}
