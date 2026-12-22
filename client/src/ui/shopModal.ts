import { ShopItemKind } from '../generated/game';
import { api, ApiError, describeErrorCode, httpStatusForErrorCode, InventoryItemDto, LedgerEntryDto, ShopItemDto } from '../net/http';
import { IdempotencyController, isRetryableOperationError } from '../net/idempotency';
import { SettingsSync } from '../net/settingsSync';
import { realtimeClient } from '../net/connection';
import { worldStore } from '../game/worldStore';
import { filterShopSpells, getShopSpellCategory, type ShopSpellCategory, type ShopSpellCategoryFilter } from '../game/shopSpells';
import { getBroomSpeedMultiplier } from '../game/brooms';
import { contentUrl } from '../game/content';
import { ClientSettings, parseCosmeticSlot } from '../settings';
import { WinterAtlas } from '../art/atlas';
import { AudioManager } from '../audio/audio';
import { button, clear, el, formatNumber } from './dom';

export type EconomyTab = 'shop' | 'inventory' | 'ledger';

export interface EconomyModalHooks {
  onConsumeEffect: (effectKey: string, displayText: string, durationSeconds: number) => void;
  settings: ClientSettings;
  settingsSync: SettingsSync;
}

export class EconomyModal {
  private readonly root: HTMLElement;
  private readonly atlas: WinterAtlas;
  private readonly audio: AudioManager;
  private readonly hooks: EconomyModalHooks;
  private readonly operations = new IdempotencyController();

  private backdrop: HTMLElement | null = null;
  private body: HTMLElement | null = null;
  private titleEl: HTMLElement | null = null;
  private activeTab: EconomyTab = 'shop';
  private shopFilter: 'all' | ShopItemKind = 'all';
  private shopSpellFilter: ShopSpellCategoryFilter = 'all';
  private readonly purchasedSpellItems = new Set<string>();
  private catalog: ShopItemDto[] = [];
  private catalogLoaded = false;

  constructor(root: HTMLElement, atlas: WinterAtlas, audio: AudioManager, hooks: EconomyModalHooks) {
    this.root = root;
    this.atlas = atlas;
    this.audio = audio;
    this.hooks = hooks;
  }

  get isOpen(): boolean {
    return this.backdrop !== null;
  }

  open(tab: EconomyTab = 'shop'): void {
    this.activeTab = tab;
    if (!this.backdrop) {
      this.buildShell();
    } else if (this.titleEl) {
      this.titleEl.textContent = this.tabTitle();
    }
    void this.loadTab();
  }

  close(): void {
    this.backdrop?.remove();
    this.backdrop = null;
    this.body = null;
    this.titleEl = null;
  }

  private tabTitle(): string {
    switch (this.activeTab) {
      case 'inventory': return 'Инвентарь';
      case 'ledger': return 'История';
      default: return 'Магазин';
    }
  }

  private buildShell(): void {
    const backdrop = el('div', 'modal-backdrop');
    const modal = el('div', 'modal');
    modal.setAttribute('role', 'dialog');
    modal.setAttribute('aria-modal', 'true');

    const header = el('div', 'modal__header');
    this.titleEl = el('h2', 'modal__title', this.tabTitle());
    this.titleEl.dataset.testid = 'economy-modal-title';
    header.append(this.titleEl);
    header.append(button('✕', 'btn btn--sm btn--ghost', () => this.close()));

    this.body = el('div', 'modal__body');

    modal.append(header, this.body);
    backdrop.append(modal);
    backdrop.addEventListener('pointerdown', (e) => {
      if (e.target === backdrop) this.close();
    });
    this.backdrop = backdrop;
    this.root.append(backdrop);
  }

  private async loadTab(): Promise<void> {
    if (!this.body) return;
    clear(this.body);
    try {
      if (this.activeTab === 'shop') await this.renderShop();
      else if (this.activeTab === 'inventory') await this.renderInventory();
      else if (this.activeTab === 'ledger') await this.renderLedger();
    } catch (error) {
      if (!this.body) return;
      this.body.append(el('div', 'error-text', describeHttpError(error)));
    }
  }

