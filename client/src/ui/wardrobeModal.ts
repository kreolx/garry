import { ShopItemKind } from '../generated/game';
import { api, ApiError, describeErrorCode, httpStatusForErrorCode, ShopItemDto } from '../net/http';
import { IdempotencyController, isRetryableOperationError } from '../net/idempotency';
import { SettingsSync } from '../net/settingsSync';
import { realtimeClient } from '../net/connection';
import { worldStore } from '../game/worldStore';
import { ClientSettings } from '../settings';
import { WinterAtlas } from '../art/atlas';
import { AudioManager } from '../audio/audio';
import { button, clear, el, formatNumber } from './dom';
import {
  getHatSwatch,
  getRobeSwatch,
  getScarfSwatch,
  resolveLocalAppearance,
  WardrobeSlot,
} from '../game/cosmetics';

export interface WardrobeModalHooks {
  settings: ClientSettings;
  settingsSync: SettingsSync;
}

interface WardrobeItem {
  item: ShopItemDto;
  slot: WardrobeSlot;
  value: string;
}

interface WardrobeSectionDef {
  slot: WardrobeSlot;
  title: string;
  swatch: (value?: string | null) => string;
}

const WARDROBE_SECTIONS: WardrobeSectionDef[] = [
  { slot: 'robe_color', title: 'Мантия', swatch: getRobeSwatch },
  { slot: 'scarf_color', title: 'Шарф', swatch: getScarfSwatch },
  { slot: 'hat_color', title: 'Колпак', swatch: getHatSwatch },
];

const WARDROBE_SLOTS: WardrobeSlot[] = ['robe_color', 'scarf_color', 'hat_color'];

export class WardrobeModal {
  private readonly root: HTMLElement;
  private readonly atlas: WinterAtlas;
  private readonly audio: AudioManager;
  private readonly hooks: WardrobeModalHooks;
  private readonly operations = new IdempotencyController();

  private backdrop: HTMLElement | null = null;
  private body: HTMLElement | null = null;
  private previewHost: HTMLElement | null = null;
  private balanceEl: HTMLElement | null = null;
  private sectionsHost: HTMLElement | null = null;
  private catalog: ShopItemDto[] = [];
  private catalogLoaded = false;
  private owned = new Set<string>();
  private itemsBySlot: Record<WardrobeSlot, WardrobeItem[]> = emptyItemsBySlot();
  private generation = 0;
  private equipInFlight = false;

  constructor(root: HTMLElement, atlas: WinterAtlas, audio: AudioManager, hooks: WardrobeModalHooks) {
    this.root = root;
    this.atlas = atlas;
    this.audio = audio;
    this.hooks = hooks;
  }

  get isOpen(): boolean {
    return this.backdrop !== null;
  }

  open(): void {
    if (this.backdrop) return;
    this.generation += 1;
    const token = this.generation;
    this.buildShell();
    void this.loadData(token);
  }

  close(): void {
    this.generation += 1;
    this.backdrop?.remove();
    this.backdrop = null;
    this.body = null;
    this.previewHost = null;
    this.balanceEl = null;
    this.sectionsHost = null;
    this.equipInFlight = false;
  }

  private buildShell(): void {
    const backdrop = el('div', 'modal-backdrop');
    const modal = el('div', 'modal modal--lg');
    modal.setAttribute('role', 'dialog');
    modal.setAttribute('aria-modal', 'true');
    modal.dataset.testid = 'wardrobe-modal';

    const header = el('div', 'modal__header');
    header.append(el('h2', 'modal__title', 'Гардероб'));
    const closeBtn = button('✕', 'btn btn--sm btn--ghost', () => this.close());
    closeBtn.dataset.testid = 'wardrobe-close';
    header.append(closeBtn);

    this.body = el('div', 'modal__body');
    modal.append(header, this.body);
    backdrop.append(modal);
    backdrop.addEventListener('pointerdown', (e) => {
      if (e.target === backdrop) this.close();
    });
    this.backdrop = backdrop;
    this.root.append(backdrop);
  }

