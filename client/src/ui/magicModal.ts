import { MagicState, SpellDescriptor, WandDescriptor } from '../generated/game';
import { spellManaCost } from '../game/mana';
import { worldStore } from '../game/worldStore';
import { button, clear, el } from './dom';

const SPELL_DRAG_MIME = 'application/x-hogsmeade-spell';
const SLOT_DRAG_MIME = 'application/x-hogsmeade-slot';

const BIOME_NAMES: Record<string, string> = {
  village: 'Заснеженная деревня',
  forest: 'Чарованный лес',
  frozen_lake: 'Морозное озеро',
  highlands: 'Ветреные холмы',
  castle: 'Заколдованный двор',
};

const TEACHER_NAMES: Record<string, string> = {
  village_charms: 'Профессор Пухль',
  village_tricks: 'Мадам Лучезарная',
  village_dueling: 'Профессор Дуэлянт',
  forest_creatures: 'Магистр Трюфель',
  forest_growth: 'Профессор Ветвистая',
  forest_combat: 'Профессор Огневик',
  lake_ice: 'Леди Изморозь',
  lake_water: 'Профессор Плесень',
  lake_dark: 'Профессор Теневой',
  mountain_wind: 'Магистр Вихревой',
  mountain_echo: 'Профессор Гулькина',
  mountain_healing: 'Профессор Живица',
  castle_transfiguration: 'Мадам Чашкина',
  castle_illusions: 'Профессор Мираж',
  castle_healing: 'Мадам Милосердие',
};

const categoryOf = (spell: SpellDescriptor) => spell.category === 'damage' || spell.category === 'healing' || spell.category === 'protection' ? spell.category : 'joke';

export class MagicModal {
  private readonly root: HTMLElement;
  private backdrop: HTMLElement | null = null;
  private body: HTMLElement | null = null;
  private readonly unsubscribeMagic: () => void;
  private readonly unsubscribeSelection: () => void;
  private readonly unsubscribeSpellBar: () => void;
  private readonly unsubscribeMana: () => void;
  private manaRefreshTimer = 0;
  private activeFilter: 'joke' | 'damage' | 'healing' | 'protection' = 'joke';

  constructor(root: HTMLElement) {
    this.root = root;
    this.unsubscribeMagic = worldStore.on('magic', () => this.render());
    this.unsubscribeSelection = worldStore.on('magic-selection', () => this.render());
    this.unsubscribeSpellBar = worldStore.on('spell-bar', () => this.render());
    this.unsubscribeMana = worldStore.on('mana', () => this.render());
  }

  get isOpen(): boolean {
    return this.backdrop !== null;
  }

  open(): void {
    if (this.backdrop) {
      this.close();
      return;
    }
    const backdrop = el('div', 'modal-backdrop');
    const modal = el('div', 'modal modal--magic');
    modal.setAttribute('role', 'dialog');
    modal.setAttribute('aria-modal', 'true');
    modal.setAttribute('aria-label', 'Книга заклинаний');
    const header = el('div', 'modal__header');
    header.append(
      el('h2', 'modal__title', '📖 Книга заклинаний'),
      button('✕', 'btn btn--sm btn--ghost', () => this.close()),
    );
    this.body = el('div', 'modal__body');
    modal.append(header, this.body);
    backdrop.append(modal);
    backdrop.addEventListener('pointerdown', (event) => {
      if (event.target === backdrop) this.close();
    });
    this.backdrop = backdrop;
    this.root.append(backdrop);
    this.render();
    this.manaRefreshTimer = window.setInterval(() => this.render(), 1000);
  }

  close(): void {
    window.clearInterval(this.manaRefreshTimer);
    this.manaRefreshTimer = 0;
    this.backdrop?.remove();
    this.backdrop = null;
    this.body = null;
  }