  private async ensureCatalog(): Promise<void> {
    if (this.catalogLoaded) return;
    const httpCatalog = await api.getCatalog();
    this.catalog = httpCatalog.items;
    this.catalogLoaded = true;
  }

  private async renderShop(): Promise<void> {
    if (!this.body) return;
    await this.ensureCatalog();
    if (!worldStore.wallet) {
      const wallet = await api.getWallet().catch(() => null);
      if (wallet) {
        worldStore.updateWallet({
          galleons: BigInt(wallet.galleons),
          tickets: BigInt(wallet.tickets),
          version: BigInt(wallet.version),
          updatedServerTick: BigInt(wallet.updatedServerTick ?? 0),
        });
      }
    }

    const balance = el('div', 'info-text');
    balance.style.marginBottom = '14px';
    balance.textContent = worldStore.wallet
      ? `Ваш баланс: ${formatNumber(worldStore.wallet.galleons)} галлеонов, ${formatNumber(worldStore.wallet.tickets)} билетов. Галлеоны тратятся на товары, билеты из мини-игр — на косметические награды.`
      : 'Баланс загружается…';
    this.body.append(balance);

    const filters = el('div', 'shop-filters');
    filters.dataset.testid = 'shop-filters';
    const filterDefs: Array<{ value: 'all' | ShopItemKind; label: string; testid: string }> = [
      { value: 'all', label: 'Все', testid: 'shop-filter-all' },
      { value: ShopItemKind.CONSUMABLE, label: 'Расходники', testid: 'shop-filter-consumable' },
      { value: ShopItemKind.COSMETIC, label: 'Косметика', testid: 'shop-filter-cosmetic' },
      { value: ShopItemKind.WAND, label: 'Палочки', testid: 'shop-filter-wand' },
      { value: ShopItemKind.SPELL, label: 'Заклинания', testid: 'shop-filter-spell' },
    ];
    for (const def of filterDefs) {
      const active = this.shopFilter === def.value;
      const filterBtn = button(def.label, `btn btn--sm ${active ? 'btn--primary' : 'btn--ghost'} shop-filter`, () => {
        if (this.shopFilter === def.value) return;
        this.shopFilter = def.value;
        void this.loadTab();
      });
      filterBtn.dataset.testid = def.testid;
      filterBtn.setAttribute('aria-pressed', String(active));
      filters.append(filterBtn);
    }
    this.body.append(filters);

    if (this.shopFilter === ShopItemKind.SPELL) {
      this.renderSpellShop();
      return;
    }

    const items = this.catalog.filter((item) => {
      if (item.kind === ShopItemKind.SPELL) return false;
      if (this.shopFilter !== 'all' && item.kind !== this.shopFilter) return false;
      return true;
    });
    if (items.length === 0) {
      this.body.append(el('div', 'hint', 'Товаров этого типа пока нет.'));
      return;
    }
    const grid = el('div', 'shop-grid');
    for (const item of items) {
      grid.append(this.buildShopCard(item));
    }
    this.body.append(grid);
  }

