import { api, ApiError, type AccountSettingsDto, type AccountStatePatch } from './http';
import { ClientSettings, loadSettings, saveSettings } from '../settings';
import { worldStore } from '../game/worldStore';
import { areHintsSeen, isTutorialDone, markHintsSeen, markTutorialDone } from '../game/tutorial';

export interface SettingsRemote {
  getAccountSettings: typeof api.getAccountSettings;
  putAccountSettings: typeof api.putAccountSettings;
}

export class SettingsSync {
  private timer: ReturnType<typeof setTimeout> | null = null;
  private pending: ClientSettings | null = null;
  private pendingState: AccountStatePatch = {};
  private inFlight: Promise<void> | null = null;
  private equipped: Record<string, string> = {};
  /** Пока аккаунт не загружен, список надетого неизвестен: отправить пустой — значит раздеть персонажа. */
  private equippedKnown = false;
  private sessionGeneration = 0;

  constructor(
    private readonly applyLocal: (settings: ClientSettings) => void,
    private readonly remote: SettingsRemote = api,
    private readonly debounceMs = 500,
  ) {}

  getEquippedCosmetics(): Record<string, string> {
    return { ...this.equipped };
  }

  async loadAfterLogin(): Promise<ClientSettings> {
    const generation = ++this.sessionGeneration;
    try {
      const result = await this.remote.getAccountSettings();
      if (generation !== this.sessionGeneration) return loadSettings();
      if (result.success) this.equippedKnown = true;
      if (result.success && result.settings) {
        const merged: ClientSettings = {
          quality: result.settings.quality,
          reducedMotion: result.settings.reducedMotion,
          muted: result.settings.mute,
          volume: result.settings.volume,
        };
        this.equipped = { ...result.settings.equippedCosmetics };
        saveSettings(merged);
        worldStore.setEquippedCosmetics(this.equipped);
        this.applyAccountState(result.settings);
        this.applyLocal(merged);
        return merged;
      }
    } catch {
      // Network or auth failure: localStorage remains the offline cache.
    }
    if (generation === this.sessionGeneration) {
      worldStore.setEquippedCosmetics(this.equipped);
    }
    return loadSettings();
  }

  schedulePush(settings: ClientSettings): void {
    saveSettings(settings);
    this.pending = { ...settings };
    this.scheduleFlush();
  }

  /** Сохраняет в аккаунт панель заклинаний и отметки об обучении. */
  pushAccountState(patch: AccountStatePatch): void {
    this.pendingState = { ...this.pendingState, ...patch };
    this.scheduleFlush();
  }

  private applyAccountState(remote: AccountSettingsDto): void {
    worldStore.applyAccountSpellBar(remote.spellBar ?? null);
    // Отметки только ставятся: локальные из старых версий клиента уходят в аккаунт.
    if (remote.tutorialDone) markTutorialDone();
    else if (isTutorialDone()) this.pushAccountState({ tutorialDone: true });
    if (remote.hintsSeen) markHintsSeen();
    else if (areHintsSeen()) this.pushAccountState({ hintsSeen: true });
  }

  private scheduleFlush(): void {
    if (this.timer !== null) clearTimeout(this.timer);
    this.timer = setTimeout(() => {
      this.timer = null;
      void this.flush();
    }, this.debounceMs);
  }

  async setEquippedCosmetics(equipped: Record<string, string>, settings: ClientSettings): Promise<void> {
    const previous = this.equipped;
    const next = { ...equipped };
    this.equipped = next;
    worldStore.setEquippedCosmetics(next);
    try {
      const result = await this.remote.putAccountSettings(settings, next);
      if (!result.success || !result.settings) {
        throw new ApiError(400, result.message || 'Не удалось сохранить косметику.');
      }
      this.equipped = { ...result.settings.equippedCosmetics };
      this.equippedKnown = true;
      worldStore.setEquippedCosmetics(this.equipped);
    } catch (error) {
      this.equipped = previous;
      worldStore.setEquippedCosmetics(previous);
      throw error;
    }
  }

  async flush(): Promise<void> {
    if (this.timer !== null) {
      clearTimeout(this.timer);
      this.timer = null;
    }
    if (this.inFlight) await this.inFlight;
    const state = this.pendingState;
    const hasState = Object.keys(state).length > 0;
    const next = this.pending ?? (hasState ? loadSettings() : null);
    this.pending = null;
    this.pendingState = {};
    if (!next) return;
    const generation = this.sessionGeneration;
    const equipped = this.equippedKnown ? this.equipped : null;
    this.inFlight = (async () => {
      try {
        const result = hasState
          ? await this.remote.putAccountSettings(next, equipped, state)
          : await this.remote.putAccountSettings(next, equipped);
        if (!result.success) this.restoreState(state, generation);
      } catch {
        // Keep localStorage cache; the next change or login will retry.
        this.restoreState(state, generation);
      }
    })();
    try {
      await this.inFlight;
    } finally {
      this.inFlight = null;
    }
  }

  /** Несохранённое состояние уйдёт со следующей записью; более новые правки главнее. */
  private restoreState(state: AccountStatePatch, generation: number): void {
    if (generation !== this.sessionGeneration) return;
    this.pendingState = { ...state, ...this.pendingState };
  }

  reset(): void {
    this.sessionGeneration += 1;
    if (this.timer !== null) clearTimeout(this.timer);
    this.timer = null;
    this.pending = null;
    this.pendingState = {};
    this.equipped = {};
    this.equippedKnown = false;
    worldStore.setEquippedCosmetics({});
  }
}
