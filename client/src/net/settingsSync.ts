import { api, ApiError } from './http';
import { ClientSettings, loadSettings, saveSettings } from '../settings';
import { worldStore } from '../game/worldStore';

export interface SettingsRemote {
  getAccountSettings: typeof api.getAccountSettings;
  putAccountSettings: typeof api.putAccountSettings;
}

export class SettingsSync {
  private timer: ReturnType<typeof setTimeout> | null = null;
  private pending: ClientSettings | null = null;
  private inFlight: Promise<void> | null = null;
  private equipped: Record<string, string> = {};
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
    const next = this.pending;
    this.pending = null;
    if (!next) return;
    this.inFlight = (async () => {
      try {
        await this.remote.putAccountSettings(next, this.equipped);
      } catch {
        // Keep localStorage cache; the next change or login will retry.
      }
    })();
    try {
      await this.inFlight;
    } finally {
      this.inFlight = null;
    }
  }

  reset(): void {
    this.sessionGeneration += 1;
    if (this.timer !== null) clearTimeout(this.timer);
    this.timer = null;
    this.pending = null;
    this.equipped = {};
    worldStore.setEquippedCosmetics({});
  }
}
