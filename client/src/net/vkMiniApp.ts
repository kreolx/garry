function normalizeLaunchParams(raw: string): string {
  let value = raw.trim();
  while (value.startsWith('?') || value.startsWith('#')) {
    value = value.slice(1);
  }
  return value;
}

export function hasVkLaunchParams(search: string = window.location.search): boolean {
  const params = new URLSearchParams(normalizeLaunchParams(search));
  return Boolean(
    params.get('vk_user_id')
    && params.get('vk_app_id')
    && params.get('sign'),
  );
}

export function getVkLaunchParams(
  search: string = window.location.search,
  hash: string = window.location.hash,
): string {
  const fromSearch = normalizeLaunchParams(search);
  if (hasVkLaunchParams(fromSearch)) {
    return fromSearch;
  }
  const fromHash = normalizeLaunchParams(hash);
  if (hasVkLaunchParams(fromHash)) {
    return fromHash;
  }
  return '';
}

type VkBridge = (typeof import('@vkontakte/vk-bridge'))['default'];

let bridgePromise: Promise<VkBridge> | null = null;
let vkInitPromise: Promise<void> | null = null;

function loadVkBridge(): Promise<VkBridge> {
  bridgePromise ??= import('@vkontakte/vk-bridge').then((module) => module.default);
  return bridgePromise;
}

export function initVkMiniApp(): Promise<void> {
  if (typeof window === 'undefined' || !getVkLaunchParams()) {
    return Promise.resolve();
  }
  vkInitPromise ??= loadVkBridge()
    .then((bridge) => {
      try {
        // Dispatch VKWebAppInit without waiting for the VK response to avoid hanging auth.
        void Promise.resolve(bridge.send('VKWebAppInit')).catch((error) => {
          console.warn('[vk] VKWebAppInit failed', error);
        });
      } catch (error) {
        console.warn('[vk] VKWebAppInit failed', error);
      }
    })
    .catch((error) => {
      console.warn('[vk] VKWebAppInit failed', error);
    });
  return vkInitPromise;
}

const VK_USER_INFO_TIMEOUT_MS = 1500;
const VK_DISPLAY_NAME_MAX_LENGTH = 64;

function normalizeVkDisplayName(firstName: unknown, lastName: unknown): string {
  const text = [firstName, lastName]
    .filter((part): part is string => typeof part === 'string')
    .join(' ')
    .trim()
    .replace(/\s+/g, ' ');
  return text.slice(0, VK_DISPLAY_NAME_MAX_LENGTH).trim();
}

export async function getVkMiniAppDisplayName(): Promise<string> {
  if (typeof window === 'undefined' || !getVkLaunchParams()) {
    return '';
  }

  let timer: ReturnType<typeof setTimeout> | undefined;
  try {
    const timeoutPromise = new Promise<never>((_, reject) => {
      timer = setTimeout(() => reject(new Error('VKWebAppGetUserInfo timeout')), VK_USER_INFO_TIMEOUT_MS);
    });
    const userInfoPromise = (async () => {
      await initVkMiniApp();
      const bridge = await loadVkBridge();
      return bridge.send('VKWebAppGetUserInfo', {});
    })();
    const response = await Promise.race([userInfoPromise, timeoutPromise]) as {
      first_name?: string;
      last_name?: string;
    } | null;
    return normalizeVkDisplayName(response?.first_name, response?.last_name);
  } catch (error) {
    console.warn('[vk] VKWebAppGetUserInfo failed', error);
    return '';
  } finally {
    if (timer !== undefined) {
      clearTimeout(timer);
    }
  }
}

export async function showVkOrderBox(item: string): Promise<void> {
  if (!item || item.length > 64) {
    throw new Error('Некорректный идентификатор товара VK Votes.');
  }
  await initVkMiniApp();
  const bridge = await loadVkBridge();
  await bridge.send('VKWebAppShowOrderBox', { type: 'item', item });
}
