import { ClientSettings, QualityLevel } from '../settings';
import { AudioManager } from '../audio/audio';
import { worldStore } from '../game/worldStore';
import { api, ApiError } from '../net/http';
import { button, clear, createRulesLink, el } from './dom';

export interface MenuActions {
  onApplySettings: (settings: ClientSettings) => void;
  onChangeInstance: (preferredInstanceId: string) => void;
  onLogout: () => void;
  onResumeMatch: () => void;
  onOpenLeaderboard: () => void;
  onDisplayNameChanged: (displayName: string) => void;
}

export class MenuModal {
  private readonly root: HTMLElement;
  private readonly settings: ClientSettings;
  private readonly audio: AudioManager;
  private readonly actions: MenuActions;
  private backdrop: HTMLElement | null = null;

  constructor(root: HTMLElement, settings: ClientSettings, audio: AudioManager, actions: MenuActions) {
    this.root = root;
    this.settings = settings;
    this.audio = audio;
    this.actions = actions;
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

    const header = el('div', 'modal__header');
    header.append(el('h2', 'modal__title', 'Меню и настройки'));
    header.append(button('✕', 'btn btn--sm btn--ghost', () => this.close()));
    const body = el('div', 'modal__body');

    body.append(this.buildToggle('Низкое качество графики', 'Меньше частиц, без свечения фонарей и дыма, DPR до 1.5', this.settings.quality === 'low', (checked) => {
      this.settings.quality = (checked ? 'low' : 'high') as QualityLevel;
      this.commit();
    }));

    body.append(this.buildToggle('Уменьшенная анимация', 'Отключает снегопад, дым из труб и тряску камеры', this.settings.reducedMotion, (checked) => {
      this.settings.reducedMotion = checked;
      this.commit();
    }));

    body.append(this.buildToggle('Без звука', 'Отключает музыку, эмбиент и звуковые эффекты', this.settings.muted, (checked) => {
      this.settings.muted = checked;
      this.audio.setMuted(checked);
      this.commit();
    }));

    const volumeRow = el('div', 'settings-row');
    const volumeLabel = el('div');
    volumeLabel.append(el('div', '', 'Громкость'), el('div', 'hint', 'Общая громкость музыки и эффектов'));
    const volumeInput = el('input') as HTMLInputElement;
    volumeInput.type = 'range';
    volumeInput.min = '0';
    volumeInput.max = '1';
    volumeInput.step = '0.05';
    volumeInput.value = String(this.settings.volume);
    volumeInput.style.minWidth = '130px';
    volumeInput.addEventListener('input', () => {
      this.settings.volume = Number(volumeInput.value);
      this.audio.setVolume(this.settings.volume);
    });
    volumeInput.addEventListener('change', () => this.commit());
    volumeRow.append(volumeLabel, volumeInput);
    body.append(volumeRow);

    const nicknameField = el('div', 'field');
    nicknameField.style.marginTop = '16px';
    nicknameField.append(el('label', 'field__label', 'Никнейм'));
    const nicknameInput = el('input', 'input') as HTMLInputElement;
    nicknameInput.type = 'text';
    nicknameInput.maxLength = 64;
    nicknameInput.autocomplete = 'off';
    nicknameInput.value = worldStore.displayName;
    nicknameInput.dataset.testid = 'menu-nickname';
    const nicknameStatus = el('div', 'hint');
    nicknameStatus.dataset.testid = 'menu-nickname-status';
    nicknameStatus.hidden = true;
    const nicknameSaveBtn = button('Сохранить никнейм', 'btn btn--ghost', () => void saveNickname());
    nicknameSaveBtn.dataset.testid = 'menu-nickname-save';
    nicknameSaveBtn.style.marginTop = '8px';

    const saveNickname = async (): Promise<void> => {
      if (nicknameSaveBtn.disabled) return;
      const trimmed = nicknameInput.value.trim();
      if (!trimmed) {
        nicknameStatus.hidden = false;
        nicknameStatus.className = 'error-text';
        nicknameStatus.textContent = 'Введите никнейм.';
        return;
      }
      nicknameSaveBtn.disabled = true;
      nicknameStatus.hidden = true;
      nicknameStatus.textContent = '';
      try {
        const result = await api.updateProfile(trimmed);
        nicknameInput.value = result.displayName;
        nicknameStatus.hidden = false;
        nicknameStatus.className = 'hint';
        nicknameStatus.textContent = 'Никнейм обновлён.';
        this.actions.onDisplayNameChanged(result.displayName);
      } catch (error) {
        nicknameStatus.hidden = false;
        nicknameStatus.className = 'error-text';
        if (error instanceof ApiError && error.message) {
          nicknameStatus.textContent = error.message;
        } else if (error instanceof Error && error.message) {
          nicknameStatus.textContent = error.message;
        } else {
          nicknameStatus.textContent = 'Не удалось изменить никнейм.';
        }
      } finally {
        nicknameSaveBtn.disabled = false;
      }
    };

    nicknameField.append(nicknameInput, nicknameSaveBtn, nicknameStatus);
    body.append(nicknameField);

    const instField = el('div', 'field');
    instField.style.marginTop = '16px';
    instField.append(el('label', 'field__label', 'ID экземпляра друга'));
    const instInput = el('input', 'input') as HTMLInputElement;
    instInput.type = 'text';
    instInput.placeholder = 'Пусто = автоматический выбор';
    instInput.value = worldStore.preferredInstanceId;
    const currentInst = worldStore.instance;
    const instHint = el('div', 'hint', currentInst
      ? `Текущий экземпляр: ${currentInst.instanceId} (район ${currentInst.districtId}). Смена ID переподключит вас к World Director.`
      : 'Экземпляр ещё не назначен.');
    const applyInstBtn = button('Перейти в экземпляр', 'btn btn--ghost', () => {
      this.actions.onChangeInstance(instInput.value.trim());
      this.close();
    });
    applyInstBtn.style.marginTop = '8px';
    instField.append(instInput, instHint, applyInstBtn);
    body.append(instField);

    if (worldStore.minigame && !worldStore.minigame.end) {
      const resumeBtn = button('🎲 Вернуться в активную мини-игру', 'btn btn--primary', () => {
        this.close();
        this.actions.onResumeMatch();
      });
      resumeBtn.style.width = '100%';
      resumeBtn.style.marginBottom = '12px';
      body.append(resumeBtn);
    }

    const leaderboardBtn = button('🏆 Мировой рейтинг дуэлянтов', 'btn btn--ghost', () => {
      this.close();
      this.actions.onOpenLeaderboard();
    });
    leaderboardBtn.dataset.testid = 'menu-leaderboard';
    leaderboardBtn.style.width = '100%';
    leaderboardBtn.style.marginBottom = '12px';
    body.append(leaderboardBtn);

    const controlsTitle = el('h3', '', 'Управление');
    controlsTitle.style.marginTop = '16px';
    const controls = el('div', 'controls-grid');
    const rows: Array<[string, string]> = [
      ['WASD / Стрелки', 'Движение персонажа'],
      ['E', 'Войти в дверь, поговорить, сесть, вызвать игрока на дуэль'],
      ['ЛКМ / мышь', 'Прицеливание и бросок снежка'],
      ['ПКМ (удерживать)', 'Расчистка снега под прицелом мыши (отпустить — отмена)'],
      ['I / M', 'Инвентарь / меню'],
      ['Esc', 'Закрыть окно или открыть меню'],
      ['Тач-экран', 'Левый стик — ходьба, правый стик — прицел и бросок'],
    ];
    for (const [key, desc] of rows) {
      controls.append(el('span', 'key-cap', key), el('span', '', desc));
    }
    body.append(controlsTitle, controls);

    const footer = el('div', 'modal__footer');
    const rulesLink = createRulesLink('btn btn--ghost rules-link');
    rulesLink.dataset.testid = 'menu-rules';
    footer.append(
      rulesLink,
      button('Выйти из аккаунта', 'btn btn--danger', () => this.actions.onLogout()),
      button('Закрыть', 'btn btn--primary', () => this.close()),
    );

    modal.append(header, body, footer);
    backdrop.append(modal);
    backdrop.addEventListener('pointerdown', (e) => {
      if (e.target === backdrop) this.close();
    });
    this.backdrop = backdrop;
    this.root.append(backdrop);
  }

  close(): void {
    this.backdrop?.remove();
    this.backdrop = null;
  }

  private buildToggle(title: string, hint: string, checked: boolean, onChange: (checked: boolean) => void): HTMLElement {
    const row = el('div', 'settings-row');
    const label = el('div');
    label.append(el('div', '', title), el('div', 'hint', hint));
    const wrap = el('label', 'switch');
    const input = el('input') as HTMLInputElement;
    input.type = 'checkbox';
    input.checked = checked;
    input.addEventListener('change', () => onChange(input.checked));
    wrap.append(input, el('span', 'switch__track'));
    row.append(label, wrap);
    return row;
  }

  private commit(): void {
    this.actions.onApplySettings(this.settings);
  }

  destroy(): void {
    this.close();
    clear(this.root);
  }
}