  private renderSpellShop(): void {
    if (!this.body) return;
    const categoryDefs: Array<{ value: ShopSpellCategory; label: string }> = [
      { value: 'joke', label: 'Шуточные' },
      { value: 'damage', label: 'Наносящие урон' },
      { value: 'healing', label: 'Лечащие' },
      { value: 'protection', label: 'Защитные' },
    ];
    const categoryLabels = new Map<ShopSpellCategory, string>(
      categoryDefs.map((def) => [def.value, def.label]),
    );

    const spellFilters = el('div', 'shop-filters shop-filters--secondary');
    spellFilters.dataset.testid = 'shop-spell-filters';
    const secondaryDefs: Array<{ value: ShopSpellCategoryFilter; label: string; testid: string }> = [
      { value: 'all', label: 'Все', testid: 'shop-spell-filter-all' },
      ...categoryDefs.map((def) => ({
        value: def.value as ShopSpellCategoryFilter,
        label: def.label,
        testid: `shop-spell-filter-${def.value}`,
      })),
    ];
    for (const def of secondaryDefs) {
      const active = this.shopSpellFilter === def.value;
      const filterBtn = button(def.label, `btn btn--sm ${active ? 'btn--primary' : 'btn--ghost'} shop-filter`, () => {
        if (this.shopSpellFilter === def.value) return;
        this.shopSpellFilter = def.value;
        void this.loadTab();
      });
      filterBtn.dataset.testid = def.testid;
      filterBtn.setAttribute('aria-pressed', String(active));
      spellFilters.append(filterBtn);
    }
    this.body.append(spellFilters);

    const allSpells = filterShopSpells(this.catalog, 'all');
    if (allSpells.length === 0) {
      this.body.append(el('div', 'hint', 'Заклинаний в магазине пока нет.'));
      return;
    }

    if (this.shopSpellFilter !== 'all') {
      const category = this.shopSpellFilter;
      const spells = allSpells.filter((item) => getShopSpellCategory(item.metadataJson) === category);
      if (spells.length === 0) {
        this.body.append(el('div', 'hint', `В категории «${categoryLabels.get(category) ?? category}» пока нет заклинаний.`));
        return;
      }
      this.body.append(this.buildSpellSection(category, categoryLabels.get(category) ?? category, spells));
      return;
    }

    const sections = el('div', 'shop-spell-sections');
    for (const def of categoryDefs) {
      const spells = allSpells.filter((item) => getShopSpellCategory(item.metadataJson) === def.value);
      if (spells.length === 0) continue;
      sections.append(this.buildSpellSection(def.value, def.label, spells));
    }
    if (sections.childElementCount === 0) {
      this.body.append(el('div', 'hint', 'Заклинаний в магазине пока нет.'));
      return;
    }
    this.body.append(sections);
  }

  private buildSpellSection(category: ShopSpellCategory, label: string, items: ShopItemDto[]): HTMLElement {
    const section = el('section', 'shop-spell-section');
    section.dataset.testid = `shop-spell-section-${category}`;
    const heading = el('h3', 'shop-spell-section__title');
    heading.append(
      el('span', '', label),
      el('span', 'shop-spell-section__count', String(items.length)),
    );
    const grid = el('div', 'shop-grid');
    for (const item of items) {
      grid.append(this.buildShopCard(item));
    }
    section.append(heading, grid);
    return section;
  }

  private applyItemIcon(host: HTMLElement, iconKey: string, scale: number): void {
    if (iconKey.startsWith('icon_broom_')) {
      const image = document.createElement('img');
      image.src = contentUrl(`/icons/brooms/${iconKey.slice('icon_'.length)}.png`);
      image.alt = '';
      const size = Math.round(32 * scale);
      image.width = size;
      image.height = size;
      image.style.objectFit = 'contain';
      image.style.imageRendering = 'pixelated';
      host.replaceChildren(image);
      return;
    }
    this.atlas.applyIcon(host, iconKey, scale);
  }

