import { api, ApiError, PaymentOrderDto, PaymentPackageDto } from '../net/http';
import { IdempotencyController, isRetryableHttpStatus } from '../net/idempotency';
import { showVkOrderBox } from '../net/vkMiniApp';
import { worldStore } from '../game/worldStore';
import { AudioManager } from '../audio/audio';
import { button, clear, createRulesLink, el, formatNumber } from './dom';

export class VkVotesModal {
  private readonly root: HTMLElement;
  private readonly audio: AudioManager;
  private readonly operations = new IdempotencyController();
  private backdrop: HTMLElement | null = null;
  private body: HTMLElement | null = null;
  private packages: PaymentPackageDto[] = [];
  private currentOrder: PaymentOrderDto | null = null;
  private pollTimer = 0;

  constructor(root: HTMLElement, audio: AudioManager) {
    this.root = root;
    this.audio = audio;
  }

  get isOpen(): boolean {
    return this.backdrop !== null;
  }

  open(): void {
    if (this.backdrop) return;
    const backdrop = el('div', 'modal-backdrop');
    const modal = el('div', 'modal modal--sm');
    modal.setAttribute('role', 'dialog');
    modal.setAttribute('aria-modal', 'true');
    modal.setAttribute('aria-label', 'Покупка галлеонов за голоса ВК');

    const header = el('div', 'modal__header');
    header.append(el('h2', 'modal__title', '💳 Галлеоны за голоса ВК'));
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
    if (this.pollTimer) {
      clearTimeout(this.pollTimer);
      this.pollTimer = 0;
    }
    this.backdrop?.remove();
    this.backdrop = null;
    this.body = null;
  }

  private async render(): Promise<void> {
    if (!this.body) return;
    clear(this.body);
    this.body.append(el('div', 'dev-mock-banner', 'ОПЛАТА ГОЛОСАМИ ВК · ТОЛЬКО ВНУТРИ VK MINI APP'));

    const wallet = worldStore.wallet;
    const balance = el('div', 'info-text');
    balance.style.marginBottom = '14px';
    balance.textContent = wallet
      ? `Текущий баланс: ${formatNumber(wallet.galleons)} галлеонов · ${formatNumber(wallet.tickets)} билетов`
      : 'Баланс загружается…';
    this.body.append(balance);

    const rules = el('div', 'hint payment-rules');
    const rulesLink = createRulesLink();
    rulesLink.dataset.testid = 'vk-rules';
    rules.append(rulesLink);
    this.body.append(rules);

    if (this.packages.length === 0) {
      try {
        this.packages = await api.getPaymentPackages();
      } catch (error) {
        this.body.append(el('div', 'error-text', describeError(error, 'Каталог платежей недоступен.')));
        return;
      }
    }

    const grid = el('div', 'shop-grid');
    for (const pkg of this.packages) {
      const card = el('div', 'shop-card');
      const priceLabel = pkg.votesAmount && pkg.votesAmount > 0
        ? `${pkg.votesAmount} голосов ВК`
        : 'Цена в голосах не задана';
      card.append(
        el('h3', 'shop-card__title', pkg.title),
        el('p', 'shop-card__desc', `${pkg.galleonsAmount} галлеонов · ${priceLabel}`),
      );
      const buyBtn = button('Купить за голоса', 'btn btn--primary', () => void this.buy(pkg, buyBtn));
      buyBtn.dataset.testid = `vk-buy-${pkg.packageId}`;
      buyBtn.disabled = !pkg.votesAmount || pkg.votesAmount <= 0;
      card.append(buyBtn);
      grid.append(card);
    }
    this.body.append(grid);

    if (this.currentOrder) {
      const panel = el('div', 'game-card');
      panel.style.marginTop = '16px';
      panel.append(
        el('h3', 'game-card__title', 'Текущий заказ'),
        el('div', 'hint', `Заказ: ${this.currentOrder.orderId}`),
        el('div', '', `Сумма: ${this.currentOrder.votesAmount ?? '—'} голосов · Статус: ${statusLabel(this.currentOrder.status)}`),
      );
      const refreshBtn = button('Обновить статус', 'btn btn--ghost', () => void this.refreshOrder(this.currentOrder!.orderId));
      refreshBtn.style.marginTop = '10px';
      panel.append(refreshBtn);
      this.body.append(panel);
    }

    const note = el('div', 'hint');
    note.style.marginTop = '12px';
    note.textContent = 'Начисление галлеонов выполняет только сервер после проверенного уведомления ВКонтакте (order_status_change). Закрытие окна оплаты не отменяет уже отправленный платёж — проверьте статус заказа.';
    this.body.append(note);
  }