  private render(): void {
    if (!this.body) return;
    const scrollTop = this.body.scrollTop;
    clear(this.body);
    const magic = worldStore.magic;
    if (!magic) {
      this.body.append(el('div', 'hint', 'Палочка и книга заклинаний загружаются…'));
      return;
    }

    const wand = worldStore.getActiveWand();
    const summary = el('div', 'magic-wand-summary');
    summary.append(el('div', 'magic-wand-summary__title', `🪄 ${wand?.name ?? 'Нет палочки'}`));
    const manaView = worldStore.getManaView();
    if (manaView) {
      const manaLine = el('div', 'magic-mana-line');
      manaLine.dataset.testid = 'magic-mana';
      manaLine.append(el('span', 'magic-mana-line__value',
        `⚡ Мана: ${Math.floor(manaView.currentMana)}/${Math.round(manaView.maxMana)}`));
      if (worldStore.mana && worldStore.mana.regenerationPercentPerMinute > 0) {
        manaLine.append(el('span', 'hint', `+${formatStat(worldStore.mana.regenerationPercentPerMinute)}%/мин`));
      }
      summary.append(manaLine);
    }
    if (wand) {
      summary.append(el('div', 'hint', `Скорость ×${formatStat(wand.speed)} · Сила ×${formatStat(wand.power)} · Длительность ×${formatStat(wand.duration)}${wandStatSuffix(wand)}`));
    }
    this.body.append(summary);

    const selected = worldStore.getSelectedSpell();
    const selection = el('div', 'magic-selection');
    selection.append(el('div', 'info-text', selected
      ? `Выбрано: ${selected.iconKey} ${selected.name}. ЛКМ или кнопка броска применяет заклинание.`
      : 'Заклинание не выбрано: ЛКМ или кнопка броска бросает снежок.'));
    if (selected) {
      selection.append(button('Без заклинания · снежок', 'btn btn--sm btn--ghost', () => {
        worldStore.selectSpell('');
      }));
    }
    this.body.append(selection);

    const barEditor = el('div', 'spellbar-editor');
    barEditor.dataset.testid = 'spellbar-editor';
    barEditor.append(el('div', 'spellbar-editor__title', 'Панель быстрого доступа'));
    const barSlots = el('div', 'spellbar-editor__slots');
    for (let i = 0; i < worldStore.SPELL_BAR_SIZE; i += 1) {
      barSlots.append(this.buildSpellBarSlot(i, magic));
    }
    barEditor.append(barSlots);
    this.body.append(barEditor);

    const filters = [
      { category: 'joke', label: 'Шуточные заклинания', testid: 'spell-filter-joke' },
      { category: 'damage', label: 'Заклинания урона', testid: 'spell-filter-damage' },
      { category: 'healing', label: 'Заклинания лечения', testid: 'spell-filter-healing' },
      { category: 'protection', label: 'Заклинания защиты', testid: 'spell-filter-protection' },
    ] as const;
    const filterBar = el('div', 'magic-filters');
    for (const filter of filters) {
      const isActive = this.activeFilter === filter.category;
      const count = magic.spells.filter((spell) => categoryOf(spell) === filter.category).length;
      const filterButton = button(`${filter.label} (${count})`, `btn btn--sm magic-filter${isActive ? ' is-active' : ''}`, () => {
        this.activeFilter = filter.category;
        this.render();
      });
      filterButton.dataset.testid = filter.testid;
      filterButton.setAttribute('aria-pressed', String(isActive));
      filterBar.append(filterButton);
    }
    this.body.append(filterBar);

    const learnedCount = magic.spells.filter((spell) => spell.learned).length;
    this.body.append(el('div', 'hint', `Выучено ${learnedCount} из ${magic.spells.length}. Остальные заклинания можно открыть у учителей в разных биомах или купить в магазине.`));
    const spells = el('div', 'spell-grid');
    const visibleSpells = magic.spells
      .filter((spell) => categoryOf(spell) === this.activeFilter)
      .sort((a, b) => Number(b.learned) - Number(a.learned));
    for (const spell of visibleSpells) {
      spells.append(this.buildSpellCard(spell));
    }
    this.body.append(spells);

    this.body.append(el('h3', 'magic-section-title', 'Волшебные палочки'));
    const wandList = el('div', 'wand-list');
    for (const definition of magic.wands) {
      const row = el('div', `wand-row ${definition.itemId === magic.activeWandId ? 'is-active' : ''}`);
      const text = el('div', 'wand-row__main');
      text.append(
        el('div', 'list-row__title', `${definition.owned ? '🪄' : '🔒'} ${definition.name}`),
        el('div', 'list-row__sub', definition.description),
        el('div', 'hint', `Скорость ×${formatStat(definition.speed)} · Сила ×${formatStat(definition.power)} · Длительность ×${formatStat(definition.duration)}${wandStatSuffix(definition)}`),
      );
      row.append(text, el('div', 'wand-row__status', definition.itemId === magic.activeWandId
        ? 'Активна'
        : definition.owned
          ? 'В инвентаре'
          : `${definition.priceGalleons} гал. в магазине`));
      wandList.append(row);
    }
    this.body.append(wandList);
    this.body.scrollTop = scrollTop;
  }