  private async loadData(token: number): Promise<void> {
    if (!this.body) return;
    clear(this.body);
    this.body.append(el('div', 'hint', 'Загрузка гардероба…'));
    try {
      const catalogPromise = this.catalogLoaded
        ? Promise.resolve(this.catalog)
        : api.getCatalog().then((catalog) => {
            this.catalog = catalog.items;
            this.catalogLoaded = true;
            return this.catalog;
          });
      const [catalogItems, inventory, wallet] = await Promise.all([
        catalogPromise,
        api.getInventory(),
        api.getWallet(),
      ]);
      if (token !== this.generation || !this.body) return;
      worldStore.updateWallet({
        galleons: BigInt(wallet.galleons),
        tickets: BigInt(wallet.tickets),
        version: BigInt(wallet.version),
        updatedServerTick: BigInt(wallet.updatedServerTick ?? 0),
      });
      this.owned = new Set(inventory.filter((entry) => entry.quantity > 0).map((entry) => entry.itemId));
      this.groupCatalog(catalogItems);
      this.renderContent(token);
    } catch (error) {
      if (token !== this.generation || !this.body) return;
      clear(this.body);
      this.body.append(el('div', 'error-text', describeHttpError(error)));
    }
  }

  private groupCatalog(items: ShopItemDto[]): void {
    const grouped = emptyItemsBySlot();
    for (const item of items) {
      if (item.kind !== ShopItemKind.COSMETIC) continue;
      let parsed: { slot?: unknown; value?: unknown };
      try {
        parsed = JSON.parse(item.metadataJson) as { slot?: unknown; value?: unknown };
      } catch {
        continue;
      }
      if (!parsed || typeof parsed !== 'object') continue;
      const slot = typeof parsed.slot === 'string' ? parsed.slot.trim() : '';
      if (!WARDROBE_SLOTS.includes(slot as WardrobeSlot)) continue;
      const value = typeof parsed.value === 'string' ? parsed.value.trim() : '';
      if (!value) continue;
      grouped[slot as WardrobeSlot].push({ item, slot: slot as WardrobeSlot, value });
    }
    this.itemsBySlot = grouped;
  }

  private renderContent(token: number): void {
    if (!this.body || token !== this.generation) return;
    clear(this.body);

    const top = el('div', 'wardrobe-top');
    this.previewHost = el('div', 'wardrobe-preview');
    this.previewHost.dataset.testid = 'wardrobe-preview';
    this.refreshPreview();

    const info = el('div', 'wardrobe-info');
    this.balanceEl = el('div', 'wardrobe-balance info-text');
    this.balanceEl.dataset.testid = 'wardrobe-balance';
    this.refreshBalance();
    const hint = el(
      'div',
      'hint',
      'Выберите цвет мантии, шарфа и колпака. Базовый вариант бесплатен, остальные можно купить за галлеоны или обменять на призовые билеты.',
    );
    info.append(this.balanceEl, hint);
    top.append(this.previewHost, info);

    this.sectionsHost = el('div', 'wardrobe-sections');
    this.body.append(top, this.sectionsHost);
    this.renderSections();
  }

  private refreshPreview(): void {
    if (!this.previewHost) return;
    clear(this.previewHost);
    const appearance = resolveLocalAppearance(worldStore.equippedCosmetics, {});
    const frames = [
      `char_body_${appearance.robeColor}_down_idle`,
      `char_scarf_${appearance.scarfColor}_down_idle`,
      `char_hat_${appearance.hatColor}_down_idle`,
    ];
    for (const frameName of frames) {
      const layer = el('span', 'wardrobe-preview__layer');
      if (!this.atlas.applyIcon(layer, frameName, 4)) continue;
      this.previewHost.append(layer);
    }
  }

  private refreshBalance(): void {
    if (!this.balanceEl) return;
    const wallet = worldStore.wallet;
    this.balanceEl.textContent = wallet
      ? `Баланс: ${formatNumber(wallet.galleons)} гал. · ${formatNumber(wallet.tickets)} бил.`
      : 'Баланс загружается…';
  }

  private renderSections(): void {
    const host = this.sectionsHost;
    if (!host) return;
    clear(host);
    const token = this.generation;
    const equipped = worldStore.equippedCosmetics;
    for (const section of WARDROBE_SECTIONS) {
      const wrap = el('section', 'wardrobe-section');
      wrap.dataset.testid = `wardrobe-section-${section.slot}`;
      wrap.append(el('h3', 'wardrobe-section__title', section.title));

      const grid = el('div', 'wardrobe-options');
      grid.append(this.buildBaseOption(section, !equipped[section.slot], token));
      for (const entry of this.itemsBySlot[section.slot]) {
        grid.append(this.buildItemCard(entry, section, equipped, token));
      }
      wrap.append(grid);
      host.append(wrap);
    }
  }

