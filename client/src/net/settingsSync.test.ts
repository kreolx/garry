import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ErrorCode } from '../generated/game';
import { AccountSettingsResultDto, ApiError } from './http';
import { SettingsSync, SettingsRemote } from './settingsSync';
import { ClientSettings, loadSettings } from '../settings';
import { worldStore } from '../game/worldStore';

function createMemoryStorage(): Storage {
  const map = new Map<string, string>();
  return {
    get length() { return map.size; },
    clear: () => map.clear(),
    getItem: (key: string) => map.get(key) ?? null,
    key: (index: number) => Array.from(map.keys())[index] ?? null,
    removeItem: (key: string) => { map.delete(key); },
    setItem: (key: string, value: string) => { map.set(key, value); },
  };
}

describe('SettingsSync', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    vi.stubGlobal('localStorage', createMemoryStorage());
    worldStore.setEquippedCosmetics({});
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  it('loads server settings after login, updates offline cache and equipped cosmetics', async () => {
    const applied: ClientSettings[] = [];
    const remote: SettingsRemote = {
      getAccountSettings: vi.fn(async (): Promise<AccountSettingsResultDto> => ({
        success: true,
        errorCode: ErrorCode.UNSPECIFIED,
        settings: {
          quality: 'low',
          reducedMotion: true,
          mute: true,
          volume: 0.25,
          equippedCosmetics: { robe_color: 'robe_midnight_snow' },
        },
      })),
      putAccountSettings: vi.fn(),
    };

    const sync = new SettingsSync((s) => applied.push(s), remote);
    const loaded = await sync.loadAfterLogin();

    expect(loaded).toEqual({ quality: 'low', reducedMotion: true, muted: true, volume: 0.25 });
    expect(applied).toHaveLength(1);
    expect(loadSettings()).toEqual(loaded);
    expect(worldStore.equippedCosmetics).toEqual({ robe_color: 'robe_midnight_snow' });
  });

  it('keeps localStorage offline cache when server settings are unreachable', async () => {
    const cached: ClientSettings = { quality: 'low', reducedMotion: true, muted: true, volume: 0.6 };
    localStorage.setItem('hogsmeade.settings.v1', JSON.stringify(cached));
    const remote: SettingsRemote = {
      getAccountSettings: vi.fn(async () => { throw new ApiError(0, 'offline'); }),
      putAccountSettings: vi.fn(),
    };

    const sync = new SettingsSync(() => {}, remote);
    const loaded = await sync.loadAfterLogin();

    expect(loaded).toEqual(cached);
  });

  it('debounces rapid changes into a single PUT and flushes immediately', async () => {
    const put = vi.fn(async () => ({ success: true, errorCode: ErrorCode.UNSPECIFIED }));
    const remote: SettingsRemote = {
      getAccountSettings: vi.fn(async () => ({ success: true, errorCode: ErrorCode.UNSPECIFIED })),
      putAccountSettings: put,
    };
    const sync = new SettingsSync(() => {}, remote, 400);
    await sync.loadAfterLogin();

    sync.schedulePush({ quality: 'low', reducedMotion: false, muted: false, volume: 0.5 });
    sync.schedulePush({ quality: 'low', reducedMotion: true, muted: true, volume: 0.2 });
    expect(put).not.toHaveBeenCalled();
    expect(loadSettings().volume).toBe(0.2);

    await vi.advanceTimersByTimeAsync(399);
    expect(put).not.toHaveBeenCalled();
    await vi.advanceTimersByTimeAsync(1);
    expect(put).toHaveBeenCalledTimes(1);
    expect(put).toHaveBeenLastCalledWith(
      { quality: 'low', reducedMotion: true, muted: true, volume: 0.2 },
      {},
    );

    sync.schedulePush({ quality: 'high', reducedMotion: false, muted: false, volume: 0.9 });
    await sync.flush();
    expect(put).toHaveBeenCalledTimes(2);
  });

  it('applies equipped cosmetics optimistically and rolls back on server rejection', async () => {
    const put = vi.fn()
      .mockResolvedValueOnce({
        success: true,
        errorCode: ErrorCode.UNSPECIFIED,
        settings: { quality: 'high', reducedMotion: false, mute: false, volume: 0.7, equippedCosmetics: { accessory_id: 'scarf_frost_knit' } },
      })
      .mockResolvedValueOnce({
        success: false,
        errorCode: ErrorCode.PERMISSION_DENIED,
        message: 'Not owned',
      });
    const remote: SettingsRemote = {
      getAccountSettings: vi.fn(async () => ({ success: true, errorCode: ErrorCode.UNSPECIFIED })),
      putAccountSettings: put,
    };
    const sync = new SettingsSync(() => {}, remote);
    await sync.loadAfterLogin();
    const settings: ClientSettings = { quality: 'high', reducedMotion: false, muted: false, volume: 0.7 };

    await sync.setEquippedCosmetics({ accessory_id: 'scarf_frost_knit' }, settings);
    expect(worldStore.equippedCosmetics).toEqual({ accessory_id: 'scarf_frost_knit' });

    await expect(sync.setEquippedCosmetics({ robe_color: 'festive_robe' }, settings)).rejects.toThrow('Not owned');
    expect(worldStore.equippedCosmetics).toEqual({ accessory_id: 'scarf_frost_knit' });
  });
});
