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
    .then((bridge) => bridge.send('VKWebAppInit'))
    .then(() => undefined)
    .catch((error) => {
      console.warn('[vk] VKWebAppInit failed', error);
    });
  return vkInitPromise;
}

export async function showVkOrderBox(item: string): Promise<void> {
  if (!item || item.length > 64) {
    throw new Error('Некорректный идентификатор товара VK Votes.');
  }
  await initVkMiniApp();
  const bridge = await loadVkBridge();
  await bridge.send('VKWebAppShowOrderBox', { type: 'item', item });
}