  private async buy(pkg: PaymentPackageDto, buyBtn: HTMLButtonElement): Promise<void> {
    buyBtn.disabled = true;
    buyBtn.textContent = 'Создание заказа…';
    this.stopPolling();

    const outcome = await this.operations.run(`vk-votes:${pkg.packageId}`, async (key) => {
      const result = await api.createPaymentOrder(pkg.packageId, key, 'vk_votes');
      if (!result.success || !result.order) {
        throw new ApiError(400, result.message || 'Не удалось создать заказ.', result.errorCode);
      }
      return result.order;
    }, (err) => err instanceof ApiError && isRetryableHttpStatus(err.status));

    if (!outcome.ok) {
      buyBtn.disabled = false;
      buyBtn.textContent = 'Купить за голоса';
      worldStore.emit('notice', { message: describeError(outcome.error, 'Покупки за голоса доступны только в настроенном VK Mini App.'), tone: 'error' });
      return;
    }

    const order = outcome.value;
    this.currentOrder = order;
    buyBtn.textContent = 'Подтвердите покупку в окне ВК…';

    if (order.status === 'pending' && order.externalItemId) {
      try {
        await showVkOrderBox(order.externalItemId);
      } catch (error) {
        worldStore.emit('notice', {
          message: error instanceof Error ? `Окно оплаты ВК: ${error.message}` : 'Окно оплаты ВК закрыто или недоступно.',
          tone: 'info',
        });
      }
    }

    buyBtn.disabled = false;
    buyBtn.textContent = 'Купить за голоса';
    await this.refreshOrder(order.orderId);
    this.startPolling(order.orderId);
  }

  private startPolling(orderId: string): void {
    this.stopPolling();
    let attempts = 0;
    const tick = async () => {
      if (!this.backdrop || attempts >= 40) {
        this.pollTimer = 0;
        return;
      }
      attempts += 1;
      const done = await this.refreshOrder(orderId);
      if (!done && this.backdrop) {
        this.pollTimer = window.setTimeout(() => void tick(), 1500);
      } else {
        this.pollTimer = 0;
      }
    };
    this.pollTimer = window.setTimeout(() => void tick(), 1500);
  }

  private stopPolling(): void {
    if (this.pollTimer) {
      clearTimeout(this.pollTimer);
      this.pollTimer = 0;
    }
  }

  private async refreshOrder(orderId: string): Promise<boolean> {
    try {
      const order = await api.getPaymentOrder(orderId);
      this.currentOrder = order;
      if (order.status === 'completed') {
        this.stopPolling();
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
        worldStore.emit('notice', { message: `Платёж подтверждён сервером! Начислено ${order.galleonsAmount} галлеонов.`, tone: 'success' });
        await this.render();
        return true;
      }
      if (order.status === 'refunded' || order.status === 'cancelled' || order.status === 'failed') {
        this.stopPolling();
        worldStore.emit('notice', { message: `Заказ ${statusLabel(order.status).toLowerCase()}.`, tone: 'info' });
        await this.render();
        return true;
      }
      await this.render();
      return false;
    } catch (error) {
      worldStore.emit('notice', { message: describeError(error), tone: 'error' });
      return false;
    }
  }

  destroy(): void {
    this.close();
    clear(this.root);
  }
}

function statusLabel(status: string): string {
  switch (status) {
    case 'pending': return 'Ожидает подтверждения сервером';
    case 'completed': return 'Оплачен';
    case 'failed': return 'Ошибка';
    case 'cancelled': return 'Отменён';
    case 'refunded': return 'Возвращён';
    default: return status;
  }
}

function describeError(error: unknown, fallback?: string): string {
  if (error instanceof ApiError) {
    if ((error.status === 404 || error.status === 503) && fallback) return fallback;
    if (error.status === 503) return 'Покупки за голоса ВК отключены или не настроены на сервере.';
    if (error.status === 401) return 'Сессия истекла. Откройте мини-приложение заново.';
    return `${error.message}${error.status ? ` (HTTP ${error.status})` : ''}`;
  }
  return error instanceof Error ? error.message : 'Неизвестная ошибка.';
}