  private buildShopCard(item: ShopItemDto): HTMLElement {
    const isSpell = item.kind === ShopItemKind.SPELL;
    const isTicketReward = !isSpell && Boolean(item.priceTickets && item.priceTickets > 0);
    const isWand = item.kind === ShopItemKind.WAND;
    const spellId = isSpell && item.itemId.startsWith('spell_') ? item.itemId.slice('spell_'.length) : '';
    const isSpellOwned = (): boolean => {
      if (!isSpell) return false;
      if (this.purchasedSpellItems.has(item.itemId)) return true;
      if (!spellId) return false;
      return Boolean(worldStore.magic?.spells.find((spell) => spell.spellId === spellId)?.learned);
    };
    const isWandOwned = () => isWand && Boolean(worldStore.magic?.wands.find((wand) => wand.itemId === item.itemId)?.owned);
    const isOwned = () => isSpell ? isSpellOwned() : isWandOwned();
    const ownedLabel = isSpell ? 'Выучено' : 'Куплено';
    const idleBuyLabel = isOwned() ? ownedLabel : 'Купить';
    const card = el('div', 'shop-card');
    card.dataset.testid = `shop-item-${item.itemId}`;
    const head = el('div', 'shop-card__head');
    const icon = el('span', 'shop-card__icon');
    if (isSpell) {
      icon.classList.add('shop-card__icon--spell');
      icon.textContent = item.iconKey || '';
    } else {
      this.applyItemIcon(icon, `icon_${item.iconKey || item.itemId}`, 1.25);
    }
    const titleWrap = el('div');
    const priceLabel = isTicketReward
      ? `🎟 ${item.priceTickets} бил.`
      : `${item.priceGalleons} гал.`;
    titleWrap.append(el('h3', 'shop-card__title', item.title), el('div', 'shop-card__price', priceLabel));
    head.append(icon, titleWrap);

    const desc = el('p', 'shop-card__desc', item.description);
    const actions = el('div', 'shop-card__actions');
    const qty = el('input', 'input qty-input') as HTMLInputElement;
    qty.type = 'number';
    qty.min = '1';
    qty.max = '99';
    qty.value = '1';
    qty.setAttribute('aria-label', `Количество: ${item.title}`);
    qty.dataset.testid = `shop-qty-${item.itemId}`;
    qty.hidden = isWand || isSpell;

    const buyBtn = button(isTicketReward ? 'Обменять' : idleBuyLabel, 'btn btn--primary', async () => {
      this.audio.unlock();
      const quantity = isTicketReward || isSpell ? 1 : Math.max(1, Math.min(99, Math.floor(Number(qty.value) || 1)));
      const scope = isTicketReward ? `redeem:${item.itemId}` : `ws-buy:${item.itemId}:${quantity}`;
      if (this.operations.isPending(scope)) return;
      qty.disabled = true;
      buyBtn.disabled = true;
      buyBtn.textContent = isTicketReward ? 'Обмен…' : 'Покупка…';
      try {
        const outcome = await this.operations.run(scope, async (key) => {
          if (isTicketReward) {
            const result = await api.redeemItem(item.itemId, key);
            if (!result.success) {
              const insufficient = result.errorCode === 13;
              throw new ApiError(
                httpStatusForErrorCode(result.errorCode),
                insufficient ? 'Недостаточно призовых билетов. Выигрывайте их в мини-играх!' : result.message || describeErrorCode(result.errorCode),
                result.errorCode,
              );
            }
            return result;
          }

          const result = await realtimeClient.requestPurchase(item.itemId, quantity, key);
          if (!result.success) {
            throw new ApiError(httpStatusForErrorCode(result.errorCode), describeErrorCode(result.errorCode), result.errorCode);
          }
          return result;
        }, isRetryableOperationError);

        if (outcome.ok) {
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
          if (isSpell) {
            this.purchasedSpellItems.add(item.itemId);
            this.toastLocal(`Выучено: ${item.title}`, 'success');
          } else {
            this.toastLocal(
              isTicketReward ? `Получено за билеты: ${item.title}. Наденьте в окне «Инвентарь»!` : `Куплено: ${item.title} ×${quantity}`,
              'success',
            );
          }
        } else {
          const err = outcome.error;
          const msg = err instanceof Error ? err.message : 'Ошибка покупки.';
          this.toastLocal(msg, 'warning');
          if (err instanceof ApiError && err.status === 402 && !isTicketReward) {
            this.toastLocal('Пополнить галлеоны можно в окне DEV MOCK.', 'info');
          }
        }
      } finally {
        qty.disabled = false;
        const owned = isOwned();
        buyBtn.disabled = owned;
        buyBtn.textContent = isTicketReward ? 'Обменять' : owned ? ownedLabel : 'Купить';
      }
    });
    buyBtn.disabled = isOwned();

    buyBtn.dataset.testid = isTicketReward ? `shop-redeem-${item.itemId}` : `shop-buy-${item.itemId}`;
    if (isTicketReward || isWand || isSpell) {
      actions.append(buyBtn);
    } else {
      actions.append(qty, buyBtn);
    }
    const stats = itemStatLines(item);
    if (stats.length > 0) {
      const statsLine = el('div', 'shop-card__stats', stats.join(' · '));
      statsLine.dataset.testid = `shop-stats-${item.itemId}`;
      card.append(head, desc, statsLine, actions);
    } else {
      card.append(head, desc, actions);
    }
    return card;
  }

