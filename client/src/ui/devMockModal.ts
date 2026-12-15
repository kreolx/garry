import { api, ApiError, describeErrorCode, PaymentOrderDto, PaymentPackageDto } from '../net/http';
import { IdempotencyController, isRetryableOperationError } from '../net/idempotency';
import { worldStore } from '../game/worldStore';
import { AudioManager } from '../audio/audio';
import { button, clear, el, formatNumber } from './dom';

export class DevMockModal {
  private readonly root: HTMLElement;
  private readonly audio: AudioManager;
  private readonly operations = new IdempotencyController();
  private backdrop: HTMLElement | null = null;
  private body: HTMLElement | null = null;
  private packages: PaymentPackageDto[] = [];
  private currentOrder: PaymentOrderDto | null = null;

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
    modal.setAttribute('aria-label', 'DEV MOCK платежи и начисления');

    const header = el('div', 'modal__header');
    header.append(el('h2', 'modal__title', '🛠 DEV MOCK — Тестовая экономика'));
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
    clear(this.body);
    this.body.append(el('div', 'dev-mock-banner', 'DEV MOCK · НЕ РЕАЛЬНЫЕ ДЕНЬГИ · ТОЛЬКО ДЛЯ РАЗРАБОТКИ'));

    const wallet = worldStore.wallet;
    const balance = el('div', 'info-text');
    balance.style.marginBottom = '14px';
    balance.textContent = wallet
      ? `Текущий баланс: ${formatNumber(wallet.galleons)} галлеонов · ${formatNumber(wallet.tickets)} билетов`
      : 'Баланс загружается…';
    this.body.append(balance);

    const grantCard = el('div', 'game-card');
    grantCard.style.marginBottom = '16px';
    grantCard.append(
      el('h3', 'game-card__title', 'Dev Grant'),
      el('p', 'game-card__desc', 'Тестовое начисление галлеонов и билетов через /api/economy/dev/grant.'),
    );
    const galInput = numberInput('100', 'Галлеоны');
    galInput.dataset.testid = 'dev-grant-galleons';
    const tickInput = numberInput('5', 'Билеты');
    tickInput.dataset.testid = 'dev-grant-tickets';
    const grantBtn = button('Начислить (DEV)', 'btn btn--primary', async () => {
      grantBtn.disabled = true;
      const galleons = Math.max(0, Math.floor(Number(galInput.value) || 0));
      const tickets = Math.max(0, Math.floor(Number(tickInput.value) || 0));
      const outcome = await this.operations.run('dev-grant', async (key) => {
        const result = await api.devGrant(galleons, tickets, key);
        if (!result.success) throw new ApiError(400, result.message || describeErrorCode(result.errorCode));
        return result;
      }, isRetryableOperationError);
      grantBtn.disabled = false;
      if (outcome.ok) {
        this.audio.play('purchase');
        if (outcome.value.wallet) {
          worldStore.updateWallet({
            galleons: BigInt(outcome.value.wallet.galleons),
            tickets: BigInt(outcome.value.wallet.tickets),
            version: BigInt(outcome.value.wallet.version),
            updatedServerTick: 0n,
          });
        }
        worldStore.emit('notice', { message: 'DEV-начисление выполнено. Баланс обновлён!', tone: 'success' });
        void this.render();
      } else {
        worldStore.emit('notice', { message: describeError(outcome.error, 'DevGrant отключён (DevEconomy:GrantEnabled=false).'), tone: 'error' });
      }
    });
    grantBtn.dataset.testid = 'dev-grant-submit';
    const grantRow = el('div', 'shop-card__actions');
    grantRow.append(galInput, tickInput, grantBtn);
    grantCard.append(grantRow);
    this.body.append(grantCard);