  private buildBaseOption(section: WardrobeSectionDef, isActive: boolean, token: number): HTMLElement {
    let baseBtn: HTMLButtonElement;
    baseBtn = button(
      '',
      `wardrobe-option wardrobe-option--base${isActive ? ' is-selected' : ''}`,
      () => {
        void this.selectBase(section, token, baseBtn);
      },
    );
    baseBtn.dataset.testid = `wardrobe-option-base-${section.slot}`;
    baseBtn.disabled = isActive;
    baseBtn.setAttribute('aria-pressed', String(isActive));

    const head = el('div', 'wardrobe-option__head');
    const swatch = el('span', 'wardrobe-swatch');
    swatch.style.background = section.swatch(undefined);
    head.append(swatch, el('div', 'wardrobe-option__title', 'Базовый'));
    baseBtn.append(head, el('div', 'wardrobe-option__price', isActive ? 'Выбрано' : 'Выбрать'));
    return baseBtn;
  }

  private buildItemCard(
    entry: WardrobeItem,
    section: WardrobeSectionDef,
    equipped: Record<string, string>,
    token: number,
  ): HTMLElement {
    const { item, slot, value } = entry;
    const owned = this.owned.has(item.itemId);
    const isEquipped = equipped[slot] === item.itemId;
    const title = item.title || item.itemId;
    const isTicketReward = Boolean(item.priceTickets && item.priceTickets > 0);

    const card = el('div', `wardrobe-option${isEquipped ? ' is-selected' : ''}${owned ? ' is-owned' : ''}`);
    card.dataset.testid = `wardrobe-option-${item.itemId}`;

    const head = el('div', 'wardrobe-option__head');
    const icon = el('span', 'wardrobe-option__icon');
    if (!this.atlas.applyIcon(icon, `icon_${item.iconKey || item.itemId}`, 1.25)) {
      icon.hidden = true;
    }
    const swatch = el('span', 'wardrobe-swatch');
    swatch.style.background = section.swatch(value);
    head.append(icon, swatch, el('div', 'wardrobe-option__title', title));

    const priceLabel = owned
      ? 'Куплено'
      : isTicketReward
        ? `🎟 ${item.priceTickets} бил.`
        : `${item.priceGalleons} гал.`;
    const price = el('div', 'wardrobe-option__price', priceLabel);

    const maxManaBonus = item.maxManaBonus;
    const bonus = maxManaBonus !== null && maxManaBonus !== undefined && maxManaBonus > 0
      ? el('div', 'hint', `+${maxManaBonus} к макс. мане`)
      : null;

    const actions = el('div', 'wardrobe-option__actions');
    if (owned) {
      if (isEquipped) {
        const equippedBtn = button('Надето', 'btn btn--sm btn--primary', () => {});
        equippedBtn.disabled = true;
        equippedBtn.dataset.testid = `wardrobe-equip-${item.itemId}`;
        actions.append(equippedBtn);
      } else {
        const equipBtn = button('Надеть', 'btn btn--sm btn--primary', () => {
          void this.equipItem(entry, token, equipBtn);
        });
        equipBtn.dataset.testid = `wardrobe-equip-${item.itemId}`;
        actions.append(equipBtn);
      }
    } else {
      const buyBtn = button(isTicketReward ? 'Обменять' : 'Купить', 'btn btn--sm btn--primary', () => {
        void this.buyItem(entry, token, buyBtn);
      });
      buyBtn.dataset.testid = `wardrobe-buy-${item.itemId}`;
      actions.append(buyBtn);
    }

    if (bonus) {
      card.append(head, price, bonus, actions);
    } else {
      card.append(head, price, actions);
    }
    return card;
  }

  private async selectBase(section: WardrobeSectionDef, token: number, trigger: HTMLButtonElement): Promise<void> {
    if (!worldStore.equippedCosmetics[section.slot]) return;
    trigger.disabled = true;
    const next = { ...this.hooks.settingsSync.getEquippedCosmetics() };
    delete next[section.slot];
    try {
      await this.hooks.settingsSync.setEquippedCosmetics(next, this.hooks.settings);
      if (token !== this.generation || !this.backdrop) return;
      this.audio.play('ui');
      this.toast(`Снято: ${section.title.toLowerCase()}`, 'success');
      this.refreshPreview();
      this.renderSections();
    } catch (error) {
      if (token !== this.generation || !this.backdrop) return;
      trigger.disabled = false;
      this.toast(describeHttpError(error), 'error');
    }
  }

