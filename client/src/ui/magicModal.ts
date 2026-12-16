import { SpellDescriptor } from '../generated/game';
import { worldStore } from '../game/worldStore';
import { AudioManager } from '../audio/audio';
import { button, clear, el } from './dom';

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
  forest_creatures: 'Магистр Трюфель',
  forest_growth: 'Профессор Ветвистая',
  lake_ice: 'Леди Изморозь',
  lake_water: 'Профессор Плесень',
  mountain_wind: 'Магистр Вихревой',
  mountain_echo: 'Профессор Гулькина',
  castle_transfiguration: 'Мадам Чашкина',
  castle_illusions: 'Профессор Мираж',
};

export class MagicModal {
  private readonly root: HTMLElement;
  private readonly audio: AudioManager;
  private backdrop: HTMLElement | null = null;
  private body: HTMLElement | null = null;
  private readonly unsubscribeMagic: () => void;
  private readonly unsubscribeSelection: () => void;

  constructor(root: HTMLElement, audio: AudioManager) {
    this.root = root;
    this.audio = audio;
    this.unsubscribeMagic = worldStore.on('magic', () => this.render());
    this.unsubscribeSelection = worldStore.on('magic-selection', () => this.render());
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
  }

  close(): void {
    this.backdrop?.remove();
    this.backdrop = null;
    this.body = null;
  }

  private render(): void {
    if (!this.body) return;
    clear(this.body);
    const magic = worldStore.magic;
    if (!magic) {
      this.body.append(el('div', 'hint', 'Палочка и книга заклинаний загружаются…'));
      return;
    }

    const wand = worldStore.getActiveWand();
    const summary = el('div', 'magic-wand-summary');
    summary.append(el('div', 'magic-wand-summary__title', `🪄 ${wand?.name ?? 'Нет палочки'}`));
    if (wand) {
      summary.append(el('div', 'hint', `Скорость ×${formatStat(wand.speed)} · Сила ×${formatStat(wand.power)} · Длительность ×${formatStat(wand.duration)}`));
    }
    this.body.append(summary);

    const selected = worldStore.getSelectedSpell();
    const selection = el('div', 'magic-selection');
    selection.append(el('div', 'info-text', selected
      ? `Выбрано: ${selected.iconKey} ${selected.name}. ЛКМ или кнопка броска применяет заклинание.`
      : 'Заклинание не выбрано: ЛКМ или кнопка броска бросает снежок.'));
    if (selected) {
      selection.append(button('Без заклинания · снежок', 'btn btn--sm btn--ghost', () => {
        this.audio.play('ui');
        worldStore.selectSpell('');
      }));
    }
    this.body.append(selection);

    const learnedCount = magic.spells.filter((spell) => spell.learned).length;
    this.body.append(el('div', 'hint', `Выучено ${learnedCount} из ${magic.spells.length}. Остальные заклинания открывают учителя в разных биомах.`));
    const spells = el('div', 'spell-grid');
    for (const spell of magic.spells) {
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
        el('div', 'hint', `Скорость ×${formatStat(definition.speed)} · Сила ×${formatStat(definition.power)} · Длительность ×${formatStat(definition.duration)}`),
      );
      row.append(text, el('div', 'wand-row__status', definition.itemId === magic.activeWandId
        ? 'Активна'
        : definition.owned
          ? 'В инвентаре'
          : `${definition.priceGalleons} гал. в магазине`));
      wandList.append(row);
    }
    this.body.append(wandList);
  }

  private buildSpellCard(spell: SpellDescriptor): HTMLElement {
    const selected = worldStore.selectedSpellId === spell.spellId;
    const card = button('', `spell-card ${selected ? 'is-selected' : ''} ${spell.learned ? '' : 'is-locked'}`, () => {
      if (!spell.learned) {
        worldStore.emit('notice', {
          message: `Учитель: ${TEACHER_NAMES[spell.teacherId] ?? spell.teacherId}. Цена обучения: ${spell.priceGalleons} гал.`,
          tone: 'info',
        });
        return;
      }
      this.audio.play('ui');
      worldStore.selectSpell(selected ? '' : spell.spellId);
    });
    card.dataset.testid = `spell-${spell.spellId}`;
    card.setAttribute('aria-pressed', String(selected));
    const head = el('div', 'spell-card__head');
    head.append(
      el('span', 'spell-card__icon', spell.iconKey),
      el('h3', 'spell-card__title', spell.name),
    );
    card.append(head, el('p', 'spell-card__desc', spell.description));
    const footer = el('div', 'spell-card__footer', spell.learned
      ? selected ? 'Выбрано · нажмите, чтобы снять' : 'Выучено · выбрать'
      : `${BIOME_NAMES[spell.biome] ?? spell.biome} · ${TEACHER_NAMES[spell.teacherId] ?? spell.teacherId} · ${spell.priceGalleons} гал.`);
    card.append(footer);
    return card;
  }

  destroy(): void {
    this.close();
    this.unsubscribeMagic();
    this.unsubscribeSelection();
    clear(this.root);
  }
}

function formatStat(value: number): string {
  return Number.isInteger(value) ? String(value) : value.toFixed(2).replace(/0$/, '');
}