  private async renderInventory(): Promise<void> {
    if (!this.body) return;
    const [items, wallet] = await Promise.all([api.getInventory(), api.getWallet(), this.ensureCatalog()]);
    worldStore.updateWallet({
      galleons: BigInt(wallet.galleons),
      tickets: BigInt(wallet.tickets),
      version: BigInt(wallet.version),
      updatedServerTick: BigInt(wallet.updatedServerTick ?? 0),
    });

    const balance = el('div', 'info-text');
    balance.style.marginBottom = '12px';
    balance.textContent = `Баланс: ${formatNumber(wallet.galleons)} галлеонов · ${formatNumber(wallet.tickets)} билетов`;
    this.body.append(balance);

    const visibleItems = items.filter((entry) => {
      if (entry.quantity <= 0) return false;
      const catalogItem = this.catalog.find((x) => x.itemId === entry.itemId);
      return catalogItem?.kind !== ShopItemKind.SPELL;
    });

    if (visibleItems.length === 0) {
      this.body.append(el('div', 'hint', 'Инвентарь пока пуст. Загляните в магазин или закажите сливочное пиво у бармена в таверне.'));
      return;
    }

    const list = el('div', 'list');
    for (const entry of visibleItems) {
      list.append(this.buildInventoryRow(entry));
    }
    this.body.append(list);
  }

  private buildInventoryRow(entry: InventoryItemDto): HTMLElement {
    const row = el('div', 'list-row');
    const main = el('div', 'list-row__main');
    const icon = el('span', 'shop-card__icon');
    this.applyItemIcon(icon, `icon_${entry.itemId}`, 1);
    const textWrap = el('div');
    const catalogItem = this.catalog.find((x) => x.itemId === entry.itemId);
    const subLines = [`Количество: ${entry.quantity}`];
    subLines.push(...itemStatLines(catalogItem));
    textWrap.append(
      el('div', 'list-row__title', catalogItem?.title ?? itemTitle(entry.itemId)),
      el('div', 'list-row__sub', subLines.join(' · ')),
    );
    main.append(icon, textWrap);

    if (catalogItem?.kind === ShopItemKind.COSMETIC) {
      row.append(main, this.buildEquipButton(entry, catalogItem));
      return row;
    }

    if (catalogItem?.kind === ShopItemKind.WAND) {
      const status = worldStore.magic?.activeWandId === entry.itemId ? 'Активна' : 'В инвентаре';
      row.append(main, el('div', 'hint', status));
      return row;
    }

    const scope = `consume:${entry.id}`;
    const useBtn = button('Использовать', 'btn btn--sm btn--primary', async () => {
      useBtn.disabled = true;
      useBtn.textContent = '…';
      const outcome = await this.operations.run(scope, async (key) => {
        const result = await api.consumeItem(entry.itemId, key, 1);
        if (!result.success) {
          throw new ApiError(httpStatusForErrorCode(result.errorCode), result.message || describeErrorCode(result.errorCode), result.errorCode);
        }
        return result;
      }, isRetryableOperationError);

      useBtn.disabled = false;
      useBtn.textContent = 'Использовать';
      if (outcome.ok) {
        const effect = outcome.value.effect;
        if (effect) {
          this.hooks.onConsumeEffect(effect.effectKey, effect.displayText, effect.durationSeconds);
        } else {
          this.audio.play('consume');
        }
        this.toastLocal(effect?.displayText ?? 'Предмет использован!', 'success');
        if (outcome.value.mana) {
          worldStore.setMana(outcome.value.mana);
          const restored = outcome.value.manaRestored;
          if (restored !== null && restored !== undefined && restored > 0) {
            this.toastLocal(`Восстановлено маны: +${formatNumber(restored)}.`, 'success');
          }
        }
        if (outcome.value.wallet) {
          worldStore.updateWallet({
            galleons: BigInt(outcome.value.wallet.galleons),
            tickets: BigInt(outcome.value.wallet.tickets),
            version: BigInt(outcome.value.wallet.version),
            updatedServerTick: 0n,
          });
        }
        void this.loadTab();
      } else {
        this.toastLocal(outcome.error instanceof Error ? outcome.error.message : 'Не удалось использовать предмет.', 'error');
      }
    });
    useBtn.dataset.testid = `inventory-use-${entry.itemId}`;
    row.append(main, useBtn);
    return row;
  }