  private async equipItem(entry: WardrobeItem, token: number, trigger: HTMLButtonElement): Promise<void> {
    if (this.equipInFlight) return;
    this.equipInFlight = true;
    trigger.disabled = true;
    trigger.textContent = '…';
    const next = { ...this.hooks.settingsSync.getEquippedCosmetics() };
    next[entry.slot] = entry.item.itemId;
    try {
      await this.hooks.settingsSync.setEquippedCosmetics(next, this.hooks.settings);
      if (token !== this.generation || !this.backdrop) return;
      this.audio.play('ui');
      this.toast(`Надето: ${entry.item.title || entry.item.itemId}`, 'success');
      this.refreshPreview();
      this.renderSections();
    } catch (error) {
      if (token !== this.generation || !this.backdrop) return;
      this.toast(describeHttpError(error), 'error');
      trigger.disabled = false;
      trigger.textContent = 'Надеть';
    } finally {
      this.equipInFlight = false;
    }
  }

  private async buyItem(entry: WardrobeItem, token: number, trigger: HTMLButtonElement): Promise<void> {
    const { item } = entry;
    const title = item.title || item.itemId;
    const isTicketReward = Boolean(item.priceTickets && item.priceTickets > 0);
    const scope = isTicketReward ? `redeem:${item.itemId}` : `wardrobe-buy:${item.itemId}`;
    if (this.operations.isPending(scope)) return;
    this.audio.unlock();
    trigger.disabled = true;
    trigger.textContent = isTicketReward ? 'Обмен…' : 'Покупка…';

    const outcome = await this.operations.run(
      scope,
      async (key) => {
        if (isTicketReward) {
          const result = await api.redeemItem(item.itemId, key);
          if (!result.success) {
            const insufficient = result.errorCode === 13;
            throw new ApiError(
              httpStatusForErrorCode(result.errorCode),
              insufficient
                ? 'Недостаточно призовых билетов. Выигрывайте их в мини-играх!'
                : result.message || describeErrorCode(result.errorCode),
              result.errorCode,
            );
          }
          return result;
        }
        const result = await realtimeClient.requestPurchase(item.itemId, 1, key);
        if (!result.success) {
          throw new ApiError(
            httpStatusForErrorCode(result.errorCode),
            describeErrorCode(result.errorCode),
            result.errorCode,
          );
        }
        return result;
      },
      isRetryableOperationError,
    );

    if (token !== this.generation || !this.backdrop || !this.body) return;

    if (!outcome.ok) {
      const err = outcome.error;
      this.toast(err instanceof Error ? err.message : 'Ошибка покупки.', 'warning');
      if (err instanceof ApiError && err.status === 402 && !isTicketReward) {
        this.toast('Пополнить галлеоны можно в окне DEV MOCK.', 'info');
      }
      trigger.disabled = false;
      trigger.textContent = isTicketReward ? 'Обменять' : 'Купить';
      return;
    }

    this.audio.play('purchase');
    const wallet = outcome.value.wallet;
    if (wallet) {
      worldStore.updateWallet({
        galleons: BigInt(wallet.galleons),
        tickets: BigInt(wallet.tickets),
        version: BigInt(wallet.version),
        updatedServerTick: BigInt(wallet.updatedServerTick ?? 0),
      });
    }
    this.owned.add(item.itemId);
    this.toast(`Куплено: ${title}`, 'success');
    try {
      const inventory = await api.getInventory();
      if (token === this.generation) {
        this.owned = new Set(inventory.filter((entryItem) => entryItem.quantity > 0).map((entryItem) => entryItem.itemId));
      }
    } catch {
      // Keep optimistic ownership when inventory refresh fails.
    }
    if (token !== this.generation) return;
    this.refreshBalance();
    this.renderSections();
  }

  private toast(message: string, tone: 'info' | 'success' | 'warning' | 'error'): void {
    worldStore.emit('notice', { message, tone });
  }

  destroy(): void {
    this.close();
    clear(this.root);
  }
}

function emptyItemsBySlot(): Record<WardrobeSlot, WardrobeItem[]> {
  return {
    robe_color: [],
    scarf_color: [],
    hat_color: [],
  };
}

function describeHttpError(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.status === 401) return 'Сессия истекла. Войдите заново.';
    return `${error.message}${error.status ? ` (HTTP ${error.status})` : ''}`;
  }
  return error instanceof Error ? error.message : 'Неизвестная ошибка.';
}