    this.body.append(el('h3', '', 'Mock-платежи (пакеты галлеонов)'));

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
      card.append(
        el('h3', 'shop-card__title', pkg.title),
        el('p', 'shop-card__desc', `${pkg.galleonsAmount} галлеонов · ${(pkg.amountMinorUnits / 100).toFixed(2)} ${pkg.currency} (mock)`),
      );
      const createBtn = button('Создать mock-заказ', 'btn btn--primary', async () => {
        createBtn.disabled = true;
        createBtn.textContent = 'Создание…';
        const outcome = await this.operations.run(`pay:${pkg.packageId}`, async (key) => {
          const result = await api.createPaymentOrder(pkg.packageId, key, 'mock');
          if (!result.success || !result.order) {
            throw new ApiError(400, result.message || 'Не удалось создать заказ.', result.errorCode);
          }
          return result.order;
        }, isRetryableOperationError);
        createBtn.disabled = false;
        createBtn.textContent = 'Создать mock-заказ';
        if (outcome.ok) {
          this.currentOrder = outcome.value;
          this.audio.play('ui');
          void this.render();
        } else {
          worldStore.emit('notice', { message: describeError(outcome.error, 'MockPayments отключены на сервере (MockPayments:Enabled=false).'), tone: 'error' });
        }
      });
      card.append(createBtn);
      grid.append(card);
    }
    this.body.append(grid);

    if (this.currentOrder) {
      this.body.append(this.buildOrderPanel(this.currentOrder));
    }

    const footerNote = el('div', 'hint');
    footerNote.style.marginTop = '12px';
    footerNote.textContent = 'Реальные VK ID / голоса ВК требуют зарегистрированного приложения и боевых секретов на сервере. Клиент секретов не хранит.';
    this.body.append(footerNote);
  }

  private buildOrderPanel(order: PaymentOrderDto): HTMLElement {
    const panel = el('div', 'game-card');
    panel.style.marginTop = '16px';
    panel.append(
      el('h3', 'game-card__title', 'Статус заказа'),
      el('div', 'hint', `Заказ: ${order.orderId}`),
      el('div', '', `Провайдер: ${order.provider} · ${order.galleonsAmount} гал. · Статус: ${statusLabel(order.status)}`),
    );

    const actions = el('div', 'shop-card__actions');
    actions.style.marginTop = '10px';

    if (order.status === 'pending') {
      actions.append(button('Подтвердить mock-callback', 'btn btn--primary', async () => {
        try {
          const result = await api.mockPaymentCallback(order.orderId);
          if (result.success) {
            this.audio.play('purchase');
            if (result.wallet) {
              worldStore.updateWallet({
                galleons: BigInt(result.wallet.galleons),
                tickets: BigInt(result.wallet.tickets),
                version: BigInt(result.wallet.version),
                updatedServerTick: 0n,
              });
            }
            this.currentOrder = await api.getPaymentOrder(order.orderId);
            worldStore.emit('notice', { message: `Mock-платёж подтверждён! Начислено ${order.galleonsAmount} галлеонов.`, tone: 'success' });
          } else {
            worldStore.emit('notice', { message: result.message || 'Callback отклонён.', tone: 'error' });
          }
        } catch (error) {
          worldStore.emit('notice', { message: describeError(error), tone: 'error' });
        } finally {
          void this.render();
        }
      }));
    }

    actions.append(button('Обновить статус', 'btn btn--ghost', async () => {
      try {
        this.currentOrder = await api.getPaymentOrder(order.orderId);
        void this.render();
      } catch (error) {
        worldStore.emit('notice', { message: describeError(error), tone: 'error' });
      }
    }));
    panel.append(actions);
    return panel;
  }

  destroy(): void {
    this.close();
    clear(this.root);
  }
}

function numberInput(value: string, label: string): HTMLInputElement {
  const input = el('input', 'input qty-input') as HTMLInputElement;
  input.type = 'number';
  input.min = '0';
  input.max = '100000';
  input.value = value;
  input.setAttribute('aria-label', label);
  return input;
}

function statusLabel(status: string): string {
  switch (status) {
    case 'pending': return 'Ожидает оплаты';
    case 'completed': return 'Оплачен';
    case 'failed': return 'Ошибка';
    case 'cancelled': return 'Отменён';
    default: return status;
  }
}

function describeError(error: unknown, fallback?: string): string {
  if (error instanceof ApiError) {
    if (error.status === 404 && fallback) return fallback;
    if (error.status === 503) return 'Платёжный провайдер отключён или не настроен на сервере (MockPayments:Enabled=false).';
    if (error.status === 401) return 'Сессия истекла. Войдите заново.';
    return `${error.message}${error.status ? ` (HTTP ${error.status})` : ''}`;
  }
  return error instanceof Error ? error.message : 'Неизвестная ошибка.';
}