  private buildSpellBarSlot(index: number, magic: MagicState): HTMLElement {
    const spellId = worldStore.spellBar[index] || '';
    const spell = spellId
      ? magic.spells.find((candidate) => candidate.spellId === spellId && candidate.learned)
      : undefined;
    const active = Boolean(spell && worldStore.selectedSpellId === spell.spellId);
    const slot = el('div', `spellbar-slot${spell ? ' is-filled' : ' is-empty'}${active ? ' is-active' : ''}`);
    slot.dataset.testid = `spellbar-slot-${index}`;
    slot.draggable = Boolean(spell);
    slot.addEventListener('dragstart', (event) => {
      if (!spell) return;
      event.dataTransfer?.setData(SLOT_DRAG_MIME, String(index));
      if (event.dataTransfer) event.dataTransfer.effectAllowed = 'move';
    });
    slot.addEventListener('dragover', (event) => {
      event.preventDefault();
      if (event.dataTransfer) event.dataTransfer.dropEffect = 'move';
      slot.classList.add('is-drag-over');
    });
    slot.addEventListener('dragleave', () => slot.classList.remove('is-drag-over'));
    slot.addEventListener('dragend', () => slot.classList.remove('is-drag-over'));
    slot.addEventListener('drop', (event) => {
      event.preventDefault();
      slot.classList.remove('is-drag-over');
      const transfer = event.dataTransfer;
      if (!transfer) return;
      const slotData = transfer.getData(SLOT_DRAG_MIME);
      const spellData = transfer.getData(SPELL_DRAG_MIME);
      if (slotData !== '') {
        const from = Number.parseInt(slotData, 10);
        if (Number.isInteger(from)) worldStore.moveBarSlot(from, index);
      } else if (spellData !== '') {
        worldStore.setBarSlot(index, spellData);
      }
    });
    slot.addEventListener('click', () => {
      if (spell) worldStore.selectBarSlot(index);
    });
    const icon = el('span', 'spellbar-slot__icon', spell ? spell.iconKey : '·');
    icon.setAttribute('aria-hidden', 'true');
    slot.append(icon);
    if (spell) {
      slot.append(el('span', 'spellbar-slot__name', spell.name));
      const removeButton = button('✕', 'spellbar-slot__remove', (event) => {
        event.stopPropagation();
        worldStore.clearBarSlot(index);
      });
      removeButton.dataset.testid = `spellbar-slot-remove-${index}`;
      removeButton.title = 'Убрать из панели';
      removeButton.setAttribute('aria-label', `Убрать «${spell.name}» из панели`);
      slot.append(removeButton);
    }
    slot.title = spell
      ? `${spell.name} · перетащите на другую ячейку или нажмите ✕, чтобы убрать`
      : 'Пустая ячейка · перетащите заклинание из списка или нажмите на карточку';
    return slot;
  }