  private buildEquipButton(entry: InventoryItemDto, catalogItem: ShopItemDto): HTMLElement {
    const slot = parseCosmeticSlot(catalogItem.metadataJson);
    const equipped = this.hooks.settingsSync.getEquippedCosmetics();
    const isEquipped = Boolean(slot && equipped[slot] === entry.itemId);
    const toggleBtn = button(isEquipped ? 'Снять' : 'Надеть', `btn btn--sm ${isEquipped ? 'btn--ghost' : 'btn--primary'}`, async () => {
      if (!slot) {
        this.toastLocal('Для этого предмета не задан слот внешности.', 'warning');
        return;
      }
      toggleBtn.disabled = true;
      toggleBtn.textContent = '…';
      const next = { ...this.hooks.settingsSync.getEquippedCosmetics() };
      if (isEquipped) {
        delete next[slot];
      } else {
        next[slot] = entry.itemId;
      }
      try {
        await this.hooks.settingsSync.setEquippedCosmetics(next, this.hooks.settings);
        this.audio.play('ui');
        this.toastLocal(isEquipped ? `Снято: ${itemTitle(entry.itemId)}` : `Надето: ${itemTitle(entry.itemId)}`, 'success');
        await this.loadTab();
      } catch (error) {
        this.toastLocal(describeHttpError(error), 'error');
        toggleBtn.disabled = false;
        toggleBtn.textContent = isEquipped ? 'Снять' : 'Надеть';
      }
    });
    toggleBtn.dataset.testid = `inventory-equip-${entry.itemId}`;
    return toggleBtn;
  }

  private async renderLedger(): Promise<void> {
    if (!this.body) return;
    const entries: LedgerEntryDto[] = await api.getLedger(50);
    if (entries.length === 0) {
      this.body.append(el('div', 'hint', 'Операций пока не было.'));
      return;
    }
    const list = el('div', 'list');
    for (const entry of entries) {
      const row = el('div', 'list-row');
      const main = el('div');
      main.append(
        el('div', 'list-row__title', reasonLabel(entry.reason, entry.itemId)),
        el('div', 'list-row__sub', new Date(entry.createdAtUtc).toLocaleString('ru-RU')),
      );
      const deltas = el('div');
      if (entry.galleonsDelta !== 0) {
        deltas.append(el('div', entry.galleonsDelta > 0 ? 'delta-pos' : 'delta-neg',
          `${entry.galleonsDelta > 0 ? '+' : ''}${formatNumber(entry.galleonsDelta)} гал.`));
      }
      if (entry.ticketsDelta !== 0) {
        deltas.append(el('div', entry.ticketsDelta > 0 ? 'delta-pos' : 'delta-neg',
          `${entry.ticketsDelta > 0 ? '+' : ''}${formatNumber(entry.ticketsDelta)} бил.`));
      }
      row.append(main, deltas);
      list.append(row);
    }
    this.body.append(list);
  }

