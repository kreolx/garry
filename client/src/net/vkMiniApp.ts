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

export async function showVkOrderBox(item: string): Promise<void> {
  if (!item || item.length > 64) {
    throw new Error('Некорректный идентификатор товара VK Votes.');
  }
  const { default: bridge } = await import('@vkontakte/vk-bridge');
  await bridge.send('VKWebAppShowOrderBox', { type: 'item', item });
}