  private buildSpellCard(spell: SpellDescriptor): HTMLElement {
    const selected = worldStore.selectedSpellId === spell.spellId;
    const wand = worldStore.getActiveWand();
    const cost = spellManaCost(spell, wand);
    const manaView = worldStore.getManaView();
    const unaffordable = spell.learned && manaView !== null && cost > manaView.currentMana;
    const card = el('div', `spell-card ${selected ? 'is-selected' : ''} ${spell.learned ? '' : 'is-locked'} ${unaffordable ? 'is-unaffordable' : ''}`);
    card.setAttribute('role', 'button');
    card.tabIndex = 0;
    const activateCard = () => {
      if (!spell.learned) {
        worldStore.emit('notice', {
          message: `Учитель: ${TEACHER_NAMES[spell.teacherId] ?? spell.teacherId}. Цена обучения: ${spell.priceGalleons} гал. Заклинание также можно купить в магазине.`,
          tone: 'info',
        });
        return;
      }
      const currentMana = worldStore.getManaView()?.currentMana;
      if (!selected && currentMana !== undefined && cost > currentMana) {
        worldStore.emit('notice', {
          message: `Не хватает маны для «${spell.name}»: нужно ${cost}, доступно ${Math.floor(currentMana)}. Заклинание можно выбрать и применить после восстановления.`,
          tone: 'warning',
        });
      }
      if (selected) {
        worldStore.selectSpell('');
        return;
      }
      worldStore.addSpellToBar(spell.spellId);
      worldStore.selectSpell(spell.spellId);
    };
    card.addEventListener('click', () => activateCard());
    card.addEventListener('keydown', (event) => {
      if (event.target !== card) return;
      if (event.key === 'Enter' || event.key === ' ') {
        event.preventDefault();
        activateCard();
      }
    });
    if (spell.learned) {
      card.draggable = true;
      card.addEventListener('dragstart', (event) => {
        event.dataTransfer?.setData(SPELL_DRAG_MIME, spell.spellId);
        if (event.dataTransfer) event.dataTransfer.effectAllowed = 'copy';
      });
    }
    card.dataset.testid = `spell-${spell.spellId}`;
    card.setAttribute('aria-pressed', String(selected));
    const head = el('div', 'spell-card__head');
    head.append(
      el('span', 'spell-card__icon', spell.iconKey),
      el('h3', 'spell-card__title', spell.name),
    );
    card.append(head, el('p', 'spell-card__desc', spell.description));
    const costLine = el('div', 'spell-card__mana', spell.manaCost === cost
      ? `💧 Мана: ${cost}`
      : `💧 Мана: ${spell.manaCost} → ${cost} (палочка)`);
    card.append(costLine);
    const footer = el('div', 'spell-card__footer');
    footer.append(el('span', 'spell-card__footer-text', spell.learned
      ? unaffordable
        ? `Не хватает маны (${cost}) · выбор доступен, заклинание сработает позже`
        : selected ? 'Выбрано · нажмите, чтобы снять' : 'Выучено · выбрать'
      : `${BIOME_NAMES[spell.biome] ?? spell.biome} · ${TEACHER_NAMES[spell.teacherId] ?? spell.teacherId} · ${spell.priceGalleons} гал. или в магазине`));
    if (spell.learned) {
      const pinButton = button('Закрепить', 'btn btn--sm btn--ghost spell-card__pin', (event) => {
        event.stopPropagation();
        const added = worldStore.addSpellToBar(spell.spellId);
        worldStore.emit('notice', {
          message: added
            ? `«${spell.name}» закреплено на панели быстрого доступа.`
            : 'Панель быстрого доступа заполнена — освободите ячейку в книге заклинаний.',
          tone: added ? 'success' : 'warning',
        });
      });
      pinButton.dataset.testid = `spell-pin-${spell.spellId}`;
      pinButton.title = 'Закрепить';
      pinButton.setAttribute('aria-label', `Закрепить «${spell.name}» на панели быстрого доступа`);
      footer.append(pinButton);
    }
    card.append(footer);
    return card;
  }

  destroy(): void {
    this.close();
    this.unsubscribeMagic();
    this.unsubscribeSelection();
    this.unsubscribeSpellBar();
    this.unsubscribeMana();
    clear(this.root);
  }
}

function wandStatSuffix(wand: WandDescriptor): string {
  const parts: string[] = [];
  if (Number.isFinite(wand.manaCostMultiplier) && wand.manaCostMultiplier > 0 && wand.manaCostMultiplier !== 1) {
    const percent = Math.round(Math.abs(1 - wand.manaCostMultiplier) * 100);
    parts.push(wand.manaCostMultiplier < 1
      ? `экономия маны ${percent}%`
      : `расход маны +${percent}%`);
  }
  if (wand.maxManaBonus > 0) {
    parts.push(`+${wand.maxManaBonus} к макс. мане`);
  }
  return parts.length ? ` · ${parts.join(' · ')}` : '';
}

function formatStat(value: number): string {
  return Number.isInteger(value) ? String(value) : value.toFixed(2).replace(/0$/, '');
}