  private toastLocal(message: string, tone: 'info' | 'success' | 'warning' | 'error'): void {
    worldStore.emit('notice', { message, tone });
  }

  destroy(): void {
    this.close();
    clear(this.root);
  }
}

function itemStatLines(item: ShopItemDto | undefined): string[] {
  const lines: string[] = [];
  if (!item) return lines;
  const equippable = item.kind === ShopItemKind.COSMETIC || item.kind === ShopItemKind.WAND;
  if (equippable && item.maxManaBonus !== null && item.maxManaBonus !== undefined && item.maxManaBonus > 0) {
    lines.push(`+${item.maxManaBonus} к макс. мане`);
  }
  const restorePercent = item.consumeEffect?.manaRestorePercent;
  if (restorePercent !== null && restorePercent !== undefined && restorePercent > 0) {
    lines.push(`восстанавливает ${formatNumber(restorePercent)}% маны`);
  }
  if (item.itemId.toLowerCase().startsWith('broom_')) {
    lines.push(`Скорость ×${formatMultiplier(getBroomSpeedMultiplier(item.itemId))}`);
  }
  return lines;
}

function formatMultiplier(value: number): string {
  return Number.isInteger(value) ? String(value) : value.toFixed(2).replace(/0$/, '');
}

function itemTitle(itemId: string): string {
  switch (itemId) {
    case 'butterbeer': return 'Сливочное пиво';
    case 'hot_cocoa': return 'Зимнее горячее какао';
    case 'gingerbread_cookie': return 'Имбирный пряник';
    case 'honeydukes_gift': return 'Подарочная коробка «Мёд и дюки»';
    case 'festive_robe': return 'Праздничная бордовая мантия';
    case 'wand_trail_starlight': return 'Звёздный след волшебной палочки';
    case 'scarf_frost_knit': return 'Морозный вязаный шарф';
    case 'robe_midnight_snow': return 'Мантия полуночного снега';
    case 'robe_emerald': return 'Изумрудная мантия';
    case 'robe_plum': return 'Сливовая мантия';
    case 'broom_oak': return 'Дубовый странник';
    case 'broom_frost': return 'Морозная стрела';
    case 'broom_emerald': return 'Изумрудный вихрь';
    case 'broom_nocturne': return 'Полуночная комета';
    case 'broom_phoenix': return 'Огненный хвост';
    case 'scarf_gold': return 'Золотой шарф';
    case 'scarf_crimson': return 'Алый шарф';
    case 'scarf_frost': return 'Ледяной шарф';
    case 'scarf_pine': return 'Хвойный шарф';
    case 'hat_burgundy': return 'Бордовый колпак';
    case 'hat_forest': return 'Лесной колпак';
    case 'hat_plum': return 'Сливовый колпак';
    case 'hat_snow': return 'Снежный колпак';
    default: return itemId;
  }
}

function reasonLabel(reason: string, itemId?: string | null): string {
  if (itemId) return `${reasonLabel(reason)}: ${itemTitle(itemId)}`;
  switch (reason) {
    case 'dev_grant': return 'DEV-начисление';
    case 'purchase': return 'Покупка';
    case 'redeem': return 'Обмен билетов';
    case 'consume': return 'Использование';
    case 'payment': return 'Mock-платёж';
    case 'minigame_entry': return 'Взнос в мини-игру';
    case 'minigame_entry_refund': return 'Возврат взноса мини-игры';
    case 'minigame_reward': return 'Награда за мини-игру';
    case 'snow_clear': return 'Награда за расчистку снега';
    case 'payment_refund': return 'Возврат платежа';
    case 'grant': return 'Начисление';
    default: return 'Операция';
  }
}

function describeHttpError(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.status === 401) return 'Сессия истекла. Войдите заново.';
    return `${error.message}${error.status ? ` (HTTP ${error.status})` : ''}`;
  }
  return error instanceof Error ? error.message : 'Неизвестная ошибка.';
}

export { ShopItemKind };
